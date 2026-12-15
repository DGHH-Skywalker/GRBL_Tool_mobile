using Android.Views;
using Android.Widget;
using LaserMobile.AndroidApp.Services;

namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    private static readonly string[] AppearanceOptions = ["跟随系统", "浅色", "深色"];
    private int? appliedAppearance;
    private int Appearance => Math.Clamp(preferences.GetInt("appearance", 0), 0, 2);
    private bool ThemeDark => (appliedAppearance ??= Appearance) switch
    {
        1 => false,
        2 => true,
        _ => ((int)Resources!.Configuration!.UiMode & 0x30) == 0x20
    };
    private bool ReduceMotion => preferences.GetBoolean("reduceMotion", false);

    private void ChooseAppearance(TextView value)
    {
        Choices("外观", AppearanceOptions, index =>
        {
            if (index == Appearance) return Task.CompletedTask;
            preferences.Edit()!.PutInt("appearance", index)!.Apply();
            value.Text = AppearanceOptions[index];
            if (index != appliedAppearance)
            {
                if (converting || importing || SessionMonitor.Active(CurrentSession()?.Snapshot.Execution?.State))
                    ShowInfo("外观已保存，将在下次启动时应用");
                else Recreate();
            }
            return Task.CompletedTask;
        }, Appearance);
    }

    private void ShowStorage()
    {
        var screen = OpenPanel("存储管理", dialog: true);
        var path = Path.Combine(FilesDir!.AbsolutePath, "jobs");
        var jobs = Label(screen, "正在读取任务文件…", 14, 2);
        var cache = Label(screen, "", 14, 2);
        void UpdateCache() => SetLabel(cache, $"算法缩略图 · {samples.Count} 张 · {samples.Values.Sum(item => item.Length) / 1024.0:0.#} KB");
        UpdateCache();
        _ = ReadStorage();
        async Task ReadStorage()
        {
            try
            {
                var sizes = await Task.Run(() => new DirectoryInfo(path).EnumerateFiles("*.json").Select(f => f.Length).ToArray());
                if (!IsDestroyed && jobs.IsAttachedToWindow) SetLabel(jobs, $"作品 · {sizes.Length} 个 · {sizes.Sum() / 1048576.0:0.##} MiB");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { if (!IsDestroyed) SetLabel(jobs, "无法读取任务文件大小"); }
        }
        Button(screen, "清除缩略图缓存", () => { samples.Clear(); UpdateCache(); return Task.CompletedTask; });
        Button(screen, "管理作品和执行记录", () => { ShowPage(HistoryPage); return Task.CompletedTask; });
        Button(screen, "返回", () => { ClosePanel(); return Task.CompletedTask; });
    }

    private LinearLayout SettingsGroup(LinearLayout parent)
    {
        var group = Column();
        group.Background = Card(18);
        parent.AddView(group, new LinearLayout.LayoutParams(-1, -2) { BottomMargin = Dp(12) });
        return group;
    }

    private void ShowImageLimits(LinearLayout limits)
    {
        if (limits.Parent is ViewGroup previous) previous.RemoveView(limits);
        var panel = OpenPanel("图像大小", HideKeyboard, dialog: true);
        Gap(panel, 8);
        Label(panel, "超出任一上限时，按原比例缩小。", 13).SetTextColor(SecondaryText);
        panel.AddView(limits, new LinearLayout.LayoutParams(-1, -2));
        Button(panel, "返回", () => { ClosePanel(); return Task.CompletedTask; });
    }
}
