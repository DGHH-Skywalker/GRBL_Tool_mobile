using Android.Views;
using Android.Widget;
using LaserMobile.Cam;
using LaserMobile.Domain;
using LaserMobile.Imaging.Skia;
using SkiaSharp;
using System.Globalization;

namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    // Only compressed results for the current artwork survive closing the picker.
    private sealed record SampleSettings(double Gamma, bool Invert, byte Threshold, ContourSettings Contour);
    private SampleSettings? sampleSettings;
    private WeakReference<byte[]>? sampleSource;
    private readonly Dictionary<GenerationMode, byte[]> samples = [];

    private Task OpenAlgorithms()
    {
        var screen = OpenPanel("选择生成方式");
        long revision = panelRevision;
        var input = source;
        var grid = Column();
        screen.AddView(grid, new LinearLayout.LayoutParams(-1, 0, 1));
        var targets = new Dictionary<GenerationMode, ImageView>();
        var row = default(LinearLayout);
        for (int i = 0; i < AlgorithmNames.Length; i++)
        {
            if (i % 3 == 0)
            {
                row = Row(grid);
                row.LayoutParameters = new LinearLayout.LayoutParams(-1, 0, 1);
            }
            var mode = (GenerationMode)i;
            bool enabled = mode != GenerationMode.SvgOutline || input?.Kind == ImportKind.Svg;
            var tile = Column();
            tile.Background = Surface(mode == EffectiveMode ? Accent : QuietColor, 14);
            tile.SetPadding(Dp(5), Dp(5), Dp(5), Dp(3));
            tile.ContentDescription = AlgorithmNames[i];
            tile.Focusable = true;
            var layout = new LinearLayout.LayoutParams(0, -1, 1);
            layout.SetMargins(Dp(3), Dp(3), Dp(3), Dp(3));
            row!.AddView(tile, layout);
            var image = new ImageView(this) { Background = Surface("#FFFFFF", 10), ClipToOutline = true };
            tile.AddView(image, new LinearLayout.LayoutParams(-1, 0, 1));
            var label = Label(tile, AlgorithmNames[i], 10, 2);
            label.Gravity = GravityFlags.Center;
            if (mode == EffectiveMode) label.SetTextColor(Android.Graphics.Color.White);
            if (!enabled)
            {
                tile.Enabled = false;
                tile.Alpha = .55f;
                image.Visibility = ViewStates.Gone;
                tile.SetGravity(GravityFlags.Center);
                continue;
            }
            tile.Click += (_, _) =>
            {
                if (revision != panelRevision) return;
                ClosePanel();
                generationMode = mode;
                RefreshAlgorithmFields();
                InvalidateDraft();
            };
            targets.Add(mode, image);
        }
        Button(screen, "返回", () => { ClosePanel(); return Task.CompletedTask; });
        if (input is { Kind: ImportKind.Bitmap or ImportKind.Svg })
            _ = PopulateSamples(input, targets, revision);
        else foreach (var image in targets.Values) image.Visibility = ViewStates.Gone;
        return Task.CompletedTask;
    }

    private async Task PopulateSamples(ValidatedImport input, Dictionary<GenerationMode, ImageView> targets, long revision)
    {
        static double Read(EditText box, double min, double max, double fallback) =>
            double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max ? v : fallback;
        var settings = new SampleSettings(Read(gamma, .1, 5, 1), invert.Checked, (byte)Read(threshold, 0, 255, 128),
            new(Read(contourSensitivity, 1, 10, 5), Read(contourMinimum, 2, 1000, 8),
                AdaptiveThreshold: automaticThreshold.Checked, Profile: contourProfile));
        if (sampleSource is null || !sampleSource.TryGetTarget(out var bytes) || bytes != input.Bytes || settings != sampleSettings)
        {
            samples.Clear();
            sampleSource = new(input.Bytes);
            sampleSettings = settings;
        }
        var sample = input;
        // Reuse the bounded 256 px preview rather than decoding a full-size PNG for every tile.
        if (sourceThumbnail is { } thumbnail && input.Kind == ImportKind.Bitmap && targets.Keys.Any(mode => !samples.ContainsKey(mode)))
        {
            try
            {
                using var snapshot = SKImage.FromBitmap(thumbnail);
                sample = await Task.Run(() =>
                {
                    using var png = snapshot.Encode(SKEncodedImageFormat.Png, 100);
                    return input with { Bytes = png.ToArray() };
                });
            }
            catch (Exception)
            {
                if (!IsDestroyed && revision == panelRevision)
                    foreach (var image in targets.Values) image.Visibility = ViewStates.Gone;
                return;
            }
        }
        foreach (var (mode, image) in targets)
        {
            if (revision != panelRevision || IsDestroyed || source != input) return;
            try
            {
                if (!samples.TryGetValue(mode, out var png))
                {
                    png = await Task.Run(() => RenderSample(sample, mode, settings));
                    if (revision != panelRevision || IsDestroyed || source != input) return;
                    samples[mode] = png;
                }
                using var bitmap = Android.Graphics.BitmapFactory.DecodeByteArray(png, 0, png.Length);
                image.SetImageBitmap(bitmap);
            }
            catch (Exception)
            {
                if (revision != panelRevision || IsDestroyed) return;
                // An empty mask or unsupported SVG can still be selected for editing.
                image.Visibility = ViewStates.Gone;
            }
        }
    }

    private static byte[] RenderSample(ValidatedImport input, GenerationMode mode, SampleSettings settings)
    {
        const int side = 64;
        var raster = new RasterSettings(16, .25, 300, 255, settings.Gamma, settings.Invert, Mode: RasterFor(mode), Threshold: settings.Threshold);
        var result = ArtworkImporter.ConvertDetailed(input.Bytes, input.Kind, raster, new(16, 16, 300, 255),
            mode == GenerationMode.SvgOutline, CancellationToken.None, options: new(side, side, 16, 16),
            contours: mode == GenerationMode.ExperimentalContours ? settings.Contour : null);
        using var bitmap = new SKBitmap(side * 2, side * 2);
        using var canvas = new SKCanvas(bitmap);
        if (mode is GenerationMode.ExperimentalContours or GenerationMode.SvgOutline)
            DrawFit(canvas, result.Analysis, bitmap.Width, bitmap.Height, 4);
        else
        {
            canvas.Clear(SKColors.White);
            var info = result.Image;
            float scale = (float)(120 / Math.Max(info.WidthMillimeters, info.HeightMillimeters));
            canvas.Translate((128 - scale * (float)info.WidthMillimeters) / 2, (128 + scale * (float)info.HeightMillimeters) / 2);
            canvas.Scale(scale, -scale);
            using var pen = new SKPaint { StrokeWidth = (float)info.HeightMillimeters / Math.Max(1, info.HeightPixels - 1) };
            foreach (var move in result.Analysis.Segments)
            {
                if (move.Power <= 0 || move.Rapid) continue;
                byte tone = (byte)(255 - move.Power);
                pen.Color = new SKColor(tone, tone, tone);
                canvas.DrawLine((float)move.X1, (float)move.Y1, (float)move.X2, (float)move.Y2, pen);
            }
        }
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
