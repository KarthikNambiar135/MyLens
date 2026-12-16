using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLens.Models;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace MyLens.Services;

public static partial class OcrService
{
    public static IReadOnlyList<string> GetInstalledLanguageTags()
    {
        return OcrEngine.AvailableRecognizerLanguages
            .Select(l => l.LanguageTag)
            .ToArray();
    }

    public static Task<OcrScanResult> RecognizeAsync(
        BitmapSource frozenSource,
        Int32Rect physicalCrop,
        double dpiScaleX,
        double dpiScaleY)
    {
        return Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            IReadOnlyList<string> installed = GetInstalledLanguageTags();

            var cropped = new CroppedBitmap(frozenSource, physicalCrop);
            BitmapSource bgraSource = cropped.Format == PixelFormats.Bgra32
                ? cropped
                : new FormatConvertedBitmap(cropped, PixelFormats.Bgra32, null, 0);

            int w = bgraSource.PixelWidth;
            int h = bgraSource.PixelHeight;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            bgraSource.CopyPixels(pixels, stride, 0);

            OcrEngine? engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine is null)
            {
                var firstLang = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                if (firstLang is not null)
                    engine = OcrEngine.TryCreateFromLanguage(firstLang);
            }

            if (engine is null)
            {
                sw.Stop();
                return new OcrScanResult(
                    string.Empty,
                    Array.Empty<OcrWordBox>(),
                    Array.Empty<SmartChipItem>(),
                    sw.Elapsed.TotalMilliseconds,
                    "none",
                    installed);
            }

            using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                pixels.AsBuffer(),
                BitmapPixelFormat.Bgra8,
                w,
                h,
                BitmapAlphaMode.Premultiplied);

            OcrResult ocrResult = await engine.RecognizeAsync(softwareBitmap).AsTask().ConfigureAwait(false);

            var words = new List<OcrWordBox>();
            int lineIdx = 0;
            foreach (var line in ocrResult.Lines)
            {
                int wordIdx = 0;
                foreach (var word in line.Words)
                {
                    var r = word.BoundingRect;
                    var dipRect = new Rect(
                        (physicalCrop.X + r.X) / dpiScaleX,
                        (physicalCrop.Y + r.Y) / dpiScaleY,
                        Math.Max(2, r.Width / dpiScaleX),
                        Math.Max(2, r.Height / dpiScaleY));

                    words.Add(new OcrWordBox(word.Text, dipRect, lineIdx, wordIdx));
                    wordIdx++;
                }
                lineIdx++;
            }

            string fullText = string.Join(
                Environment.NewLine,
                ocrResult.Lines.Select(l => l.Text));

            var textChips = ExtractTextChips(fullText);
            sw.Stop();
            AppLogger.Timing(
                "winrt-ocr",
                sw.Elapsed.TotalMilliseconds,
                $"words={words.Count}, lang={engine.RecognizerLanguage.LanguageTag}, installed=[{string.Join(",", installed)}]");

            return new OcrScanResult(
                fullText,
                words,
                textChips,
                sw.Elapsed.TotalMilliseconds,
                engine.RecognizerLanguage.LanguageTag,
                installed);
        });
    }

    public static IReadOnlyList<SmartChipItem> ExtractTextChips(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<SmartChipItem>();

        var chips = new List<SmartChipItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in UrlRegex().Matches(text))
        {
            string raw = m.Value.TrimEnd('.', ',', ';', ')', ']', '"', '\'');
            string normalized = raw.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? raw
                : "https://" + raw;

            if (GeometryAndCropHelper.IsSafeExternalUrl(normalized) && seen.Add(normalized))
            {
                var uri = new Uri(normalized);
                chips.Add(new SmartChipItem(
                    SmartChipKind.Url,
                    $"Open {uri.Host}",
                    normalized,
                    ActionUrl: normalized,
                    CopyValue: normalized));
            }
        }

        foreach (Match m in EmailRegex().Matches(text))
        {
            string email = m.Value;
            if (seen.Add(email))
            {
                chips.Add(new SmartChipItem(
                    SmartChipKind.Email,
                    email,
                    email,
                    ActionUrl: null,
                    CopyValue: email));
            }
        }

        return chips;
    }

    [GeneratedRegex(@"(?:https?://|www\.)[^\s<>""']+[^\s<>""'.,;!?)]", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();
}
