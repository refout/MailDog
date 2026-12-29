using SkiaSharp;

namespace MailDog.UI.Services;

/// <summary>联系人头像统一裁成正方形并缩到 256px，保存为 PNG，限制数据库内体积。</summary>
public static class ContactAvatarProcessor
{
    public const int MaxInputBytes = 2 * 1024 * 1024;
    private const int OutputSize = 256;

    public static byte[] Process(byte[] input)
    {
        if (input.Length == 0)
        {
            throw new InvalidOperationException("图片文件为空。");
        }

        if (input.Length > MaxInputBytes)
        {
            throw new InvalidOperationException("图片不能超过 2 MB。");
        }

        using var decoded = SKBitmap.Decode(input)
            ?? throw new InvalidOperationException("无法识别这张图片。");

        var side = Math.Min(decoded.Width, decoded.Height);
        if (side <= 0)
        {
            throw new InvalidOperationException("图片尺寸无效。");
        }

        var left = (decoded.Width - side) / 2;
        var top = (decoded.Height - side) / 2;
        using var cropped = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(cropped))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(
                decoded,
                new SKRect(left, top, left + side, top + side),
                new SKRect(0, 0, side, side));
        }

        using var resized = cropped.Resize(
            new SKImageInfo(OutputSize, OutputSize, SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            ?? throw new InvalidOperationException("头像缩放失败。");
        using var image = SKImage.FromBitmap(resized);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("头像编码失败。");

        var result = data.ToArray();
        if (result.Length > 512 * 1024)
        {
            throw new InvalidOperationException("处理后的头像仍然过大。");
        }

        return result;
    }
}