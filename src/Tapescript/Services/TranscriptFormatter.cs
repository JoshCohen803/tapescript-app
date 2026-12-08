using System.Text;
using System.Text.RegularExpressions;

namespace Tapescript.Services;

/// <summary>
/// Turns segments into transcript text, one piece at a time so it can stream.
/// With speakers: a new paragraph "Name: …" each time the speaker changes.
/// With timestamps: one line per segment, "[00:01:23] Name: …".
/// </summary>
public class TranscriptFormatter(bool timestamps, Func<int, string> nameOf)
{
    private int _lastSpeaker = -1;
    private bool _first = true;

    public string Piece(Segment s)
    {
        var sb = new StringBuilder();
        bool speakerChanged = s.Speaker != _lastSpeaker;
        string label = s.Speaker > 0 ? nameOf(s.Speaker) + ": " : "";

        if (timestamps)
        {
            if (!_first && s.Speaker > 0 && speakerChanged) sb.AppendLine();
            sb.Append($"[{s.Start:hh\\:mm\\:ss}] ").Append(label).Append(s.Text).AppendLine();
        }
        else if (s.Speaker > 0 && speakerChanged)
        {
            if (!_first) sb.AppendLine().AppendLine();
            sb.Append(label).Append(s.Text);
        }
        else
        {
            sb.Append(_first ? s.Text : " " + s.Text);
        }

        _first = false;
        _lastSpeaker = s.Speaker;
        return sb.ToString();
    }

    public static string Full(IEnumerable<Segment> segments, bool timestamps, Func<int, string> nameOf)
    {
        var f = new TranscriptFormatter(timestamps, nameOf);
        return string.Concat(segments.Select(f.Piece));
    }

    /// <summary>Renames a speaker label everywhere in (possibly edited) text.</summary>
    public static string RenameSpeaker(string text, string oldName, string newName) =>
        Regex.Replace(text, @"(^|\] )" + Regex.Escape(oldName) + ":", "$1" + newName.Replace("$", "$$") + ":",
            RegexOptions.Multiline);

    public static string Srt(IEnumerable<Segment> segments, Func<int, string> nameOf)
    {
        var sb = new StringBuilder();
        int i = 1;
        foreach (var s in segments)
        {
            sb.AppendLine(i++.ToString());
            sb.AppendLine($"{Stamp(s.Start)} --> {Stamp(s.End)}");
            sb.AppendLine(s.Speaker > 0 ? $"{nameOf(s.Speaker)}: {s.Text}" : s.Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string Stamp(TimeSpan t) =>
        $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";
}
