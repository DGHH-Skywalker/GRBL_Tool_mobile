using Android.Views;
using Android.Widget;
using LaserMobile.Cam;
using LaserMobile.Domain;
using LaserMobile.Imaging.Skia;
using System.Globalization;
namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    private readonly List<View> artworkFormRows = [];
    private CheckBox showTravel = null!, automaticThreshold = null!;
    private EditText threshold = null!;
    private Button contourChoice = null!;
    private TextView powerCaption = null!, programHint = null!;
    private LinearLayout generationForm = null!;
    private bool keyboardActive;
    private ImportKind? artworkKind;

    private LinearLayout CompactRow(LinearLayout parent)
    { var row = Row(parent); artworkFormRows.Add(row); return row; }
    private EditText CompactNumber(LinearLayout row, string caption, string title, string value, string key)
    {
        var cell = Column();
        var layout = new LinearLayout.LayoutParams(0, -2, 1); layout.SetMargins(Dp(3), 0, Dp(3), Dp(4)); row.AddView(cell, layout);
        var input = Number(cell, title, value, key);
        input.TextSize = 14;
        input.Background = Surface(QuietColor, 14);
        input.SetTextColor(TextColor);
        input.SetPadding(Dp(12), 0, Dp(6), 0);
        var label = (TextView)cell.GetChildAt(0)!;
        label.Text = caption; label.TextSize = 10; label.SetPadding(Dp(4), 0, 0, Dp(2)); label.SetTextColor(SecondaryText);
        if (key == "power") powerCaption = label;
        return input;
    }
    private void UpdateArtworkKeyboard(bool keyboard)
    {
        keyboardActive = keyboard;
        View? focusRow = null;
        foreach (var row in artworkFormRows)
            for (View? focus = CurrentFocus; focus is not null; focus = focus.Parent as View)
                if (ReferenceEquals(row, focus)) { focusRow = row; break; }
        foreach (var row in artworkFormRows)
        {
            bool hidden = keyboard && focusRow is not null && row != focusRow;
            if (row is LinearLayout group && row.Parent == generationForm)
                hidden |= !Enumerable.Range(0, group.ChildCount).Any(i => group.GetChildAt(i)?.Visibility == ViewStates.Visible);
            row.Visibility = hidden ? ViewStates.Gone : ViewStates.Visible;
        }
    }

    private void BuildImageLimits(LinearLayout parent)
    {
        var row = CompactRow(parent);
        imageMaxWidth = CompactNumber(row, "最大宽 mm", "最大图像宽度 mm", "40", "imageMaxWidth");
        imageMaxHeight = CompactNumber(row, "最大高 mm", "最大图像高度 mm", "40", "imageMaxHeight");
        row = CompactRow(parent);
        pixelMaxWidth = CompactNumber(row, "像素宽 px", "最大处理宽度 px", "1000", "pixelMaxWidth");
        pixelMaxHeight = CompactNumber(row, "像素高 px", "最大处理高度 px", "1000", "pixelMaxHeight");
    }

    private void BuildArtworkForms(LinearLayout parameters)
    {
        programHint = Label(parameters, "G-code 文件使用原有路径、进给和功率。导入图片后可设置生成方式。", 14, 4);
        generationForm = Column();
        parameters.AddView(generationForm, new LinearLayout.LayoutParams(-1, -2));
        var row = CompactRow(generationForm);
        algorithmButton = Button(row, AlgorithmNames[(int)generationMode], OpenAlgorithms);
        algorithmButton.ContentDescription = "选择生成方式";
        contourChoice = Button(row, OpenCvContours.Name(contourProfile), () =>
        {
            Choices("轮廓策略", ["智能识别", "照片细节", "图文保真", "局部阈值"], index =>
            {
                contourProfile = (ContourProfile)index;
                contourChoice.Text = OpenCvContours.Name(contourProfile);
                RefreshAlgorithmFields();
                InvalidateDraft();
                return Task.CompletedTask;
            }, (int)contourProfile);
            return Task.CompletedTask;
        });
        contourChoice.ContentDescription = "选择轮廓策略";
        row = CompactRow(generationForm);
        artWidth = CompactNumber(row, "加工宽 mm", "加工宽度 mm", "30", "artWidth");
        feed = CompactNumber(row, "速度 mm/min", "加工进给 mm/min", "600", "feed");
        power = CompactNumber(row, "功率 S", "加工最大功率 S", "100", "power");
        power.TextChanged += (_, _) => RefreshArtworkPower();
        row = CompactRow(generationForm);
        spacing = CompactNumber(row, "光栅行距 mm", "光栅行距 mm", "0.15", "spacing");
        gamma = CompactNumber(row, "Gamma", "Gamma", "1", "gamma");
        threshold = CompactNumber(row, "二值阈值", "二值阈值（0–255）", "128", "threshold");
        row = CompactRow(generationForm);
        contourSensitivity = CompactNumber(row, "轮廓细节", "轮廓细节（1–10）", "5", "contourSensitivity");
        contourMinimum = CompactNumber(row, "照片去噪 px", "照片去噪长度 px", "8", "contourMinimum");
        row = CompactRow(generationForm);
        invert = Check(row, "反色", preferences.GetBoolean("invert", false)); invert.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(48), 1);
        automaticThreshold = Check(row, "自动阈值", preferences.GetBoolean("automaticThreshold", true)); automaticThreshold.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(48), 1);
        automaticThreshold.CheckedChange += (_, _) => RefreshAlgorithmFields();
        RefreshAlgorithmFields();
    }

    private void RefreshArtworkPower()
    {
        if (artworkKind != source?.Kind) RefreshAlgorithmFields();
        var snap = CurrentSession()?.Snapshot;
        var label = "功率 S";
        if (snap is { Connection: "Connected", MaxPower: > 0 } &&
            double.TryParse(power.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && double.IsFinite(s))
            label += $" · {s / snap.MaxPower.Value:P1}";
        SetLabel(powerCaption, label);
    }

    private bool IsContour => generationMode == GenerationMode.ExperimentalContours;
    private bool IsVector => generationMode == GenerationMode.SvgOutline && source?.Kind == ImportKind.Svg;
    private bool ShowPhotoOptions => IsContour && contourProfile is ContourProfile.Automatic or ContourProfile.Photo;
    private bool ShowAutoThreshold => IsContour && contourProfile != ContourProfile.Photo;
    private bool UsesThreshold => generationMode == GenerationMode.Threshold || (ShowAutoThreshold && !automaticThreshold.Checked);

    private void RefreshAlgorithmFields()
    {
        artworkKind = source?.Kind;
        static ViewStates Shown(bool visible) => visible ? ViewStates.Visible : ViewStates.Gone;
        static void Cell(EditText input, bool show) => ((View)input.Parent!).Visibility = Shown(show);
        programHint.Visibility = Shown(artworkKind == ImportKind.Gcode);
        generationForm.Visibility = Shown(artworkKind != ImportKind.Gcode);
        algorithmButton.Text = AlgorithmNames[(int)EffectiveMode];
        contourChoice.Visibility = Shown(IsContour);
        Cell(spacing, !IsContour && !IsVector);
        Cell(gamma, !IsVector);
        Cell(threshold, UsesThreshold);
        Cell(contourSensitivity, ShowPhotoOptions);
        Cell(contourMinimum, ShowPhotoOptions);
        invert.Visibility = Shown(!IsVector);
        automaticThreshold.Visibility = Shown(ShowAutoThreshold);
        UpdateArtworkKeyboard(keyboardActive);
    }

    private GenerationMode EffectiveMode => generationMode == GenerationMode.SvgOutline && !IsVector ? GenerationMode.Grayscale : generationMode;
    private static RasterMode RasterFor(GenerationMode mode) => Enum.TryParse<RasterMode>(mode.ToString(), out var raster) ? raster : RasterMode.Grayscale;
    private RasterSettings ArtworkSettings() => new(Value(artWidth), IsVector || IsContour ? .15 : Value(spacing),
        Value(feed), Value(power), IsVector ? 1 : Value(gamma), !IsVector && invert.Checked, true,
        RasterFor(EffectiveMode), Threshold: UsesThreshold ? ThresholdValue() : (byte)128);
    private ContourSettings ArtworkContours() => new(ShowPhotoOptions ? Value(contourSensitivity) : 5,
        ShowPhotoOptions ? Value(contourMinimum) : 8, AdaptiveThreshold: automaticThreshold.Checked, Profile: contourProfile);
    private byte ThresholdValue()
    {
        double value = Value(threshold);
        if (value != Math.Truncate(value) || value is < 0 or > 255) throw new ArgumentException("二值阈值需为 0–255 的整数");
        return (byte)value;
    }
}
