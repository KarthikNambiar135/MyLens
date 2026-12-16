using System.IO;
using Microsoft.Win32;

namespace MyLens.Services;

public static class StartupService
{
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string AppValueName = "MyLens";

    public static string? ResolveCurrentExecutablePath()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            processPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(processPath);
        }
        return null;
    }

    public static string BuildRunCommand(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));

        return $"\"{Path.GetFullPath(executablePath.Trim().Trim('"'))}\"";
    }

    public static string? ExtractExecutablePathFromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote] : trimmed.Trim('"');
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeIdx > 0 ? trimmed[..(exeIdx + 4)] : trimmed;
    }

    public static bool IsStartWithWindowsEnabled(string? registrySubKeyOverride = null)
    {
        try
        {
            string subKeyPath = registrySubKeyOverride ?? DefaultRunKeyPath;
            using var key = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
            if (key?.GetValue(AppValueName) is not string rawCommand || string.IsNullOrWhiteSpace(rawCommand))
                return false;

            if (registrySubKeyOverride is not null)
                return true;

            string? exePath = ExtractExecutablePathFromCommand(rawCommand);
            return !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not read Windows startup registry status: {ex.Message}");
            return false;
        }
    }

    public static bool SetStartWithWindows(
        bool enabled,
        string? executablePathOverride = null,
        string? registrySubKeyOverride = null)
    {
        try
        {
            string subKeyPath = registrySubKeyOverride ?? DefaultRunKeyPath;
            if (enabled)
            {
                string? exePath = executablePathOverride ?? ResolveCurrentExecutablePath();
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    AppLogger.Warn("Cannot enable Start with Windows: current executable path could not be resolved.");
                    return false;
                }

                using var key = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true);
                if (key is null) return false;
                key.SetValue(AppValueName, BuildRunCommand(exePath), RegistryValueKind.String);
                AppLogger.Info($"Enabled Start with Windows -> {exePath}");
                return true;
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: true);
                key?.DeleteValue(AppValueName, throwOnMissingValue: false);
                AppLogger.Info("Disabled Start with Windows.");
                return true;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to update Start with Windows ({enabled})", ex);
            return false;
        }
    }

    /// <summary>
    /// If the user enabled Start with Windows on an earlier binary location and later installed/launched
    /// from the permanent install directory, keep the Startup entry pointing at the currently running exe.
    /// </summary>
    public static void SyncRegisteredPathIfEnabled(
        string? executablePathOverride = null,
        string? registrySubKeyOverride = null)
    {
        try
        {
            string subKeyPath = registrySubKeyOverride ?? DefaultRunKeyPath;
            using var readKey = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
            if (readKey?.GetValue(AppValueName) is not string rawCommand || string.IsNullOrWhiteSpace(rawCommand))
                return;

            string? registeredPath = ExtractExecutablePathFromCommand(rawCommand);
            string? currentExe = executablePathOverride ?? ResolveCurrentExecutablePath();
            if (string.IsNullOrWhiteSpace(currentExe)) return;

            if (!string.Equals(registeredPath, currentExe, StringComparison.OrdinalIgnoreCase))
            {
                SetStartWithWindows(true, currentExe, registrySubKeyOverride);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Startup path sync skipped: {ex.Message}");
        }
    }
}
