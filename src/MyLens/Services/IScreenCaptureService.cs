using System.Windows;
using MyLens.Models;

namespace MyLens.Services;

public sealed record MonitorLayoutInfo(
    string DeviceName,
    Int32Rect PhysicalBounds,
    double DpiScaleX,
    double DpiScaleY,
    bool IsPrimary)
{
    public double DipWidth => PhysicalBounds.Width / DpiScaleX;
    public double DipHeight => PhysicalBounds.Height / DpiScaleY;
}

public interface IScreenCaptureService
{
    IReadOnlyList<MonitorLayoutInfo> GetMonitorLayouts();
    IReadOnlyList<MonitorSnapshot> CaptureAllMonitors();
    Point GetCursorPhysicalPosition();
}
