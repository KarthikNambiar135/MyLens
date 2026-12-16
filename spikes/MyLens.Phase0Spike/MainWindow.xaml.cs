using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace MyLens.Phase0Spike;

public partial class MainWindow : Window
{
    private const string AndroidChromeUa =
        "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";

    private const string DesktopChromeUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly string[] _args;
    private readonly string _spikeDir;
    private readonly string _logPath;
    private string _samplePngPath;
    private MemoryStream? _activePostStream;
    private byte[]? _pendingPngBytes;
    private int _pendingWidth;
    private int _pendingHeight;
    private bool _waitingForConsent;
    private bool _isAutoMode;
    private string _activeModeTag = "manual";
    private string? _overridePostEndpoint;

    public MainWindow(string[] args)
    {
        _args = args;
        _spikeDir = AppDomain.CurrentDomain.BaseDirectory;
        Directory.CreateDirectory(Path.Combine(_spikeDir, "spike_logs"));
        _logPath = Path.Combine(_spikeDir, "spike_logs", "spike.log");
        File.WriteAllText(_logPath, string.Empty);

        _samplePngPath = Path.Combine(_spikeDir, "sample_test.png");
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureSamplePng(_samplePngPath);
            Log($"Sample PNG ready: {_samplePngPath} ({new FileInfo(_samplePngPath).Length} bytes)");

            string profileDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MyLens", "WebView2SpikeProfile");
            Directory.CreateDirectory(profileDir);

            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: profileDir);
            await LensWebView.EnsureCoreWebView2Async(env);

            var core = LensWebView.CoreWebView2;

            // Enable CDP Network + DOM
            await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            await core.CallDevToolsProtocolMethodAsync("DOM.enable", "{}");

            AttachNetworkAndNavigationDiagnostics(core);

            string? mode = _args.FirstOrDefault(a => a.StartsWith("--auto-", StringComparison.OrdinalIgnoreCase));
            string? urlArg = _args.FirstOrDefault(a => a.StartsWith("--post-url=", StringComparison.OrdinalIgnoreCase));
            if (urlArg is not null)
            {
                _overridePostEndpoint = urlArg["--post-url=".Length..];
            }

            if (mode is not null)
            {
                _isAutoMode = true;
                if (mode.Equals("--auto-inspect-desktop", StringComparison.OrdinalIgnoreCase))
                {
                    await RunInspectModeAsync(isMobile: false, "https://lens.google.com/");
                }
                else if (mode.Equals("--auto-inspect-mobile", StringComparison.OrdinalIgnoreCase))
                {
                    await RunInspectModeAsync(isMobile: true, "https://lens.google.com/");
                }
                else if (mode.Equals("--auto-inspect-mobile-olud", StringComparison.OrdinalIgnoreCase))
                {
                    await RunInspectModeAsync(isMobile: true, "https://www.google.com/?olud");
                }
                else if (mode.Equals("--auto-post-mobile", StringComparison.OrdinalIgnoreCase))
                {
                    await RunDirectPostModeAsync(isMobile: true);
                }
            }
            else
            {
                Log("Spike ready. Click a button above to run a test.");
            }
        }
        catch (Exception ex)
        {
            Log($"FATAL INIT ERROR: {ex}");
            if (_isAutoMode) Application.Current.Shutdown(1);
        }
    }

    private void AttachNetworkAndNavigationDiagnostics(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter("*lens.google.com/v3/upload*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            try
            {
                string bodyInfo = "<empty>";
                if (args.Request.Content is { CanRead: true } s)
                {
                    long origPos = s.CanSeek ? s.Position : 0;
                    using var copy = new MemoryStream();
                    s.CopyTo(copy);
                    if (s.CanSeek) s.Position = origPos;
                    string text = Encoding.UTF8.GetString(copy.ToArray());
                    bodyInfo = SummarizeMultipart(text);
                }
                Log($"[WV2-REQ] {args.Request.Method} {args.Request.Uri}");
                Log($"[WV2-REQ-BODY] {bodyInfo}");
            }
            catch (Exception ex)
            {
                Log($"[WV2-REQ-ERR] {ex.Message}");
            }
        };

        core.WebResourceResponseReceived += (_, args) =>
        {
            if (args.Request.Uri.Contains("google", StringComparison.OrdinalIgnoreCase))
            {
                Log($"[WV2-RESP] {args.Response.StatusCode} {args.Request.Method} {args.Request.Uri}");
            }
        };

        var reqReceiver = core.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent");
        reqReceiver.DevToolsProtocolEventReceived += async (_, ev) =>
        {
            try
            {
                using var doc = JsonDocument.Parse(ev.ParameterObjectAsJson);
                var root = doc.RootElement;
                var req = root.GetProperty("request");
                string url = req.GetProperty("url").GetString() ?? "";
                string method = req.GetProperty("method").GetString() ?? "";
                string type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";

                if (root.TryGetProperty("redirectResponse", out var redir) && redir.ValueKind == JsonValueKind.Object)
                {
                    int rStatus = redir.GetProperty("status").GetInt32();
                    string rUrl = redir.GetProperty("url").GetString() ?? "";
                    Log($"[CDP-REDIR] HTTP {rStatus} {rUrl} -> {url}");
                }

                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    !url.Contains("gen_204", StringComparison.OrdinalIgnoreCase) &&
                    !url.Contains("client_204", StringComparison.OrdinalIgnoreCase) &&
                    !url.Contains("play.google.com/log", StringComparison.OrdinalIgnoreCase) &&
                    !url.Contains("www.google.com/log", StringComparison.OrdinalIgnoreCase))
                {
                    string headersJson = req.TryGetProperty("headers", out var h) ? h.GetRawText() : "{}";
                    Log($"[CDP-REQ] {method} ({type}) {url}");
                    Log($"[CDP-REQ-HEADERS] {headersJson}");

                    if (req.TryGetProperty("postData", out var pd))
                    {
                        Log($"[CDP-POST-DATA] {SummarizeMultipart(pd.GetString() ?? "")}");
                    }
                    else if (req.TryGetProperty("hasPostData", out var hpd) && hpd.GetBoolean())
                    {
                        string reqId = root.GetProperty("requestId").GetString() ?? "";
                        try
                        {
                            string postJson = await core.CallDevToolsProtocolMethodAsync(
                                "Network.getRequestPostData",
                                JsonSerializer.Serialize(new { requestId = reqId }));
                            using var pDoc = JsonDocument.Parse(postJson);
                            string raw = pDoc.RootElement.GetProperty("postData").GetString() ?? "";
                            Log($"[CDP-POST-DATA] {SummarizeMultipart(raw)}");
                        }
                        catch (Exception ex)
                        {
                            Log($"[CDP-POST-DATA] Could not read body: {ex.Message}");
                        }
                    }
                }
                else if (type.Equals("Document", StringComparison.OrdinalIgnoreCase))
                {
                    Log($"[CDP-DOC-REQ] {method} {url}");
                }
            }
            catch
            {
                // Ignore non-critical JSON parsing issues on auxiliary requests
            }
        };

        var respReceiver = core.GetDevToolsProtocolEventReceiver("Network.responseReceived");
        respReceiver.DevToolsProtocolEventReceived += (_, ev) =>
        {
            try
            {
                using var doc = JsonDocument.Parse(ev.ParameterObjectAsJson);
                var root = doc.RootElement;
                string type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                var resp = root.GetProperty("response");
                int status = resp.GetProperty("status").GetInt32();
                string url = resp.GetProperty("url").GetString() ?? "";
                if (type.Equals("Document", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("upload", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("lens.google", StringComparison.OrdinalIgnoreCase))
                {
                    Log($"[CDP-RESP] HTTP {status} ({type}) {url}");
                }
            }
            catch
            {
            }
        };

        core.NavigationStarting += (_, args) =>
        {
            Log($"[NAV-START] {args.Uri}");
            if (args.Uri.Contains("consent.google.com", StringComparison.OrdinalIgnoreCase))
            {
                _waitingForConsent = true;
                Log("[CONSENT] Redirected to consent.google.com. User action required once in persistent profile.");
            }
        };

        core.NavigationCompleted += (_, args) =>
        {
            Log($"[NAV-DONE] Success={args.IsSuccess}, Status={args.HttpStatusCode}, Err={args.WebErrorStatus}, Source={core.Source}");

            if (!core.Source.Contains("v3/upload", StringComparison.OrdinalIgnoreCase))
            {
                _activePostStream?.Dispose();
                _activePostStream = null;
            }

            if (_waitingForConsent &&
                !core.Source.Contains("consent.google.com", StringComparison.OrdinalIgnoreCase) &&
                _pendingPngBytes is not null)
            {
                _waitingForConsent = false;
                Log("[CONSENT] Cleared consent! Re-submitting pending image...");
                SubmitDirectPost(_pendingPngBytes, _pendingWidth, _pendingHeight);
            }
        };
    }

    private async Task ApplyEmulationAsync(bool isMobile)
    {
        var core = LensWebView.CoreWebView2;
        if (isMobile)
        {
            core.Settings.UserAgent = AndroidChromeUa;
            string uaPayload = JsonSerializer.Serialize(new
            {
                userAgent = AndroidChromeUa,
                acceptLanguage = "en-US,en;q=0.9",
                platform = "Linux armv8l",
                userAgentMetadata = new
                {
                    brands = new[]
                    {
                        new { brand = "Chromium", version = "131" },
                        new { brand = "Google Chrome", version = "131" },
                        new { brand = "Not_A Brand", version = "24" }
                    },
                    fullVersion = "131.0.6778.200",
                    platform = "Android",
                    platformVersion = "14.0.0",
                    architecture = "",
                    model = "Pixel 8",
                    mobile = true
                }
            });
            await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", uaPayload);

            // Requested metrics override: width=420, mobile=true, scale=2
            int height = Math.Max(700, (int)LensWebView.ActualHeight);
            string metricsPayload = JsonSerializer.Serialize(new
            {
                width = 420,
                height,
                deviceScaleFactor = 2,
                mobile = true
            });
            await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", metricsPayload);
            await core.CallDevToolsProtocolMethodAsync("Emulation.setTouchEmulationEnabled",
                JsonSerializer.Serialize(new { enabled = true, maxTouchPoints = 5 }));
            Log($"Applied mobile emulation: 420x{height}, scale=2, mobile=true, touch=true");
        }
        else
        {
            core.Settings.UserAgent = DesktopChromeUa;
            await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride",
                JsonSerializer.Serialize(new { userAgent = DesktopChromeUa, platform = "Win32" }));
            await core.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride", "{}");
            await core.CallDevToolsProtocolMethodAsync("Emulation.setTouchEmulationEnabled",
                JsonSerializer.Serialize(new { enabled = false }));
            Log("Applied Desktop Chrome UA (no mobile metrics override).");
        }
    }

    private async Task RunInspectModeAsync(bool isMobile, string startUrl = "https://lens.google.com/")
    {
        _activeModeTag = isMobile ? (startUrl.Contains("olud") ? "inspect_mobile_olud" : "inspect_mobile") : "inspect_desktop";
        Log($"=== START {_activeModeTag} ({startUrl}) ===");
        await ApplyEmulationAsync(isMobile);

        var navTcs = new TaskCompletionSource<bool>();
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            LensWebView.CoreWebView2.NavigationCompleted -= Handler;
            navTcs.TrySetResult(e.IsSuccess);
        }
        LensWebView.CoreWebView2.NavigationCompleted += Handler;
        LensWebView.CoreWebView2.Navigate(startUrl);

        await Task.WhenAny(navTcs.Task, Task.Delay(15000));
        await Task.Delay(1500);

        string url = LensWebView.CoreWebView2.Source;
        Log($"Loaded URL: {url}");

        if (url.Contains("sorry", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("consent.google.com", StringComparison.OrdinalIgnoreCase))
        {
            await SavePreviewAsync($"{_activeModeTag}_gate.png");
            Log($"Stopped at gate URL: {url}");
            if (_isAutoMode) Application.Current.Shutdown(0);
            return;
        }

        // Inspect DOM for file inputs, parent form action/inputs, and Lens camera button
        string domCheck = await LensWebView.CoreWebView2.ExecuteScriptAsync(@"
            (() => {
                const inputs = Array.from(document.querySelectorAll('input[type=file]')).map(i => {
                    const f = i.closest('form');
                    const hidden = f ? Array.from(f.querySelectorAll('input:not([type=file])')).map(h => ({ name: h.name, value: h.value, type: h.type })) : [];
                    return {
                        name: i.name, id: i.id, accept: i.accept,
                        formAction: f ? f.action : null, formMethod: f ? f.method : null, formEnctype: f ? f.enctype : null,
                        hiddenInputs: hidden
                    };
                });
                return JSON.stringify({ href: location.href, title: document.title, inputs });
            })()
        ");
        Log($"[DOM-SCAN-1] {domCheck}");

        // If no file input yet (e.g. google.com/?olud or google.com homepage), try clicking search-by-image button
        bool hasInput = await TrySetFileViaCdpAsync(_samplePngPath);
        if (!hasInput)
        {
            Log("No input[type=file] found immediately. Trying to trigger Lens upload trigger button...");
            string clickRes = await LensWebView.CoreWebView2.ExecuteScriptAsync(@"
                (() => {
                    const btn = document.querySelector('[aria-label*=""Search by image"" i], [aria-label*=""lens"" i], [jsname=""R5mgy""]');
                    if (btn) { btn.click(); return 'clicked:' + (btn.getAttribute('aria-label') || btn.tagName); }
                    return 'no_button';
                })()
            ");
            Log($"[TRIGGER-CLICK] {clickRes}");
            await Task.Delay(1500);
            hasInput = await TrySetFileViaCdpAsync(_samplePngPath);
        }

        if (hasInput)
        {
            Log("File set via CDP DOM.setFileInputFiles! Waiting 8s for upload + redirect + results...");
            await Task.Delay(8000);
            await DumpRenderedSummaryAsync();
        }
        else
        {
            Log("FAILED: Could not locate input[type=file] even after pierce DOM scan.");
        }

        await SavePreviewAsync($"{_activeModeTag}_preview.png");
        Log($"=== END {_activeModeTag} ===");
        if (_isAutoMode) Application.Current.Shutdown(0);
    }

    private async Task<bool> TrySetFileViaCdpAsync(string filePath)
    {
        var core = LensWebView.CoreWebView2;
        string docJson = await core.CallDevToolsProtocolMethodAsync(
            "DOM.getDocument", JsonSerializer.Serialize(new { depth = -1, pierce = true }));
        using var doc = JsonDocument.Parse(docJson);
        int rootNodeId = doc.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();

        string selector = "input[type=\"file\"][name=\"encoded_image\"]";
        string queryJson = await core.CallDevToolsProtocolMethodAsync(
            "DOM.querySelectorAll",
            JsonSerializer.Serialize(new { nodeId = rootNodeId, selector }));
        using var qDoc = JsonDocument.Parse(queryJson);
        var nodeIds = qDoc.RootElement.GetProperty("nodeIds");
        if (nodeIds.GetArrayLength() == 0)
        {
            selector = "input[type=\"file\"]";
            queryJson = await core.CallDevToolsProtocolMethodAsync(
                "DOM.querySelectorAll",
                JsonSerializer.Serialize(new { nodeId = rootNodeId, selector }));
            using var fallbackDoc = JsonDocument.Parse(queryJson);
            var fbNodes = fallbackDoc.RootElement.GetProperty("nodeIds");
            Log($"[CDP-DOM] No encoded_image input; fallback input[type=file] count = {fbNodes.GetArrayLength()}.");
            if (fbNodes.GetArrayLength() == 0) return false;
            int fbNodeId = fbNodes[0].GetInt32();
            await core.CallDevToolsProtocolMethodAsync(
                "DOM.setFileInputFiles",
                JsonSerializer.Serialize(new { nodeId = fbNodeId, files = new[] { filePath } }));
            await core.ExecuteScriptAsync(@"
                (() => {
                    const inp = document.querySelector('input[type=file]');
                    if (inp && inp.files && inp.files.length > 0) inp.dispatchEvent(new Event('change', { bubbles: true }));
                })()
            ");
            return true;
        }

        Log($"[CDP-DOM] Found {nodeIds.GetArrayLength()} encoded_image input nodes.");
        int targetNodeId = nodeIds[0].GetInt32();
        await core.CallDevToolsProtocolMethodAsync(
            "DOM.setFileInputFiles",
            JsonSerializer.Serialize(new { nodeId = targetNodeId, files = new[] { filePath } }));

        await core.ExecuteScriptAsync(@"
            (() => {
                const inp = document.querySelector('input[type=file][name=""encoded_image""]');
                if (inp && inp.files && inp.files.length > 0) {
                    inp.dispatchEvent(new Event('change', { bubbles: true }));
                }
            })()
        ");
        return true;
    }

    private async Task RunDirectPostModeAsync(bool isMobile)
    {
        _activeModeTag = "direct_post_mobile";
        Log($"=== START {_activeModeTag} ===");
        await ApplyEmulationAsync(isMobile);

        byte[] bytes = await File.ReadAllBytesAsync(_samplePngPath);
        using var ms = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        _pendingPngBytes = bytes;
        _pendingWidth = decoder.Frames[0].PixelWidth;
        _pendingHeight = decoder.Frames[0].PixelHeight;

        SubmitDirectPost(bytes, _pendingWidth, _pendingHeight);

        await Task.Delay(9000);
        await DumpRenderedSummaryAsync();
        await SavePreviewAsync($"{_activeModeTag}_preview.png");
        Log($"=== END {_activeModeTag} ===");
        if (_isAutoMode) Application.Current.Shutdown(0);
    }

    private void SubmitDirectPost(byte[] imageBytes, int width, int height)
    {
        _activePostStream?.Dispose();
        _activePostStream = new MemoryStream();

        string boundary = "----MyLensBoundary" + Guid.NewGuid().ToString("N");
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        using (var writer = new StreamWriter(_activePostStream, utf8NoBom, 1024, leaveOpen: true))
        {
            writer.Write($"--{boundary}\r\n");
            writer.Write("Content-Disposition: form-data; name=\"encoded_image\"; filename=\"snip.png\"\r\n");
            writer.Write("Content-Type: image/png\r\n\r\n");
            writer.Flush();

            _activePostStream.Write(imageBytes, 0, imageBytes.Length);

            writer.Write("\r\n");
            writer.Write($"--{boundary}\r\n");
            writer.Write("Content-Disposition: form-data; name=\"processed_image_dimensions\"\r\n\r\n");
            writer.Write($"{width},{height}\r\n");
            writer.Write($"--{boundary}--\r\n");
            writer.Flush();
        }
        _activePostStream.Position = 0;

        long st = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int vpw = Math.Max(360, (int)LensWebView.ActualWidth);
        int vph = Math.Max(640, (int)LensWebView.ActualHeight);
        string endpoint = _overridePostEndpoint
            ?? $"https://lens.google.com/v3/upload?ep=gsbubb&st={st}&authuser=0&hl=en&vpw={vpw}&vph={vph}";

        string headers =
            $"Content-Type: multipart/form-data; boundary={boundary}\r\n" +
            "Origin: https://www.google.com\r\n" +
            "Referer: https://www.google.com/\r\n";

        var req = LensWebView.CoreWebView2.Environment.CreateWebResourceRequest(
            endpoint, "POST", _activePostStream, headers);
        LensWebView.CoreWebView2.NavigateWithWebResourceRequest(req);
        Log($"[DIRECT-POST] {endpoint} ({imageBytes.Length} bytes, {width}x{height})");
    }

    private async Task DumpRenderedSummaryAsync()
    {
        string summary = await LensWebView.CoreWebView2.ExecuteScriptAsync(@"
            (() => {
                const bodyText = (document.body?.innerText || '').replace(/\s+/g, ' ').trim().slice(0, 700);
                const imgs = document.querySelectorAll('img').length;
                const links = document.querySelectorAll('a[href]').length;
                const tabs = Array.from(document.querySelectorAll('[role=tab], button')).map(e => (e.innerText || '').trim()).filter(Boolean).slice(0, 15);
                return JSON.stringify({
                    url: location.href,
                    title: document.title,
                    innerWidth: window.innerWidth,
                    scrollWidth: document.documentElement.scrollWidth,
                    dpr: window.devicePixelRatio,
                    imgCount: imgs,
                    linkCount: links,
                    tabs,
                    textSnippet: bodyText
                });
            })()
        ");
        Log($"[RENDERED-SUMMARY] {summary}");
    }

    private async Task SavePreviewAsync(string fileName)
    {
        string outPath = Path.Combine(_spikeDir, "spike_logs", fileName);
        using var fs = File.Create(outPath);
        await LensWebView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        Log($"Saved preview: {outPath}");
    }

    private static string SummarizeMultipart(string raw)
    {
        if (raw.Length <= 800) return raw.Replace("\r\n", "\\r\\n");
        var lines = raw.Split("\r\n");
        var sb = new StringBuilder();
        foreach (string line in lines)
        {
            if (line.StartsWith("--") || line.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(line).Append(" | ");
            }
            else if (line.Length < 120 && !line.Contains('\0'))
            {
                sb.Append("VAL=").Append(line).Append(" | ");
            }
            else
            {
                sb.Append($"<binary {line.Length} chars> | ");
            }
        }
        return sb.ToString();
    }

    private static void EnsureSamplePng(string path)
    {
        if (File.Exists(path)) return;
        const int w = 480;
        const int h = 360;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(240, 244, 248)), null, new Rect(0, 0, w, h));
            // Simple stylized Eiffel Tower / landmark graphic + text for Lens recognition + OCR
            var towerPen = new Pen(new SolidColorBrush(Color.FromRgb(45, 55, 72)), 5);
            var towerFill = new SolidColorBrush(Color.FromRgb(74, 85, 104));
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(240, 35), true, true);
                ctx.LineTo(new Point(255, 145), true, false);
                ctx.LineTo(new Point(295, 255), true, false);
                ctx.LineTo(new Point(265, 255), true, false);
                ctx.ArcTo(new Point(215, 255), new Size(25, 22), 0, false, SweepDirection.Counterclockwise, true, false);
                ctx.LineTo(new Point(185, 255), true, false);
                ctx.LineTo(new Point(225, 145), true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(towerFill, towerPen, geo);

            var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var ft = new FormattedText("Eiffel Tower Paris", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 28, Brushes.Black, 1.0);
            dc.DrawText(ft, new Point(120, 285));
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private void InspectDesktopBtn_Click(object sender, RoutedEventArgs e) => _ = RunInspectModeAsync(isMobile: false);
    private void InspectMobileBtn_Click(object sender, RoutedEventArgs e) => _ = RunInspectModeAsync(isMobile: true);
    private void DirectPostMobileBtn_Click(object sender, RoutedEventArgs e) => _ = RunDirectPostModeAsync(isMobile: true);

    private void PickPngBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "PNG/JPG|*.png;*.jpg;*.jpeg" };
        if (dlg.ShowDialog() == true)
        {
            _samplePngPath = dlg.FileName;
            Log($"Selected image: {_samplePngPath}");
        }
    }

    private void Log(string msg)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}";
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
        File.AppendAllText(_logPath, line + Environment.NewLine);
    }
}
