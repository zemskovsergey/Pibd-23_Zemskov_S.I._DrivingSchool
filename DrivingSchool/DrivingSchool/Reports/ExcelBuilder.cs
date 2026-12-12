#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace DrivingSchool.Reports;

public sealed class ExcelBuilder : IDisposable
{
    private const int MaxRows = 1_048_576;
    private const int MaxColumns = 16_384;
    private const uint HeadingStyle = 1;
    private const uint HeaderStyle = 2;
    private const uint BodyStyle = 3;
    private const uint NumberStyle = 4;
    private const uint DateStyle = 5;
    private const uint DateTimeStyle = 6;
    private const uint TimeStyle = 7;
    private const uint TotalStyleOffset = 5;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly string _path;
    private readonly SheetData _data = new();
    private readonly List<double> _widths = new();
    private uint _nextRow = 1;
    private bool _disposed;

    public ExcelBuilder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public void AddHeading(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AppendTextRow(text, HeadingStyle, 24);
    }

    public void AddText(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AppendTextRow(text, 0, null);
    }

    public void AddTable(string[] headers, IEnumerable<object[]> rows, object[]? totals, double[] widths)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(widths);

        if (headers.Length is 0 or > MaxColumns)
            throw new ArgumentException($"A worksheet must have between 1 and {MaxColumns} columns.", nameof(headers));
        if (widths.Length != headers.Length || widths.Any(width => !double.IsFinite(width) || width <= 0 || width > 255))
            throw new ArgumentException("Supply one Excel column width in (0, 255] per header.", nameof(widths));
        if (totals != null && totals.Length != headers.Length)
            throw new ArgumentException("The totals row must match the header length.", nameof(totals));

        var rowIndex = _nextRow;
        var tableRows = new List<Row> { CreateHeaderRow(headers, rowIndex++) };
        foreach (var values in rows)
        {
            if (values is null || values.Length != headers.Length)
                throw new ArgumentException($"Data row {tableRows.Count} must contain {headers.Length} cells.", nameof(rows));
            tableRows.Add(CreateValueRow(values, rowIndex++, total: false));
        }
        if (totals is not null)
            tableRows.Add(CreateValueRow(totals, rowIndex++, total: true));

        for (var i = 0; i < widths.Length; i++)
        {
            if (i == _widths.Count)
                _widths.Add(widths[i]);
            else
                _widths[i] = Math.Max(_widths[i], widths[i]);
        }

        _data.Append(tableRows);
        _nextRow = rowIndex;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        using var stream = new FileStream(_path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using (var package = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = package.AddWorkbookPart();
            workbook.Workbook = new Workbook(new WorkbookProperties { Date1904 = false });
            var styles = workbook.AddNewPart<WorkbookStylesPart>();
            styles.Stylesheet = CreateStyles();
            styles.Stylesheet.Save();

            var worksheet = workbook.AddNewPart<WorksheetPart>();
            worksheet.Worksheet = new Worksheet();
            if (_widths.Count > 0)
            {
                worksheet.Worksheet.Append(new Columns(_widths.Select((width, index) => new Column
                {
                    Min = (uint)index + 1, Max = (uint)index + 1, Width = width, CustomWidth = true
                })));
            }
            worksheet.Worksheet.Append(_data);
            worksheet.Worksheet.Save();

            workbook.Workbook.Append(new Sheets(new Sheet
            {
                Name = "Report", SheetId = 1U, Id = workbook.GetIdOfPart(worksheet)
            }));
            workbook.Workbook.Save();
        }
        if (stream.CanWrite)
            stream.Flush();
    }

    private void AppendTextRow(string text, uint style, double? height)
    {
        var row = NewRow(_nextRow);
        if (height is double rowHeight)
        {
            row.Height = rowHeight;
            row.CustomHeight = true;
        }
        row.Append(TextCell(text, 0, _nextRow, style));
        _data.Append(row);
        _nextRow++;
    }

    private static Row NewRow(uint index)
    {
        if (index > MaxRows)
            throw new InvalidOperationException($"An Excel worksheet cannot exceed {MaxRows} rows.");
        return new Row { RowIndex = index };
    }

    private static Row CreateHeaderRow(IEnumerable<string> headers, uint index)
    {
        var row = NewRow(index);
        row.Append(headers.Select((title, column) => TextCell(title, column, index, HeaderStyle)));
        return row;
    }

    private static Row CreateValueRow(IEnumerable<object?> values, uint index, bool total)
    {
        var row = NewRow(index);
        row.Append(values.Select((value, column) => ValueCell(value, column, index, total)));
        return row;
    }

    private static Cell ValueCell(object? value, int column, uint row, bool total)
    {
        uint Style(uint index) => total ? index + TotalStyleOffset : index;
        switch (value)
        {
            case null:
            case DBNull:
                return new Cell { CellReference = Reference(column, row), StyleIndex = Style(BodyStyle) };
            case bool flag:
                return ScalarCell(flag ? "1" : "0", column, row, Style(BodyStyle), CellValues.Boolean);
            case DateOnly date:
                return DateCell(date.ToDateTime(TimeOnly.MinValue), column, row, Style(DateStyle));
            case DateTime dateTime:
                return DateCell(dateTime, column, row,
                    Style(dateTime.TimeOfDay == TimeSpan.Zero ? DateStyle : DateTimeStyle));
            case DateTimeOffset offset:
                return DateCell(offset.UtcDateTime, column, row, Style(DateTimeStyle));
            case TimeOnly time:
                return ScalarCell(time.ToTimeSpan().TotalDays.ToString("R", Invariant), column, row,
                    Style(TimeStyle), CellValues.Number);
            case double number when !double.IsFinite(number):
                throw new ArgumentException("Excel numeric cells cannot store NaN or infinity.", nameof(value));
            case float number when !float.IsFinite(number):
                throw new ArgumentException("Excel numeric cells cannot store NaN or infinity.", nameof(value));
            case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                return ScalarCell(Convert.ToString(value, Invariant)!, column, row, Style(NumberStyle), CellValues.Number);
            default:
                return TextCell(Convert.ToString(value, Invariant), column, row, Style(BodyStyle));
        }
    }

    private static Cell DateCell(DateTime date, int column, uint row, uint style)
    {
        if (date < new DateTime(1900, 1, 1))
            throw new ArgumentOutOfRangeException(nameof(date), "Excel's 1900 date system cannot display earlier dates.");

        var serial = date.ToOADate();
        if (date < new DateTime(1900, 3, 1))
            serial--;
        return ScalarCell(serial.ToString("R", Invariant), column, row, style, CellValues.Number);
    }

    private static Cell TextCell(string? value, int column, uint row, uint style)
    {
        var text = XmlConvert.VerifyXmlChars(value ?? string.Empty);
        if (text.Length > 32_767)
            throw new ArgumentException("Excel cells cannot store more than 32,767 characters.", nameof(value));
        return new Cell(new InlineString(new Text(text) { Space = SpaceProcessingModeValues.Preserve }))
        {
            CellReference = Reference(column, row), StyleIndex = style, DataType = CellValues.InlineString
        };
    }

    private static Cell ScalarCell(string value, int column, uint row, uint style, CellValues type) =>
        new(new CellValue(value)) { CellReference = Reference(column, row), StyleIndex = style, DataType = type };

    private static string Reference(int column, uint row)
    {
        var label = string.Empty;
        for (var n = column + 1; n > 0; n = (n - 1) / 26)
            label = (char)('A' + (n - 1) % 26) + label;
        return label + row.ToString(Invariant);
    }

    private static Stylesheet CreateStyles()
    {
        var numbering = new NumberingFormats(
            new NumberingFormat { NumberFormatId = 164U, FormatCode = "dd.mm.yyyy" },
            new NumberingFormat { NumberFormatId = 165U, FormatCode = "dd.mm.yyyy hh:mm:ss" },
            new NumberingFormat { NumberFormatId = 166U, FormatCode = "hh:mm:ss" }) { Count = 3U };
        var fonts = new Fonts(
            MakeFont(11), MakeFont(16, bold: true), MakeFont(11, bold: true)) { Count = 3U };
        var fills = new Fills(
            new Fill(new PatternFill { PatternType = PatternValues.None }),
            new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
            new Fill(new PatternFill(new ForegroundColor { Rgb = "FFDCE6F1" }, new BackgroundColor { Indexed = 64U })
                { PatternType = PatternValues.Solid })) { Count = 3U };
        var borders = new Borders(
            new Border(),
            new Border(
                new LeftBorder(new Color { Rgb = "FF8497B0" }) { Style = BorderStyleValues.Thin },
                new RightBorder(new Color { Rgb = "FF8497B0" }) { Style = BorderStyleValues.Thin },
                new TopBorder(new Color { Rgb = "FF8497B0" }) { Style = BorderStyleValues.Thin },
                new BottomBorder(new Color { Rgb = "FF8497B0" }) { Style = BorderStyleValues.Thin },
                new DiagonalBorder())) { Count = 2U };
        var formats = new CellFormats(
            Format(0, 0, 0, 0, HorizontalAlignmentValues.Left),
            Format(1, 0, 0, 0, HorizontalAlignmentValues.Left),
            Format(2, 2, 1, 0, HorizontalAlignmentValues.Center, wrap: true),
            Format(0, 0, 1, 0, HorizontalAlignmentValues.Left, wrap: true),
            Format(0, 0, 1, 0, HorizontalAlignmentValues.Right),
            Format(0, 0, 1, 164, HorizontalAlignmentValues.Center),
            Format(0, 0, 1, 165, HorizontalAlignmentValues.Center),
            Format(0, 0, 1, 166, HorizontalAlignmentValues.Center),
            Format(2, 2, 1, 0, HorizontalAlignmentValues.Left, wrap: true),
            Format(2, 2, 1, 0, HorizontalAlignmentValues.Right),
            Format(2, 2, 1, 164, HorizontalAlignmentValues.Center),
            Format(2, 2, 1, 165, HorizontalAlignmentValues.Center),
            Format(2, 2, 1, 166, HorizontalAlignmentValues.Center)) { Count = 13U };
        return new Stylesheet(numbering, fonts, fills, borders,
            new CellStyleFormats(new CellFormat()) { Count = 1U }, formats,
            new CellStyles(new CellStyle { Name = "Normal", FormatId = 0U, BuiltinId = 0U }) { Count = 1U });
    }

    private static Font MakeFont(double size, bool bold = false)
    {
        var font = new Font();
        if (bold)
            font.Append(new Bold());
        font.Append(new FontSize { Val = size }, new FontName { Val = "Calibri" });
        return font;
    }

    private static CellFormat Format(uint font, uint fill, uint border, uint numberFormat,
        HorizontalAlignmentValues alignment, bool wrap = false) =>
        new(new Alignment { Horizontal = alignment, Vertical = VerticalAlignmentValues.Center, WrapText = wrap })
        {
            FontId = font, FillId = fill, BorderId = border, NumberFormatId = numberFormat, FormatId = 0U,
            ApplyFont = true, ApplyFill = fill != 0, ApplyBorder = border != 0,
            ApplyNumberFormat = numberFormat != 0, ApplyAlignment = true
        };
}
