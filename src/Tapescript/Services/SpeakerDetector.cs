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
            config.Clustering.Threshold = 0.5f; // lower = more speakers

        using var diarizer = new OfflineSpeakerDiarization(config);

        OfflineSpeakerDiarizationProgressCallback callback = (done, total, _) =>
        {
            if (total > 0) progress.Report(done * 100 / total);
            return 0;
        };
        var segments = diarizer.ProcessWithCallback(samples, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        ct.ThrowIfCancellationRequested();

        // Number speakers in order of first appearance: Speaker 1 talks first.
        var ids = new Dictionary<int, int>();
        var turns = new List<SpeakerTurn>();
        foreach (var s in segments.OrderBy(s => s.Start))
        {
            if (!ids.TryGetValue(s.Speaker, out var id))
                ids[s.Speaker] = id = ids.Count + 1;
            turns.Add(new SpeakerTurn(s.Start, s.End, id));
        }
        return turns;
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
