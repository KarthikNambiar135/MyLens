using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MyLens.Controls;
using MyLens.Models;
using MyLens.Services;

namespace MyLens.Windows;

public partial class OverlayWindow : Window
{
    public const double SidePanelWidthDip = 420.0;

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const int DwmwaCloak = 13;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;

    private MonitorSnapshot? _snapshot;
    private IReadOnlyList<Int32Rect> _windowRectsPhysical = Array.Empty<Int32Rect>();
    private SnipCaptureMode _captureMode = SnipCaptureMode.Rectangle;

    private bool _isDraggingSelection;
    private Point _dragStartDip;
    private readonly List<Point> _freeformPoints = new();
    private Rect _currentSelectionDip;
    private Int32Rect _currentSelectionPhysical;
    private CancellationTokenSource? _activeCropCts;
    private bool _isClosingApp;
    private bool _isAutomatedInputLocked;
    private Task? _startupWarmTask;
    private Int32Rect _homePhysicalBounds;
    private bool _isCloakedAtStartup;

    // Color picker & cached brush state (zero allocations during 240Hz mouse move)
    private byte _lastPickedR, _lastPickedG, _lastPickedB;
    private readonly SolidColorBrush _loupeSwatchBrush = new(Colors.Black);

    private static readonly Brush OcrNormalFill = FreezeBrush(Color.FromArgb(22, 255, 255, 255));
    private static readonly Brush OcrNormalStroke = FreezeBrush(Color.FromArgb(76, 255, 255, 255));
    private Brush _ocrSelectedFill = FreezeBrush(ThemeManager.CurrentPalette.OcrSelectedFill);
    private Brush _ocrSelectedStroke = FreezeBrush(ThemeManager.CurrentPalette.OcrSelectedStroke);

    private static Brush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // Slice 2 OCR & Text Selection state
    private bool _isTextSelectionMode;
    private bool _isDraggingOcrWords;
    private int _ocrAnchorWordIdx = -1;
    private IReadOnlyList<OcrWordBox> _ocrWords = Array.Empty<OcrWordBox>();
    private readonly List<Rectangle> _wordRectVisuals = new();
    private HashSet<int> _selectedWordIndices = new();
    private string _selectedOcrText = string.Empty;

    public string DeviceName { get; private set; } = string.Empty;
    public bool IsLensWarm => SidePanel.IsReady;
    public uint? BrowserProcessId => SidePanel.BrowserProcessId;

    public event EventHandler? DismissRequested;
    public event EventHandler<OverlayWindow>? SelectionStartedOnMonitor;
    public event EventHandler<SnipCaptureMode>? CaptureModeChanged;
    public event EventHandler? ThemeCycleRequested;

    public OverlayWindow()
    {
        InitializeComponent();
        RefreshThemeVisuals();

        SourceInitialized += OnSourceInitialized;
        Closing += (_, e) =>
        {
            if (!_isClosingApp)
            {
                e.Cancel = true;
                HideAndReset(keepLensWarm: true);
            }
        };

        SidePanel.CloseOverlayRequested += (_, _) => DismissRequested?.Invoke(this, EventArgs.Empty);
        SidePanel.EnsurePanelVisibleRequested += (_, _) =>
        {
            if (SidePanel.Visibility != Visibility.Visible && _snapshot is not null)
            {
                DockSidePanel(PanelDockSide.Right, _snapshot);
            }
        };
        SidePanel.ActiveTabChanged += (_, tab) =>
        {
            if (tab == SidePanelTab.Text && _ocrWords.Count > 0)
            {
                SetTextSelectionMode(true);
            }
        };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        long exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        exStyle = (exStyle | WsExToolWindow) & ~WsExAppWindow;
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(exStyle));
    }

    public IntPtr GetWindowHandle() => new WindowInteropHelper(this).Handle;

    /// <summary>
    /// Shows each pre-created overlay once offscreen at startup with its real monitor DIP dimensions
    /// and a real canvas + shadow shader pass (plus WebView2 warmup on the primary monitor),
    /// eliminating first-real-show JIT and swapchain resize latency.
    /// </summary>
    public void PreInitializeHidden(MonitorLayoutInfo layout, bool warmWebViewAtStartup)
    {
        DeviceName = layout.DeviceName;
        _homePhysicalBounds = layout.PhysicalBounds;
        double dipW = Math.Max(640, layout.DipWidth);
        double dipH = Math.Max(480, layout.DipHeight);

        Width = dipW;
        Height = dipH;

        // Render dummy 1x1 frozen bitmap stretched to exact monitor size so WPF DirectX
        // swapchain, ModeToolbar visual tree, and shadow shaders pre-JIT at real monitor dimensions.
        var dummy = BitmapSource.Create(
            1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 0, 255 }, 4);
        dummy.Freeze();
        FrozenScreenImage.Source = dummy;
        FrozenScreenImage.Width = dipW;
        FrozenScreenImage.Height = dipH;
        CaptureCanvas.Width = dipW;
        CaptureCanvas.Height = dipH;
        UpdateDimMask(Rect.Empty, dipW, dipH);

        if (warmWebViewAtStartup)
        {
            RightDockCol.Width = new GridLength(SidePanelWidthDip);
            SidePanel.Visibility = Visibility.Visible;
        }

        // Cloak HWND via DWM on the target monitor itself so Monitor 2 inherits its true DPI (e.g. 96 DPI)
        // with zero visible flash, instead of inheriting Primary DPI at -32000,-32000.
        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        int cloak = 1;
        _isCloakedAtStartup = DwmSetWindowAttribute(hwnd, DwmwaCloak, ref cloak, sizeof(int)) == 0;
        if (_isCloakedAtStartup)
        {
            Left = layout.PhysicalBounds.X;
            Top = layout.PhysicalBounds.Y;
        }
        else
        {
            Left = -32000;
            Top = -32000;
        }

        Show();
        if (_isCloakedAtStartup)
        {
            ApplyPhysicalBoundsToHwnd(hwnd, layout.PhysicalBounds, SwpNoZOrder | SwpNoActivate);
        }

        _startupWarmTask = CompleteOffscreenStartupWarmupAsync(warmWebViewAtStartup);
    }

    private async Task CompleteOffscreenStartupWarmupAsync(bool warmWebView)
    {
        try
        {
            // Yield once at Render priority so WPF completes its initial visual/shader pass cloaked
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            if (warmWebView)
            {
                await SidePanel.WarmUpAsync();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Offscreen startup warmup failed", ex);
        }
        finally
        {
            if (_snapshot is null)
            {
                FrozenScreenImage.Source = null;
                UndockSidePanel();
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero && !_isCloakedAtStartup)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, -32000, -32000, 0, 0, SwpNoSize | SwpHideWindow | SwpNoActivate);
                }
                Hide();
                if (hwnd != IntPtr.Zero && _isCloakedAtStartup)
                {
                    int uncloak = 0;
                    _ = DwmSetWindowAttribute(hwnd, DwmwaCloak, ref uncloak, sizeof(int));
                    _isCloakedAtStartup = false;
                }
            }
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        Int32Rect targetPhys = _snapshot?.PhysicalBounds ?? _homePhysicalBounds;
        if (targetPhys.Width > 0 && targetPhys.Height > 0 && newDpi.DpiScaleX > 0 && newDpi.DpiScaleY > 0)
        {
            Width = targetPhys.Width / newDpi.DpiScaleX;
            Height = targetPhys.Height / newDpi.DpiScaleY;
        }
    }

    private void ApplyPhysicalBoundsToHwnd(IntPtr hwnd, Int32Rect bounds, uint flags)
    {
        SetWindowPos(hwnd, HwndTopmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);
        // If moving across monitors triggered synchronous WM_DPICHANGED, enforce exact target physical rect again.
        SetWindowPos(hwnd, HwndTopmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags | SwpNoZOrder);
    }

    public void SetAutomatedInputLock(bool locked)
    {
        _isAutomatedInputLocked = locked;
        CaptureCanvas.IsHitTestVisible = !locked;
    }

    public void SetCaptureMode(SnipCaptureMode mode, bool notify = false)
    {
        _captureMode = mode;
        UpdateModeToolbarStyles();

        if (mode != SnipCaptureMode.ColorPicker)
        {
            ColorLoupe.Visibility = Visibility.Collapsed;
        }
        else
        {
            SetTextSelectionMode(false);
            CaptureCanvas.Cursor = Cursors.Cross;
        }

        if (mode == SnipCaptureMode.Window || mode == SnipCaptureMode.FullScreen)
        {
            SetTextSelectionMode(false);
        }

        if (notify) CaptureModeChanged?.Invoke(this, mode);
    }

    public void ShowFrozen(
        MonitorSnapshot snapshot,
        IReadOnlyList<Int32Rect> visibleWindowBounds,
        bool activateWindow)
    {
        _snapshot = snapshot;
        _windowRectsPhysical = visibleWindowBounds;
        DeviceName = snapshot.DeviceName;
        _isDraggingSelection = false;
        _isDraggingOcrWords = false;
        _freeformPoints.Clear();
        _currentSelectionDip = Rect.Empty;
        _currentSelectionPhysical = Int32Rect.Empty;
        ClearOcrVisuals();

        if (activateWindow && !SidePanel.IsReady)
        {
            _ = SidePanel.WarmUpAsync();
        }

        UndockSidePanel();
        FreeformGlowPath.Visibility = Visibility.Collapsed;
        FreeformGlowPath.Data = null;
        SelectionBorder.Visibility = Visibility.Collapsed;
        SizeBadge.Visibility = Visibility.Collapsed;
        ColorLoupe.Visibility = Visibility.Collapsed;
        ColorCopiedPill.Visibility = Visibility.Collapsed;
        SelectionOverlayStack.Visibility = Visibility.Collapsed;
        CanvasChipsControl.Visibility = Visibility.Collapsed;
        CanvasChipsControl.ItemsSource = null;
        CopyBtn.Content = "Copy";
        SetTextSelectionMode(false);
        SetCaptureMode(SnipCaptureMode.Rectangle, notify: false);

        double dipW = snapshot.DipWidth;
        double dipH = snapshot.DipHeight;
        CaptureCanvas.Width = dipW;
        CaptureCanvas.Height = dipH;
        OcrWordOverlayCanvas.Width = dipW;
        OcrWordOverlayCanvas.Height = dipH;

        FrozenScreenImage.Source = snapshot.FrozenBitmap;
        FrozenScreenImage.Width = dipW;
        FrozenScreenImage.Height = dipH;
        Canvas.SetLeft(FrozenScreenImage, 0);
        Canvas.SetTop(FrozenScreenImage, 0);

        UpdateDimMask(Rect.Empty, dipW, dipH);
        CanvasScrollViewer.ScrollToHorizontalOffset(0);
        CanvasScrollViewer.ScrollToVerticalOffset(0);

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (_isCloakedAtStartup && hwnd != IntPtr.Zero)
        {
            int uncloak = 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaCloak, ref uncloak, sizeof(int));
            _isCloakedAtStartup = false;
        }

        Width = dipW;
        Height = dipH;

        if (!IsVisible) Show();

        uint flags = SwpShowWindow | (activateWindow ? 0u : SwpNoActivate);
        ApplyPhysicalBoundsToHwnd(hwnd, snapshot.PhysicalBounds, flags);

        if (activateWindow)
        {
            Activate();
            Focus();
        }

        if (!_isAutomatedInputLocked)
        {
            UiMotionHelper.AnimateReveal(TopToolbar, fromY: -10.0, fromOpacity: 0.0, durationMs: 320, fromScale: 0.96);
            Dispatcher.InvokeAsync(UpdateModeGlideIndicator, System.Windows.Threading.DispatcherPriority.Loaded);
        }

#if DEBUG
        var dpi = VisualTreeHelper.GetDpi(this);
        var src = PresentationSource.FromVisual(this);
        var m = src?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        AppLogger.Info(
            $"ShowFrozen [{DeviceName}] snapPhys={snapshot.PhysicalBounds.Width}x{snapshot.PhysicalBounds.Height}@{snapshot.DpiScaleX:F2} " +
            $"dipCanvas={dipW:F1}x{dipH:F1} winProp={Width:F1}x{Height:F1} actual={ActualWidth:F1}x{ActualHeight:F1} " +
            $"wpfDpi={dpi.DpiScaleX:F2} matrix={m.M11:F2}x{m.M22:F2}");
#endif
    }

    public void HideAndReset(bool keepLensWarm)
    {
        _activeCropCts?.Cancel();
        _activeCropCts?.Dispose();
        _activeCropCts = null;

        _isDraggingSelection = false;
        _isDraggingOcrWords = false;
        _freeformPoints.Clear();
        _snapshot = null;
        FrozenScreenImage.Source = null;
        ColorLoupe.Visibility = Visibility.Collapsed;
        ColorCopiedPill.Visibility = Visibility.Collapsed;
        FreeformGlowPath.Visibility = Visibility.Collapsed;
        ClearOcrVisuals();
        UndockSidePanel();
        SidePanel.ResetSession(keepAlive: keepLensWarm);

        if (IsVisible)
        {
            Hide();
        }
    }

    public void CollapseSelectionOnly()
    {
        _activeCropCts?.Cancel();
        _isDraggingSelection = false;
        _isDraggingOcrWords = false;
        _freeformPoints.Clear();
        _currentSelectionDip = Rect.Empty;
        _currentSelectionPhysical = Int32Rect.Empty;
        ClearOcrVisuals();
        SetTextSelectionMode(false);
        FreeformGlowPath.Visibility = Visibility.Collapsed;
        SelectionBorder.Visibility = Visibility.Collapsed;
        SizeBadge.Visibility = Visibility.Collapsed;
        ColorLoupe.Visibility = Visibility.Collapsed;
        SelectionOverlayStack.Visibility = Visibility.Collapsed;
        CanvasChipsControl.Visibility = Visibility.Collapsed;
        UndockSidePanel();

        if (_snapshot is not null)
        {
            UpdateDimMask(Rect.Empty, _snapshot.DipWidth, _snapshot.DipHeight);
            CanvasScrollViewer.ScrollToHorizontalOffset(0);
        }
    }

    public Task WarmLensAsync() => _startupWarmTask is { IsCompleted: false }
        ? _startupWarmTask
        : SidePanel.WarmUpAsync();

    public Task<LensUploadOutcome> SubmitSyntheticCropForTestAsync(
        EncodedCropResult crop,
        MonitorSnapshot snapshot,
        Rect selectionDip,
        Stopwatch sw,
        CancellationToken ct = default)
    {
        _snapshot = snapshot;
        _currentSelectionDip = selectionDip;
        DockSidePanel(GeometryAndCropHelper.ChoosePanelDockSide(selectionDip, snapshot.DipWidth), snapshot);
        return SidePanel.SubmitCropAsync(crop, sw, ct);
    }

    public void ForceCloseForExit()
    {
        _isClosingApp = true;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DismissRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            CopyCurrentAction();
            e.Handled = true;
        }
    }

    private async void CaptureCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isAutomatedInputLocked || _snapshot is null) return;

        SelectionStartedOnMonitor?.Invoke(this, this);
        Activate();
        Point pos = e.GetPosition(CaptureCanvas);

        // Color Picker: copy HEX (or RGB if Shift held) and STAY frozen!
        if (_captureMode == SnipCaptureMode.ColorPicker)
        {
            UpdateColorLoupe(pos);
            string formatted = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift
                ? ColorPickerHelper.FormatRgb(_lastPickedR, _lastPickedG, _lastPickedB)
                : ColorPickerHelper.FormatHex(_lastPickedR, _lastPickedG, _lastPickedB);
            Clipboard.SetText(formatted);
            ColorCopiedPillText.Text = $"Copied {formatted} ✓";
            if (ColorCopiedPill.Visibility != Visibility.Visible)
            {
                ColorCopiedPill.Visibility = Visibility.Visible;
                UiMotionHelper.AnimateReveal(ColorCopiedPill, fromY: -4.0, fromOpacity: 0.2, durationMs: 120);
            }
            return;
        }

        // Text Selection Mode inside current selection
        if (_isTextSelectionMode && !_currentSelectionDip.IsEmpty && _currentSelectionDip.Contains(pos))
        {
            int hitIdx = OcrSelectionHelper.HitTestWordIndex(_ocrWords, pos);
            if (hitIdx >= 0)
            {
                _isDraggingOcrWords = true;
                _ocrAnchorWordIdx = hitIdx;
                CaptureCanvas.CaptureMouse();
                ApplyOcrWordHighlight(OcrSelectionHelper.ComputeSelectedWordIndices(_ocrWords, hitIdx, hitIdx));
                return;
            }
            else
            {
                ApplyOcrWordHighlight(Array.Empty<int>());
                return;
            }
        }

        // Window Snap: single click selects hovered window immediately
        if (_captureMode == SnipCaptureMode.Window)
        {
            Rect winRect = WindowEnumerationService.HitTestMonitorWindowRectDip(_windowRectsPhysical, _snapshot, pos);
            if (winRect.Width >= 6 && winRect.Height >= 6)
            {
                await FinalizeRegionSelectionAsync(winRect);
            }
            return;
        }

        // Full Screen: single click captures the entire clicked monitor
        if (_captureMode == SnipCaptureMode.FullScreen)
        {
            Rect fullRect = new(0, 0, _snapshot.DipWidth, _snapshot.DipHeight);
            await FinalizeRegionSelectionAsync(fullRect);
            return;
        }

        // Rectangle or Freeform drag start
        SetTextSelectionMode(false);
        ClearOcrVisuals();
        _activeCropCts?.Cancel();
        SelectionOverlayStack.Visibility = Visibility.Collapsed;
        CanvasChipsControl.Visibility = Visibility.Collapsed;
        CopyBtn.Content = "Copy";

        _isDraggingSelection = true;
        _dragStartDip = pos;
        CaptureCanvas.CaptureMouse();

        if (_captureMode == SnipCaptureMode.Freeform)
        {
            _freeformPoints.Clear();
            _freeformPoints.Add(pos);
            UpdateFreeformGlowVisual();
        }
        else
        {
            UpdateDragVisuals(_dragStartDip, _dragStartDip);
        }
    }

    private void CaptureCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isAutomatedInputLocked || _snapshot is null) return;
        if (_captureMode == SnipCaptureMode.ColorPicker)
        {
            Point pos = e.GetPosition(CaptureCanvas);
            UpdateColorLoupe(pos);
            string rgb = ColorPickerHelper.FormatRgb(_lastPickedR, _lastPickedG, _lastPickedB);
            Clipboard.SetText(rgb);
            ColorCopiedPillText.Text = $"Copied {rgb} ✓";
            if (ColorCopiedPill.Visibility != Visibility.Visible)
            {
                ColorCopiedPill.Visibility = Visibility.Visible;
                UiMotionHelper.AnimateReveal(ColorCopiedPill, fromY: -4.0, fromOpacity: 0.2, durationMs: 120);
            }
            e.Handled = true;
        }
    }

    private void CaptureCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isAutomatedInputLocked || _snapshot is null) return;
        Point cur = e.GetPosition(CaptureCanvas);

        if (_captureMode == SnipCaptureMode.ColorPicker)
        {
            UpdateColorLoupe(cur);
            return;
        }

        if (_isDraggingOcrWords)
        {
            int hitIdx = OcrSelectionHelper.HitTestWordIndex(_ocrWords, cur, toleranceDip: 14.0);
            if (hitIdx >= 0)
            {
                ApplyOcrWordHighlight(OcrSelectionHelper.ComputeSelectedWordIndices(_ocrWords, _ocrAnchorWordIdx, hitIdx));
            }
            return;
        }

        if (_isDraggingSelection)
        {
            if (_captureMode == SnipCaptureMode.Freeform)
            {
                if (_freeformPoints.Count == 0 ||
                    (_freeformPoints[^1] - cur).LengthSquared >= 4.0)
                {
                    _freeformPoints.Add(cur);
                    UpdateFreeformGlowVisual();
                }
            }
            else
            {
                UpdateDragVisuals(_dragStartDip, cur);
            }
            return;
        }

        if (_captureMode == SnipCaptureMode.Window && _currentSelectionDip.IsEmpty)
        {
            Rect hoverWin = WindowEnumerationService.HitTestMonitorWindowRectDip(_windowRectsPhysical, _snapshot, cur);
            UpdateDimMask(hoverWin, _snapshot.DipWidth, _snapshot.DipHeight);
            PositionSelectionBorder(hoverWin);
            return;
        }

        if (_captureMode == SnipCaptureMode.FullScreen && _currentSelectionDip.IsEmpty)
        {
            Rect full = new(0, 0, _snapshot.DipWidth, _snapshot.DipHeight);
            UpdateDimMask(full, _snapshot.DipWidth, _snapshot.DipHeight);
            PositionSelectionBorder(full);
            return;
        }

        if (_isTextSelectionMode && !_currentSelectionDip.IsEmpty && _currentSelectionDip.Contains(cur))
        {
            int hoverIdx = OcrSelectionHelper.HitTestWordIndex(_ocrWords, cur, toleranceDip: 3.0);
            CaptureCanvas.Cursor = hoverIdx >= 0 ? Cursors.IBeam : Cursors.Arrow;
        }
        else
        {
            CaptureCanvas.Cursor = Cursors.Cross;
        }
    }

    private async void CaptureCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isAutomatedInputLocked || _snapshot is null) return;

        if (_isDraggingOcrWords)
        {
            _isDraggingOcrWords = false;
            CaptureCanvas.ReleaseMouseCapture();
            Point cur = e.GetPosition(CaptureCanvas);
            int hitIdx = OcrSelectionHelper.HitTestWordIndex(_ocrWords, cur, toleranceDip: 14.0);
            if (hitIdx >= 0)
            {
                ApplyOcrWordHighlight(OcrSelectionHelper.ComputeSelectedWordIndices(_ocrWords, _ocrAnchorWordIdx, hitIdx));
            }
            SidePanel.UpdateSelectedOcrText(_selectedOcrText);
            return;
        }

        if (!_isDraggingSelection) return;

        _isDraggingSelection = false;
        CaptureCanvas.ReleaseMouseCapture();

        Point end = e.GetPosition(CaptureCanvas);
        Rect rect;
        if (_captureMode == SnipCaptureMode.Freeform)
        {
            _freeformPoints.Add(end);
            rect = GeometryAndCropHelper.ComputeFreeformBoundingBox(_freeformPoints, _snapshot.DipWidth, _snapshot.DipHeight);
            FreeformGlowPath.Visibility = Visibility.Collapsed;
        }
        else
        {
            rect = NormalizeClampedRect(_dragStartDip, end, _snapshot.DipWidth, _snapshot.DipHeight);
        }

        if (rect.Width < 6 || rect.Height < 6)
        {
            CollapseSelectionOnly();
            return;
        }

        await FinalizeRegionSelectionAsync(rect);
    }

    private async Task FinalizeRegionSelectionAsync(Rect rect)
    {
        if (_snapshot is null) return;

        var mouseUpSw = Stopwatch.StartNew();

        _currentSelectionDip = rect;
        _currentSelectionPhysical = GeometryAndCropHelper.DipRectToPhysicalCrop(
            rect,
            _snapshot.DipWidth,
            _snapshot.DipHeight,
            _snapshot.FrozenBitmap.PixelWidth,
            _snapshot.FrozenBitmap.PixelHeight);

        SizeBadge.Visibility = Visibility.Collapsed;
        UpdateDimMask(rect, _snapshot.DipWidth, _snapshot.DipHeight);
        PositionSelectionBorder(rect);

        PanelDockSide dockSide = GeometryAndCropHelper.ChoosePanelDockSide(rect, _snapshot.DipWidth);
        DockSidePanel(dockSide, _snapshot);
        PositionSelectionOverlayStack(rect, _snapshot.DipWidth, _snapshot.DipHeight);

        await RunSelectionPipelineAsync(_snapshot, _currentSelectionPhysical, mouseUpSw);
    }

    private async Task RunSelectionPipelineAsync(
        MonitorSnapshot snapshot,
        Int32Rect physicalCrop,
        Stopwatch mouseUpSw)
    {
        _activeCropCts?.Cancel();
        _activeCropCts?.Dispose();
        var cts = new CancellationTokenSource();
        _activeCropCts = cts;

        try
        {
            BitmapSource frozenSource = snapshot.FrozenBitmap;

            // (1) Encode JPEG (~85) for Google Lens upload while keeping lossless source for Copy/OCR/QR
            Task<EncodedCropResult> encodeTask = Task.Run(
                () => GeometryAndCropHelper.CropDownscaleAndEncodeJpeg(frozenSource, physicalCrop),
                cts.Token);

            Task<OcrScanResult> ocrTask = OcrService.RecognizeAsync(
                frozenSource, physicalCrop, snapshot.DpiScaleX, snapshot.DpiScaleY);

            Task<IReadOnlyList<SmartChipItem>> barcodeTask = BarcodeService.ScanAsync(
                frozenSource, physicalCrop);

            EncodedCropResult encoded = await encodeTask;
            if (cts.IsCancellationRequested) return;

            Task<LensUploadOutcome> lensTask = SidePanel.SubmitCropAsync(encoded, mouseUpSw, cts.Token);

            await Task.WhenAll(ocrTask, barcodeTask);
            if (!cts.IsCancellationRequested)
            {
                OcrScanResult ocr = ocrTask.Result;
                IReadOnlyList<SmartChipItem> barcodes = barcodeTask.Result;

                PopulateOcrWordVisuals(ocr.Words);
                SidePanel.UpdateLocalAnalysis(ocr, barcodes);

                var allChips = barcodes.Concat(ocr.DetectedChips)
                    .DistinctBy(c => c.RawValue)
                    .Take(4)
                    .ToList();

                if (allChips.Count > 0)
                {
                    CanvasChipsControl.ItemsSource = allChips;
                    CanvasChipsControl.Visibility = Visibility.Visible;
                    PositionSelectionOverlayStack(_currentSelectionDip, snapshot.DipWidth, snapshot.DipHeight);
                }
                else
                {
                    CanvasChipsControl.Visibility = Visibility.Collapsed;
                }
            }

            await lensTask;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("Selection pipeline error", ex);
        }
    }

    private void UpdateFreeformGlowVisual()
    {
        if (_snapshot is null || _freeformPoints.Count < 2) return;

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(_freeformPoints[0], false, false);
            ctx.PolyLineTo(_freeformPoints.Skip(1).ToList(), true, true);
        }
        geo.Freeze();

        FreeformGlowPath.Data = geo;
        FreeformGlowPath.Visibility = Visibility.Visible;

        Rect bbox = GeometryAndCropHelper.ComputeFreeformBoundingBox(
            _freeformPoints, _snapshot.DipWidth, _snapshot.DipHeight);
        UpdateDimMask(bbox, _snapshot.DipWidth, _snapshot.DipHeight);
    }

    private void UpdateColorLoupe(Point cursorDip)
    {
        if (_snapshot is null) return;

        int physX = (int)Math.Floor(cursorDip.X * _snapshot.DpiScaleX);
        int physY = (int)Math.Floor(cursorDip.Y * _snapshot.DpiScaleY);

        BitmapSource patch = ColorPickerHelper.SamplePixelAndPatch(
            _snapshot.FrozenBitmap, physX, physY,
            out byte r, out byte g, out byte b);

        _lastPickedR = r;
        _lastPickedG = g;
        _lastPickedB = b;

        ColorLoupeImage.Source = patch;
        _loupeSwatchBrush.Color = Color.FromRgb(r, g, b);
        ColorLoupeSwatch.Background = _loupeSwatchBrush;
        ColorLoupeHexText.Text = ColorPickerHelper.FormatHex(r, g, b);
        ColorLoupeRgbText.Text = ColorPickerHelper.FormatRgb(r, g, b);
        ColorLoupe.Visibility = Visibility.Visible;

        ColorLoupe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size loupeSize = ColorLoupe.DesiredSize;
        double lx = cursorDip.X + 20;
        double ly = cursorDip.Y + 20;
        if (lx + loupeSize.Width > _snapshot.DipWidth - 8) lx = cursorDip.X - loupeSize.Width - 20;
        if (ly + loupeSize.Height > _snapshot.DipHeight - 8) ly = cursorDip.Y - loupeSize.Height - 20;

        Canvas.SetLeft(ColorLoupe, Math.Max(8, lx));
        Canvas.SetTop(ColorLoupe, Math.Max(8, ly));
    }

    private void PopulateOcrWordVisuals(IReadOnlyList<OcrWordBox> words)
    {
        ClearOcrVisuals();
        _ocrWords = words;

        foreach (var word in words)
        {
            var rectVisual = new Rectangle
            {
                Width = word.DipBoundsInMonitor.Width,
                Height = word.DipBoundsInMonitor.Height,
                Fill = OcrNormalFill,
                Stroke = OcrNormalStroke,
                StrokeThickness = 1,
                RadiusX = 0,
                RadiusY = 0
            };
            Canvas.SetLeft(rectVisual, word.DipBoundsInMonitor.X);
            Canvas.SetTop(rectVisual, word.DipBoundsInMonitor.Y);
            OcrWordOverlayCanvas.Children.Add(rectVisual);
            _wordRectVisuals.Add(rectVisual);
        }

        SelectTextBtn.Content = words.Count > 0 ? $"Select Text ({words.Count})" : "Select Text";
    }

    private void ApplyOcrWordHighlight(IReadOnlyList<int> selectedIndices)
    {
        _selectedWordIndices = new HashSet<int>(selectedIndices);
        _selectedOcrText = OcrSelectionHelper.BuildSelectedText(_ocrWords, selectedIndices);

        for (int i = 0; i < _wordRectVisuals.Count; i++)
        {
            bool sel = _selectedWordIndices.Contains(i);
            _wordRectVisuals[i].Fill = sel ? _ocrSelectedFill : OcrNormalFill;
            _wordRectVisuals[i].Stroke = sel ? _ocrSelectedStroke : OcrNormalStroke;
        }

        SidePanel.UpdateSelectedOcrText(_selectedOcrText);
        CopyBtn.Content = !string.IsNullOrEmpty(_selectedOcrText) ? "Copy Text" : "Copy";
    }

    private void ClearOcrVisuals()
    {
        _ocrWords = Array.Empty<OcrWordBox>();
        _wordRectVisuals.Clear();
        _selectedWordIndices.Clear();
        _selectedOcrText = string.Empty;
        OcrWordOverlayCanvas.Children.Clear();
        SelectTextBtn.Content = "Select Text";
    }

    private void SetTextSelectionMode(bool enabled)
    {
        _isTextSelectionMode = enabled;
        OcrWordOverlayCanvas.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        var styleKey = enabled ? "KnActiveModeButtonStyle" : "KnPillButtonStyle";
        if (Application.Current?.TryFindResource(styleKey) is Style st)
        {
            SelectTextBtn.Style = st;
        }
        if (!enabled)
        {
            CaptureCanvas.Cursor = Cursors.Cross;
        }
    }

    private void UpdateModeToolbarStyles()
    {
        var activeStyle = Application.Current?.TryFindResource("KnActiveModeButtonStyle") as Style;
        var idleStyle = Application.Current?.TryFindResource("KnGhostButtonStyle") as Style;
        var activeFg = Application.Current?.TryFindResource("AccentTextHighlightBrush") as Brush;
        var mutedFg = Application.Current?.TryFindResource("MutedInkBrush") as Brush;

        void StylePrimaryBtn(Button btn, SnipCaptureMode mode)
        {
            bool active = _captureMode == mode;
            if (activeFg is not null && mutedFg is not null)
                btn.Foreground = active ? activeFg : mutedFg;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
        }

        StylePrimaryBtn(ModeRectBtn, SnipCaptureMode.Rectangle);
        StylePrimaryBtn(ModeFreeformBtn, SnipCaptureMode.Freeform);
        StylePrimaryBtn(ModeWindowBtn, SnipCaptureMode.Window);
        StylePrimaryBtn(ModeFullBtn, SnipCaptureMode.FullScreen);

        bool colorActive = _captureMode == SnipCaptureMode.ColorPicker;
        if (colorActive && activeStyle is not null) ModeColorBtn.Style = activeStyle;
        else if (!colorActive && idleStyle is not null) ModeColorBtn.Style = idleStyle;

        UpdateModeGlideIndicator();
    }

    private void UpdateModeGlideIndicator()
    {
        Button? target = _captureMode switch
        {
            SnipCaptureMode.Rectangle => ModeRectBtn,
            SnipCaptureMode.Freeform => ModeFreeformBtn,
            SnipCaptureMode.Window => ModeWindowBtn,
            SnipCaptureMode.FullScreen => ModeFullBtn,
            _ => null
        };

        if (target is null)
        {
            UiMotionHelper.FadeOutIndicator(ModeGlideIndicator);
            return;
        }

        if (target.ActualWidth <= 0 || ModeSwitcherHost.ActualWidth <= 0)
            return;

        Point origin = target.TranslatePoint(new Point(0, 0), ModeSwitcherHost);
        UiMotionHelper.GlideIndicator(ModeGlideIndicator, origin.X, target.ActualWidth);
    }

    private void DockSidePanel(PanelDockSide side, MonitorSnapshot snapshot)
    {
        bool wasCollapsed = SidePanel.Visibility != Visibility.Visible;
        double panelW = Math.Min(SidePanelWidthDip, Math.Max(320, snapshot.DipWidth * 0.45));
        if (side == PanelDockSide.Left)
        {
            LeftDockCol.Width = new GridLength(panelW);
            RightDockCol.Width = new GridLength(0);
            Grid.SetColumn(SidePanel, 0);
            CanvasScrollViewer.ScrollToHorizontalOffset(panelW);
        }
        else
        {
            LeftDockCol.Width = new GridLength(0);
            RightDockCol.Width = new GridLength(panelW);
            Grid.SetColumn(SidePanel, 2);
            CanvasScrollViewer.ScrollToHorizontalOffset(0);
        }

        SidePanel.Visibility = Visibility.Visible;
        if (wasCollapsed && !_isAutomatedInputLocked)
        {
            UiMotionHelper.AnimateDrawerOpen(SidePanel, side == PanelDockSide.Left ? -34.0 : 34.0);
        }
    }

    private void UndockSidePanel()
    {
        SidePanel.Visibility = Visibility.Collapsed;
        LeftDockCol.Width = new GridLength(0);
        RightDockCol.Width = new GridLength(0);
    }

    private void UpdateDragVisuals(Point start, Point current)
    {
        if (_snapshot is null) return;

        Rect rect = NormalizeClampedRect(start, current, _snapshot.DipWidth, _snapshot.DipHeight);
        UpdateDimMask(rect, _snapshot.DipWidth, _snapshot.DipHeight);
        PositionSelectionBorder(rect);

        Int32Rect phys = GeometryAndCropHelper.DipRectToPhysicalCrop(
            rect,
            _snapshot.DipWidth,
            _snapshot.DipHeight,
            _snapshot.FrozenBitmap.PixelWidth,
            _snapshot.FrozenBitmap.PixelHeight);

        SizeBadgeText.Text = $"{phys.Width} × {phys.Height}";
        SizeBadge.Visibility = Visibility.Visible;
        double badgeX = Math.Min(rect.Right - 72, Math.Max(rect.Left, rect.Left));
        double badgeY = rect.Top >= 30 ? rect.Top - 28 : rect.Bottom + 6;
        Canvas.SetLeft(SizeBadge, Math.Max(8, badgeX));
        Canvas.SetTop(SizeBadge, Math.Max(8, badgeY));
    }

    private void PositionSelectionBorder(Rect rect)
    {
        SelectionBorder.Visibility = Visibility.Visible;
        SelectionBorder.Width = Math.Max(2, rect.Width);
        SelectionBorder.Height = Math.Max(2, rect.Height);
        Canvas.SetLeft(SelectionBorder, rect.X);
        Canvas.SetTop(SelectionBorder, rect.Y);
    }

    private void PositionSelectionOverlayStack(Rect rect, double dipW, double dipH)
    {
        bool wasHidden = SelectionOverlayStack.Visibility != Visibility.Visible;
        SelectionOverlayStack.Visibility = Visibility.Visible;
        SelectionOverlayStack.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size stackSize = SelectionOverlayStack.DesiredSize;

        double x = Math.Clamp(rect.Right - stackSize.Width, 12, Math.Max(12, dipW - stackSize.Width - 12));
        double y = (rect.Bottom + 10 + stackSize.Height <= dipH)
            ? rect.Bottom + 10
            : Math.Max(12, rect.Top - stackSize.Height - 10);

        Canvas.SetLeft(SelectionOverlayStack, x);
        Canvas.SetTop(SelectionOverlayStack, y);

        if (wasHidden && !_isAutomatedInputLocked)
        {
            UiMotionHelper.AnimatePopIn(SelectionOverlayStack, fromY: 8.0);
        }
    }

    private void UpdateDimMask(Rect cutoutDip, double fullWidth, double fullHeight)
    {
        var fullGeo = new RectangleGeometry(new Rect(0, 0, fullWidth, fullHeight));
        if (cutoutDip.IsEmpty || cutoutDip.Width < 1 || cutoutDip.Height < 1)
        {
            fullGeo.Freeze();
            DimMaskPath.Data = fullGeo;
            return;
        }

        var cutoutGeo = new RectangleGeometry(cutoutDip);
        var combined = new CombinedGeometry(GeometryCombineMode.Exclude, fullGeo, cutoutGeo);
        combined.Freeze();
        DimMaskPath.Data = combined;
    }

    private static Rect NormalizeClampedRect(Point a, Point b, double maxW, double maxH)
    {
        double x1 = Math.Clamp(Math.Min(a.X, b.X), 0, maxW);
        double y1 = Math.Clamp(Math.Min(a.Y, b.Y), 0, maxH);
        double x2 = Math.Clamp(Math.Max(a.X, b.X), 0, maxW);
        double y2 = Math.Clamp(Math.Max(a.Y, b.Y), 0, maxH);
        return new Rect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }

    private void ModeRectBtn_Click(object sender, RoutedEventArgs e) => SetCaptureMode(SnipCaptureMode.Rectangle, notify: true);
    private void ModeFreeformBtn_Click(object sender, RoutedEventArgs e) => SetCaptureMode(SnipCaptureMode.Freeform, notify: true);
    private void ModeWindowBtn_Click(object sender, RoutedEventArgs e) => SetCaptureMode(SnipCaptureMode.Window, notify: true);
    private void ModeFullBtn_Click(object sender, RoutedEventArgs e) => SetCaptureMode(SnipCaptureMode.FullScreen, notify: true);
    private void ModeColorBtn_Click(object sender, RoutedEventArgs e) => SetCaptureMode(SnipCaptureMode.ColorPicker, notify: true);

    private void SelectTextBtn_Click(object sender, RoutedEventArgs e)
    {
        SetTextSelectionMode(!_isTextSelectionMode);
        if (_isTextSelectionMode)
        {
            SidePanel.SwitchTab(SidePanelTab.Text, triggerPostIfNeeded: false);
        }
    }

    private void TranslatePillBtn_Click(object sender, RoutedEventArgs e)
    {
        SidePanel.SwitchTab(SidePanelTab.Translate);
    }

    private void CopyBtn_Click(object sender, RoutedEventArgs e) => CopyCurrentAction();

    private void CopyCurrentAction()
    {
        if (!string.IsNullOrWhiteSpace(_selectedOcrText))
        {
            Clipboard.SetText(_selectedOcrText);
            CopyBtn.Content = "Copied ✓";
            return;
        }

        if (_snapshot is null || _currentSelectionPhysical.Width <= 0 || _currentSelectionPhysical.Height <= 0)
            return;

        if (ClipboardService.TryCopyCroppedImage(_snapshot.FrozenBitmap, _currentSelectionPhysical))
        {
            CopyBtn.Content = "Copied ✓";
        }
    }

    private async void ReSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _currentSelectionPhysical.Width <= 0 || _currentSelectionPhysical.Height <= 0)
            return;

        var sw = Stopwatch.StartNew();
        await RunSelectionPipelineAsync(_snapshot, _currentSelectionPhysical, sw);
    }

    private void CanvasChip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: SmartChipItem chip })
        {
            if (GeometryAndCropHelper.IsSafeExternalUrl(chip.ActionUrl))
            {
                _ = SidePanel.NavigateUrlInPanelAsync(chip.ActionUrl!);
            }
            else
            {
                string val = chip.CopyValue ?? chip.RawValue;
                if (!string.IsNullOrEmpty(val))
                {
                    Clipboard.SetText(val);
                    CopyBtn.Content = "Chip Copied ✓";
                }
            }
        }
    }

    public void RefreshThemeVisuals()
    {
        var pal = ThemeManager.CurrentPalette;
        ThemeLabelText.Text = pal.ShortLabel;
        FreeformGlowEffect.Color = pal.FreeformGlow;

        _ocrSelectedFill = FreezeBrush(pal.OcrSelectedFill);
        _ocrSelectedStroke = FreezeBrush(pal.OcrSelectedStroke);
        for (int i = 0; i < _wordRectVisuals.Count; i++)
        {
            bool sel = _selectedWordIndices.Contains(i);
            _wordRectVisuals[i].Fill = sel ? _ocrSelectedFill : OcrNormalFill;
            _wordRectVisuals[i].Stroke = sel ? _ocrSelectedStroke : OcrNormalStroke;
        }

        UpdateModeToolbarStyles();
    }

    private void ThemeCycleBtn_Click(object sender, RoutedEventArgs e)
    {
        ThemeCycleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloseOverlay_Click(object sender, RoutedEventArgs e)
    {
        DismissRequested?.Invoke(this, EventArgs.Empty);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
}
