namespace Tapescript.Services;

public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TapescriptData");

    public static string Models => Ensure(Path.Combine(Root, "models"));
    public static string History => Ensure(Path.Combine(Root, "history"));
    public static string SettingsFile => Path.Combine(Ensure(Root), "settings.json");

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
