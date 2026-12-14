using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Mozhou.Core;

// Only the contents of timestamped history rows in SQLite use this format.
// Every row is independent. Neither the current draft nor .bak depends on this codec.
internal static class HistoryStorage
{
    // Non-JSON magic, version, original byte count (little endian), SHA-256, one Brotli stream.
    private static ReadOnlySpan<byte> Magic => "\0MZHIST"u8;
    private const int Header = 12 + SHA256.HashSizeInBytes;
    private const byte Version = 1;

    // The normal save has one new archive. Bind its compressed prefix directly,
    // keeping the rental alive only until SQLite has copied the data.
    internal sealed class Encoder : IDisposable
    {
        private byte[]? _rental;

        internal ArraySegment<byte> Encode(string name, byte[] bytes)
        {
            if (!name.StartsWith("backups/", StringComparison.Ordinal) || bytes.Length <= Header) return bytes;
            var buffer = ArrayPool<byte>.Shared.Rent(bytes.Length);
            try
            {
                if (!BrotliEncoder.TryCompress(bytes, buffer.AsSpan(Header, bytes.Length - Header - 1),
                        out var written, quality: 2, window: 22)) return bytes;
                var frame = buffer.AsSpan(0, Header + written);
                Magic.CopyTo(frame);
                frame[7] = Version;
                BinaryPrimitives.WriteInt32LittleEndian(frame[8..], bytes.Length);
                SHA256.HashData(bytes, frame[12..Header]);
                // Bulk writes must not pin an original-sized buffer for every row.
                if (_rental != null) return frame.ToArray();
                _rental = buffer;
                return new(buffer, 0, frame.Length);
            }
            finally
            {
                if (!ReferenceEquals(_rental, buffer)) ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public void Dispose()
        {
            if (_rental == null) return;
            ArrayPool<byte>.Shared.Return(_rental);
            _rental = null;
        }
    }

    internal static byte[] Decode(string name, byte[] bytes)
    {
        if (!name.StartsWith("backups/", StringComparison.Ordinal) || !bytes.AsSpan().StartsWith(Magic)) return bytes;
        if (bytes.Length <= Header || bytes[7] != Version)
            throw new InvalidDataException("历史备份格式未知或不完整：" + name);
        var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        if (length <= bytes.Length || length > SingleFileDocument.MaximumJsonBytes)
            throw new InvalidDataException("历史备份长度无效：" + name);
        var result = new byte[length];
        using var decoder = new BrotliDecoder();
        var payload = bytes.AsSpan(Header);
        if (decoder.Decompress(payload, result, out var consumed, out var written) != OperationStatus.Done ||
            consumed != payload.Length || written != length ||
            !SHA256.HashData(result).AsSpan().SequenceEqual(bytes.AsSpan(12, SHA256.HashSizeInBytes)))
            throw new InvalidDataException("历史备份未通过完整性校验：" + name);
        return result;
    }

    // A ZIP written by an older application may contain the on-disk frame. Keep
    // streaming ordinary legacy files, even damaged ones, byte for byte.
    internal static void ExportLegacy(string name, FileStream input, Stream output)
    {
        Span<byte> prefix = stackalloc byte[Magic.Length];
        var packed = input.ReadAtLeast(prefix, prefix.Length, false) == prefix.Length && prefix.SequenceEqual(Magic);
        input.Position = 0;
        if (!packed) { input.CopyTo(output, 64 * 1024); return; }
        if (input.Length > SingleFileDocument.MaximumJsonBytes) throw new InvalidDataException("历史备份长度无效：" + name);
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        output.Write(Decode(name, bytes));
    }
}
