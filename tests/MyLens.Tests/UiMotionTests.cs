using MyLens.Services;

namespace MyLens.Tests;

public class UiMotionTests
{
    [Fact]
    public void SmoothSpringEase_PanelSettlesWithGentleOvershoot()
    {
        double settle = SmoothSpringEase.ComputeSettleSeconds(15.0, 0.78);
        Assert.Equal(0.0, SmoothSpringEase.EvaluateSpring(0.0, 15.0, 0.78), precision: 4);

        double peak = Enumerable.Range(0, 200)
            .Select(i => SmoothSpringEase.EvaluateSpring(i / 200.0 * settle, 15.0, 0.78))
            .Max();

        Assert.InRange(peak, 1.01, 1.05);
        Assert.InRange(SmoothSpringEase.EvaluateSpring(settle * 1.5, 15.0, 0.78), 0.998, 1.002);
    }

    [Fact]
    public void SmoothSpringEase_RetreatCriticallyDampedNeverOvershoots()
    {
        double settle = SmoothSpringEase.ComputeSettleSeconds(19.0, 1.0);
        double peak = Enumerable.Range(0, 200)
            .Select(i => SmoothSpringEase.EvaluateSpring(i / 200.0 * settle, 19.0, 1.0))
            .Max();

        Assert.True(peak <= 1.0005, $"Expected critically damped retreat not to overshoot, got {peak:F4}");
        Assert.InRange(SmoothSpringEase.EvaluateSpring(settle * 1.5, 19.0, 1.0), 0.998, 1.002);
    }
}
