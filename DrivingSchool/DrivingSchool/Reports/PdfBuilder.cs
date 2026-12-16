#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Shapes.Charts;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace DrivingSchool.Reports;

public sealed class PdfBuilder : IDisposable
{
    private const string FontName = "Arial";
    private static readonly CultureInfo ReportCulture = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly object FontLock = new();
    private static readonly WindowsReportFontResolver FontResolver = new();
    private static readonly Color[] Palette =
    {
        new(41, 91, 153), new(230, 125, 34), new(28, 130, 109), new(137, 79, 158),
        new(186, 58, 72), new(112, 117, 35), new(53, 135, 171), new(113, 81, 58)
    };

    private readonly string _path;
    private readonly Document _document;
    private readonly Section _section;
    private bool _disposed;

    public PdfBuilder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _document = new Document();
        _document.Info.Title = "Отчёт автошколы";

        var normal = _document.Styles[StyleNames.Normal]!.Font;
        normal.Name = FontName;
        normal.Size = Unit.FromPoint(11);

        var heading = _document.Styles[StyleNames.Heading1]!;
        heading.Font.Name = FontName;
        heading.Font.Size = Unit.FromPoint(17);
        heading.Font.Bold = true;
        heading.ParagraphFormat.SpaceAfter = Unit.FromPoint(8);

        _section = _document.AddSection();
        _section.PageSetup.PageFormat = PageFormat.A4;
        _section.PageSetup.LeftMargin = Unit.FromCentimeter(2);
        _section.PageSetup.RightMargin = Unit.FromCentimeter(2);
    }

    public void AddHeading(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(text);
        _section.AddParagraph(text, StyleNames.Heading1);
    }

    public void AddText(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(text);
        _section.AddParagraph(text).Format.SpaceAfter = Unit.FromPoint(5);
    }

    public void AddPieChart(IEnumerable<(string Label, int Count)> slices)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(slices);
        var values = slices.ToList();
        if (values.Any(slice => slice.Count < 0))
            throw new ArgumentOutOfRangeException(nameof(slices), "Число записей не может быть отрицательным.");

        long total = values.Sum(slice => (long)slice.Count);
        if (total == 0)
            AddText("Нет данных для диаграммы.");
        else
        {
            var chart = _section.AddChart(ChartType.Pie2D);
            chart.Width = Unit.FromCentimeter(15);
            chart.Height = Unit.FromCentimeter(8);
            chart.Format.Font.Name = FontName;
            var series = chart.SeriesCollection.AddSeries();

            for (int index = 0; index < values.Count; index++)
            {
                if (values[index].Count == 0)
                    continue;

                var point = series.Add((double)values[index].Count);
                point.FillFormat.Color = Palette[index % Palette.Length];
                point.LineFormat.Color = Colors.White;
                point.LineFormat.Width = Unit.FromPoint(0.5);
            }
        }

        for (int index = 0; index < values.Count; index++)
        {
            var (label, count) = values[index];
            var entry = _section.AddParagraph();
            double share = total == 0 ? 0 : (double)count / total;
            var swatch = entry.AddFormattedText("■ ");
            swatch.Font.Color = count == 0 ? Colors.Gray : Palette[index % Palette.Length];
            entry.AddText($"{label}: {count.ToString(ReportCulture)} ({share.ToString("P1", ReportCulture)})");
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        lock (FontLock)
        {
            if (GlobalFontSettings.FontResolver is null)
                GlobalFontSettings.FontResolver = FontResolver;
        }

        if (_section.Elements.Count == 0)
            _section.AddParagraph();

        var renderer = new PdfDocumentRenderer { Document = _document, Language = "ru-RU" };
        using var pdf = renderer.PdfDocument;
        renderer.RenderDocument();
        renderer.Save(_path);
    }

    private sealed class WindowsReportFontResolver : IFontResolver
    {
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic)
        {
            string fileName = familyName.Equals("Courier New", StringComparison.OrdinalIgnoreCase)
                ? (bold, italic) switch
                {
                    (true, true) => "courbi.ttf", (true, false) => "courbd.ttf",
                    (false, true) => "couri.ttf", _ => "cour.ttf"
                }
                : (bold, italic) switch
                {
                    (true, true) => "arialbi.ttf", (true, false) => "arialbd.ttf",
                    (false, true) => "ariali.ttf", _ => "arial.ttf"
                };

            return new FontResolverInfo(fileName);
        }

        public byte[] GetFont(string faceName)
        {
            string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (string.IsNullOrWhiteSpace(fonts))
                throw new PlatformNotSupportedException("Для создания PDF нужна системная папка шрифтов Windows.");

            string path = Path.Combine(fonts, faceName);
            if (!File.Exists(path))
                throw new FileNotFoundException($"Не найден системный шрифт для PDF: {faceName}.", path);

            return File.ReadAllBytes(path);
        }
    }
}
