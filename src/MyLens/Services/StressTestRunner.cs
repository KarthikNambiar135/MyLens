using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using MyLens.Controls;
using MyLens.Models;
using MyLens.Windows;

namespace MyLens.Services;

public static class StressTestRunner
{
    public static async Task<int> RunPacedUploadsAsync(
        IScreenCaptureService captureService,
        OverlayCoordinator coordinator,
        int totalMinutes = 30,
        int intervalSeconds = 20)
    {
        int totalRuns = Math.Max(1, (totalMinutes * 60) / Math.Max(1, intervalSeconds));
        string logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MyLens", "logs");
        Directory.CreateDirectory(logDir);

        string reportCsv = Path.Combine(logDir, "paced_test.csv");
        string reportSummary = Path.Combine(logDir, "paced_test_summary.txt");

        AppLogger.Info($"=== STARTING PACED TEST: {totalRuns} uploads (1 every {intervalSeconds}s for {totalMinutes} min) ===");

        var win = coordinator.GetPrimaryCachedWindow()
                  ?? throw new InvalidOperationException("No overlay window available for paced test.");

        win.SetAutomatedInputLock(true);
        try
        {
            var snapshots = captureService.CaptureAllMonitors();
            var primary = snapshots.FirstOrDefault(s => s.IsPrimary) ?? snapshots[0];
            win.ShowFrozen(primary, Array.Empty<Int32Rect>(), activateWindow: true);
            await win.WarmLensAsync();

            var crops = BuildDistinctRealCrops(primary, totalRuns);
            var csv = new StringBuilder();
            csv.AppendLine("Index,Timestamp,Sha256,OrigW,OrigH,EncW,EncH,JpegBytes,EncodeMs,UploadHttp,DocHttp,Gate,Fallback,MouseUpToRenderMs,Succeeded,Note");

            int succeededCount = 0;
            int captchaCount = 0;
            int consentCount = 0;
            int non200DocCount = 0;

            for (int i = 0; i < crops.Count; i++)
            {
                if (i > 0)
                {
                    win.Hide();
                    await Task.Delay(TimeSpan.FromSeconds(intervalSeconds));
                    var refreshed = captureService.CaptureAllMonitors();
                    primary = refreshed.FirstOrDefault(s => s.IsPrimary) ?? refreshed[0];
                    win.ShowFrozen(primary, Array.Empty<Int32Rect>(), activateWindow: true);
                }

                var (physRect, dipRect) = crops[i];
                var mouseUpSw = Stopwatch.StartNew();
                EncodedCropResult encoded = await Task.Run(
                    () => GeometryAndCropHelper.CropDownscaleAndEncodeJpeg(primary.FrozenBitmap, physRect));
                string hash = Convert.ToHexString(SHA256.HashData(encoded.ImageBytes))[..12];

                LensUploadOutcome outcome;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    outcome = await win.SubmitSyntheticCropForTestAsync(encoded, primary, dipRect, mouseUpSw, cts.Token);
                }
                catch (Exception ex)
                {
                    outcome = new LensUploadOutcome(
                        false, 0, 0, "", LensGateKind.None, false,
                        mouseUpSw.Elapsed.TotalMilliseconds, ex.Message);
                }

                if (outcome.GateDetected == LensGateKind.CaptchaOrUnusualTraffic) captchaCount++;
                if (outcome.GateDetected == LensGateKind.Consent) consentCount++;
                if (outcome.DocumentHttpStatus != 200) non200DocCount++;
                if (outcome.Succeeded) succeededCount++;

                string safeNote = (outcome.Note ?? "").Replace(",", ";").Replace("\r", "").Replace("\n", " ");
                csv.AppendLine(
                    $"{i + 1},{DateTime.Now:HH:mm:ss},{hash},{encoded.OriginalWidth},{encoded.OriginalHeight}," +
                    $"{encoded.EncodedWidth},{encoded.EncodedHeight},{encoded.ImageBytes.Length}," +
                    $"{encoded.EncodeMs:F1},{outcome.UploadHttpStatus},{outcome.DocumentHttpStatus}," +
                    $"{outcome.GateDetected},{outcome.UsedFallback},{outcome.MouseUpToFirstRenderMs:F1}," +
                    $"{outcome.Succeeded},{safeNote}");

                await File.WriteAllTextAsync(reportCsv, csv.ToString());

                AppLogger.Info(
                    $"Paced {i + 1}/{crops.Count}: hash={hash} jpeg={encoded.ImageBytes.Length}B upload={outcome.UploadHttpStatus} " +
                    $"doc={outcome.DocumentHttpStatus} gate={outcome.GateDetected} total={outcome.MouseUpToFirstRenderMs:F1}ms ok={outcome.Succeeded}");

                if (outcome.GateDetected == LensGateKind.CaptchaOrUnusualTraffic)
                {
                    AppLogger.Warn($"CAPTCHA /sorry encountered on paced run {i + 1}; halting cleanly.");
                    break;
                }
            }

            win.HideAndReset(keepLensWarm: true);
            string summary =
                $"Total Runs Attempted: {csv.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1}/{totalRuns}\n" +
                $"Succeeded (HTTP 200 Search): {succeededCount}\n" +
                $"Non-200 Document Responses: {non200DocCount}\n" +
                $"CAPTCHA /sorry Gates: {captchaCount}\n" +
                $"Consent Gates: {consentCount}\n" +
                $"CSV Report: {reportCsv}\n";

            await File.WriteAllTextAsync(reportSummary, summary);
            AppLogger.Info("=== PACED TEST SUMMARY ===\n" + summary);

            return (captchaCount == 0 && non200DocCount == 0 && succeededCount == totalRuns) ? 0 : 2;
        }
        finally
        {
            win.SetAutomatedInputLock(false);
        }
    }

    public static async Task<int> RunLocalWarmFreezeBenchmarkAsync(
        OverlayCoordinator coordinator,
        int iterations = 15)
    {
        AppLogger.Info($"=== STARTING LOCAL WARM FREEZE BENCHMARK ({iterations} warm cycles + first show check) ===");
        coordinator.KeepLensWarm = true;

        var win = coordinator.GetPrimaryCachedWindow();
        if (win is not null)
        {
            await win.WarmLensAsync();
            win.SetAutomatedInputLock(true);
        }

        try
        {
            // Give offscreen windows a brief settle after startup render pass
            await Task.Delay(250);

            var firstSw = Stopwatch.StartNew();
            coordinator.TriggerCapture();
            firstSw.Stop();
            double firstShowMs = firstSw.Elapsed.TotalMilliseconds;
            AppLogger.Timing("first-real-show-after-offscreen-prerender", firstShowMs);

            await Task.Delay(120);
            coordinator.DismissAll();
            await Task.Delay(150);

            var samples = new List<double>(iterations);
            for (int i = 0; i < iterations; i++)
            {
                var sw = Stopwatch.StartNew();
                coordinator.TriggerCapture();
                sw.Stop();
                samples.Add(sw.Elapsed.TotalMilliseconds);
                AppLogger.Timing("warm-hotkey-to-freeze", sw.Elapsed.TotalMilliseconds, $"iter={i + 1}");

                await Task.Delay(80);
                coordinator.DismissAll();
                await Task.Delay(100);
            }

            samples.Sort();
            double p50 = Percentile(samples, 50);
            double p95 = Percentile(samples, 95);
            string outPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MyLens", "logs", "warm_freeze_bench.txt");
            string text =
                $"FirstRealShow={firstShowMs:F1}ms\n" +
                $"WarmSamples={samples.Count}, Min={samples[0]:F1}ms, P50={p50:F1}ms, P95={p95:F1}ms, Max={samples[^1]:F1}ms\n" +
                $"Values={string.Join(", ", samples.Select(s => s.ToString("F1")))}\n";
            await File.WriteAllTextAsync(outPath, text);
            AppLogger.Info("Warm freeze bench: " + text);
            return 0;
        }
        finally
        {
            if (win is not null) win.SetAutomatedInputLock(false);
        }
    }

#if DEBUG
    public static async Task<int> RunSequentialUploadsAsync(
        IScreenCaptureService captureService,
        OverlayCoordinator coordinator,
        int targetCount = 30)
    {
        string logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MyLens", "logs");
        Directory.CreateDirectory(logDir);

        string reportCsv = Path.Combine(logDir, "stress_test_30.csv");
        string reportSummary = Path.Combine(logDir, "stress_test_30_summary.txt");

        AppLogger.Info($"=== STARTING {targetCount}-UPLOAD SEQUENTIAL JPEG TEST ===");

        var win = coordinator.GetPrimaryCachedWindow()
                  ?? throw new InvalidOperationException("No overlay window available for stress test.");

        win.SetAutomatedInputLock(true);
        try
        {
            var hotkeySw = Stopwatch.StartNew();
            var snapshots = captureService.CaptureAllMonitors();
            var primary = snapshots.FirstOrDefault(s => s.IsPrimary) ?? snapshots[0];
            win.ShowFrozen(primary, Array.Empty<Int32Rect>(), activateWindow: true);
            hotkeySw.Stop();
            AppLogger.Timing("stress-hotkey-to-freeze", hotkeySw.Elapsed.TotalMilliseconds);

            await win.WarmLensAsync();

            // Measure idle KeepLensWarm MyLens-owned WebView2 working set vs total system msedgewebview2.exe
            var idleWv2 = MeasureWebView2WorkingSet(win.BrowserProcessId);
            AppLogger.Info(
                $"RAM idle KeepLensWarm: mylensWv2Procs={idleWv2.OwnedProcessCount}, mylensWv2MB={idleWv2.OwnedWorkingSetMb:F1}, " +
                $"hostMB={idleWv2.HostWorkingSetMb:F1}, allSysWv2Procs={idleWv2.SystemProcessCount}, allSysWv2MB={idleWv2.SystemWorkingSetMb:F1}");

            var crops = BuildDistinctRealCrops(primary, targetCount);
            var csv = new StringBuilder();
            csv.AppendLine("Index,Sha256,OrigW,OrigH,EncW,EncH,JpegBytes,EncodeMs,UploadHttp,DocHttp,Gate,Fallback,MouseUpToRenderMs,Succeeded,Note");

            int succeededCount = 0;
            int captchaCount = 0;
            int consentCount = 0;
            int non200DocCount = 0;
            var seenHashes = new HashSet<string>(StringComparer.Ordinal);
            var post303List = new List<double>();
            var renderList = new List<double>();

            for (int i = 0; i < crops.Count; i++)
            {
                if (i > 0 && i % 10 == 0)
                {
                    win.Hide();
                    await Task.Delay(120);
                    var refreshed = captureService.CaptureAllMonitors();
                    primary = refreshed.FirstOrDefault(s => s.IsPrimary) ?? refreshed[0];
                    win.ShowFrozen(primary, Array.Empty<Int32Rect>(), activateWindow: true);
                }

                var (physRect, dipRect) = crops[i];
                var mouseUpSw = Stopwatch.StartNew();
                EncodedCropResult encoded = await Task.Run(
                    () => GeometryAndCropHelper.CropDownscaleAndEncodeJpeg(primary.FrozenBitmap, physRect));

                string hash = Convert.ToHexString(SHA256.HashData(encoded.ImageBytes))[..12];
                seenHashes.Add(hash);

                LensUploadOutcome outcome;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    outcome = await win.SubmitSyntheticCropForTestAsync(encoded, primary, dipRect, mouseUpSw, cts.Token);
                }
                catch (Exception ex)
                {
                    outcome = new LensUploadOutcome(
                        false, 0, 0, "", LensGateKind.None, false,
                        mouseUpSw.Elapsed.TotalMilliseconds, ex.Message);
                }

                if (outcome.GateDetected == LensGateKind.CaptchaOrUnusualTraffic) captchaCount++;
                if (outcome.GateDetected == LensGateKind.Consent) consentCount++;
                if (outcome.DocumentHttpStatus != 200) non200DocCount++;
                if (outcome.Succeeded)
                {
                    succeededCount++;
                    renderList.Add(outcome.MouseUpToFirstRenderMs);
                }

                if (i == 0 && outcome.Succeeded)
                {
                    await Task.Delay(1200);
                    var activeWv2 = MeasureWebView2WorkingSet(win.BrowserProcessId);
                    AppLogger.Info(
                        $"RAM active Lens results: mylensWv2Procs={activeWv2.OwnedProcessCount}, mylensWv2MB={activeWv2.OwnedWorkingSetMb:F1}, " +
                        $"hostMB={activeWv2.HostWorkingSetMb:F1}, allSysWv2Procs={activeWv2.SystemProcessCount}, allSysWv2MB={activeWv2.SystemWorkingSetMb:F1}");
                }

                string safeNote = (outcome.Note ?? "").Replace(",", ";").Replace("\r", "").Replace("\n", " ");
                csv.AppendLine(
                    $"{i + 1},{hash},{encoded.OriginalWidth},{encoded.OriginalHeight}," +
                    $"{encoded.EncodedWidth},{encoded.EncodedHeight},{encoded.ImageBytes.Length}," +
                    $"{encoded.EncodeMs:F1},{outcome.UploadHttpStatus},{outcome.DocumentHttpStatus}," +
                    $"{outcome.GateDetected},{outcome.UsedFallback},{outcome.MouseUpToFirstRenderMs:F1}," +
                    $"{outcome.Succeeded},{safeNote}");

                if (outcome.GateDetected == LensGateKind.CaptchaOrUnusualTraffic)
                {
                    AppLogger.Warn($"CAPTCHA encountered at run {i + 1}; stopping sequential test cleanly.");
                    break;
                }

                await Task.Delay(800);
            }

            win.HideAndReset(keepLensWarm: true);
            await File.WriteAllTextAsync(reportCsv, csv.ToString());

            renderList.Sort();
            string renderStats = renderList.Count > 0
                ? $"Render P50={Percentile(renderList, 50):F1}ms, P95={Percentile(renderList, 95):F1}ms, Max={renderList[^1]:F1}ms"
                : "No completed renders";

            string summary =
                $"Total Runs Attempted: {csv.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1}\n" +
                $"Unique JPEG Hashes: {seenHashes.Count}\n" +
                $"Succeeded (HTTP 200 Search): {succeededCount}\n" +
                $"Non-200 Document Responses: {non200DocCount}\n" +
                $"CAPTCHA / Unusual Traffic Gates: {captchaCount}\n" +
                $"Consent Gates: {consentCount}\n" +
                $"{renderStats}\n" +
                $"CSV Report: {reportCsv}\n";

            await File.WriteAllTextAsync(reportSummary, summary);
            return (captchaCount == 0 && non200DocCount == 0 && succeededCount == crops.Count) ? 0 : 2;
        }
        finally
        {
            win.SetAutomatedInputLock(false);
        }
    }

    public sealed record WebViewMemoryStats(
        int OwnedProcessCount,
        double OwnedWorkingSetMb,
        double HostWorkingSetMb,
        int SystemProcessCount,
        double SystemWorkingSetMb);

    public static WebViewMemoryStats MeasureWebView2WorkingSet(uint? rootBrowserPid = null)
    {
        HashSet<int>? ownedPids = rootBrowserPid is { } root && root > 0
            ? CollectProcessSubtree((int)root)
            : null;

        var procs = Process.GetProcessesByName("msedgewebview2");
        long ownedBytes = 0;
        int ownedCount = 0;
        long totalBytes = 0;

        foreach (var p in procs)
        {
            try
            {
                long ws = p.WorkingSet64;
                totalBytes += ws;
                if (ownedPids is not null && ownedPids.Contains(p.Id))
                {
                    ownedBytes += ws;
                    ownedCount++;
                }
            }
            catch
            {
            }
            finally
            {
                p.Dispose();
            }
        }

        double hostMb = 0;
        try
        {
            using var cur = Process.GetCurrentProcess();
            cur.Refresh();
            hostMb = cur.WorkingSet64 / (1024.0 * 1024.0);
        }
        catch
        {
        }

        const double mb = 1024.0 * 1024.0;
        return new WebViewMemoryStats(
            OwnedProcessCount: ownedCount,
            OwnedWorkingSetMb: ownedBytes / mb,
            HostWorkingSetMb: hostMb,
            SystemProcessCount: procs.Length,
            SystemWorkingSetMb: totalBytes / mb);
    }

    private static HashSet<int> CollectProcessSubtree(int rootPid)
    {
        var result = new HashSet<int> { rootPid };
        var childrenByParent = new Dictionary<int, List<int>>();

        IntPtr snap = CreateToolhelp32Snapshot(0x00000002 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == new IntPtr(-1)) return result;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    int ppid = (int)entry.th32ParentProcessID;
                    if (!childrenByParent.TryGetValue(ppid, out var list))
                    {
                        list = new List<int>();
                        childrenByParent[ppid] = list;
                    }
                    list.Add(pid);
                }
                while (Process32Next(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        var queue = new Queue<int>();
        queue.Enqueue(rootPid);
        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            if (childrenByParent.TryGetValue(cur, out var kids))
            {
                foreach (int kid in kids)
                {
                    if (result.Add(kid))
                    {
                        queue.Enqueue(kid);
                    }
                }
            }
        }

        return result;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }
#endif

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        double pos = (p / 100.0) * (sorted.Count - 1);
        int lo = (int)Math.Floor(pos);
        int hi = Math.Min(sorted.Count - 1, (int)Math.Ceiling(pos));
        if (lo == hi) return sorted[lo];
        return sorted[lo] + (pos - lo) * (sorted[hi] - sorted[lo]);
    }

    private static List<(Int32Rect PhysRect, Rect DipRect)> BuildDistinctRealCrops(MonitorSnapshot snap, int count)
    {
        var results = new List<(Int32Rect, Rect)>(count);
        int pw = snap.FrozenBitmap.PixelWidth;
        int ph = snap.FrozenBitmap.PixelHeight;
        int stride = pw * 4;
        byte[] allPixels = new byte[stride * ph];
        snap.FrozenBitmap.CopyPixels(allPixels, stride, 0);

        int[] widths = { 240, 300, 360, 420, 480, 560, 640 };
        int[] heights = { 180, 220, 260, 320, 380, 440 };

        int cols = 6;
        int rows = 6;
        int attempt = 0;

        for (int r = 0; r < rows && results.Count < count; r++)
        {
            for (int c = 0; c < cols && results.Count < count; c++)
            {
                int cw = Math.Min(pw - 20, widths[attempt % widths.Length]);
                int ch = Math.Min(ph - 20, heights[(attempt * 2) % heights.Length]);
                if ((attempt == 15 || attempt == 0) && pw > 1680)
                {
                    // Include 1760x520 crop at index 0 & 15 so downscale + JPEG encode is always measured
                    cw = Math.Min(pw - 20, 1760);
                    ch = Math.Min(ph - 20, 520);
                }
                attempt++;

                int maxX = Math.Max(1, pw - cw);
                int maxY = Math.Max(1, ph - ch);
                int x = (int)((long)c * maxX / Math.Max(1, cols - 1));
                int y = (int)((long)r * maxY / Math.Max(1, rows - 1));

                var phys = new Int32Rect(x, y, cw, ch);
                if (!HasVisualVariance(allPixels, stride, phys))
                {
                    phys = new Int32Rect(
                        Math.Clamp(x + (attempt * 37) % Math.Max(1, maxX), 0, maxX),
                        Math.Clamp(ph - ch - ((attempt * 19) % Math.Max(1, ph / 2)), 0, maxY),
                        cw, ch);
                }

                var dip = new Rect(
                    phys.X / snap.DpiScaleX,
                    phys.Y / snap.DpiScaleY,
                    phys.Width / snap.DpiScaleX,
                    phys.Height / snap.DpiScaleY);
                results.Add((phys, dip));
            }
        }

        int extra = 0;
        while (results.Count < count)
        {
            extra++;
            int cw = Math.Min(pw - 20, widths[extra % widths.Length]);
            int ch = Math.Min(ph - 20, heights[(extra * 3) % heights.Length]);
            int x = (extra * 97) % Math.Max(1, pw - cw);
            int y = (extra * 61) % Math.Max(1, ph - ch);
            var phys = new Int32Rect(x, y, cw, ch);
            var dip = new Rect(
                phys.X / snap.DpiScaleX,
                phys.Y / snap.DpiScaleY,
                phys.Width / snap.DpiScaleX,
                phys.Height / snap.DpiScaleY);
            results.Add((phys, dip));
        }

        return results;
    }

    private static bool HasVisualVariance(byte[] bgra, int stride, Int32Rect rect)
    {
        int x0 = rect.X;
        int y0 = rect.Y;
        int firstIdx = y0 * stride + x0 * 4;
        byte r0 = bgra[firstIdx + 2], g0 = bgra[firstIdx + 1], b0 = bgra[firstIdx];
        int diffs = 0;

        for (int dy = 0; dy < rect.Height; dy += Math.Max(1, rect.Height / 8))
        {
            for (int dx = 0; dx < rect.Width; dx += Math.Max(1, rect.Width / 8))
            {
                int idx = (y0 + dy) * stride + (x0 + dx) * 4;
                if (Math.Abs(bgra[idx + 2] - r0) + Math.Abs(bgra[idx + 1] - g0) + Math.Abs(bgra[idx] - b0) > 12)
                {
                    diffs++;
                    if (diffs >= 3) return true;
                }
            }
        }
        return false;
    }
}
