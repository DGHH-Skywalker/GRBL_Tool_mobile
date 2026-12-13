using System.Text;
using LaserMobile.Application;
using LaserMobile.Domain;
using LaserMobile.Imaging.Skia;
using SkiaSharp;
using Xunit;

namespace LaserMobile.Core.Tests;

public sealed class ImportTests
{
    [Theory]
    [InlineData("image.png", "image.png")]
    [InlineData("image.jpg", "image.jpg")]
    [InlineData("image.nc", "image.nc")]
    [InlineData("image", "image")]
    [InlineData(null, "相册图片")]
    [InlineData("../image", "相册图片")]
    public void BitmapContentDeterminesKindIndependentlyOfName(string? name, string displayName)
    {
        var imported = ImportValidator.ValidateArtwork(CreatePng(), name);
        Assert.Equal(ImportKind.Bitmap, imported.Kind);
        Assert.Equal(displayName, imported.Name);
    }

    [Fact]
    public void WrongExtensionsCannotMakeUnsupportedOrTruncatedImagesValid()
    {
        byte[] gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork(gif, "image.png"));
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork(CreatePng()[..24], "image.jpg"));
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork("%PDF-1.7"u8.ToArray(), "fake.png"));
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork("This is a plain text document."u8.ToArray(), "notes.nc"));
    }

    [Fact]
    public void GcodeContentAndBudgetAreValidatedBeforeAcceptance()
    {
        var bytes = Encoding.ASCII.GetBytes(SimulationSession.Sample);
        var imported = ImportValidator.ValidateArtwork(bytes, "program.pdf");
        Assert.Equal(ImportKind.Gcode, imported.Kind);
        Assert.Equal(bytes, imported.Bytes);
        var bom = Encoding.UTF8.GetPreamble().Concat(bytes).ToArray();
        Assert.Equal(bytes, ImportValidator.ValidateArtwork(bom, "program").Bytes);
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork([0xff, 0, 1], "fake.nc"));
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork(new byte[4_000_001], "big.nc"));
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork("G21 G90\nM5\nG2 X1 Y1 I1\nM5"u8.ToArray(), "arc.nc"));
    }

    [Fact]
    public void SvgAndProfileMustContainExpectedDocuments()
    {
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg'/>";
        Assert.Equal(ImportKind.Svg, ImportValidator.ValidateArtwork(Encoding.UTF8.GetBytes(svg), "vector.txt").Kind);
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(svg)).ToArray();
        Assert.Equal(ImportKind.Svg, ImportValidator.ValidateArtwork(utf16, "vector").Kind);
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork("<html/>"u8.ToArray(), "fake.svg"));
        Assert.Throws<FormatException>(() => ImportValidator.ValidateArtwork("<svg><script/></svg>"u8.ToArray(), "fake.txt"));
        Assert.Equal(ImportKind.DeviceProfile, ImportValidator.ValidateDeviceProfile("{}"u8.ToArray(), "preset.conf").Kind);
        Assert.Throws<FormatException>(() => ImportValidator.ValidateDeviceProfile("[]"u8.ToArray(), "profile.json"));
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new SKBitmap(8, 8);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
