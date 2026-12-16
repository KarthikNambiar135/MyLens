using System.Globalization;
using System.IO;
using System.Text;

namespace MyLens.Services;

public enum LensGateKind
{
    None,
    Consent,
    CaptchaOrUnusualTraffic
}

public enum NavigationFailureKind
{
    None,
    SupersededRedirect,
    NetworkError
}

public static class LensRequestBuilder
{
    public const string AndroidChromeUserAgent =
        "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";

    public const string DesktopChromeUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public static string ResolveGoogleHlTag(CultureInfo? uiCulture = null)
    {
        var culture = uiCulture ?? CultureInfo.CurrentUICulture;
        if (!string.IsNullOrWhiteSpace(culture.Name))
            return culture.Name;
        if (!string.IsNullOrWhiteSpace(culture.TwoLetterISOLanguageName) &&
            culture.TwoLetterISOLanguageName != "iv")
            return culture.TwoLetterISOLanguageName;
        return "en";
    }

    public static string BuildUploadUrl(long unixTimestampMs, string hl, int viewportWidth, int viewportHeight)
    {
        string safeHl = string.IsNullOrWhiteSpace(hl) ? "en" : hl.Trim();
        int vpw = Math.Max(360, viewportWidth);
        int vph = Math.Max(640, viewportHeight);
        return $"https://lens.google.com/v3/upload?ep=gsbubb&st={unixTimestampMs}&authuser=0&hl={Uri.EscapeDataString(safeHl)}&vpw={vpw}&vph={vph}";
    }

    public static (MemoryStream Stream, string Headers) BuildMultipartPostRequest(
        byte[] imageBytes,
        int width,
        int height,
        string contentType = "image/jpeg",
        string fileName = "snip.jpg")
    {
        string boundary = "----MyLensBoundary" + Guid.NewGuid().ToString("N");
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var stream = new MemoryStream();

        using (var writer = new StreamWriter(stream, utf8NoBom, 1024, leaveOpen: true))
        {
            writer.Write($"--{boundary}\r\n");
            writer.Write($"Content-Disposition: form-data; name=\"encoded_image\"; filename=\"{fileName}\"\r\n");
            writer.Write($"Content-Type: {contentType}\r\n\r\n");
            writer.Flush();

            stream.Write(imageBytes, 0, imageBytes.Length);

            writer.Write("\r\n");
            writer.Write($"--{boundary}\r\n");
            writer.Write("Content-Disposition: form-data; name=\"processed_image_dimensions\"\r\n\r\n");
            writer.Write($"{width},{height}\r\n");
            writer.Write($"--{boundary}--\r\n");
            writer.Flush();
        }

        stream.Position = 0;
        string headers =
            $"Content-Type: multipart/form-data; boundary={boundary}\r\n" +
            "Origin: https://www.google.com\r\n" +
            "Referer: https://www.google.com/\r\n";

        return (stream, headers);
    }

    public static LensGateKind DetectGateKind(string? url, string? title = null, string? textSnippet = null)
    {
        string u = url ?? string.Empty;
        string t = title ?? string.Empty;
        string s = textSnippet ?? string.Empty;

        if (u.Contains("consent.google.com", StringComparison.OrdinalIgnoreCase))
            return LensGateKind.Consent;

        if (u.Contains("/sorry", StringComparison.OrdinalIgnoreCase) ||
            u.Contains("google.com/sorry", StringComparison.OrdinalIgnoreCase))
            return LensGateKind.CaptchaOrUnusualTraffic;

        if (t.Contains("unusual traffic", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("unusual traffic from your computer network", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("Our systems have detected unusual traffic", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("I'm not a robot", StringComparison.OrdinalIgnoreCase))
        {
            return LensGateKind.CaptchaOrUnusualTraffic;
        }

        return LensGateKind.None;
    }

    public static bool IsUploadOrSearchUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return url.Contains("lens.google.com/v3/upload", StringComparison.OrdinalIgnoreCase) ||
               url.Contains("google.com/search", StringComparison.OrdinalIgnoreCase);
    }

    public static NavigationFailureKind ClassifyNavigationFailure(
        string? currentUrl,
        bool isSuccess,
        bool isSupersededStatus)
    {
        if (isSuccess) return NavigationFailureKind.None;

        string u = currentUrl ?? string.Empty;
        if (u.Contains("google.com/search", StringComparison.OrdinalIgnoreCase) && isSupersededStatus)
        {
            return NavigationFailureKind.SupersededRedirect;
        }

        return NavigationFailureKind.NetworkError;
    }
}
