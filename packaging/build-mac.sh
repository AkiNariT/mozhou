#!/bin/bash
# Build in a fresh directory, then exercise the exact zip that will be handed to testers.
set -euo pipefail
cd "$(dirname "$0")/.."
[[ "$(uname -s)" == Darwin ]] || { echo 'Run on macOS' >&2; exit 1; }
case "$(uname -m)" in
  arm64) rid=osx-arm64 ;;
  x86_64) rid=osx-x64 ;;
  *) exit 2 ;;
esac
out="$1"
mkdir -p "$out"
out=$(cd "$out" && pwd)
scratch=$(mktemp -d)
export NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
dotnet restore Mozhou.Mac.Tests --source https://api.nuget.org/v3/index.json
dotnet run --project Mozhou.Mac.Tests -c Release --no-restore
dotnet publish Mozhou.Mac -c Release -r "$rid" --self-contained true \
  --source https://api.nuget.org/v3/index.json -p:RuntimeFrameworkVersion=8.0.34 \
  -p:DebugType=None -p:DebugSymbols=false -p:CopyOutputSymbolsToPublishDirectory=false -o "$scratch/publish"
python3 packaging/package-mac.py --payload "$scratch/publish" --rid "$rid" --out "$out" --sign
archive="$out/Mozhou-1.0.0-preview.1-$rid.zip"
ditto -x -k "$archive" "$scratch/unpacked"
app="$scratch/unpacked/Mozhou.app"
plutil -lint "$app/Contents/Info.plist"
codesign --verify --deep --strict --verbose=2 "$app"
(
  cd "$app/Contents"
  shasum --status -a 256 -c Resources/ManagedSHA256.txt
)
env -u DOTNET_ROOT -u DOTNET_ROOT_X64 -u DOTNET_ROOT_ARM64 python3 - "$app/Contents/MacOS/Mozhou.Mac" <<'PY'
import subprocess, sys
subprocess.run([sys.argv[1], '--verify-bundle'], check=True, timeout=90)
PY
echo "Verified native application: $archive"
if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
  echo "core=$app/Contents/Resources/Managed/Mozhou.Core.dll" >> "$GITHUB_OUTPUT"
fi
