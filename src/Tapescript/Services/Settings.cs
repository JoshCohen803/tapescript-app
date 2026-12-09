using System.Text.Json;

namespace Tapescript.Services;

/// <summary>Saved defaults (Settings page). Each clip starts from these.</summary>
public class Settings
{
    public ModelChoice Model { get; set; } = ModelChoice.Balanced;
    public string Language { get; set; } = "en";
    /// <summary>-1 = off, 0 = detect automatically, 2+ = exact count.</summary>
    public int Speakers { get; set; } = -1;
    /// <summary>Settings format version, for one-time migrations.</summary>
    public int Version { get; set; } = 2;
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
            {
                var json = File.ReadAllText(AppPaths.SettingsFile);
                var s = JsonSerializer.Deserialize<Settings>(json) ?? new();
                if (!json.Contains("\"Version\""))
                {
                    s.Speakers = -1; // 0.3.0 and earlier defaulted to auto-detect; now off unless chosen
                    s.Version = 2;
                    s.Save();
                }
                return s;
            }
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
