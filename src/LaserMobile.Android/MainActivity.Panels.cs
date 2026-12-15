using Android.OS;
using LaserMobile.Domain;
using Android.Views;
using Android.Widget;
using Android.Text;
using LaserMobile.AndroidApp.Services;
namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    private FrameLayout appPanel = null!;
    private LinearLayout statusBar = null!;
    private Button noticeClose = null!;
    private string? notice, dismissedFailure;
    private bool noticeError, displayedError;
    private long noticeDeadline;
    private Action? panelCancelled;
    private Android.Window.IOnBackInvokedCallback? panelBack;
    private int currentPage;
    private long panelRevision;
    private bool PanelVisible => appPanel is not null && appPanel.Visibility == ViewStates.Visible;
    private LinearLayout OpenPanel(string title, Action? cancelled = null, bool dialog = false)
    {
        ClosePanel();
        HideKeyboard();
        panelCancelled = cancelled;
        root.ImportantForAccessibility = ImportantForAccessibility.NoHideDescendants;
        statusBar.Visibility = ViewStates.Gone;
        appPanel.Clickable = true;
        appPanel.Visibility = ViewStates.Visible;
        appPanel.SetBackgroundColor(Android.Graphics.Color.ParseColor(dialog ? "#43000000" : PageColor));
        var screen = Column();
        screen.Clickable = true;
        screen.Background = Card(24);
        screen.SetPadding(Dp(dialog ? 16 : 18), Dp(12), Dp(dialog ? 16 : 18), Dp(12));
        var layout = new FrameLayout.LayoutParams(-1, dialog ? -2 : -1, GravityFlags.Center)
        { LeftMargin = Dp(dialog ? 27 : 16), RightMargin = Dp(dialog ? 27 : 16) };
        appPanel.AddView(screen, layout);
        var heading = Label(screen, title, dialog ? 20 : 24, 2);
        heading.Gravity = GravityFlags.Center;
        heading.Typeface = BoldFont;
        if (dialog) heading.SetMinHeight(Dp(28));
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            panelBack = new PanelBack(ClosePanel);
            OnBackInvokedDispatcher!.RegisterOnBackInvokedCallback(0, panelBack);
        }
        Reveal(screen, 240, dialog: true);
        return screen;
    }
    private void ClosePanel()
    {
        refreshConfirmation = null;
        var cancelled = panelCancelled; panelCancelled = null;
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && panelBack is not null) OnBackInvokedDispatcher!.UnregisterOnBackInvokedCallback(panelBack);
        (panelBack as IDisposable)?.Dispose(); panelBack = null;
        bool wasVisible = PanelVisible; panelRevision++;
        root.ImportantForAccessibility = ImportantForAccessibility.Auto;
        if (appPanel is not null)
        {
            appPanel.Clickable = false; appPanel.Visibility = ViewStates.Gone;
            if (appPanel.GetChildAt(0) is { } child) ResetMotion(child);
            appPanel.RemoveAllViews();
        }
        if (wasVisible) { for (int i = 0; i < pages.Count; i++) { ResetMotion(pages[i]); pages[i].Visibility = i == currentPage ? ViewStates.Visible : ViewStates.Gone; } }

        cancelled?.Invoke();
    }
    private sealed class PanelBack(Action action) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback { public void OnBackInvoked() => action(); }
#pragma warning disable CS0672, CA1422
    public override void OnBackPressed()
    {
        if (PanelVisible) ClosePanel();
        else if (currentPage != ProcessPage) ShowPage(ProcessPage);
        else base.OnBackPressed();
    }
#pragma warning restore CS0672, CA1422
    private Task<bool> Ask(string title, string message)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var screen = OpenPanel(title, () => completion.TrySetResult(false), dialog: true);
        var content = Label(screen, message, 14, 13);
        content.SetTextColor(SecondaryText);
        Gap(screen, 10);
        AddDialogActions(screen, completion, "确认");
        return completion.Task;
    }

    private Task<bool> ConfirmProcessing(bool frame, ProgramAnalysis analysis, string fileName,
        SessionSnapshot snapshot, WorkPosition origin, JobLimits limits, Func<bool> current)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var screen = OpenPanel("操作确认", () => completion.TrySetResult(false), dialog: true);
        var subtitle = Label(screen, frame ? "请核对预跑范围与现场" : "请核对现场、工作原点与加工参数", 13, 2);
        subtitle.SetTextColor(SecondaryText);
        subtitle.Gravity = GravityFlags.Center;
        Gap(screen, 8);
        var previewView = new SkiaSharp.Views.Android.SKCanvasView(this)
        {
            Background = Surface(QuietColor, 12), ClipToOutline = true, ContentDescription = "实际任务预览"
        };
        var previewHeight = Math.Clamp((appPanel.Height - appPanel.PaddingTop - appPanel.PaddingBottom - Dp(430)), Dp(72), Dp(136));
        screen.AddView(previewView, new LinearLayout.LayoutParams(-1, previewHeight));
        previewView.PaintSurface += (_, e) => DrawFit(e.Surface.Canvas, analysis, e.Info.Width, e.Info.Height, Dp(8));
        var file = Label(screen, fileName, 14, 1);
        file.Typeface = MediumFont;
        file.Ellipsize = TextUtils.TruncateAt.Middle;
        file.ContentDescription = fileName;
        var summary = Column();
        summary.Background = Surface(QuietColor, 14);
        summary.SetPadding(Dp(10), Dp(5), Dp(10), Dp(5));
        screen.AddView(summary, new LinearLayout.LayoutParams(-1, -2));
        void Detail(string title, string value, int lines = 1)
        {
            var row = Row(summary);
            var key = Label(row, title, 11, 1);
            key.LayoutParameters = new LinearLayout.LayoutParams(Dp(50), -2);
            key.SetTextColor(SecondaryText);
            var description = Label(row, value, 12, lines);
            description.Gravity = GravityFlags.End;
            description.LayoutParameters = new LinearLayout.LayoutParams(0, -2, 1);
        }
        Detail("起点", $"X {origin.X:0.###} · Y {origin.Y:0.###} mm", 2);
        Detail("范围", $"X {analysis.MinX:0.###}–{analysis.MaxX:0.###} mm\nY {analysis.MinY:0.###}–{analysis.MaxY:0.###} mm", 2);
        Detail("工作区", $"{limits.Width:0.##} × {limits.Height:0.##} mm");
        Detail("参数", analysis.ParameterSummary(snapshot.MaxPower).Replace(" · F ", "\nF ", StringComparison.Ordinal), 3);
        Detail("上限", $"S {snapshot.MaxPower} · F {limits.MaxFeed}", 2);
        var duration = TimeSpan.FromSeconds(analysis.EstimatedSeconds);
        Detail("预计", $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00} · {analysis.Plan.Lines.Count} 行");
        Gap(screen, 6);
        var action = AddDialogActions(screen, completion, frame ? "确认范围预跑" : "确认开始加工");
        refreshConfirmation = () =>
        {
            if (current()) return;
            action.Enabled = false;
            subtitle.Text = "设备或作品已变化，请返回重新预览";
            refreshConfirmation = null;
        };
        return completion.Task;
    }

    private Button AddDialogActions(LinearLayout screen, TaskCompletionSource<bool> completion, string title)
    {
        var footer = Row(screen);
        var cancel = Button(footer, "取消", () => { ClosePanel(); return Task.CompletedTask; });
        cancel.ContentDescription = "返回";
        var confirm = Button(footer, title, () =>
        {
            panelCancelled = null;
            ClosePanel();
            completion.TrySetResult(true);
            return Task.CompletedTask;
        }, primary: true);
        confirm.SetPadding(Dp(4), 0, Dp(4), 0);
        if (confirm.LayoutParameters is LinearLayout.LayoutParams layout) layout.Weight = 1.45f;
        return confirm;
    }

    private void Choices(string title, IReadOnlyList<string> options, Func<int, Task> choose, int selected = -1)
    {
        var screen = OpenPanel(title); long revision = panelRevision; var list = new LinearLayout(this) { Orientation = Orientation.Vertical }; screen.AddView(list, new LinearLayout.LayoutParams(-1, 0, 1));
        int page = 0, pageSize = 12; int columns = options.Count > 6 ? 2 : 1;
        var rows = new List<LinearLayout>();
        Button previous = null!, next = null!;
        var navigation = Row(screen); navigation.Visibility = ViewStates.Gone;
        previous = Button(navigation, "上一页", () => { page--; Render(); return Task.CompletedTask; });
        next = Button(navigation, "下一页", () => { page++; Render(); return Task.CompletedTask; });
        Button(screen, "返回", () => { ClosePanel(); return Task.CompletedTask; });
        for (int i = 0; i < options.Count; i++)
        {
            if (i % columns == 0) rows.Add(Row(list));
            int index = i;
            var choice = Button(rows[^1], (index == selected ? "✓ " : "") + options[i], async () => { if (revision != panelRevision) return; ClosePanel(); await choose(index); });
            choice.ContentDescription = options[i]; choice.TextSize = columns > 1 ? 11 : 13; StyleButton(choice, index == selected);
        }
        void Render()
        {
            page = Math.Clamp(page, 0, Math.Max(0, (options.Count - 1) / pageSize));
            for (int i = 0; i < rows.Count; i++) rows[i].Visibility = i * columns >= page * pageSize && i * columns < (page + 1) * pageSize ? ViewStates.Visible : ViewStates.Gone;
            previous.Visibility = page == 0 ? ViewStates.Invisible : ViewStates.Visible;
            next.Visibility = (page + 1) * pageSize >= options.Count ? ViewStates.Invisible : ViewStates.Visible;
        }
        void Reflow()
        {
            if (IsDestroyed || revision != panelRevision || list.Height <= 0) return;
            var first = rows.FirstOrDefault(row => row.Visibility == ViewStates.Visible); int itemHeight = first?.Height ?? 0;
            if (first?.LayoutParameters is ViewGroup.MarginLayoutParams margin) itemHeight += margin.TopMargin + margin.BottomMargin;
            if (itemHeight <= 0) itemHeight = Dp(54);
            int fullHeight = list.Height + (navigation.Visibility == ViewStates.Visible ? navigation.Height : 0);
            bool fits = (long)((options.Count + columns - 1) / columns) * itemHeight <= fullHeight;
            int available = fullHeight - (fits ? 0 : Math.Max(navigation.Height, Dp(54)));
            int capacity = Math.Max(columns, available / itemHeight * columns);
            var visibility = fits ? ViewStates.Gone : ViewStates.Visible;
            if (capacity == pageSize && navigation.Visibility == visibility) return;
            pageSize = capacity; navigation.Visibility = visibility; Render();
            list.Post(Reflow);
        }
        list.LayoutChange += (_, _) => list.Post(Reflow); Render(); list.Post(Reflow);
    }

    private void ShowPagedText(string title, string message, Action<LinearLayout>? footer = null, Func<Task>? back = null)
    {
        if (IsDestroyed) return;
        int pageIndex = 0; string[] chunks = [message.Replace("\r", "")];
        var screen = OpenPanel(title);
        var text = new TextView(this) { Text = message, TextSize = 14 }; text.SetTextColor(TextColor); text.SetPadding(Dp(4), Dp(4), Dp(4), Dp(4));
        screen.AddView(text, new LinearLayout.LayoutParams(-1, 0, 1));
        Button previous = null!, next = null!; TextView counter = null!;
        var pager = Row(screen); previous = Button(pager, "上一页", () => { pageIndex--; Render(); return Task.CompletedTask; });
        counter = Label(pager, "", 12, 1); next = Button(pager, "下一页", () => { pageIndex++; Render(); return Task.CompletedTask; }); pager.Visibility = ViewStates.Gone;
        footer?.Invoke(screen);
        Button(screen, back is null ? "返回" : "返回设备列表", async () => { ClosePanel(); if (back is not null) await back(); });
        void Render()
        {
            pageIndex = Math.Clamp(pageIndex, 0, chunks.Length - 1); SetLabel(text, chunks[pageIndex]); SetLabel(counter, $"{pageIndex + 1}/{chunks.Length}");
            previous.Visibility = pageIndex == 0 ? ViewStates.Invisible : ViewStates.Visible; next.Visibility = pageIndex + 1 == chunks.Length ? ViewStates.Invisible : ViewStates.Visible;
        }
        void Reflow()
        {
            int width = text.Width - text.PaddingLeft - text.PaddingRight, height = text.Height - text.PaddingTop - text.PaddingBottom;
            if (width <= 0 || height <= 0) return;
            using var value = new Java.Lang.String(message.Replace("\r", ""));
            using var builder = StaticLayout.Builder.Obtain(value, 0, message.Replace("\r", "").Length, text.Paint!, width)!;
            using var layout = builder.SetIncludePad(true)!.Build()!;
            int fullHeight = height + (pager.Visibility == ViewStates.Visible ? pager.Height : 0);
            if (layout.Height <= fullHeight)
            {
                chunks = [value.ToString()]; pager.Visibility = ViewStates.Gone; Render(); return;
            }
            int available = Math.Max(Dp(48), height - (pager.Visibility == ViewStates.Visible ? 0 : Dp(54)));
            var parts = new List<string>(); int first = 0;
            while (first < layout.LineCount)
            {
                int last = first;
                while (last + 1 < layout.LineCount && layout.GetLineBottom(last + 1) - layout.GetLineTop(first) <= available) last++;
                int start = layout.GetLineStart(first), end = layout.GetLineEnd(last);
                parts.Add(value.ToString()[start..end].TrimEnd('\n')); first = last + 1;
            }
            chunks = parts.ToArray(); pager.Visibility = ViewStates.Visible; Render();
        }
        text.LayoutChange += (_, _) => Reflow(); screen.Post(Reflow);
    }

    private void ShowMessage(string title, string message) => ShowPagedText(title, message);
    private void ShowError(string message) => ShowNotice(message, true);
    private void ShowInfo(string message) => ShowNotice(message, false);
    private void ShowNotice(string message, bool error)
    {
        if (IsDestroyed) return;
        if (!error && noticeError && notice is not null) return;
        notice = message;
        noticeError = error;
        noticeDeadline = SystemClock.ElapsedRealtime() + 8000;
        RefreshStatus();
        if (statusBar.Visibility == ViewStates.Visible) Reveal(statusBar, 200);
    }

    private string? CurrentFailure()
    {
        var snapshot = CurrentSession()?.Snapshot;
        if (snapshot?.Connection == "Lost") return "连接中断 · " + (snapshot.Error ?? "请重新连接");
        return snapshot?.Error ?? DeviceExecutionService.Current?.ConnectionError ?? SimulationService.Current?.ConnectionError;
    }

    private void ClearNotice()
    {
        notice = null;
        noticeError = false;
        dismissedFailure = CurrentFailure();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (PanelVisible) { statusBar.Visibility = ViewStates.Gone; return; }
        if (!noticeError && SystemClock.ElapsedRealtime() >= noticeDeadline) notice = null;
        var failure = CurrentFailure();
        if (failure != dismissedFailure) dismissedFailure = null;
        var activeFailure = failure != dismissedFailure ? failure : null;
        var message = activeFailure ?? notice;
        if (message is null)
        {
            statusBar.Visibility = ViewStates.Gone;
            return;
        }
        bool error = activeFailure is not null || noticeError;
        if (statusBar.Background is null || displayedError != error)
        {
            statusBar.Background = Surface(error ? (Dark ? "#493125" : "#FFF0DF") : CardColor);
            displayedError = error;
        }
        if (statusBar.LayoutParameters is FrameLayout.LayoutParams position &&
            (position.TopMargin != root.PaddingTop + Dp(8) || position.LeftMargin != root.PaddingLeft + Dp(16) ||
             position.RightMargin != root.PaddingRight + Dp(16)))
        {
            position.SetMargins(root.PaddingLeft + Dp(16), root.PaddingTop + Dp(8), root.PaddingRight + Dp(16), 0);
            statusBar.LayoutParameters = position;
        }
        SetLabel(status, message);
        statusBar.Visibility = ViewStates.Visible;
    }
}
