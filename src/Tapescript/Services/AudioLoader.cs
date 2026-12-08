using NAudio.Utils;
using NAudio.Wave;

namespace Tapescript.Services;

/// <summary>
/// Decodes audio/video files using Windows Media Foundation (built into Windows),
/// so no ffmpeg is needed for mp3, m4a, mp4, wav, wma, aac, flac, mov.
/// </summary>
public static class AudioLoader
{
    public static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(5);

    public static readonly string[] Extensions =
        [".mp3", ".m4a", ".mp4", ".wav", ".wma", ".aac", ".flac", ".mov", ".m4v"];

    public static string FileDialogFilter =>
        "Audio/video files|" + string.Join(";", Extensions.Select(e => "*" + e)) + "|All files|*.*";

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static TimeSpan GetDuration(string path)
    {
        using var reader = new MediaFoundationReader(path);
        return reader.TotalTime;
    }

    /// <summary>Converts any supported file to 16 kHz, 16-bit mono WAV (what Whisper expects).</summary>
    public static MemoryStream LoadForWhisper(string path)
    {
        using var reader = new MediaFoundationReader(path);
        var target = new WaveFormat(16000, 16, 1);
        using var resampler = new MediaFoundationResampler(reader, target) { ResamplerQuality = 60 };

        var output = new MemoryStream();
        using (var writer = new WaveFileWriter(new IgnoreDisposeStream(output), target))
        {
            var buffer = new byte[target.AverageBytesPerSecond];
            int read;
            while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0)
                writer.Write(buffer, 0, read);
        }
        output.Position = 0;
        return output;
    }
}
