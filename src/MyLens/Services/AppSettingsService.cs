using System.IO;
using System.Text.Json;
using MyLens.Models;

namespace MyLens.Services;

public static class AppSettingsService
{
    private sealed record SettingsModel(bool KeepLensWarm = false, AppTheme Theme = AppTheme.OliveBlack);

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MyLens",
        "settings.json");

    public static bool LoadKeepLensWarm(string? pathOverride = null) => LoadModel(pathOverride).KeepLensWarm;

    public static AppTheme LoadTheme(string? pathOverride = null)
    {
        var t = LoadModel(pathOverride).Theme;
        return Enum.IsDefined(t) ? t : AppTheme.OliveBlack;
    }

    public static void SaveKeepLensWarm(bool keepWarm, string? pathOverride = null)
    {
        var cur = LoadModel(pathOverride);
        SaveModel(cur with { KeepLensWarm = keepWarm }, pathOverride);
    }

    public static void SaveTheme(AppTheme theme, string? pathOverride = null)
    {
        var cur = LoadModel(pathOverride);
        SaveModel(cur with { Theme = theme }, pathOverride);
    }

    private static SettingsModel LoadModel(string? pathOverride)
    {
        try
        {
            string path = pathOverride ?? SettingsPath;
            if (!File.Exists(path)) return new SettingsModel();
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<SettingsModel>(json) ?? new SettingsModel();
        }
        catch
        {
            return new SettingsModel();
        }
    }

    private static void SaveModel(SettingsModel model, string? pathOverride)
    {
        try
        {
            string path = pathOverride ?? SettingsPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(model);
            File.WriteAllText(path, json);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not persist settings: {ex.Message}");
        }
    }
}
