using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using MyLens.Models;

namespace MyLens.Services;

public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _startWithWindowsItem;
    private readonly WinForms.ToolStripMenuItem _keepWarmItem;
    private readonly WinForms.ToolStripMenuItem _oliveThemeItem;
    private readonly WinForms.ToolStripMenuItem _blueThemeItem;
    private readonly WinForms.ToolStripMenuItem _whiteThemeItem;
    private Drawing.Icon _appIcon;
    private bool _suppressStartupEvent;

    public event EventHandler? SnipRequested;
    public event EventHandler<bool>? StartWithWindowsChanged;
    public event EventHandler<bool>? KeepWarmChanged;
    public event EventHandler<AppTheme>? ThemeSelected;
    public event EventHandler? ExitRequested;

    public bool KeepLensWarm => _keepWarmItem.Checked;

    public TrayService(
        bool hotkeyRegistered,
        int hotkeyErrorCode,
        bool initialStartWithWindows,
        bool initialKeepWarm,
        AppTheme initialTheme)
    {
        _appIcon = CreateLensIcon(initialTheme);
        var menu = new WinForms.ContextMenuStrip();

        var snipItem = new WinForms.ToolStripMenuItem("New Snip & Lens (Ctrl+PrtSc)");
        snipItem.Click += (_, _) => SnipRequested?.Invoke(this, EventArgs.Empty);

        _startWithWindowsItem = new WinForms.ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = initialStartWithWindows,
            ToolTipText = "Automatically run MyLens in your system tray when you sign into Windows."
        };
        _startWithWindowsItem.CheckedChanged += (_, _) =>
        {
            if (!_suppressStartupEvent)
            {
                StartWithWindowsChanged?.Invoke(this, _startWithWindowsItem.Checked);
            }
        };

        _keepWarmItem = new WinForms.ToolStripMenuItem("Keep Browser Warm (+230 MB RAM, faster repeat snips)")
        {
            CheckOnClick = true,
            Checked = initialKeepWarm,
            ToolTipText = "When ON, WebView2 stays warm in RAM after closing so repeat snips load faster. Your Google sign-in stays saved either way."
        };
        _keepWarmItem.CheckedChanged += (_, _) => KeepWarmChanged?.Invoke(this, _keepWarmItem.Checked);

        var themeMenu = new WinForms.ToolStripMenuItem("Theme");
        _oliveThemeItem = new WinForms.ToolStripMenuItem("Olive & Black (karthiknambiar.in)")
        {
            Checked = initialTheme == AppTheme.OliveBlack
        };
        _oliveThemeItem.Click += (_, _) => ThemeSelected?.Invoke(this, AppTheme.OliveBlack);

        _blueThemeItem = new WinForms.ToolStripMenuItem("Blue & Black")
        {
            Checked = initialTheme == AppTheme.BlueBlack
        };
        _blueThemeItem.Click += (_, _) => ThemeSelected?.Invoke(this, AppTheme.BlueBlack);

        _whiteThemeItem = new WinForms.ToolStripMenuItem("White & Black")
        {
            Checked = initialTheme == AppTheme.WhiteBlack
        };
        _whiteThemeItem.Click += (_, _) => ThemeSelected?.Invoke(this, AppTheme.WhiteBlack);

        themeMenu.DropDownItems.Add(_oliveThemeItem);
        themeMenu.DropDownItems.Add(_blueThemeItem);
        themeMenu.DropDownItems.Add(_whiteThemeItem);

        var exitItem = new WinForms.ToolStripMenuItem("Exit MyLens");
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        menu.Items.Add(snipItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_startWithWindowsItem);
        menu.Items.Add(_keepWarmItem);
        menu.Items.Add(themeMenu);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _appIcon,
            Text = hotkeyRegistered
                ? "MyLens (Ctrl+PrtSc)"
                : $"MyLens (Hotkey conflict {hotkeyErrorCode} - click icon)",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => SnipRequested?.Invoke(this, EventArgs.Empty);

        if (!hotkeyRegistered)
        {
            _notifyIcon.ShowBalloonTip(
                4000,
                "MyLens Hotkey Notice",
                $"Could not bind Ctrl+PrintScreen (error {hotkeyErrorCode}). Double-click the tray icon to snip.",
                WinForms.ToolTipIcon.Warning);
        }
    }

    public void SyncStartWithWindowsChecked(bool checkedState)
    {
        _suppressStartupEvent = true;
        try
        {
            _startWithWindowsItem.Checked = checkedState;
        }
        finally
        {
            _suppressStartupEvent = false;
        }
    }

    public void UpdateActiveTheme(AppTheme theme)
    {
        _oliveThemeItem.Checked = theme == AppTheme.OliveBlack;
        _blueThemeItem.Checked = theme == AppTheme.BlueBlack;
        _whiteThemeItem.Checked = theme == AppTheme.WhiteBlack;

        var oldIcon = _appIcon;
        _appIcon = CreateLensIcon(theme);
        _notifyIcon.Icon = _appIcon;
        oldIcon.Dispose();
    }

    private static Drawing.Icon CreateLensIcon(AppTheme theme)
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using var g = Drawing.Graphics.FromImage(bmp);
        g.Clear(Drawing.Color.Transparent);

        using var bgBrush = new Drawing.SolidBrush(Drawing.Color.Black);
        g.FillRectangle(bgBrush, 2, 2, 28, 28);

        Drawing.Color borderColor = theme switch
        {
            AppTheme.BlueBlack => Drawing.Color.FromArgb(59, 130, 246),
            AppTheme.WhiteBlack => Drawing.Color.White,
            _ => Drawing.Color.FromArgb(212, 222, 149)
        };

        using var borderPen = new Drawing.Pen(borderColor, 2.5f);
        g.DrawRectangle(borderPen, 3, 3, 25, 25);

        using var dotBrush = new Drawing.SolidBrush(Drawing.Color.White);
        g.FillRectangle(dotBrush, 12, 12, 8, 8);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Drawing.Icon.FromHandle(hIcon);
            return (Drawing.Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _appIcon.Dispose();
    }
}
