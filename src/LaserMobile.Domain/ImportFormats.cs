namespace LaserMobile.Domain;

public enum ImportKind { Bitmap, Svg, Gcode, DeviceProfile }

public static class ImportFormats
{
    public const int MaximumArtworkBytes = 16_000_000;

    public static int MaximumBytes(ImportKind kind) => kind switch
    {
        ImportKind.Bitmap => MaximumArtworkBytes,
        ImportKind.Svg => 2_000_000,
        ImportKind.Gcode => 4_000_000,
        ImportKind.DeviceProfile => 65_536,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
