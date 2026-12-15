"""Build a self-contained Mozhou.app ZIP from a clean, untrimmed .NET publish directory."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
import zipfile


VERSION = "1.0.0-preview.1"
APP = "Mozhou.app"
HOST = "Mozhou.Mac"
IDENTIFIER = "io.github.akinarit.mozhou"
UTI = IDENTIFIER + ".document"
CPU = {"osx-arm64": 0x0100000C, "osx-x64": 0x01000007}
ICON = Path(__file__).resolve().parents[1] / "Mozhou.Desktop" / "Assets" / "Mozhou.png"


def require(condition, error):
    if not condition:
        raise ValueError(error)


def native(name):
    return name in (HOST, "createdump") or name.endswith(".dylib")


def check_apphost_signature(data, start, size):
    """Validate the embedded CodeDirectory's page hashes; this is not notarization."""
    magic, length, count = struct.unpack_from(">III", data, start)
    require(magic == 0xFADE0CC0 and 12 + count * 8 <= length <= size, "Invalid signature header")
    for i in range(count):
        slot, offset = struct.unpack_from(">II", data, start + 12 + i * 8)
        if slot != 0:  # CSSLOT_CODEDIRECTORY
            continue
        cd = start + offset
        magic, cd_size, _, _, hashes, _, _, slots, limit = struct.unpack_from(">9I", data, cd)
        stride, algorithm, _, page_shift = struct.unpack_from(">4B", data, cd + 36)
        require(magic == 0xFADE0C02 and offset + cd_size <= length and hashes + slots * stride <= cd_size,
                "Invalid apphost CodeDirectory")
        digest = {1: hashlib.sha1, 2: hashlib.sha256, 3: hashlib.sha256, 4: hashlib.sha384}.get(algorithm)
        require(digest and 20 <= stride <= digest().digest_size and page_shift < 32 and limit == start,
                "Unsupported apphost signing parameters")
        page = (1 << page_shift) if page_shift else limit
        require(slots == (limit + page - 1) // page, "Missing signed apphost pages")
        for j in range(slots):
            expected = cd + hashes + stride * j
            calculated = digest(data[j * page:min(limit, (j + 1) * page)]).digest()
            require(data[expected:expected + stride] == calculated[:stride], f"Apphost signature mismatch on page {j}")
        return
    raise ValueError("Missing apphost CodeDirectory")


def inspect_native(data, name, rid):
    """Check the appropriate thin or universal Mach-O slice without executing it."""
    cpu = CPU[rid]
    if data[:4] == b"\xca\xfe\xba\xbe":
        count, = struct.unpack_from(">I", data, 4)
        require(0 < count <= 32, f"{name}: invalid universal header")
        slices = [struct.unpack_from(">5I", data, 8 + 20 * i) for i in range(count)]
        matches = [(p, n) for arch, _, p, n, _ in slices if arch == cpu]
        require(len(matches) == 1, f"{name}: expected one {rid} slice")
        offset, size = matches[0]
        require(offset + size <= len(data), f"{name}: truncated universal binary")
        data = data[offset:offset + size]
    magic, arch, _, kind, count, length = struct.unpack_from("<6I", data)
    require(magic == 0xFEEDFACF and arch == cpu, f"{name}: invalid {rid} Mach-O")
    require(kind == (6 if name.endswith(".dylib") else 2), f"{name}: wrong Mach-O type")
    pos, limit = 32, 32 + length
    require(limit <= len(data), f"{name}: truncated commands")
    signature = False
    for _ in range(count):
        cmd, size = struct.unpack_from("<II", data, pos)
        require(8 <= size <= limit - pos, f"{name}: invalid load command")
        if cmd == 0x32:  # LC_BUILD_VERSION
            platform, = struct.unpack_from("<I", data, pos + 8)
            require(platform == 1, f"{name}: not a macOS binary")
        if cmd == 0x1D:  # LC_CODE_SIGNATURE. Presence does not prove trust.
            start, length = struct.unpack_from("<II", data, pos + 8)
            require(length > 0 and start + length <= len(data), f"{name}: truncated signature")
            if name == HOST:
                check_apphost_signature(data, start, length)
            signature = True
        pos += size
    require(pos == limit, f"{name}: inconsistent load command size")
    if name == HOST:
        require(b"Mozhou.Mac.dll\0" in data, "Unexpected apphost entry point")
    return signature


def validate_payload(directory, rid):
    """Accept exactly the runtime and native assets named by the published .deps.json."""
    require(directory.is_dir(), "Missing publish directory")
    files = {}
    for file in directory.iterdir():
        require(file.is_file() and not file.is_symlink() and file.stat().st_size > 0,
                f"Unexpected directory, link or empty file: {file.name}")
        files[file.name] = file
    config, manifest = HOST + ".runtimeconfig.json", HOST + ".deps.json"
    require({HOST, config, manifest} <= files.keys(), "Expected a self-contained Mozhou.Mac publish")
    runtime = json.loads(files[config].read_bytes())["runtimeOptions"]
    frameworks = runtime.get("includedFrameworks", [])
    require(runtime["tfm"] == "net8.0" and len(frameworks) == 1
            and frameworks[0]["name"] == "Microsoft.NETCore.App"
            and frameworks[0]["version"].startswith("8.0."), "Missing embedded .NET 8 runtime")
    deps = json.loads(files[manifest].read_bytes())
    target = deps["runtimeTarget"]["name"]
    require(target == ".NETCoreApp,Version=v8.0/" + rid, "Publish RID does not match --rid")
    modules = deps["targets"][target]
    runtime_key = "Microsoft.NETCore.App.Runtime." + rid + "/" + frameworks[0]["version"]
    require(HOST + "/" + VERSION in modules and "runtimepack." + runtime_key in modules,
            "Unexpected application or runtime version")
    expected = {HOST, config, manifest}
    for module, props in modules.items():
        require(".tests" not in module.lower() and "avalonia.headless" not in module.lower(),
                f"Test dependency in payload: {module}")
        for section in ("runtime", "native"):
            for key in props.get(section, {}):
                name = key.split("/")[-1]
                require(name.endswith(".dll") or native(name), f"Unsupported runtime asset: {name}")
                expected.add(name)
    required = {"Mozhou.Mac.dll", "Mozhou.Core.dll", "Mozhou.Codex.dll", "System.Private.CoreLib.dll",
                "libcoreclr.dylib", "libhostfxr.dylib", "libhostpolicy.dylib", "libclrjit.dylib",
                "Avalonia.Native.dll", "libAvaloniaNative.dylib", "libHarfBuzzSharp.dylib", "libSkiaSharp.dylib"}
    require(required <= expected, f"Missing runtime dependencies: {sorted(required - expected)}")
    require(expected == files.keys(), f"Unexpected or missing files: {sorted(expected ^ files.keys())}")
    for name, file in files.items():
        if native(name):
            inspect_native(file.read_bytes(), name, rid)
        elif name.endswith(".dll"):
            with file.open("rb") as stream:
                require(stream.read(2) == b"MZ", f"Invalid managed assembly: {name}")
    notices = [key for key, props in modules.items() if not key.startswith("runtimepack.")
               and (props.get("runtime") or props.get("native"))]
    return files, [runtime_key] + notices


def icon_bytes():
    png = ICON.read_bytes()
    require(png[:8] == b"\x89PNG\r\n\x1a\n" and struct.unpack_from(">II", png, 16) == (256, 256),
            "Expected the original 256x256 Mozhou.png")
    # ic08 stores a 256 px PNG directly. Do not resize or transcode the source artwork.
    return struct.pack(">4sI4sI", b"icns", 16 + len(png), b"ic08", 8 + len(png)) + png


def info_plist():
    return {
        "CFBundlePackageType": "APPL",
        "CFBundleInfoDictionaryVersion": "6.0",
        "CFBundleIdentifier": IDENTIFIER,
        "CFBundleName": "墨舟",
        "CFBundleDisplayName": "墨舟",
        "CFBundleDevelopmentRegion": "zh-Hans",
        "CFBundleExecutable": HOST,
        "CFBundleIconFile": "Mozhou.icns",
        "CFBundleShortVersionString": VERSION.split("-")[0],
        "CFBundleVersion": "1.0.0b1",
        "MozhouVersion": VERSION,
        "NSHighResolutionCapable": True,
        "NSPrincipalClass": "NSApplication",
        "LSMinimumSystemVersion": "11.0",
        "CFBundleDocumentTypes": [{
            "CFBundleTypeName": "墨舟书稿", "CFBundleTypeRole": "Editor", "LSHandlerRank": "Owner",
            "CFBundleTypeExtensions": ["mozhou"], "LSItemContentTypes": [UTI],
        }],
        "UTExportedTypeDeclarations": [{
            "UTTypeIdentifier": UTI, "UTTypeDescription": "墨舟书稿",
            "UTTypeConformsTo": ["public.data", "public.content"],
            "UTTypeTagSpecification": {"public.filename-extension": ["mozhou"]},
        }],
    }


def copy_notices(cache, modules, resources):
    if not cache:
        return
    for key in modules:
        name, version = key.lower().split("/")
        folder = cache / name / version
        if not folder.is_dir() or not folder.resolve().is_relative_to(cache.resolve()):
            continue
        for file in folder.iterdir():
            if file.name.lower() not in ("license.txt", "third-party-notices.txt"):
                continue
            require(file.is_file() and not file.is_symlink(), f"Bad notice file in {key}")
            target = resources / "Licenses" / name / file.name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(file, target)


def managed_manifest(files):
    # These are ordinary .NET assemblies and JSON files, not nested Mach-O code.
    # Seal their digests as a bundle resource even with signers that skip them.
    return "".join(f"{hashlib.sha256(path.read_bytes()).hexdigest()}  MacOS/{name}\n"
                   for name, path in sorted(files.items()) if not native(name)).encode("utf-8")


def bundle(app, files, modules, options):
    contents = app / "Contents"
    mac, resources = contents / "MacOS", contents / "Resources"
    mac.mkdir(parents=True)
    resources.mkdir()
    # macOS treats regular files in MacOS as nested code. Seal the managed
    # files as resources, keeping the adjacent paths the .NET host probes.
    links = options.sign and not options.rcodesign
    managed = resources / "Managed"
    if links:
        managed.mkdir()
    for name, source in files.items():
        target = mac / name
        if links and not native(name):
            target.symlink_to("../Resources/Managed/" + name)
            target = managed / name
        elif links and name != HOST:
            # hostfxr resolves the entry assembly to its physical directory
            # before probing for hostpolicy, CoreCLR and other native assets.
            (managed / name).symlink_to("../../MacOS/" + name)
        shutil.copyfile(source, target)
        target.chmod(0o755 if native(name) else 0o644)
    (contents / "Info.plist").write_bytes(plistlib.dumps(info_plist()))
    (resources / "Mozhou.icns").write_bytes(icon_bytes())
    manifest = managed_manifest(files)
    (resources / "ManagedSHA256.txt").write_bytes(manifest)
    copy_notices(options.packages, modules, resources)
    if options.rcodesign:
        subprocess.run([str(options.rcodesign.resolve(strict=True)), "sign", str(app)], check=True)
    elif options.sign:
        require(sys.platform == "darwin", "Ad hoc signing requires macOS")
        for name in sorted(files):
            if native(name) and name != HOST:
                subprocess.run(["/usr/bin/codesign", "--force", "--sign", "-", "--timestamp=none", str(mac / name)], check=True)
        subprocess.run(["/usr/bin/codesign", "--force", "--sign", "-", "--timestamp=none", str(app)], check=True)
        subprocess.run(["/usr/bin/codesign", "--verify", "--deep", "--strict", str(app)], check=True)
    require(managed_manifest({name: mac / name for name in files}) == manifest,
            "Managed assembly or JSON changed during signing")
    require((resources / "ManagedSHA256.txt").read_bytes() == manifest, "Modified managed manifest")
    return manifest


def make_zip(app, archive, files, manifest, rid, signed, links):
    hashes = {}
    prefix = APP + "/Contents/"
    binaries = prefix + "MacOS/"
    managed = prefix + "Resources/Managed/" if links else binaries
    targets = {binaries + name: ("../Resources/Managed/" + name).encode("utf-8")
               for name in files if links and not native(name)}
    targets.update({managed + name: ("../../MacOS/" + name).encode("utf-8")
                    for name in files if links and native(name) and name != HOST})
    with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as z:
        for file in sorted(app.rglob("*")):
            if not file.is_symlink() and file.is_dir():
                continue
            relative = file.relative_to(app.parent).as_posix()
            info = zipfile.ZipInfo(relative)
            info.create_system = 3
            if file.is_symlink():
                data = os.fsencode(os.readlink(file))
                require(targets.get(relative) == data, f"Unexpected link: {relative}")
                info.external_attr = (stat.S_IFLNK | 0o777) << 16
                z.writestr(info, data, compress_type=zipfile.ZIP_STORED)
            else:
                mode = 0o755 if native(file.name) else 0o644
                info.external_attr = (stat.S_IFREG | mode) << 16
                data = file.read_bytes()
                z.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=6)
            hashes[relative] = hashlib.sha256(data).digest()

    with zipfile.ZipFile(archive) as z:
        require(len(z.infolist()) == len(hashes) and set(z.namelist()) == hashes.keys(), "ZIP contents mismatch")
        require(targets.keys() <= hashes.keys(), "Missing .NET runtime links")
        require(plistlib.loads(z.read(prefix + "Info.plist")) == info_plist(), "Invalid Info.plist")
        require(z.read(prefix + "Resources/Mozhou.icns") == icon_bytes(), "Invalid icon")
        resource = "Resources/ManagedSHA256.txt"
        require(z.read(prefix + resource) == manifest, "Wrong managed manifest in ZIP")
        if signed:
            resources = plistlib.loads(z.read(prefix + "_CodeSignature/CodeResources"))
            sealed = resources.get("files2", {}).get(resource, {}).get("hash2")
            require(sealed == hashlib.sha256(manifest).digest(), "Managed manifest not sealed by signer")
        present = {n[len(binaries):] for n in z.namelist() if n.startswith(binaries)}
        require(present == files.keys(), "Unexpected files under Contents/MacOS")
        for entry in z.infolist():
            # Reading every byte also verifies each CRC, including notices and CodeResources.
            data = z.read(entry)
            name = entry.filename
            require(hashlib.sha256(data).digest() == hashes[name], f"ZIP integrity error: {name}")
            if name in targets:
                require(stat.S_ISLNK(entry.external_attr >> 16) and data == targets[name],
                        f"Invalid managed file link: {name}")
            if not name.startswith(binaries):
                continue
            leaf = name[len(binaries):]
            if not signed and native(leaf):
                require(files[leaf].read_bytes() == data, f"Modified publish file: {leaf}")
            if native(leaf):
                require(entry.create_system == 3 and (entry.external_attr >> 16) & 0o777 == 0o755,
                        f"Missing execute permissions: {leaf}")
                has_signature = inspect_native(data, leaf, rid)
                if leaf == HOST and not has_signature:
                    require(not signed, "Missing apphost signature after codesign")
                    print("WARNING: unsigned apphost. Use the macOS signing build before distribution.", file=sys.stderr)
        archived = "".join(f"{hashes[managed + name].hex()}  MacOS/{name}\n"
                           for name in sorted(files) if not native(name)).encode("utf-8")
        require(archived == manifest, "ZIP does not match the managed manifest")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", choices=CPU, required=True)
    parser.add_argument("--payload", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--packages", type=Path, default=os.environ.get("NUGET_PACKAGES"),
                        help="NuGet cache containing package license files")
    signing = parser.add_mutually_exclusive_group()
    signing.add_argument("--sign", action=argparse.BooleanOptionalAction, default=sys.platform == "darwin",
                         help="Apply and verify an ad hoc signature on macOS (default on macOS)")
    signing.add_argument("--rcodesign", type=Path, help="Use an external rcodesign executable for ad hoc signing")
    options = parser.parse_args()
    signed = bool(options.rcodesign or options.sign)
    files, modules = validate_payload(options.payload, options.rid)
    require(not options.out.resolve().is_relative_to(options.payload.resolve()), "Output must be outside the payload")
    options.out.mkdir(parents=True, exist_ok=True)
    target = options.out.resolve() / f"Mozhou-{VERSION}-{options.rid}.zip"
    with tempfile.TemporaryDirectory(prefix="mozhou-build-", dir=target.parent) as stage:
        app, archive = Path(stage) / APP, Path(stage) / target.name
        manifest = bundle(app, files, modules, options)
        make_zip(app, archive, files, manifest, options.rid, signed, options.sign and not options.rcodesign)
        archive.replace(target)
    print(f"Verified {len(files)} publish files, {options.rid}, ad-hoc signing={signed}")
    print(f"{hashlib.sha256(target.read_bytes()).hexdigest()}  {target.name}")


if __name__ == "__main__":
    main()
