using System.Windows;
using System.Windows.Media.Imaging;

namespace MyLens.Models;

public sealed record MonitorSnapshot(
    string DeviceName,
    Int32Rect PhysicalBounds,
    double DpiScaleX,
    double DpiScaleY,
    bool IsPrimary,
    BitmapSource FrozenBitmap)
{
    public double DipWidth => PhysicalBounds.Width / DpiScaleX;
    public double DipHeight => PhysicalBounds.Height / DpiScaleY;
}
