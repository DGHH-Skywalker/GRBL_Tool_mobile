using Android.App;
using Android.Content;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using LaserMobile.Domain;
using LaserMobile.Persistence;
using LaserMobile.Imaging.Skia;
using LaserMobile.AndroidApp.Services;
namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    private TextView executionText = null!, positionText = null!, previewHint = null!;
    private Button generateButton = null!;
    private LinearLayout bottomNavigation = null!, libraryCards = null!, historyCards = null!;
    private TextView libraryPage = null!, historyPage = null!;
    private PreviewSurface jobCanvas = null!;
    private int libraryIndex, historyIndex;
    private IReadOnlyList<StoredJob> cachedJobs = [];
    private IReadOnlyList<HistoryEntry> cachedExecutions = [];
    private bool historyLoading, historyReloadPending, historyRenderPending;
    private int historyDataVersion;
    private (int Version, int Page, int Capacity) renderedLibrary = (-1, -1, -1), renderedHistory = (-1, -1, -1);
    private Action<int> artworkTabs = _ => { };
    private readonly Dictionary<int, Button> dockButtons = [];
    private Action<int> deviceTabs = _ => { };
    private Action<bool> historyMode = _ => { };
    private readonly List<LinearLayout> secondaryBars = [];
    private bool importing;
    private enum ImportSource { Gallery, ArtworkFile, DeviceProfile }
    private ImportSource? pendingImport;
    private LinearLayout libraryPager = null!, historyPager = null!;
    private int libraryCardHeight, historyCardHeight;
    private Button libraryPrevious = null!, libraryNext = null!, historyPrevious = null!, historyNext = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        preferences = GetSharedPreferences("settings", FileCreationMode.Private)!;
        library = new JobLibrary(Path.Combine(FilesDir!.AbsolutePath, "jobs"));
        executions = new ExecutionStore(Path.Combine(FilesDir.AbsolutePath, "executions.sqlite"));
        if (DeviceExecutionService.Current is null && SimulationService.Current is null) executions.RecoverInterrupted();
        if (savedInstanceState?.ContainsKey("pendingImportSource") == true)
        { pendingImport = (ImportSource)savedInstanceState.GetInt("pendingImportSource"); pendingImportRequest = savedInstanceState.GetInt("pendingImportRequest"); }
        nextPickerRequest = savedInstanceState?.GetInt("nextPickerRequest", 200) ?? 200;
        if (savedInstanceState?.GetString("pendingExport") is { } file && file == Path.GetFileName(file) && file.StartsWith("export-", StringComparison.Ordinal) && file.EndsWith(".txt", StringComparison.Ordinal))
        { pendingExportFile = Path.Combine(CacheDir!.AbsolutePath, file); pendingExportName = savedInstanceState.GetString("pendingExportName"); pendingExportRequest = savedInstanceState.GetInt("pendingExportRequest"); }
        var windowContent = UnclippedFrame();
        root = Column();
        root.FocusableInTouchMode = true;
        root.SetBackgroundColor(Android.Graphics.Color.ParseColor(PageColor));
        windowContent.AddView(root, new FrameLayout.LayoutParams(-1, -1));
        SetContentView(windowContent);
        Window!.SetSoftInputMode(SoftInput.AdjustResize);
#pragma warning disable CA1422
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) Window.SetDecorFitsSystemWindows(false);
#pragma warning restore CA1422
        contourProfile = (ContourProfile)Math.Clamp(preferences.GetInt("contourProfile", 0), 0, 3);
        generationMode = (GenerationMode)Math.Clamp(preferences.GetInt("generationMode", 0), 0, AlgorithmNames.Length - 1);
        BuildNotice();
        var body = UnclippedFrame();
        root.AddView(body, new LinearLayout.LayoutParams(-1, 0, 1));
        for (int i = 0; i <= SettingsPage; i++)
        {
            var page = Column();
            page.Visibility = ViewStates.Gone;
            body.AddView(page, new FrameLayout.LayoutParams(-1, -1));
            pages.Add(page);
        }
        appPanel = new FrameLayout(this) { Visibility = ViewStates.Gone };
        windowContent.AddView(appPanel, new FrameLayout.LayoutParams(-1, -1));
        BuildDevice();
        BuildArtwork();
        BuildJob();
        BuildHistory();
        BuildSettings();
        BuildDock();
        root.SetOnApplyWindowInsetsListener(new AppInsets(this));
        root.RequestApplyInsets();
        ShowPage(Math.Clamp(savedInstanceState?.GetInt("currentPage", ProcessPage) ?? ProcessPage, 0, SettingsPage));
        root.RequestFocus();
        if (Guid.TryParse(preferences.GetString("selectedJob", ""), out var savedId)) _ = RestoreSaved(savedId);
    }
    private sealed class AppInsets(MainActivity activity) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View? view, WindowInsets? insets)
        {
            if (insets is null) throw new ArgumentNullException(nameof(insets));
            int top, bottom, left, right; bool keyboard = false;
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                var ime = insets.GetInsets(WindowInsets.Type.Ime());
                top = bars.Top; bottom = Math.Max(bars.Bottom, ime.Bottom); left = bars.Left; right = bars.Right; keyboard = insets.IsVisible(WindowInsets.Type.Ime());
            }
            else
            {
#pragma warning disable CA1422
                top = insets.SystemWindowInsetTop; bottom = insets.SystemWindowInsetBottom; left = insets.SystemWindowInsetLeft; right = insets.SystemWindowInsetRight;
#pragma warning restore CA1422
            }
            activity.root.SetPadding(left, top, right, keyboard ? bottom : Math.Max(bottom, activity.Dp(28)));
            activity.appPanel.SetPadding(left, top, right, bottom);
            activity.bottomNavigation.Visibility = keyboard ? ViewStates.Gone : ViewStates.Visible;
            foreach (var bar in activity.secondaryBars) bar.Visibility = keyboard ? ViewStates.Gone : ViewStates.Visible;
            activity.status.SetMaxLines(keyboard ? 1 : 2);
            activity.UpdateArtworkKeyboard(keyboard);
            return insets;
        }
    }
    private TextView Label(LinearLayout parent, string text, float size = 14, int maxLines = 2)
    {
        var v = new TextView(this) { Text = text, TextSize = size, Ellipsize = TextUtils.TruncateAt.End };
        v.SetIncludeFontPadding(false); v.Typeface = UiFont;
        v.SetMaxLines(maxLines); v.SetTextColor(TextColor); v.SetPadding(0, Dp(3), 0, Dp(3)); parent.AddView(v); return v;
    }
    private LinearLayout Row(LinearLayout parent)
    { var row = Column(); row.Orientation = Orientation.Horizontal; row.SetGravity(GravityFlags.CenterVertical); parent.AddView(row); return row; }
    private EditText Number(LinearLayout page, string title, string value, string key)
    {
        Label(page, title, 12, 1);
        var input = new EditText(this) { Text = preferences.GetString(key, value), Tag = key, ContentDescription = title, InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal, ImeOptions = ImeAction.Done, TextSize = 16 };
        input.Typeface = UiFont; input.SetSingleLine(true); input.SetPadding(Dp(8), 0, Dp(8), 0); input.SetMinHeight(Dp(48));
        input.TextChanged += (_, _) => { if (key is not ("baud" or "jogStep")) InvalidateDraft(); };
        input.EditorAction += (_, e) => { HideKeyboard(); e.Handled = true; };
        page.AddView(input, new LinearLayout.LayoutParams(-1, Dp(48))); savedInputs.Add(input); return input;
    }
    private CheckBox Check(LinearLayout parent, string title, bool value = false)
    {
        var box = new CheckBox(this) { Text = title, Checked = value, TextSize = 13, ContentDescription = title }; box.Typeface = UiFont; box.SetMinHeight(Dp(48)); box.SetMaxLines(2);
        box.CheckedChange += (_, _) => { if (!ReferenceEquals(box, showTravel)) InvalidateDraft(); }; parent.AddView(box); return box;
    }
    private readonly HashSet<Button> runningActions = [];
    private void SetActionEnabled(Button button, bool enabled) => button.Enabled = enabled && !runningActions.Contains(button);
    private Button Button(LinearLayout parent, string text, Func<Task> action, bool lockWhileRunning = true, bool primary = false)
    {
        var button = new Button(this) { Text = text, ContentDescription = text, TextSize = 13, Ellipsize = TextUtils.TruncateAt.End }; button.SetMaxLines(1);
        StyleButton(button, primary || text is "体验完整演示" or "开始加工" or "生成任务" or "授权并连接"); button.SetMinHeight(Dp(48));
        var layout = new LinearLayout.LayoutParams(parent.Orientation == Orientation.Horizontal ? 0 : -1, Dp(48), parent.Orientation == Orientation.Horizontal ? 1 : 0);
        layout.SetMargins(Dp(2), Dp(3), Dp(2), Dp(3)); parent.AddView(button, layout);
        button.Click += async (_, _) =>
        {
            if (IsDestroyed || (lockWhileRunning && !runningActions.Add(button))) return;
            string original = button.Text ?? text;
            if (lockWhileRunning) button.Enabled = false;
            try
            {
                if (positioning.Contains(button) || button == cancelJog)
                    CurrentSession()?.LogEvent($"UI {text} step={jogStep.Text}");
                var task = action();
                if (lockWhileRunning && !task.IsCompleted) button.Text = "处理中…";
                await task;
            }
            catch (Exception e) { if (!IsDestroyed) ShowError(e.Message); }
            finally
            {
                if (lockWhileRunning) runningActions.Remove(button);
                if (!IsDestroyed)
                {
                    if (button.Text == "处理中…") button.Text = original;
                    button.Enabled = true; UpdateActionAvailability();
                }
            }
        };
        return button;
    }
    private void HideKeyboard()
    {
        if (CurrentFocus is { } focus) ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(focus.WindowToken, HideSoftInputFlags.None);
        root.RequestFocus();
    }
    private void ShowPage(int index)
    {
        bool changed = currentPage != index || pages[index].Visibility != ViewStates.Visible;
        ClosePanel(); currentPage = index; HideKeyboard();
        for (int i = 0; i < pages.Count; i++)
        {
            ResetMotion(pages[i]);
            pages[i].Visibility = i == index ? ViewStates.Visible : ViewStates.Gone;
        }
        foreach (var (destination, button) in dockButtons) SetDockSelection(button, destination == index);
        if (changed) Reveal(pages[index]);
        if (index == HistoryPage)
        {
            if (changed) historyMode(false);
            RefreshHistory();
        }
    }
    private LinearLayout[] Tabs(LinearLayout parent, string[] titles, out Action<int> select)
    {
        var row = Row(parent); secondaryBars.Add(row); var buttons = new List<Button>(); var frame = new FrameLayout(this);
        parent.AddView(frame, new LinearLayout.LayoutParams(-1, 0, 1)); var panels = new LinearLayout[titles.Length];
        for (int i = 0; i < titles.Length; i++)
        {
            panels[i] = new LinearLayout(this) { Orientation = Orientation.Vertical, Visibility = i == 0 ? ViewStates.Visible : ViewStates.Gone };
            frame.AddView(panels[i], new FrameLayout.LayoutParams(-1, -1));
        }
        int selectedTab = 0;
        void Pick(int index) { bool changed = selectedTab != index; selectedTab = index; HideKeyboard(); for (int i = 0; i < panels.Length; i++) { ResetMotion(panels[i]); panels[i].Visibility = i == index ? ViewStates.Visible : ViewStates.Gone; StyleButton(buttons[i], i == index); } if (changed) Reveal(panels[index]); }
        for (int i = 0; i < titles.Length; i++) { int index = i; buttons.Add(Button(row, titles[i], () => { Pick(index); return Task.CompletedTask; })); }
        select = Pick; Pick(0); return panels;
    }
    private void BuildDevice()
    {
        AddPageTitle(pages[DevicePage], "设备连接");
        var parts = Tabs(pages[DevicePage], ["连接", "定位", "参数", "维护"], out deviceTabs); var p = parts[0];
        details = Label(p, "USB OTG 直连设备，或体验内置演示", 12, 3);
        ports = Button(p, "选择 USB 串口", () =>
        {
            if (devices.Count == 0) ShowError("请先扫描 USB，再选择串口");
            else Choices("选择串口", devices.Select(d => d.Label).ToArray(), index => { selectedPort = index; ports.Text = devices[index].Label; return Task.CompletedTask; }, selectedPort);
            return Task.CompletedTask;
        });
        var row = Row(p); Button(row, "扫描 USB", Scan); Button(row, "授权并连接", Connect);
        readConfig = Button(p, "重新读取配置", () => Session().ReadConfiguration());
        Button(p, "体验完整演示", StartDemo);
        row = Row(p); Button(row, "USB 设备诊断", ShowUsbInventory); Button(row, "断开连接", DisconnectDevice);
        p = parts[1];
        positionText = Label(p, "连接设备后显示工作坐标", 12, 3);
        var steps = Row(p);
        jogStep = Number(p, "点动步长 mm（0.1–10）", "1", "jogStep");
        bool ValidStep() => double.TryParse(jogStep.Text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && LaserMobile.Grbl.LaserGrblJog.ValidStep(value);
        if (!ValidStep()) jogStep.Text = "1";
        var stepError = Label(p, "", 12, 1);
        stepError.Visibility = ViewStates.Gone;
        jogStep.TextChanged += (_, _) =>
        {
            stepError.Text = "0.1 至 10 mm，最多三位小数";
            stepError.Visibility = ValidStep() ? ViewStates.Gone : ViewStates.Visible;
            UpdateActionAvailability();
        };
        foreach (var value in new[] { "0.1", "0.5", "1", "5", "10" })
            Button(steps, value, () => { jogStep.Text = value; HideKeyboard(); return Task.CompletedTask; });
        row = Row(p);
        positioning.Add(Button(row, "X−", () => Session().Jog(-1, 0, Value(jogStep), 300)));
        positioning.Add(Button(row, "X+", () => Session().Jog(1, 0, Value(jogStep), 300)));
        row = Row(p);
        positioning.Add(Button(row, "Y−", () => Session().Jog(0, -1, Value(jogStep), 300)));
        positioning.Add(Button(row, "Y+", () => Session().Jog(0, 1, Value(jogStep), 300)));
        row = Row(p);
        positioning.Add(Button(row, "设为工作零点", async () =>
        {
            var session = Session();
            if (await Ask("工作零点", "将当前位置作为工件 X/Y 零点？") && session == CurrentSession()) await session.SetOrigin();
        }));
        cancelJog = Button(row, "取消点动", () => Session().CancelJog());
        row = CompactRow(parts[2]); areaWidth = CompactNumber(row, "区域宽 mm", "工作区域宽度 mm", "40", "areaWidth"); areaHeight = CompactNumber(row, "区域高 mm", "工作区域高度 mm", "40", "areaHeight");
        row = CompactRow(parts[2]); maxFeed = CompactNumber(row, "进给上限", "进给上限 mm/min", "1200", "maxFeed"); maxPower = CompactNumber(row, "功率上限 S", "功率上限 S（设备 $30）", "1000", "maxPower");
        row = CompactRow(parts[2]); baud = CompactNumber(row, "波特率", "波特率", "115200", "baud");
        var usbSettings = ReadUsbSettings();
        readStrategyButton = Button(row, ReadStrategyName(usbSettings.ReadStrategy), () => { ChooseReadStrategy(); return Task.CompletedTask; });
        readStrategyButton.ContentDescription = "USB 读取策略";
        row = Row(parts[2]);
        dtrButton = Button(row, "DTR · " + LineName(usbSettings.Dtr), () => { ChooseLine(true); return Task.CompletedTask; }); dtrButton.ContentDescription = "设置 DTR";
        rtsButton = Button(row, "RTS · " + LineName(usbSettings.Rts), () => { ChooseLine(false); return Task.CompletedTask; }); rtsButton.ContentDescription = "设置 RTS";
        Button(parts[2], "导入设备配置 JSON", () => OpenPicker(ImportSource.DeviceProfile));
        p = parts[3]; Label(p, "设备维护", 12, 1);
        row = Row(p); Button(row, "硬件回零", async () => { if (await Ask("回零", "确认回零开关、方向与设备 $22=1 配置？")) await Session().Home(true); }); Button(row, "报警解锁", async () => { if (await Ask("解锁", "确认已处理报警原因并检查位置？")) await Session().Unlock(true); });
        row = Row(p); Button(row, "选择工作模式", () => Session().SelectStandardFrame()); Button(row, "软件复位", async () => { if (await Ask("软件复位", "清除控制器队列并重新读取配置？")) await Session().ResetController(true); });
        Label(p, "演示与诊断", 12, 1);
        row = Row(p); Button(row, "模拟报警", () => { Demo().InjectAlarm(); return Task.CompletedTask; }); Button(row, "模拟复位", () => { Demo().InjectReset(); return Task.CompletedTask; });
        row = Row(p); Button(row, "模拟断线", () => { Demo().InjectDisconnect(); return Task.CompletedTask; }); Button(row, "协议日志", () => { ShowPagedText("协议日志", string.Join('\n', Session().Log)); return Task.CompletedTask; });
        row = Row(p); Button(row, "导出日志", () => ExportDocument(22, "grbl-diagnostics.txt"));
        Button(row, "关于", () => { ShowPagedText("GRBL Tool Mobile 0.9.1", "界面使用 HarmonyOS Sans SC\nGPL-3.0-or-later\nOpenCV / OpenCvSharp / Sdcb：Apache-2.0\nUSBSerialForAndroid / SkiaSharp / Svg.Skia：MIT\nClipper2：Boost-1.0\nCyotek 抖动：MIT\n源码 github.com/DGHH-Skywalker/GRBL_Tool_mobile"); return Task.CompletedTask; });
    }
    private async Task DisconnectDevice()
    {
        if (SessionMonitor.Active(CurrentSession()?.Snapshot.Execution?.State) &&
            !await Ask("断开连接", "结束设备会话？活动任务将记为中断。")) return;
        if (DeviceExecutionService.Current is { } service) await service.Disconnect();
        SimulationService.Current?.Disconnect();
        ClearNotice();
    }
    private void BuildArtwork()
    {
        AddPageTitle(pages[ArtworkPage], "图像处理");
        var parts = Tabs(pages[ArtworkPage], ["预览", "加工参数"], out artworkTabs); var p = parts[0];
        artwork = Label(p, "导入作品，或在设备页体验完整演示", 13, 3);
        var frame = new FrameLayout(this); p.AddView(frame, new LinearLayout.LayoutParams(-1, 0, 1));
        frame.Background = Card(); frame.ClipToOutline = true;
        canvas = new PreviewSurface(this, () => HasPreview) { ContentDescription = "加工路径预览" }; frame.AddView(canvas, new FrameLayout.LayoutParams(-1, -1));
        previewHint = new TextView(this) { Text = "路径预览\n导入后生成任务", TextSize = 16, Gravity = GravityFlags.Center }; previewHint.SetTextColor(SecondaryText); frame.AddView(previewHint, new FrameLayout.LayoutParams(-1, -1));
        canvas.PaintSurface += (_, e) => DrawPreview(canvas, e);
        var row = Row(p); importButton = Button(row, "导入作品", ChooseImport); Button(row, "适合屏幕", () => { canvas.Fit(); return Task.CompletedTask; });
        showTravel = Check(row, "显示空移", preferences.GetBoolean("showTravel", false)); showTravel.TextSize = 11; showTravel.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(48), 1);
        showTravel.CheckedChange += (_, _) => { canvas.Invalidate(); jobCanvas.Invalidate(); };
        row = Row(p); generateButton = Button(row, "生成任务", async () => { if (converting) conversion?.Cancel(); else await Prepare(); }, lockWhileRunning: false); Button(row, "去加工", () => { ShowPage(ProcessPage); return Task.CompletedTask; });
        frameButton = Button(row, "范围预跑", () => StartSelected(true));
        BuildArtworkForms(parts[1]);
    }
    private void BuildHistory()
    {
        var page = pages[HistoryPage];
        page.SetPadding(Dp(27), 0, Dp(27), 0);
        var header = new FrameLayout(this);
        page.AddView(header, new LinearLayout.LayoutParams(-1, Dp(62)));
        var titleGroup = Column();
        header.AddView(titleGroup, new FrameLayout.LayoutParams(-1, -1));
        AddPageTitle(titleGroup, "历史记录", 0);
        var modeGroup = Column();
        header.AddView(modeGroup, new FrameLayout.LayoutParams(Dp(48), -1, GravityFlags.Right | GravityFlags.CenterVertical));
        bool executionMode = false;
        var mode = Button(modeGroup, "执行记录", () =>
        {
            historyMode(!executionMode);
            return Task.CompletedTask;
        });
        mode.Text = "";
        mode.Background = TransparentButton();
        var modeIcon = GetDrawable(Resource.Drawable.ic_history)!.Mutate();
        modeIcon.SetBounds(0, 0, Dp(24), Dp(24));
        modeIcon.SetTint(Android.Graphics.Color.ParseColor(ActionColor));
        mode.SetPadding(Dp(10), 0, 0, 0);
        mode.SetCompoundDrawables(modeIcon, null, null, null);
        Gap(page, 5);
        var frame = new FrameLayout(this);
        page.AddView(frame, new LinearLayout.LayoutParams(-1, 0, 1));
        var parts = new[] { Column(), Column() };
        foreach (var part in parts) frame.AddView(part, new FrameLayout.LayoutParams(-1, -1));
        historyMode = execution =>
        {
            executionMode = execution;
            parts[0].Visibility = execution ? ViewStates.Gone : ViewStates.Visible;
            parts[1].Visibility = execution ? ViewStates.Visible : ViewStates.Gone;
            mode.ContentDescription = execution ? "任务库" : "执行记录";
            ScheduleHistoryRender();
        };
        libraryCards = new LinearLayout(this) { Orientation = Orientation.Vertical }; parts[0].AddView(libraryCards, new LinearLayout.LayoutParams(-1, 0, 1));
        var row = Row(parts[0]); libraryPager = row; libraryPrevious = Button(row, "上一页", () => { libraryIndex = Math.Max(0, libraryIndex - 1); RenderHistory(); return Task.CompletedTask; }); libraryPage = Label(row, "1/1", 12, 1); libraryNext = Button(row, "下一页", () => { libraryIndex++; RenderHistory(); return Task.CompletedTask; });
        row = Row(parts[0]); Button(row, "导出任务", () => { if (selected is null) throw new InvalidOperationException("请先选择任务"); return ExportDocument(21, Path.ChangeExtension(selected.Name, ".nc")); });
        Button(row, "删除所选", async () =>
        {
            if (selected is null) throw new InvalidOperationException("请先选择任务");
            if (SessionMonitor.Active(CurrentSession()?.Snapshot.Execution?.State)) throw new InvalidOperationException("请先结束当前任务");
            if (await Ask("删除任务", selected.Name)) { library.Delete(selected.Id); selected = null; prepared = null; preview?.Dispose(); preview = null; InvalidateDraft(); artwork.Text = "尚未选择任务"; canvas.Invalidate(); jobCanvas.Invalidate(); RefreshHistory(); }
        });
        historyCards = new LinearLayout(this) { Orientation = Orientation.Vertical }; parts[1].AddView(historyCards, new LinearLayout.LayoutParams(-1, 0, 1));
        row = Row(parts[1]); historyPager = row; historyPrevious = Button(row, "上一页", () => { historyIndex = Math.Max(0, historyIndex - 1); RenderHistory(); return Task.CompletedTask; }); historyPage = Label(row, "1/1", 12, 1); historyNext = Button(row, "下一页", () => { historyIndex++; RenderHistory(); return Task.CompletedTask; });
        Button(parts[1], "刷新记录", () => { RefreshHistory(); return Task.CompletedTask; });
        libraryCards.LayoutChange += (_, _) => ScheduleHistoryRender();
        historyCards.LayoutChange += (_, _) => ScheduleHistoryRender();
        historyMode(false);
    }
    private void RefreshHistory()
    {
        if (historyLoading) { historyReloadPending = true; return; }
        historyLoading = true; _ = LoadHistory();
    }
    private async Task LoadHistory()
    {
        try
        {
            var data = await Task.Run(() => (Jobs: library.List(), Executions: executions.History()));
            if (IsDestroyed) return;
            cachedJobs = data.Jobs; cachedExecutions = data.Executions; historyDataVersion++;
            if (currentPage == HistoryPage && !PanelVisible) RenderHistory();
        }
        catch (Exception e) { if (!IsDestroyed) ShowError(e.Message); }
        finally { historyLoading = false; if (historyReloadPending && !IsDestroyed) { historyReloadPending = false; RefreshHistory(); } }
    }
    private void ScheduleHistoryRender()
    {
        if (historyRenderPending || IsDestroyed || currentPage != HistoryPage || PanelVisible) return;
        historyRenderPending = true;
        root.Post(() => { historyRenderPending = false; if (!IsDestroyed && currentPage == HistoryPage && !PanelVisible) RenderHistory(); });
    }
    private void RenderHistory()
    {
        var jobs = cachedJobs; var entries = cachedExecutions;
        int libraryCount = HistoryCapacity(libraryCards, libraryPager, jobs.Count, libraryCardHeight);
        int historyCount = HistoryCapacity(historyCards, historyPager, entries.Count, historyCardHeight);
        libraryIndex = Math.Clamp(libraryIndex, 0, Math.Max(0, (jobs.Count - 1) / libraryCount)); historyIndex = Math.Clamp(historyIndex, 0, Math.Max(0, (entries.Count - 1) / historyCount));
        var libraryKey = (historyDataVersion, libraryIndex, libraryCount); var historyKey = (historyDataVersion, historyIndex, historyCount);
        if (renderedLibrary != libraryKey)
        {
        renderedLibrary = libraryKey; libraryCards.RemoveAllViews();
        foreach (var job in jobs.Skip(libraryIndex * libraryCount).Take(libraryCount))
        {
                var card = HistoryCard(libraryCards, job.Name, job.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), job);
            var open = Button(card, "打开作品", async () =>
            {
                long generation = artworkLoadGeneration + 1;
                await LoadSaved(job.Id);
                if (generation == artworkLoadGeneration && selected?.Id == job.Id) ShowPage(ProcessPage);
            });
            open.ContentDescription = job.Name;
            CompactHistoryAction(open);
        }
        if (jobs.Count == 0) Label(libraryCards, "生成任务后显示在这里");
        }
        if (renderedHistory != historyKey)
        {
        renderedHistory = historyKey; historyCards.RemoveAllViews();
        foreach (var entry in entries.Skip(historyIndex * historyCount).Take(historyCount))
        {
            var card = HistoryCard(historyCards, entry.JobName ?? entry.Id.ToString()[..8],
                $"{StateName(entry.State)} · {entry.AcknowledgedLines}/{entry.TotalLines} 行", null);
            CompactHistoryAction(Button(card, "执行详情", () =>
            {
                ShowPagedText("执行详情", $"{entry.JobName}\n{StateName(entry.State)} · {entry.AcknowledgedLines}/{entry.TotalLines} 行\n{entry.StartedAt}\n{entry.Parameters}\n{entry.Hash}\n{entry.Error}");
                return Task.CompletedTask;
            }));
        }
        if (entries.Count == 0) Label(historyCards, "开始加工后显示执行记录");
        }
        libraryPage.Text = $"{libraryIndex + 1}/{Math.Max(1, (jobs.Count + libraryCount - 1) / libraryCount)}"; historyPage.Text = $"{historyIndex + 1}/{Math.Max(1, (entries.Count + historyCount - 1) / historyCount)}";
        libraryPrevious.Visibility = libraryIndex == 0 ? ViewStates.Invisible : ViewStates.Visible; libraryNext.Visibility = (libraryIndex + 1) * libraryCount >= jobs.Count ? ViewStates.Invisible : ViewStates.Visible;
        historyPrevious.Visibility = historyIndex == 0 ? ViewStates.Invisible : ViewStates.Visible; historyNext.Visibility = (historyIndex + 1) * historyCount >= entries.Count ? ViewStates.Invisible : ViewStates.Visible;
        MeasureHistoryCards();
    }
    private int HistoryCapacity(LinearLayout cards, LinearLayout pager, int total, int measured)
    {
        int card = (measured > 0 ? measured : Dp(104)) + Dp(10);
        int height = cards.Height > 0 ? cards.Height : Dp(Math.Max(160, Resources!.Configuration!.ScreenHeightDp - 250));
        height += pager.Visibility == ViewStates.Visible ? pager.Height : 0;
        bool fits = (long)total * card <= height;
        pager.Visibility = fits ? ViewStates.Gone : ViewStates.Visible;
        return Math.Max(1, fits ? total : (height - Dp(54)) / card);
    }
    private void MeasureHistoryCards()
    {
        libraryCards.Post(() =>
        {
            int a = libraryCards.GetChildAt(0) is FrameLayout libraryCard ? libraryCard.Height : 0, b = historyCards.GetChildAt(0) is FrameLayout historyCard ? historyCard.Height : 0;
            bool changed = a > 0 && libraryCardHeight != a || b > 0 && historyCardHeight != b;
            if (a > 0) libraryCardHeight = a; if (b > 0) historyCardHeight = b;
            if (changed && currentPage == HistoryPage && !PanelVisible) RenderHistory();
        });
    }
    protected override void OnSaveInstanceState(Bundle outState)
    {
        if (pendingImport is { } selection) { outState.PutInt("pendingImportSource", (int)selection); outState.PutInt("pendingImportRequest", pendingImportRequest); }
        outState.PutInt("nextPickerRequest", nextPickerRequest);
        if (pendingExportFile is { } file) { outState.PutString("pendingExport", Path.GetFileName(file)); outState.PutString("pendingExportName", pendingExportName); outState.PutInt("pendingExportRequest", pendingExportRequest); }
        outState.PutInt("currentPage", currentPage); base.OnSaveInstanceState(outState);
    }
}
