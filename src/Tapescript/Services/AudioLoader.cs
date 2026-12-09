using NAudio.Utils;
using NAudio.Wave;

namespace Tapescript.Services;

/// <summary>Decoded clip: a 16 kHz mono WAV for Whisper and the raw samples for speaker detection.</summary>
public sealed record AudioData(MemoryStream Wav, float[] Samples) : IDisposable
{
    public void Dispose() => Wav.Dispose();
}

/// <summary>
/// Decodes audio/video files using Windows Media Foundation (built into Windows),
/// so no ffmpeg is needed for mp3, m4a, mp4, wav, wma, aac, flac, mov.
/// </summary>
public static class AudioLoader
{
    public static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(30);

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

    public static AudioData Load(string path)
    {
        var format = new WaveFormat(16000, 16, 1);

        // 1. Decode + resample to raw 16-bit PCM
        byte[] pcm;
        using (var reader = new MediaFoundationReader(path))
        using (var resampler = new MediaFoundationResampler(reader, format) { ResamplerQuality = 60 })
        using (var raw = new MemoryStream())
        {
            var buffer = new byte[format.AverageBytesPerSecond];
            int read;
            while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0)
                raw.Write(buffer, 0, read);
            pcm = raw.ToArray();
        }

        // 2. Float samples (-1..1) for speaker detection
        var samples = new float[pcm.Length / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;

        // 3. WAV stream for Whisper
        var wav = new MemoryStream();
        using (var writer = new WaveFileWriter(new IgnoreDisposeStream(wav), format))
            writer.Write(pcm, 0, pcm.Length);
        wav.Position = 0;

        return new AudioData(wav, samples);
    }
}
