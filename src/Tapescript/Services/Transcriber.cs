using Whisper.net;

namespace Tapescript.Services;

public record Segment(TimeSpan Start, TimeSpan End, string Text);

public static class Transcriber
{
    public static async Task<List<Segment>> RunAsync(
        string modelPath, Stream wav, string language, string? vocabulary,
        IProgress<int> progress, CancellationToken ct)
    {
        using var factory = WhisperFactory.FromPath(modelPath);

        var builder = factory.CreateBuilder()
            .WithLanguage(language)
            .WithThreads(Math.Max(1, Environment.ProcessorCount))
            .WithProgressHandler(p => progress.Report(p));

        // Names/words help Whisper spell things like player names correctly.
        if (!string.IsNullOrWhiteSpace(vocabulary))
            builder = builder.WithPrompt(vocabulary.Trim());

        using var processor = builder.Build();

        var segments = new List<Segment>();
        await foreach (var r in processor.ProcessAsync(wav, ct))
        {
            var text = r.Text.Trim();
            if (text.Length > 0)
                segments.Add(new Segment(r.Start, r.End, text));
        }
        return segments;
    }
}
