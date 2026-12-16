using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using MyLens.Models;

namespace MyLens.Services;

public static class WindowEnumerationService
{
    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;

    public static IReadOnlyList<Int32Rect> CaptureVisibleWindowBounds(IReadOnlySet<IntPtr>? excludeHwnds = null)
    {
        var list = new List<Int32Rect>();
        EnumWindows((IntPtr hwnd, IntPtr _) =>
        {
            if (excludeHwnds is not null && excludeHwnds.Contains(hwnd)) return true;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;

            long exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
            if ((exStyle & WsExToolWindow) != 0) return true;

            if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            var clsBuf = new StringBuilder(128);
            GetClassNameW(hwnd, clsBuf, clsBuf.Capacity);
            string cls = clsBuf.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Windows.UI.Core.CoreWindow")
                return true;

            RECT rect;
            if (DwmGetWindowAttributeRect(hwnd, DwmwaExtendedFrameBounds, out rect, Marshal.SizeOf<RECT>()) != 0)
            {
                if (!GetWindowRect(hwnd, out rect)) return true;
            }

            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w >= 24 && h >= 24)
            {
                list.Add(new Int32Rect(rect.Left, rect.Top, w, h));
            }
            return true;
        }, IntPtr.Zero);

        return list;
    }

    public static Rect HitTestMonitorWindowRectDip(
        IReadOnlyList<Int32Rect> zOrderWindowRectsPhysical,
        MonitorSnapshot snap,
        Point cursorDip)
    {
        int physX = snap.PhysicalBounds.X + (int)Math.Round(cursorDip.X * snap.DpiScaleX);
        int physY = snap.PhysicalBounds.Y + (int)Math.Round(cursorDip.Y * snap.DpiScaleY);

        int monLeft = snap.PhysicalBounds.X;
        int monTop = snap.PhysicalBounds.Y;
        int monRight = monLeft + snap.PhysicalBounds.Width;
        int monBottom = monTop + snap.PhysicalBounds.Height;

        foreach (var w in zOrderWindowRectsPhysical)
        {
            if (physX >= w.X && physX < w.X + w.Width &&
                physY >= w.Y && physY < w.Y + w.Height)
            {
                int cl = Math.Max(monLeft, w.X);
                int ct = Math.Max(monTop, w.Y);
                int cr = Math.Min(monRight, w.X + w.Width);
                int cb = Math.Min(monBottom, w.Y + w.Height);
                if (cr > cl && cb > ct)
                {
                    return new Rect(
                        (cl - monLeft) / snap.DpiScaleX,
                        (ct - monTop) / snap.DpiScaleY,
                        (cr - cl) / snap.DpiScaleX,
                        (cb - ct) / snap.DpiScaleY);
                }
            }
        }

        return new Rect(0, 0, snap.DipWidth, snap.DipHeight);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeRect(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
