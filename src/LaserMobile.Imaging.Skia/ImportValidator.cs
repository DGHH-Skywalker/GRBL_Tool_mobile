using System.Text;
using System.Text.Json;
using LaserMobile.Domain;
using LaserMobile.Grbl;
using SkiaSharp;

namespace LaserMobile.Imaging.Skia;

public sealed record ValidatedImport(ImportKind Kind, string Name, byte[] Bytes);

public static class ImportValidator
{
    public static ValidatedImport ValidateArtwork(byte[] bytes, string? displayName, WorkPosition? origin = null)
    {
        CheckSize(bytes, ImportFormats.MaximumArtworkBytes);
        if (ValidateBitmap(bytes))
            return new(ImportKind.Bitmap, DisplayName(displayName, "相册图片"), bytes);

        if (LooksLikeXml(bytes))
        {
            CheckSize(bytes, ImportFormats.MaximumBytes(ImportKind.Svg));
            ArtworkImporter.ValidateSvg(bytes);
            return new(ImportKind.Svg, DisplayName(displayName, "矢量图"), bytes);
        }

        CheckSize(bytes, ImportFormats.MaximumBytes(ImportKind.Gcode));
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        if (bytes.Any(b => b > 127 || (b < 32 && b is not (9 or 10 or 13))))
            throw new FormatException("不支持此文件格式。请选择 PNG、JPG、WebP、BMP、SVG 或 G-code 文件");
        try
        {
            GcodeProgram.Prepare(Encoding.ASCII.GetString(bytes), JobLimits.Analysis, origin);
        }
        catch (FormatException error)
        {
            throw new FormatException("文件内容无效或格式不支持。" + error.Message, error);
        }
        return new(ImportKind.Gcode, DisplayName(displayName, "加工文件"), bytes);
    }

    public static ValidatedImport ValidateDeviceProfile(byte[] bytes, string? displayName)
    {
        CheckSize(bytes, ImportFormats.MaximumBytes(ImportKind.DeviceProfile));
        var text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\ufeff');
        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("设备配置必须为 JSON 对象");
        return new(ImportKind.DeviceProfile, DisplayName(displayName, "设备配置"), bytes);
    }

    internal static bool LooksLikeXml(byte[] bytes)
    {
        // XML's byte pattern also identifies a big-endian document without a BOM.
        if (bytes.AsSpan().StartsWith(new byte[] { 0, (byte)'<' }) ||
            bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0, (byte)'<' }))
            return true;

        using var stream = new MemoryStream(bytes);
        using var text = new StreamReader(stream);
        int first;
        do first = text.Read(); while (first is ' ' or '\r' or '\n' or '\t');
        return first == '<';
    }

    private static bool ValidateBitmap(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null) return false;
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Bmp))
            throw new FormatException("不支持此图片格式。请选择 PNG、JPG、WebP 或 BMP 文件");
        if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > ImageSizing.MaximumSourcePixels)
            throw new FormatException("图片尺寸无效或超过 4800 万像素解码预算");
        if (codec.FrameCount > 1) throw new FormatException("请将动态图像转换为静态图片后导入");
        var bounded = ImageSizing.FitPixels(codec.Info.Width, codec.Info.Height, 1000, 1000);
        using var bitmap = ImageSizing.Decode(codec, bounded.Width, bounded.Height);
        return true;
    }

    private static string DisplayName(string? name, string fallback)
    {
        name = name?.Trim();
        return string.IsNullOrEmpty(name) || name.Length > 240 || name.Any(char.IsControl) || name.Contains('/') || name.Contains('\\')
            ? fallback
            : name;
    }

    private static void CheckSize(byte[] bytes, int maximum)
    {
        if (bytes.Length == 0 || bytes.Length > maximum)
            throw new FormatException($"文件为空或超过 {maximum / 1000} KB 上限");
    }
}
