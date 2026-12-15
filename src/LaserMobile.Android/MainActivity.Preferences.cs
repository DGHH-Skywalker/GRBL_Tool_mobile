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
                // Activity recreation would drop imported image bytes and interrupted edits.
                if (source is not null || converting || importing || SessionMonitor.Active(CurrentSession()?.Snapshot.Execution?.State))
                    ShowInfo("外观已保存，将在下次启动时应用");
                else Recreate();
            }
            return Task.CompletedTask;
        }, Appearance);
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
