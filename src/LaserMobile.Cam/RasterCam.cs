// Horizontal segments adapted from arkypita/LaserGRBL GrblFile.cs,
// 1f9337b3af27133f8b1696e41cc110f2af74d04f. Copyright (c) 2016-2021 Diego Settimi.
// SPDX-License-Identifier: GPL-3.0-or-later
// Mobile changes: byte samples, signed value-type segments and a reusable row buffer.
using System.Text;
using LaserMobile.Domain;
using LaserMobile.Grbl;
namespace LaserMobile.Cam;

public enum RasterMode { Grayscale, Threshold, FloydSteinberg, Atkinson, Burkes, Jarvis, Stucki, Sierra2, Sierra3, SierraLite }
public sealed record RasterSettings(double WidthMillimeters, double LineSpacing, double Feed, double Power, double Gamma = 1, bool Invert = false, bool Bidirectional = true, RasterMode Mode = RasterMode.Grayscale, double? HeightMillimeters = null, byte Threshold = 128);
public static class RasterCam
{
    // GrblFile.ColorSegment + XSegment: advance in integer pixels, including white runs.
    private readonly record struct XSegment(int Color, int PixelLength)
    {
        public XSegment(int col, int len, bool rev) : this(col, rev ? -len : len) { }
    }

    // Port of the horizontal branch of GrblFile.GetSegments. Row separators and
    // unidirectional returns are handled by explicit rapid positioning in Generate.
    private static void GetSegments(ReadOnlySpan<byte> row, bool reverse, List<XSegment> rv,
        RasterSettings settings, CancellationToken token)
    {
        rv.Clear();
        int prevCol = -1;
        int len = -1;
        for (int j = reverse ? row.Length - 1 : 0; reverse ? j >= 0 : j < row.Length; j += reverse ? -1 : 1)
        {
            if ((j & 4095) == 0) token.ThrowIfCancellationRequested();
            ExtractSegment(row[j], reverse, ref len, ref prevCol, rv, settings);
        }
        rv.Add(new XSegment(prevCol, len + 1, reverse)); // close last segment
    }

    private static void ExtractSegment(byte light, bool reverse, ref int len, ref int prevCol,
        List<XSegment> rv, RasterSettings settings)
    {
        len++;
        int col = LaserGrblImageMath.Power(light, settings.Power, settings.Mode, settings.Threshold);
        if (prevCol == -1)
            prevCol = col;

        if (prevCol != col)
        {
            rv.Add(new XSegment(prevCol, len, reverse));
            len = 0;
        }

        prevCol = col;
    }

    public static ProgramAnalysis Generate(byte[] luminance, int width, int height, RasterSettings settings, JobLimits limits, CancellationToken token = default)
    {
        limits.Validate();
        if (width < 1 || height < 1 || (long)width * height > 1_000_000 || luminance.Length != width * height) throw new ArgumentException("图像采样预算超限");
        if (!double.IsFinite(settings.WidthMillimeters) || settings.WidthMillimeters <= 0 || settings.WidthMillimeters > limits.Width || !double.IsFinite(settings.LineSpacing) || settings.LineSpacing is < 0.05 or > 2 || !double.IsFinite(settings.Gamma) || settings.Gamma is < 0.1 or > 5 || !double.IsFinite(settings.Feed) || settings.Feed <= 0 || settings.Feed > limits.MaxFeed || !double.IsFinite(settings.Power) || settings.Power <= 0 || settings.Power > limits.MaxPower) throw new ArgumentException("转换参数超限");
        if (settings.HeightMillimeters is { } requestedHeight && (!double.IsFinite(requestedHeight) || requestedHeight <= 0 || requestedHeight > limits.Height)) throw new ArgumentException("图像高度超出工作区域");
        var values = LaserGrblImageMath.Tone(luminance, settings.Gamma, settings.Invert, token);
        if (settings.Mode is not (RasterMode.Grayscale or RasterMode.Threshold)) Diffusion.Apply(values, width, height, settings.Mode, token);
        var result = new StringBuilder("G21 G90 G54 G17 G94\nM5\n");
        double pitch = settings.WidthMillimeters / width; bool anyBurn = false;
        var segments = new List<XSegment>();
        for (int row = 0; row < height; row++)
        {
            token.ThrowIfCancellationRequested();
            bool reverse = settings.Bidirectional && row % 2 == 1;
            double y = settings.HeightMillimeters is { } physicalHeight ? row * physicalHeight / Math.Max(1, height - 1) : row * settings.LineSpacing;
            if (y > limits.Height) throw new ArgumentException("图像高度超出工作区域");
            GetSegments(values.AsSpan(row * width, width), reverse, segments, settings, token);
            bool positioned = false;
            int cumX = reverse ? width : 0;
            foreach (var segment in segments)
            {
                token.ThrowIfCancellationRequested();
                int start = cumX;
                cumX += segment.PixelLength;
                if (segment.Color > 0)
                {
                    anyBurn = true;
                    double x0 = start * pitch, x1 = cumX * pitch;
                    if (!positioned)
                    {
                        result.AppendLine(FormattableString.Invariant($"M5\nG0 X{x0:0.###} Y{y:0.###}\nM4 S0")); positioned = true;
                    }
                    result.AppendLine(FormattableString.Invariant($"G1 X{x1:0.###} Y{y:0.###} S{segment.Color} F{settings.Feed:0.###}"));
                }
                else positioned = false; // OptimizeLine2Line: collapse all consecutive white runs into the next G0.
            }
        }
        if (!anyBurn) throw new FormatException("图像处理后没有雕刻内容，请调整阈值或反色");
        result.AppendLine("M5");
        return GcodeProgram.Prepare(result.ToString(), limits);
    }
    public static ProgramAnalysis Frame(ProgramAnalysis job, double feed, JobLimits limits)
    {
        var s = FormattableString.Invariant($"G21\nG90\nM5\nG0 X{job.MinX:0.###} Y{job.MinY:0.###}\nG1 X{job.MaxX:0.###} Y{job.MinY:0.###} F{feed:0.###}\nG1 X{job.MaxX:0.###} Y{job.MaxY:0.###}\nG1 X{job.MinX:0.###} Y{job.MaxY:0.###}\nG1 X{job.MinX:0.###} Y{job.MinY:0.###}\nM5\n");
        return GcodeProgram.Prepare(s, limits);
    }
}
