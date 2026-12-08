using System.Text.Json;

namespace Tapescript.Services;

public class Settings
{
    public ModelChoice Model { get; set; } = ModelChoice.Balanced;
    public string Language { get; set; } = "en";
    public string Vocabulary { get; set; } = "";
    public bool Timestamps { get; set; }

    public static Settings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new();
        }
        catch { /* fall back to defaults */ }
        return new();
    }

    public void Save()
    {
        try { File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this)); }
        catch { /* non-critical */ }
    }
}
