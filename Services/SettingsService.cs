using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using AiUsageMonitor.Models;

namespace AiUsageMonitor.Services;

public sealed class SettingsService
{
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "AiUsageMonitor";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;

    public AppSettings Current { get; private set; }
    public event Action<AppSettings>? SettingsChanged;

    public SettingsService()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(appData, "AiUsageMonitor");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        Current = Load();
        Loc.LanguageSetting = Current.Language;
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    loaded.RefreshIntervalMinutes = Math.Clamp(loaded.RefreshIntervalMinutes, 1, 60);
                    loaded.TaskbarOffsetX = Math.Clamp(loaded.TaskbarOffsetX, -600, 200);
                    loaded.Language = loaded.Language is "ja" or "en" or "auto" ? loaded.Language : "auto";
                    loaded.LaunchAtStartup = IsStartupEnabled();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fallback to defaults if file is corrupt
        }

        return new AppSettings
        {
            LaunchAtStartup = IsStartupEnabled()
        };
    }

    public void Save()
    {
        try
        {
            Current.RefreshIntervalMinutes = Math.Clamp(Current.RefreshIntervalMinutes, 1, 60);
            Current.TaskbarOffsetX = Math.Clamp(Current.TaskbarOffsetX, -600, 200);
            Current.Language = Current.Language is "ja" or "en" or "auto" ? Current.Language : "auto";
            Loc.LanguageSetting = Current.Language;
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(_settingsPath, json);
            SetStartupEnabled(Current.LaunchAtStartup);
        }
        catch
        {
            // Ignore write errors
        }

        SettingsChanged?.Invoke(Current);
    }

    private static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: false);
            var value = key?.GetValue(StartupValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    private static void SetStartupEnabled(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: true);
            if (key == null) return;

            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(StartupValueName, $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission issues
        }
    }
}
