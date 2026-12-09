using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Tapescript.ViewModels;

namespace Tapescript.Services;

public static partial class Exporter
{
    public static void Word(TranscriptSession s, bool timestamps, string path)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body());
        var body = main.Document.Body!;

        body.Append(WordPara(160, WordRun(Path.GetFileNameWithoutExtension(s.FileName), bold: true, size: 32)));
        body.Append(WordPara(320, WordRun(Subtitle(s), color: "777777", size: 20)));

        foreach (var p in Paragraphs(s, timestamps))
        {
            var runs = new List<Run>();
            if (p.Time is not null) runs.Add(WordRun($"[{p.Time}] ", color: "777777"));
            if (p.Speaker is not null) runs.Add(WordRun(p.Speaker + ": ", bold: true));
            runs.Add(WordRun(p.Text));
            body.Append(WordPara(200, runs.ToArray()));
        }
        main.Document.Save();
    }

    private static Paragraph WordPara(int spaceAfterTwips, params Run[] runs)
    {
        var p = new Paragraph(new ParagraphProperties(new SpacingBetweenLines { After = spaceAfterTwips.ToString() }));
        foreach (var r in runs) p.Append(r);
        return p;
    }

    /// <param name="size">Font size in half-points (22 = 11 pt).</param>
    private static Run WordRun(string text, bool bold = false, string? color = null, int size = 22)
    {
        var props = new RunProperties();
        props.Append(new RunFonts { Ascii = "Segoe UI", HighAnsi = "Segoe UI", ComplexScript = "Segoe UI" });
        if (bold) props.Append(new Bold());
        if (color is not null) props.Append(new Color { Val = color });
        props.Append(new FontSize { Val = size.ToString() });
        return new Run(props, new Text(text) { Space = SpaceProcessingModeValues.Preserve });
    }

    private static string Subtitle(TranscriptSession s) =>
        $"Transcribed {s.CreatedAt:MMMM d, yyyy} · {(int)s.Duration.TotalMinutes}:{s.Duration.Seconds:00} long";
}
