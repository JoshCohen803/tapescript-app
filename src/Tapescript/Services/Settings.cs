using System.Text.Json;

namespace Tapescript.Services;

/// <summary>Saved defaults (Settings page). Each clip starts from these.</summary>
public class Settings
{
    public ModelChoice Model { get; set; } = ModelChoice.Balanced;
    public string Language { get; set; } = "en";
    /// <summary>-1 = off, 0 = detect automatically, 2+ = exact count.</summary>
    public int Speakers { get; set; } = 0;
    public string Vocabulary { get; set; } = "";
    public bool Timestamps { get; set; }
    public bool RemoveFillers { get; set; }
    public bool CloseToTray { get; set; }
    public List<Correction> Corrections { get; set; } = [];
    /// <summary>Names offered when labelling speakers (regular hosts etc.).</summary>
    public List<string> RegularNames { get; set; } = [];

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
