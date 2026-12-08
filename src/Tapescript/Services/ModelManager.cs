using Whisper.net.Ggml;

namespace Tapescript.Services;

public enum ModelChoice { Fast, Balanced, Best }

public static class ModelManager
{
    public static string DisplayName(ModelChoice c) => c switch
    {
        ModelChoice.Fast => "Fast (Base)",
        ModelChoice.Balanced => "Balanced (Small) — recommended",
        ModelChoice.Best => "Best (Large v3 Turbo) — slower",
        _ => c.ToString()
    };

    private static GgmlType ToGgml(ModelChoice c) => c switch
    {
        ModelChoice.Fast => GgmlType.Base,
        ModelChoice.Balanced => GgmlType.Small,
        _ => GgmlType.LargeV3Turbo
    };

    public static string PathFor(ModelChoice c) =>
        Path.Combine(AppPaths.Models, $"ggml-{ToGgml(c).ToString().ToLowerInvariant()}-q5_0.bin");

    public static bool IsDownloaded(ModelChoice c) => File.Exists(PathFor(c));

    /// <summary>Downloads the model on first use. Reports megabytes downloaded.</summary>
    public static async Task<string> EnsureAsync(ModelChoice c, IProgress<double> mbProgress, CancellationToken ct)
    {
        var path = PathFor(c);
        if (File.Exists(path)) return path;

        var temp = path + ".part";
        await using (var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(ToGgml(c), QuantizationType.Q5_0, ct))
        await using (var dest = File.Create(temp))
        {
            var buffer = new byte[1024 * 256];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await dest.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                mbProgress.Report(total / 1024d / 1024d);
            }
        }
        File.Move(temp, path, overwrite: true);
        return path;
    }
}
