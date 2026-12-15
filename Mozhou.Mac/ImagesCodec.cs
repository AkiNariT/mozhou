using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Mozhou.Core;
using SkiaSharp;

namespace Mozhou.Mac;

internal static class ImagesCodec
{
    internal const int Thumbnail = 360, Preview = 2000;
    private const int MaximumPixels = 40_000_000;
    // Thumbnail, preview and validation share the same budget. Some formats
    // require a full 40-megapixel buffer before downsampling.
    internal static readonly SemaphoreSlim Decoder = new(1,1);

    private static async Task<T> Queue<T>(Func<T> work, CancellationToken token)
    {
        await Decoder.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(work, token).ConfigureAwait(false); }
        finally { Decoder.Release(); }
    }

    internal static Task<IReadOnlyList<EntryImage>> ImportAsync(ProjectImageStore store, IReadOnlyList<string> paths,
        CancellationToken token, Action<int>? progress=null) => Queue(() =>
    {
        int count=0;
        return store.ImportBatch(paths, path =>
        {
            token.ThrowIfCancellationRequested();
            Validate(path);
            progress?.Invoke(++count);
            // The store can still roll back here. Once it publishes the whole
            // batch, the caller must attach it even if a late cancel arrives.
            token.ThrowIfCancellationRequested();
        });
    },token);

    internal static Task<Bitmap> PreviewAsync(ProjectImageStore store,EntryImage image,CancellationToken token) =>
        Queue(() =>
        {
            var path=store.ResolvePath(image);
            token.ThrowIfCancellationRequested();
            var bitmap=Load(path,Preview);
            if(token.IsCancellationRequested) { bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
            return bitmap;
        },token);

    internal static void Validate(string path)
    {
        using var frame = Decode(path, Thumbnail);
    }

    internal static Bitmap Load(string path, int maximum = Thumbnail)
    {
        using var frame = Decode(path, maximum);
        // Avalonia copies this pixel buffer. Neither the stream nor Skia's original bitmap is retained.
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, frame.GetPixels(),
            new PixelSize(frame.Width, frame.Height), new Vector(96, 96), frame.RowBytes);
    }

    private static SKBitmap Decode(string path, int maximum)
    {
        if (maximum is < 1 or > Preview) throw new ArgumentOutOfRangeException(nameof(maximum));
        // A detached gallery can release its session cache while a thumbnail is finishing.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length == 0 || stream.Length > ProjectImageStore.MaximumImportBytes)
            throw new InvalidDataException("图片不能为空，且不能超过 25 MiB。");
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg
            or SKEncodedImageFormat.Gif or SKEncodedImageFormat.Bmp))
            throw new InvalidDataException("图片损坏或格式不受支持。请使用 PNG、JPEG、BMP 或 GIF。");
        var source = codec.Info;
        if (source.Width <= 0 || source.Height <= 0 || (long)source.Width * source.Height > MaximumPixels)
            throw new InvalidDataException("单张图片最多支持 4000 万像素。");
        double scale = Math.Min(1d, (double)maximum / Math.Max(source.Width, source.Height));
        int width = Math.Max(1, (int)(source.Width * scale));
        int height = Math.Max(1, (int)(source.Height * scale));
        var alpha = source.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        // JPEG can subsample while decoding. Other formats may require a full-size first frame.
        var decoded = codec.GetScaledDimensions((float)scale);
        var info = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888, alpha);
        var pixels = new SKBitmap(info);
        try
        {
            if (codec.GetPixels(info, pixels.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("参考图解码失败，图片可能已损坏。");
            if (width == decoded.Width && height == decoded.Height) return pixels;
            var result = pixels.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, alpha),
                SKFilterQuality.Medium) ?? throw new InvalidDataException("参考图缩放失败。");
            pixels.Dispose();
            return result;
        }
        catch { pixels.Dispose(); throw; }
    }
}
