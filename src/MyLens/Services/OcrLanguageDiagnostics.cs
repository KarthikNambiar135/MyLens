namespace MyLens.Services;

public sealed record MissingOcrPackDiagnostic(
    string SuggestedPackName,
    string SuggestedLanguageTag,
    string Message);

public static class OcrLanguageDiagnostics
{
    /// <summary>
    /// Detects whether text (e.g. from Lens snippet/title or OCR probe) belongs to a script
    /// whose Windows OCR pack is missing from availableLanguages, returning a user-friendly
    /// installation hint + Lens 文A fallback notice.
    /// </summary>
    public static MissingOcrPackDiagnostic? DiagnoseMissingPack(
        string? observedText,
        IReadOnlyCollection<string> installedLanguageTags)
    {
        if (string.IsNullOrWhiteSpace(observedText)) return null;

        var installed = new HashSet<string>(installedLanguageTags, StringComparer.OrdinalIgnoreCase);

        bool hasKana = false;
        bool hasHangul = false;
        bool hasCjk = false;
        (string Pack, string Tag, string[] Prefixes)? firstSpecificScript = null;

        foreach (char ch in observedText)
        {
            if (ch is >= '\u3040' and <= '\u30FF') hasKana = true;
            else if (ch is >= '\uAC00' and <= '\uD7AF') hasHangul = true;
            else if (ch is >= '\u4E00' and <= '\u9FFF') hasCjk = true;
            else if (firstSpecificScript is null)
            {
                if (ch is >= '\u0900' and <= '\u097F')
                    firstSpecificScript = ("Hindi", "hi-IN", new[] { "hi", "mr" });
                else if (ch is >= '\u0B80' and <= '\u0BFF')
                    firstSpecificScript = ("Tamil", "ta-IN", new[] { "ta" });
                else if (ch is >= '\u0C00' and <= '\u0C7F')
                    firstSpecificScript = ("Telugu", "te-IN", new[] { "te" });
                else if (ch is >= '\u0600' and <= '\u06FF')
                    firstSpecificScript = ("Arabic", "ar-SA", new[] { "ar", "fa", "ur" });
                else if (ch is >= '\u0400' and <= '\u04FF')
                    firstSpecificScript = ("Russian", "ru-RU", new[] { "ru", "uk" });
                else if (ch is >= '\u0E00' and <= '\u0E7F')
                    firstSpecificScript = ("Thai", "th-TH", new[] { "th" });
            }
        }

        // Kana uniquely disambiguates Japanese from generic CJK Kanji/Hanzi.
        if (hasKana)
        {
            return HasPrefix(installed, "ja")
                ? null
                : Build("Japanese", "ja-JP", installedLanguageTags);
        }

        if (hasHangul)
        {
            return HasPrefix(installed, "ko")
                ? null
                : Build("Korean", "ko-KR", installedLanguageTags);
        }

        if (hasCjk)
        {
            return (HasPrefix(installed, "zh") || HasPrefix(installed, "ja"))
                ? null
                : Build("Chinese (Simplified)", "zh-Hans-CN", installedLanguageTags);
        }

        if (firstSpecificScript is { } s && !s.Prefixes.Any(p => HasPrefix(installed, p)))
        {
            return Build(s.Pack, s.Tag, installedLanguageTags);
        }

        return null;
    }

    public static string FormatInstalledPacksSummary(IReadOnlyCollection<string> installedLanguageTags)
    {
        return installedLanguageTags.Count == 0
            ? "none"
            : string.Join(", ", installedLanguageTags);
    }

    private static bool HasPrefix(HashSet<string> installed, string prefix)
    {
        foreach (string tag in installed)
        {
            if (tag.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static MissingOcrPackDiagnostic Build(
        string name,
        string tag,
        IReadOnlyCollection<string> installed)
    {
        string packs = FormatInstalledPacksSummary(installed);
        return new MissingOcrPackDiagnostic(
            name,
            tag,
            $"Windows OCR pack for {name} ({tag}) is not installed (installed: {packs}). " +
            $"Install it under Windows Settings → Time & language → Language & region, or use Lens's 文A Translate chip.");
    }
}
