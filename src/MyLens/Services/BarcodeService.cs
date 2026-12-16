using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLens.Models;
using ZXing;
using ZXing.Common;

namespace MyLens.Services;

public static partial class BarcodeService
{
    public static Task<IReadOnlyList<SmartChipItem>> ScanAsync(
        BitmapSource frozenSource,
        Int32Rect physicalCrop)
    {
        return Task.Run(() =>
        {
            var cropped = new CroppedBitmap(frozenSource, physicalCrop);
            BitmapSource bgraSource = cropped.Format == PixelFormats.Bgra32
                ? cropped
                : new FormatConvertedBitmap(cropped, PixelFormats.Bgra32, null, 0);

            int w = bgraSource.PixelWidth;
            int h = bgraSource.PixelHeight;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            bgraSource.CopyPixels(pixels, stride, 0);

            return ScanBgraPixels(pixels, w, h);
        });
    }

    public static IReadOnlyList<SmartChipItem> ScanBgraPixels(byte[] bgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return Array.Empty<SmartChipItem>();

        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true,
                TryInverted = true,
                PossibleFormats = new List<BarcodeFormat>
                {
                    BarcodeFormat.QR_CODE,
                    BarcodeFormat.DATA_MATRIX,
                    BarcodeFormat.AZTEC,
                    BarcodeFormat.PDF_417,
                    BarcodeFormat.EAN_13,
                    BarcodeFormat.EAN_8,
                    BarcodeFormat.UPC_A,
                    BarcodeFormat.UPC_E,
                    BarcodeFormat.CODE_128,
                    BarcodeFormat.CODE_39
                }
            }
        };

        var luminance = new RGBLuminanceSource(
            bgraPixels,
            width,
            height,
            RGBLuminanceSource.BitmapFormat.BGRA32);

        Result[]? results = reader.DecodeMultiple(luminance);
        if (results is null || results.Length == 0)
            return Array.Empty<SmartChipItem>();

        var chips = new List<SmartChipItem>(results.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in results)
        {
            if (string.IsNullOrWhiteSpace(r.Text)) continue;
            if (!seen.Add(r.Text)) continue;
            chips.Add(ParseDecodedBarcode(r.BarcodeFormat.ToString(), r.Text));
        }
        return chips;
    }

    public static SmartChipItem ParseDecodedBarcode(string formatName, string rawText)
    {
        string trimmed = rawText.Trim();

        if (GeometryAndCropHelper.IsSafeExternalUrl(trimmed))
        {
            Uri uri = new(trimmed);
            return new SmartChipItem(
                SmartChipKind.QrUrl,
                $"QR: {uri.Host}",
                trimmed,
                ActionUrl: trimmed,
                CopyValue: trimmed);
        }

        var wifiMatch = WifiQrRegex().Match(trimmed);
        if (wifiMatch.Success)
        {
            string ssid = wifiMatch.Groups["ssid"].Value;
            string pass = wifiMatch.Groups["pass"].Value;
            string label = string.IsNullOrEmpty(ssid) ? "Wi-Fi QR" : $"Wi-Fi: {ssid}";
            return new SmartChipItem(
                SmartChipKind.QrWifi,
                label,
                trimmed,
                ActionUrl: null,
                CopyValue: string.IsNullOrEmpty(pass) ? trimmed : pass);
        }

        if (formatName.Contains("EAN", StringComparison.OrdinalIgnoreCase) ||
            formatName.Contains("UPC", StringComparison.OrdinalIgnoreCase) ||
            formatName.Contains("CODE_", StringComparison.OrdinalIgnoreCase))
        {
            string searchUrl = $"https://www.google.com/search?q={Uri.EscapeDataString(trimmed)}";
            return new SmartChipItem(
                SmartChipKind.BarcodeProduct,
                $"{formatName}: {Truncate(trimmed, 24)}",
                trimmed,
                ActionUrl: searchUrl,
                CopyValue: trimmed);
        }

        return new SmartChipItem(
            SmartChipKind.QrText,
            $"QR: {Truncate(trimmed, 28)}",
            trimmed,
            ActionUrl: null,
            CopyValue: trimmed);
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    [GeneratedRegex(@"^WIFI:(?=.*S:(?<ssid>[^;]*))(?:(?=.*P:(?<pass>[^;]*)))?.*$", RegexOptions.IgnoreCase)]
    private static partial Regex WifiQrRegex();
}
