using Android.Graphics;
using Android.Views;
using Android.Widget;
using LaserMobile.Application;
using LaserMobile.Domain;
using LaserMobile.Imaging.Skia;

namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    private sealed record RunningArtwork(Guid Session, Guid Execution, string Name, ProgramAnalysis Analysis);
    private RunningArtwork? runningArtwork;
    private ToolpathPreview? runningPreview;
    private ExecutionBinding? lastRun;
    private long? resultSince;
    private LinearLayout processIdle = null!;
    private bool? importPrimary;
    private HomeUiState HomeState(SessionSnapshot? snapshot) => HomeUiState.Resolve(snapshot,
        source is not null, draft.IsCurrent && selected is not null,
        lastRun?.Matches(snapshot, selected, draft.Revision) == true);

    private static void SetButtonText(Button button, string value)
    {
        SetLabel(button, value);
        if (button.ContentDescription != value) button.ContentDescription = value;
    }

    private void RefreshProcess(SessionSnapshot? snapshot, HomeUiState ui)
    {
        var execution = snapshot?.Execution;
        bool running = ui.Active && runningArtwork is { } start &&
            start.Session == snapshot?.SessionId && start.Execution == execution?.ExecutionId;
        if (running && runningPreview is null)
        {
            runningPreview = new ToolpathPreview(runningArtwork!.Analysis);
            jobCanvas.Fit();
        }
        if (!running && (runningPreview is not null || runningArtwork is not null))
        {
            runningPreview?.Dispose(); runningPreview = null; runningArtwork = null;
            jobCanvas.Fit();
        }
        var title = ui.Active ? running ? runningArtwork!.Name : "当前执行任务" : source?.Name ?? "尚未导入作品";
        SetLabel(processName, title);
        string shortcut = $"{title}，打开图像处理";
        if (processMetadata.ContentDescription != shortcut) processMetadata.ContentDescription = shortcut;
        string detail = source is null ? "从图库或历史记录导入" : converting ? "正在生成任务…"
            : !draft.IsCurrent && prepared is not null ? "输入已变化，请重新生成任务"
            : imagePreparation is { WidthPixels: > 0 } image ? $"{image.WidthPixels} × {image.HeightPixels} px · {image.WidthMillimeters:0.##} × {image.HeightMillimeters:0.##} mm"
            : prepared is not null ? $"{prepared.Plan.Lines.Count} 行 · {prepared.MaxX - prepared.MinX:0.##} × {prepared.MaxY - prepared.MinY:0.##} mm"
            : "导入完成";
        SetLabel(jobSummary, ui.Active ? StateName(execution?.State) : detail);
        var mode = Services.SimulationService.Current?.Session is null ? "USB" : "演示";
        var link = snapshot?.Connection != "Connected" ? snapshot?.Connection == "Lost" ? "中断" : "未连接"
            : execution?.State == ExecutionState.Paused ? "已暂停"
            : execution?.State == ExecutionState.Pausing ? "暂停中"
            : execution?.State == ExecutionState.Cancelling ? "取消中"
            : ui.Active ? "执行中" : snapshot.CanArm ? "已就绪" : snapshot.Machine switch
            {
                "Alarm" => "报警", "Jog" => "定位中", "Idle" => "已连接", _ => "同步中"
            };
        SetButtonText(processConnection, $"{mode}\n{link}");
        if (!runningActions.Contains(startButton))
            SetButtonText(startButton, converting ? "生成中" : ui.Action switch
            {
                HomeAction.Generate => "生成任务",
                HomeAction.Connect => "请先连接",
                HomeAction.Synchronize => snapshot?.Machine == "Alarm" ? "设备报警" : "等待就绪",
                _ => "开始加工"
            });
        bool empty = source is null;
        if (importPrimary != empty)
        {
            StyleButton(homeImport, empty); homeImport.Elevation = Dp(3);
            importPrimary = empty;
        }
        processHint.Visibility = !running && (ui.Active || !HasPreview) ? ViewStates.Visible : ViewStates.Gone;
        SetLabel(processHint, ui.Active ? "设备正在执行任务" : "作品预览");
        processIdle.Visibility = ui.Active ? ViewStates.Gone : ViewStates.Visible;
        processOperations.Visibility = ui.Active ? ViewStates.Visible : ViewStates.Gone;
        resumeButton.Visibility = ui.Action == HomeAction.Resume ? ViewStates.Visible : ViewStates.Gone;
        pauseButton.Visibility = ui.Action == HomeAction.Resume ? ViewStates.Gone : ViewStates.Visible;
        if (ui.ShowResult) resultSince ??= Environment.TickCount64;
        bool cancelled = execution?.State == ExecutionState.Cancelled;
        bool show = ui.Active || (ui.ShowResult && (!cancelled || Environment.TickCount64 - resultSince < 5000));
        processControls.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
        if (!show || execution is null) return;
        var label = ui.AwaitingMotion ? "等待控制器完成" : StateName(execution.State);
        if (snapshot?.Connection == "Lost") label = "连接中断，执行状态待核实";
        SetLabel(executionText, ui.Active ? $"{label} · 已应答 {execution.AcknowledgedLines}/{execution.TotalLines} 行" :
            label + (execution.Error is null ? "" : " · 查看执行记录"));
        var color = execution.State switch
        {
            ExecutionState.Paused or ExecutionState.Pausing => Color.ParseColor(Dark ? "#FFD493" : "#965400"),
            ExecutionState.Interrupted or ExecutionState.Failed => Color.ParseColor(Dark ? "#FFA69C" : "#B72E22"),
            ExecutionState.Completed => Color.ParseColor(Dark ? "#75DEAE" : "#06774B"),
            _ => TextColor
        };
        executionText.SetTextColor(color);
        jobProgress.Visibility = ui.Active && execution.State is ExecutionState.Running or ExecutionState.Draining
            ? ViewStates.Visible : ViewStates.Gone;
        jobProgress.Indeterminate = ui.AwaitingMotion;
        if (!ui.AwaitingMotion)
            jobProgress.Progress = execution.TotalLines > 0 ? (int)((long)execution.AcknowledgedLines * 1000 / execution.TotalLines) : 0;
    }
}
