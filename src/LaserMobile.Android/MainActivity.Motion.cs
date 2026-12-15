using Android.Views;
using Android.Views.Animations;
using Android.Provider;
namespace LaserMobile.AndroidApp;
public sealed partial class MainActivity
{
    private bool MotionEnabled => visible && !ReduceMotion &&
        Settings.Global.GetFloat(ContentResolver, Settings.Global.AnimatorDurationScale, 1) != 0;

    private void Reveal(View view, int millis = 180, bool dialog = false)
    {
        ResetMotion(view);
        if (!MotionEnabled) return;
        view.Alpha = .35f;
        view.TranslationY = dialog ? 0 : Dp(6);
        if (dialog) view.ScaleX = view.ScaleY = .96f;
        view.Animate()?.Alpha(1)?.TranslationY(0)?.ScaleX(1)?.ScaleY(1)?.SetDuration(millis)
            ?.SetInterpolator(new DecelerateInterpolator(1.6f))?.Start();
    }

    private void BindPressMotion(View view)
    {
        view.Touch += (_, args) =>
        {
            args.Handled = false; // Android still owns the click, ripple and cancellation.
            var action = args.Event?.ActionMasked;
            if (action is not (MotionEventActions.Down or MotionEventActions.Up or MotionEventActions.Cancel)) return;
            if (!MotionEnabled || !view.Enabled)
            {
                ResetMotion(view);
                return;
            }
            bool pressed = action == MotionEventActions.Down;
            float scale = pressed ? .975f : 1;
            view.Animate()?.ScaleX(scale)?.ScaleY(scale)?.SetDuration(pressed ? 80 : 120)
                ?.SetInterpolator(new DecelerateInterpolator())?.Start();
        };
    }

    private static void ResetMotion(View view)
    {
        view.Animate()?.Cancel();
        view.Alpha = 1;
        view.TranslationY = 0;
        view.ScaleX = view.ScaleY = 1;
    }
}
