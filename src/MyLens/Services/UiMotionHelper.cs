using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MyLens.Services;

public static class UiMotionHelper
{
    private static readonly CubicEase EaseOut = CreateFrozenEase();

    private static CubicEase CreateFrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    /// <summary>
    /// Runs a lightweight GPU-composited fade + vertical slide without triggering layout passes.
    /// </summary>
    public static void AnimateReveal(
        UIElement element,
        double fromY = -6.0,
        double fromOpacity = 0.25,
        int durationMs = 140)
    {
        if (element.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            element.RenderTransform = tt;
        }

        var duration = TimeSpan.FromMilliseconds(durationMs);
        var fadeAnim = new DoubleAnimation(fromOpacity, 1.0, duration)
        {
            EasingFunction = EaseOut
        };
        var slideAnim = new DoubleAnimation(fromY, 0.0, duration)
        {
            EasingFunction = EaseOut
        };

        element.BeginAnimation(UIElement.OpacityProperty, fadeAnim, HandoffBehavior.SnapshotAndReplace);
        tt.BeginAnimation(TranslateTransform.YProperty, slideAnim, HandoffBehavior.SnapshotAndReplace);
    }
}
