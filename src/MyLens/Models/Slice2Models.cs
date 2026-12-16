using System.Windows;

namespace MyLens.Models;

public enum SnipCaptureMode
{
    Rectangle,
    Freeform,
    Window,
    FullScreen,
    ColorPicker
}

public sealed record OcrWordBox(
    string Text,
    Rect DipBoundsInMonitor,
    int LineIndex,
    int WordIndex);

public enum SmartChipKind
{
    Url,
    Email,
    QrUrl,
    QrWifi,
    QrText,
    BarcodeProduct
}

public sealed record SmartChipItem(
    SmartChipKind Kind,
    string Label,
    string RawValue,
    string? ActionUrl = null,
    string? CopyValue = null);

public sealed record OcrScanResult(
    string FullText,
    IReadOnlyList<OcrWordBox> Words,
    IReadOnlyList<SmartChipItem> DetectedChips,
    double OcrMs,
    string LanguageTag,
    IReadOnlyList<string> InstalledLanguages);
