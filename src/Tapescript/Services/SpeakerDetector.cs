using SherpaOnnx;

namespace Tapescript.Services;

public record SpeakerTurn(double Start, double End, int Speaker);

/// <summary>
/// Works out who spoke when (speaker diarization) using sherpa-onnx:
/// pyannote segmentation + WeSpeaker voice embeddings, all on the CPU.
/// The models ship inside the app (DiarizationModels folder).
/// </summary>
public static class SpeakerDetector
{
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "DiarizationModels");
    private static string SegmentationModel => Path.Combine(Dir, "sherpa-onnx-pyannote-segmentation-3-0", "model.onnx");
    private static string EmbeddingModel => Path.Combine(Dir, "wespeaker_en_voxceleb_resnet34_LM.onnx");

    public static bool IsAvailable => File.Exists(SegmentationModel) && File.Exists(EmbeddingModel);

    /// <param name="speakerCount">Exact number of speakers, or 0 to detect automatically.</param>
    public static List<SpeakerTurn> Run(float[] samples, int speakerCount, IProgress<int> progress, CancellationToken ct)
    {
        int threads = Math.Max(1, Environment.ProcessorCount);

        var config = new OfflineSpeakerDiarizationConfig();
        config.Segmentation.Pyannote.Model = SegmentationModel;
        config.Segmentation.NumThreads = threads;
        config.Embedding.Model = EmbeddingModel;
        config.Embedding.NumThreads = threads;
        if (speakerCount > 0)
            config.Clustering.NumClusters = speakerCount;
        else
            config.Clustering.Threshold = 0.8f; // higher = fewer, more distinct speakers

        using var diarizer = new OfflineSpeakerDiarization(config);

        OfflineSpeakerDiarizationProgressCallback callback = (done, total, _) =>
        {
            if (total > 0) progress.Report(done * 100 / total);
            return 0;
        };
        var segments = diarizer.ProcessWithCallback(samples, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        ct.ThrowIfCancellationRequested();

        var raw = segments.Select(s => new SpeakerTurn(s.Start, s.End, s.Speaker)).OrderBy(t => t.Start).ToList();
        if (speakerCount <= 0) raw = MergeMinorSpeakers(raw);
        return Renumber(raw);
    }

    /// <summary>
    /// Auto-detect tends to invent extra "speakers" from short noises or a change in tone.
    /// Keep only voices with a real share of the talking (at most 6) and give the rest's
    /// turns to whichever main voice is nearest in time.
    /// </summary>
    private static List<SpeakerTurn> MergeMinorSpeakers(List<SpeakerTurn> turns)
    {
        if (turns.Count == 0) return turns;
        var talk = turns.GroupBy(t => t.Speaker).ToDictionary(g => g.Key, g => g.Sum(t => t.End - t.Start));
        double total = talk.Values.Sum();

        var main = talk.Where(kv => kv.Value >= Math.Max(15, total * 0.08))
                       .OrderByDescending(kv => kv.Value).Take(6).Select(kv => kv.Key).ToHashSet();
        if (main.Count == 0) main.Add(talk.OrderByDescending(kv => kv.Value).First().Key);

        var mainTurns = turns.Where(t => main.Contains(t.Speaker)).ToList();
        return turns.Select(t =>
        {
            if (main.Contains(t.Speaker)) return t;
            double mid = (t.Start + t.End) / 2;
            var nearest = mainTurns.OrderBy(m => mid < m.Start ? m.Start - mid : mid > m.End ? mid - m.End : 0).First();
            return t with { Speaker = nearest.Speaker };
        }).ToList();
    }

    /// <summary>Number speakers in order of first appearance: Speaker 1 talks first.</summary>
    private static List<SpeakerTurn> Renumber(List<SpeakerTurn> turns)
    {
        var ids = new Dictionary<int, int>();
        return turns.Select(t =>
        {
            if (!ids.TryGetValue(t.Speaker, out var id))
                ids[t.Speaker] = id = ids.Count + 1;
            return t with { Speaker = id };
        }).ToList();
    }

    /// <summary>Which speaker talks most during this span (0 if unknown).</summary>
    public static int SpeakerAt(IReadOnlyList<SpeakerTurn> turns, TimeSpan start, TimeSpan end)
    {
        if (turns.Count == 0) return 0;
        double a = start.TotalSeconds, b = end.TotalSeconds, mid = (a + b) / 2;

        var best = turns
            .GroupBy(t => t.Speaker)
            .Select(g => (Speaker: g.Key, Overlap: g.Sum(t => Math.Max(0, Math.Min(b, t.End) - Math.Max(a, t.Start)))))
            .OrderByDescending(x => x.Overlap)
            .First();
        if (best.Overlap > 0) return best.Speaker;

        // No overlap (e.g. Whisper timing drift): use the nearest turn.
        return turns.OrderBy(t => Math.Min(Math.Abs(t.Start - mid), Math.Abs(t.End - mid))).First().Speaker;
    }
}
