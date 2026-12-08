using System.Text;

namespace Tapescript.Services;

public static class TranscriptFormatter
{
    public static string PlainText(IEnumerable<Segment> segments, bool timestamps)
    {
        if (!timestamps)
            return string.Join(" ", segments.Select(s => s.Text));

        var sb = new StringBuilder();
        foreach (var s in segments)
            sb.AppendLine($"[{s.Start:hh\\:mm\\:ss}] {s.Text}");
        return sb.ToString();
    }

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
