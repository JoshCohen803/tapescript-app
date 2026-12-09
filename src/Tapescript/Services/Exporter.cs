using System.Net;
using System.Text;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Tapescript.ViewModels;

namespace Tapescript.Services;

/// <summary>A readable paragraph: one speaker turn (or one timed line).</summary>
public record Para(string? Time, string? Speaker, string Text);

public static partial class Exporter
{
    // ---------------------------------------------------------------- text

    /// <summary>
    /// Groups lines into paragraphs: a new one when the speaker changes, or (without
    /// speakers) after a pause. With timestamps, every line is its own paragraph.
    /// </summary>
    public static List<Para> Paragraphs(TranscriptSession s, bool timestamps)
    {
        var result = new List<Para>();
        var lines = s.Lines.Where(l => l.Text.Trim().Length > 0).ToList();
        bool speakers = s.HasSpeakers;

        if (timestamps)
        {
            foreach (var l in lines)
                result.Add(new Para(l.TimeLabel, speakers ? s.NameOf(l.Speaker) : null, l.Text.Trim()));
            return result;
        }

        var sb = new StringBuilder();
        int count = 0;
        LineVM? prev = null;
        foreach (var l in lines)
        {
            bool newPara = prev is null
                || (speakers ? l.Speaker != prev.Speaker : (l.Start - prev.End).TotalSeconds > 2.5 || count >= 8);
            if (newPara && prev is not null)
            {
                result.Add(new Para(null, speakers ? s.NameOf(prev.Speaker) : null, sb.ToString()));
                sb.Clear();
                count = 0;
            }
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(l.Text.Trim());
            count++;
            prev = l;
        }
        if (prev is not null)
            result.Add(new Para(null, speakers ? s.NameOf(prev.Speaker) : null, sb.ToString()));
        return result;
    }

    public static string PlainText(TranscriptSession s, bool timestamps) =>
        string.Join(Environment.NewLine + Environment.NewLine, Paragraphs(s, timestamps).Select(p =>
            (p.Time is null ? "" : $"[{p.Time}] ") + (p.Speaker is null ? "" : p.Speaker + ": ") + p.Text));

    public static string Html(TranscriptSession s, bool timestamps)
    {
        var sb = new StringBuilder();
        foreach (var p in Paragraphs(s, timestamps))
        {
            sb.Append("<p>");
            if (p.Time is not null) sb.Append($"<span style=\"color:#777\">[{p.Time}]</span> ");
            if (p.Speaker is not null) sb.Append($"<strong>{WebUtility.HtmlEncode(p.Speaker)}:</strong> ");
            sb.Append(WebUtility.HtmlEncode(p.Text)).Append("</p>");
        }
        return sb.ToString();
    }

    /// <summary>Clipboard HTML ("CF_HTML") so it pastes formatted into WordPress, Docs, email.</summary>
    public static string ClipboardHtml(string fragment)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string pre = "<html><body><!--StartFragment-->";
        const string post = "<!--EndFragment--></body></html>";
        int headerLen = string.Format(header, 0, 0, 0, 0).Length;
        int startHtml = headerLen;
        int startFrag = startHtml + Encoding.UTF8.GetByteCount(pre);
        int endFrag = startFrag + Encoding.UTF8.GetByteCount(fragment);
        int endHtml = endFrag + Encoding.UTF8.GetByteCount(post);
        return string.Format(header, startHtml, endHtml, startFrag, endFrag) + pre + fragment + post;
    }

    // ---------------------------------------------------------------- captions

    public static string Srt(TranscriptSession s) => Captions(s, CaptionCues(s, social: false), vtt: false);
    public static string Vtt(TranscriptSession s) => Captions(s, CaptionCues(s, social: false), vtt: true);

    /// <summary>Short two-line captions sized for vertical social video.</summary>
    public static string SocialSrt(TranscriptSession s) => Captions(s, CaptionCues(s, social: true), vtt: false);

    private record Cue(TimeSpan Start, TimeSpan End, string Text);

    private static List<Cue> CaptionCues(TranscriptSession s, bool social)
    {
        var cues = new List<Cue>();
        foreach (var l in s.Lines.Where(l => l.Text.Trim().Length > 0))
        {
            var text = l.Text.Trim();
            if (!social)
            {
                cues.Add(new Cue(l.Start, l.End, s.HasSpeakers ? $"{s.NameOf(l.Speaker)}: {text}" : text));
                continue;
            }

            // Split into chunks of at most two 32-character lines, timed by share of characters.
            const int lineMax = 32;
            var chunks = new List<string>();
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var current = new List<string>();
            foreach (var w in words)
            {
                var trial = string.Join(' ', current.Append(w));
                if (current.Count > 0 && WrapTwo(trial, lineMax) is null)
                {
                    chunks.Add(WrapTwo(string.Join(' ', current), lineMax) ?? string.Join(' ', current));
                    current.Clear();
                }
                current.Add(w);
            }
            if (current.Count > 0) chunks.Add(WrapTwo(string.Join(' ', current), lineMax) ?? string.Join(' ', current));

            double total = chunks.Sum(c => c.Length);
            var span = l.End - l.Start;
            var t = l.Start;
            foreach (var c in chunks)
            {
                var len = TimeSpan.FromTicks((long)(span.Ticks * (c.Length / Math.Max(1, total))));
                cues.Add(new Cue(t, t + len, c));
                t += len;
            }
        }
        return cues;
    }

    /// <summary>Wraps text onto at most two lines of maxLen, or null if it doesn't fit.</summary>
    private static string? WrapTwo(string text, int maxLen)
    {
        if (text.Length <= maxLen) return text;
        var words = text.Split(' ');
        var first = new StringBuilder();
        int i = 0;
        while (i < words.Length && first.Length + words[i].Length + (first.Length > 0 ? 1 : 0) <= maxLen)
        {
            if (first.Length > 0) first.Append(' ');
            first.Append(words[i++]);
        }
        var second = string.Join(' ', words.Skip(i));
        if (first.Length == 0 || second.Length > maxLen) return null;
        return first + "\n" + second;
    }

    private static string Captions(TranscriptSession s, List<Cue> cues, bool vtt)
    {
        var sb = new StringBuilder();
        if (vtt) sb.Append("WEBVTT\n\n");
        int i = 1;
        foreach (var c in cues)
        {
            if (!vtt) sb.Append(i++).Append('\n');
            sb.Append($"{Stamp(c.Start, vtt)} --> {Stamp(c.End, vtt)}\n");
            sb.Append(c.Text).Append("\n\n");
        }
        return sb.ToString();
    }

    private static string Stamp(TimeSpan t, bool vtt) =>
        $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}{(vtt ? '.' : ',')}{t.Milliseconds:000}";

    // ---------------------------------------------------------------- audio

    /// <summary>Cuts the original audio between two times and saves it as MP3 or WAV.</summary>
    public static void AudioClip(string source, TimeSpan start, TimeSpan end, string outPath)
    {
        using var reader = new MediaFoundationReader(source);
        if (start < TimeSpan.Zero) start = TimeSpan.Zero;
        if (end > reader.TotalTime) end = reader.TotalTime;
        reader.CurrentTime = start;

        var trimmed = new OffsetSampleProvider(reader.ToSampleProvider()) { Take = end - start };
        var wave = trimmed.ToWaveProvider16();

        if (outPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
            MediaFoundationEncoder.EncodeToMp3(wave, outPath, 192000);
        else
            WaveFileWriter.CreateWaveFile(outPath, wave);
    }
}
