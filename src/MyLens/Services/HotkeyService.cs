using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MyLens.Services;

public sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 0x4D4C; // "ML"
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkSnapshot = 0x2C;

    private HwndSource? _hwndSource;
    private bool _registered;

    public bool IsRegistered => _registered;
    public int LastWin32Error { get; private set; }

    public event EventHandler? HotkeyPressed;

    public bool RegisterCtrlPrintScreen()
    {
        if (_hwndSource is null)
        {
            var parameters = new HwndSourceParameters("MyLensHotkeySink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ParentWindow = new IntPtr(-3) // HWND_MESSAGE
            };
            _hwndSource = new HwndSource(parameters);
            _hwndSource.AddHook(WndProc);
        }

        _registered = RegisterHotKey(_hwndSource.Handle, HotkeyId, ModControl | ModNoRepeat, VkSnapshot);
        LastWin32Error = _registered ? 0 : Marshal.GetLastWin32Error();

        if (_registered)
            AppLogger.Info("Registered global hotkey Ctrl+PrintScreen.");
        else
            AppLogger.Warn($"Failed to register Ctrl+PrintScreen (Win32 error={LastWin32Error}).");

        return _registered;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_hwndSource is not null)
        {
            if (_registered)
            {
                UnregisterHotKey(_hwndSource.Handle, HotkeyId);
                _registered = false;
            }
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
