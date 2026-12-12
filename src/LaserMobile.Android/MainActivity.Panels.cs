using Android.OS;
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
    private string? notice;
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
        appPanel.Clickable = true;
        appPanel.Visibility = ViewStates.Visible;
        appPanel.SetBackgroundColor(Android.Graphics.Color.ParseColor(dialog ? "#43000000" : PageColor));
        var screen = Column();
        screen.Clickable = true;
        screen.Background = Card(20);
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
        Reveal(screen);
        return screen;
    }
    private void ClosePanel()
    {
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
        if (wasVisible) { for (int i = 0; i < pages.Count; i++) { ResetMotion(pages[i]); pages[i].Visibility = i == currentPage ? ViewStates.Visible : ViewStates.Gone; } Reveal(pages[currentPage]); }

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

    private Task<bool> ConfirmProcessing(bool frame, LaserMobile.Domain.ProgramAnalysis analysis, string details)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var screen = OpenPanel("操作确认", () => completion.TrySetResult(false), dialog: true);
        var subtitle = Label(screen, frame ? "请预览范围并确认预跑" : "请预览效果并确认开始加工", 16, 2);
        subtitle.Gravity = GravityFlags.Center;
        Gap(screen, 8);
        var previewView = new SkiaSharp.Views.Android.SKCanvasView(this)
        {
            Background = Surface(QuietColor, 12), ClipToOutline = true, ContentDescription = "实际任务预览"
        };
        screen.AddView(previewView, new LinearLayout.LayoutParams(-1, Dp(127)));
        previewView.PaintSurface += (_, e) => DrawFit(e.Surface.Canvas, analysis, e.Info.Width, e.Info.Height, Dp(8));
        var info = Label(screen, details, 12, 12);
        info.SetTextColor(SecondaryText);
        info.SetPadding(Dp(4), Dp(6), Dp(4), 0);
        var check = new CheckBox(this)
        {
            Text = "已检查现场、工作原点与加工参数",
            ContentDescription = "已检查现场、工作原点与加工参数",
            TextSize = 13, Typeface = UiFont
        };
        check.SetTextColor(TextColor);
        check.SetMinHeight(Dp(46));
        screen.AddView(check, new LinearLayout.LayoutParams(-1, -2));
        var action = AddDialogActions(screen, completion, frame ? "范围预跑" : "开始加工");
        action.ContentDescription = "确认";
        action.Enabled = false;
        check.CheckedChange += (_, _) => action.Enabled = check.Checked;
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
        notice = message; statusBar.Visibility = ViewStates.Visible; noticeClose.Visibility = ViewStates.Visible;
        statusBar.Background = Surface(error ? (Dark ? "#3B301E" : "#FFF1D6") : (CardColor));
        RefreshStatus(); Reveal(statusBar);
    }
    private void ClearNotice()
    {
        notice = null; statusBar.Visibility = ViewStates.Gone; noticeClose.Visibility = ViewStates.Gone;
        statusBar.Background = Surface(CardColor); RefreshStatus();
    }
    private void RefreshStatus()
    {
        var snapshot = CurrentSession()?.Snapshot; string mode = SimulationService.Current?.Session is not null ? "演示设备" : "USB";
        string connection = snapshot is null ? "未连接 · 可体验完整演示" : $"{mode} · {(snapshot.Connection == "Connected" ? snapshot.Machine : "连接中断")} · {(snapshot.IsArmed ? "已就绪" : "待确认就绪")}";
        string? failure = DeviceExecutionService.Current?.ConnectionError ?? SimulationService.Current?.ConnectionError;
        SetLabel(status, notice ?? failure ?? connection);
        statusBar.Visibility = notice is not null || failure is not null ? ViewStates.Visible : ViewStates.Gone;
    }
}
