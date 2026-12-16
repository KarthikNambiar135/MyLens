using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLens.Models;
using MyLens.Services;

namespace MyLens.Tests;

public class Slice3Tests
{
    [Fact]
    public void OcrLanguageDiagnostics_DetectsMissingJapanesePackAndReturnsFriendlyHint()
    {
        var installed = new[] { "en-US", "en-GB" };
        var diag = OcrLanguageDiagnostics.DiagnoseMissingPack("日本語テスト 123", installed);

        Assert.NotNull(diag);
        Assert.Equal("Japanese", diag!.SuggestedPackName);
        Assert.Equal("ja-JP", diag.SuggestedLanguageTag);
        Assert.Contains("Japanese", diag.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OcrLanguageDiagnostics_ReturnsNullWhenScriptIsInstalledOrLatin()
    {
        var installed = new[] { "en-US", "ja-JP" };
        Assert.Null(OcrLanguageDiagnostics.DiagnoseMissingPack("日本語テスト", installed));
        Assert.Null(OcrLanguageDiagnostics.DiagnoseMissingPack("Hello world 123", new[] { "en-US" }));
        Assert.Null(OcrLanguageDiagnostics.DiagnoseMissingPack("   ", new[] { "en-US" }));
    }

    [Fact]
    public void WindowEnumerationService_HitTestMonitorWindowRectDip_PicksTopmostAndClampsToMonitor()
    {
        var dummyBmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        dummyBmp.Freeze();

        var snap = new MonitorSnapshot(
            DeviceName: @"\\.\DISPLAY2",
            PhysicalBounds: new Int32Rect(1920, 0, 2560, 1440),
            DpiScaleX: 1.25,
            DpiScaleY: 1.25,
            IsPrimary: false,
            FrozenBitmap: dummyBmp);

        // Two overlapping windows in Z-order (first is topmost), overlapping monitor edge
        var windows = new[]
        {
            new Int32Rect(1800, 100, 620, 400), // physical: spans x=[1800..2420], y=[100..500]
            new Int32Rect(2000, 50, 1000, 900)
        };

        // Cursor at DIP (100, 200) -> physical (1920 + 125, 250) = (2045, 250) -> hits topmost window
        Rect dipRect = WindowEnumerationService.HitTestMonitorWindowRectDip(windows, snap, new Point(100, 200));

        // Clamped to monitor left edge 1920..2420 physical => 0..500 physical => 0..400 DIP
        Assert.Equal(0, dipRect.X, precision: 2);
        Assert.Equal(80, dipRect.Y, precision: 2);
        Assert.Equal(400, dipRect.Width, precision: 2);
        Assert.Equal(320, dipRect.Height, precision: 2);
    }

    [Fact]
    public void ColorPickerHelper_SamplePixelAndPatch_ReadsCenterColorAndPadsEdges()
    {
        int w = 4;
        int h = 4;
        byte[] bgra = new byte[w * h * 4];
        // Pixel (0, 0): R=0x12, G=0x34, B=0x56, A=0xFF -> BGRA = [0x56, 0x34, 0x12, 0xFF]
        bgra[0] = 0x56;
        bgra[1] = 0x34;
        bgra[2] = 0x12;
        bgra[3] = 0xFF;

        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        bmp.Freeze();

        BitmapSource patch = ColorPickerHelper.SamplePixelAndPatch(bmp, 0, 0, out byte r, out byte g, out byte b);

        Assert.Equal(11, patch.PixelWidth);
        Assert.Equal(11, patch.PixelHeight);
        Assert.Equal((byte)0x12, r);
        Assert.Equal((byte)0x34, g);
        Assert.Equal((byte)0x56, b);
        Assert.Equal("#123456", ColorPickerHelper.FormatHex(r, g, b));
        Assert.Equal("rgb(18, 52, 86)", ColorPickerHelper.FormatRgb(r, g, b));
    }

    [Fact]
    public void AppSettingsService_RoundTripsKeepLensWarmAndTheme()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"mylens_test_settings_{Guid.NewGuid():N}.json");
        try
        {
            Assert.False(AppSettingsService.LoadKeepLensWarm(tempPath));
            Assert.Equal(AppTheme.OliveBlack, AppSettingsService.LoadTheme(tempPath));

            AppSettingsService.SaveKeepLensWarm(true, tempPath);
            AppSettingsService.SaveTheme(AppTheme.BlueBlack, tempPath);

            Assert.True(AppSettingsService.LoadKeepLensWarm(tempPath));
            Assert.Equal(AppTheme.BlueBlack, AppSettingsService.LoadTheme(tempPath));

            AppSettingsService.SaveTheme(AppTheme.WhiteBlack, tempPath);
            Assert.True(AppSettingsService.LoadKeepLensWarm(tempPath));
            Assert.Equal(AppTheme.WhiteBlack, AppSettingsService.LoadTheme(tempPath));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void ThemeManager_ProvidesThreeDistinctPalettesAndCyclesInOrder()
    {
        var olive = ThemeManager.GetPalette(AppTheme.OliveBlack);
        var blue = ThemeManager.GetPalette(AppTheme.BlueBlack);
        var mono = ThemeManager.GetPalette(AppTheme.WhiteBlack);

        Assert.NotEqual(olive.AccentHighlight, blue.AccentHighlight);
        Assert.NotEqual(blue.AccentHighlight, mono.AccentHighlight);
        Assert.NotEqual(olive.AccentHighlight, mono.AccentHighlight);

        Assert.Equal(AppTheme.BlueBlack, ThemeManager.NextTheme(AppTheme.OliveBlack));
        Assert.Equal(AppTheme.WhiteBlack, ThemeManager.NextTheme(AppTheme.BlueBlack));
        Assert.Equal(AppTheme.OliveBlack, ThemeManager.NextTheme(AppTheme.WhiteBlack));
    }

    [Fact]
    public void StartupService_EnablesSyncsAndDisablesRegistryStartupSafely()
    {
        string testSubKey = $@"Software\MyLens_UnitTest_{Guid.NewGuid():N}";
        string exeA = @"C:\Program Files\MyLens V1\MyLens.exe";
        string exeB = @"C:\Users\Test User\AppData\Local\MyLens\app\MyLens.exe";

        try
        {
            Assert.False(StartupService.IsStartWithWindowsEnabled(testSubKey));

            Assert.True(StartupService.SetStartWithWindows(true, exeA, testSubKey));
            Assert.True(StartupService.IsStartWithWindowsEnabled(testSubKey));

            // Sync updates registered path when enabled & executable moves
            StartupService.SyncRegisteredPathIfEnabled(exeB, testSubKey);
            Assert.True(StartupService.IsStartWithWindowsEnabled(testSubKey));

            // Command quoting handles spaces cleanly
            string quoted = StartupService.BuildRunCommand(exeB);
            Assert.StartsWith("\"", quoted);
            Assert.EndsWith("\"", quoted);
            Assert.Equal(exeB, StartupService.ExtractExecutablePathFromCommand(quoted));

            Assert.True(StartupService.SetStartWithWindows(false, null, testSubKey));
            Assert.False(StartupService.IsStartWithWindowsEnabled(testSubKey));
        }
        finally
        {
            try
            {
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false);
            }
            catch
            {
            }
        }
    }
}
