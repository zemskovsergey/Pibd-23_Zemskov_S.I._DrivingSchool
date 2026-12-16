#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DrivingSchool.Reports;

public sealed class WordBuilder : IDisposable
{
    private const int PageMargin = 720;
    private const int DefaultPageWidth = 11906;
    private const int DefaultPageHeight = 16838;
    private const int MaximumPageWidth = 31680;
    private readonly string _path;
    private readonly Body _body = new();
    private int _pageWidth = DefaultPageWidth;
    private bool _disposed;

    public WordBuilder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public void AddHeading(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _body.Append(new Paragraph(
            new ParagraphProperties(new KeepNext(), new KeepLines(),
                new SpacingBetweenLines { Before = "160", After = "160" },
                new OutlineLevel { Val = 0 }),
            CreateRun(text, bold: true, size: "32")));
    }

    public void AddText(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _body.Append(new Paragraph(
            new ParagraphProperties(new SpacingBetweenLines { After = "100" }),
            CreateRun(text, bold: false, size: "22")));
    }

    public void AddTable(string[] headers, IEnumerable<string[]> rows, int[] widths)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(widths);

        if (headers.Length == 0 || widths.Length != headers.Length || widths.Any(width => width <= 0))
            throw new ArgumentException("The table must have one positive width per header.", nameof(widths));

        var fullWidth = widths.Sum(width => (long)width);
        if (fullWidth + 2 * PageMargin > MaximumPageWidth)
            throw new ArgumentOutOfRangeException(nameof(widths), "The table is wider than the maximum Word page width.");

        var tableRows = rows.Prepend(headers).Select((row, index) =>
        {
            if (row is null || row.Length != headers.Length)
                throw new ArgumentException($"Table row {index + 1} must contain {headers.Length} cells.", nameof(rows));

            return CreateRow(row, widths, isHeader: index == 0);
        }).ToList();

        var table = new Table(
            new TableProperties(
                new TableWidth { Type = TableWidthUnitValues.Dxa, Width = Number(fullWidth) },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 6U, Color = "8497B0" },
                    new LeftBorder { Val = BorderValues.Single, Size = 6U, Color = "8497B0" },
                    new BottomBorder { Val = BorderValues.Single, Size = 6U, Color = "8497B0" },
                    new RightBorder { Val = BorderValues.Single, Size = 6U, Color = "8497B0" },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4U, Color = "8497B0" },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 4U, Color = "8497B0" }),
                new TableLayout { Type = TableLayoutValues.Fixed }),
            new TableGrid(widths.Select(width => new GridColumn { Width = Number(width) })));

        table.Append(tableRows.First());
        table.Append(tableRows.Skip(1));
        _pageWidth = Math.Max(_pageWidth, (int)fullWidth + 2 * PageMargin);
        _body.Append(table);
        _body.Append(new Paragraph(new ParagraphProperties(new SpacingBetweenLines { After = "80" })));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        var landscape = _pageWidth > DefaultPageHeight;
        _body.Append(new SectionProperties(
            new PageSize
            {
                Width = (uint)_pageWidth,
                Height = landscape ? (uint)DefaultPageWidth : (uint)DefaultPageHeight,
                Orient = landscape ? PageOrientationValues.Landscape : PageOrientationValues.Portrait
            },
            new PageMargin
            {
                Top = PageMargin, Bottom = PageMargin, Left = (uint)PageMargin, Right = (uint)PageMargin,
                Header = 360U, Footer = 360U, Gutter = 0U
            }));

        using var stream = new FileStream(_path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using (var package = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var part = package.AddMainDocumentPart();
            part.Document = new Document(_body);
            part.Document.Save();
        }
        if (stream.CanWrite)
            stream.Flush();
    }

    private static TableRow CreateRow(IEnumerable<string> values, IReadOnlyList<int> widths, bool isHeader)
    {
        var properties = new TableRowProperties(new CantSplit());
        if (isHeader)
            properties.Append(new TableHeader());

        var row = new TableRow(properties);
        row.Append(values.Select((value, index) =>
        {
            var cellProperties = new TableCellProperties(
                new TableCellWidth { Type = TableWidthUnitValues.Dxa, Width = Number(widths[index]) });
            if (isHeader)
                cellProperties.Append(new Shading { Val = ShadingPatternValues.Clear, Fill = "DCE6F1" });
            cellProperties.Append(new TableCellVerticalAlignment { Val = TableVerticalAlignmentValues.Center });

            return new TableCell(cellProperties,
                new Paragraph(new ParagraphProperties(
                    new SpacingBetweenLines { Before = "60", After = "60" },
                    new Justification { Val = isHeader ? JustificationValues.Center : JustificationValues.Left }),
                    CreateRun(value, isHeader, "20")));
        }));
        return row;
    }

    private static Run CreateRun(string? value, bool bold, string size)
    {
        var text = XmlConvert.VerifyXmlChars(value ?? string.Empty);
        var properties = new RunProperties(new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri" });
        if (bold)
            properties.Append(new Bold());
        properties.Append(new FontSize { Val = size });

        var run = new Run(properties);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            if (lineIndex > 0)
                run.Append(new Break());
            var fields = lines[lineIndex].Split('\t');
            for (var fieldIndex = 0; fieldIndex < fields.Length; fieldIndex++)
            {
                if (fieldIndex > 0)
                    run.Append(new TabChar());
                run.Append(new Text(fields[fieldIndex]) { Space = SpaceProcessingModeValues.Preserve });
            }
        }
        return run;
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
