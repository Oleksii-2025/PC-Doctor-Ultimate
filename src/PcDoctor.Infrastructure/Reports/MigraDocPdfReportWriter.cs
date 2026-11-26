using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Reports;

namespace PcDoctor.Infrastructure.Reports;

/// <summary>
/// PDF-отчёт в стиле PC Doctor Ultimate (MigraDoc): заголовок, блок оценки, сводка,
/// таблицы результатов, нижний колонтитул с номерами страниц.
/// </summary>
public sealed class MigraDocPdfReportWriter : IPdfReportWriter
{
    private static readonly Color Accent = new(0x00, 0x67, 0xC0);
    private static readonly Color TextSecondary = new(0x5F, 0x5F, 0x5F);
    private static readonly Color Border = new(0xE0, 0xE0, 0xE0);
    private static readonly Color HeaderFill = new(0xF3, 0xF3, 0xF3);
    private static readonly Color CardFill = new(0xF9, 0xF9, 0xF9);

    public void Write(ReportDocument document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        SystemFontResolver.EnsureRegistered();

        var renderer = new PdfDocumentRenderer { Document = Build(document) };
        renderer.RenderDocument();
        renderer.PdfDocument.Info.Title = document.Title;
        renderer.PdfDocument.Info.Creator = document.ApplicationName;
        renderer.PdfDocument.Save(output, closeStream: false);
    }

    internal static Document Build(ReportDocument report)
    {
        var document = new Document();
        document.Info.Title = report.Title;
        DefineStyles(document);

        var section = document.AddSection();
        section.PageSetup = document.DefaultPageSetup.Clone();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.TopMargin = Unit.FromCentimeter(2);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2.2);
        section.PageSetup.LeftMargin = Unit.FromCentimeter(2);
        section.PageSetup.RightMargin = Unit.FromCentimeter(2);
        section.PageSetup.FooterDistance = Unit.FromCentimeter(1);

        AddFooter(section, report);
        AddHeader(section, report);
        AddScore(section, report);

        if (!string.IsNullOrWhiteSpace(report.Note))
        {
            var note = section.AddParagraph(report.Note);
            note.Style = "Caption";
            note.Format.SpaceBefore = Unit.FromPoint(8);
        }

        foreach (var reportSection in report.Sections)
        {
            AddSection(section, reportSection);
        }

        return document;
    }

    private static void DefineStyles(Document document)
    {
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = SystemFontResolver.FamilyName;
        normal.Font.Size = 9.5;
        normal.Font.Color = new Color(0x1A, 0x1A, 0x1A);

        var title = document.Styles.AddStyle("ReportTitle", StyleNames.Normal);
        title.Font.Size = 22;
        title.Font.Bold = true;

        var heading = document.Styles.AddStyle("SectionTitle", StyleNames.Normal);
        heading.Font.Size = 13;
        heading.Font.Bold = true;
        heading.ParagraphFormat.SpaceBefore = Unit.FromPoint(16);
        heading.ParagraphFormat.SpaceAfter = Unit.FromPoint(6);
        heading.ParagraphFormat.KeepWithNext = true;

        var caption = document.Styles.AddStyle("Caption", StyleNames.Normal);
        caption.Font.Size = 8.5;
        caption.Font.Color = TextSecondary;
    }

    private static void AddHeader(Section section, ReportDocument report)
    {
        var brand = section.AddParagraph(report.ApplicationName);
        brand.Format.Font.Color = Accent;
        brand.Format.Font.Bold = true;
        brand.Format.Font.Size = 10;

        var title = section.AddParagraph(report.Title);
        title.Style = "ReportTitle";
        title.Format.SpaceBefore = Unit.FromPoint(2);

        var subtitle = section.AddParagraph(report.Subtitle);
        subtitle.Style = "Caption";
        subtitle.Format.Font.Size = 10;
        subtitle.Format.SpaceAfter = Unit.FromPoint(12);
        subtitle.Format.Borders.Bottom.Color = Accent;
        subtitle.Format.Borders.Bottom.Width = Unit.FromPoint(1.5);
        subtitle.Format.Borders.DistanceFromBottom = Unit.FromPoint(8);
    }

    /// <summary>Карточка: крупная оценка слева, сводка справа.</summary>
    private static void AddScore(Section section, ReportDocument report)
    {
        var table = section.AddTable();
        table.Borders.Color = Border;
        table.Borders.Width = Unit.FromPoint(0.5);
        table.Shading.Color = CardFill;
        table.AddColumn(Unit.FromCentimeter(4.5));
        table.AddColumn(Unit.FromCentimeter(12.5));

        var row = table.AddRow();
        row.TopPadding = Unit.FromPoint(10);
        row.BottomPadding = Unit.FromPoint(10);

        var scoreCell = row.Cells[0];
        scoreCell.VerticalAlignment = VerticalAlignment.Center;
        var score = scoreCell.AddParagraph();
        score.Format.Alignment = ParagraphAlignment.Center;
        var value = score.AddFormattedText(report.Score.ToString(System.Globalization.CultureInfo.InvariantCulture));
        value.Font.Size = 30;
        value.Font.Bold = true;
        value.Font.Color = SeverityColor(report.ScoreSeverity);
        score.AddFormattedText(" / 100").Font.Color = TextSecondary;
        var status = scoreCell.AddParagraph(report.ScoreStatus);
        status.Format.Alignment = ParagraphAlignment.Center;
        status.Format.Font.Bold = true;
        status.Format.Font.Color = SeverityColor(report.ScoreSeverity);

        var summary = row.Cells[1];
        summary.VerticalAlignment = VerticalAlignment.Center;
        foreach (var field in report.Summary)
        {
            var line = summary.AddParagraph();
            line.Format.SpaceAfter = Unit.FromPoint(2);
            // Название поля уже содержит двоеточие по правилам языка («Durée :» во французском).
            line.AddFormattedText(field.Label + " ").Font.Color = TextSecondary;
            line.AddFormattedText(field.Value).Bold = true;
        }
    }

    private static void AddSection(Section section, ReportSection reportSection)
    {
        section.AddParagraph(reportSection.Title).Style = "SectionTitle";

        if (reportSection.Rows.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(reportSection.Note))
            {
                section.AddParagraph(reportSection.Note).Style = "Caption";
            }

            return;
        }

        var table = section.AddTable();
        table.Borders.Color = Border;
        table.Borders.Width = Unit.FromPoint(0.5);
        table.LeftPadding = Unit.FromPoint(5);
        table.RightPadding = Unit.FromPoint(5);
        table.TopPadding = Unit.FromPoint(3);
        table.BottomPadding = Unit.FromPoint(3);

        // Ширина: первая колонка (состояние) узкая, остальные делят оставшееся место.
        const double total = 17;
        // «Предупреждение» / «Avertissement» полужирным должно помещаться в одну строку.
        var first = reportSection.Columns.Count > 1 ? 3.7 : total;
        var rest = reportSection.Columns.Count > 1 ? (total - first) / (reportSection.Columns.Count - 1) : 0;
        for (var i = 0; i < reportSection.Columns.Count; i++)
        {
            table.AddColumn(Unit.FromCentimeter(i == 0 ? first : rest));
        }

        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Shading.Color = HeaderFill;
        header.Format.Font.Bold = true;
        for (var i = 0; i < reportSection.Columns.Count; i++)
        {
            header.Cells[i].AddParagraph(reportSection.Columns[i]);
        }

        foreach (var reportRow in reportSection.Rows)
        {
            var row = table.AddRow();
            for (var i = 0; i < reportSection.Columns.Count; i++)
            {
                var paragraph = row.Cells[i].AddParagraph(i < reportRow.Cells.Count ? reportRow.Cells[i] : string.Empty);
                if (i == 0)
                {
                    paragraph.Format.Font.Bold = true;
                    paragraph.Format.Font.Color = SeverityColor(reportRow.Severity);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(reportSection.Note))
        {
            var note = section.AddParagraph(reportSection.Note);
            note.Style = "Caption";
            note.Format.SpaceBefore = Unit.FromPoint(4);
        }
    }

    /// <summary>Нижний колонтитул: текст слева, «Страница X из Y» справа.</summary>
    private static void AddFooter(Section section, ReportDocument report)
    {
        var footer = section.Footers.Primary.AddParagraph();
        footer.Style = "Caption";
        footer.Format.Borders.Top.Color = Border;
        footer.Format.Borders.Top.Width = Unit.FromPoint(0.5);
        footer.Format.Borders.DistanceFromTop = Unit.FromPoint(4);
        footer.Format.TabStops.AddTabStop(Unit.FromCentimeter(17), TabAlignment.Right);
        footer.AddText(report.FooterText);
        footer.AddTab();

        // Подпись вида «Страница {0} из {1}» — плейсхолдеры заменяются полями номера страницы.
        var format = report.PageLabelFormat;
        var page = format.IndexOf("{0}", StringComparison.Ordinal);
        var pages = format.IndexOf("{1}", StringComparison.Ordinal);
        if (page < 0 || pages < 0 || pages < page)
        {
            footer.AddPageField();
            return;
        }

        footer.AddText(format[..page]);
        footer.AddPageField();
        footer.AddText(format[(page + 3)..pages]);
        footer.AddNumPagesField();
        footer.AddText(format[(pages + 3)..]);
    }

    private static Color SeverityColor(Severity severity) => severity switch
    {
        Severity.Ok => new Color(0x0F, 0x7B, 0x0F),
        Severity.Warning => new Color(0x9D, 0x5D, 0x00),
        Severity.Critical => new Color(0xC4, 0x2B, 0x1C),
        _ => Accent,
    };
}
