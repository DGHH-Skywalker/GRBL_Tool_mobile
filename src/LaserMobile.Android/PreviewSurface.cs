using Android.Content;
using Android.Views;
using SkiaSharp.Views.Android;

namespace LaserMobile.AndroidApp;

/// <summary>Pan and zoom for one preview. Touch offsets are in view pixels.</summary>
internal sealed class PreviewSurface : SKCanvasView
{
    private float focusX, focusY, span;
    private bool tracking;

    public PreviewSurface(Context context, Func<bool> hasContent) : base(context)
    {
        Touch += (_, args) =>
        {
            if (args.Event is not { } motion) return;
            args.Handled = hasContent() && TrackTouch(motion);
        };
    }

    public float Zoom { get; private set; } = 1;
    public float OffsetX { get; private set; }
    public float OffsetY { get; private set; }
    public bool IsFitted => Zoom == 1 && OffsetX == 0 && OffsetY == 0;
    public event Action? ViewportChanged;

    public void Fit()
    {
        Zoom = 1;
        OffsetX = OffsetY = 0;
        tracking = false;
        Redraw();
    }

    private bool TrackTouch(MotionEvent motion)
    {
        // Rebase on pointer changes so lifting either finger never jumps the artwork.
        switch (motion.ActionMasked)
        {
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                tracking = false;
                return true;
            case MotionEventActions.Down:
            case MotionEventActions.PointerDown:
                tracking = Measure(motion, -1, out focusX, out focusY, out span);
                return true;
            case MotionEventActions.PointerUp:
                tracking = Measure(motion, motion.ActionIndex, out focusX, out focusY, out span);
                return true;
            case MotionEventActions.Move:
                if (!Measure(motion, -1, out float x, out float y, out float distance)) return true;
                if (tracking)
                {
                    float nextZoom = span > 1 && distance > 1 ? Math.Clamp(Zoom * distance / span, .2f, 20f) : Zoom;
                    float ratio = nextZoom / Zoom;
                    // Keep the point under the gesture midpoint anchored as the view scales and pans.
                    OffsetX = x - Width / 2f - (focusX - Width / 2f - OffsetX) * ratio;
                    OffsetY = y - Height / 2f - (focusY - Height / 2f - OffsetY) * ratio;
                    Zoom = nextZoom;
                    Redraw();
                }
                focusX = x;
                focusY = y;
                span = distance;
                tracking = true;
                return true;
            default:
                return true;
        }
    }

    private static bool Measure(MotionEvent motion, int skip, out float x, out float y, out float distance)
    {
        int count = motion.PointerCount - (skip >= 0 ? 1 : 0);
        x = y = distance = 0;
        if (count == 0) return false;
        int first = skip == 0 ? 1 : 0;
        x = motion.GetX(first);
        y = motion.GetY(first);
        if (count == 1) return true;
        int second = skip is 0 or 1 ? 2 : 1;
        float dx = motion.GetX(second) - x, dy = motion.GetY(second) - y;
        x += dx / 2;
        y += dy / 2;
        distance = MathF.Sqrt(dx * dx + dy * dy);
        return true;
    }

    private void Redraw()
    {
        Invalidate();
        ViewportChanged?.Invoke();
    }
}
