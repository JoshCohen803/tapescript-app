using System.Text;

namespace Tapescript.Services;

public static class TranscriptFormatter
{
    public static string PlainText(IEnumerable<Segment> segments, bool timestamps)
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach (var s in segments)
        {
            sb.Append(Piece(s, timestamps, first));
            first = false;
        }
        return sb.ToString();
    }

    /// <summary>The text one segment adds to the transcript (used for live streaming).</summary>
    public static string Piece(Segment s, bool timestamps, bool first) =>
        timestamps
            ? $"[{s.Start:hh\\:mm\\:ss}] {s.Text}{Environment.NewLine}"
            : (first ? s.Text : " " + s.Text);

    public static string Srt(IEnumerable<Segment> segments)
    {
        var sb = new StringBuilder();
        int i = 1;
        foreach (var s in segments)
        {
            sb.AppendLine(i++.ToString());
            sb.AppendLine($"{Stamp(s.Start)} --> {Stamp(s.End)}");
            sb.AppendLine(s.Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string Stamp(TimeSpan t) =>
        $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";
}
