using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using Tapescript.ViewModels;

namespace Tapescript.Services;

public static partial class Exporter
{
    public static void Pdf(TranscriptSession s, bool timestamps, string path)
    {
        var document = new Document();
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Segoe UI";
        normal.Font.Size = 11;

        var section = document.AddSection();
        section.PageSetup.LeftMargin = Unit.FromCentimeter(2.2);
        section.PageSetup.RightMargin = Unit.FromCentimeter(2.2);
        section.PageSetup.TopMargin = Unit.FromCentimeter(2.2);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2.2);

        var title = section.AddParagraph(Path.GetFileNameWithoutExtension(s.FileName));
        title.Format.Font.Size = 16;
        title.Format.Font.Bold = true;
        title.Format.SpaceAfter = Unit.FromPoint(4);

        var sub = section.AddParagraph(Subtitle(s));
        sub.Format.Font.Size = 10;
        sub.Format.Font.Color = Colors.Gray;
        sub.Format.SpaceAfter = Unit.FromPoint(16);

        foreach (var p in Paragraphs(s, timestamps))
        {
            var para = section.AddParagraph();
            para.Format.SpaceAfter = Unit.FromPoint(8);
            if (p.Time is not null)
            {
                var t = para.AddFormattedText($"[{p.Time}] ");
                t.Color = Colors.Gray;
            }
            if (p.Speaker is not null)
                para.AddFormattedText(p.Speaker + ": ", TextFormat.Bold);
            para.AddText(p.Text);
        }

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        renderer.PdfDocument.Save(path);
    }
}
