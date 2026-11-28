// =============================================================================
//  PPTXGraphicsCheck.cs — перевірка таблиць, діаграм і SmartArt (з Presentation/PPTXGraphicsCheck.swift)
// =============================================================================
//  Пробна презентація `Scripts/make-graphics-pptx.py` (8 слайдів). Числа, а не
//  «на око»: де стоїть клітинка, якого вона кольору, у скільки вищий стовпець,
//  яку частку круга займає сектор — і пікселі готового кадру. Ті самі пункти з
//  тими самими допусками, що на Mac (`slovo-scan --pptx-graphics`,
//  `--check=презентація-графіка`) і в Android. Відмінність одна: на Mac кадр
//  у просторі кольору пристрою, і піксель порівнюється з перерахованим
//  кольором; тут (Skia) — з числом із файла.
// =============================================================================

using System.Globalization;

namespace Slovo.Core;

public static class PPTXGraphicsCheck
{
    public sealed record Result(string Name, bool Ok, string Detail);

    // ── Помічники ───────────────────────────────────────────────────────────

    private static bool Near(SlideStyle.RGBA? color, int hex, double tolerance = 3.0 / 255)
    {
        if (color is not { } c) return false;
        return Math.Abs(c.Red - ((hex >> 16) & 0xFF) / 255.0) <= tolerance
               && Math.Abs(c.Green - ((hex >> 8) & 0xFF) / 255.0) <= tolerance
               && Math.Abs(c.Blue - (hex & 0xFF) / 255.0) <= tolerance;
    }

    private static string Hex(SlideStyle.RGBA? color)
    {
        if (color is not { } c) return "—";
        static int Byte(double value) => (int)Math.Round(value * 255, MidpointRounding.AwayFromZero);
        return $"{Byte(c.Red):X2}{Byte(c.Green):X2}{Byte(c.Blue):X2}";
    }

    private static SlideStyle.RGBA? FillColor(PPTXDocument.Shape? shape) => shape?.Fill is PPTXDocument.Fill.Solid solid ? solid.Color : null;

    private static string TextOf(PPTXDocument.Shape shape) => string.Concat(shape.Paragraphs.SelectMany(p => p.Runs).Select(r => r.Text));

    private static PPTXDocument.Shape? ShapeWith(PPTXDocument.Slide slide, string wanted) => slide.Shapes.FirstOrDefault(s => TextOf(s) == wanted);

    private static string F4(double value) => value.ToString("0.0000", CultureInfo.InvariantCulture);
    private static string F3(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    /// Площа многокутника в EMU² (шнурування).
    private static double Area(PPTXDocument.Shape shape, SizeD canvas)
    {
        var points = shape.Points.Select(p => new PointD((shape.Frame.X + p.X * shape.Frame.Width) * canvas.Width,
                                                         (shape.Frame.Y + p.Y * shape.Frame.Height) * canvas.Height)).ToList();
        if (points.Count <= 2) return 0;
        var sum = 0.0;
        for (var index = 0; index < points.Count; index++)
        {
            var a = points[index];
            var b = points[(index + 1) % points.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Abs(sum) / 2;
    }

    /// Колір пікселя кадру в точці (частки кадру).
    private static SlideStyle.RGBA? Pixel(SkiaSharp.SKBitmap? image, PointD point)
    {
        if (image == null) return null;
        var x = (int)(point.X * image.Width);
        var y = (int)(point.Y * image.Height);
        if (x < 0 || y < 0 || x >= image.Width || y >= image.Height) return null;
        var pixel = image.GetPixel(x, y);
        return new SlideStyle.RGBA(pixel.Red / 255.0, pixel.Green / 255.0, pixel.Blue / 255.0, 1);
    }

    // ── Перевірка ───────────────────────────────────────────────────────────

    public static List<Result> Run(PPTXDocument document)
    {
        var results = new List<Result>();
        void Add(string name, bool ok, string detail) => results.Add(new Result(name, ok, detail));
        if (document.Slides.Count < 8)
            return new List<Result> { new("Пробна презентація має 8 слайдів", false, $"слайдів {document.Slides.Count}") };
        var canvas = document.CanvasSize;
        var slides = document.Slides;
        var size = new SizeD(1280, 720);

        // 1. Таблиця зі стилем.
        {
            var slide = slides[0];
            var head = ShapeWith(slide, "Служіння");
            var band1 = ShapeWith(slide, "Недільне зібрання");
            var band2 = ShapeWith(slide, "Молодіжне");
            var headWidth = head?.Frame.Width ?? 0;
            var expectedWidth = (3_000_000.0 + 2_600_000) / canvas.Width;
            var headRun = head?.Paragraphs.FirstOrDefault()?.Runs.FirstOrDefault();
            var lines = slide.Shapes.Count(s => s.Outline == PPTXDocument.Outline.Line && Near(s.StrokeColor, 0xFFFFFF));
            var lighter = (FillColor(band2)?.Red ?? 0) > (FillColor(band1)?.Red ?? 1);
            var ok = Near(FillColor(head), 0x4472C4) && Math.Abs(headWidth - expectedWidth) < 0.001
                     && Near(headRun?.Color, 0xFFFFFF) && headRun?.IsBold == true
                     && Near(FillColor(band1), 0xC7D1EB, 12.0 / 255) && lighter && lines >= 10;
            Add("Таблиця зі стилем: шапка, злиття, смуги", ok,
                $"шапка {Hex(FillColor(head))} ширина {F4(headWidth)} (чекали {F4(expectedWidth)}), текст шапки {Hex(headRun?.Color)} жирний: {(headRun?.IsBold == true ? "так" : "ні")}; "
                + $"смуга 1 {Hex(FillColor(band1))}, смуга 2 {Hex(FillColor(band2))}; білих меж {lines}");
        }

        // 2. Таблиця без стилю.
        {
            var slide = slides[1];
            var total = ShapeWith(slide, "Підсумок");
            var rowA = ShapeWith(slide, "Ряд A");
            var two = ShapeWith(slide, "2");
            var black = slide.Shapes.Where(s => s.Outline == PPTXDocument.Outline.Line && Near(s.StrokeColor, 0x000000)).ToList();
            var width = Math.Abs((black.FirstOrDefault()?.StrokeWidth ?? 0) - 19050 / canvas.Height) < 1e-9;
            var ok = Near(FillColor(total), 0xC00000) && Math.Abs((total?.Frame.Width ?? 0) - 9_600_000 / canvas.Width) < 0.001
                     && Math.Abs((rowA?.Frame.Height ?? 0) - 1_600_000 / canvas.Height) < 0.001 && rowA?.Anchor == "center"
                     && two?.Anchor == "bottom" && two?.Paragraphs.FirstOrDefault()?.Alignment == "right" && black.Count >= 16 && width;
            Add("Таблиця без стилю: свої заливки, межі, об'єднання", ok,
                $"«Підсумок» {Hex(FillColor(total))} ширина {F4(total?.Frame.Width ?? 0)}, «Ряд A» висота {F4(rowA?.Frame.Height ?? 0)} ({rowA?.Anchor ?? "—"}), "
                + $"«2» {two?.Anchor ?? "—"}/{two?.Paragraphs.FirstOrDefault()?.Alignment ?? "—"}; чорних меж {black.Count}");
        }

        // 3. Стовпчаста діаграма.
        {
            var slide = slides[2];
            // Квадратик легенди — теж синій прямокутник; стовпці від нього відрізняє висота.
            var blue = slide.Shapes.Where(s => s.Outline == PPTXDocument.Outline.Rectangle && Near(FillColor(s), 0x4472C4) && s.Paragraphs.Count == 0
                                               && s.Frame.Height > 0.03)
                .OrderBy(s => s.Frame.X).ToList();
            var heights = blue.Select(s => s.Frame.Height).ToList();
            var ratio = heights.Count == 4 && heights[0] > 0 ? heights[3] / heights[0] : 0;
            var texts = slide.Shapes.Select(TextOf).ToHashSet();
            var wanted = new[] { "Відвідуваність за місяцями", "Січень", "Квітень", "180", "165", "Присутні", "Нові", "Діти" };
            var missing = wanted.Where(w => !texts.Contains(w)).ToList();
            var sameBottom = blue.Count == 4 && blue.All(s => Math.Abs(s.Frame.MaxY() - blue[0].Frame.MaxY()) < 1e-6);
            Add("Стовпчаста діаграма: висоти за кешем значень", blue.Count == 4 && Math.Abs(ratio - 165.0 / 120) < 0.005 && sameBottom && missing.Count == 0,
                $"синіх стовпців {blue.Count}, висота 165/120 = {F4(ratio)} (чекали {F4(165.0 / 120)}), спільна основа: {(sameBottom ? "так" : "ні")}; "
                + $"бракує підписів: {(missing.Count == 0 ? "—" : string.Join(", ", missing))}");
        }

        // 4. Лінії з маркерами й складена гістограма.
        {
            var slide = slides[3];
            var lines = slide.Shapes.Where(s => s.Outline == PPTXDocument.Outline.Polygon && !s.Closed).ToList();
            var blueLine = lines.Any(s => Near(s.StrokeColor, 0x4472C4));
            var orangeLine = lines.Any(s => Near(s.StrokeColor, 0xED7D31));
            // Маркери рядів — 8 пт; у легенді маркер менший (5 пт), його не рахуємо.
            var markerHeight = 6 * 12_700 / canvas.Height;
            var circles = slide.Shapes.Count(s => s.Outline == PPTXDocument.Outline.Ellipse && Near(FillColor(s), 0x4472C4) && s.Frame.Height > markerHeight);
            var diamonds = slide.Shapes.Count(s => s.Outline == PPTXDocument.Outline.Polygon && s.Closed && s.Points.Count == 4 && Near(FillColor(s), 0xED7D31)
                                                   && s.Frame.Height > markerHeight);
            // Складена: стовпці «А» (4,3 + 2,4 + 2,0) стоять один на одному.
            var stacked = slide.Shapes.Where(s => s.Outline == PPTXDocument.Outline.Rectangle && s.Paragraphs.Count == 0 && s.Frame.X > 0.5).ToList();
            var leftmost = stacked.Count > 0 ? stacked.Min(s => s.Frame.X) : 0;
            var columnA = stacked.Where(s => Math.Abs(s.Frame.X - leftmost) < 1e-6).OrderByDescending(s => s.Frame.MaxY()).ToList();
            var touching = columnA.Count == 3 && Math.Abs(columnA[0].Frame.Y - columnA[1].Frame.MaxY()) < 1e-6
                           && Math.Abs(columnA[1].Frame.Y - columnA[2].Frame.MaxY()) < 1e-6;
            var proportion = columnA.Count == 3 ? columnA[0].Frame.Height / columnA[2].Frame.Height : 0;
            var themeColors = columnA.Count == 3 && Near(FillColor(columnA[0]), 0x4472C4) && Near(FillColor(columnA[1]), 0xED7D31)
                              && Near(FillColor(columnA[2]), 0xA5A5A5);
            Add("Лінії з маркерами й складена гістограма", blueLine && orangeLine && circles == 4 && diamonds == 4 && touching
                    && Math.Abs(proportion - 4.3 / 2.0) < 0.005 && themeColors,
                $"ламаних {lines.Count} (синя {(blueLine ? "є" : "немає")}, помаранчева {(orangeLine ? "є" : "немає")}), кружечків {circles}, ромбів {diamonds}; "
                + $"стовпець «А»: частин {columnA.Count}, стик: {(touching ? "так" : "ні")}, 4,3/2,0 = {F4(proportion)}, кольори теми: {(themeColors ? "так" : "ні")}");
        }

        // 5. Кругова.
        {
            var slide = slides[4];
            var sectors = slide.Shapes.Where(s => s.Outline == PPTXDocument.Outline.Polygon && s.Closed && s.Points.Count > 8).ToList();
            var areas = sectors.Select(s => Area(s, canvas)).ToList();
            var total = areas.Sum();
            var shares = areas.Select(a => total > 0 ? a / total : 0).ToList();
            var expected = new[] { 0.45, 0.25, 0.15, 0.10, 0.05 };
            var sharesOK = shares.Count == 5 && shares.Zip(expected).All(p => Math.Abs(p.First - p.Second) < 0.004);
            var colorsOK = sectors.Count == 5 && sectors.Zip(new[] { 0x4472C4, 0xED7D31, 0xA5A5A5, 0xFFC000, 0x5B9BD5 }).All(p => Near(FillColor(p.First), p.Second));
            var texts = slide.Shapes.Select(TextOf).ToHashSet();
            var labels = new[] { "45%", "25%", "15%", "10%", "5%", "Десятина", "Інше" }.Where(w => !texts.Contains(w)).ToList();
            Add("Кругова діаграма: частки за значеннями", sharesOK && colorsOK && labels.Count == 0,
                $"секторів {sectors.Count}, частки {string.Join(" ", shares.Select(F3))}, кольори: {(colorsOK ? "так" : "ні")}, "
                + $"бракує підписів: {(labels.Count == 0 ? "—" : string.Join(", ", labels))}");
        }

        // 6–7. SmartArt.
        {
            var slide = slides[5];
            var blocks = slide.Shapes.Where(s => s.Outline == PPTXDocument.Outline.RoundedRectangle).ToList();
            var colors = blocks.Select(s => Hex(FillColor(s))).ToList();
            var arrows = slide.Shapes.Count(s => s.Outline == PPTXDocument.Outline.Polygon && s.Points.Count == 7);
            var words = new[] { "Слухати", "Вірити", "Жити" }.Select(w => ShapeWith(slide, w)).Where(s => s != null).Select(s => s!).ToList();
            var white = words.All(s => Near(s.Paragraphs.FirstOrDefault()?.Runs.FirstOrDefault()?.Color, 0xFFFFFF));
            var ok = blocks.Count == 3 && Near(FillColor(blocks[0]), 0x4472C4) && Near(FillColor(blocks[1]), 0xED7D31)
                     && Near(FillColor(blocks[2]), 0x70AD47) && arrows == 2 && words.Count == 3 && white;
            Add("SmartArt: блоки й стрілки зі знімка drawing", ok,
                $"блоків {blocks.Count} ({string.Join(", ", colors)}), стрілок {arrows}, написів {words.Count}, білі: {(white ? "так" : "ні")}");

            var bare = slides[6];
            var boxes = bare.Shapes.Where(s => s.Outline == PPTXDocument.Outline.RoundedRectangle).ToList();
            var names = boxes.Select(TextOf).ToList();
            Add("SmartArt без знімка: ряд блоків за моделлю даних", names.SequenceEqual(new[] { "Один", "Два", "Три", "Чотири" }),
                $"блоків {boxes.Count}: {string.Join(", ", names)}");
        }

        // 8. Група з масштабом.
        {
            var slide = slides[7];
            var left = ShapeWith(slide, "Ліво");
            var expected = 1_500_000.0 * (7_400_000.0 / 8_400_000.0) / canvas.Width;
            var chartBars = slide.Shapes.Count(s => Near(FillColor(s), 0x70AD47) && s.Outline == PPTXDocument.Outline.Rectangle);
            Add("Група: таблиця в масштабі, смугова діаграма", Math.Abs((left?.Frame.Width ?? 0) - expected) < 0.0005 && chartBars == 3,
                $"клітинка «Ліво» {F4(left?.Frame.Width ?? 0)} (чекали {F4(expected)}), зелених смуг {chartBars}");
        }

        // 9. Анімація: частини таблиці й діаграми — одна фігура з номером кадра.
        {
            var slide = slides[2];
            var parts = slide.Shapes.Count(s => s.Ancestry.Contains(2));
            var frames = PPTXTimeline.Frames(slide);
            var frame = frames.TryGetValue(2, out var found) ? found : new RectD(0, 0, 0, 0);
            var chart = new RectD(609_600 / canvas.Width, 1_000_000 / canvas.Height, 10_972_800 / canvas.Width, 5_600_000 / canvas.Height);
            var inside = chart.Inset(-0.001, -0.001).Contains(frame) && frame.Width > chart.Width * 0.8;
            Add("Ефект на кадр діє на всі частини діаграми", parts == slide.Shapes.Count - 1 && inside,
                $"частин із номером кадра {parts} з {slide.Shapes.Count - 1}, рамка анімації {F3(frame.X)},{F3(frame.Y)} {F3(frame.Width)}×{F3(frame.Height)}");
        }

        // 10. Пікселі готових кадрів.
        {
            using var table = PPTXRenderer.Image(slides[0], document, size);
            var headPixel = Pixel(table, new PointD((914_400 + 1_000_000) / canvas.Width, (1_300_000 + 600_000) / canvas.Height));
            using var pie = PPTXRenderer.Image(slides[4], document, size);
            var sectors = slides[4].Shapes.Where(s => s.Outline == PPTXDocument.Outline.Polygon && s.Closed && s.Points.Count > 8).ToList();
            SlideStyle.RGBA? piePixel = null;
            var pieOK = false;
            if (sectors.Count > 0)
            {
                var union = sectors.Skip(1).Aggregate(sectors[0].Frame, (sum, s) => sum.Union(s.Frame));
                var center = new PointD(union.MidX(), union.MidY());
                // Перший сектор (45 %) іде від 12 години за стрілкою: середина — 81°.
                var angle = (81.0 - 90) * Math.PI / 180;
                var radius = union.Height / 2 * 0.35;
                piePixel = Pixel(pie, new PointD(center.X + radius * Math.Cos(angle) * canvas.Height / canvas.Width,
                                                 center.Y + radius * Math.Sin(angle)));
                pieOK = Near(piePixel, 0x4472C4, 6.0 / 255);
            }
            using var art = PPTXRenderer.Image(slides[5], document, size);
            var artPixel = Pixel(art, new PointD((609_600 + 300_000) / canvas.Width, (1_500_000 + 900_000) / canvas.Height));
            Add("Кадр: шапка таблиці, сектор і блок SmartArt мають свої кольори",
                Near(headPixel, 0x4472C4, 6.0 / 255) && pieOK && Near(artPixel, 0x4472C4, 6.0 / 255),
                $"шапка {Hex(headPixel)}, сектор {Hex(piePixel)}, блок {Hex(artPixel)} (чекали 4472C4)");
        }
        return results;
    }
}
