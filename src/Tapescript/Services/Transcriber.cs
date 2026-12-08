using Whisper.net;

namespace Tapescript.Services;

/// <param name="Speaker">1-based speaker number, or 0 when speakers aren't labelled.</param>
public record Segment(TimeSpan Start, TimeSpan End, string Text, int Speaker = 0);

public static class Transcriber
{
    public static async Task RunAsync(
        string modelPath, Stream wav, string language, string? vocabulary,
        IProgress<int> progress, IProgress<Segment> onSegment, CancellationToken ct)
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

        await foreach (var r in processor.ProcessAsync(wav, ct))
        {
            var text = r.Text.Trim();
            if (text.Length > 0)
                onSegment.Report(new Segment(r.Start, r.End, text)); // stream each line to the UI
        }
    }
}
