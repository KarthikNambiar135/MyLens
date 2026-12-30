using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MyLens.Services;

/// <summary>
/// Closed-form damped harmonic oscillator easing modeled directly on fursonek/smooth's
/// crates/motion spring physics. Runs natively on WPF's GPU animation thread with zero
/// background CPU spin when idle.
/// </summary>
public sealed class SmoothSpringEase : EasingFunctionBase
{
    public static readonly DependencyProperty OmegaProperty = DependencyProperty.Register(
        nameof(Omega), typeof(double), typeof(SmoothSpringEase), new PropertyMetadata(15.0));

    public static readonly DependencyProperty ZetaProperty = DependencyProperty.Register(
        nameof(Zeta), typeof(double), typeof(SmoothSpringEase), new PropertyMetadata(0.78));

    public static readonly DependencyProperty SettleSecondsProperty = DependencyProperty.Register(
        nameof(SettleSeconds), typeof(double), typeof(SmoothSpringEase), new PropertyMetadata(0.45));

    public double Omega
    {
        get => (double)GetValue(OmegaProperty);
        set => SetValue(OmegaProperty, value);
    }

    public double Zeta
    {
        get => (double)GetValue(ZetaProperty);
        set => SetValue(ZetaProperty, value);
    }

    public double SettleSeconds
    {
        get => (double)GetValue(SettleSecondsProperty);
        set => SetValue(SettleSecondsProperty, value);
    }

    public SmoothSpringEase()
    {
        EasingMode = EasingMode.EaseIn;
    }

    protected override double EaseInCore(double normalizedTime) =>
        EvaluateSpring(normalizedTime * Math.Max(0.05, SettleSeconds), Omega, Zeta);

    public static double EvaluateSpring(double t, double omega, double zeta)
    {
        if (t <= 0.0) return 0.0;
        double d = -1.0;

        if (Math.Abs(zeta - 1.0) < 1e-3)
        {
            double c = omega * d;
            double e = Math.Exp(-omega * t);
            return 1.0 + (d + c * t) * e;
        }

        if (zeta < 1.0)
        {
            double wd = omega * Math.Sqrt(1.0 - zeta * zeta);
            double e = Math.Exp(-zeta * omega * t);
            double b = (zeta * omega * d) / wd;
            return 1.0 + e * (d * Math.Cos(wd * t) + b * Math.Sin(wd * t));
        }

        double q = omega * Math.Sqrt(zeta * zeta - 1.0);
        double r1 = -zeta * omega + q;
        double r2 = -zeta * omega - q;
        double c2 = (-r1 * d) / (r2 - r1);
        double c1 = d - c2;
        return 1.0 + c1 * Math.Exp(r1 * t) + c2 * Math.Exp(r2 * t);
    }

    public static double ComputeSettleSeconds(double omega, double zeta, double eps = 0.001)
    {
        double decay = zeta <= 1.0
            ? zeta * omega
            : omega * (zeta - Math.Sqrt(zeta * zeta - 1.0));
        return Math.Clamp(-Math.Log(eps) / Math.Max(0.5, decay), 0.14, 0.9);
    }

    protected override Freezable CreateInstanceCore() => new SmoothSpringEase();
}

public static class UiMotionHelper
{
    // Motion tokens adapted directly from fursonek/smooth (crates/motion/src/lib.rs)
    public static readonly SmoothSpringEase PanelEase = CreateFrozenSpring(omega: 15.0, zeta: 0.78);
    public static readonly SmoothSpringEase RetreatEase = CreateFrozenSpring(omega: 19.0, zeta: 1.0);
    public static readonly SmoothSpringEase FollowEase = CreateFrozenSpring(omega: 22.0, zeta: 0.82);
    public static readonly SmoothSpringEase FeedbackEase = CreateFrozenSpring(omega: 32.0, zeta: 1.0);
    private static readonly CubicEase FadeEase = CreateFrozenCubic();

    public static bool AnimationsEnabled => SystemParameters.ClientAreaAnimation;

    private static SmoothSpringEase CreateFrozenSpring(double omega, double zeta)
    {
        var ease = new SmoothSpringEase
        {
            Omega = omega,
            Zeta = zeta,
            SettleSeconds = SmoothSpringEase.ComputeSettleSeconds(omega, zeta),
            EasingMode = EasingMode.EaseIn
        };
        ease.Freeze();
        return ease;
    }

    private static CubicEase CreateFrozenCubic()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static TransformGroup EnsureTransformGroup(UIElement element, out ScaleTransform scale, out TranslateTransform translate)
    {
        if (element.RenderTransform is TransformGroup group &&
            group.Children.Count >= 2 &&
            group.Children[0] is ScaleTransform s &&
            group.Children[1] is TranslateTransform t)
        {
            scale = s;
            translate = t;
            return group;
        }

        scale = new ScaleTransform(1.0, 1.0);
        translate = new TranslateTransform(0.0, 0.0);
        group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        element.RenderTransform = group;
        return group;
    }

    /// <summary>
    /// Smoothly glides an element into place with fursonek/smooth's Panel spring + fade.
    /// </summary>
    public static void AnimateReveal(
        UIElement element,
        double fromY = -6.0,
        double fromOpacity = 0.25,
        int durationMs = 300,
        double fromScale = 0.97)
    {
        EnsureTransformGroup(element, out var st, out var tt);
        element.RenderTransformOrigin = new Point(0.5, 0.5);

        if (!AnimationsEnabled)
        {
            element.Opacity = 1.0;
            tt.X = 0;
            tt.Y = 0;
            st.ScaleX = 1;
            st.ScaleY = 1;
            return;
        }

        var springDur = TimeSpan.FromMilliseconds(durationMs);
        var fadeDur = TimeSpan.FromMilliseconds(Math.Min(170, durationMs));

        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(fromOpacity, 1.0, fadeDur) { EasingFunction = FadeEase },
            HandoffBehavior.SnapshotAndReplace);

        tt.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(fromY, 0.0, springDur) { EasingFunction = PanelEase },
            HandoffBehavior.SnapshotAndReplace);

        st.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(fromScale, 1.0, springDur) { EasingFunction = PanelEase },
            HandoffBehavior.SnapshotAndReplace);

        st.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(fromScale, 1.0, springDur) { EasingFunction = PanelEase },
            HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Smoothly glides a floating bar/pill into view with the Panel spring.
    /// </summary>
    public static void AnimatePopIn(UIElement element, double fromY = 8.0) =>
        AnimateReveal(element, fromY: fromY, fromOpacity: 0.0, durationMs: 320, fromScale: 0.94);

    /// <summary>
    /// Glides a docked side panel open horizontally (positive slideDistance for right dock, negative for left dock).
    /// </summary>
    public static void AnimateDrawerOpen(UIElement panel, double slideDistance = 34.0)
    {
        EnsureTransformGroup(panel, out var st, out var tt);
        panel.RenderTransformOrigin = slideDistance >= 0 ? new Point(1.0, 0.5) : new Point(0.0, 0.5);

        if (!AnimationsEnabled)
        {
            panel.Opacity = 1.0;
            tt.X = 0;
            st.ScaleX = 1;
            st.ScaleY = 1;
            return;
        }

        var springDur = TimeSpan.FromMilliseconds(360);
        var fadeDur = TimeSpan.FromMilliseconds(160);

        panel.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0.0, 1.0, fadeDur) { EasingFunction = FadeEase },
            HandoffBehavior.SnapshotAndReplace);

        tt.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(slideDistance, 0.0, springDur) { EasingFunction = PanelEase },
            HandoffBehavior.SnapshotAndReplace);

        st.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.96, 1.0, springDur) { EasingFunction = PanelEase },
            HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Smoothly glides an active mode indicator pill along X and Width (fursonek/smooth Follow spring).
    /// </summary>
    public static void GlideIndicator(FrameworkElement indicator, double targetX, double targetWidth)
    {
        if (indicator.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform(targetX, 0);
            indicator.RenderTransform = tt;
            indicator.Width = targetWidth;
            indicator.Opacity = 1.0;
            return;
        }

        if (!AnimationsEnabled || indicator.Opacity < 0.05 || double.IsNaN(indicator.Width) || indicator.Width <= 0)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            indicator.BeginAnimation(FrameworkElement.WidthProperty, null);
            tt.X = targetX;
            indicator.Width = targetWidth;
            if (AnimationsEnabled)
            {
                indicator.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = FadeEase },
                    HandoffBehavior.SnapshotAndReplace);
            }
            else
            {
                indicator.Opacity = 1.0;
            }
            return;
        }

        var dur = TimeSpan.FromMilliseconds(280);
        tt.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(targetX, dur) { EasingFunction = FollowEase },
            HandoffBehavior.SnapshotAndReplace);
        indicator.BeginAnimation(FrameworkElement.WidthProperty,
            new DoubleAnimation(targetWidth, dur) { EasingFunction = FollowEase },
            HandoffBehavior.SnapshotAndReplace);
    }

    public static void FadeOutIndicator(FrameworkElement indicator)
    {
        if (!AnimationsEnabled)
        {
            indicator.Opacity = 0.0;
            return;
        }

        indicator.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = RetreatEase },
            HandoffBehavior.SnapshotAndReplace);
    }
}
