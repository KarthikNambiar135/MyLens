using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLens.Models;
using MyLens.Services;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace MyLens.Tests;

public class Slice2Tests
{
    [Fact]
    public void TranslateUrlBuilder_CapsEncodedTextAt3000Chars()
    {
        // Mix spaces and multi-byte characters that expand 3x-12x when percent-encoded
        string longText = string.Join(" ", Enumerable.Repeat("Café résumé naïve 東京", 120));
        var (url, truncated) = TranslateUrlBuilder.BuildTranslateUrl(longText, "en");

        Assert.True(truncated);
        Assert.StartsWith("https://translate.google.com/?sl=auto&tl=en&text=", url);

        string textParam = url.Split("&text=")[1].Split("&op=")[0];
        Assert.InRange(textParam.Length, 1, TranslateUrlBuilder.MaxEncodedTextLength);
    }

    [Fact]
    public void TranslateUrlBuilder_PreservesShortTextWithoutTruncation()
    {
        var (url, truncated) = TranslateUrlBuilder.BuildTranslateUrl("Bonjour le monde", "en");
        Assert.False(truncated);
        Assert.Contains("text=Bonjour%20le%20monde", url);
    }

    [Fact]
    public void OcrSelectionHelper_SelectsContiguousReadingOrderAcrossLines()
    {
        var words = new List<OcrWordBox>
        {
            new("Hello", new Rect(10, 10, 40, 18), 0, 0),
            new("World", new Rect(55, 10, 45, 18), 0, 1),
            new("Second", new Rect(10, 35, 50, 18), 1, 0),
            new("Line", new Rect(65, 35, 35, 18), 1, 1)
        };

        int hitEnd = OcrSelectionHelper.HitTestWordIndex(words, new Point(60, 42));
        int hitStart = OcrSelectionHelper.HitTestWordIndex(words, new Point(65, 18));

        Assert.Equal(2, hitEnd);
        Assert.Equal(1, hitStart);

        // Reverse drag from "Second" back to "World"
        var indices = OcrSelectionHelper.ComputeSelectedWordIndices(words, hitEnd, hitStart);
        Assert.Equal(new[] { 1, 2 }, indices);

        string text = OcrSelectionHelper.BuildSelectedText(words, indices);
        Assert.Equal($"World{Environment.NewLine}Second", text);
    }

    [Fact]
    public void BarcodeService_ParseDecodedBarcode_ClassifiesUrlWifiAndEan()
    {
        var urlChip = BarcodeService.ParseDecodedBarcode("QR_CODE", "https://example.org/item?id=5");
        Assert.Equal(SmartChipKind.QrUrl, urlChip.Kind);
        Assert.Equal("https://example.org/item?id=5", urlChip.ActionUrl);

        var wifiChip = BarcodeService.ParseDecodedBarcode("QR_CODE", "WIFI:S:Office5G;T:WPA;P:pass1234;;");
        Assert.Equal(SmartChipKind.QrWifi, wifiChip.Kind);
        Assert.Equal("Wi-Fi: Office5G", wifiChip.Label);
        Assert.Equal("pass1234", wifiChip.CopyValue);

        var eanChip = BarcodeService.ParseDecodedBarcode("EAN_13", "8901030865411");
        Assert.Equal(SmartChipKind.BarcodeProduct, eanChip.Kind);
        Assert.Contains("8901030865411", eanChip.ActionUrl);
    }

    [Fact]
    public void BarcodeService_ScanBgraPixels_DecodesRealQrCode()
    {
        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new QrCodeEncodingOptions { Width = 240, Height = 240, Margin = 4 }
        };
        var pixelData = writer.Write("https://lens.google.com/test-qr");

        // ZXing PixelData is BGRA32 (4 bytes/px)
        var chips = BarcodeService.ScanBgraPixels(pixelData.Pixels, pixelData.Width, pixelData.Height);
        Assert.Single(chips);
        Assert.Equal(SmartChipKind.QrUrl, chips[0].Kind);
        Assert.Equal("https://lens.google.com/test-qr", chips[0].RawValue);
    }

    [Fact]
    public async Task OcrService_RecognizeAsync_ExtractsWordsAndUrlChip()
    {
        const int w = 640;
        const int h = 160;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            var tf = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText("MyLens test https://example.org", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, tf, 32, Brushes.Black, 1.0);
            dc.DrawText(ft, new Point(24, 52));
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();

        if (OcrService.GetInstalledLanguageTags().Count == 0)
        {
            // Headless CI server images without Windows OCR packs cannot execute WinRT OCR natively.
            return;
        }

        var result = await OcrService.RecognizeAsync(rtb, new Int32Rect(0, 0, w, h), 1.0, 1.0);
        Assert.True(result.Words.Count >= 2);
        Assert.Contains("MyLens", result.FullText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(result.DetectedChips, c => c.Kind == SmartChipKind.Url && c.ActionUrl!.Contains("example.org"));
    }
}
