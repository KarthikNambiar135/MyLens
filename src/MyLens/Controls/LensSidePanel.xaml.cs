using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MyLens.Models;
using MyLens.Services;

namespace MyLens.Controls;

public enum SidePanelTab
{
    Lens,
    Text,
    Translate
}

public sealed record LensUploadOutcome(
    bool Succeeded,
    int UploadHttpStatus,
    int DocumentHttpStatus,
    string FinalUrl,
    LensGateKind GateDetected,
    bool UsedFallback,
    double MouseUpToFirstRenderMs,
    string? Note = null);

public partial class LensSidePanel : UserControl
{
    private static readonly SemaphoreSlim EnvLock = new(1, 1);
    private static CoreWebView2Environment? _sharedEnv;

    private WebView2? _webView;
    private Task? _initTask;
    private bool _isCoreReady;
    private bool _isMobileEmulationActive;
    private int _lastAppliedMetricsHeight;

    private MemoryStream? _activePostStream;
    private EncodedCropResult? _pendingCrop;
    private Stopwatch? _mouseUpStopwatch;
    private long _uploadGeneration;
    private long _activeRunGen;
    private bool _waitingForGateResolution;
    private bool _usedFallbackForCurrentCrop;
    private bool _isShowingTranslateOrTextSearch;
    private string? _tempFallbackPngPath;
    private string _currentAttemptingUrl = string.Empty;

    private int _lastUploadStatus;
    private int _lastDocumentStatus;
    private long _activeUploadStMs;
    private bool _firstRenderLogged;
    private TaskCompletionSource<LensUploadOutcome>? _activeOutcomeTcs;

    private SidePanelTab _activeTab = SidePanelTab.Lens;
    private string _fullOcrText = string.Empty;
    private string _selectedOcrText = string.Empty;
    private IReadOnlyList<string> _installedOcrLanguages = Array.Empty<string>();
    private string _lastLensSnippet = string.Empty;
    private IReadOnlyList<SmartChipItem> _allChips = Array.Empty<SmartChipItem>();

    public event EventHandler? CloseOverlayRequested;
    public event EventHandler? EnsurePanelVisibleRequested;
    public event EventHandler<SidePanelTab>? ActiveTabChanged;

    public LensSidePanel()
    {
        InitializeComponent();
        CreateWebViewInstance();
    }

    public bool IsReady => _isCoreReady;
    public SidePanelTab ActiveTab => _activeTab;
    public uint? BrowserProcessId => _webView?.CoreWebView2?.BrowserProcessId;

    private void CreateWebViewInstance()
    {
        _webView = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.Black
        };
        _webView.SizeChanged += LensWebView_SizeChanged;
        WebViewHostGrid.Children.Clear();
        WebViewHostGrid.Children.Add(_webView);
    }

    /// <summary>
    /// Initializes WebView2 environment, mobile emulation, and performs the first blank navigation
    /// at app startup (tray launch) so the first snip has zero initialization delay.
    /// </summary>
    public Task WarmUpAsync()
    {
        _initTask ??= InitializeCoreAsync();
        return _initTask;
    }

    private async Task InitializeCoreAsync()
    {
        try
        {
            var sw = Stopwatch.StartNew();
            if (_webView is null) CreateWebViewInstance();
            var wv = _webView!;

            var env = await GetOrCreateSharedEnvironmentAsync();
            if (!ReferenceEquals(wv, _webView)) return;

            await wv.EnsureCoreWebView2Async(env);
            if (!ReferenceEquals(wv, _webView) || wv.CoreWebView2 is null) return;

            var core = wv.CoreWebView2;
            await core.CallDevToolsProtocolMethodAsync("DOM.enable", "{}");
            if (!ReferenceEquals(wv, _webView)) return;

            await ApplyMobileEmulationAsync(force: true);
            if (!ReferenceEquals(wv, _webView)) return;

            WireCoreEvents(core);

            // Execute first about:blank navigation right at startup warmup
            var blankTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void BlankHandler(object? s, CoreWebView2NavigationCompletedEventArgs e)
            {
                if ((core.Source ?? "").Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                {
                    core.NavigationCompleted -= BlankHandler;
                    blankTcs.TrySetResult(true);
                }
            }
            core.NavigationCompleted += BlankHandler;
            core.Navigate("about:blank");
            await Task.WhenAny(blankTcs.Task, Task.Delay(3000));
            core.NavigationCompleted -= BlankHandler;
            if (!ReferenceEquals(wv, _webView)) return;

            _isCoreReady = true;
            sw.Stop();
            AppLogger.Timing("webview2-startup-warmup", sw.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex)
        {
            _initTask = null;
            AppLogger.Error("WebView2 WarmUp failed", ex);
            throw;
        }
    }

    private static async Task<CoreWebView2Environment> GetOrCreateSharedEnvironmentAsync()
    {
        if (_sharedEnv is not null) return _sharedEnv;

        await EnvLock.WaitAsync();
        try
        {
            if (_sharedEnv is not null) return _sharedEnv;

            string profileDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MyLens", "WebView2Profile");
            Directory.CreateDirectory(profileDir);

            _sharedEnv = await CoreWebView2Environment.CreateAsync(userDataFolder: profileDir);
            return _sharedEnv;
        }
        finally
        {
            EnvLock.Release();
        }
    }

    private void WireCoreEvents(CoreWebView2 core)
    {
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (!string.IsNullOrWhiteSpace(args.Uri) &&
                GeometryAndCropHelper.IsSafeExternalUrl(args.Uri))
            {
                AppLogger.Info($"NewWindowRequested intercepted -> navigating in-panel: {args.Uri}");
                core.Navigate(args.Uri);
            }
        };

        core.HistoryChanged += (_, _) =>
        {
            Dispatcher.InvokeAsync(UpdateToolbarButtons);
        };

        core.WebResourceResponseReceived += (_, args) =>
        {
            string uri = args.Request.Uri;
            int status = args.Response.StatusCode;

            if (uri.Contains("lens.google.com/v3/upload", StringComparison.OrdinalIgnoreCase))
            {
                _lastUploadStatus = status;
                if (_mouseUpStopwatch is not null)
                {
                    AppLogger.Timing("post-to-v3-upload-response", _mouseUpStopwatch.Elapsed.TotalMilliseconds, $"HTTP {status}");
                }

                if (status >= 400)
                {
                    AppLogger.Warn($"v3/upload returned HTTP {status}; invoking DOM.setFileInputFiles fallback.");
                    Dispatcher.InvokeAsync(() => HandleUploadErrorAsync(status));
                }
            }
            else if (uri.Contains("google.com/search", StringComparison.OrdinalIgnoreCase) &&
                     uri.Contains("vsrid=", StringComparison.OrdinalIgnoreCase) &&
                     args.Request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                _lastDocumentStatus = status;
                AppLogger.Info($"Document response HTTP {status} for {uri}");
            }
        };

        core.NavigationStarting += (_, args) =>
        {
            string navUri = args.Uri ?? string.Empty;
            _currentAttemptingUrl = navUri;
            Dispatcher.InvokeAsync(() =>
            {
                if (!navUri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                    LoadingBar.Visibility = Visibility.Visible;

                var gate = LensRequestBuilder.DetectGateKind(navUri);
                if (gate != LensGateKind.None)
                {
                    ShowGateBanner(gate, navUri);
                }

                UpdateToolbarButtons();
            });
        };

        core.NavigationCompleted += async (_, args) =>
        {
            LoadingBar.Visibility = Visibility.Collapsed;
            UpdateToolbarButtons();

            string currentUrl = core.Source ?? string.Empty;
            if (currentUrl.Equals("about:blank", StringComparison.OrdinalIgnoreCase) &&
                !_currentAttemptingUrl.Contains("v3/upload", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Dispose multipart stream once navigation advances past v3/upload
            if (!currentUrl.Contains("v3/upload", StringComparison.OrdinalIgnoreCase))
            {
                _activePostStream?.Dispose();
                _activePostStream = null;
            }

            // Classify failures so superseded &sei= hops wait cleanly while real network errors raise an error in panel
            bool isSupersededCode =
                args.WebErrorStatus == CoreWebView2WebErrorStatus.ConnectionAborted ||
                args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled;

            string failureContextUrl = string.IsNullOrEmpty(currentUrl) || currentUrl == "about:blank"
                ? _currentAttemptingUrl
                : currentUrl;

            var failureKind = LensRequestBuilder.ClassifyNavigationFailure(
                failureContextUrl, args.IsSuccess, isSupersededCode);

            if (failureKind == NavigationFailureKind.SupersededRedirect)
            {
                AppLogger.Info($"Ignoring superseded &sei= navigation ({args.WebErrorStatus}) on {currentUrl}");
                return;
            }

            if (failureKind == NavigationFailureKind.NetworkError)
            {
                // Ignore cancellation solely from starting a newer crop generation
                if (_activeRunGen != _uploadGeneration) return;

                if (_lastUploadStatus >= 400 && !_usedFallbackForCurrentCrop)
                {
                    // Fallback is already triggered by WebResourceResponseReceived
                    return;
                }

                ShowErrorBanner($"Network error ({args.WebErrorStatus}) — check connection and click Retry.");
                AppLogger.Warn($"Real navigation failure on '{failureContextUrl}': WebError={args.WebErrorStatus}, Http={args.HttpStatusCode}");

                _activeOutcomeTcs?.TrySetResult(new LensUploadOutcome(
                    Succeeded: false,
                    UploadHttpStatus: _lastUploadStatus,
                    DocumentHttpStatus: args.HttpStatusCode,
                    FinalUrl: failureContextUrl,
                    GateDetected: LensGateKind.None,
                    UsedFallback: _usedFallbackForCurrentCrop,
                    MouseUpToFirstRenderMs: _mouseUpStopwatch?.Elapsed.TotalMilliseconds ?? 0,
                    Note: $"NetworkError={args.WebErrorStatus}"));
                return;
            }

            // Successful navigation: inspect title + snippet for consent / CAPTCHA gates
            string title = "";
            string snippet = "";
            try
            {
                string metaJson = await core.ExecuteScriptAsync(
                    "JSON.stringify({ title: document.title || '', snippet: (document.body?.innerText || '').slice(0, 450) })");
                using var outer = JsonDocument.Parse(metaJson);
                string innerStr = outer.RootElement.GetString() ?? "{}";
                using var inner = JsonDocument.Parse(innerStr);
                title = inner.RootElement.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                snippet = inner.RootElement.TryGetProperty("snippet", out var s) ? s.GetString() ?? "" : "";
            }
            catch
            {
                // Ignore script read errors on non-HTML pages
            }

            var gate = LensRequestBuilder.DetectGateKind(currentUrl, title, snippet);
            _lastLensSnippet = snippet;
            if (gate != LensGateKind.None)
            {
                ShowGateBanner(gate, currentUrl);
                _activeOutcomeTcs?.TrySetResult(new LensUploadOutcome(
                    Succeeded: false,
                    UploadHttpStatus: _lastUploadStatus,
                    DocumentHttpStatus: args.HttpStatusCode,
                    FinalUrl: currentUrl,
                    GateDetected: gate,
                    UsedFallback: _usedFallbackForCurrentCrop,
                    MouseUpToFirstRenderMs: _mouseUpStopwatch?.Elapsed.TotalMilliseconds ?? 0,
                    Note: $"Gate detected: {gate}"));
                return;
            }

            // Re-POST pending crop automatically once consent/CAPTCHA is resolved interactively in panel
            if (_waitingForGateResolution && _pendingCrop is not null &&
                !currentUrl.Contains("consent.google.com", StringComparison.OrdinalIgnoreCase) &&
                !currentUrl.Contains("/sorry", StringComparison.OrdinalIgnoreCase))
            {
                _waitingForGateResolution = false;
                HideGateBanner();
                AppLogger.Info("Verification/consent cleared in panel; re-POSTing pending crop.");
                await ApplyMobileEmulationAsync(force: true);
                SubmitPostInternal(_pendingCrop, _activeRunGen);
                return;
            }

            if (_usedFallbackForCurrentCrop && !_isMobileEmulationActive &&
                currentUrl.Contains("google.com/search", StringComparison.OrdinalIgnoreCase))
            {
                await ApplyMobileEmulationAsync(force: true);
            }

            if (!_firstRenderLogged &&
                (_usedFallbackForCurrentCrop || _lastUploadStatus > 0) &&
                currentUrl.Contains("google.com/search", StringComparison.OrdinalIgnoreCase) &&
                currentUrl.Contains("vsrid=", StringComparison.OrdinalIgnoreCase) &&
                (_usedFallbackForCurrentCrop || _activeUploadStMs == 0 ||
                 !currentUrl.Contains("qsubts=", StringComparison.OrdinalIgnoreCase) ||
                 currentUrl.Contains($"qsubts={_activeUploadStMs}", StringComparison.OrdinalIgnoreCase)))
            {
                _firstRenderLogged = true;
                HideErrorBanner();
                double elapsedMs = _mouseUpStopwatch?.Elapsed.TotalMilliseconds ?? 0;
                int docStatus = args.HttpStatusCode > 0 ? args.HttpStatusCode : _lastDocumentStatus;

                AppLogger.Timing(
                    "mouse-up-to-first-Lens-render",
                    elapsedMs,
                    $"upload={_lastUploadStatus}, doc={docStatus}, fallback={_usedFallbackForCurrentCrop}");

                _activeOutcomeTcs?.TrySetResult(new LensUploadOutcome(
                    Succeeded: docStatus == 200,
                    UploadHttpStatus: _lastUploadStatus,
                    DocumentHttpStatus: docStatus,
                    FinalUrl: currentUrl,
                    GateDetected: LensGateKind.None,
                    UsedFallback: _usedFallbackForCurrentCrop,
                    MouseUpToFirstRenderMs: elapsedMs));
            }
        };
    }

    private async Task ApplyMobileEmulationAsync(bool force)
    {
        if (_webView?.CoreWebView2 is null) return;

        int height = Math.Max(640, (int)Math.Round(_webView.ActualHeight > 0 ? _webView.ActualHeight : 800));
        if (!force && _isMobileEmulationActive && Math.Abs(height - _lastAppliedMetricsHeight) < 8)
            return;

        var core = _webView.CoreWebView2;
        if (force || !_isMobileEmulationActive)
        {
            core.Settings.UserAgent = LensRequestBuilder.AndroidChromeUserAgent;
            string uaPayload = JsonSerializer.Serialize(new
            {
                userAgent = LensRequestBuilder.AndroidChromeUserAgent,
                acceptLanguage = $"{LensRequestBuilder.ResolveGoogleHlTag()},en;q=0.9",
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
            await core.CallDevToolsProtocolMethodAsync("Emulation.setTouchEmulationEnabled",
                JsonSerializer.Serialize(new { enabled = true, maxTouchPoints = 5 }));
        }

        string metricsPayload = JsonSerializer.Serialize(new
        {
            width = 420,
            height,
            deviceScaleFactor = 2,
            mobile = true
        });
        await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", metricsPayload);
        _lastAppliedMetricsHeight = height;
        _isMobileEmulationActive = true;
    }

    private async Task ApplyDesktopEmulationForFallbackAsync()
    {
        if (_webView?.CoreWebView2 is null) return;
        var core = _webView.CoreWebView2;
        core.Settings.UserAgent = LensRequestBuilder.DesktopChromeUserAgent;
        await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride",
            JsonSerializer.Serialize(new { userAgent = LensRequestBuilder.DesktopChromeUserAgent, platform = "Win32" }));
        await core.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride", "{}");
        await core.CallDevToolsProtocolMethodAsync("Emulation.setTouchEmulationEnabled",
            JsonSerializer.Serialize(new { enabled = false }));
        _isMobileEmulationActive = false;
    }

    private async void LensWebView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isCoreReady && _isMobileEmulationActive && Math.Abs(e.NewSize.Height - _lastAppliedMetricsHeight) >= 16)
        {
            try { await ApplyMobileEmulationAsync(force: false); } catch { }
        }
    }

    public async Task<LensUploadOutcome> SubmitCropAsync(
        EncodedCropResult crop,
        Stopwatch mouseUpStopwatch,
        CancellationToken ct = default)
    {
        long gen = Interlocked.Increment(ref _uploadGeneration);
        _activeRunGen = gen;
        _pendingCrop = crop;
        _mouseUpStopwatch = mouseUpStopwatch;
        _waitingForGateResolution = false;
        _usedFallbackForCurrentCrop = false;
        _isShowingTranslateOrTextSearch = false;
        _lastUploadStatus = 0;
        _lastDocumentStatus = 0;
        _activeUploadStMs = 0;
        _firstRenderLogged = false;
        _currentAttemptingUrl = string.Empty;

        _activeOutcomeTcs?.TrySetCanceled();
        var tcs = new TaskCompletionSource<LensUploadOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeOutcomeTcs = tcs;

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));

        SwitchTab(SidePanelTab.Lens, triggerPostIfNeeded: false);
        HideGateBanner();
        HideErrorBanner();
        HideInfoBanner();
        LoadingBar.Visibility = Visibility.Visible;

        await WarmUpAsync();
        if (gen != _uploadGeneration)
        {
            tcs.TrySetCanceled();
            return await tcs.Task;
        }

        await ApplyMobileEmulationAsync(force: true);
        if (gen != _uploadGeneration)
        {
            tcs.TrySetCanceled();
            return await tcs.Task;
        }

        SubmitPostInternal(crop, gen);

        return await tcs.Task;
    }

    private void SubmitPostInternal(EncodedCropResult crop, long generation)
    {
        if (generation != _uploadGeneration || _webView?.CoreWebView2 is null) return;

        _activePostStream?.Dispose();
        var (stream, headers) = LensRequestBuilder.BuildMultipartPostRequest(
            crop.ImageBytes, crop.EncodedWidth, crop.EncodedHeight, crop.ContentType, crop.FileName);
        _activePostStream = stream;

        long st = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _activeUploadStMs = st;
        _firstRenderLogged = false;
        _lastUploadStatus = 0;
        _lastDocumentStatus = 0;
        string hl = LensRequestBuilder.ResolveGoogleHlTag();
        int vpw = Math.Max(360, (int)Math.Round(_webView.ActualWidth > 0 ? _webView.ActualWidth : 420));
        int vph = Math.Max(640, (int)Math.Round(_webView.ActualHeight > 0 ? _webView.ActualHeight : 800));
        string url = LensRequestBuilder.BuildUploadUrl(st, hl, vpw, vph);

        _webView.CoreWebView2.Stop();
        _currentAttemptingUrl = url;
        var req = _webView.CoreWebView2.Environment.CreateWebResourceRequest(url, "POST", stream, headers);
        _webView.CoreWebView2.NavigateWithWebResourceRequest(req);
        AppLogger.Info(
            $"Submitted Lens POST ({crop.ContentType}, {crop.EncodedWidth}x{crop.EncodedHeight}, orig={crop.OriginalWidth}x{crop.OriginalHeight}, " +
            $"{crop.ImageBytes.Length} bytes, encode={crop.EncodeMs:F1}ms, hl={hl}) -> {url}");
    }

    private async Task HandleUploadErrorAsync(int httpStatus)
    {
        if (_usedFallbackForCurrentCrop || _waitingForGateResolution || _pendingCrop is null || _webView?.CoreWebView2 is null)
            return;

        _usedFallbackForCurrentCrop = true;
        AppLogger.Warn($"Attempting Desktop ?olud CDP DOM.setFileInputFiles fallback after HTTP {httpStatus}.");

        try
        {
            long gen = _activeRunGen;
            var core = _webView.CoreWebView2;

            await ApplyDesktopEmulationForFallbackAsync();

            var navTcs = new TaskCompletionSource<bool>();
            void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e)
            {
                core.NavigationCompleted -= Handler;
                navTcs.TrySetResult(e.IsSuccess);
            }
            core.NavigationCompleted += Handler;
            core.Navigate("https://www.google.com/?olud");

            await Task.WhenAny(navTcs.Task, Task.Delay(12000));
            if (gen != _uploadGeneration) return;

            var gate = LensRequestBuilder.DetectGateKind(core.Source);
            if (gate != LensGateKind.None)
            {
                ShowGateBanner(gate, core.Source);
                return;
            }

            string ext = Path.GetExtension(_pendingCrop.FileName);
            if (string.IsNullOrEmpty(ext)) ext = ".jpg";
            _tempFallbackPngPath = Path.Combine(Path.GetTempPath(), $"mylens_fb_{Guid.NewGuid():N}{ext}");
            await File.WriteAllBytesAsync(_tempFallbackPngPath, _pendingCrop.ImageBytes);

            string docJson = await core.CallDevToolsProtocolMethodAsync(
                "DOM.getDocument", JsonSerializer.Serialize(new { depth = -1, pierce = true }));
            using var doc = JsonDocument.Parse(docJson);
            int rootId = doc.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();

            string queryJson = await core.CallDevToolsProtocolMethodAsync(
                "DOM.querySelectorAll",
                JsonSerializer.Serialize(new { nodeId = rootId, selector = "input[type=\"file\"][name=\"encoded_image\"]" }));
            using var qDoc = JsonDocument.Parse(queryJson);
            var nodes = qDoc.RootElement.GetProperty("nodeIds");
            if (nodes.GetArrayLength() == 0)
            {
                ShowErrorBanner($"Lens upload returned HTTP {httpStatus} and fallback upload input was unavailable.");
                _activeOutcomeTcs?.TrySetResult(new LensUploadOutcome(
                    false, httpStatus, 0, core.Source ?? "", LensGateKind.None, true,
                    _mouseUpStopwatch?.Elapsed.TotalMilliseconds ?? 0,
                    "Fallback input[name=encoded_image] missing"));
                return;
            }

            int nodeId = nodes[0].GetInt32();
            await core.CallDevToolsProtocolMethodAsync(
                "DOM.setFileInputFiles",
                JsonSerializer.Serialize(new { nodeId, files = new[] { _tempFallbackPngPath } }));
            await core.ExecuteScriptAsync(@"
                (() => {
                    const inp = document.querySelector('input[type=file][name=""encoded_image""]');
                    if (inp && inp.files && inp.files.length > 0) inp.dispatchEvent(new Event('change', { bubbles: true }));
                })()");
        }
        catch (Exception ex)
        {
            ShowErrorBanner($"Upload error ({httpStatus}); fallback failed: {ex.Message}");
            AppLogger.Error("Fallback DOM.setFileInputFiles threw exception", ex);
        }
    }

    public void UpdateLocalAnalysis(
        OcrScanResult? ocr,
        IReadOnlyList<SmartChipItem> barcodeChips)
    {
        _fullOcrText = ocr?.FullText ?? string.Empty;
        _selectedOcrText = string.Empty;
        _installedOcrLanguages = ocr?.InstalledLanguages ?? OcrService.GetInstalledLanguageTags();

        var merged = new List<SmartChipItem>(barcodeChips);
        if (ocr is not null)
        {
            var seen = new HashSet<string>(barcodeChips.Select(c => c.RawValue), StringComparer.OrdinalIgnoreCase);
            foreach (var c in ocr.DetectedChips)
            {
                if (seen.Add(c.RawValue)) merged.Add(c);
            }
        }

        _allChips = merged;
        ChipsItemsControl.ItemsSource = _allChips;
        ChipsSection.Visibility = _allChips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        RefreshTextTabDisplay();

        int wordCount = ocr?.Words.Count ?? 0;
        if (wordCount > 0 && _allChips.Count > 0)
            TextTabBtn.Content = $"Text ({wordCount}•QR)";
        else if (wordCount > 0)
            TextTabBtn.Content = $"Text ({wordCount})";
        else if (_allChips.Count > 0)
            TextTabBtn.Content = $"Text ({_allChips.Count})";
        else
            TextTabBtn.Content = "Text";
    }

    public void UpdateSelectedOcrText(string selectedText)
    {
        _selectedOcrText = selectedText ?? string.Empty;
        RefreshTextTabDisplay();
    }

    private void RefreshTextTabDisplay()
    {
        if (!string.IsNullOrWhiteSpace(_selectedOcrText))
        {
            OcrHeaderLabel.Text = "Selected Text on Image (drag elsewhere on image to change)";
            ExtractedTextBox.Text = _selectedOcrText;
            CopyOcrTextBtn.Content = "Copy Selected";
        }
        else if (!string.IsNullOrWhiteSpace(_fullOcrText))
        {
            OcrHeaderLabel.Text = "Extracted Text (drag over words on image to select)";
            ExtractedTextBox.Text = _fullOcrText;
            CopyOcrTextBtn.Content = "Copy All Text";
        }
        else
        {
            var missingDiag = OcrLanguageDiagnostics.DiagnoseMissingPack(_lastLensSnippet, _installedOcrLanguages);
            string installedStr = OcrLanguageDiagnostics.FormatInstalledPacksSummary(_installedOcrLanguages);
            OcrHeaderLabel.Text = missingDiag is not null
                ? $"Missing Windows OCR pack: {missingDiag.SuggestedPackName} ({missingDiag.SuggestedLanguageTag})"
                : $"No local text detected (installed OCR packs: {installedStr})";
            ExtractedTextBox.Text = missingDiag?.Message ?? string.Empty;
            CopyOcrTextBtn.Content = "Copy All Text";
        }
    }

    public void SwitchTab(SidePanelTab tab, bool triggerPostIfNeeded = true)
    {
        _activeTab = tab;
        UpdateTabButtonStyles();

        if (tab == SidePanelTab.Text)
        {
            WebViewHostGrid.Visibility = Visibility.Collapsed;
            TextTabHost.Visibility = Visibility.Visible;
            UiMotionHelper.AnimateReveal(TextTabHost, fromY: 5.0, fromOpacity: 0.25, durationMs: 130);
            if (string.IsNullOrWhiteSpace(_fullOcrText))
            {
                var missingDiag = OcrLanguageDiagnostics.DiagnoseMissingPack(_lastLensSnippet, _installedOcrLanguages);
                if (missingDiag is not null)
                {
                    ShowInfoBanner(missingDiag.Message, showLensFallbackBtn: true);
                }
                else
                {
                    string installedStr = OcrLanguageDiagnostics.FormatInstalledPacksSummary(_installedOcrLanguages);
                    ShowInfoBanner(
                        $"Installed Windows OCR packs: {installedStr}. If the image uses another language, install its Windows language pack or use Lens's 文A Translate chip.",
                        showLensFallbackBtn: true);
                }
            }
            else
            {
                HideInfoBanner();
            }
        }
        else
        {
            TextTabHost.Visibility = Visibility.Collapsed;
            WebViewHostGrid.Visibility = Visibility.Visible;

            if (tab == SidePanelTab.Translate)
            {
                OpenTranslateInWebView();
            }
            else if (tab == SidePanelTab.Lens && triggerPostIfNeeded && _isShowingTranslateOrTextSearch && _pendingCrop is not null)
            {
                // Requirement (6): Never re-navigate to an old vsrid URL; re-POST cleanly instead
                _isShowingTranslateOrTextSearch = false;
                HideInfoBanner();
                var sw = Stopwatch.StartNew();
                _ = SubmitCropAsync(_pendingCrop, sw);
            }
        }

        ActiveTabChanged?.Invoke(this, tab);
    }

    private async void OpenTranslateInWebView()
    {
        string textToTranslate = !string.IsNullOrWhiteSpace(_selectedOcrText) ? _selectedOcrText : _fullOcrText;
        if (string.IsNullOrWhiteSpace(textToTranslate))
        {
            var missingDiag = OcrLanguageDiagnostics.DiagnoseMissingPack(_lastLensSnippet, _installedOcrLanguages);
            string installedStr = OcrLanguageDiagnostics.FormatInstalledPacksSummary(_installedOcrLanguages);
            string msg = missingDiag is not null
                ? missingDiag.Message
                : $"No local OCR text detected (installed Windows OCR packs: {installedStr}). Install the needed language pack or tap Lens's 文A Translate chip.";
            ShowInfoBanner(msg, showLensFallbackBtn: true);
            return;
        }

        var (translateUrl, wasTruncated) = TranslateUrlBuilder.BuildTranslateUrl(textToTranslate);
        if (wasTruncated)
        {
            ShowInfoBanner("Text trimmed to ~3,000 URL-encoded chars. For longer passages, tap Lens's 文A Translate chip.", showLensFallbackBtn: true);
        }
        else
        {
            HideInfoBanner();
        }

        await WarmUpAsync();
        _isShowingTranslateOrTextSearch = true;
        _currentAttemptingUrl = translateUrl;
        _webView?.CoreWebView2?.Navigate(translateUrl);
    }

    private void UpdateTabButtonStyles()
    {
        var activeStyle = Application.Current?.TryFindResource("KnPrimaryButtonStyle") as Style;
        var idleStyle = Application.Current?.TryFindResource("KnGhostButtonStyle") as Style;

        void SetTabStyle(Button btn, bool active)
        {
            var st = active ? activeStyle : idleStyle;
            if (st is not null) btn.Style = st;
        }

        SetTabStyle(LensTabBtn, _activeTab == SidePanelTab.Lens);
        SetTabStyle(TextTabBtn, _activeTab == SidePanelTab.Text);
        SetTabStyle(TranslateTabBtn, _activeTab == SidePanelTab.Translate);
    }

    public void ResetSession(bool keepAlive)
    {
        Interlocked.Increment(ref _uploadGeneration);
        _pendingCrop = null;
        _waitingForGateResolution = false;
        _usedFallbackForCurrentCrop = false;
        _isShowingTranslateOrTextSearch = false;
        _currentAttemptingUrl = string.Empty;
        _fullOcrText = string.Empty;
        _selectedOcrText = string.Empty;
        _lastLensSnippet = string.Empty;
        _allChips = Array.Empty<SmartChipItem>();
        ChipsItemsControl.ItemsSource = null;
        ChipsSection.Visibility = Visibility.Collapsed;
        TextTabBtn.Content = "Text";
        RefreshTextTabDisplay();

        _activeOutcomeTcs?.TrySetCanceled();
        _activeOutcomeTcs = null;

        _activePostStream?.Dispose();
        _activePostStream = null;

        if (_tempFallbackPngPath is not null && File.Exists(_tempFallbackPngPath))
        {
            try { File.Delete(_tempFallbackPngPath); } catch { }
            _tempFallbackPngPath = null;
        }

        HideGateBanner();
        HideErrorBanner();
        HideInfoBanner();
        LoadingBar.Visibility = Visibility.Collapsed;
        _activeTab = SidePanelTab.Lens;
        UpdateTabButtonStyles();
        TextTabHost.Visibility = Visibility.Collapsed;
        WebViewHostGrid.Visibility = Visibility.Visible;

        if (keepAlive)
        {
            if (_isCoreReady && _webView?.CoreWebView2 is not null)
            {
                _webView.CoreWebView2.Navigate("about:blank");
            }
        }
        else
        {
            DisposeWebViewForColdIdle();
        }

        UpdateToolbarButtons();
    }

    private void DisposeWebViewForColdIdle()
    {
        if (!_isCoreReady && _initTask is null) return;

        if (_webView is not null)
        {
            _webView.SizeChanged -= LensWebView_SizeChanged;
            WebViewHostGrid.Children.Clear();
            _webView.Dispose();
            _webView = null;
        }

        _initTask = null;
        _isCoreReady = false;
        _isMobileEmulationActive = false;
        _lastAppliedMetricsHeight = 0;
        CreateWebViewInstance();
        AppLogger.Info("Keep Lens Warm is OFF: disposed WebView2 after panel close to release RAM.");
    }

    private void ShowGateBanner(LensGateKind gate, string url)
    {
        _waitingForGateResolution = true;
        GateBannerText.Text = gate == LensGateKind.Consent
            ? "Accept or reject Google cookies below to continue your Lens search."
            : "Google verification / CAPTCHA detected — complete it below to continue.";
        GateBanner.Visibility = Visibility.Visible;
        EnsurePanelVisibleRequested?.Invoke(this, EventArgs.Empty);
        AppLogger.Warn($"Gate shown in panel ({gate}): {url}");
    }

    private void HideGateBanner() => GateBanner.Visibility = Visibility.Collapsed;

    private void ShowErrorBanner(string msg)
    {
        ErrorBannerText.Text = msg;
        ErrorBanner.Visibility = Visibility.Visible;
        EnsurePanelVisibleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void HideErrorBanner() => ErrorBanner.Visibility = Visibility.Collapsed;

    private void ShowInfoBanner(string msg, bool showLensFallbackBtn = false)
    {
        InfoBannerText.Text = msg;
        FallbackLensTranslateBtn.Visibility = showLensFallbackBtn ? Visibility.Visible : Visibility.Collapsed;
        InfoBanner.Visibility = Visibility.Visible;
    }

    private void HideInfoBanner()
    {
        FallbackLensTranslateBtn.Visibility = Visibility.Collapsed;
        InfoBanner.Visibility = Visibility.Collapsed;
    }

    private void FallbackLensTranslateBtn_Click(object sender, RoutedEventArgs e)
    {
        SwitchTab(SidePanelTab.Lens, triggerPostIfNeeded: true);
    }

    private void UpdateToolbarButtons()
    {
        var core = _webView?.CoreWebView2;
        if (core is null || _activeTab == SidePanelTab.Text)
        {
            BackBtn.IsEnabled = false;
            OpenBrowserBtn.IsEnabled = false;
            return;
        }

        string src = core.Source ?? "";
        bool isRealPage = !string.IsNullOrWhiteSpace(src) &&
                          !src.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
        BackBtn.IsEnabled = core.CanGoBack && isRealPage;
        OpenBrowserBtn.IsEnabled = isRealPage && GeometryAndCropHelper.IsSafeExternalUrl(src);
    }

    private void BackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_webView?.CoreWebView2 is { CanGoBack: true } core)
            core.GoBack();
    }

    private void OpenBrowserBtn_Click(object sender, RoutedEventArgs e)
    {
        string? url = _webView?.CoreWebView2?.Source;
        if (!GeometryAndCropHelper.IsSafeExternalUrl(url)) return;

        Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
        CloseOverlayRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseOverlayRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RetryPostBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingCrop is null) return;
        HideErrorBanner();
        var sw = Stopwatch.StartNew();
        _ = SubmitCropAsync(_pendingCrop, sw);
    }

    private void LensTabBtn_Click(object sender, RoutedEventArgs e) => SwitchTab(SidePanelTab.Lens);
    private void TextTabBtn_Click(object sender, RoutedEventArgs e) => SwitchTab(SidePanelTab.Text);
    private void TranslateTabBtn_Click(object sender, RoutedEventArgs e) => SwitchTab(SidePanelTab.Translate);

    private void CopyOcrTextBtn_Click(object sender, RoutedEventArgs e)
    {
        string toCopy = !string.IsNullOrWhiteSpace(_selectedOcrText) ? _selectedOcrText : _fullOcrText;
        if (!string.IsNullOrWhiteSpace(toCopy))
        {
            Clipboard.SetText(toCopy);
            CopyOcrTextBtn.Content = "Copied ✓";
        }
    }

    private async void SearchOcrTextBtn_Click(object sender, RoutedEventArgs e)
    {
        string q = !string.IsNullOrWhiteSpace(_selectedOcrText) ? _selectedOcrText : _fullOcrText;
        if (string.IsNullOrWhiteSpace(q)) return;

        string trimmed = q.Trim();
        if (trimmed.Length > 500) trimmed = trimmed[..500];
        string url = $"https://www.google.com/search?q={Uri.EscapeDataString(trimmed)}";

        SwitchTab(SidePanelTab.Lens, triggerPostIfNeeded: false);
        _isShowingTranslateOrTextSearch = true;
        await WarmUpAsync();
        _webView?.CoreWebView2?.Navigate(url);
    }

    public async Task NavigateUrlInPanelAsync(string url)
    {
        if (!GeometryAndCropHelper.IsSafeExternalUrl(url)) return;
        SwitchTab(SidePanelTab.Lens, triggerPostIfNeeded: false);
        _isShowingTranslateOrTextSearch = true;
        _currentAttemptingUrl = url;
        await WarmUpAsync();
        _webView?.CoreWebView2?.Navigate(url);
    }

    private async void ChipOpenBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SmartChipItem chip } &&
            GeometryAndCropHelper.IsSafeExternalUrl(chip.ActionUrl))
        {
            await NavigateUrlInPanelAsync(chip.ActionUrl!);
        }
    }

    private void ChipCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SmartChipItem chip } btn)
        {
            string val = chip.CopyValue ?? chip.RawValue;
            if (!string.IsNullOrEmpty(val))
            {
                Clipboard.SetText(val);
                btn.Content = "Copied ✓";
            }
        }
    }
}
