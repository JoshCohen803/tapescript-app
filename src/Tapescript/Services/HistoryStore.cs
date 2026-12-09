using System.Text.Json;

namespace Tapescript.Services;

public class DocLine
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = "";
    public int Speaker { get; set; }
}

public class DocSpeaker
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>A saved transcript (one JSON file in the history folder).</summary>
public class TranscriptDoc
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public double DurationSeconds { get; set; }
    public string Model { get; set; } = "";
    public List<DocSpeaker> Speakers { get; set; } = [];
    public List<DocLine> Lines { get; set; } = [];

    public string Preview
    {
        get
        {
            var text = string.Join(" ", Lines.Take(6).Select(l => l.Text));
            return text.Length > 160 ? text[..160] + "…" : text;
        }
    }

    public string Details
    {
        get
        {
            var len = TimeSpan.FromSeconds(DurationSeconds);
            var parts = new List<string> { CreatedAt.ToString("MMM d, yyyy h:mm tt"), $"{(int)len.TotalMinutes}:{len.Seconds:00} long" };
            if (Speakers.Count >= 2) parts.Add(string.Join(", ", Speakers.Select(s => s.Name)));
            return string.Join(" · ", parts);
        }
    }
}

public static class HistoryStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    private static string PathFor(string id) => Path.Combine(AppPaths.History, id + ".json");

    public static void Save(TranscriptDoc doc)
    {
        try
        {
            var temp = PathFor(doc.Id) + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(doc, Options));
            File.Move(temp, PathFor(doc.Id), overwrite: true);
        }
        catch { /* best effort */ }
    }

    public static TranscriptDoc? Load(string id)
    {
        try { return JsonSerializer.Deserialize<TranscriptDoc>(File.ReadAllText(PathFor(id)), Options); }
        catch { return null; }
    }

    public static List<TranscriptDoc> LoadAll()
    {
        var list = new List<TranscriptDoc>();
        foreach (var file in Directory.GetFiles(AppPaths.History, "*.json"))
        {
            try
            {
                var doc = JsonSerializer.Deserialize<TranscriptDoc>(File.ReadAllText(file), Options);
                if (doc is not null) list.Add(doc);
            }
            catch { /* skip damaged files */ }
        }
        return list.OrderByDescending(d => d.CreatedAt).ToList();
    }

    public static void Delete(string id)
    {
        try { File.Delete(PathFor(id)); } catch { }
    }
}
