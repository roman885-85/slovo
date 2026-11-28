// =============================================================================
//  PPTXCharts.cs — діаграми PowerPoint (з Presentation/PPTXCharts.swift)
// =============================================================================
//  Стовпці, смуги, лінії, області, кругова, кільцева й точкова. Дані — з кешу в
//  самому файлі (`c:numCache`, `c:strCache`), вбудованої книги Excel не
//  відкриваємо. Розкладка наша, та сама на Mac, Windows і Android: ті самі
//  числа, порядок фігур і правила. Структури Swift → класи; CGColor →
//  SlideStyle.RGBA; CGRect/CGPoint → RectD/PointD.
// =============================================================================

using System.Globalization;
using System.Xml;

namespace Slovo.Core;

internal sealed class ChartLabels
{
    public bool Value, Percent, Category, Series;
    public string? Position;
    public double? Size;
    public SlideStyle.RGBA? Color;
    public bool Bold;
    public string? Format;
    public bool Deleted;
    /// Роздільник частин підпису (`c:separator`); без нього — «; », як в українському Office.
    public string Separator = "; ";
    public bool Any => !Deleted && (Value || Percent || Category || Series);
}

internal sealed class ChartSeries
{
    public long Index;
    public string Name = "";
    public List<string> Categories = new();
    public List<double?> Values = new();
    public List<double?> XValues = new();
    public SlideStyle.RGBA? Fill;
    public bool NoFill;
    public SlideStyle.RGBA? Line;
    public bool NoLine;
    public double? LineWidth;
    public Dictionary<long, SlideStyle.RGBA> PointFills = new();
    /// `null` — не задано (авто), "none" — без маркера.
    public string? Marker;
    public double MarkerSize = 5.0;
    public SlideStyle.RGBA? MarkerFill;
    public bool Smooth;
    public ChartLabels? Labels;
    public string Format = "General";
}

internal sealed class ChartGroup
{
    public string Kind = "bar";              // bar, line, area, pie, doughnut, scatter
    public bool Horizontal;
    public string Grouping = "standard";
    public List<ChartSeries> Series = new();
    public double Gap = 150.0;
    public double Overlap;
    public List<long> Axes = new();
    public bool Markers;
    public bool VaryColors;
    public double Hole = 50.0;
    public double FirstAngle;
    public ChartLabels? Labels;
    public bool Stacked => Grouping == "stacked" || Grouping == "percentStacked";
}

internal sealed class ChartAxis
{
    public long Id;
    public bool IsCategory = true;
    public bool Deleted;
    public string Position = "b";
    public bool Reversed;
    public double? Min, Max, Major;
    public bool Gridlines;
    public SlideStyle.RGBA? GridColor;
    public double GridWidth = 9525.0;
    public SlideStyle.RGBA? LineColor;
    public double LineWidth = 9525.0;
    public bool LineVisible;
    /// Чи є в осі своє оформлення (`c:spPr`): без нього PowerPoint малює лінію горизонтальної осі точкової діаграми.
    public bool HasShapeProperties;
    public string? Format;
    public bool SourceLinked = true;
    public string? Title;
    public double? TitleSize;
    public double? LabelSize;
    public SlideStyle.RGBA? LabelColor;
    public bool LabelsHidden;
    public bool LabelsLow;
    public long CrossAx;
    public string CrossBetween = "between";
}

internal sealed record AxisScale(double Min, double Max, double Step, List<double> Ticks)
{
    public double Fraction(double value) => Max > Min ? (value - Min) / (Max - Min) : 0;
}

internal sealed class ChartTextProps
{
    public double? Size;
    public bool? Bold;
    public SlideStyle.RGBA? Color;
    public string? Font;
}

public sealed partial class PPTXDocument
{
    // ── Числа ───────────────────────────────────────────────────────────────

    /// `%.10g` Swift: десять значущих цифр, експонента — малою «e».
    private static string G10(double number) => number.ToString("G10", CultureInfo.InvariantCulture).Replace("E", "e");

    /// Число за кодом формату Excel: `General`, `0.00`, `#,##0`, `0%`, `0" шт."`. Дат і умов у квадратних дужках немає.
    internal static string FormatNumber(double value, string? rawCode)
    {
        var code = string.IsNullOrEmpty(rawCode) ? "General" : rawCode;
        static string General(double number)
        {
            if (number == Math.Round(number, MidpointRounding.AwayFromZero) && Math.Abs(number) < 1e15)
                return number.ToString("F0", CultureInfo.InvariantCulture);
            var text = G10(number);
            if (text.Contains('e')) return text;
            if (text.Contains('.'))
            {
                while (text.EndsWith('0')) text = text[..^1];
                if (text.EndsWith('.')) text = text[..^1];
            }
            return text;
        }
        if (code == "General" || code.ToLowerInvariant() == "standard") return General(value);
        // Секції: `додатні;від'ємні;нуль`.
        var sections = code.Split(';');
        var section = sections[0];
        var number = value;
        var minus = "";
        if (value < 0)
        {
            if (sections.Length > 1) { section = sections[1]; number = -value; }
            else { number = -value; minus = "-"; }
        }
        else if (value == 0 && sections.Length > 2) section = sections[2];
        // Розбираємо: літерали (в лапках, після `\`, символи валюти), цифрова частина (`0#?,.`) і `%`.
        string prefix = "", suffix = "", core = "";
        var percent = false;
        var quoted = false;
        var escaped = false;
        bool coreStarted = false, coreEnded = false;
        string? bracket = null;
        foreach (var character in SwiftText.Characters(section))
        {
            // `[$₴-422]` — грошова одиниця (лишаємо знак), решта в квадратних дужках (колір, умова) ігнорується.
            if (bracket is { } open)
            {
                if (character == "]")
                {
                    if (open.StartsWith('$'))
                    {
                        var symbol = string.Concat(SwiftText.Characters(open).Skip(1).TakeWhile(c => c != "-"));
                        if (coreStarted) { suffix += symbol; coreEnded = true; } else prefix += symbol;
                    }
                    bracket = null;
                }
                else bracket = open + character;
                continue;
            }
            if (character == "[" && !quoted && !escaped) { bracket = ""; continue; }
            if (escaped)
            {
                if (coreEnded || (coreStarted && core.Length > 0)) suffix += character; else prefix += character;
                escaped = false;
                continue;
            }
            if (character == "\\") { escaped = true; continue; }
            if (character == "\"") { quoted = !quoted; continue; }
            if (quoted)
            {
                if (coreStarted) { suffix += character; coreEnded = true; } else prefix += character;
                continue;
            }
            switch (character)
            {
                case "0":
                case "#":
                case "?":
                case ".":
                case ",":
                    if (coreEnded) suffix += character; else { core += character; coreStarted = true; }
                    break;
                case "%":
                    percent = true;
                    if (coreStarted) { suffix += "%"; coreEnded = true; } else prefix += "%";
                    break;
                case "_":
                case "*":
                    break;
                default:
                    if (coreStarted) { coreEnded = true; suffix += character; } else prefix += character;
                    break;
            }
        }
        if (core.Length == 0) return minus + prefix + General(number) + suffix;
        if (percent) number *= 100;
        var fractional = core.Contains('.') ? core.Split('.')[^1] : "";
        var decimals = core.Contains('.') ? fractional.Count(c => c is '0' or '#' or '?') : 0;
        var optional = core.Contains('.') ? fractional.Count(c => c == '#') : 0;
        var formatted = number.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        if (optional > 0 && formatted.Contains('.'))
        {
            var removable = optional;
            while (removable > 0 && formatted.EndsWith('0')) { formatted = formatted[..^1]; removable--; }
            if (formatted.EndsWith('.')) formatted = formatted[..^1];
        }
        if (core.Contains(','))
        {
            var parts = formatted.Split('.');
            var whole = parts[0];
            var grouped = "";
            while (whole.Length > 3)
            {
                grouped = "," + whole[^3..] + grouped;
                whole = whole[..^3];
            }
            formatted = whole + grouped + (parts.Length > 1 ? "." + parts[1] : "");
        }
        return minus + prefix + formatted + suffix;
    }

    // ── Розбір ──────────────────────────────────────────────────────────────

    private static long? ParseLong(string? text) =>
        !string.IsNullOrEmpty(text) && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    private SlideStyle.RGBA? ChartColor(XmlElement? properties, string name) =>
        properties?.Child(name) is { } solid ? ColorOf(solid, theme) : null;

    /// Заливка з `c:spPr`: (колір, «без заливки»); перехід кольору → перша зупинка.
    private (SlideStyle.RGBA? Color, bool None) ChartFill(XmlElement? shapeProperties)
    {
        if (shapeProperties == null) return (null, false);
        if (shapeProperties.Child("noFill") != null) return (null, true);
        if (ChartColor(shapeProperties, "solidFill") is { } color) return (color, false);
        if (GradientIn(shapeProperties, theme) is { } gradient && gradient.Stops.Count > 0) return (gradient.Stops[0].Color, false);
        return (null, false);
    }

    private (SlideStyle.RGBA? Color, bool None, double? Width) ChartLine(XmlElement? shapeProperties)
    {
        if (shapeProperties?.Child("ln") is not { } line) return (null, false, null);
        var width = SwiftText.ParseDouble(line.Attr("w"));
        if (line.Child("noFill") != null) return (null, true, width);
        return (ChartColor(line, "solidFill"), false, width);
    }

    private ChartTextProps ChartText(XmlElement? holder)
    {
        var result = new ChartTextProps();
        if (holder == null) return result;
        var properties = holder.Descendants("defRPr").FirstOrDefault() ?? holder.Descendants("rPr").FirstOrDefault();
        if (properties == null) return result;
        result.Size = SwiftText.ParseDouble(properties.Attr("sz")) is { } size ? size / 100 : null;
        if (properties.Attr("b") is { } bold) result.Bold = bold == "1" || bold == "true";
        result.Color = ChartColor(properties, "solidFill");
        if (properties.Child("latin")?.Attr("typeface") is { Length: > 0 } latin) result.Font = ResolvedFont(latin);
        return result;
    }

    /// Текст `c:tx/c:rich` (або `a:p` напряму): абзаци через пробіл; перший `rPr` дає кегль, товщину й колір.
    private (string Text, ChartTextProps Props)? RichText(XmlElement? holder)
    {
        if (holder?.Descendants("rich").FirstOrDefault() is not { } rich) return null;
        var lines = new List<string>();
        var props = ChartText(rich);
        foreach (var paragraph in rich.Elements().Where(e => e.LocalName == "p"))
        {
            var line = "";
            foreach (var run in paragraph.Elements().Where(e => e.LocalName is "r" or "fld"))
            {
                line += run.Child("t")?.InnerText ?? "";
                if (run.Child("rPr") is { } rPr)
                {
                    if (SwiftText.ParseDouble(rPr.Attr("sz")) is { } size) props.Size = size / 100;
                    if (rPr.Attr("b") is { } bold) props.Bold = bold == "1" || bold == "true";
                    if (ChartColor(rPr, "solidFill") is { } color) props.Color = color;
                }
            }
            if (line.Length > 0) lines.Add(line);
        }
        if (lines.Count == 0) return null;
        return (string.Join(" ", lines), props);
    }

    private (Dictionary<long, string> Points, long Count, string? Format) Cache(XmlElement? holder)
    {
        var points = new Dictionary<long, string>();
        if (holder == null) return (points, 0, null);
        var node = holder.Descendants("strCache").FirstOrDefault() ?? holder.Descendants("numCache").FirstOrDefault();
        if (node == null && holder.Descendants("lvl").FirstOrDefault() is { } level) node = level;
        if (node == null)
        {
            // `c:tx/c:v` — текст без посилання.
            if (holder.Child("v") is { } value)
            {
                points[0] = value.InnerText;
                return (points, 1, null);
            }
            return (points, 0, null);
        }
        foreach (var point in node.Elements().Where(e => e.LocalName == "pt"))
            if (ParseLong(point.Attr("idx")) is { } index) points[index] = point.Child("v")?.InnerText ?? "";
        var last = points.Count > 0 ? points.Keys.Max() : -1;
        var count = ParseLong(node.Child("ptCount")?.Attr("val")) ?? last + 1;
        return (points, Math.Max(count, last + 1), node.Child("formatCode")?.InnerText);
    }

    private ChartLabels? ReadLabels(XmlElement? element)
    {
        if (element == null) return null;
        var labels = new ChartLabels();
        bool On(string name)
        {
            if (element.Child(name) is not { } node) return false;
            var value = node.Attr("val") ?? "1";
            return value == "1" || value == "true";
        }
        labels.Deleted = On("delete");
        labels.Value = On("showVal");
        labels.Percent = On("showPercent");
        labels.Category = On("showCatName");
        labels.Series = On("showSerName");
        labels.Position = element.Child("dLblPos")?.Attr("val");
        var props = ChartText(element.Child("txPr"));
        labels.Size = props.Size;
        labels.Color = props.Color;
        labels.Bold = props.Bold ?? false;
        if (element.Child("numFmt") is { } format && format.Attr("sourceLinked") != "1") labels.Format = format.Attr("formatCode");
        if (element.Child("separator")?.InnerText is { Length: > 0 } separator) labels.Separator = separator;
        return labels;
    }

    private ChartSeries ReadSeries(XmlElement element, string kind)
    {
        var series = new ChartSeries { Index = ParseLong(element.Child("idx")?.Attr("val")) ?? 0 };
        if (element.Child("tx") is { } name) series.Name = Cache(name).Points.TryGetValue(0, out var found) ? found : "";
        var categoryHolder = element.Child("cat") ?? element.Child("xVal");
        var categories = Cache(categoryHolder);
        var numeric = categoryHolder != null && categoryHolder.Descendants("numCache").Count > 0;
        for (long index = 0; index < categories.Count; index++)
        {
            var raw = categories.Points.TryGetValue(index, out var text) ? text : "";
            series.Categories.Add(numeric && SwiftText.ParseDouble(raw) is { } number ? FormatNumber(number, categories.Format) : raw);
        }
        var values = Cache(element.Child("val") ?? element.Child("yVal"));
        for (long index = 0; index < values.Count; index++)
            series.Values.Add(values.Points.TryGetValue(index, out var text) ? SwiftText.ParseDouble(text) : null);
        series.Format = values.Format ?? "General";
        if (kind == "scatter")
        {
            var xs = Cache(element.Child("xVal"));
            for (long index = 0; index < xs.Count; index++)
                series.XValues.Add(xs.Points.TryGetValue(index, out var text) ? SwiftText.ParseDouble(text) : null);
        }
        var shapeProperties = element.Child("spPr");
        var fill = ChartFill(shapeProperties);
        series.Fill = fill.Color;
        series.NoFill = fill.None;
        var line = ChartLine(shapeProperties);
        series.Line = line.Color;
        series.NoLine = line.None;
        series.LineWidth = line.Width;
        foreach (var point in element.Elements().Where(e => e.LocalName == "dPt"))
        {
            if (ParseLong(point.Child("idx")?.Attr("val")) is not { } index) continue;
            var pointFill = ChartFill(point.Child("spPr"));
            if ((pointFill.Color ?? ChartLine(point.Child("spPr")).Color) is { } color) series.PointFills[index] = color;
        }
        if (element.Child("marker") is { } marker)
        {
            series.Marker = marker.Child("symbol")?.Attr("val");
            if (SwiftText.ParseDouble(marker.Child("size")?.Attr("val")) is { } size) series.MarkerSize = size;
            series.MarkerFill = ChartFill(marker.Child("spPr")).Color ?? ChartLine(marker.Child("spPr")).Color;
        }
        if (element.Child("smooth") is { } smooth) series.Smooth = (smooth.Attr("val") ?? "1") != "0";
        series.Labels = ReadLabels(element.Child("dLbls"));
        return series;
    }

    private List<ChartGroup> ReadGroups(XmlElement plot)
    {
        var groups = new List<ChartGroup>();
        foreach (var element in plot.Elements().Where(e => e.LocalName.EndsWith("Chart", StringComparison.Ordinal)))
        {
            var group = new ChartGroup();
            switch (element.LocalName)
            {
                case "barChart": case "bar3DChart": group.Kind = "bar"; break;
                case "lineChart": case "line3DChart": case "stockChart": group.Kind = "line"; break;
                case "areaChart": case "area3DChart": group.Kind = "area"; break;
                case "pieChart": case "pie3DChart": case "ofPieChart": group.Kind = "pie"; break;
                case "doughnutChart": group.Kind = "doughnut"; break;
                case "scatterChart": case "bubbleChart": group.Kind = "scatter"; break;
                default: continue;
            }
            group.Horizontal = element.Child("barDir")?.Attr("val") == "bar";
            group.Grouping = element.Child("grouping")?.Attr("val") ?? (group.Kind == "bar" ? "clustered" : "standard");
            group.Gap = SwiftText.ParseDouble(element.Child("gapWidth")?.Attr("val") ?? "") ?? 150;
            group.Overlap = SwiftText.ParseDouble(element.Child("overlap")?.Attr("val") ?? "") ?? 0;
            group.Axes = element.Elements().Where(e => e.LocalName == "axId").Select(e => ParseLong(e.Attr("val"))).Where(v => v != null).Select(v => v!.Value).ToList();
            group.Markers = (element.Child("marker")?.Attr("val") ?? "0") != "0";
            group.VaryColors = element.Child("varyColors") is { } vary
                ? (vary.Attr("val") ?? "1") != "0"
                : group.Kind is "pie" or "doughnut";
            group.Hole = SwiftText.ParseDouble(element.Child("holeSize")?.Attr("val") ?? "") ?? 50;
            group.FirstAngle = SwiftText.ParseDouble(element.Child("firstSliceAng")?.Attr("val") ?? "") ?? 0;
            group.Labels = ReadLabels(element.Child("dLbls"));
            group.Series = element.Elements().Where(e => e.LocalName == "ser").Select(e => ReadSeries(e, group.Kind)).ToList();
            if (group.Stacked) group.Overlap = 100;
            groups.Add(group);
        }
        return groups;
    }

    private Dictionary<long, ChartAxis> ReadAxes(XmlElement plot)
    {
        var axes = new Dictionary<long, ChartAxis>();
        foreach (var element in plot.Elements().Where(e => e.LocalName is "catAx" or "dateAx" or "valAx" or "serAx"))
        {
            var axis = new ChartAxis
            {
                Id = ParseLong(element.Child("axId")?.Attr("val")) ?? 0,
                IsCategory = element.LocalName != "valAx",
            };
            axis.Deleted = (element.Child("delete")?.Attr("val") ?? "0") == "1";
            axis.Position = element.Child("axPos")?.Attr("val") ?? (axis.IsCategory ? "b" : "l");
            var scaling = element.Child("scaling");
            axis.Reversed = scaling?.Child("orientation")?.Attr("val") == "maxMin";
            axis.Min = SwiftText.ParseDouble(scaling?.Child("min")?.Attr("val"));
            axis.Max = SwiftText.ParseDouble(scaling?.Child("max")?.Attr("val"));
            axis.Major = SwiftText.ParseDouble(element.Child("majorUnit")?.Attr("val"));
            if (element.Child("majorGridlines") is { } grid)
            {
                axis.Gridlines = true;
                var line = ChartLine(grid.Child("spPr"));
                axis.GridColor = line.Color;
                if (line.Width is { } width) axis.GridWidth = width;
                if (line.None) axis.Gridlines = false;
            }
            if (element.Child("spPr") is { } shapeProperties)
            {
                axis.HasShapeProperties = true;
                var line = ChartLine(shapeProperties);
                axis.LineVisible = !line.None && line.Color != null;
                axis.LineColor = line.Color;
                if (line.Width is { } width) axis.LineWidth = width;
            }
            else
            {
                // Без свого оформлення PowerPoint малює вісь категорій тонкою лінією.
                axis.LineVisible = axis.IsCategory;
            }
            if (element.Child("numFmt") is { } format)
            {
                axis.Format = format.Attr("formatCode");
                axis.SourceLinked = format.Attr("sourceLinked") == "1";
            }
            if (element.Child("title") is { } title && RichText(title) is { } rich)
            {
                axis.Title = rich.Text;
                axis.TitleSize = rich.Props.Size;
            }
            var props = ChartText(element.Child("txPr"));
            axis.LabelSize = props.Size;
            axis.LabelColor = props.Color;
            var labelPosition = element.Child("tickLblPos")?.Attr("val");
            axis.LabelsHidden = labelPosition == "none";
            axis.LabelsLow = labelPosition == "low";
            axis.CrossAx = ParseLong(element.Child("crossAx")?.Attr("val")) ?? 0;
            axis.CrossBetween = element.Child("crossBetween")?.Attr("val") ?? "between";
            axes[axis.Id] = axis;
        }
        return axes;
    }

    // ── Вхід ────────────────────────────────────────────────────────────────

    private void BuildChart(string part, GraphicBuilder b)
    {
        if (Text(part) is not { } text || ParseXml(text)?.DocumentElement is not { } root
            || root.Child("chart") is not { } chart || chart.Child("plotArea") is not { } plot) return;
        var groups = ReadGroups(plot);
        if (groups.Count == 0) return;
        var painter = new ChartPainter(this, b, groups, ReadAxes(plot));
        var baseProps = ChartText(root.Child("txPr"));
        painter.BaseSize = baseProps.Size ?? 18;
        painter.BaseColor = baseProps.Color ?? new SlideStyle.RGBA(0, 0, 0, 1);
        painter.Font = baseProps.Font ?? ResolvedFont("+mn-lt");

        // Область діаграми.
        var areaFill = ChartFill(root.Child("spPr")).Color;
        var areaLine = ChartLine(root.Child("spPr"));
        b.Rect(new RectD(0, 0, painter.Size.Width, painter.Size.Height), areaFill, areaLine.Color, areaLine.Width ?? 9525);
        var plotFill = ChartFill(plot.Child("spPr")).Color;

        // Заголовок: свій текст; порожній `c:title` — назва єдиного ряду (так робить PowerPoint).
        if (chart.Child("title") is { } title)
        {
            var rich = RichText(title);
            var single = groups.Count == 1 && groups[0].Series.Count == 1 ? groups[0].Series[0].Name : "";
            var titleText = rich?.Text ?? single;
            if (titleText.Length > 0)
            {
                painter.Title = titleText;
                painter.TitleSize = rich?.Props.Size ?? painter.BaseSize * 1.2;
                painter.TitleBold = rich?.Props.Bold ?? false;
                painter.TitleColor = rich?.Props.Color ?? painter.BaseColor;
            }
        }
        if (chart.Child("legend") is { } legend)
        {
            painter.LegendPosition = legend.Child("legendPos")?.Attr("val") ?? "r";
            var props = ChartText(legend.Child("txPr"));
            painter.LegendSize = props.Size ?? painter.BaseSize;
            painter.LegendColor = props.Color ?? painter.BaseColor;
            painter.HasLegend = true;
        }
        if (plot.Child("layout")?.Child("manualLayout") is { } manual)
        {
            double? Fraction(string name) => SwiftText.ParseDouble(manual.Child(name)?.Attr("val"));
            if (Fraction("x") is { } x && Fraction("y") is { } y && Fraction("w") is { } w && Fraction("h") is { } h && w > 0 && h > 0)
            {
                painter.ManualPlot = new RectD(x * painter.Size.Width, y * painter.Size.Height, w * painter.Size.Width, h * painter.Size.Height);
                painter.ManualIsInner = manual.Child("layoutTarget")?.Attr("val") != "outer";
            }
        }
        painter.PlotFill = plotFill;
        painter.Paint();
    }
}

// ── Малювання ───────────────────────────────────────────────────────────────

internal sealed class ChartPainter
{
    private readonly PPTXDocument document;
    private readonly GraphicBuilder builder;
    private readonly List<ChartGroup> groups;
    private readonly Dictionary<long, ChartAxis> axes;
    public double BaseSize = 18.0;
    public SlideStyle.RGBA BaseColor = new(0, 0, 0, 1);
    public string? Font;
    public string? Title;
    public double TitleSize = 18.0;
    public bool TitleBold;
    public SlideStyle.RGBA TitleColor = new(0, 0, 0, 1);
    public bool HasLegend;
    public string LegendPosition = "r";
    public double LegendSize = 18.0;
    public SlideStyle.RGBA LegendColor = new(0, 0, 0, 1);
    public RectD? ManualPlot;
    public bool ManualIsInner = true;
    public SlideStyle.RGBA? PlotFill;

    public SizeD Size => builder.Size;
    private double Pt => builder.Pt;

    public ChartPainter(PPTXDocument document, GraphicBuilder builder, List<ChartGroup> groups, Dictionary<long, ChartAxis> axes)
    {
        this.document = document;
        this.builder = builder;
        this.groups = groups;
        this.axes = axes;
    }

    private static RectD R(double x, double y, double width, double height) => new(x, y, width, height);
    private static PointD P(double x, double y) => new(x, y);

    private double Width(string text, double points) => SwiftText.CharacterCount(text) * points * Pt * 0.55;
    private static SlideStyle.RGBA Gray(double value) => new(value, value, value, 1);

    private ChartAxis? Axis(long? id) => id is { } key && axes.TryGetValue(key, out var found) ? found : null;

    private void Text(string text, RectD rect, double points, SlideStyle.RGBA color, bool bold = false,
                      string alignment = "center", string anchor = "center", double rotation = 0) =>
        builder.Label(text, rect, points, color, bold, alignment, anchor, rotation, Font);

    // ── Розкладка ───────────────────────────────────────────────────────────

    public void Paint()
    {
        var pad = 0.4 * BaseSize * Pt;
        var region = R(pad, pad, Size.Width - 2 * pad, Size.Height - 2 * pad);

        if (Title is { } title)
        {
            var height = TitleSize * Pt * 1.35;
            Text(title, R(region.X, region.Y, region.Width, height), TitleSize, TitleColor, TitleBold);
            var used = height + 0.35 * BaseSize * Pt;
            region = R(region.X, region.Y + used, region.Width, region.Height - used);
        }

        var entries = LegendEntries();
        RectD? legendRect = null;
        if (HasLegend && entries.Count > 0)
        {
            var rowHeight = LegendSize * Pt * 1.5;
            var swatch = LegendSize * Pt * 0.8;
            var gap = 0.5 * LegendSize * Pt;
            var widths = entries.Select(e => swatch + gap + Width(e.Name, LegendSize) + gap).ToList();
            switch (LegendPosition)
            {
                case "b":
                case "t":
                {
                    var total = widths.Sum();
                    legendRect = R(region.X + Math.Max(0, (region.Width - total) / 2),
                                   LegendPosition == "b" ? region.MaxY() - rowHeight : region.Y,
                                   Math.Min(total, region.Width), rowHeight);
                    var used = rowHeight + 0.3 * BaseSize * Pt;
                    region = R(region.X, LegendPosition == "b" ? region.Y : region.Y + used, region.Width, region.Height - used);
                    break;
                }
                default:
                {
                    var columnWidth = widths.Count > 0 ? widths.Max() : 0;
                    var total = rowHeight * entries.Count;
                    var left = LegendPosition == "l";
                    legendRect = R(left ? region.X : region.MaxX() - columnWidth,
                                   region.Y + Math.Max(0, (region.Height - total) / 2),
                                   columnWidth, Math.Min(total, region.Height));
                    var used = columnWidth + 0.5 * BaseSize * Pt;
                    region = R(left ? region.X + used : region.X, region.Y, region.Width - used, region.Height);
                    break;
                }
            }
        }
        if (ManualPlot is { } manual && !ManualIsInner) region = manual;

        var pieOnly = groups.All(g => g.Kind is "pie" or "doughnut");
        if (pieOnly)
        {
            var plot = ManualPlot ?? region;
            if (PlotFill is { } plotFill) builder.Rect(plot, plotFill);
            PaintPies(plot);
        }
        else
        {
            PaintCartesian(region);
        }
        if (legendRect is { } rect) PaintLegend(entries, rect);
    }

    private sealed record LegendEntry(string Name, SlideStyle.RGBA Color, bool Line, string? Marker);

    private List<LegendEntry> LegendEntries()
    {
        var result = new List<LegendEntry>();
        foreach (var group in groups)
        {
            if (group.Kind is "pie" or "doughnut" && group.Series.Count > 0)
            {
                var series = group.Series[0];
                var count = Math.Max(series.Values.Count, series.Categories.Count);
                for (var index = 0; index < count; index++)
                {
                    result.Add(new LegendEntry(index < series.Categories.Count ? series.Categories[index] : $"{index + 1}",
                                               series.PointFills.TryGetValue(index, out var fill) ? fill : document.Accent(index), false, null));
                }
            }
            else
            {
                foreach (var series in group.Series)
                {
                    var isLine = group.Kind is "line" or "scatter";
                    var color = SeriesColor(series, group, isLine);
                    result.Add(new LegendEntry(series.Name.Length == 0 ? $"Ряд {series.Index + 1}" : series.Name,
                                               color, isLine, MarkerSymbol(series, group)));
                }
            }
        }
        return result;
    }

    private void PaintLegend(List<LegendEntry> entries, RectD rect)
    {
        var rowHeight = LegendSize * Pt * 1.5;
        var swatch = LegendSize * Pt * 0.8;
        var gap = 0.5 * LegendSize * Pt;
        double x = rect.X, y = rect.Y;
        var horizontal = LegendPosition is "b" or "t";
        foreach (var entry in entries)
        {
            var textWidth = Width(entry.Name, LegendSize);
            var centerY = y + rowHeight / 2;
            if (entry.Line)
            {
                builder.Line(P(x, centerY), P(x + swatch, centerY), entry.Color, 2.25 * 12700);
                if (entry.Marker is { } marker && marker != "none")
                    DrawMarker(marker, P(x + swatch / 2, centerY), 5 * Pt, entry.Color);
            }
            else
            {
                builder.Rect(R(x, centerY - swatch / 2, swatch, swatch), entry.Color);
            }
            Text(entry.Name, R(x + swatch + gap, y, textWidth * 1.1 + gap, rowHeight), LegendSize, LegendColor, alignment: "left");
            if (horizontal) x += swatch + gap + textWidth + gap; else y += rowHeight;
        }
    }

    // ── Кольори й маркери ───────────────────────────────────────────────────

    private SlideStyle.RGBA SeriesColor(ChartSeries series, ChartGroup group, bool line)
    {
        if (line) return series.Line ?? series.Fill ?? document.Accent((int)series.Index);
        return series.Fill ?? series.Line ?? document.Accent((int)series.Index);
    }

    private static readonly string[] AutoMarkers = { "diamond", "square", "triangle", "circle" };

    private static string? MarkerSymbol(ChartSeries series, ChartGroup group)
    {
        if (group.Kind is not ("line" or "scatter")) return null;
        if (series.Marker is { } marker) return marker == "auto" ? AutoMarkers[(int)(series.Index % 4)] : marker;
        if (group.Kind == "scatter") return AutoMarkers[(int)(series.Index % 4)];
        return group.Markers ? AutoMarkers[(int)(series.Index % 4)] : "none";
    }

    private void DrawMarker(string symbol, PointD point, double extent, SlideStyle.RGBA color, SlideStyle.RGBA? edge = null)
    {
        var half = extent / 2;
        var box = R(point.X - half, point.Y - half, extent, extent);
        switch (symbol)
        {
            case "square":
                builder.Rect(box, color, edge, 9525);
                break;
            case "diamond":
                builder.Polygon(new List<PointD> { P(point.X, point.Y - half), P(point.X + half, point.Y), P(point.X, point.Y + half), P(point.X - half, point.Y) },
                                true, color, edge, 9525);
                break;
            case "triangle":
                builder.Polygon(new List<PointD> { P(point.X, point.Y - half), P(point.X + half, point.Y + half), P(point.X - half, point.Y + half) },
                                true, color, edge, 9525);
                break;
            case "none":
                break;
            default:
                builder.Rect(box, color, edge, 9525, PPTXDocument.Outline.Ellipse);
                break;
        }
    }

    // ── Шкала ───────────────────────────────────────────────────────────────

    private static double NiceStep(double raw)
    {
        if (!(raw > 0) || !double.IsFinite(raw)) return 1;
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var fraction = raw / power;
        double factor = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
        return factor * power;
    }

    private static AxisScale MakeScale(double low, double high, ChartAxis? axis, int maxTicks, bool zeroBased, bool percent)
    {
        if (percent)
        {
            var percentStep = axis?.Major ?? (maxTicks >= 9 ? 0.1 : 0.2);
            var percentTicks = new List<double>();
            for (var i = 0; i * percentStep <= 1.0 + 1e-9; i++) percentTicks.Add(i * percentStep);
            return new AxisScale(0, 1, percentStep, percentTicks);
        }
        double lo = low, hi = high;
        var includeZero = zeroBased;
        if (!includeZero && lo > 0 && lo <= hi * 5 / 6) includeZero = true;
        if (includeZero) { lo = Math.Min(lo, 0); hi = Math.Max(hi, 0); }
        if (hi <= lo) hi = lo + 1;
        var span = hi - lo;
        var step = axis?.Major ?? NiceStep(span / Math.Max(1, maxTicks));
        double maximum;
        if (axis?.Max is { } fixedMax) maximum = fixedMax;
        else if (hi <= 0) maximum = 0;
        else maximum = Math.Ceiling((hi + 0.05 * span) / step - 1e-9) * step;
        double minimum;
        if (axis?.Min is { } fixedMin) minimum = fixedMin;
        else if (lo >= 0 && includeZero) minimum = 0;
        else minimum = Math.Floor((lo - 0.05 * span) / step + 1e-9) * step;
        if (maximum <= minimum) maximum = minimum + step;
        var ticks = new List<double>();
        var value = minimum;
        var guardCount = 0;
        while (value <= maximum + step * 1e-6 && guardCount < 200)
        {
            ticks.Add(Math.Round(value * 1e9, MidpointRounding.AwayFromZero) / 1e9);
            value += step;
            guardCount++;
        }
        return new AxisScale(minimum, maximum, step, ticks);
    }

    // ── Осі й область побудови ──────────────────────────────────────────────

    /// Потрібні значення ряду шкали: мін/макс за даними групи (зі складанням у стопку).
    private static (double Low, double High)? DataRange(IEnumerable<ChartGroup> list)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var group in list)
        {
            if (group.Kind == "scatter")
            {
                foreach (var series in group.Series)
                    foreach (var v in series.Values)
                        if (v is { } value) { low = Math.Min(low, value); high = Math.Max(high, value); }
                continue;
            }
            var count = group.Series.Count > 0 ? group.Series.Max(s => s.Values.Count) : 0;
            if (group.Stacked)
            {
                for (var index = 0; index < count; index++)
                {
                    double positive = 0, negative = 0;
                    foreach (var series in group.Series)
                        if (index < series.Values.Count && series.Values[index] is { } v)
                        {
                            if (v >= 0) positive += v; else negative += v;
                        }
                    low = Math.Min(low, negative);
                    high = Math.Max(high, positive);
                }
            }
            else
            {
                foreach (var series in group.Series)
                    foreach (var v in series.Values)
                        if (v is { } value) { low = Math.Min(low, value); high = Math.Max(high, value); }
            }
        }
        return low <= high ? (low, high) : null;
    }

    private void PaintCartesian(RectD region)
    {
        var primary = groups.Where(g => g.Kind is not ("pie" or "doughnut")).ToList();
        if (primary.Count == 0) return;
        var first = primary[0];
        var horizontal = first.Horizontal && first.Kind == "bar";
        var isScatter = first.Kind == "scatter";

        // Осі: перша пара — основні, друга вісь значень (якщо є) — допоміжна.
        var valueAxisIDs = new List<long>();
        long? categoryAxisID = null;
        foreach (var group in primary)
        {
            foreach (var id in group.Axes)
            {
                if (Axis(id) is not { } axis) continue;
                if (!axis.IsCategory && !isScatter) { if (!valueAxisIDs.Contains(id)) valueAxisIDs.Add(id); }
                else if (axis.IsCategory && categoryAxisID == null) categoryAxisID = id;
                else if (isScatter && !valueAxisIDs.Contains(id)) valueAxisIDs.Add(id);
            }
        }
        // Кожна вісь значень — свої групи.
        List<ChartGroup> GroupsFor(long id) => primary.Where(g => g.Axes.Contains(id)).ToList();

        var percent = first.Grouping == "percentStacked";
        // У точковій діаграмі горизонтальна вісь — теж вісь значень (перша); її підписи — числа шкали X.
        var categoryAxis = isScatter ? (valueAxisIDs.Count > 0 ? Axis(valueAxisIDs[0]) : null) : Axis(categoryAxisID);
        var categoryCount = isScatter ? 0 : primary.SelectMany(g => g.Series).Select(s => Math.Max(s.Categories.Count, s.Values.Count)).DefaultIfEmpty(0).Max();
        var categories = primary.SelectMany(g => g.Series).FirstOrDefault(s => s.Categories.Count > 0)?.Categories
                         ?? Enumerable.Range(0, categoryCount).Select(i => $"{i + 1}").ToList();

        // Попередня шкала (для ширини підписів): за приблизним розміром області.
        var nominalExtent = horizontal ? region.Width * 0.7 : region.Height * 0.7;
        var scales = new Dictionary<long, AxisScale>();
        AxisScale? scatterX = null;
        for (var order = 0; order < valueAxisIDs.Count; order++)
        {
            var id = valueAxisIDs[order];
            var axis = Axis(id);
            var labelSize = axis?.LabelSize ?? BaseSize;
            var ticks = Math.Max(3, Math.Min(10, (int)(nominalExtent / (labelSize * Pt * 2.2))));
            var dataGroups = isScatter ? primary : GroupsFor(id);
            if (isScatter && order == 0)
            {
                // Точкова діаграма: перша вісь значень — X (за xVal), друга — Y.
                double low = double.PositiveInfinity, high = double.NegativeInfinity;
                foreach (var series in primary.SelectMany(g => g.Series))
                    foreach (var v in series.XValues)
                        if (v is { } value) { low = Math.Min(low, value); high = Math.Max(high, value); }
                if (low <= high) scatterX = MakeScale(low, high, axis, ticks, false, false);
                continue;
            }
            if (DataRange(dataGroups.Count == 0 ? primary : dataGroups) is not { } range) continue;
            var zeroBased = primary.Any(g => g.Kind is "bar" or "area");
            scales[id] = MakeScale(range.Low, range.High, axis, ticks, zeroBased, percent && !isScatter);
        }
        long? mainKey = isScatter ? (valueAxisIDs.Count > 1 ? valueAxisIDs[1] : valueAxisIDs.Count > 0 ? valueAxisIDs[0] : null)
                                  : (valueAxisIDs.Count > 0 ? valueAxisIDs[0] : null);
        if (mainKey is not { } mainID || !scales.TryGetValue(mainID, out var mainScale)) return;
        var mainAxis = Axis(mainID);
        long? secondID = isScatter ? null : (valueAxisIDs.Count > 1 ? valueAxisIDs[1] : null);
        var secondScale = secondID is { } secondKey && scales.TryGetValue(secondKey, out var foundSecond) ? foundSecond : null;

        string FormatFor(ChartAxis? axis, List<ChartGroup> group, bool isPercent)
        {
            if (isPercent) return "0%";
            if (axis != null && !axis.SourceLinked && axis.Format is { } code) return code;
            return group.FirstOrDefault()?.Series.FirstOrDefault()?.Format ?? "General";
        }
        var mainGroups = GroupsFor(mainID);
        var mainFormat = FormatFor(mainAxis, mainGroups.Count == 0 ? primary : mainGroups, percent);

        // Поля під підписи осей.
        var valueLabelSize = mainAxis?.LabelSize ?? BaseSize;
        var categoryLabelSize = categoryAxis?.LabelSize ?? mainAxis?.LabelSize ?? BaseSize;
        var valueLabels = mainScale.Ticks.Select(t => PPTXDocument.FormatNumber(t, mainFormat)).ToList();
        var showValueLabels = !(mainAxis?.Deleted ?? false) && !(mainAxis?.LabelsHidden ?? false);
        var showCategoryLabels = !isScatter && !(categoryAxis?.Deleted ?? false) && !(categoryAxis?.LabelsHidden ?? false);
        var showXLabels = isScatter && scatterX != null && !(categoryAxis?.Deleted ?? false) && !(categoryAxis?.LabelsHidden ?? false);
        var xFormat = (categoryAxis != null && !categoryAxis.SourceLinked ? categoryAxis.Format : null) ?? "General";
        var xLabels = scatterX?.Ticks.Select(t => PPTXDocument.FormatNumber(t, xFormat)).ToList() ?? new List<string>();
        var valueLabelWidth = showValueLabels ? (valueLabels.Count > 0 ? valueLabels.Max(l => Width(l, valueLabelSize)) : 0) + 0.5 * valueLabelSize * Pt : 0;
        var valueTitleSize = mainAxis?.TitleSize ?? BaseSize;
        var valueTitle = mainAxis?.Title;
        var valueTitleSpace = valueTitle == null ? 0.0 : valueTitleSize * Pt * 1.6;
        var categoryAxisTitle = categoryAxis?.Title;
        var categoryTitleSize = categoryAxis?.TitleSize ?? BaseSize;
        var categoryTitleSpace = categoryAxisTitle == null ? 0.0 : categoryTitleSize * Pt * 1.6;
        var rightSpace = (secondScale != null ? (secondScale.Ticks.Count > 0 ? secondScale.Ticks.Max(t => Width(PPTXDocument.FormatNumber(t, null), valueLabelSize)) : 0) + 0.5 * valueLabelSize * Pt : 0)
                         + 0.5 * BaseSize * Pt;

        RectD inner;
        var categoryLines = 1;
        var categorySkip = 1;
        if (ManualPlot is { } manualPlot && ManualIsInner)
        {
            inner = manualPlot;
        }
        else
        {
            // Підписи категорій: по рядках у слоті, або через один, якщо не влізають.
            var maxLabel = categories.Count > 0 ? categories.Max(c => Width(c, categoryLabelSize)) : 0;
            var categoryLabelSpace = 0.0;
            if (showXLabels) categoryLabelSpace = categoryLabelSize * Pt * 1.25 + 0.5 * categoryLabelSize * Pt;
            if (showCategoryLabels)
            {
                if (horizontal)
                {
                    categoryLabelSpace = Math.Min(maxLabel * 1.05, region.Width * 0.35) + 0.5 * categoryLabelSize * Pt;
                }
                else
                {
                    var slotWidth = (region.Width - valueLabelWidth - valueTitleSpace - rightSpace) / Math.Max(1, categoryCount);
                    categoryLines = Math.Max(1, (int)Math.Ceiling(maxLabel * 1.05 / Math.Max(slotWidth, 1)));
                    if (categoryLines > 2)
                    {
                        categorySkip = Math.Max(1, (int)Math.Ceiling(maxLabel * 1.15 / Math.Max(slotWidth, 1)));
                        categoryLines = 1;
                    }
                    categoryLabelSpace = categoryLines * categoryLabelSize * Pt * 1.25 + 0.5 * categoryLabelSize * Pt;
                }
            }
            if (horizontal)
            {
                // Горизонтальні смуги: підписи категорій ліворуч, значень унизу.
                var bottomSpace = (showValueLabels ? valueLabelSize * Pt * 1.25 + 0.5 * valueLabelSize * Pt : 0) + valueTitleSpace;
                inner = R(region.X + categoryLabelSpace + categoryTitleSpace, region.Y + 0.3 * BaseSize * Pt,
                          region.Width - categoryLabelSpace - categoryTitleSpace - rightSpace,
                          region.Height - bottomSpace - 0.3 * BaseSize * Pt);
            }
            else
            {
                inner = R(region.X + valueLabelWidth + valueTitleSpace, region.Y + 0.3 * BaseSize * Pt,
                          region.Width - valueLabelWidth - valueTitleSpace - rightSpace,
                          region.Height - categoryLabelSpace - categoryTitleSpace - 0.3 * BaseSize * Pt);
            }
        }
        if (!(inner.Width > 10) || !(inner.Height > 10)) return;
        if (PlotFill is { } plotFill) builder.Rect(inner, plotFill);

        var reversedCategories = categoryAxis?.Reversed ?? false;
        var reversedValues = mainAxis?.Reversed ?? false;

        // Відображення значень у місце.
        double ValuePosition(AxisScale scale, double value, bool reversed = false)
        {
            var fraction = scale.Fraction(value);
            if (reversed) fraction = 1 - fraction;
            return horizontal ? inner.X + fraction * inner.Width : inner.MaxY() - fraction * inner.Height;
        }
        AxisScale ScaleFor(ChartGroup group)
        {
            foreach (var id in group.Axes)
                if (scales.TryGetValue(id, out var found) && !(Axis(id)?.IsCategory ?? true)) return found;
            return mainScale;
        }
        var between = (Axis(valueAxisIDs.Count > 0 ? valueAxisIDs[0] : 0)?.CrossBetween ?? "between") == "between" || first.Kind == "bar";
        var slotCount = Math.Max(1, categoryCount);
        // Місце категорії вздовж її осі: (початок, довжина слота).
        (double Start, double Length) Slot(int index)
        {
            var order = reversedCategories ? slotCount - 1 - index : index;
            if (horizontal)
            {
                var length = inner.Height / slotCount;
                return (inner.MaxY() - (order + 1) * length, length);
            }
            var width = inner.Width / slotCount;
            return (inner.X + order * width, width);
        }
        double CategoryCenter(int index)
        {
            if (between || slotCount < 2)
            {
                var s = Slot(index);
                return s.Start + s.Length / 2;
            }
            var order = reversedCategories ? slotCount - 1 - index : index;
            var step = (horizontal ? inner.Height : inner.Width) / (slotCount - 1);
            return horizontal ? inner.MaxY() - order * step : inner.X + order * step;
        }

        // Сітка й осі значень.
        var gridColor = mainAxis?.GridColor ?? new SlideStyle.RGBA(0.851, 0.851, 0.851, 1);
        if (mainAxis?.Gridlines ?? false)
        {
            foreach (var tick in mainScale.Ticks)
            {
                var position = ValuePosition(mainScale, tick, reversedValues);
                if (horizontal) builder.Line(P(position, inner.Y), P(position, inner.MaxY()), gridColor, mainAxis?.GridWidth ?? 9525);
                else builder.Line(P(inner.X, position), P(inner.MaxX(), position), gridColor, mainAxis?.GridWidth ?? 9525);
            }
        }
        if (secondID is { } second && Axis(second) is { Gridlines: true } secondAxis && scales.TryGetValue(second, out var secondGrid)
            && mainAxis?.Gridlines != true)
        {
            foreach (var tick in secondGrid.Ticks)
            {
                var y = inner.MaxY() - secondGrid.Fraction(tick) * inner.Height;
                builder.Line(P(inner.X, y), P(inner.MaxX(), y), gridColor, secondAxis.GridWidth);
            }
        }

        // Точкова: сітка по X.
        if (isScatter && scatterX != null && categoryAxis is { Gridlines: true } xGrid)
        {
            foreach (var tick in scatterX.Ticks)
            {
                var x = inner.X + scatterX.Fraction(tick) * inner.Width;
                builder.Line(P(x, inner.Y), P(x, inner.MaxY()), xGrid.GridColor ?? gridColor, xGrid.GridWidth);
            }
        }

        // Ряди.
        foreach (var group in primary)
        {
            switch (group.Kind)
            {
                case "bar":
                    PaintBars(group, categories, categoryCount, inner, ScaleFor(group), Slot, horizontal, reversedValues, group.Grouping == "percentStacked");
                    break;
                case "line":
                case "area":
                    PaintLines(group, categoryCount, inner, ScaleFor(group), CategoryCenter, group.Kind == "area", group.Grouping == "percentStacked", reversedValues);
                    break;
                case "scatter":
                    if (scatterX != null) PaintScatter(group, inner, scatterX, mainScale);
                    break;
            }
        }

        // Лінії осей. Вісь категорій — на нулі шкали (у межах шкали).
        if (isScatter && categoryAxis is { } xAxis && !xAxis.Deleted && (xAxis.LineVisible || !xAxis.HasShapeProperties))
        {
            var zero = Math.Min(Math.Max(0, mainScale.Min), mainScale.Max);
            var y = ValuePosition(mainScale, zero, reversedValues);
            builder.Line(P(inner.X, y), P(inner.MaxX(), y), xAxis.LineColor ?? Gray(0.5), xAxis.LineWidth);
        }
        else if (categoryAxis is { LineVisible: true, Deleted: false } lineAxis)
        {
            var zero = Math.Min(Math.Max(0, mainScale.Min), mainScale.Max);
            var color = lineAxis.LineColor ?? Gray(0.5);
            if (horizontal)
            {
                var x = ValuePosition(mainScale, zero, reversedValues);
                builder.Line(P(x, inner.Y), P(x, inner.MaxY()), color, lineAxis.LineWidth);
            }
            else
            {
                var y = ValuePosition(mainScale, zero, reversedValues);
                builder.Line(P(inner.X, y), P(inner.MaxX(), y), color, lineAxis.LineWidth);
            }
        }
        if (mainAxis is { LineVisible: true, Deleted: false } && mainAxis.LineColor is { } mainLine)
        {
            if (horizontal) builder.Line(P(inner.X, inner.MaxY()), P(inner.MaxX(), inner.MaxY()), mainLine, mainAxis.LineWidth);
            else builder.Line(P(inner.X, inner.Y), P(inner.X, inner.MaxY()), mainLine, mainAxis.LineWidth);
        }

        // Підписи осей.
        var labelColorValue = mainAxis?.LabelColor ?? BaseColor;
        var labelColorCategory = categoryAxis?.LabelColor ?? BaseColor;
        if (showValueLabels)
        {
            for (var i = 0; i < Math.Min(mainScale.Ticks.Count, valueLabels.Count); i++)
            {
                var tick = mainScale.Ticks[i];
                var label = valueLabels[i];
                var position = ValuePosition(mainScale, tick, reversedValues);
                if (horizontal)
                {
                    var boxWidth = Width(label, valueLabelSize) * 1.2 + 4 * Pt;
                    Text(label, R(position - boxWidth / 2, inner.MaxY() + 0.25 * valueLabelSize * Pt, boxWidth, valueLabelSize * Pt * 1.3),
                         valueLabelSize, labelColorValue);
                }
                else
                {
                    var boxHeight = valueLabelSize * Pt * 1.3;
                    Text(label, R(inner.X - valueLabelWidth, position - boxHeight / 2, valueLabelWidth - 0.35 * valueLabelSize * Pt, boxHeight),
                         valueLabelSize, labelColorValue, alignment: "right");
                }
            }
        }
        if (secondScale != null && secondID is { } secondLabels && Axis(secondLabels) is { Deleted: false, LabelsHidden: false } labelAxis)
        {
            var secondFormat = FormatFor(labelAxis, GroupsFor(secondLabels), false);
            foreach (var tick in secondScale.Ticks)
            {
                var label = PPTXDocument.FormatNumber(tick, secondFormat);
                var y = inner.MaxY() - secondScale.Fraction(tick) * inner.Height;
                var boxHeight = (labelAxis.LabelSize ?? BaseSize) * Pt * 1.3;
                Text(label, R(inner.MaxX() + 0.35 * valueLabelSize * Pt, y - boxHeight / 2, rightSpace, boxHeight),
                     labelAxis.LabelSize ?? BaseSize, labelAxis.LabelColor ?? BaseColor, alignment: "left");
            }
        }
        if (showCategoryLabels)
        {
            for (var index = 0; index < categoryCount; index += categorySkip)
            {
                var label = index < categories.Count ? categories[index] : "";
                var place = Slot(index);
                if (horizontal)
                {
                    Text(label, R(region.X + categoryTitleSpace, place.Start, inner.X - region.X - categoryTitleSpace - 0.35 * categoryLabelSize * Pt, place.Length),
                         categoryLabelSize, labelColorCategory, alignment: "right");
                }
                else
                {
                    var center = CategoryCenter(index);
                    var boxWidth = place.Length * categorySkip;
                    Text(label, R(center - boxWidth / 2, inner.MaxY() + 0.3 * categoryLabelSize * Pt, boxWidth,
                                  categoryLines * categoryLabelSize * Pt * 1.25),
                         categoryLabelSize, labelColorCategory, anchor: "top");
                }
            }
        }
        if (showXLabels && scatterX != null)
        {
            for (var i = 0; i < Math.Min(scatterX.Ticks.Count, xLabels.Count); i++)
            {
                var x = inner.X + scatterX.Fraction(scatterX.Ticks[i]) * inner.Width;
                var boxWidth = Width(xLabels[i], categoryLabelSize) * 1.2 + 4 * Pt;
                Text(xLabels[i], R(x - boxWidth / 2, inner.MaxY() + 0.3 * categoryLabelSize * Pt, boxWidth, categoryLabelSize * Pt * 1.3),
                     categoryLabelSize, labelColorCategory);
            }
        }
        if (valueTitle != null)
        {
            var length = Math.Min(inner.Height, Width(valueTitle, valueTitleSize) * 1.2 + 10 * Pt);
            if (horizontal)
            {
                Text(valueTitle, R(inner.X, region.MaxY() - valueTitleSize * Pt * 1.4, inner.Width, valueTitleSize * Pt * 1.4), valueTitleSize, BaseColor);
            }
            else
            {
                var center = P(region.X + valueTitleSpace / 2, inner.MidY());
                Text(valueTitle, R(center.X - length / 2, center.Y - valueTitleSize * Pt * 0.7, length, valueTitleSize * Pt * 1.4),
                     valueTitleSize, BaseColor, rotation: -90);
            }
        }
        if (categoryAxisTitle != null)
        {
            if (horizontal)
            {
                var length = Math.Min(inner.Height, Width(categoryAxisTitle, categoryTitleSize) * 1.2 + 10 * Pt);
                var center = P(region.X + categoryTitleSpace / 2, inner.MidY());
                Text(categoryAxisTitle, R(center.X - length / 2, center.Y - categoryTitleSize * Pt * 0.7, length, categoryTitleSize * Pt * 1.4),
                     categoryTitleSize, BaseColor, rotation: -90);
            }
            else
            {
                Text(categoryAxisTitle, R(inner.X, region.MaxY() - categoryTitleSize * Pt * 1.4, inner.Width, categoryTitleSize * Pt * 1.4),
                     categoryTitleSize, BaseColor);
            }
        }
    }

    // ── Стовпці ─────────────────────────────────────────────────────────────

    private void PaintBars(ChartGroup group, List<string> categories, int count, RectD inner, AxisScale scale,
                           Func<int, (double Start, double Length)> slot, bool horizontal, bool reversedValues, bool percent)
    {
        var stacked = group.Stacked;
        var clusters = stacked ? 1 : Math.Max(1, group.Series.Count);
        var gap = group.Gap / 100;
        var overlap = stacked ? 1.0 : Math.Max(-1, Math.Min(1, group.Overlap / 100));
        var span = clusters - (clusters - 1) * overlap;
        var zero = Math.Min(Math.Max(0, scale.Min), scale.Max);

        double Position(double value)
        {
            var fraction = scale.Fraction(value);
            if (reversedValues) fraction = 1 - fraction;
            return horizontal ? inner.X + fraction * inner.Width : inner.MaxY() - fraction * inner.Height;
        }
        for (var index = 0; index < count; index++)
        {
            var place = slot(index);
            var barLength = place.Length / (span + gap);
            var groupStart = place.Start + (place.Length - barLength * span) / 2;
            double positive = 0, negative = 0;
            var total = group.Series.Aggregate(0.0, (sum, series) => index < series.Values.Count ? sum + Math.Abs(series.Values[index] ?? 0) : sum);
            for (var order = 0; order < group.Series.Count; order++)
            {
                var series = group.Series[order];
                if (index >= series.Values.Count || series.Values[index] is not { } raw) continue;
                var value = raw;
                if (percent) value = total > 0 ? raw / total : 0;
                double from = zero, to = value;
                if (stacked)
                {
                    if (value >= 0) { from = positive; positive += value; to = positive; }
                    else { from = negative; negative += value; to = negative; }
                }
                var start = groupStart + (stacked ? 0 : order * barLength * (1 - overlap));
                double p0 = Position(from), p1 = Position(to);
                var box = horizontal
                    ? R(Math.Min(p0, p1), start, Math.Abs(p1 - p0), barLength)
                    : R(start, Math.Min(p0, p1), barLength, Math.Abs(p1 - p0));
                var pointFill = series.PointFills.TryGetValue(index, out var own) ? own : (SlideStyle.RGBA?)null;
                SlideStyle.RGBA? color = series.NoFill ? null
                    : pointFill ?? (group.VaryColors && group.Series.Count == 1 ? document.Accent(index) : SeriesColor(series, group, false));
                var edge = series.NoLine ? null : series.Line;
                if (box.Width > 0 || box.Height > 0)
                {
                    builder.Rect(R(box.X, box.Y, Math.Max(box.Width, horizontal ? 0 : box.Width), Math.Max(box.Height, horizontal ? box.Height : 0)),
                                 color, edge, series.LineWidth ?? 9525);
                }
                // Підпис значення.
                var labels = series.Labels ?? group.Labels;
                if (labels is { Any: true })
                {
                    var shown = percent ? value : raw;
                    var parts = new List<string>();
                    if (labels.Category && index < categories.Count) parts.Add(categories[index]);
                    if (labels.Series) parts.Add(series.Name);
                    if (labels.Value || labels.Percent)
                    {
                        var code = labels.Format ?? (percent ? "0%" : series.Format);
                        parts.Add(PPTXDocument.FormatNumber(shown, code));
                    }
                    var label = string.Join(labels.Separator, parts);
                    var labelSize = labels.Size ?? BaseSize;
                    var boxWidth = Width(label, labelSize) * 1.2 + 4 * Pt;
                    var boxHeight = labelSize * Pt * 1.3;
                    var defaultPosition = stacked ? "ctr" : "outEnd";
                    var positionName = labels.Position ?? defaultPosition;
                    var isNegative = value < 0;
                    double centerX = box.MidX(), centerY = box.MidY();
                    var inside = false;
                    switch (positionName)
                    {
                        case "outEnd":
                            if (horizontal) centerX = isNegative ? box.X - boxWidth / 2 - 2 * Pt : box.MaxX() + boxWidth / 2 + 2 * Pt;
                            else centerY = isNegative ? box.MaxY() + boxHeight / 2 + 2 * Pt : box.Y - boxHeight / 2 - 2 * Pt;
                            break;
                        case "inEnd":
                            inside = true;
                            if (horizontal) centerX = isNegative ? box.X + boxWidth / 2 + 2 * Pt : box.MaxX() - boxWidth / 2 - 2 * Pt;
                            else centerY = isNegative ? box.MaxY() - boxHeight / 2 - 2 * Pt : box.Y + boxHeight / 2 + 2 * Pt;
                            break;
                        case "inBase":
                            inside = true;
                            if (horizontal) centerX = isNegative ? box.MaxX() - boxWidth / 2 - 2 * Pt : box.X + boxWidth / 2 + 2 * Pt;
                            else centerY = isNegative ? box.Y + boxHeight / 2 + 2 * Pt : box.MaxY() - boxHeight / 2 - 2 * Pt;
                            break;
                        default:
                            inside = true;
                            break;
                    }
                    var textColor = labels.Color ?? BaseColor;
                    if (labels.Color == null && inside && color is { } fillColor) textColor = Contrast(fillColor);
                    Text(label, R(centerX - boxWidth / 2, centerY - boxHeight / 2, boxWidth, boxHeight), labelSize, textColor, labels.Bold);
                }
            }
        }
    }

    /// Білий або чорний — що читається на цьому тлі.
    private static SlideStyle.RGBA Contrast(SlideStyle.RGBA color)
    {
        var luma = 0.299 * color.Red + 0.587 * color.Green + 0.114 * color.Blue;
        return luma < 0.55 ? new SlideStyle.RGBA(1, 1, 1, 1) : new SlideStyle.RGBA(0.1, 0.1, 0.1, 1);
    }

    // ── Лінії й області ─────────────────────────────────────────────────────

    /// Згладжена крива Катмулла — Рома через точки (8 кроків на відрізок).
    private static List<PointD> Smoothed(List<PointD> points)
    {
        if (points.Count <= 2) return points;
        var result = new List<PointD>();
        for (var index = 0; index < points.Count - 1; index++)
        {
            var p0 = points[Math.Max(0, index - 1)];
            var p1 = points[index];
            var p2 = points[index + 1];
            var p3 = points[Math.Min(points.Count - 1, index + 2)];
            for (var step = 0; step < 8; step++)
            {
                var t = step / 8.0;
                var t2 = t * t;
                var t3 = t2 * t;
                double Blend(double a, double b, double c, double d) =>
                    0.5 * ((2 * b) + (-a + c) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (-a + 3 * b - 3 * c + d) * t3);
                result.Add(P(Blend(p0.X, p1.X, p2.X, p3.X), Blend(p0.Y, p1.Y, p2.Y, p3.Y)));
            }
        }
        result.Add(points[^1]);
        return result;
    }

    private void PaintLines(ChartGroup group, int count, RectD inner, AxisScale scale, Func<int, double> center,
                            bool area, bool percent, bool reversedValues)
    {
        double Y(double value)
        {
            var fraction = scale.Fraction(value);
            if (reversedValues) fraction = 1 - fraction;
            return inner.MaxY() - fraction * inner.Height;
        }
        var floorValue = Math.Min(Math.Max(0, scale.Min), scale.Max);
        var lower = Enumerable.Repeat(floorValue, count).ToArray();
        var cumulative = new double[count];
        var markersToDraw = new List<(string Symbol, PointD Point, double Extent, SlideStyle.RGBA Color)>();
        var labelsToDraw = new List<(string Text, PointD Point, ChartLabels Labels)>();
        foreach (var series in group.Series)
        {
            var runs = new List<List<PointD>> { new() };
            var floors = new List<List<PointD>> { new() };
            for (var index = 0; index < count; index++)
            {
                if (index >= series.Values.Count || series.Values[index] is not { } raw)
                {
                    runs.Add(new List<PointD>());
                    floors.Add(new List<PointD>());
                    continue;
                }
                var value = raw;
                if (percent)
                {
                    var total = group.Series.Aggregate(0.0, (sum, other) => index < other.Values.Count ? sum + Math.Abs(other.Values[index] ?? 0) : sum);
                    value = total > 0 ? value / total : 0;
                }
                var baseValue = group.Stacked ? cumulative[index] : 0;
                if (group.Stacked) cumulative[index] += value;
                var top = baseValue + value;
                var point = P(center(index), Y(top));
                runs[^1].Add(point);
                floors[^1].Add(P(point.X, Y(group.Stacked ? lower[index] : floorValue)));
                var color = SeriesColor(series, group, true);
                if (!area && MarkerSymbol(series, group) is { } symbol && symbol != "none")
                    markersToDraw.Add((symbol, point, series.MarkerSize * Pt, series.MarkerFill ?? color));
                if ((series.Labels ?? group.Labels) is { Any: true } labels)
                {
                    var parts = new List<string>();
                    if (labels.Series) parts.Add(series.Name);
                    if (labels.Value) parts.Add(PPTXDocument.FormatNumber(value, labels.Format ?? (percent ? "0%" : series.Format)));
                    labelsToDraw.Add((string.Join(labels.Separator, parts), point, labels));
                }
            }
            var lineColor = SeriesColor(series, group, true);
            var widthEMU = series.LineWidth ?? (area ? 9525 : 28575);
            for (var runIndex = 0; runIndex < runs.Count; runIndex++)
            {
                var run = runs[runIndex];
                if (run.Count == 0) continue;
                var path = series.Smooth && !area ? Smoothed(run) : run;
                if (area)
                {
                    var floor = floors[runIndex];
                    var shape = path.Concat(Enumerable.Reverse(floor)).ToList();
                    builder.Polygon(shape, true, series.NoFill ? null : (series.Fill ?? document.Accent((int)series.Index)),
                                    series.NoLine || series.Line == null ? null : series.Line, widthEMU);
                }
                else if (!series.NoLine && run.Count >= 2)
                {
                    builder.Polygon(path, false, null, lineColor, widthEMU);
                }
            }
            if (group.Stacked) for (var index = 0; index < count; index++) lower[index] = cumulative[index];
        }
        foreach (var (symbol, point, extent, color) in markersToDraw)
            DrawMarker(symbol, point, extent, color, color);
        foreach (var (label, point, labels) in labelsToDraw)
        {
            if (label.Length == 0) continue;
            var labelSize = labels.Size ?? BaseSize;
            var boxWidth = Width(label, labelSize) * 1.2 + 4 * Pt;
            var boxHeight = labelSize * Pt * 1.3;
            double x = point.X, y = point.Y;
            switch (labels.Position ?? "r")
            {
                case "t": y -= boxHeight / 2 + 4 * Pt; break;
                case "b": y += boxHeight / 2 + 4 * Pt; break;
                case "l": x -= boxWidth / 2 + 4 * Pt; break;
                case "ctr": break;
                default: x += boxWidth / 2 + 4 * Pt; break;
            }
            Text(label, R(x - boxWidth / 2, y - boxHeight / 2, boxWidth, boxHeight), labelSize, labels.Color ?? BaseColor, labels.Bold);
        }
    }

    // ── Точки ───────────────────────────────────────────────────────────────

    private void PaintScatter(ChartGroup group, RectD inner, AxisScale x, AxisScale y)
    {
        foreach (var series in group.Series)
        {
            var points = new List<PointD>();
            for (var index = 0; index < series.Values.Count; index++)
            {
                if (index >= series.XValues.Count || series.XValues[index] is not { } xv || series.Values[index] is not { } yv) continue;
                points.Add(P(inner.X + x.Fraction(xv) * inner.Width, inner.MaxY() - y.Fraction(yv) * inner.Height));
            }
            var color = SeriesColor(series, group, true);
            if (!series.NoLine && points.Count >= 2 && (series.Line != null || series.Marker == null || series.Marker == "none" || group.Kind == "scatter"))
                builder.Polygon(series.Smooth ? Smoothed(points) : points, false, null, color, series.LineWidth ?? 28575);
            if (MarkerSymbol(series, group) is { } symbol && symbol != "none")
                foreach (var point in points)
                    DrawMarker(symbol, point, series.MarkerSize * Pt, series.MarkerFill ?? color, series.MarkerFill ?? color);
        }
    }

    // ── Кругова й кільцева ──────────────────────────────────────────────────

    private void PaintPies(RectD plot)
    {
        if (groups.Count == 0 || groups[0].Series.Count == 0) return;
        var group = groups[0];
        var series = group.Series[0];
        var values = series.Values.Select(v => Math.Max(0, v ?? 0)).ToList();
        var total = values.Sum();
        if (!(total > 0)) return;
        var labels = series.Labels ?? group.Labels;
        var outside = labels?.Position == "outEnd";
        var labelSize = labels?.Size ?? BaseSize;
        var margin = (labels?.Any ?? false) && outside ? labelSize * Pt * 2.5 : 0.05 * Math.Min(plot.Width, plot.Height);
        var diameter = Math.Min(plot.Width, plot.Height) - 2 * margin;
        if (!(diameter > 10)) return;
        var center = P(plot.MidX(), plot.MidY());
        var radius = diameter / 2;
        var hole = group.Kind == "doughnut" ? radius * Math.Max(0.1, Math.Min(0.9, group.Hole / 100)) : 0;
        var angle = (group.FirstAngle - 90) * Math.PI / 180;   // 0° — 12 годин, за годинниковою стрілкою
        for (var index = 0; index < values.Count; index++)
        {
            var value = values[index];
            if (!(value > 0)) continue;
            var sweep = value / total * 2 * Math.PI;
            var color = series.PointFills.TryGetValue(index, out var own) ? own
                : group.VaryColors ? document.Accent(index) : SeriesColor(series, group, false);
            var steps = Math.Max(2, (int)Math.Ceiling(sweep / (Math.PI / 90)));
            var outer = new List<PointD>();
            for (var step = 0; step <= steps; step++)
            {
                var a = angle + sweep * step / steps;
                outer.Add(P(center.X + radius * Math.Cos(a), center.Y + radius * Math.Sin(a)));
            }
            List<PointD> shape;
            if (hole > 0)
            {
                var innerRing = new List<PointD>();
                for (var step = steps; step >= 0; step--)
                {
                    var a = angle + sweep * step / steps;
                    innerRing.Add(P(center.X + hole * Math.Cos(a), center.Y + hole * Math.Sin(a)));
                }
                shape = outer.Concat(innerRing).ToList();
            }
            else
            {
                shape = new List<PointD> { center };
                shape.AddRange(outer);
            }
            var edge = series.Line ?? new SlideStyle.RGBA(1, 1, 1, 1);
            builder.Polygon(shape, true, color, series.NoLine ? null : edge, series.LineWidth ?? 12700);
            if (labels is { Any: true })
            {
                var parts = new List<string>();
                if (labels.Category && index < series.Categories.Count) parts.Add(series.Categories[index]);
                if (labels.Series) parts.Add(series.Name);
                if (labels.Value) parts.Add(PPTXDocument.FormatNumber(series.Values[index] ?? 0, labels.Format ?? series.Format));
                if (labels.Percent) parts.Add(PPTXDocument.FormatNumber(value / total, labels.Format is { } f && f.Contains('%') ? f : "0%"));
                var label = string.Join(labels.Separator, parts);
                var middle = angle + sweep / 2;
                var boxWidth = Width(label, labelSize) * 1.2 + 4 * Pt;
                var boxHeight = labelSize * Pt * 1.3;
                var distance = hole > 0 ? (radius + hole) / 2 : radius * 0.65;
                var inside = true;
                switch (labels.Position ?? "bestFit")
                {
                    case "outEnd":
                        distance = radius + Math.Max(boxWidth, boxHeight) / 2 * 0.9 + 2 * Pt;
                        inside = false;
                        break;
                    case "ctr":
                        distance = hole > 0 ? (radius + hole) / 2 : radius * 0.5;
                        break;
                    case "inEnd":
                        distance = hole > 0 ? (radius + hole) / 2 : radius * 0.78;
                        break;
                    default:
                        if (value / total < 0.06)
                        {
                            distance = radius + Math.Max(boxWidth, boxHeight) / 2 * 0.9 + 2 * Pt;
                            inside = false;
                        }
                        break;
                }
                var point = P(center.X + distance * Math.Cos(middle), center.Y + distance * Math.Sin(middle));
                var textColor = labels.Color ?? BaseColor;
                if (labels.Color == null && inside) textColor = Contrast(color);
                Text(label, R(point.X - boxWidth / 2, point.Y - boxHeight / 2, boxWidth, boxHeight), labelSize, textColor, labels.Bold);
            }
            angle += sweep;
        }
    }
}
