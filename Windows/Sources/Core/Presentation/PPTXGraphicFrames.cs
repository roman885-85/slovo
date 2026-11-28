// =============================================================================
//  PPTXGraphicFrames.cs — таблиці, діаграми й SmartArt у слайді (з Presentation/PPTXGraphicFrames.swift)
// =============================================================================
//  `p:graphicFrame` розкладається на звичайні фігури слайда: прямокутники із
//  заливкою й текстом, лінії, многокутники (частки круга, стрілки, ламані
//  рядів). Далі їх малює той самий `PPTXRenderer`, що й решту слайда, — тому
//  працюють і анімація (фігури мають предком номер кадра), і morph, і кадри для
//  зали. Рядок за рядком — як на Mac і в Android (`PptxGraphics.java`):
//  правило власника — три платформи ведуть себе однаково.
//  CGRect/CGPoint → RectD/PointD; CGColor → SlideStyle.RGBA; struct Swift із
//  mutating-методами → клас.
// =============================================================================

using System.Xml;

namespace Slovo.Core;

/// Помічники прямокутника, яких у `RectD` немає (`maxX`, `midY`, `union`…).
internal static class GraphicGeometry
{
    public static double MaxX(this RectD rect) => rect.X + rect.Width;
    public static double MaxY(this RectD rect) => rect.Y + rect.Height;
    public static double MidX(this RectD rect) => rect.X + rect.Width / 2;
    public static double MidY(this RectD rect) => rect.Y + rect.Height / 2;

    public static RectD Union(this RectD a, RectD b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new RectD(x, y, Math.Max(a.MaxX(), b.MaxX()) - x, Math.Max(a.MaxY(), b.MaxY()) - y);
    }

    public static RectD Inset(this RectD rect, double dx, double dy) =>
        new(rect.X + dx, rect.Y + dy, rect.Width - 2 * dx, rect.Height - 2 * dy);

    /// `CGRect.contains(CGRect)`.
    public static bool Contains(this RectD outer, RectD inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.MaxX() <= outer.MaxX() && inner.MaxY() <= outer.MaxY();
}

/// Складач фігур одного кадра (`GraphicBuilder` у Swift).
internal sealed class GraphicBuilder
{
    public readonly PPTXDocument Document;
    /// Лівий верхній кут рамки на слайді (EMU, у системі координат групи, якщо кадр у групі).
    public readonly PointD Origin;
    public readonly SizeD Size;
    internal readonly PPTXDocument.GroupTransform? Transform;
    public readonly List<int> Ancestry;
    public readonly bool Decoration;
    public readonly List<PPTXDocument.Shape> Shapes = new();

    internal GraphicBuilder(PPTXDocument document, PointD origin, SizeD size, PPTXDocument.GroupTransform? transform,
                            List<int> ancestry, bool decoration)
    {
        Document = document;
        Origin = origin;
        Size = size;
        Transform = transform;
        Ancestry = ancestry;
        Decoration = decoration;
    }

    public SizeD Canvas => Document.CanvasSize;
    /// EMU в «пункті Слова»: текст малюється в `висота полотна / 540` пікселів на пункт, і розкладка діаграми
    /// рахується в тих самих одиницях, щоб підписи влізали в місця, залишені для них.
    public double Pt => Document.CanvasSize.Height / 540;

    /// Рамка в частках полотна; `local` — EMU від лівого верхнього кута кадра.
    public RectD Fraction(RectD local)
    {
        var rect = new RectD(Origin.X + local.X, Origin.Y + local.Y, local.Width, local.Height);
        if (Transform is { } transform) rect = transform.Apply(rect);
        return new RectD(rect.X / Canvas.Width, rect.Y / Canvas.Height, rect.Width / Canvas.Width, rect.Height / Canvas.Height);
    }

    /// Ширина лінії в частках висоти полотна (група її не змінює — як і в решти фігур).
    public double LineWidth(double emu) => emu / Canvas.Height;

    private PPTXDocument.Shape Base(RectD local) => new()
    {
        Frame = Fraction(local),
        Ancestry = new List<int>(Ancestry),
        IsDecoration = Decoration,
    };

    public void Rect(RectD local, SlideStyle.RGBA? fill, SlideStyle.RGBA? stroke = null, double strokeWidth = 0,
                     PPTXDocument.Outline outline = PPTXDocument.Outline.Rectangle)
    {
        if (!(local.Width > 0) || !(local.Height > 0) || !(fill != null || (stroke != null && strokeWidth > 0))) return;
        var shape = Base(local);
        if (fill is { } color) shape.Fill = new PPTXDocument.Fill.Solid(color);
        shape.StrokeColor = stroke;
        shape.StrokeWidth = stroke == null ? 0 : LineWidth(strokeWidth);
        shape.Outline = outline;
        Shapes.Add(shape);
    }

    /// Пряма лінія від `a` до `b` (EMU від кута кадра).
    public void Line(PointD a, PointD b, SlideStyle.RGBA color, double width, double extend = 0)
    {
        // `extend` — на скільки подовжити кінці вздовж лінії: межі таблиці сходяться в кутах без щілин.
        double ax = a.X, ay = a.Y, bx = b.X, by = b.Y;
        if (extend > 0)
        {
            if (ay == by) { ax -= extend; bx += extend; }
            else if (ax == bx) { ay -= extend; by += extend; }
        }
        var shape = Base(new RectD(Math.Min(ax, bx), Math.Min(ay, by), Math.Abs(bx - ax), Math.Abs(by - ay)));
        shape.Outline = PPTXDocument.Outline.Line;
        shape.StrokeColor = color;
        shape.StrokeWidth = LineWidth(width);
        // Лінія малюється з лівого верхнього кута в правий нижній; «знизу вгору» — це віддзеркалення по вертикалі.
        shape.FlipV = (bx - ax) * (by - ay) < 0;
        Shapes.Add(shape);
    }

    /// Многокутник (`closed`) або ламана (`!closed`): вершини в EMU від кута кадра.
    public void Polygon(List<PointD> points, bool closed, SlideStyle.RGBA? fill, SlideStyle.RGBA? stroke, double strokeWidth)
    {
        if (points.Count < 2) return;
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);
        var width = Math.Max(maxX - minX, 1);
        var height = Math.Max(maxY - minY, 1);
        var shape = Base(new RectD(minX, minY, width, height));
        shape.Outline = PPTXDocument.Outline.Polygon;
        shape.Points = points.Select(p => new PointD((p.X - minX) / width, (p.Y - minY) / height)).ToList();
        shape.Closed = closed;
        if (fill is { } color && closed) shape.Fill = new PPTXDocument.Fill.Solid(color);
        shape.StrokeColor = stroke;
        shape.StrokeWidth = stroke == null ? 0 : LineWidth(strokeWidth);
        if (!(shape.StrokeColor != null || (closed && fill != null))) return;
        Shapes.Add(shape);
    }

    /// Один рядок тексту без полів — підписи осей, легенди, значення. `alignment`: left, center, right.
    public void Label(string text, RectD local, double points, SlideStyle.RGBA color, bool bold = false,
                      string alignment = "center", string anchor = "center", double rotation = 0, string? font = null)
    {
        if (text.Length == 0 || !(local.Width > 0) || !(local.Height > 0)) return;
        var shape = Base(local);
        shape.Paragraphs = new List<PPTXDocument.Paragraph>
        {
            new()
            {
                Runs = new List<PPTXDocument.Run> { new(text, points, bold, false, false, color, font) },
                Alignment = alignment,
                Indent = 0,
                Bullet = null,
            },
        };
        shape.Anchor = anchor;
        shape.Rotation = rotation;
        shape.Insets = new double[] { 0, 0, 0, 0 };
        Shapes.Add(shape);
    }
}

public sealed partial class PPTXDocument
{
    // ── Вхід ────────────────────────────────────────────────────────────────

    private List<Shape> GraphicFrame(XmlElement element, Dictionary<string, string> relations, string part,
                                     GroupTransform? transform, List<int> groups, bool decoration)
    {
        if (FrameIn(element) is not { } box || !(box.Width > 0) || !(box.Height > 0)
            || element.Descendants("graphicData").FirstOrDefault() is not { } data) return new List<Shape>();
        var uri = data.Attr("uri") ?? "";
        var frameID = ShapeID(element);
        var map = transform;
        var ancestry = new List<int>(groups);
        if (frameID != 0) ancestry.Add(frameID);
        var builder = new GraphicBuilder(this, new PointD(box.X, box.Y), new SizeD(box.Width, box.Height), map, ancestry, decoration);
        if (uri.EndsWith("/table", StringComparison.Ordinal) && data.Child("tbl") is { } table)
        {
            BuildTable(table, builder);
        }
        else if (uri.EndsWith("/chart", StringComparison.Ordinal) && data.Child("chart") is { } chart
                 && chart.AttrLocal("id") is { } id && relations.TryGetValue(id, out var target))
        {
            // Діаграма розкладається там, де вона стоїть на слайді: група міняє її розмір, але не кегль підписів
            // (як і в PowerPoint), тож підписи рахуємо вже в розмірі на слайді.
            var placed = map is { } m ? m.Apply(box) : box;
            builder = new GraphicBuilder(this, new PointD(placed.X, placed.Y), new SizeD(placed.Width, placed.Height), null,
                                         builder.Ancestry, decoration);
            BuildChart(Resolve(target, part), builder);
        }
        else if (uri.EndsWith("/diagram", StringComparison.Ordinal) && data.Child("relIds") is { } ids)
        {
            BuildDiagram(ids, relations, part, builder);
        }
        return builder.Shapes;
    }

    // ── Кольори ─────────────────────────────────────────────────────────────

    /// Колір із самого елемента кольору: `srgbClr`, `schemeClr`, `sysClr`, `prstClr`.
    internal static SlideStyle.RGBA? Colour(XmlElement element, Dictionary<string, SlideStyle.RGBA> theme)
    {
        switch (element.LocalName)
        {
            case "sysClr":
                return element.Attr("lastClr") is { } last ? ColorHex(last) : null;
            case "prstClr":
                return (element.Attr("val") ?? "") switch
                {
                    "black" => new SlideStyle.RGBA(0, 0, 0, 1),
                    "white" => new SlideStyle.RGBA(1, 1, 1, 1),
                    _ => null,
                };
            default:
                return ColorOfColour(element, theme, null);
        }
    }

    /// Перший колір серед прямих дітей (`<a:fontRef><a:schemeClr val="lt1"/></a:fontRef>`).
    internal SlideStyle.RGBA? ColourIn(XmlElement? holder)
    {
        if (holder == null) return null;
        foreach (var child in holder.Elements())
            if (Colour(child, theme) is { } found) return found;
        return null;
    }

    /// Колір акценту теми з урахуванням циклу PowerPoint: після шостого ряду кольори ті самі, але темніші, потім світліші.
    internal SlideStyle.RGBA Accent(int index)
    {
        string[] names = { "accent1", "accent2", "accent3", "accent4", "accent5", "accent6" };
        int[] fallback = { 0x4472C4, 0xED7D31, 0xA5A5A5, 0xFFC000, 0x5B9BD5, 0x70AD47 };
        var slot = ((index % 6) + 6) % 6;
        var baseColor = theme.TryGetValue(names[slot], out var known) ? known : RgbValue(fallback[slot]);
        return ((index / 6) % 4) switch
        {
            1 => Luminance(baseColor, 0.6, 0),
            2 => Luminance(baseColor, 0.8, 0.2),
            3 => Luminance(baseColor, 0.4, 0.6),
            _ => baseColor,
        };
    }

    internal static SlideStyle.RGBA RgbValue(int hex) =>
        new(((hex >> 16) & 0xFF) / 255.0, ((hex >> 8) & 0xFF) / 255.0, (hex & 0xFF) / 255.0, 1);

    /// `lumMod` і `lumOff` разом — як у колірних перетворень DrawingML.
    internal static SlideStyle.RGBA Luminance(SlideStyle.RGBA color, double mod, double off)
    {
        var (h, s, l) = Hsl(color.Red, color.Green, color.Blue);
        l = Math.Min(1, Math.Max(0, l * mod + off));
        var (r, g, b) = Rgb(h, s, l);
        return new SlideStyle.RGBA(r, g, b, color.Alpha);
    }

    // ── Таблиця ─────────────────────────────────────────────────────────────

    /// Заливка зі стилю: «без заливки» або колір (`CellFill` у Swift).
    private sealed record CellFill(SlideStyle.RGBA? Color);

    private sealed record Border(SlideStyle.RGBA? Color, double Width, bool Explicit = false)
    {
        // Color == null — «без лінії».
        public bool Visible => Color != null && Width > 0;
    }

    private sealed class StyleLayer
    {
        public SlideStyle.RGBA? TextColor;
        public bool? Bold;
        public bool? Italic;
        public CellFill? Fill;
        public Dictionary<string, Border> Borders = new(StringComparer.Ordinal);
    }

    private Border? BorderFrom(XmlElement? line, bool isExplicit)
    {
        if (line == null) return null;
        var width = SwiftText.ParseDouble(line.Attr("w") ?? "") ?? 12700;
        if (line.Child("noFill") != null) return new Border(null, width, isExplicit);
        if (line.Child("solidFill") is { } solid && ColorOf(solid, theme) is { } color) return new Border(color, width, isExplicit);
        return null;
    }

    private StyleLayer? ReadStyleLayer(XmlElement? element)
    {
        if (element == null) return null;
        var layer = new StyleLayer();
        if (element.Child("tcTxStyle") is { } text)
        {
            if (text.Attr("b") is { } b) layer.Bold = b == "on";
            if (text.Attr("i") is { } i) layer.Italic = i == "on";
            layer.TextColor = ColourIn(text) ?? ColourIn(text.Child("fontRef"));
        }
        if (element.Child("tcStyle") is { } cell)
        {
            if (cell.Child("tcBdr") is { } borders)
            {
                foreach (var side in borders.Elements())
                {
                    var name = side.LocalName;
                    if (side.Child("ln") is { } line)
                    {
                        if (BorderFrom(line, false) is { } found) layer.Borders[name] = found;
                    }
                    else if (side.Child("lnRef") is { } reference)
                    {
                        var index = SwiftText.ParseInt(reference.Attr("idx") ?? "") ?? 0;
                        double[] widths = { 6350.0, 12700, 19050 };
                        if (index <= 0) layer.Borders[name] = new Border(null, 0);
                        else if (ColourIn(reference) is { } color) layer.Borders[name] = new Border(color, widths[Math.Min(index, 3) - 1]);
                    }
                }
            }
            if (cell.Child("fill") is { } fill)
            {
                if (fill.Child("noFill") != null) layer.Fill = new CellFill(null);
                else if (fill.Child("solidFill") is { } solid && ColorOf(solid, theme) is { } color) layer.Fill = new CellFill(color);
            }
            else if (cell.Child("fillRef") is { } reference && (SwiftText.ParseInt(reference.Attr("idx") ?? "") ?? 0) > 0
                     && ColourIn(reference) is { } color)
            {
                layer.Fill = new CellFill(color);
            }
        }
        return layer;
    }

    /// Стиль таблиці: з `ppt/tableStyles.xml`, а якщо його там немає — вбудований «Medium Style 2» (так PowerPoint
    /// малює таблицю з незаписаним стилем). Невідомий номер без запису — той самий середній стиль із акцентом 1.
    private Dictionary<string, StyleLayer> TableStyle(string? id)
    {
        var result = new Dictionary<string, StyleLayer>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(id)) return result;
        XmlElement? root = null;
        if (Text("ppt/tableStyles.xml") is { } text && ParseXml(text) is { } document)
            root = First(document, $"//*[local-name()='tblStyle'][@styleId='{id}']");
        if (root == null)
        {
            var known = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["{2D5ABB26-0587-4C30-8999-92F81FD0307C}"] = "none",   // No Style, No Grid
                ["{5940675A-B579-460E-94D1-54222C63F5DA}"] = "grid",   // No Style, Table Grid
                ["{073A0DAA-6AF3-43AB-8588-CEC1D06C72B9}"] = "dk1",
                ["{21E4AEA4-8DFA-4A89-87EB-49C32662AFE0}"] = "accent2",
                ["{F5AB1C69-6EDB-4FF4-983F-18BD219EF322}"] = "accent3",
                ["{00A15C55-8517-42AA-B614-E9B94910E393}"] = "accent4",
                ["{7DF18680-E054-41AD-8BC1-D1AEF772440D}"] = "accent5",
                ["{93296810-A885-4BE3-A3E7-6D5BEEA58F35}"] = "accent6",
            };
            var kind = known.TryGetValue(id, out var found) ? found : "accent1";
            if (kind == "none") return result;
            static string Line(int width, string color) =>
                $"<a:ln w=\"{width}\"><a:solidFill><a:schemeClr val=\"{color}\"/></a:solidFill></a:ln>";
            string xml;
            if (kind == "grid")
            {
                var l = Line(12700, "tx1");
                xml = "<a:tblStyle xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:wholeTbl><a:tcTxStyle><a:schemeClr val=\"tx1\"/></a:tcTxStyle><a:tcStyle><a:tcBdr>"
                      + $"<a:left>{l}</a:left><a:right>{l}</a:right><a:top>{l}</a:top><a:bottom>{l}</a:bottom><a:insideH>{l}</a:insideH><a:insideV>{l}</a:insideV></a:tcBdr><a:fill><a:noFill/></a:fill></a:tcStyle></a:wholeTbl></a:tblStyle>";
            }
            else
            {
                var l12 = Line(12700, "lt1");
                var l38 = Line(38100, "lt1");
                var a = kind;
                string Fill(int? tint) =>
                    $"<a:fill><a:solidFill><a:schemeClr val=\"{a}\">" + (tint is { } value ? $"<a:tint val=\"{value}\"/>" : "") + "</a:schemeClr></a:solidFill></a:fill>";
                const string head = "<a:tcTxStyle b=\"on\"><a:schemeClr val=\"lt1\"/></a:tcTxStyle>";
                xml = "<a:tblStyle xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">"
                      + $"<a:wholeTbl><a:tcTxStyle><a:schemeClr val=\"dk1\"/></a:tcTxStyle><a:tcStyle><a:tcBdr><a:left>{l12}</a:left><a:right>{l12}</a:right><a:top>{l12}</a:top><a:bottom>{l12}</a:bottom><a:insideH>{l12}</a:insideH><a:insideV>{l12}</a:insideV></a:tcBdr>{Fill(20000)}</a:tcStyle></a:wholeTbl>"
                      + $"<a:band1H><a:tcStyle><a:tcBdr/>{Fill(40000)}</a:tcStyle></a:band1H><a:band1V><a:tcStyle><a:tcBdr/>{Fill(40000)}</a:tcStyle></a:band1V>"
                      + $"<a:lastCol>{head}<a:tcStyle><a:tcBdr/>{Fill(null)}</a:tcStyle></a:lastCol><a:firstCol>{head}<a:tcStyle><a:tcBdr/>{Fill(null)}</a:tcStyle></a:firstCol>"
                      + $"<a:lastRow>{head}<a:tcStyle><a:tcBdr><a:top>{l38}</a:top></a:tcBdr>{Fill(null)}</a:tcStyle></a:lastRow>"
                      + $"<a:firstRow>{head}<a:tcStyle><a:tcBdr><a:bottom>{l38}</a:bottom></a:tcBdr>{Fill(null)}</a:tcStyle></a:firstRow></a:tblStyle>";
            }
            root = ParseXml(xml)?.DocumentElement;
        }
        foreach (var name in new[] { "wholeTbl", "band1H", "band2H", "band1V", "band2V", "firstCol", "lastCol", "firstRow", "lastRow" })
            if (ReadStyleLayer(root?.Child(name)) is { } layer) result[name] = layer;
        return result;
    }

    private void BuildTable(XmlElement table, GraphicBuilder b)
    {
        var columns = (table.Child("tblGrid")?.Elements().Where(e => e.LocalName == "gridCol") ?? Enumerable.Empty<XmlElement>())
            .Select(e => SwiftText.ParseDouble(e.Attr("w") ?? "") ?? 0).ToList();
        var rows = table.Elements().Where(e => e.LocalName == "tr").ToList();
        if (columns.Count == 0 || rows.Count == 0) return;
        var rowHeights = rows.Select(e => SwiftText.ParseDouble(e.Attr("h") ?? "") ?? 0).ToList();
        int nr = rows.Count, nc = columns.Count;
        var xs = new List<double> { 0.0 };
        var ys = new List<double> { 0.0 };
        foreach (var width in columns) xs.Add(xs[^1] + width);
        foreach (var height in rowHeights) ys.Add(ys[^1] + height);

        var properties = table.Child("tblPr");
        bool Flag(string name) => (properties?.Attr(name) ?? "") is "1" or "true";
        var styleID = properties?.Child("tableStyleId")?.Text();
        var style = TableStyle(styleID);

        // Клітинки сіткою: `tc` кожного рядка по порядку — стовпець за стовпцем (продовження злиття теж є в файлі).
        var cells = rows.Select(row =>
        {
            var tcs = row.Elements().Where(e => e.LocalName == "tc").ToList();
            return Enumerable.Range(0, nc).Select(c => c < tcs.Count ? tcs[c] : null).ToList();
        }).ToList();
        // Якому злиттю належить клітинка: (рядок, стовпець) початкової; розміри початкової.
        var origin = new (int, int)[nr, nc];
        var spans = new (int Rows, int Cols)[nr, nc];
        for (var r = 0; r < nr; r++)
            for (var c = 0; c < nc; c++)
            {
                origin[r, c] = (r, c);
                spans[r, c] = (1, 1);
            }
        for (var r = 0; r < nr; r++)
        {
            for (var c = 0; c < nc; c++)
            {
                if (cells[r][c] is not { } tc) continue;
                if (tc.Attr("hMerge") == "1" || tc.Attr("vMerge") == "1") continue;
                var gridSpan = Math.Max(1, SwiftText.ParseInt(tc.Attr("gridSpan") ?? "") ?? 1);
                var rowSpan = Math.Max(1, SwiftText.ParseInt(tc.Attr("rowSpan") ?? "") ?? 1);
                spans[r, c] = (Math.Min(rowSpan, nr - r), Math.Min(gridSpan, nc - c));
                for (var rr = r; rr < Math.Min(nr, r + rowSpan); rr++)
                    for (var cc = c; cc < Math.Min(nc, c + gridSpan); cc++)
                        if (rr != r || cc != c) origin[rr, cc] = (r, c);
            }
        }

        // Стиль клітинки: шари від нижнього до верхнього.
        List<(StyleLayer Layer, string Scope)> Layers(int r, int c)
        {
            var list = new List<(StyleLayer, string)>();
            if (style.TryGetValue("wholeTbl", out var whole)) list.Add((whole, "whole"));
            if (Flag("bandCol"))
            {
                var first = Flag("firstCol") ? 1 : 0;
                var last = Flag("lastCol") ? 1 : 0;
                if (c >= first && c < nc - last && style.TryGetValue((c - first) % 2 == 0 ? "band1V" : "band2V", out var layer))
                    list.Add((layer, "col"));
            }
            if (Flag("bandRow"))
            {
                var first = Flag("firstRow") ? 1 : 0;
                var last = Flag("lastRow") ? 1 : 0;
                if (r >= first && r < nr - last && style.TryGetValue((r - first) % 2 == 0 ? "band1H" : "band2H", out var layer))
                    list.Add((layer, "row"));
            }
            if (Flag("firstCol") && c == 0 && style.TryGetValue("firstCol", out var firstCol)) list.Add((firstCol, "col"));
            if (Flag("lastCol") && c == nc - 1 && style.TryGetValue("lastCol", out var lastCol)) list.Add((lastCol, "col"));
            if (Flag("firstRow") && r == 0 && style.TryGetValue("firstRow", out var firstRow)) list.Add((firstRow, "row"));
            if (Flag("lastRow") && r == nr - 1 && style.TryGetValue("lastRow", out var lastRow)) list.Add((lastRow, "row"));
            return list;
        }

        // Межі клітинки зі стилю: чотири сторони.
        Dictionary<string, Border> StyledBorders(int r, int c, List<(StyleLayer Layer, string Scope)> list)
        {
            var result = new Dictionary<string, Border>(StringComparer.Ordinal);
            foreach (var (layer, scope) in list)
            {
                bool atLeft = c == 0, atRight = c == nc - 1, atTop = r == 0, atBottom = r == nr - 1;
                (string Side, string Source)[] picks = scope switch
                {
                    "row" => new[] { ("left", atLeft ? "left" : "insideV"), ("right", atRight ? "right" : "insideV"), ("top", "top"), ("bottom", "bottom") },
                    "col" => new[] { ("left", "left"), ("right", "right"), ("top", atTop ? "top" : "insideH"), ("bottom", atBottom ? "bottom" : "insideH") },
                    _ => new[] { ("left", atLeft ? "left" : "insideV"), ("right", atRight ? "right" : "insideV"),
                                 ("top", atTop ? "top" : "insideH"), ("bottom", atBottom ? "bottom" : "insideH") },
                };
                foreach (var (side, source) in picks)
                    if (layer.Borders.TryGetValue(source, out var found)) result[side] = found;
            }
            return result;
        }

        var gridBorders = new Dictionary<string, Border>[nr, nc];
        var ownBorders = new Dictionary<string, Border>[nr, nc];
        var bodies = new List<Shape>();
        double canvasWidth = b.Canvas.Width, canvasHeight = b.Canvas.Height;

        for (var r = 0; r < nr; r++)
        {
            for (var c = 0; c < nc; c++)
            {
                ownBorders[r, c] = new Dictionary<string, Border>(StringComparer.Ordinal);
                var list = Layers(r, c);
                var sides = StyledBorders(r, c, list);
                // Свої межі клітинки (`a:tcPr/a:lnL…`) сильніші за стильові.
                if (cells[r][c]?.Child("tcPr") is { } ownProperties)
                {
                    foreach (var (tag, side) in new[] { ("lnL", "left"), ("lnR", "right"), ("lnT", "top"), ("lnB", "bottom") })
                        if (BorderFrom(ownProperties.Child(tag), true) is { } own)
                        {
                            sides[side] = own;
                            ownBorders[r, c][side] = own;
                        }
                }
                gridBorders[r, c] = sides;

                // Заливка й текст — з початкової клітинки злиття.
                if (origin[r, c] != (r, c) || cells[r][c] is not { } tc) continue;
                var tcPr = tc.Child("tcPr");
                SlideStyle.RGBA? fill = null;
                Gradient? gradient = null;
                if (tcPr != null && tcPr.Child("noFill") != null) fill = null;
                else if (tcPr != null && tcPr.Child("solidFill") is { } solid) fill = ColorOf(solid, theme);
                else if (tcPr != null && GradientIn(tcPr, theme) is { } found) gradient = found;
                else
                {
                    foreach (var (layer, _) in list)
                        if (layer.Fill is { } value) fill = value.Color;
                }
                var textBase = new TextBase();
                foreach (var (layer, _) in list)
                {
                    if (layer.TextColor is { } color) textBase.Color = color;
                    if (layer.Bold is { } bold) textBase.Bold = bold;
                    if (layer.Italic is { } italic) textBase.Italic = italic;
                }
                var paragraphs = ParagraphsIn(tc, null, null, textBase);
                var hasText = paragraphs.Any(p => p.Runs.Any(run => run.Text.Length > 0));
                if (!(fill != null || gradient != null || hasText)) continue;

                var span = spans[r, c];
                var local = new RectD(xs[c], ys[r], xs[c + span.Cols] - xs[c], ys[r + span.Rows] - ys[r]);
                var shape = new Shape
                {
                    Frame = b.Fraction(local),
                    Paragraphs = hasText ? paragraphs : new List<Paragraph>(),
                };
                if (fill is { } fillColor) shape.Fill = new Fill.Solid(fillColor);
                else if (gradient != null) shape.Fill = new Fill.GradientCase(gradient);
                shape.Anchor = tcPr?.Attr("anchor") switch
                {
                    "ctr" => "center",
                    "b" => "bottom",
                    _ => "top",
                };
                double Margin(string name, double fallback) => SwiftText.ParseDouble(tcPr?.Attr(name) ?? "") ?? fallback;
                shape.Insets = new[] { Margin("marL", 91440) / canvasWidth, Margin("marT", 45720) / canvasHeight,
                                       Margin("marR", 91440) / canvasWidth, Margin("marB", 45720) / canvasHeight };
                shape.Ancestry = new List<int>(b.Ancestry);
                shape.IsDecoration = b.Decoration;
                bodies.Add(shape);
            }
        }
        b.Shapes.AddRange(bodies);

        // У злитої клітинки межі записано на початковій: вони лежать на всьому зовнішньому краї злиття,
        // а не лише на першому стовпці чи рядку.
        for (var r = 0; r < nr; r++)
        {
            for (var c = 0; c < nc; c++)
            {
                if (origin[r, c] == (r, c)) continue;
                var start = origin[r, c];
                var span = spans[start.Item1, start.Item2];
                var own = ownBorders[start.Item1, start.Item2];
                void FillSide(string side, bool edge)
                {
                    if (edge && !ownBorders[r, c].ContainsKey(side) && own.TryGetValue(side, out var value)) gridBorders[r, c][side] = value;
                }
                FillSide("top", r == start.Item1);
                FillSide("bottom", r == start.Item1 + span.Rows - 1);
                FillSide("left", c == start.Item2);
                FillSide("right", c == start.Item2 + span.Cols - 1);
            }
        }

        // Межі поверх заливок. Спільну межу двох клітинок обирає та, що своя, видима, товстіша (за рівності — друга).
        static Border? Pick(Border? first, Border? second)
        {
            if (first == null) return second;
            if (second == null) return first;
            if (first.Explicit != second.Explicit) return first.Explicit ? first : second;
            if (first.Visible != second.Visible) return first.Visible ? first : second;
            return first.Width > second.Width ? first : second;
        }
        static Border? Side(Dictionary<string, Border> sides, string name) => sides.TryGetValue(name, out var found) ? found : null;
        // Горизонтальні межі: перед рядком r (r = 0…nr), на ділянці стовпця c.
        for (var r = 0; r <= nr; r++)
        {
            for (var c = 0; c < nc; c++)
            {
                var above = r > 0 ? Side(gridBorders[r - 1, c], "bottom") : null;
                var below = r < nr ? Side(gridBorders[r, c], "top") : null;
                if (r > 0 && r < nr && origin[r - 1, c] == origin[r, c]) continue;
                if (Pick(above, below) is not { Visible: true } edge || edge.Color is not { } color) continue;
                b.Line(new PointD(xs[c], ys[r]), new PointD(xs[c + 1], ys[r]), color, edge.Width, edge.Width / 2);
            }
        }
        for (var c = 0; c <= nc; c++)
        {
            for (var r = 0; r < nr; r++)
            {
                var before = c > 0 ? Side(gridBorders[r, c - 1], "right") : null;
                var after = c < nc ? Side(gridBorders[r, c], "left") : null;
                if (c > 0 && c < nc && origin[r, c - 1] == origin[r, c]) continue;
                if (Pick(before, after) is not { Visible: true } edge || edge.Color is not { } color) continue;
                b.Line(new PointD(xs[c], ys[r]), new PointD(xs[c], ys[r + 1]), color, edge.Width, edge.Width / 2);
            }
        }
    }

    // ── SmartArt ────────────────────────────────────────────────────────────

    private void BuildDiagram(XmlElement ids, Dictionary<string, string> relations, string part, GraphicBuilder b)
    {
        if (ids.AttrLocal("dm") is not { } dataID || !relations.TryGetValue(dataID, out var dataTarget)) return;
        var dataPart = Resolve(dataTarget, part);
        var dataRoot = Text(dataPart) is { } dataText ? ParseXml(dataText)?.DocumentElement : null;
        // Запасний малюнок: у моделі даних `dsp:dataModelExt relId` указує на зв'язок слайда з `drawingN.xml`.
        if (dataRoot?.Descendants("dataModelExt").FirstOrDefault() is { } extension && extension.Attr("relId") is { } id
            && relations.TryGetValue(id, out var target))
        {
            var drawingPart = Resolve(target, part);
            if (Text(drawingPart) is { } text && ParseXml(text)?.DocumentElement is { } root && root.Child("spTree") is { } tree)
            {
                var drawingRelations = Relations(drawingPart, archive);
                BuildDrawing(tree, drawingRelations, drawingPart, b);
                if (b.Shapes.Count > 0) return;
            }
        }
        if (dataRoot != null) BuildDiagramFallback(dataRoot, b);
    }

    /// Параметри заготовки `a:avLst`: `adj1` → 50000.
    private static Dictionary<string, double> Adjustments(XmlElement? geometry)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var guide in geometry?.Child("avLst")?.Elements() ?? Enumerable.Empty<XmlElement>())
        {
            var formula = guide.Attr("fmla") ?? "";
            if (formula.StartsWith("val ", StringComparison.Ordinal) && SwiftText.ParseDouble(formula[4..]) is { } value
                && guide.Attr("name") is { } name)
                result[name] = value;
        }
        return result;
    }

    private void BuildDrawing(XmlElement tree, Dictionary<string, string> relations, string part, GraphicBuilder b)
    {
        foreach (var node in tree.Elements())
        {
            switch (node.LocalName)
            {
                case "sp":
                case "cxnSp":
                case "pic":
                    BuildDrawingShape(node, relations, part, b);
                    break;
                case "grpSp":
                    BuildDrawing(node, relations, part, b);
                    break;
            }
        }
    }

    private static RectD? RectangleOf(XmlElement? xfrm)
    {
        if (xfrm?.Child("off") is not { } off || xfrm.Child("ext") is not { } ext
            || SwiftText.ParseDouble(off.Attr("x") ?? "") is not { } x || SwiftText.ParseDouble(off.Attr("y") ?? "") is not { } y
            || SwiftText.ParseDouble(ext.Attr("cx") ?? "") is not { } cx || SwiftText.ParseDouble(ext.Attr("cy") ?? "") is not { } cy)
            return null;
        return new RectD(x, y, cx, cy);
    }

    private void BuildDrawingShape(XmlElement node, Dictionary<string, string> relations, string part, GraphicBuilder b)
    {
        if (node.Child("spPr") is not { } spPr || spPr.Child("xfrm") is not { } xfrm || RectangleOf(xfrm) is not { } local
            || !(local.Width >= 0) || !(local.Height >= 0)) return;
        var rotation = (SwiftText.ParseDouble(xfrm.Attr("rot") ?? "") ?? 0) / 60_000;
        var flipH = xfrm.Attr("flipH") == "1";
        var flipV = xfrm.Attr("flipV") == "1";
        var geometry = spPr.Child("prstGeom");
        var preset = geometry?.Attr("prst") ?? "rect";
        var style = node.Child("style");

        // Заливка: власна в spPr, інакше з посилання стилю (`fillRef`).
        Fill fill = Fill.None;
        if (spPr.Child("noFill") != null) fill = Fill.None;
        else if (spPr.Child("solidFill") is { } solid && ColorOf(solid, theme) is { } solidColor) fill = new Fill.Solid(solidColor);
        else if (GradientIn(spPr, theme) is { } gradient) fill = new Fill.GradientCase(gradient);
        else if (spPr.Descendants("blip").FirstOrDefault() is { } blip && EmbedID(blip) is { } blipID
                 && relations.TryGetValue(blipID, out var blipTarget))
            fill = new Fill.Picture(Resolve(blipTarget, part));
        else if (style?.Child("fillRef") is { } fillReference && (SwiftText.ParseInt(fillReference.Attr("idx") ?? "") ?? 0) > 0
                 && ColourIn(fillReference) is { } referenceColor)
            fill = new Fill.Solid(referenceColor);

        // Обведення: `a:ln` у spPr, інакше `lnRef` стилю.
        SlideStyle.RGBA? strokeColor = null;
        var strokeWidth = 0.0;
        if (spPr.Child("ln") is { } line)
        {
            if (line.Child("noFill") == null)
            {
                strokeWidth = SwiftText.ParseDouble(line.Attr("w") ?? "") ?? 12700;
                if (line.Child("solidFill") is { } lineSolid) strokeColor = ColorOf(lineSolid, theme);
                else if (style?.Child("lnRef") is { } reference) strokeColor = ColourIn(reference);
            }
        }
        else if (style?.Child("lnRef") is { } lineReference && SwiftText.ParseInt(lineReference.Attr("idx") ?? "") is { } index && index > 0)
        {
            strokeColor = ColourIn(lineReference);
            strokeWidth = new[] { 6350.0, 12700, 19050 }[Math.Min(index, 3) - 1];
        }

        var adjust = Adjustments(geometry);
        var outline = Outline.Rectangle;
        var points = new List<PointD>();
        var closed = true;
        switch (preset)
        {
            case "rect":
            case "flowChartProcess":
                outline = Outline.Rectangle;
                break;
            case "roundRect":
            case "round1Rect":
            case "round2SameRect":
            case "round2DiagRect":
            case "snip1Rect":
            case "snip2SameRect":
            case "snipRoundRect":
                outline = Outline.RoundedRectangle;
                break;
            case "ellipse":
            case "flowChartConnector":
                outline = Outline.Ellipse;
                break;
            case "line":
            case "straightConnector1":
            case "bentConnector2":
            case "curvedConnector3":
                outline = Outline.Line;
                break;
            case "bentConnector3":
            {
                outline = Outline.Polygon;
                closed = false;
                var middle = (adjust.TryGetValue("adj1", out var adj1) ? adj1 : 50000) / 100_000;
                points = new List<PointD> { new(0, 0), new(middle, 0), new(middle, 1), new(1, 1) };
                break;
            }
            default:
                if (PresetPolygon(preset, local.Width, local.Height, adjust) is { } found)
                {
                    outline = Outline.Polygon;
                    points = found;
                }
                else if (SkippedPresets.Contains(preset))
                {
                    fill = Fill.None;
                    strokeColor = null;
                }
                break;
        }

        // Текст: у власному прямокутнику `txXfrm` (він може відрізнятися від форми — у стрілок і шевронів), інакше у формі.
        var paragraphs = new List<Paragraph>();
        double[]? insets = null;
        var anchor = "top";
        RectD? textRect = null;
        if (node.Child("txBody") is { } body)
        {
            var textBase = new TextBase { Color = ColourIn(style?.Child("fontRef")) };
            paragraphs = ParagraphsIn(node, null, null, textBase);
            if (!paragraphs.Any(p => p.Runs.Any(run => run.Text.Length > 0))) paragraphs = new List<Paragraph>();
            if (body.Child("bodyPr") is { } properties)
            {
                double Inset(string name, double fallback, double divisor) =>
                    (SwiftText.ParseDouble(properties.Attr(name) ?? "") ?? fallback) / divisor;
                insets = new[] { Inset("lIns", 91440, b.Canvas.Width), Inset("tIns", 45720, b.Canvas.Height),
                                 Inset("rIns", 91440, b.Canvas.Width), Inset("bIns", 45720, b.Canvas.Height) };
                anchor = properties.Attr("anchor") switch
                {
                    "ctr" => "center",
                    "b" => "bottom",
                    _ => "top",
                };
            }
            textRect = RectangleOf(node.Child("txXfrm"));
        }

        var carriesText = paragraphs.Count > 0;
        var shape = new Shape
        {
            Frame = b.Fraction(local),
            Fill = fill,
            StrokeColor = strokeColor,
            StrokeWidth = strokeColor == null ? 0 : b.LineWidth(strokeWidth),
            Outline = outline,
            Rotation = rotation,
            FlipH = flipH,
            FlipV = flipV,
            Anchor = anchor,
            Points = points,
            Closed = closed,
            Ancestry = new List<int>(b.Ancestry),
            IsDecoration = b.Decoration,
        };
        if (carriesText && textRect == null)
        {
            shape.Paragraphs = paragraphs;
            shape.Insets = insets;
        }
        if (!(shape.Fill is Fill.NoneCase && strokeColor == null && shape.Paragraphs.Count == 0)) b.Shapes.Add(shape);

        if (carriesText && textRect is { } textFrame)
        {
            var textRotation = (SwiftText.ParseDouble(node.Child("txXfrm")?.Attr("rot") ?? "") ?? 0) / 60_000;
            b.Shapes.Add(new Shape
            {
                Frame = b.Fraction(textFrame),
                Paragraphs = paragraphs,
                Rotation = textRotation,
                Anchor = anchor,
                Insets = insets,
                Ancestry = new List<int>(b.Ancestry),
                IsDecoration = b.Decoration,
            });
        }
    }

    /// Заготовки, яких ми не вміємо малювати (дуги й вигнуті стрілки циклів): краще нічого, ніж прямокутник.
    private static readonly HashSet<string> SkippedPresets = new(StringComparer.Ordinal)
    {
        "circularArrow", "blockArc", "arc", "curvedRightArrow", "curvedLeftArrow", "curvedUpArrow", "curvedDownArrow",
        "leftCircularArrow", "leftRightCircularArrow", "swooshArrow", "uturnArrow", "curvedConnector2",
    };

    /// Вершини заготовок у частках рамки (0…1) — лише прямі: стрілки, шеврони, трикутники, ромб, шестикутник, плюс.
    internal static List<PointD>? PresetPolygon(string preset, double width, double height, Dictionary<string, double> adjust)
    {
        var shortSide = Math.Min(width, height);
        if (!(width > 0) || !(height > 0)) return null;
        static PointD P(double x, double y) => new(x, y);
        double Adj(string name, double fallback) => adjust.TryGetValue(name, out var value) ? value : fallback;
        switch (preset)
        {
            case "triangle":
            {
                var apex = Adj("adj", 50000) / 100_000;
                return new List<PointD> { P(apex, 0), P(1, 1), P(0, 1) };
            }
            case "rtTriangle":
                return new List<PointD> { P(0, 0), P(1, 1), P(0, 1) };
            case "diamond":
                return new List<PointD> { P(0.5, 0), P(1, 0.5), P(0.5, 1), P(0, 0.5) };
            case "parallelogram":
            {
                var shift = Math.Min(width * 2 / 3, shortSide * Adj("adj", 25000) / 100_000) / width;
                return new List<PointD> { P(shift, 0), P(1, 0), P(1 - shift, 1), P(0, 1) };
            }
            case "trapezoid":
            {
                var shift = shortSide * Adj("adj", 25000) / 100_000 / width;
                return new List<PointD> { P(shift, 0), P(1 - shift, 0), P(1, 1), P(0, 1) };
            }
            case "homePlate":
            {
                var head = Math.Min(1, shortSide * Adj("adj", 50000) / 100_000 / width);
                return new List<PointD> { P(0, 0), P(1 - head, 0), P(1, 0.5), P(1 - head, 1), P(0, 1) };
            }
            case "chevron":
            {
                var head = Math.Min(1, shortSide * Adj("adj", 50000) / 100_000 / width);
                return new List<PointD> { P(0, 0), P(1 - head, 0), P(1, 0.5), P(1 - head, 1), P(0, 1), P(head, 0.5) };
            }
            case "rightArrow":
            case "leftArrow":
            {
                var shaft = Adj("adj1", 50000) / 100_000;
                var head = Math.Min(1, shortSide * Adj("adj2", 50000) / 100_000 / width);
                double top = 0.5 - shaft / 2, bottom = 0.5 + shaft / 2;
                var right = new List<PointD> { P(0, top), P(1 - head, top), P(1 - head, 0), P(1, 0.5), P(1 - head, 1), P(1 - head, bottom), P(0, bottom) };
                return preset == "rightArrow" ? right : right.Select(p => P(1 - p.X, p.Y)).ToList();
            }
            case "upArrow":
            case "downArrow":
            {
                var shaft = Adj("adj1", 50000) / 100_000;
                var head = Math.Min(1, shortSide * Adj("adj2", 50000) / 100_000 / height);
                double left = 0.5 - shaft / 2, right = 0.5 + shaft / 2;
                var down = new List<PointD> { P(left, 0), P(right, 0), P(right, 1 - head), P(1, 1 - head), P(0.5, 1), P(0, 1 - head), P(left, 1 - head) };
                return preset == "downArrow" ? down : down.Select(p => P(p.X, 1 - p.Y)).ToList();
            }
            case "leftRightArrow":
            {
                var shaft = Adj("adj1", 50000) / 100_000;
                var head = Math.Min(0.5, shortSide * Adj("adj2", 50000) / 100_000 / width);
                double top = 0.5 - shaft / 2, bottom = 0.5 + shaft / 2;
                return new List<PointD> { P(0, 0.5), P(head, 0), P(head, top), P(1 - head, top), P(1 - head, 0), P(1, 0.5),
                                          P(1 - head, 1), P(1 - head, bottom), P(head, bottom), P(head, 1) };
            }
            case "hexagon":
            {
                var shift = Math.Min(0.5, shortSide * Adj("adj", 25000) / 100_000 / width);
                return new List<PointD> { P(shift, 0), P(1 - shift, 0), P(1, 0.5), P(1 - shift, 1), P(shift, 1), P(0, 0.5) };
            }
            case "plus":
            case "mathPlus":
            {
                var arm = Math.Min(0.5, Adj("adj", 25000) / 100_000);
                return new List<PointD> { P(arm, 0), P(1 - arm, 0), P(1 - arm, arm), P(1, arm), P(1, 1 - arm), P(1 - arm, 1 - arm),
                                          P(1 - arm, 1), P(arm, 1), P(arm, 1 - arm), P(0, 1 - arm), P(0, arm), P(arm, arm) };
            }
            case "pentagon":
                return Enumerable.Range(0, 5).Select(index =>
                {
                    var angle = -Math.PI / 2 + index * 2 * Math.PI / 5;
                    return P(0.5 + 0.5 * Math.Cos(angle), 0.5 + 0.5 * Math.Sin(angle));
                }).ToList();
            default:
                return null;
        }
    }

    /// SmartArt без знімка: ряд блоків із текстами вузлів моделі даних (у довшу сторону рамки).
    private void BuildDiagramFallback(XmlElement model, GraphicBuilder b)
    {
        var items = new List<string>();
        foreach (var point in model.Descendants("pt"))
        {
            var type = point.Attr("type") ?? "node";
            if (type != "node") continue;
            var text = point.Child("t") is { } t ? string.Concat(t.Descendants("t").Select(e => e.InnerText)) : "";
            if (text.Length > 0) items.Add(text);
        }
        if (items.Count == 0) return;
        var count = (double)items.Count;
        var horizontal = b.Size.Width >= b.Size.Height;
        const double gap = 0.2;
        var colour = new SlideStyle.RGBA(1, 1, 1, 1);
        for (var index = 0; index < items.Count; index++)
        {
            RectD box;
            if (horizontal)
            {
                var width = b.Size.Width / (count + gap * (count - 1));
                var height = Math.Min(b.Size.Height, width * 0.9);
                box = new RectD(index * width * (1 + gap), (b.Size.Height - height) / 2, width, height);
            }
            else
            {
                var height = b.Size.Height / (count + gap * (count - 1));
                var width = Math.Min(b.Size.Width, height * 3);
                box = new RectD((b.Size.Width - width) / 2, index * height * (1 + gap), width, height);
            }
            b.Shapes.Add(new Shape
            {
                Frame = b.Fraction(box),
                Fill = new Fill.Solid(Accent(0)),
                Outline = Outline.RoundedRectangle,
                Paragraphs = new List<Paragraph>
                {
                    new()
                    {
                        Runs = new List<Run> { new(items[index], 20, false, false, false, colour, ResolvedFont("+mn-lt")) },
                        Alignment = "center",
                        Indent = 0,
                        Bullet = null,
                    },
                },
                Anchor = "center",
                Ancestry = new List<int>(b.Ancestry),
                IsDecoration = b.Decoration,
            });
        }
    }
}
