using System.Text.Json;

namespace VeronicaUnlocker;

internal static class AppSettings
{
    private sealed class SettingsData
    {
        public string Theme { get; set; } = "System";
    }

    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniActivator");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "settings.json");

    internal static AppThemePreference Theme { get; private set; } = AppThemePreference.System;

    internal static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            SettingsData? data = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(FilePath));
            if (data == null) return;
            Theme = Enum.TryParse(data.Theme, true, out AppThemePreference parsed) ? parsed : AppThemePreference.System;
        }
        catch
        {
            Theme = AppThemePreference.System;
        }
    }

    internal static void SaveTheme(AppThemePreference preference)
    {
        Theme = preference;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(new SettingsData { Theme = preference.ToString() },
                    new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Preferences are optional; the current session still uses the selected theme.
        }
    }
}
