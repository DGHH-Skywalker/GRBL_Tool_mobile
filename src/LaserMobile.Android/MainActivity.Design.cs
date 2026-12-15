using ColorStateList = Android.Content.Res.ColorStateList;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using LaserMobile.AndroidApp.Services;
using LaserMobile.Application;
using LaserMobile.Domain;
using LaserMobile.Grbl;
using LaserMobile.Imaging.Skia;
using SkiaSharp;
using SkiaSharp.Views.Android;

namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    private const int DevicePage = 0, ArtworkPage = 1, ProcessPage = 2, HistoryPage = 3, SettingsPage = 4;
    private const string Accent = "#0A59F7";
    private string PageColor => Dark ? "#121316" : "#FCFCFC";
    private string CardColor => Dark ? "#222429" : "#FFFFFF";
    private string QuietColor => Dark ? "#30333A" : "#F1F3F5";
    private string ActionColor => Dark ? "#92B7FF" : Accent;
    private Color TextColor => Color.ParseColor(Dark ? "#F2F3F5" : "#E5000000");
    private Color SecondaryText => Color.ParseColor(Dark ? "#B9BEC9" : "#626973");
    private Typeface? regularFont, mediumFont, boldFont;
    private Typeface UiFont => regularFont ??= LoadFont("Regular");
    private Typeface MediumFont => mediumFont ??= LoadFont("Medium");
    private Typeface BoldFont => boldFont ??= LoadFont("Bold");

    private Typeface LoadFont(string weight) => Typeface.CreateFromAsset(Assets!, $"fonts/HarmonyOS_Sans_SC_{weight}.ttf")!;
    private Button processConnection = null!, homeImport = null!;
    private LinearLayout processMetadata = null!;
    private TextView processName = null!, processDetail = null!, processHint = null!;
    private LinearLayout processControls = null!, processOperations = null!;
    private SKBitmap? sourceThumbnail;
    private readonly SemaphoreSlim thumbnailWork = new(2);

    private static int[] DisabledState => [-Android.Resource.Attribute.StateEnabled];

    private LinearLayout Column()
    {
        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        column.SetClipChildren(false);
        column.SetClipToPadding(false);
        return column;
    }

    private FrameLayout UnclippedFrame()
    {
        var frame = new FrameLayout(this);
        frame.SetClipChildren(false);
        frame.SetClipToPadding(false);
        return frame;
    }

    private GradientDrawable Surface(string color, int radius = 18)
    {
        var drawable = new GradientDrawable();
        drawable.SetColor(Color.ParseColor(color));
        drawable.SetCornerRadius(Dp(radius));
        return drawable;
    }

    private GradientDrawable Card(int radius = 18)
    {
        var background = Surface(CardColor, radius);
        background.SetStroke(Dp(1), Color.ParseColor(Dark ? "#36383D" : "#F7F8F9"));
        return background;
    }

    private void StyleButton(Button button, bool primary)
    {
        var background = new StateListDrawable();
        background.AddState(DisabledState, Surface(Dark ? "#303238" : "#E7E9ED", 20));
        background.AddState([], Surface(primary ? Accent : QuietColor, 20));
        button.Background = new RippleDrawable(ColorStateList.ValueOf(Color.ParseColor("#260A59F7")), background, Surface("#FFFFFF", 20));
        button.SetTextColor(new ColorStateList([DisabledState, []],
            [SecondaryText.ToArgb(), Color.ParseColor(primary ? "#FFFFFF" : ActionColor).ToArgb()]));
        button.Typeface = MediumFont;
        button.StateListAnimator = null;
        button.Elevation = 0;
        button.SetAllCaps(false);
        button.SetIncludeFontPadding(false);
        button.SetPadding(Dp(8), 0, Dp(8), 0);
        button.Gravity = GravityFlags.Center;
    }

    private void Gap(LinearLayout parent, int height) => parent.AddView(new Space(this), new LinearLayout.LayoutParams(1, Dp(height)));

    private void AddPageTitle(LinearLayout page, string title, int gutter = 24)
    {
        page.SetPadding(Dp(gutter), 0, Dp(gutter), 0);
        var heading = Label(page, title, 28, 1);
        heading.Typeface = BoldFont;
        heading.Gravity = GravityFlags.Center;
        heading.LayoutParameters = new LinearLayout.LayoutParams(-1, Dp(62));
    }

    private void BuildNotice(FrameLayout host)
    {
        statusBar = Column();
        statusBar.Orientation = Orientation.Horizontal;
        statusBar.SetGravity(GravityFlags.CenterVertical);
        statusBar.Elevation = Dp(6);
        statusBar.SetPadding(Dp(4), Dp(2), Dp(4), Dp(2));
        host.AddView(statusBar, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Top)
        { LeftMargin = Dp(16), RightMargin = Dp(16), TopMargin = Dp(8) });
        statusBar.Visibility = ViewStates.Gone;
        status = Label(statusBar, "", 13, 3);
        status.LayoutParameters = new LinearLayout.LayoutParams(0, -2, 1);
        status.SetPadding(Dp(12), Dp(8), Dp(4), Dp(8));
        status.Click += (_, _) => { if (status.Text is { Length: > 0 } message) ShowPagedText("详细信息", message); };
        noticeClose = Button(statusBar, "×", () => { ClearNotice(); return Task.CompletedTask; });
        noticeClose.ContentDescription = "收起提示";
        noticeClose.LayoutParameters = new LinearLayout.LayoutParams(Dp(48), Dp(48));
    }

    private void BuildDock()
    {
        bottomNavigation = Row(root);
        bottomNavigation.ContentDescription = "底部导航";
        bottomNavigation.Background = Card(100);
        bottomNavigation.Elevation = Dp(4);
        bottomNavigation.SetPadding(Dp(12), 0, Dp(12), 0);
        bottomNavigation.LayoutParameters = new LinearLayout.LayoutParams(-1, Dp(54))
        {
            LeftMargin = Dp(16), RightMargin = Dp(16)
        };
        (int Page, string Name, int Icon)[] destinations =
        [
            (ProcessPage, "加工", Resource.Drawable.ic_process),
            (DevicePage, "设备连接", Resource.Drawable.ic_connection),
            (ArtworkPage, "图像处理", Resource.Drawable.ic_gallery),
            (SettingsPage, "软件设置", Resource.Drawable.ic_settings)
        ];
        foreach (var (destination, name, iconId) in destinations)
        {
            var button = Button(bottomNavigation, name, () => { ShowPage(destination); return Task.CompletedTask; });
            button.ContentDescription = "导航 · " + name;
            button.LayoutParameters = new LinearLayout.LayoutParams(0, -1, 1);
            button.TextSize = 10;
            var icon = GetDrawable(iconId)!.Mutate();
            icon.SetBounds(0, 0, Dp(24), Dp(24));
            button.SetCompoundDrawables(null, icon, null, null);
            button.CompoundDrawablePadding = Dp(2);
            dockButtons.Add(destination, button);
        }
    }

    private void SetDockSelection(Button button, bool selectedTab)
    {
        var color = selectedTab ? Color.ParseColor(ActionColor) : TextColor;
        button.Background = new RippleDrawable(ColorStateList.ValueOf(Color.ParseColor("#180A59F7")), null, Surface("#FFFFFF", 26));
        button.SetTextColor(color);
        button.SetPadding(0, Dp(8), 0, Dp(6));
        button.GetCompoundDrawables()?[1]?.SetTint(color);
        button.Selected = selectedTab;
    }

    private void BuildJob()
    {
        var page = pages[ProcessPage];
        var host = UnclippedFrame();
        host.SetPadding(Dp(32), 0, Dp(32), 0);
        page.AddView(host, new LinearLayout.LayoutParams(-1, 0, 1));
        var content = Column();
        host.AddView(content, new FrameLayout.LayoutParams(-1, Dp(498), GravityFlags.Center));
        host.LayoutChange += (_, _) =>
        {
            int height = Math.Min(Dp(498), host.Height);
            if (height > 0 && content.LayoutParameters!.Height != height)
            {
                content.LayoutParameters = new FrameLayout.LayoutParams(-1, height, GravityFlags.Center);
            }
        };
        var metadata = processMetadata = Row(content);
        metadata.Focusable = true;
        metadata.Click += (_, _) =>
        {
            ShowPage(ArtworkPage);
            artworkTabs(0);
        };
        metadata.Background = new RippleDrawable(ColorStateList.ValueOf(Color.ParseColor("#170A59F7")), Card(), null);
        metadata.Elevation = Dp(3);
        metadata.LayoutParameters = new LinearLayout.LayoutParams(-1, Dp(48));
        metadata.SetPadding(Dp(12), 0, Dp(8), 0);
        AddIcon(metadata, Resource.Drawable.ic_file, 24, TextColor);
        var captions = Column();
        metadata.AddView(captions, new LinearLayout.LayoutParams(0, -2, 1) { LeftMargin = Dp(12) });
        processName = Label(captions, "尚未导入作品", 14, 1);
        processName.Typeface = MediumFont;
        processName.SetPadding(0, 0, 0, 0);
        processDetail = Label(captions, "从图库或历史记录导入", 12, 1);
        processDetail.SetPadding(0, Dp(2), 0, 0);
        processDetail.SetTextColor(SecondaryText);
        AddIcon(metadata, Resource.Drawable.ic_next, 16, SecondaryText);
        Gap(content, 19);
        var previewCard = new FrameLayout(this) { Background = Card(), ClipToOutline = true, Elevation = Dp(3) };
        content.AddView(previewCard, new LinearLayout.LayoutParams(-1, 0, 1));
        jobCanvas = new PreviewSurface(this, () => runningPreview is not null || HasPreview) { ContentDescription = "任务路径" };
        previewCard.AddView(jobCanvas, new FrameLayout.LayoutParams(-1, -1));
        jobCanvas.PaintSurface += (_, e) => DrawPreview(jobCanvas, e);
        processHint = new TextView(this) { Text = "作品预览", TextSize = 16, Gravity = GravityFlags.Center, Typeface = UiFont };
        processHint.SetTextColor(SecondaryText);
        previewCard.AddView(processHint, new FrameLayout.LayoutParams(-1, -1));
        var previewActions = Column();
        previewCard.AddView(previewActions, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Bottom | GravityFlags.Right));
        var fit = Button(previewActions, "适合屏幕", () => { jobCanvas.Fit(); return Task.CompletedTask; });
        fit.ContentDescription = "首页预览适合屏幕";
        previewActions.Visibility = ViewStates.Gone;
        jobCanvas.ViewportChanged += () => previewActions.Visibility = jobCanvas.IsFitted ? ViewStates.Gone : ViewStates.Visible;
        Gap(content, 20);
        var first = processIdle = Row(content);
        homeImport = Button(first, "导入图片", ChooseImport);
        startButton = Button(first, "开始加工", StartFromHome, primary: true);
        HomePair(homeImport, startButton);
        var operations = processOperations = Row(content);
        operations.Visibility = ViewStates.Gone;
        Gap(content, 14);
        var second = Row(content);
        processConnection = Button(second, "USB\n未连接", () => { ShowPage(DevicePage); deviceTabs(0); return Task.CompletedTask; });
        // The two-line connection label is part of the 66 dp card.
        processConnection.SetSingleLine(false);
        processConnection.SetMaxLines(2);
        var usb = GetDrawable(Resource.Drawable.ic_connection)!.Mutate();
        usb.SetBounds(0, 0, Dp(24), Dp(24));
        usb.SetTint(Color.ParseColor(ActionColor));
        processConnection.SetCompoundDrawables(usb, null, null, null);
        processConnection.SetPadding(Dp(20), 0, Dp(20), 0);
        var settings = Button(second, "参数设置", () => { ShowPage(ArtworkPage); artworkTabs(1); return Task.CompletedTask; });
        HomePair(processConnection, settings);
        processControls = Column();
        processControls.Visibility = ViewStates.Gone;
        processControls.Background = Surface(Dark ? "#F0222429" : "#F5FFFFFF", 14);
        processControls.SetPadding(Dp(10), Dp(2), Dp(10), Dp(8));
        previewCard.AddView(processControls, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Bottom));
        previewActions.BringToFront();
        processControls.LayoutChange += (_, _) =>
        {
            if (previewActions.LayoutParameters is FrameLayout.LayoutParams layout &&
                layout.BottomMargin != processControls.Height)
            {
                layout.BottomMargin = processControls.Height;
                previewActions.LayoutParameters = layout;
            }
        };
        executionText = Label(processControls, "", 12, 2);
        jobProgress = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal) { Max = 1000 };
        processControls.AddView(jobProgress, new LinearLayout.LayoutParams(-1, Dp(4)));

        cancelButton = Button(operations, "取消加工", async () =>
        {
            var session = Session();
            var execution = session.Snapshot.Execution?.ExecutionId ?? Guid.Empty;
            if (await Ask("取消加工", "发送保持并复位控制器，结束当前执行？")) await session.Cancel(execution);
        });
        pauseButton = Button(operations, "暂停", () =>
        {
            var session = Session();
            return session.Pause(session.Snapshot.Execution?.ExecutionId ?? Guid.Empty);
        }, primary: true);
        resumeButton = Button(operations, "继续", async () =>
        {
            var session = Session();
            var execution = session.Snapshot.Execution?.ExecutionId ?? Guid.Empty;
            if (await Ask("继续加工", "确认当前现场状态允许继续？")) await session.Resume(execution, true);
        }, primary: true);
        HomePair(cancelButton, pauseButton);
        resumeButton.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(66), 1) { LeftMargin = Dp(8) };
        resumeButton.TextSize = 16;
        resumeButton.Elevation = Dp(3);
        jobSummary = processDetail;
    }

    private void HomePair(Button left, Button right)
    {
        left.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(66), 1) { RightMargin = Dp(8) };
        right.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(66), 1) { LeftMargin = Dp(8) };
        left.TextSize = right.TextSize = 16;
        left.Elevation = Dp(3);
        right.Elevation = Dp(3);
    }

    private async Task StartFromHome()
    {
        if (source is null || importing || converting || pendingImport is not null) return;
        if (!draft.IsCurrent || selected is null) { await Prepare(); return; }
        await StartSelected(false);
    }

    private void AddImportSource(LinearLayout screen, string label, int iconId, Func<Task> open)
    {
        var button = Button(screen, label, async () => { ClosePanel(); await open(); }, primary: true);
        button.LayoutParameters = new LinearLayout.LayoutParams(-1, Dp(54))
        { LeftMargin = Dp(21), RightMargin = Dp(21), TopMargin = Dp(3), BottomMargin = Dp(3) };
        button.TextSize = 16;
        var icon = GetDrawable(iconId)!.Mutate();
        icon.SetBounds(0, 0, Dp(24), Dp(24));
        icon.SetTint(Color.White);
        button.SetCompoundDrawables(icon, null, null, null);
        button.SetPadding(Dp(28), 0, Dp(52), 0);
    }

    private static SKBitmap DecodeSourceThumbnail(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new FormatException("图片内容无效");
        var size = ImageSizing.FitPixels(codec.Info.Width, codec.Info.Height, 256, 256);
        using var decoded = ImageSizing.Decode(codec, size.Width, size.Height);
        using var image = SKImage.FromBitmap(decoded);
        var thumbnail = new SKBitmap(size.Width, size.Height);
        using var canvas = new SKCanvas(thumbnail);
        canvas.DrawImage(image, new SKRect(0, 0, size.Width, size.Height), new SKSamplingOptions(SKFilterMode.Linear));
        return thumbnail;
    }

    private void BuildSettings()
    {
        var page = pages[SettingsPage];
        AddPageTitle(page, "软件设置", 18);
        var appearance = SettingsGroup(page);
        Setting(appearance, "外观", AppearanceOptions[Appearance], ChooseAppearance);
        Setting(appearance, "减少动效", ReduceMotion ? "已开启" : "已关闭", value =>
        {
            bool reduce = !ReduceMotion;
            preferences.Edit()!.PutBoolean("reduceMotion", reduce)!.Apply();
            value.Text = reduce ? "已开启" : "已关闭";
        });

        var limits = Column();
        BuildImageLimits(limits);
        var work = SettingsGroup(page);
        Setting(work, "图像大小", "尺寸与像素上限", _ => ShowImageLimits(limits));
        Setting(work, "图像与加工参数", "生成方式", _ => { ShowPage(ArtworkPage); artworkTabs(1); });
        Setting(work, "历史记录", "作品与执行", _ => ShowPage(HistoryPage));

        Setting(work, "存储管理", "任务文件与缓存", _ => ShowStorage());
        var info = SettingsGroup(page);
        Setting(info, "设备诊断", "USB 与控制器", _ => { ShowPage(DevicePage); deviceTabs(3); });
        Setting(info, "关于", "1.0.0 Preview 1", _ => ShowPagedText("GRBL Tool Mobile 0.10.0",
            "1.0.0 Preview 1\n\nHarmonyOS Sans SC\n© 2021 Huawei Device Co., Ltd.\nGPL-3.0-or-later\nOpenCV / OpenCvSharp / Sdcb：Apache-2.0\nUSBSerialForAndroid / SkiaSharp / Svg.Skia：MIT\nClipper2：Boost-1.0\nCyotek：MIT"));
    }

    private void Setting(LinearLayout group, string title, string detail, Action<TextView> open)
    {
        if (group.ChildCount > 0)
        {
            var line = new View(this);
            line.SetBackgroundColor(Color.ParseColor(QuietColor));
            group.AddView(line, new LinearLayout.LayoutParams(-1, 1) { LeftMargin = Dp(16), RightMargin = Dp(16) });
        }
        var row = Row(group);
        row.LayoutParameters = new LinearLayout.LayoutParams(-1, Dp(48));
        row.Background = TransparentButton();
        row.SetPadding(Dp(16), 0, Dp(12), 0);
        row.ContentDescription = title;
        row.Focusable = true;
        var name = Label(row, title, 15, 1);
        name.Typeface = MediumFont;
        name.LayoutParameters = new LinearLayout.LayoutParams(-2, -2);
        var value = Label(row, detail, 12, 1);
        value.Gravity = GravityFlags.End;
        value.SetTextColor(SecondaryText);
        value.LayoutParameters = new LinearLayout.LayoutParams(0, -2, 1) { LeftMargin = Dp(6), RightMargin = Dp(6) };
        AddIcon(row, Resource.Drawable.ic_next, 16, SecondaryText);
        row.Click += (_, _) => open(value);
    }

    private ImageView AddIcon(LinearLayout row, int resource, int size, Color color)
    {
        var icon = new ImageView(this);
        icon.SetImageResource(resource);
        icon.SetColorFilter(color);
        icon.ImportantForAccessibility = ImportantForAccessibility.No;
        row.AddView(icon, new LinearLayout.LayoutParams(Dp(size), Dp(size)));
        return icon;
    }

    private LinearLayout HistoryCard(LinearLayout parent, string title, string description, StoredJob? job)
    {
        bool current = job is not null && selected?.Id == job.Id;
        var background = Card(18);
        if (current) background.SetStroke(Dp(1), Color.ParseColor(ActionColor));
        var frame = UnclippedFrame();
        frame.Background = background;
        frame.Selected = current;
        int height = Resources!.Configuration!.FontScale > 1.1f ? 122 : 104;
        parent.AddView(frame, new LinearLayout.LayoutParams(-1, Dp(height)) { BottomMargin = Dp(10) });
        var card = Column();
        card.Orientation = Orientation.Horizontal;
        card.SetPadding(Dp(12), Dp(8), Dp(12), Dp(5));
        frame.AddView(card, new FrameLayout.LayoutParams(-1, -1));
        var icon = AddIcon(card, job is null ? Resource.Drawable.ic_history : Resource.Drawable.ic_file, 30, Color.ParseColor(ActionColor));
        icon.LayoutParameters = new LinearLayout.LayoutParams(Dp(52), Dp(56)) { RightMargin = Dp(10) };
        icon.SetScaleType(ImageView.ScaleType.FitCenter);
        if (job is not null) _ = RenderHistoryThumbnail(icon, job);
        var content = Column();
        card.AddView(content, new LinearLayout.LayoutParams(0, -2, 1));
        var heading = Label(content, title, 15, 2);
        heading.Typeface = MediumFont;
        var details = Label(content, description, 12, 1);
        details.SetTextColor(SecondaryText);
        if (current)
        {
            var indicator = Label(content, "已选中", 12, 1);
            indicator.SetTextColor(Color.ParseColor(ActionColor));
        }
        var actions = Column();
        frame.AddView(actions, new FrameLayout.LayoutParams(-1, -1));
        return actions;
    }

    private async Task RenderHistoryThumbnail(ImageView target, StoredJob job)
    {
        await thumbnailWork.WaitAsync();
        try
        {
            if (IsDestroyed || !target.IsAttachedToWindow) return;
            byte[] bytes = await Task.Run(() =>
            {
                var analysis = GcodeProgram.Prepare(job.Content, job.Limits ?? JobLimits.Analysis);
                using var bitmap = new SKBitmap(138, 84);
                using var canvas = new SKCanvas(bitmap);
                DrawFit(canvas, analysis, 138, 84, 6);
                using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                return encoded.ToArray();
            });
            if (IsDestroyed || !target.IsAttachedToWindow) return;
            using var bitmap = BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length);
            target.ClearColorFilter();
            target.SetImageBitmap(bitmap);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IOException)
        {
            // A legacy entry can still be inspected with its generic file icon.
        }
        finally { thumbnailWork.Release(); }
    }

    private RippleDrawable TransparentButton() =>
        new(ColorStateList.ValueOf(Color.ParseColor("#170A59F7")), null, Surface("#FFFFFF", 20));

    private void CompactHistoryAction(Button button)
    {
        button.LayoutParameters = new LinearLayout.LayoutParams(-1, -1);
        button.Background = TransparentButton();
        button.SetPadding(Dp(22), 0, Dp(18), Dp(5));
        button.SetMinHeight(0);
        button.TextSize = 13;
        button.Gravity = GravityFlags.Bottom | GravityFlags.End;
    }

    private static void DrawFit(SKCanvas canvas, ProgramAnalysis analysis, int width, int height, float padding)
    {
        canvas.Clear(SKColors.Transparent);
        if (width <= padding * 2 || height <= padding * 2) return;
        float spanX = (float)Math.Max(.001, analysis.MaxX - analysis.MinX);
        float spanY = (float)Math.Max(.001, analysis.MaxY - analysis.MinY);
        float scale = Math.Min((width - padding * 2) / spanX, (height - padding * 2) / spanY);
        canvas.Translate((width - spanX * scale) / 2, (height + spanY * scale) / 2);
        canvas.Scale(scale, -scale);
        canvas.Translate((float)-analysis.MinX, (float)-analysis.MinY);
        using var paths = new ToolpathPreview(analysis);
        paths.Draw(canvas, new SKRect((float)analysis.MinX - 1, (float)analysis.MinY - 1, (float)analysis.MaxX + 1, (float)analysis.MaxY + 1), scale);
    }
}
