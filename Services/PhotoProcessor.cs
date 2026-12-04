using PhotoViewer.Middleware;
using SkiaSharp;

namespace PhotoViewer.Services;

internal interface IPhotoProcessor
{
    Task<ProcessedPhoto> ProcessAsync(Stream input, long length, CancellationToken ct);
}

internal sealed record ProcessedPhoto(byte[] Original, string OriginalType, byte[] Preview, int Width, int Height, string DominantColor)
{
    public string Version { get; } = Guid.NewGuid().ToString("N");
}

internal sealed class PhotoProcessor : IPhotoProcessor
{
    private const long MaxPixels = 30_000_000;
    private readonly SemaphoreSlim processingSlots = new(1);

    public async Task<ProcessedPhoto> ProcessAsync(Stream input, long length, CancellationToken ct)
    {
        if (length <= 0)
            throw ApiError.BadRequest("The photo is empty.");
        if (length > ViewerSettings.MaxPhotoBytes)
            throw ApiError.TooLarge("Each photo may be at most 20 MiB.");

        await processingSlots.WaitAsync(ct);
        try
        {
            var original = new byte[(int)length];
            await input.ReadExactlyAsync(original, ct);
            ct.ThrowIfCancellationRequested();
            return Process(original);
        }
        finally
        {
            processingSlots.Release();
        }
    }

    private static ProcessedPhoto Process(byte[] original)
    {
        using var stream = new MemoryStream(original, writable: false);
        using var codec = SKCodec.Create(stream);
        var mime = codec?.EncodedFormat switch
        {
            SKEncodedImageFormat.Jpeg => "image/jpeg",
            SKEncodedImageFormat.Png => "image/png",
            SKEncodedImageFormat.Webp => "image/webp",
            _ => throw ApiError.Unsupported("Photos must be valid JPEG, PNG, or WebP images.")
        };

        if (codec.FrameCount > 1)
            throw ApiError.Unsupported("Choose a still photo.");
        var imageWidth = codec.Info.Width;
        var imageHeight = codec.Info.Height;
        if (imageWidth <= 0 || imageHeight <= 0 || (long)imageWidth * imageHeight > MaxPixels)
            throw ApiError.TooLarge("Each photo may contain at most 30 million pixels.");

        var scale = Math.Min(1d, ViewerSettings.PreviewSize / (double)Math.Max(imageWidth, imageHeight));
        var width = Math.Max(1, (int)Math.Round(imageWidth * scale));
        var height = Math.Max(1, (int)Math.Round(imageHeight * scale));
        var decoded = codec.GetScaledDimensions((float)scale);
        using var image = new SKBitmap(new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(image.Info, image.GetPixels()) != SKCodecResult.Success)
            throw ApiError.BadRequest("The photo is damaged or incomplete.");

        using var resized = image.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw ApiError.BadRequest("The photo could not be resized.");
        using var oriented = codec.EncodedOrigin == SKEncodedOrigin.TopLeft ? null : Orient(resized, codec.EncodedOrigin);
        var preview = oriented ?? resized;
        using var encoded = preview.Encode(SKEncodedImageFormat.Webp, 78)
            ?? throw new InvalidOperationException("The WebP image encoder failed.");

        return new ProcessedPhoto(original, mime, encoded.ToArray(), preview.Width, preview.Height, DominantColor(preview));
    }

    private static SKBitmap Orient(SKBitmap image, SKEncodedOrigin orientation)
    {
        var width = image.Width;
        var height = image.Height;
        var rotated = (int)orientation >= (int)SKEncodedOrigin.LeftTop;
        var preview = new SKBitmap(rotated ? height : width, rotated ? width : height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (targetX, targetY) = orientation switch
                {
                    SKEncodedOrigin.TopRight => (width - 1 - x, y),
                    SKEncodedOrigin.BottomRight => (width - 1 - x, height - 1 - y),
                    SKEncodedOrigin.BottomLeft => (x, height - 1 - y),
                    SKEncodedOrigin.LeftTop => (y, x),
                    SKEncodedOrigin.RightTop => (height - 1 - y, x),
                    SKEncodedOrigin.RightBottom => (height - 1 - y, width - 1 - x),
                    SKEncodedOrigin.LeftBottom => (y, width - 1 - x),
                    _ => (x, y)
                };
                preview.SetPixel(targetX, targetY, image.GetPixel(x, y));
            }
        }

        return preview;
    }

    private static string DominantColor(SKBitmap preview)
    {
        var buckets = new (int Count, int Red, int Green, int Blue)[4096];
        foreach (var pixel in preview.Pixels)
        {
            if (pixel.Alpha < 128)
                continue;
            var key = ((pixel.Red >> 4) << 8) | ((pixel.Green >> 4) << 4) | (pixel.Blue >> 4);
            ref var bucket = ref buckets[key];
            bucket.Count++;
            bucket.Red += pixel.Red;
            bucket.Green += pixel.Green;
            bucket.Blue += pixel.Blue;
        }

        var best = buckets.MaxBy(bucket => bucket.Count);
        return best.Count == 0
            ? "#FFFFFF"
            : $"#{best.Red / best.Count:X2}{best.Green / best.Count:X2}{best.Blue / best.Count:X2}";
    }
}
