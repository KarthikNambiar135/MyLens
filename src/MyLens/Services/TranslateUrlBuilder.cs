using System.Globalization;

namespace MyLens.Services;

public static class TranslateUrlBuilder
{
    public const int MaxEncodedTextLength = 3000;

    public static string ResolveTargetLanguage(CultureInfo? uiCulture = null)
    {
        var c = uiCulture ?? CultureInfo.CurrentUICulture;
        string two = c.TwoLetterISOLanguageName;
        if (!string.IsNullOrWhiteSpace(two) && two != "iv")
            return two;
        return "en";
    }

    public static (string Url, bool WasTruncated) BuildTranslateUrl(
        string? rawText,
        string? targetLang = null)
    {
        string tl = string.IsNullOrWhiteSpace(targetLang)
            ? ResolveTargetLanguage()
            : targetLang.Trim();

        string cleaned = (rawText ?? string.Empty).Trim();
        if (cleaned.Length == 0)
        {
            return ($"https://translate.google.com/?sl=auto&tl={Uri.EscapeDataString(tl)}&op=translate", false);
        }

        string encoded = Uri.EscapeDataString(cleaned);
        bool truncated = false;

        if (encoded.Length > MaxEncodedTextLength)
        {
            truncated = true;
            // Binary search longest prefix whose percent-encoded length <= MaxEncodedTextLength
            int lo = 1;
            int hi = Math.Min(cleaned.Length, MaxEncodedTextLength);
            int bestLen = 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                int encLen = Uri.EscapeDataString(cleaned[..mid]).Length;
                if (encLen <= MaxEncodedTextLength)
                {
                    bestLen = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            // Avoid splitting a UTF-16 surrogate pair
            if (bestLen > 0 && bestLen < cleaned.Length && char.IsHighSurrogate(cleaned[bestLen - 1]))
            {
                bestLen--;
            }

            // Prefer trimming back to nearest whitespace if reasonably close
            int lastSpace = cleaned.LastIndexOfAny(new[] { ' ', '\n', '\t' }, Math.Max(0, bestLen - 1));
            if (lastSpace > bestLen / 2)
            {
                bestLen = lastSpace;
            }

            string prefix = cleaned[..Math.Max(1, bestLen)].TrimEnd();
            encoded = Uri.EscapeDataString(prefix);
        }

        string url = $"https://translate.google.com/?sl=auto&tl={Uri.EscapeDataString(tl)}&text={encoded}&op=translate";
        return (url, truncated);
    }
}
