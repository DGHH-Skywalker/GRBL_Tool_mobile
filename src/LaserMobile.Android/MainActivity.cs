using Android.App;
using Android.OS;
using Android.Content;
using Android.Widget;
using Android.Hardware.Usb;
using Android.Views;
using Android.Text;
using Anotherlab.UsbSerialForAndroid.Driver;
using SkiaSharp;
using SkiaSharp.Views.Android;
using LaserMobile.Application;
using LaserMobile.Cam;
using LaserMobile.Domain;
using LaserMobile.Grbl;
using LaserMobile.Persistence;
using LaserMobile.Extensions.Abstractions;
using LaserMobile.AndroidApp.Services;
using LaserMobile.AndroidApp.Usb;
using LaserMobile.Imaging.Skia;
using System.Globalization;
using System.Text;

namespace LaserMobile.AndroidApp;

[Activity(Label = "GRBL Tool Mobile", MainLauncher = true, Exported = true, ScreenOrientation = Android.Content.PM.ScreenOrientation.Portrait)]
public sealed partial class MainActivity : Activity
{
    private readonly Handler handler = new(Looper.MainLooper!);
    private bool visible, converting;
    private readonly PreparationRevision draft = new();
    private ToolpathPreview? preview;
    private TextView jobSummary = null!;
    private ProgressBar jobProgress = null!;
    private Button importButton = null!, startButton = null!, frameButton = null!, pauseButton = null!, resumeButton = null!, cancelButton = null!;
    private TextView status = null!, details = null!, artwork = null!;
    private readonly List<Button> positioning = [];
    private Button cancelJog = null!, readConfig = null!;
    private Action? refreshConfirmation;
    private EditText baud = null!, areaWidth = null!, areaHeight = null!, maxFeed = null!, maxPower = null!, artWidth = null!, spacing = null!, feed = null!, power = null!, gamma = null!, jogStep = null!;
    private CheckBox invert = null!;
    private Button ports = null!, algorithmButton = null!;
    private int selectedPort = -1;
    private enum GenerationMode { Grayscale, ExperimentalContours, Threshold, FloydSteinberg, SvgOutline, Atkinson, Burkes, Jarvis, Stucki, Sierra2, Sierra3, SierraLite }
    private GenerationMode generationMode;
    private ContourProfile contourProfile;
    private static readonly string[] AlgorithmNames = ["灰度 · LaserGRBL", "轮廓 · OpenCV", "黑白阈值", "Floyd–Steinberg", "SVG 路径轮廓", "Atkinson", "Burkes", "Jarvis", "Stucki", "Sierra 2", "Sierra 3", "Sierra Lite"];
    private EditText imageMaxWidth = null!, imageMaxHeight = null!, pixelMaxWidth = null!, pixelMaxHeight = null!, contourSensitivity = null!, contourMinimum = null!;
    private ImagePreparation? imagePreparation;
    private readonly List<(UsbSerialPort Port, string Label)> devices = [];
    private readonly List<LinearLayout> pages = [];
    private bool Dark => ((int)Resources!.Configuration!.UiMode & 0x30) == 0x20;
    private int Dp(float value) => (int)(value * Resources!.DisplayMetrics!.Density);
    private static string StateName(ExecutionState? state) => state switch
    {
        ExecutionState.Ready => "已准备", ExecutionState.Running => "发送中", ExecutionState.Pausing => "正在暂停",
        ExecutionState.Paused => "已暂停", ExecutionState.Draining => "等待设备完成", ExecutionState.Cancelling => "正在取消",
        ExecutionState.Completed => "控制器报告已完成", ExecutionState.Cancelled => "已取消", ExecutionState.Interrupted => "执行中断",
        ExecutionState.Failed => "执行失败", _ => "等待任务"
    };
    private LinearLayout root = null!;
    private PreviewSurface canvas = null!;
    private JobLibrary library = null!;
    private ExecutionStore executions = null!;
    private ProgramAnalysis? prepared;
    private StoredJob? selected;
    private CancellationTokenSource? conversion;
    private string jobName = "未命名";
    private ValidatedImport? source;
    private ISharedPreferences preferences = null!;
    private readonly List<EditText> savedInputs = [];
    private async Task Scan()
    {
        var manager = (UsbManager)GetSystemService(UsbService)!;
        var settings = ReadUsbSettings();
        usbInventory = await Task.Run(() => UsbCatalog.Enumerate(manager, settings));
        devices.Clear(); foreach (var row in usbInventory) foreach (var port in row.Ports) devices.Add((port, $"{row.Device.VendorId:X4}:{row.Device.ProductId:X4} 端口 {port.PortNumber}"));
        selectedPort = devices.Count == 0 ? -1 : 0; ports.Text = selectedPort < 0 ? $"USB {usbInventory.Length} 个 · 串口未匹配" : devices[selectedPort].Label;
        if (devices.Count == 0) ShowError(usbInventory.Length == 0 ? "Android 未枚举到 USB 设备，请检查 OTG 数据连接" : "USB 设备已识别，串口驱动未匹配，请打开 USB 设备诊断"); else ClearNotice();
    }
    private async Task Connect()
    {
        if (SimulationService.Current is not null) throw new InvalidOperationException("请先断开演示设备");
        if (selectedPort < 0 || selectedPort >= devices.Count) throw new InvalidOperationException("请先扫描 USB 并选择串口");
        var port = devices[selectedPort].Port; var manager = (UsbManager)GetSystemService(UsbService)!;
        if (!await UsbPermissionReceiver.Request(this, manager, port.Driver.Device)) throw new UnauthorizedAccessException("USB 授权被拒绝");
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Android.Content.PM.Permission.Granted) RequestPermissions([Android.Manifest.Permission.PostNotifications], 100);
        using var intent = new Intent(this, typeof(DeviceExecutionService)); intent.PutExtra("device", port.Driver.Device.DeviceId); intent.PutExtra("port", port.PortNumber); intent.PutExtra("baud", checked((int)Value(baud))); intent.PutExtra("driver", port.Driver.GetType().Name); StartForegroundService(intent);
    }
    private static DeviceSession? CurrentSession() => DeviceExecutionService.Current?.Session ?? SimulationService.Current?.Session;
    private DeviceSession Session() => CurrentSession() ?? throw new InvalidOperationException("请连接 USB 设备或进入演示模式");
    private static DemoTransport Demo() => SimulationService.Current?.Transport ?? throw new InvalidOperationException("请先进入演示模式");
    private void InvalidateDraft()
    {
        draft.Invalidate();
    }
    private async Task RestoreSaved(Guid id)
    {
        long generation = artworkLoadGeneration + 1;
        try { await LoadSaved(id); }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException or System.Text.Json.JsonException)
        { if (generation == artworkLoadGeneration) { selected = null; InvalidateDraft(); } }
    }
    private long artworkLoadGeneration;
    private async Task LoadSaved(Guid id)
    {
        long generation = ++artworkLoadGeneration, revision = draft.Revision;
        var job = await Task.Run(() => library.Read(id)); var limits = job.Limits ?? Limits();
        var result = await Task.Run(() => GcodeProgram.Prepare(job.Content, limits));
        if (IsDestroyed || generation != artworkLoadGeneration || revision != draft.Revision) return;
        areaWidth.Text = limits.Width.ToString(CultureInfo.InvariantCulture); areaHeight.Text = limits.Height.ToString(CultureInfo.InvariantCulture);
        maxFeed.Text = limits.MaxFeed.ToString(CultureInfo.InvariantCulture); maxPower.Text = limits.MaxPower.ToString(CultureInfo.InvariantCulture);
        sourceThumbnail?.Dispose(); sourceThumbnail = null;
        source = new(ImportKind.Gcode, Path.ChangeExtension(job.Name, ".nc"), Encoding.ASCII.GetBytes(job.Content));
        if (IsDestroyed) return;
        selected = job; prepared = result; jobName = job.Name; imagePreparation = null; draft.Commit(draft.Revision);
        preview?.Dispose(); preview = new ToolpathPreview(result); artwork.Text = Description(); FitPreviews();
    }
    private async Task StartDemo()
    {
        if (importing || converting) throw new InvalidOperationException("请先完成或取消作品处理");
        if (DeviceExecutionService.Current?.Session is not null) throw new InvalidOperationException("请先断开 USB 设备");
        if (SimulationService.Current is not null)
        {
            if (SessionMonitor.Active(CurrentSession()?.Snapshot.Execution?.State)) throw new InvalidOperationException("请先结束当前演示任务");
            SimulationService.Current.Disconnect();
            for (int i = 0; i < 100 && SimulationService.Current is not null; i++) await Task.Delay(30);
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Android.Content.PM.Permission.Granted) RequestPermissions([Android.Manifest.Permission.PostNotifications], 100);
        using var intent = new Intent(this, typeof(SimulationService)); StartForegroundService(intent);
        for (int i = 0; i < 100 && SimulationService.Current?.Session?.Snapshot.Machine != "Idle"; i++) await Task.Delay(50);
        var session = Session();
        for (int i = 0; i < 100 && !session.Snapshot.CanArm; i++) await Task.Delay(50);
        if (!session.Snapshot.CanArm) throw new InvalidOperationException(session.Snapshot.Readiness);
        areaWidth.Text = "40"; areaHeight.Text = "40"; maxFeed.Text = "1200"; maxPower.Text = "1000";
        var sample = new StringBuilder("G21 G90 G54 G17 G94\nM5\nG0 X5 Y5\nM4 S100\n");
        for (int i = 0; i < 96; i++) sample.Append(FormattableString.Invariant($"G1 X{(i % 2 == 0 ? 25 : 5)} Y{5 + i * .2:0.#} F600\n"));
        sample.Append("M5\nG0 X0 Y0\n");
        sourceThumbnail?.Dispose(); sourceThumbnail = null;
        source = new(ImportKind.Gcode, "GRBL-demo.nc", Encoding.ASCII.GetBytes(sample.ToString()));
        InvalidateDraft();
        await Prepare(); ShowPage(ProcessPage);
    }
    private static double Value(EditText input) => double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : throw new FormatException("请输入有效数字（小数点使用 .）");
    private JobLimits Limits() { var l = new JobLimits(Value(areaWidth), Value(areaHeight), Value(maxFeed), Value(maxPower)); l.Validate(); return l; }
    private async Task Prepare()
    {
        if (source is not { } artworkSource) throw new InvalidOperationException("请先导入作品");
        if (converting) throw new InvalidOperationException("任务正在生成，请先取消当前生成");
        var (kind, name, data) = artworkSource;
        var limits = Limits(); var revision = draft.Revision;
        bool image = kind is ImportKind.Bitmap or ImportKind.Svg;
        var rasterMode = generationMode switch
        {
            GenerationMode.Threshold => RasterMode.Threshold, GenerationMode.FloydSteinberg => RasterMode.FloydSteinberg,
            GenerationMode.Atkinson => RasterMode.Atkinson, GenerationMode.Burkes => RasterMode.Burkes,
            GenerationMode.Jarvis => RasterMode.Jarvis, GenerationMode.Stucki => RasterMode.Stucki,
            GenerationMode.Sierra2 => RasterMode.Sierra2, GenerationMode.Sierra3 => RasterMode.Sierra3,
            GenerationMode.SierraLite => RasterMode.SierraLite, _ => RasterMode.Grayscale
        };
        var settings = image ? new RasterSettings(Value(artWidth), Value(spacing), Value(feed), Value(power), Value(gamma), invert.Checked, true, rasterMode, Threshold: ThresholdValue()) : new RasterSettings(1, .1, 1, 1);
        bool vector = generationMode == GenerationMode.SvgOutline;
        var options = image ? ProcessingOptions() : null;
        var contour = image && generationMode == GenerationMode.ExperimentalContours ? new ContourSettings(Value(contourSensitivity), Value(contourMinimum), AdaptiveThreshold: automaticThreshold.Checked, Profile: contourProfile) : null;
        converting = true; conversion?.Dispose(); conversion = new CancellationTokenSource();
        try
        {
            artwork.Text = "正在准备任务…";
            var converted = await Task.Run(() => image ? ArtworkImporter.ConvertDetailed(data, kind, settings, limits, vector, conversion.Token, options: options, contours: contour) : null, conversion.Token);
            var result = converted?.Analysis ?? await Task.Run(() => GcodeProgram.Prepare(Encoding.ASCII.GetString(data), limits), conversion.Token);
            conversion.Token.ThrowIfCancellationRequested();
            if (revision != draft.Revision) throw new InvalidOperationException("输入已更新，请重新生成任务");
            string parameters = image ? $"宽 {settings.WidthMillimeters:0.##} mm · 行距 {settings.LineSpacing:0.###} mm · F{settings.Feed:0.##} · S{settings.Power:0.##} · Gamma {settings.Gamma:0.##} · {AlgorithmNames[(int)generationMode]} · 反色 {settings.Invert} · 阈值 {settings.Threshold}" : "G-code 指令参数以保存文件为准";
            if (converted is not null) parameters += FormattableString.Invariant($" · 实际 {converted.Image.WidthMillimeters:0.###}×{converted.Image.HeightMillimeters:0.###} mm · {converted.Image.WidthPixels}×{converted.Image.HeightPixels} px · 上限 {options!.MaxWidthMillimeters:0.##}×{options.MaxHeightMillimeters:0.##} mm / {options.MaxWidthPixels}×{options.MaxHeightPixels} px");
            var job = await Task.Run(() => library.Commit(name, result.Plan, limits, parameters));
            if (conversion.IsCancellationRequested || IsDestroyed) { library.Delete(job.Id); return; }
            if (!draft.Commit(revision)) { library.Delete(job.Id); throw new InvalidOperationException("输入已更新，请重新生成任务"); }
            prepared = result; selected = job; jobName = name; imagePreparation = converted?.Image; ClearNotice(); preview?.Dispose(); preview = new ToolpathPreview(result); artwork.Text = Description(); FitPreviews();
        }
        catch (System.OperationCanceledException) { if (!IsDestroyed) artwork.Text = "已取消生成，可调整参数后重试"; }
        catch { if (!IsDestroyed) artwork.Text = "生成失败，请调整参数后重试"; throw; }
        finally { converting = false; }
    }
    private ImageProcessingOptions ProcessingOptions()
    {
        double w = Value(pixelMaxWidth), h = Value(pixelMaxHeight);
        if (w != Math.Truncate(w) || h != Math.Truncate(h) || w is < 16 or > 4096 || h is < 16 or > 4096) throw new ArgumentException("最大处理像素需为 16–4096 的整数");
        var value = new ImageProcessingOptions((int)w, (int)h, Value(imageMaxWidth), Value(imageMaxHeight)); value.Validate(); return value;
    }
    private string Description() => prepared is null ? "尚未生成" : $"{jobName}\n{prepared.Plan.Lines.Count} 行 · {(imagePreparation?.WidthMillimeters ?? prepared.MaxX):0.##} × {(imagePreparation?.HeightMillimeters ?? prepared.MaxY):0.##} mm · {TimeSpan.FromSeconds(prepared.EstimatedSeconds):hh\\:mm\\:ss}" + (imagePreparation is null ? "" : (imagePreparation.WidthPixels > 0 ? $"\n处理 {imagePreparation.WidthPixels}×{imagePreparation.HeightPixels} px · {(imagePreparation.ProcessingMethod is { } method ? "OpenCV " + method : AlgorithmNames[(int)generationMode])}" : "\nSVG 矢量路径"));
    private async Task StartSelected(bool frame)
    {
        if (selected is null || !draft.IsCurrent) throw new InvalidOperationException("请按当前参数重新生成任务");
        var limits = Limits(); var selectedId = selected.Id; var revision = draft.Revision;
        var job = await Task.Run(() => library.Read(selectedId));
        var session = Session(); var snapshot = session.Snapshot;
        var origin = snapshot.WorkX is { } x && snapshot.WorkY is { } y ? new WorkPosition(x, y) : throw new InvalidOperationException("请先读取设备工作坐标");
        if (!snapshot.CanArm) throw new InvalidOperationException(snapshot.Readiness);
        var commandId = Guid.NewGuid();
        session.LogEvent($"Preflight {commandId} frame={frame} origin={origin} limits={limits}");
        ProgramAnalysis analysis;
        try
        {
            analysis = await Task.Run(() => GcodeProgram.Prepare(job.Content, limits, origin));
            if (frame)
            {
                var outline = RasterCam.Frame(analysis, Math.Min(300, limits.MaxFeed), limits);
                var content = string.Join('\n', outline.Plan.Lines) + "\n";
                analysis = GcodeProgram.Prepare(content, limits, origin);
                job = new StoredJob(outline.Plan.Id, "范围预跑", outline.Plan.Sha256, content, DateTimeOffset.UtcNow)
                    { Limits = limits, Parameters = "M5 无光边界预跑" };
            }
        }
        catch (Exception ex)
        {
            session.LogEvent("Preflight failed: " + ex.Message);
            throw;
        }
        session.LogEvent($"Preflight {commandId} {analysis.ParameterSummary(snapshot.MaxPower)} {analysis.PathSummary}");
        if (analysis.EmitsLaser && !snapshot.LaserMode) throw new InvalidOperationException("请检查激光模式");
        if (snapshot.MaxPower is null || snapshot.MaxPower < limits.MaxPower) throw new InvalidOperationException("请核对设备功率上限");
        bool Current()
        {
            var latest = session.Snapshot;
            return visible && !IsDestroyed && CurrentSession() == session && latest.CanArm &&
                latest.ControlRevision == snapshot.ControlRevision && latest.ControllerEpoch == snapshot.ControllerEpoch &&
                revision == draft.Revision && draft.IsCurrent && selected?.Id == selectedId;
        }
        if (!Current()) throw new InvalidOperationException("设备或作品已变化，请重新预览");
        string summary = $"{job.Name}\n{snapshot.Firmware}\n起点 X {origin.X:0.###} · Y {origin.Y:0.###} mm\n运动 X {analysis.MinX:0.##}–{analysis.MaxX:0.##} · Y {analysis.MinY:0.##}–{analysis.MaxY:0.##} mm\n工作区 {limits.Width:0.##} × {limits.Height:0.##} mm\n{analysis.ParameterSummary(snapshot.MaxPower)}\n设备上限 S{snapshot.MaxPower} · 进给上限 {limits.MaxFeed}\n{analysis.Plan.Lines.Count} 行 · 预计 {TimeSpan.FromSeconds(analysis.EstimatedSeconds):hh\\:mm\\:ss}";
        if (!await ConfirmProcessing(frame, analysis, summary, Current)) return;
        if (!Current()) throw new InvalidOperationException("设备或作品已变化，请重新预览");
        await session.Start(job, limits, commandId, snapshot.ControllerEpoch, true, origin, snapshot.ControlRevision);
    }
    private bool HasPreview => prepared is not null || sourceThumbnail is not null;

    private void FitPreviews()
    {
        canvas.Fit();
        jobCanvas.Fit();
    }

    private void DrawPreview(PreviewSurface view, SKPaintSurfaceEventArgs e)
    {
        var c = e.Surface.Canvas;
        c.Clear(SKColors.Transparent);
        if (view.Width <= 0 || view.Height <= 0) return;
        float panX = view.OffsetX * e.Info.Width / view.Width;
        float panY = view.OffsetY * e.Info.Height / view.Height;
        if (prepared is null && sourceThumbnail is { } thumbnail)
        {
            float fit = Math.Min((e.Info.Width - 20f) / thumbnail.Width, (e.Info.Height - 20f) / thumbnail.Height);
            if (fit > 0)
            {
                float width = thumbnail.Width * fit * view.Zoom, height = thumbnail.Height * fit * view.Zoom;
                float left = (e.Info.Width - width) / 2 + panX, top = (e.Info.Height - height) / 2 + panY;
                using var img = SKImage.FromBitmap(thumbnail);
                c.DrawImage(img, new SKRect(left, top, left + width, top + height), new SKSamplingOptions(SKFilterMode.Linear));
            }
        }
        if (prepared is null || e.Info.Width < 42 || e.Info.Height < 42) return;
        float w = (float)Math.Max(.001, prepared.MaxX - prepared.MinX);
        float h = (float)Math.Max(.001, prepared.MaxY - prepared.MinY);
        float scale = Math.Min((e.Info.Width - 40) / w, (e.Info.Height - 40) / h) * view.Zoom;
        float x = (e.Info.Width - w * scale) / 2 + panX;
        float y = (e.Info.Height + h * scale) / 2 + panY;
        float minX = (float)prepared.MinX, minY = (float)prepared.MinY;
        c.Translate(x, y);
        c.Scale(scale, -scale);
        c.Translate(-minX, -minY);
        var viewport = new SKRect(minX - x / scale, minY + (y - e.Info.Height) / scale,
            minX + (e.Info.Width - x) / scale, minY + y / scale);
        preview?.Draw(c, viewport, scale, showTravel.Checked);
    }
    protected override void OnResume()
    {
        base.OnResume(); visible = true; handler.RemoveCallbacksAndMessages(null);
        if (PanelVisible && appPanel.GetChildAt(0) is { } panel) ResetMotion(panel);
        else { appPanel.Visibility = ViewStates.Gone; appPanel.Clickable = false; ResetMotion(pages[currentPage]); }
        Refresh();
    }
    protected override void OnPause()
    {
        visible = false; handler.RemoveCallbacksAndMessages(null);
        if (refreshConfirmation is not null) ClosePanel();
        using var edit = preferences.Edit(); foreach (var input in savedInputs)
        {
            if (input == jogStep && (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var step) || !LaserGrblJog.ValidStep(step))) continue;
            edit!.PutString(input.Tag?.ToString() ?? "", input.Text);
        }
         edit!.PutInt("generationMode", (int)generationMode); edit.PutInt("contourProfile", (int)contourProfile); edit.PutBoolean("showTravel", showTravel.Checked); edit.PutBoolean("automaticThreshold", automaticThreshold.Checked); edit.PutBoolean("invert", invert.Checked); edit.PutString("selectedJob", draft.IsCurrent ? selected?.Id.ToString() ?? "" : ""); edit.Apply(); base.OnPause();
    }
    protected override void OnDestroy() { visible = false; handler.RemoveCallbacksAndMessages(null); ClosePanel(); conversion?.Cancel(); preview?.Dispose(); sourceThumbnail?.Dispose(); base.OnDestroy(); }
    private static void SetLabel(TextView view, string text) { if (view.Text != text) view.Text = text; }
    private void UpdateActionAvailability()
    {
        var snapshot = CurrentSession()?.Snapshot;
        var execution = snapshot?.Execution; bool active = SessionMonitor.Active(execution?.State);
        bool ready = selected is not null && draft.IsCurrent && !converting && !importing && pendingImport is null && !active && snapshot?.CanArm == true;
        var stepValid = double.TryParse(jogStep.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var step) && LaserGrblJog.ValidStep(step);
        foreach (var button in positioning)
            SetActionEnabled(button, !active && snapshot?.CanPosition == true && (stepValid || button == positioning[^1]));
        SetActionEnabled(cancelJog, snapshot is { Connection: "Connected", Machine: "Jog" });
        SetActionEnabled(readConfig, !active && snapshot is { Connection: "Connected", Machine: "Idle" or "Alarm" });
        SetActionEnabled(startButton, !active && !importing && pendingImport is null && (prepared is null || draft.IsCurrent));
        SetActionEnabled(frameButton, ready);
        SetActionEnabled(pauseButton, execution?.State is ExecutionState.Running or ExecutionState.Draining);
        SetActionEnabled(resumeButton, execution?.State == ExecutionState.Paused);
        SetActionEnabled(cancelButton, active && execution?.State != ExecutionState.Cancelling);
        SetActionEnabled(importButton, !importing); SetActionEnabled(homeImport, !importing);
        SetActionEnabled(generateButton, source is not null && !importing && pendingImport is null);
    }
    private void Refresh()
    {
        if (!visible) return;
        UpdateActionAvailability(); var snapshot = CurrentSession()?.Snapshot; RefreshStatus();
        var execution = snapshot?.Execution;
        jobProgress.Progress = execution is { TotalLines: > 0 } ? execution.AcknowledgedLines * 1000 / execution.TotalLines : 0;
        RefreshProcess(snapshot, execution, SessionMonitor.Active(execution?.State));
        SetLabel(executionText, execution is null ? "等待开始" : $"{StateName(execution.State)} · 已应答 {execution.AcknowledgedLines}/{execution.TotalLines} 行" + (execution.Error is null ? "" : "\n" + execution.Error));
        refreshConfirmation?.Invoke();
        var state = snapshot?.Readiness ?? "未连接";
        var connected = snapshot?.Connection == "Connected";
        SetLabel(details, connected
            ? $"{snapshot!.Firmware}\n{state} · 功率上限 {snapshot.MaxPower?.ToString() ?? "待同步"}"
            : state + " · 请连接 USB 或体验演示");
        var phase = CurrentSession()?.PositionStatus;
        string location = snapshot?.CanPosition == true && !string.IsNullOrEmpty(phase) ? phase : state;
        if (connected && snapshot!.Machine == "Jog") location = "控制器报告移动中";
        SetLabel(positionText, connected ? $"{snapshot!.Position}\n{location}" : state);
        generateButton.Text = converting ? "取消生成" : "生成任务"; generateButton.ContentDescription = generateButton.Text;
        if (previewHint is not null) previewHint.Visibility = prepared is null && sourceThumbnail is null ? ViewStates.Visible : ViewStates.Gone;
        handler.PostDelayed(Refresh, 250);
    }
}
