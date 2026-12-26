using SkiaSharp;
using YakUI.Core.Platform;

namespace YakUI.Platform.Windows;

/// <summary>
/// Уменьшение иконок через SkiaSharp (та же версия, что у Avalonia): высокое качество, вывод PNG (FR-34c).
/// Большие картинки (до 16384 px) уменьшаются при декодировании: JPEG декодируется сразу в уменьшенном масштабе.
/// </summary>
public sealed class SkiaImageScaler : IImageScaler
{
    public byte[] DownscaleToPng(byte[] image, int maxSide)
    {
        using var source = Decode(image, maxSide) ?? throw new InvalidDataException("Картинку не удалось декодировать.");
        var scale = Math.Min(1.0, (double)maxSide / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));

        using var resized = scale < 1.0
            ? source.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul), SKFilterQuality.High)
              ?? throw new InvalidDataException("Не удалось уменьшить картинку.")
            : source.Copy();
        using var img = SKImage.FromBitmap(resized);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Декодирование с запасом ×2 к целевому размеру, если формат это умеет (JPEG); иначе — целиком.</summary>
    private static SKBitmap? Decode(byte[] image, int maxSide)
    {
        using var stream = new SKMemoryStream(image);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
            return SKBitmap.Decode(image);

        var info = codec.Info;
        var desired = Math.Min(1f, 2f * maxSide / Math.Max(info.Width, info.Height));
        var size = desired < 1f ? codec.GetScaledDimensions(desired) : info.Size;
        var target = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(target);
        var result = codec.GetPixels(target, bitmap.GetPixels());
        if (result is SKCodecResult.Success or SKCodecResult.IncompleteInput)
            return bitmap;

        bitmap.Dispose();
        return SKBitmap.Decode(image);
    }
}
