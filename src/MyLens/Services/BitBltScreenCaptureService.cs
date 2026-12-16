using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLens.Models;

namespace MyLens.Services;

public sealed class BitBltScreenCaptureService : IScreenCaptureService
{
    private const int Srccopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;
    private const uint MonitorInfoPrimary = 0x00000001;
    private const int MdtEffectiveDpi = 0;

    public IReadOnlyList<MonitorLayoutInfo> GetMonitorLayouts()
    {
        var list = new List<MonitorLayoutInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfoW(hMon, ref mi)) return true;

            uint dpiX = 96, dpiY = 96;
            if (GetDpiForMonitor(hMon, MdtEffectiveDpi, out uint dx, out uint dy) == 0)
            {
                dpiX = dx;
                dpiY = dy;
            }

            int left = mi.rcMonitor.Left;
            int top = mi.rcMonitor.Top;
            int width = Math.Max(1, mi.rcMonitor.Right - mi.rcMonitor.Left);
            int height = Math.Max(1, mi.rcMonitor.Bottom - mi.rcMonitor.Top);

            list.Add(new MonitorLayoutInfo(
                mi.szDevice,
                new Int32Rect(left, top, width, height),
                dpiX / 96.0,
                dpiY / 96.0,
                (mi.dwFlags & MonitorInfoPrimary) != 0));
            return true;
        }, IntPtr.Zero);

        return list;
    }

    public IReadOnlyList<MonitorSnapshot> CaptureAllMonitors()
    {
        var layouts = GetMonitorLayouts();
        var snapshots = new List<MonitorSnapshot>(layouts.Count);

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            throw new InvalidOperationException("Failed to acquire desktop DC for BitBlt capture.");

        try
        {
            foreach (var layout in layouts)
            {
                BitmapSource bmp = CaptureRectToFrozenBitmap(
                    screenDc,
                    layout.PhysicalBounds,
                    layout.DpiScaleX,
                    layout.DpiScaleY);

                snapshots.Add(new MonitorSnapshot(
                    layout.DeviceName,
                    layout.PhysicalBounds,
                    layout.DpiScaleX,
                    layout.DpiScaleY,
                    layout.IsPrimary,
                    bmp));
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        return snapshots;
    }

    public Point GetCursorPhysicalPosition()
    {
        return GetCursorPos(out POINT pt) ? new Point(pt.X, pt.Y) : new Point(0, 0);
    }

    private static BitmapSource CaptureRectToFrozenBitmap(
        IntPtr screenDc,
        Int32Rect bounds,
        double dpiScaleX,
        double dpiScaleY)
    {
        int w = bounds.Width;
        int h = bounds.Height;
        int stride = w * 4;

        IntPtr memDc = CreateCompatibleDC(screenDc);
        if (memDc == IntPtr.Zero)
            throw new InvalidOperationException("CreateCompatibleDC failed.");

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            }
        };

        IntPtr hBitmap = CreateDIBSection(memDc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
        if (hBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero)
        {
            DeleteDC(memDc);
            throw new InvalidOperationException("CreateDIBSection failed.");
        }

        IntPtr oldObj = SelectObject(memDc, hBitmap);
        try
        {
            if (!BitBlt(memDc, 0, 0, w, h, screenDc, bounds.X, bounds.Y, Srccopy | CaptureBlt))
            {
                throw new InvalidOperationException($"BitBlt failed with Win32 error {Marshal.GetLastWin32Error()}.");
            }

            var bitmap = BitmapSource.Create(
                w,
                h,
                96.0 * dpiScaleX,
                96.0 * dpiScaleY,
                PixelFormats.Bgra32,
                null,
                bitsPtr,
                stride * h,
                stride);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            SelectObject(memDc, oldObj);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
        }
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(
        IntPtr hdcDest, int xDest, int yDest, int width, int height,
        IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }
}
