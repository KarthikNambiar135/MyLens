using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using MyLens.Models;
using MyLens.Services;

namespace MyLens.Windows;

public sealed class OverlayCoordinator : IDisposable
{
    private readonly IScreenCaptureService _captureService;
    private readonly Dictionary<string, OverlayWindow> _cachedWindows = new(StringComparer.OrdinalIgnoreCase);
    private bool _keepLensWarm;
    private bool _isActive;

    public event EventHandler? ThemeCycleRequested;

    public OverlayCoordinator(IScreenCaptureService captureService)
    {
        _captureService = captureService;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    /// <summary>
    /// Controls whether WebView2 stays alive after the panel closes.
    /// Startup always pre-warms WebView2 and offscreen WPF visuals for all monitors.
    /// </summary>
    public bool KeepLensWarm
    {
        get => _keepLensWarm;
        set => _keepLensWarm = value;
    }

    public void PreCreateHiddenOverlays()
    {
        var layouts = _captureService.GetMonitorLayouts();
        foreach (var layout in layouts)
        {
            EnsureCachedWindow(layout, warmAtStartup: layout.IsPrimary);
        }

        // Pre-JIT DWM/User32 window enumeration once at startup so first Ctrl+PrtScn pays 0 cold load
        _ = WindowEnumerationService.CaptureVisibleWindowBounds(new HashSet<IntPtr>());
        AppLogger.Info($"Pre-created {layouts.Count} hidden opaque overlay window(s); offscreen layout + WebView2 warmed at startup.");
    }

    public void TriggerCapture()
    {
        if (_isActive)
        {
            DismissAll();
            return;
        }

        var hotkeySw = Stopwatch.StartNew();
        _isActive = true;

        try
        {
            Point cursorPos = _captureService.GetCursorPhysicalPosition();
            var layouts = _captureService.GetMonitorLayouts();
            string activeDevice = FindMonitorContainingPoint(layouts, cursorPos)?.DeviceName
                                  ?? layouts.FirstOrDefault(l => l.IsPrimary)?.DeviceName
                                  ?? layouts.FirstOrDefault()?.DeviceName
                                  ?? string.Empty;

            var ownHwnds = new HashSet<IntPtr>(_cachedWindows.Values.Select(w => w.GetWindowHandle()));
            long t0 = hotkeySw.ElapsedTicks;
            IReadOnlyList<Int32Rect> visibleWindows = WindowEnumerationService.CaptureVisibleWindowBounds(ownHwnds);
            long t1 = hotkeySw.ElapsedTicks;
            IReadOnlyList<MonitorSnapshot> snapshots = _captureService.CaptureAllMonitors();
            long t2 = hotkeySw.ElapsedTicks;

            foreach (var snap in snapshots)
            {
                var win = EnsureCachedWindow(
                    new MonitorLayoutInfo(
                        snap.DeviceName,
                        snap.PhysicalBounds,
                        snap.DpiScaleX,
                        snap.DpiScaleY,
                        snap.IsPrimary),
                    warmAtStartup: false);

                bool isCursorMonitor = snap.DeviceName.Equals(activeDevice, StringComparison.OrdinalIgnoreCase);
                win.ShowFrozen(snap, visibleWindows, activateWindow: isCursorMonitor);
            }
            long t3 = hotkeySw.ElapsedTicks;

            hotkeySw.Stop();
            double freq = Stopwatch.Frequency / 1000.0;
            AppLogger.Timing(
                "hotkey-to-freeze",
                hotkeySw.Elapsed.TotalMilliseconds,
                $"monitors={snapshots.Count}, winEnum={(t1 - t0) / freq:F1}ms, capture={(t2 - t1) / freq:F1}ms, show={(t3 - t2) / freq:F1}ms");
        }
        catch (Exception ex)
        {
            AppLogger.Error("TriggerCapture failed", ex);
            DismissAll();
        }
    }

    public OverlayWindow? GetPrimaryCachedWindow()
    {
        var layouts = _captureService.GetMonitorLayouts();
        string? primary = layouts.FirstOrDefault(l => l.IsPrimary)?.DeviceName ?? layouts.FirstOrDefault()?.DeviceName;
        if (primary is not null && _cachedWindows.TryGetValue(primary, out var win))
            return win;
        return _cachedWindows.Values.FirstOrDefault();
    }

    public IReadOnlyCollection<OverlayWindow> GetAllCachedWindows() => _cachedWindows.Values;

    public void RefreshThemeVisuals()
    {
        foreach (var win in _cachedWindows.Values)
        {
            win.RefreshThemeVisuals();
        }
    }

    public void DismissAll()
    {
        _isActive = false;
        foreach (var win in _cachedWindows.Values)
        {
            win.HideAndReset(_keepLensWarm);
        }
    }

    private OverlayWindow EnsureCachedWindow(MonitorLayoutInfo layout, bool warmAtStartup)
    {
        if (_cachedWindows.TryGetValue(layout.DeviceName, out var existing))
            return existing;

        var win = new OverlayWindow();
        win.DismissRequested += (_, _) => DismissAll();
        win.ThemeCycleRequested += (_, _) => ThemeCycleRequested?.Invoke(this, EventArgs.Empty);
        win.CaptureModeChanged += (senderWin, mode) =>
        {
            foreach (var other in _cachedWindows.Values)
            {
                if (!ReferenceEquals(other, senderWin))
                {
                    other.SetCaptureMode(mode, notify: false);
                }
            }
        };
        win.SelectionStartedOnMonitor += (_, activeWin) =>
        {
            foreach (var other in _cachedWindows.Values)
            {
                if (!ReferenceEquals(other, activeWin))
                {
                    other.CollapseSelectionOnly();
                }
            }
            if (!activeWin.IsLensWarm)
            {
                _ = activeWin.WarmLensAsync();
            }
        };

        win.PreInitializeHidden(layout, warmAtStartup);
        _cachedWindows[layout.DeviceName] = win;
        return win;
    }

    private static MonitorLayoutInfo? FindMonitorContainingPoint(IReadOnlyList<MonitorLayoutInfo> layouts, Point pt)
    {
        foreach (var m in layouts)
        {
            var b = m.PhysicalBounds;
            if (pt.X >= b.X && pt.X < b.X + b.Width && pt.Y >= b.Y && pt.Y < b.Y + b.Height)
                return m;
        }
        return null;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            AppLogger.Info("Display settings changed; rebuilding pre-created hidden overlay windows.");
            DismissAll();
            foreach (var win in _cachedWindows.Values)
            {
                win.ForceCloseForExit();
            }
            _cachedWindows.Clear();
            PreCreateHiddenOverlays();
        });
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        foreach (var win in _cachedWindows.Values)
        {
            win.ForceCloseForExit();
        }
        _cachedWindows.Clear();
    }
}
