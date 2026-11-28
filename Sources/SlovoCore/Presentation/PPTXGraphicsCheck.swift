import Foundation
import CoreGraphics

/// Перевірка таблиць, діаграм і SmartArt на пробній презентації `Scripts/make-graphics-pptx.py` (8 слайдів).
///
/// Числа, а не «на око»: де стоїть клітинка, якого вона кольору, у скільки вищий стовпець, яку частку круга займає
/// сектор — і пікселі готового кадру. Ті самі пункти з тими самими допусками — у Windows (`--core-check --section
/// presentation-graphics`) і Android (`tools/check-pptx-graphics.py`). Кличуть її самоперевірка «Слова»
/// (`--check=презентація-графіка`, файл вбудовано) і `slovo-scan --pptx-graphics <файл>`.
public enum PPTXGraphicsCheck {

    public struct Result {
        public let name: String
        public let ok: Bool
        public let detail: String
    }

    // MARK: - Помічники

    private static func rgb(_ color: CGColor?) -> (Double, Double, Double)? {
        guard let parts = color?.components, parts.count >= 3 else { return nil }
        return (Double(parts[0]), Double(parts[1]), Double(parts[2]))
    }

    private static func near(_ color: CGColor?, _ hex: Int, tolerance: Double = 3.0 / 255) -> Bool {
        guard let (r, g, b) = rgb(color) else { return false }
        return abs(r - Double((hex >> 16) & 0xFF) / 255) <= tolerance
            && abs(g - Double((hex >> 8) & 0xFF) / 255) <= tolerance
            && abs(b - Double(hex & 0xFF) / 255) <= tolerance
    }

    private static func hex(_ color: CGColor?) -> String {
        guard let (r, g, b) = rgb(color) else { return "—" }
        return String(format: "%02X%02X%02X", Int((r * 255).rounded()), Int((g * 255).rounded()), Int((b * 255).rounded()))
    }

    private static func fillColor(_ shape: PPTXDocument.Shape) -> CGColor? {
        if case .solid(let color) = shape.fill { return color }
        return nil
    }

    private static func text(_ shape: PPTXDocument.Shape) -> String {
        shape.paragraphs.flatMap { $0.runs }.map(\.text).joined()
    }

    private static func shape(_ slide: PPTXDocument.Slide, text wanted: String) -> PPTXDocument.Shape? {
        slide.shapes.first { text($0) == wanted }
    }

    /// Площа многокутника в частках полотна (шнурування).
    private static func area(_ shape: PPTXDocument.Shape, canvas: CGSize) -> Double {
        let points = shape.points.map { CGPoint(x: (shape.frame.minX + $0.x * shape.frame.width) * canvas.width,
                                                y: (shape.frame.minY + $0.y * shape.frame.height) * canvas.height) }
        guard points.count > 2 else { return 0 }
        var sum = 0.0
        for index in 0..<points.count {
            let a = points[index], b = points[(index + 1) % points.count]
            sum += Double(a.x * b.y - b.x * a.y)
        }
        return abs(sum) / 2
    }

    /// Колір пікселя кадру в точці (частки кадру).
    private static func pixel(_ image: CGImage?, at point: CGPoint) -> CGColor? {
        guard let image else { return nil }
        let x = Int(point.x * Double(image.width)), y = Int(point.y * Double(image.height))
        guard x >= 0, y >= 0, x < image.width, y < image.height,
              let context = CGContext(data: nil, width: 1, height: 1, bitsPerComponent: 8, bytesPerRow: 4,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let data = context.data else { return nil }
        context.draw(image, in: CGRect(x: -Double(x), y: -Double(image.height - 1 - y),
                                       width: Double(image.width), height: Double(image.height)))
        let bytes = data.assumingMemoryBound(to: UInt8.self)
        return CGColor(red: Double(bytes[0]) / 255, green: Double(bytes[1]) / 255, blue: Double(bytes[2]) / 255, alpha: 1)
    }

    /// Яким цей колір виходить у кадрі. На Mac кадр — у просторі пристрою, і колір файла (`CGColor(red:…)`) у ньому
    /// перераховується; пікселі порівнюємо з тим самим перерахунком, а не з числом із файла.
    private static func rendered(_ hex: Int) -> CGColor? {
        guard let context = CGContext(data: nil, width: 1, height: 1, bitsPerComponent: 8, bytesPerRow: 4,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let data = context.data else { return nil }
        context.setFillColor(CGColor(red: Double((hex >> 16) & 0xFF) / 255, green: Double((hex >> 8) & 0xFF) / 255,
                                     blue: Double(hex & 0xFF) / 255, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: 1, height: 1))
        let bytes = data.assumingMemoryBound(to: UInt8.self)
        return CGColor(red: Double(bytes[0]) / 255, green: Double(bytes[1]) / 255, blue: Double(bytes[2]) / 255, alpha: 1)
    }

    private static func same(_ a: CGColor?, _ b: CGColor?, tolerance: Double = 6.0 / 255) -> Bool {
        guard let x = rgb(a), let y = rgb(b) else { return false }
        return abs(x.0 - y.0) <= tolerance && abs(x.1 - y.1) <= tolerance && abs(x.2 - y.2) <= tolerance
    }

    // MARK: - Перевірка

    public static func run(_ document: PPTXDocument) -> [Result] {
        var results: [Result] = []
        func add(_ name: String, _ ok: Bool, _ detail: String) { results.append(Result(name: name, ok: ok, detail: detail)) }
        guard document.slides.count >= 8 else {
            return [Result(name: "Пробна презентація має 8 слайдів", ok: false, detail: "слайдів \(document.slides.count)")]
        }
        let canvas = document.canvasSize
        let slides = document.slides
        let size = CGSize(width: 1280, height: 720)

        // 1. Таблиця зі стилем.
        do {
            let slide = slides[0]
            let head = shape(slide, text: "Служіння")
            let band1 = shape(slide, text: "Недільне зібрання")
            let band2 = shape(slide, text: "Молодіжне")
            let headWidth = head?.frame.width ?? 0
            let expectedWidth = (3_000_000.0 + 2_600_000) / canvas.width
            let headRun = head?.paragraphs.first?.runs.first
            let lines = slide.shapes.filter { $0.outline == .line && near($0.strokeColor, 0xFFFFFF) }.count
            let lighter = (rgb(band2.flatMap(fillColor))?.0 ?? 0) > (rgb(band1.flatMap(fillColor))?.0 ?? 1)
            let ok = near(head.flatMap(fillColor), 0x4472C4) && abs(headWidth - expectedWidth) < 0.001
                && near(headRun?.color, 0xFFFFFF) && headRun?.isBold == true
                && near(band1.flatMap(fillColor), 0xC7D1EB, tolerance: 12.0 / 255) && lighter && lines >= 10
            add("Таблиця зі стилем: шапка, злиття, смуги", ok,
                "шапка \(hex(head.flatMap(fillColor))) ширина " + String(format: "%.4f (чекали %.4f)", headWidth, expectedWidth)
                + ", текст шапки \(hex(headRun?.color)) жирний: \(headRun?.isBold == true ? "так" : "ні"); смуга 1 \(hex(band1.flatMap(fillColor))), "
                + "смуга 2 \(hex(band2.flatMap(fillColor))); білих меж \(lines)")
        }

        // 2. Таблиця без стилю.
        do {
            let slide = slides[1]
            let total = shape(slide, text: "Підсумок")
            let rowA = shape(slide, text: "Ряд A")
            let two = shape(slide, text: "2")
            let black = slide.shapes.filter { $0.outline == .line && near($0.strokeColor, 0x000000) }
            let width = abs((black.first?.strokeWidth ?? 0) - 19050 / canvas.height) < 1e-9
            let ok = near(total.flatMap(fillColor), 0xC00000) && abs((total?.frame.width ?? 0) - 9_600_000 / canvas.width) < 0.001
                && abs((rowA?.frame.height ?? 0) - 1_600_000 / canvas.height) < 0.001 && rowA?.anchor == "center"
                && two?.anchor == "bottom" && two?.paragraphs.first?.alignment == "right" && black.count >= 16 && width
            add("Таблиця без стилю: свої заливки, межі, об'єднання", ok,
                "«Підсумок» \(hex(total.flatMap(fillColor))) ширина " + String(format: "%.4f", total?.frame.width ?? 0)
                + ", «Ряд A» висота " + String(format: "%.4f", rowA?.frame.height ?? 0)
                + " (\(rowA?.anchor ?? "—")), «2» \(two?.anchor ?? "—")/\(two?.paragraphs.first?.alignment ?? "—"); чорних меж \(black.count)")
        }

        // 3. Стовпчаста діаграма.
        do {
            let slide = slides[2]
            // Квадратик легенди — теж синій прямокутник; стовпці від нього відрізняє висота.
            let blue = slide.shapes.filter { $0.outline == .rectangle && near(fillColor($0), 0x4472C4) && $0.paragraphs.isEmpty
                && $0.frame.height > 0.03 }
                .sorted { $0.frame.minX < $1.frame.minX }
            let heights = blue.map(\.frame.height)
            let ratio = heights.count == 4 && heights[0] > 0 ? heights[3] / heights[0] : 0
            let texts = Set(slide.shapes.map(text))
            let wanted = ["Відвідуваність за місяцями", "Січень", "Квітень", "180", "165", "Присутні", "Нові", "Діти"]
            let missing = wanted.filter { !texts.contains($0) }
            let sameBottom = blue.count == 4 && blue.allSatisfy { abs($0.frame.maxY - blue[0].frame.maxY) < 1e-6 }
            add("Стовпчаста діаграма: висоти за кешем значень", blue.count == 4 && abs(ratio - 165.0 / 120) < 0.005 && sameBottom && missing.isEmpty,
                "синіх стовпців \(blue.count), висота 165/120 = " + String(format: "%.4f (чекали %.4f)", ratio, 165.0 / 120)
                + ", спільна основа: \(sameBottom ? "так" : "ні"); бракує підписів: \(missing.isEmpty ? "—" : missing.joined(separator: ", "))")
        }

        // 4. Лінії з маркерами й складена гістограма.
        do {
            let slide = slides[3]
            let lines = slide.shapes.filter { $0.outline == .polygon && !$0.closed }
            let blueLine = lines.contains { near($0.strokeColor, 0x4472C4) }, orangeLine = lines.contains { near($0.strokeColor, 0xED7D31) }
            // Маркери рядів — 8 пт; у легенді маркер менший (5 пт), його не рахуємо.
            let markerHeight = 6 * 12_700 / canvas.height
            let circles = slide.shapes.filter { $0.outline == .ellipse && near(fillColor($0), 0x4472C4) && $0.frame.height > markerHeight }.count
            let diamonds = slide.shapes.filter { $0.outline == .polygon && $0.closed && $0.points.count == 4 && near(fillColor($0), 0xED7D31)
                && $0.frame.height > markerHeight }.count
            // Складена: стовпці «А» (4,3 + 2,4 + 2,0) стоять один на одному.
            let stacked = slide.shapes.filter { $0.outline == .rectangle && $0.paragraphs.isEmpty && $0.frame.minX > 0.5 }
            let columnA = stacked.filter { abs($0.frame.minX - (stacked.map(\.frame.minX).min() ?? 0)) < 1e-6 }.sorted { $0.frame.maxY > $1.frame.maxY }
            let touching = columnA.count == 3 && abs(columnA[0].frame.minY - columnA[1].frame.maxY) < 1e-6 && abs(columnA[1].frame.minY - columnA[2].frame.maxY) < 1e-6
            let proportion = columnA.count == 3 ? columnA[0].frame.height / columnA[2].frame.height : 0
            let themeColors = columnA.count == 3 && near(fillColor(columnA[0]), 0x4472C4) && near(fillColor(columnA[1]), 0xED7D31) && near(fillColor(columnA[2]), 0xA5A5A5)
            add("Лінії з маркерами й складена гістограма", blueLine && orangeLine && circles == 4 && diamonds == 4 && touching
                    && abs(proportion - 4.3 / 2.0) < 0.005 && themeColors,
                "ламаних \(lines.count) (синя \(blueLine ? "є" : "немає"), помаранчева \(orangeLine ? "є" : "немає")), кружечків \(circles), ромбів \(diamonds); "
                + "стовпець «А»: частин \(columnA.count), стик: \(touching ? "так" : "ні"), 4,3/2,0 = " + String(format: "%.4f", proportion)
                + ", кольори теми: \(themeColors ? "так" : "ні")")
        }

        // 5. Кругова.
        do {
            let slide = slides[4]
            let sectors = slide.shapes.filter { $0.outline == .polygon && $0.closed && $0.points.count > 8 }
            let areas = sectors.map { area($0, canvas: canvas) }
            let total = areas.reduce(0, +)
            let shares = areas.map { total > 0 ? $0 / total : 0 }
            let expected = [0.45, 0.25, 0.15, 0.10, 0.05]
            let sharesOK = shares.count == 5 && zip(shares, expected).allSatisfy { abs($0 - $1) < 0.004 }
            let colorsOK = sectors.count == 5 && zip(sectors, [0x4472C4, 0xED7D31, 0xA5A5A5, 0xFFC000, 0x5B9BD5]).allSatisfy { near(fillColor($0.0), $0.1) }
            let texts = Set(slide.shapes.map(text))
            let labels = ["45%", "25%", "15%", "10%", "5%", "Десятина", "Інше"].filter { !texts.contains($0) }
            add("Кругова діаграма: частки за значеннями", sharesOK && colorsOK && labels.isEmpty,
                "секторів \(sectors.count), частки " + shares.map { String(format: "%.3f", $0) }.joined(separator: " ")
                + ", кольори: \(colorsOK ? "так" : "ні"), бракує підписів: \(labels.isEmpty ? "—" : labels.joined(separator: ", "))")
        }

        // 6–7. SmartArt.
        do {
            let slide = slides[5]
            let blocks = slide.shapes.filter { $0.outline == .roundedRectangle }
            let colors = blocks.map { hex(fillColor($0)) }
            let arrows = slide.shapes.filter { $0.outline == .polygon && $0.points.count == 7 }.count
            let words = ["Слухати", "Вірити", "Жити"].compactMap { shape(slide, text: $0) }
            let white = words.allSatisfy { near($0.paragraphs.first?.runs.first?.color, 0xFFFFFF) }
            let ok = blocks.count == 3 && near(fillColor(blocks[0]), 0x4472C4) && near(fillColor(blocks[1]), 0xED7D31)
                && near(fillColor(blocks[2]), 0x70AD47) && arrows == 2 && words.count == 3 && white
            add("SmartArt: блоки й стрілки зі знімка drawing", ok,
                "блоків \(blocks.count) (\(colors.joined(separator: ", "))), стрілок \(arrows), написів \(words.count), білі: \(white ? "так" : "ні")")

            let bare = slides[6]
            let boxes = bare.shapes.filter { $0.outline == .roundedRectangle }
            let names = boxes.map(text)
            add("SmartArt без знімка: ряд блоків за моделлю даних", names == ["Один", "Два", "Три", "Чотири"],
                "блоків \(boxes.count): \(names.joined(separator: ", "))")
        }

        // 8. Група з масштабом.
        do {
            let slide = slides[7]
            let left = shape(slide, text: "Ліво")
            let expected = 1_500_000.0 * (7_400_000.0 / 8_400_000.0) / canvas.width
            let chartBars = slide.shapes.filter { near(fillColor($0), 0x70AD47) && $0.outline == .rectangle }.count
            add("Група: таблиця в масштабі, смугова діаграма", abs((left?.frame.width ?? 0) - expected) < 0.0005 && chartBars == 3,
                "клітинка «Ліво» " + String(format: "%.4f (чекали %.4f)", left?.frame.width ?? 0, expected) + ", зелених смуг \(chartBars)")
        }

        // 9. Анімація: частини таблиці й діаграми — одна фігура з номером кадра.
        do {
            let slide = slides[2]
            let parts = slide.shapes.filter { $0.ancestry.contains(2) }
            let frames = PPTXTimeline.frames(of: slide)
            let frame = frames.byID[2] ?? .zero
            let chart = CGRect(x: 609_600 / canvas.width, y: 1_000_000 / canvas.height,
                               width: 10_972_800 / canvas.width, height: 5_600_000 / canvas.height)
            let inside = chart.insetBy(dx: -0.001, dy: -0.001).contains(frame) && frame.width > chart.width * 0.8
            add("Ефект на кадр діє на всі частини діаграми", parts.count == slide.shapes.count - 1 && inside,
                "частин із номером кадра \(parts.count) з \(slide.shapes.count - 1), рамка анімації "
                + String(format: "%.3f,%.3f %.3f×%.3f", frame.minX, frame.minY, frame.width, frame.height))
        }

        // 10. Пікселі готових кадрів.
        do {
            let table = PPTXRenderer.image(of: slides[0], in: document, size: size)
            let headPixel = pixel(table, at: CGPoint(x: (914_400 + 1_000_000) / canvas.width, y: (1_300_000 + 600_000) / canvas.height))
            let pie = PPTXRenderer.image(of: slides[4], in: document, size: size)
            let sectors = slides[4].shapes.filter { $0.outline == .polygon && $0.closed && $0.points.count > 8 }
            var piePixel: CGColor?
            var pieOK = false
            if let first = sectors.first {
                let union = sectors.dropFirst().reduce(first.frame) { $0.union($1.frame) }
                let center = CGPoint(x: union.midX, y: union.midY)
                // Перший сектор (45 %) іде від 12 години за стрілкою: середина — 81°.
                let angle = (81.0 - 90) * .pi / 180
                let radius = union.height / 2 * 0.35
                piePixel = pixel(pie, at: CGPoint(x: center.x + radius * cos(angle) * canvas.height / canvas.width,
                                                  y: center.y + radius * sin(angle)))
                pieOK = same(piePixel, rendered(0x4472C4))
            }
            let art = PPTXRenderer.image(of: slides[5], in: document, size: size)
            let artPixel = pixel(art, at: CGPoint(x: (609_600 + 300_000) / canvas.width, y: (1_500_000 + 900_000) / canvas.height))
            add("Кадр: шапка таблиці, сектор і блок SmartArt мають свої кольори",
                same(headPixel, rendered(0x4472C4)) && pieOK && same(artPixel, rendered(0x4472C4)),
                "шапка \(hex(headPixel)), сектор \(hex(piePixel)), блок \(hex(artPixel)) (чекали 4472C4 → у кадрі \(hex(rendered(0x4472C4))))")
        }
        return results
    }
}
