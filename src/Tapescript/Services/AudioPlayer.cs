using NAudio.Wave;

namespace Tapescript.Services;

/// <summary>Plays the original clip from any point (click-to-play on a line).</summary>
public sealed class AudioPlayer : IDisposable
{
    private WaveOutEvent? _output;
    private MediaFoundationReader? _reader;
    private string? _path;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;
    public TimeSpan Position => _reader?.CurrentTime ?? TimeSpan.Zero;
    public TimeSpan Length => _reader?.TotalTime ?? TimeSpan.Zero;

    /// <summary>Stop automatically here (used for "play this line").</summary>
    public TimeSpan? StopAt { get; set; }

    public static bool CanPlay(string? path) => !string.IsNullOrEmpty(path) && File.Exists(path);

    public void PlayFrom(string path, TimeSpan start, TimeSpan? stopAt = null)
    {
        if (_path != path || _reader is null || _output is null) Open(path);
        _output!.Stop();
        _reader!.CurrentTime = start < TimeSpan.Zero ? TimeSpan.Zero : start;
        StopAt = stopAt;
        _output.Play();
    }

    public void TogglePause()
    {
        if (_output is null) return;
        if (_output.PlaybackState == PlaybackState.Playing) _output.Pause();
        else { StopAt = null; _output.Play(); }
    }

    public void Pause() => _output?.Pause();

    public void Stop()
    {
        _output?.Stop();
        StopAt = null;
    }

    private void Open(string path)
    {
        Close();
        _reader = new MediaFoundationReader(path);
        _output = new WaveOutEvent { DesiredLatency = 150 };
        _output.Init(_reader);
        _path = path;
    }

    public void Close()
    {
        _output?.Stop();
        _output?.Dispose();
        _reader?.Dispose();
        _output = null;
        _reader = null;
        _path = null;
    }

    public void Dispose() => Close();
}
