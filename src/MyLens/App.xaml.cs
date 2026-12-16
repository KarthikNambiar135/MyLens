using System.Windows;
using MyLens.Models;
using MyLens.Services;
using MyLens.Windows;

namespace MyLens;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private HotkeyService? _hotkeyService;
    private OverlayCoordinator? _coordinator;
    private TrayService? _trayService;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--paced-test", StringComparison.OrdinalIgnoreCase)))
        {
            int minutes = 30;
            int intervalSec = 20;
            var ints = e.Args.Where(a => int.TryParse(a, out _)).Select(int.Parse).ToList();
            if (ints.Count >= 1 && ints[0] > 0) minutes = ints[0];
            if (ints.Count >= 2 && ints[1] > 0) intervalSec = ints[1];

            var capture = new BitBltScreenCaptureService();
            var coordinator = new OverlayCoordinator(capture);
            coordinator.PreCreateHiddenOverlays();

            int exitCode = await StressTestRunner.RunPacedUploadsAsync(capture, coordinator, minutes, intervalSec);
            coordinator.Dispose();
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(a => a.Equals("--bench-freeze", StringComparison.OrdinalIgnoreCase)))
        {
            int iterations = 15;
            var firstInt = e.Args.FirstOrDefault(a => int.TryParse(a, out _));
            if (firstInt is not null && int.TryParse(firstInt, out int n) && n > 0) iterations = n;

            var capture = new BitBltScreenCaptureService();
            var coordinator = new OverlayCoordinator(capture);
            coordinator.PreCreateHiddenOverlays();

            int exitCode = await StressTestRunner.RunLocalWarmFreezeBenchmarkAsync(coordinator, iterations);
            coordinator.Dispose();
            Shutdown(exitCode);
            return;
        }

#if DEBUG
        if (e.Args.Any(a => a.StartsWith("--stress-test-lens", StringComparison.OrdinalIgnoreCase)))
        {
            int count = 30;
            string? countArg = e.Args.FirstOrDefault(a => int.TryParse(a, out _));
            if (countArg is not null && int.TryParse(countArg, out int parsed) && parsed > 0)
            {
                count = parsed;
            }

            var capture = new BitBltScreenCaptureService();
            var coordinator = new OverlayCoordinator(capture);
            coordinator.PreCreateHiddenOverlays();

            int exitCode = await StressTestRunner.RunSequentialUploadsAsync(capture, coordinator, count);
            coordinator.Dispose();
            Shutdown(exitCode);
            return;
        }
#endif

        _singleInstanceMutex = new Mutex(true, "Local\\MyLens_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("MyLens is already running in your system tray.", "MyLens", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        AppLogger.Info("MyLens starting up...");
        StartupService.SyncRegisteredPathIfEnabled();
        bool startWithWindows = StartupService.IsStartWithWindowsEnabled();
        bool savedKeepWarm = AppSettingsService.LoadKeepLensWarm();
        AppTheme savedTheme = AppSettingsService.LoadTheme();
        ThemeManager.ApplyTheme(savedTheme);

        var captureService = new BitBltScreenCaptureService();
        _coordinator = new OverlayCoordinator(captureService)
        {
            KeepLensWarm = savedKeepWarm
        };
        // (1) Pre-creates hidden overlays AND warms WebView2 environment, mobile emulation & about:blank at tray launch
        _coordinator.PreCreateHiddenOverlays();

        _hotkeyService = new HotkeyService();
        bool registered = _hotkeyService.RegisterCtrlPrintScreen();
        _hotkeyService.HotkeyPressed += (_, _) => _coordinator.TriggerCapture();

        _trayService = new TrayService(registered, _hotkeyService.LastWin32Error, startWithWindows, savedKeepWarm, savedTheme);
        _trayService.SnipRequested += (_, _) => _coordinator.TriggerCapture();
        _trayService.StartWithWindowsChanged += (_, enabled) =>
        {
            if (!StartupService.SetStartWithWindows(enabled))
            {
                _trayService.SyncStartWithWindowsChecked(StartupService.IsStartWithWindowsEnabled());
                MessageBox.Show(
                    "Could not update Windows Startup registry entry.",
                    "MyLens",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        };
        _trayService.KeepWarmChanged += (_, keepWarm) =>
        {
            _coordinator.KeepLensWarm = keepWarm;
            AppSettingsService.SaveKeepLensWarm(keepWarm);
        };
        _trayService.ThemeSelected += (_, theme) => ApplyAndPersistTheme(theme);
        _coordinator.ThemeCycleRequested += (_, _) => ApplyAndPersistTheme(ThemeManager.NextTheme(ThemeManager.CurrentTheme));
        _trayService.ExitRequested += (_, _) => ExitCleanly();
    }

    private void ApplyAndPersistTheme(AppTheme theme)
    {
        ThemeManager.ApplyTheme(theme);
        AppSettingsService.SaveTheme(theme);
        _coordinator?.RefreshThemeVisuals();
        _trayService?.UpdateActiveTheme(theme);
    }

    private void ExitCleanly()
    {
        AppLogger.Info("MyLens exiting...");
        _trayService?.Dispose();
        _hotkeyService?.Dispose();
        _coordinator?.Dispose();
        _singleInstanceMutex?.Dispose();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayService?.Dispose();
        _hotkeyService?.Dispose();
        _coordinator?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
