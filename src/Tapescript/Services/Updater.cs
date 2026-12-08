using Velopack;
using Velopack.Sources;

namespace Tapescript.Services;

/// <summary>Checks GitHub Releases for new versions and installs them.</summary>
public class Updater
{
    public const string RepoUrl = "https://github.com/JoshCohen803/tapescript-app";

    private readonly UpdateManager _manager = new(new GithubSource(RepoUrl, null, false));
    private UpdateInfo? _pending;

    /// <summary>False when running from Visual Studio / not installed via Setup.exe.</summary>
    public bool IsInstalled => _manager.IsInstalled;

    public string CurrentVersion =>
        _manager.IsInstalled ? _manager.CurrentVersion?.ToString() ?? "?" : "dev build";

    /// <summary>Returns the new version string, or null if up to date.</summary>
    public async Task<string?> CheckAsync()
    {
        if (!IsInstalled) return null;
        _pending = await _manager.CheckForUpdatesAsync();
        return _pending?.TargetFullRelease.Version.ToString();
    }

    public async Task DownloadAndRestartAsync(Action<int> progress)
    {
        if (_pending is null) return;
        await _manager.DownloadUpdatesAsync(_pending, progress);
        _manager.ApplyUpdatesAndRestart(_pending);
    }
}
