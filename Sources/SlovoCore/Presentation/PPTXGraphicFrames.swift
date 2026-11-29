import Foundation
import CoreGraphics

/// Таблиці (`a:tbl`), діаграми (`c:chart`) і SmartArt (`dgm:*`) у слайді — `p:graphicFrame`.
///
/// Кожну з них розкладаємо на звичайні фігури слайда: прямокутники із заливкою й текстом, лінії, многокутники
/// (частки круга, стрілки, ломані рядів). Далі їх малює той самий `PPTXRenderer`, що й решту слайда, — тому
/// працюють і анімація (фігури мають предком номер кадра, ефект на таблицю діє на всі її частини), і морф, і
/// кадри для зали та передпоказу. Те саме, рядок за рядком, зроблено в Windows (`PPTXGraphicFrames.cs`) та
/// Android (`PptxGraphics.java`): правило власника — три платформи ведуть себе однаково.
///
/// Чого тут немає — і це сказано чесно: висота рядка таблиці береться з файла (PowerPoint сам підганяє її під
/// текст при збереженні, ми — ні), діагональні межі клітинок, 3D-діаграми малюються пласкими, вторинна вісь —
/// лише з власною шкалою без окремого підпису зверху, SmartArt без знімка (`dsp:drawing`) малюється простим
/// рядом блоків за текстами моделі даних.
struct GraphicBuilder {
    let document: PPTXDocument
    /// Лівий верхній кут рамки на слайді (EMU, у системі координат групи, якщо кадр у групі).
    let origin: CGPoint
    let size: CGSize
    let transform: PPTXDocument.GroupTransform?
    let ancestry: [Int]
    let decoration: Bool
    var shapes: [PPTXDocument.Shape] = []

    var canvas: CGSize { document.canvasSize }
    /// EMU в «пункті Слова»: текст малюється в `висота полотна / 540` пікселів на пункт, і розкладка діаграми
    /// рахується в тих самих одиницях, щоб підписи влізали в місця, залишені для них.
    var pt: Double { document.canvasSize.height / 540 }

    /// Рамка в частках полотна; `local` — EMU від лівого верхнього кута кадра.
    func fraction(_ local: CGRect) -> CGRect {
        var rect = CGRect(x: origin.x + local.minX, y: origin.y + local.minY, width: local.width, height: local.height)
        if let transform { rect = transform.apply(rect) }
        return CGRect(x: rect.minX / canvas.width, y: rect.minY / canvas.height,
                      width: rect.width / canvas.width, height: rect.height / canvas.height)
    }

    /// Ширина лінії в частках висоти полотна (група її не змінює — як і в решти фігур).
    func lineWidth(_ emu: Double) -> Double { emu / canvas.height }

    private func base(_ local: CGRect) -> PPTXDocument.Shape {
        var shape = PPTXDocument.Shape(frame: fraction(local), fill: .none, strokeColor: nil, strokeWidth: 0,
                                       outline: .rectangle, paragraphs: [], rotation: 0, flipH: false, flipV: false,
                                       crop: PPTXDocument.Crop(left: 0, top: 0, right: 0, bottom: 0),
                                       anchor: "top", fontScale: 1, autofit: "none", shadow: nil, textShadow: nil)
        shape.ancestry = ancestry
        shape.isDecoration = decoration
        return shape
    }

    mutating func rect(_ local: CGRect, fill: CGColor?, stroke: CGColor? = nil, strokeWidth: Double = 0,
                       outline: PPTXDocument.Outline = .rectangle) {
        guard local.width > 0, local.height > 0, fill != nil || (stroke != nil && strokeWidth > 0) else { return }
        var shape = base(local)
        if let fill { shape.fill = .solid(fill) }
        shape.strokeColor = stroke
        shape.strokeWidth = stroke == nil ? 0 : lineWidth(strokeWidth)
        shape.outline = outline
        shapes.append(shape)
    }

    /// Пряма лінія від `a` до `b` (EMU від кута кадра).
    mutating func line(from a: CGPoint, to b: CGPoint, color: CGColor, width: Double, extend: Double = 0) {
        // `extend` — на скільки подовжити кінці вздовж лінії: межі таблиці сходяться в кутах без щілин.
        var a = a, b = b
        if extend > 0 {
            if a.y == b.y { a.x -= extend; b.x += extend } else if a.x == b.x { a.y -= extend; b.y += extend }
        }
        var shape = base(CGRect(x: min(a.x, b.x), y: min(a.y, b.y), width: abs(b.x - a.x), height: abs(b.y - a.y)))
        shape.outline = .line
        shape.strokeColor = color
        shape.strokeWidth = lineWidth(width)
        // Лінія малюється з лівого верхнього кута в правий нижній; «знизу вгору» — це віддзеркалення по вертикалі.
        shape.flipV = (b.x - a.x) * (b.y - a.y) < 0
        shapes.append(shape)
    }

    /// Многокутник (`closed`) або ламана (`!closed`): вершини в EMU від кута кадра.
    mutating func polygon(_ points: [CGPoint], closed: Bool, fill: CGColor?, stroke: CGColor?, strokeWidth: Double) {
        guard points.count >= 2 else { return }
        let minX = points.map(\.x).min()!, maxX = points.map(\.x).max()!
        let minY = points.map(\.y).min()!, maxY = points.map(\.y).max()!
        let width = max(maxX - minX, 1), height = max(maxY - minY, 1)
        var shape = base(CGRect(x: minX, y: minY, width: width, height: height))
        shape.outline = .polygon
        shape.points = points.map { CGPoint(x: ($0.x - minX) / width, y: ($0.y - minY) / height) }
        shape.closed = closed
        if let fill, closed { shape.fill = .solid(fill) }
        shape.strokeColor = stroke
        shape.strokeWidth = stroke == nil ? 0 : lineWidth(strokeWidth)
        guard shape.strokeColor != nil || closed && fill != nil else { return }
        shapes.append(shape)
    }

    /// Один рядок тексту без полів — підписи осей, легенди, значення. `alignment`: left, center, right.
    mutating func label(_ text: String, in local: CGRect, size points: Double, color: CGColor, bold: Bool = false,
                        alignment: String = "center", anchor: String = "center", rotation: Double = 0,
                        font: String? = nil) {
        guard !text.isEmpty, local.width > 0, local.height > 0 else { return }
        var shape = base(local)
        shape.paragraphs = [PPTXDocument.Paragraph(
            runs: [PPTXDocument.Run(text: text, size: points, isBold: bold, isItalic: false, isUnderlined: false,
                                    color: color, fontName: font)],
            alignment: alignment, indent: 0, bullet: nil)]
        shape.anchor = anchor
        shape.rotation = rotation
        shape.insets = [0, 0, 0, 0]
        shapes.append(shape)
    }
}

extension PPTXDocument {

    // MARK: - Вхід

    func graphicFrame(_ element: XMLElement, relations: [String: String], part: String,
                      transform: GroupTransform?, groups: [Int], decoration: Bool) -> [Shape] {
        guard let box = Self.frame(in: element), box.width > 0, box.height > 0,
              let data = element.descendants(named: "graphicData").first else { return [] }
        let uri = data.attr("uri") ?? ""
        let frameID = Self.shapeID(of: element)
        var builder = GraphicBuilder(document: self, origin: box.origin, size: box.size, transform: transform,
                                     ancestry: frameID != 0 ? groups + [frameID] : groups, decoration: decoration)
        if uri.hasSuffix("/table"), let table = data.child("tbl") {
            buildTable(table, into: &builder)
        } else if uri.hasSuffix("/chart"), let chart = data.child("chart"),
                  let id = chart.attrLocal("id"), let target = relations[id] {
            // Діаграма розкладається там, де вона стоїть на слайді: група міняє її розмір, але не кегль підписів
            // (як і в PowerPoint), тож підписи рахуємо вже в розмірі на слайді.
            let placed = transform.map { $0.apply(box) } ?? box
            builder = GraphicBuilder(document: self, origin: placed.origin, size: placed.size, transform: nil,
                                     ancestry: builder.ancestry, decoration: decoration)
            buildChart(part: Self.resolve(target, from: part), into: &builder)
        } else if uri.hasSuffix("/diagram"), let ids = data.child("relIds") {
            buildDiagram(ids, relations: relations, part: part, into: &builder)
        }
        return builder.shapes
    }

    // MARK: - Кольори

    /// Колір із самого елемента кольору: `srgbClr`, `schemeClr`, `sysClr`, `prstClr`.
    static func colour(element: XMLElement, theme: [String: CGColor]) -> CGColor? {
        switch element.local {
        case "sysClr":
            return element.attr("lastClr").flatMap(color(hex:))
        case "prstClr":
            switch element.attr("val") ?? "" {
            case "black": return CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1)
            case "white": return CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1)
            default: return nil
            }
        default:
            return color(ofColour: element, theme: theme, phClr: nil)
        }
    }

    /// Перший колір серед прямих дітей (`<a:fontRef><a:schemeClr val="lt1"/></a:fontRef>`).
    func colour(in holder: XMLElement?) -> CGColor? {
        guard let holder else { return nil }
        for child in holder.elements {
            if let found = Self.colour(element: child, theme: theme) { return found }
        }
        return nil
    }

    /// Колір акценту теми з урахуванням циклу PowerPoint: після шостого ряду кольори ті самі, але темніші, потім світліші.
    func accent(_ index: Int) -> CGColor {
        let names = ["accent1", "accent2", "accent3", "accent4", "accent5", "accent6"]
        let fallback: [CGColor] = [0x4472C4, 0xED7D31, 0xA5A5A5, 0xFFC000, 0x5B9BD5, 0x70AD47].map(Self.rgbValue)
        let slot = ((index % 6) + 6) % 6
        let base = theme[names[slot]] ?? fallback[slot]
        switch (index / 6) % 4 {
        case 1: return Self.luminance(base, mod: 0.6, off: 0)
        case 2: return Self.luminance(base, mod: 0.8, off: 0.2)
        case 3: return Self.luminance(base, mod: 0.4, off: 0.6)
        default: return base
        }
    }

    static func rgbValue(_ hex: Int) -> CGColor {
        CGColor(srgbRed: Double((hex >> 16) & 0xFF) / 255, green: Double((hex >> 8) & 0xFF) / 255,
                blue: Double(hex & 0xFF) / 255, alpha: 1)
    }

    /// `lumMod` і `lumOff` разом — як у колірних перетворень DrawingML.
    static func luminance(_ color: CGColor, mod: Double, off: Double) -> CGColor {
        guard let parts = color.components, parts.count >= 3 else { return color }
        var (h, s, l) = hsl(Double(parts[0]), Double(parts[1]), Double(parts[2]))
        l = min(1, max(0, l * mod + off))
        let (r, g, b) = rgb(h, s, l)
        return CGColor(srgbRed: r, green: g, blue: b, alpha: color.alpha)
    }

    /// Колір кольору теми: `tx1`/`bg1`, `dk1`… без перетворень.
    func schemeColor(_ name: String) -> CGColor {
        theme[name] ?? Self.defaultScheme(name) ?? CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1)
    }

    // MARK: - Таблиця

    private enum CellFill { case none, solid(CGColor) }

    private struct Border {
        var color: CGColor?     // nil — «без лінії»
        var width: Double       // EMU
        var explicit = false
        var visible: Bool { color != nil && width > 0 }
    }

    private struct StyleLayer {
        var textColor: CGColor?
        var bold: Bool?
        var italic: Bool?
        var fill: CellFill?
        var borders: [String: Border] = [:]
    }

    private func border(from line: XMLElement?, explicit: Bool) -> Border? {
        guard let line else { return nil }
        let width = Double(line.attr("w") ?? "") ?? 12700
        if line.child("noFill") != nil { return Border(color: nil, width: width, explicit: explicit) }
        if let solid = line.child("solidFill"), let color = Self.color(of: solid, theme: theme) {
            return Border(color: color, width: width, explicit: explicit)
        }
        return nil
    }

    private func styleLayer(_ element: XMLElement?) -> StyleLayer? {
        guard let element else { return nil }
        var layer = StyleLayer()
        if let text = element.child("tcTxStyle") {
            if let b = text.attr("b") { layer.bold = b == "on" }
            if let i = text.attr("i") { layer.italic = i == "on" }
            layer.textColor = colour(in: text) ?? colour(in: text.child("fontRef"))
        }
        if let cell = element.child("tcStyle") {
            if let borders = cell.child("tcBdr") {
                for side in borders.elements {
                    let name = side.local
                    if let line = side.child("ln") {
                        if let found = border(from: line, explicit: false) { layer.borders[name] = found }
                    } else if let reference = side.child("lnRef") {
                        let index = Int(reference.attr("idx") ?? "") ?? 0
                        let widths = [6350.0, 12700, 19050]
                        if index <= 0 { layer.borders[name] = Border(color: nil, width: 0) }
                        else if let color = colour(in: reference) {
                            layer.borders[name] = Border(color: color, width: widths[min(index, 3) - 1])
                        }
                    }
                }
            }
            if let fill = cell.child("fill") {
                if fill.child("noFill") != nil { layer.fill = CellFill.none }
                else if let solid = fill.child("solidFill"), let color = Self.color(of: solid, theme: theme) { layer.fill = .solid(color) }
            } else if let reference = cell.child("fillRef"), (Int(reference.attr("idx") ?? "") ?? 0) > 0,
                      let color = colour(in: reference) {
                layer.fill = .solid(color)
            }
        }
        return layer
    }

    /// Стиль таблиці: з `ppt/tableStyles.xml`, а якщо його там немає — вбудований «Medium Style 2» (так PowerPoint
    /// малює таблицю з незаписаним стилем). Невідомий номер без запису — той самий середній стиль із акцентом 1.
    private func tableStyle(id: String?) -> [String: StyleLayer] {
        guard let id, !id.isEmpty else { return [:] }
        var root: XMLElement?
        if let text = try? archive.text("ppt/tableStyles.xml"),
           let document = try? XMLDocument(xmlString: text, options: Self.xmlOptions) {
            root = (try? document.nodes(forXPath: "//*[local-name()='tblStyle'][@styleId='\(id)']"))?.first as? XMLElement
        }
        if root == nil {
            let known: [String: String] = [
                "{2D5ABB26-0587-4C30-8999-92F81FD0307C}": "none",   // No Style, No Grid
                "{5940675A-B579-460E-94D1-54222C63F5DA}": "grid",   // No Style, Table Grid
                "{073A0DAA-6AF3-43AB-8588-CEC1D06C72B9}": "dk1",
                "{21E4AEA4-8DFA-4A89-87EB-49C32662AFE0}": "accent2",
                "{F5AB1C69-6EDB-4FF4-983F-18BD219EF322}": "accent3",
                "{00A15C55-8517-42AA-B614-E9B94910E393}": "accent4",
                "{7DF18680-E054-41AD-8BC1-D1AEF772440D}": "accent5",
                "{93296810-A885-4BE3-A3E7-6D5BEEA58F35}": "accent6",
            ]
            let kind = known[id] ?? "accent1"
            if kind == "none" { return [:] }
            let line = { (width: Int, color: String) in
                "<a:ln w=\"\(width)\"><a:solidFill><a:schemeClr val=\"\(color)\"/></a:solidFill></a:ln>" }
            let xml: String
            if kind == "grid" {
                let l = line(12700, "tx1")
                xml = "<a:tblStyle xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:wholeTbl><a:tcTxStyle><a:schemeClr val=\"tx1\"/></a:tcTxStyle><a:tcStyle><a:tcBdr><a:left>\(l)</a:left><a:right>\(l)</a:right><a:top>\(l)</a:top><a:bottom>\(l)</a:bottom><a:insideH>\(l)</a:insideH><a:insideV>\(l)</a:insideV></a:tcBdr><a:fill><a:noFill/></a:fill></a:tcStyle></a:wholeTbl></a:tblStyle>"
            } else {
                let l12 = line(12700, "lt1"), l38 = line(38100, "lt1")
                let a = kind
                func fill(_ tint: Int?) -> String {
                    "<a:fill><a:solidFill><a:schemeClr val=\"\(a)\">" + (tint.map { "<a:tint val=\"\($0)\"/>" } ?? "") + "</a:schemeClr></a:solidFill></a:fill>"
                }
                let head = "<a:tcTxStyle b=\"on\"><a:schemeClr val=\"lt1\"/></a:tcTxStyle>"
                xml = "<a:tblStyle xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">"
                    + "<a:wholeTbl><a:tcTxStyle><a:schemeClr val=\"dk1\"/></a:tcTxStyle><a:tcStyle><a:tcBdr><a:left>\(l12)</a:left><a:right>\(l12)</a:right><a:top>\(l12)</a:top><a:bottom>\(l12)</a:bottom><a:insideH>\(l12)</a:insideH><a:insideV>\(l12)</a:insideV></a:tcBdr>\(fill(20000))</a:tcStyle></a:wholeTbl>"
                    + "<a:band1H><a:tcStyle><a:tcBdr/>\(fill(40000))</a:tcStyle></a:band1H><a:band1V><a:tcStyle><a:tcBdr/>\(fill(40000))</a:tcStyle></a:band1V>"
                    + "<a:lastCol>\(head)<a:tcStyle><a:tcBdr/>\(fill(nil))</a:tcStyle></a:lastCol><a:firstCol>\(head)<a:tcStyle><a:tcBdr/>\(fill(nil))</a:tcStyle></a:firstCol>"
                    + "<a:lastRow>\(head)<a:tcStyle><a:tcBdr><a:top>\(l38)</a:top></a:tcBdr>\(fill(nil))</a:tcStyle></a:lastRow>"
                    + "<a:firstRow>\(head)<a:tcStyle><a:tcBdr><a:bottom>\(l38)</a:bottom></a:tcBdr>\(fill(nil))</a:tcStyle></a:firstRow></a:tblStyle>"
            }
            root = (try? XMLDocument(xmlString: xml, options: Self.xmlOptions))?.rootElement()
        }
        var result: [String: StyleLayer] = [:]
        for name in ["wholeTbl", "band1H", "band2H", "band1V", "band2V", "firstCol", "lastCol", "firstRow", "lastRow"] {
            if let layer = styleLayer(root?.child(name)) { result[name] = layer }
        }
        return result
    }

    private func buildTable(_ table: XMLElement, into b: inout GraphicBuilder) {
        let columns = (table.child("tblGrid")?.elements.filter { $0.local == "gridCol" } ?? [])
            .map { Double($0.attr("w") ?? "") ?? 0 }
        let rows = table.elements.filter { $0.local == "tr" }
        guard !columns.isEmpty, !rows.isEmpty else { return }
        let rowHeights = rows.map { Double($0.attr("h") ?? "") ?? 0 }
        let nr = rows.count, nc = columns.count
        var xs = [0.0], ys = [0.0]
        for width in columns { xs.append(xs.last! + width) }
        for height in rowHeights { ys.append(ys.last! + height) }

        let properties = table.child("tblPr")
        func flag(_ name: String) -> Bool { ["1", "true"].contains(properties?.attr(name) ?? "") }
        let styleID = properties?.child("tableStyleId")?.text
        let style = tableStyle(id: styleID)

        // Клітинки сіткою: `tc` кожного рядка по порядку — стовпець за стовпцем (продовження злиття теж є в файлі).
        let cells: [[XMLElement?]] = rows.map { row in
            let tcs = row.elements.filter { $0.local == "tc" }
            return (0..<nc).map { $0 < tcs.count ? tcs[$0] : nil }
        }
        // Якому злиттю належить клітинка: (рядок, стовпець) початкової; розміри початкової.
        var origin = (0..<nr).map { r in (0..<nc).map { c in (r, c) } }
        var spans: [[(rows: Int, cols: Int)]] = Array(repeating: Array(repeating: (1, 1), count: nc), count: nr)
        for r in 0..<nr {
            for c in 0..<nc {
                guard let tc = cells[r][c] else { continue }
                if tc.attr("hMerge") == "1" || tc.attr("vMerge") == "1" { continue }
                let gridSpan = max(1, Int(tc.attr("gridSpan") ?? "") ?? 1)
                let rowSpan = max(1, Int(tc.attr("rowSpan") ?? "") ?? 1)
                spans[r][c] = (min(rowSpan, nr - r), min(gridSpan, nc - c))
                for rr in r..<min(nr, r + rowSpan) {
                    for cc in c..<min(nc, c + gridSpan) where rr != r || cc != c { origin[rr][cc] = (r, c) }
                }
            }
        }

        // Стиль клітинки: шари від нижнього до верхнього.
        func layers(row r: Int, col c: Int) -> [(StyleLayer, String)] {
            var list: [(StyleLayer, String)] = []
            if let whole = style["wholeTbl"] { list.append((whole, "whole")) }
            if flag("bandCol") {
                let first = flag("firstCol") ? 1 : 0
                let last = flag("lastCol") ? 1 : 0
                if c >= first, c < nc - last {
                    if let layer = style[(c - first) % 2 == 0 ? "band1V" : "band2V"] { list.append((layer, "col")) }
                }
            }
            if flag("bandRow") {
                let first = flag("firstRow") ? 1 : 0
                let last = flag("lastRow") ? 1 : 0
                if r >= first, r < nr - last {
                    if let layer = style[(r - first) % 2 == 0 ? "band1H" : "band2H"] { list.append((layer, "row")) }
                }
            }
            if flag("firstCol"), c == 0, let layer = style["firstCol"] { list.append((layer, "col")) }
            if flag("lastCol"), c == nc - 1, let layer = style["lastCol"] { list.append((layer, "col")) }
            if flag("firstRow"), r == 0, let layer = style["firstRow"] { list.append((layer, "row")) }
            if flag("lastRow"), r == nr - 1, let layer = style["lastRow"] { list.append((layer, "row")) }
            return list
        }

        // Межі клітинки зі стилю: чотири сторони.
        func styledBorders(row r: Int, col c: Int, _ list: [(StyleLayer, String)]) -> [String: Border] {
            var result: [String: Border] = [:]
            for (layer, scope) in list {
                let atLeft = c == 0, atRight = c == nc - 1, atTop = r == 0, atBottom = r == nr - 1
                var picks: [String: String] = [:]
                switch scope {
                case "row":
                    picks = ["left": atLeft ? "left" : "insideV", "right": atRight ? "right" : "insideV", "top": "top", "bottom": "bottom"]
                case "col":
                    picks = ["left": "left", "right": "right", "top": atTop ? "top" : "insideH", "bottom": atBottom ? "bottom" : "insideH"]
                default:
                    picks = ["left": atLeft ? "left" : "insideV", "right": atRight ? "right" : "insideV",
                             "top": atTop ? "top" : "insideH", "bottom": atBottom ? "bottom" : "insideH"]
                }
                for (side, source) in picks { if let found = layer.borders[source] { result[side] = found } }
            }
            return result
        }

        var gridBorders: [[[String: Border]]] = Array(repeating: Array(repeating: [:], count: nc), count: nr)
        var ownBorders: [[[String: Border]]] = Array(repeating: Array(repeating: [:], count: nc), count: nr)
        var bodies: [Shape] = []
        let canvasWidth = b.canvas.width, canvasHeight = b.canvas.height

        for r in 0..<nr {
            for c in 0..<nc {
                let list = layers(row: r, col: c)
                var sides = styledBorders(row: r, col: c, list)
                // Свої межі клітинки (`a:tcPr/a:lnL…`) сильніші за стильові.
                if let tcPr = cells[r][c]?.child("tcPr") {
                    for (tag, side) in [("lnL", "left"), ("lnR", "right"), ("lnT", "top"), ("lnB", "bottom")] {
                        if let own = border(from: tcPr.child(tag), explicit: true) { sides[side] = own; ownBorders[r][c][side] = own }
                    }
                }
                gridBorders[r][c] = sides

                // Заливка й текст — з початкової клітинки злиття.
                guard origin[r][c] == (r, c), let tc = cells[r][c] else { continue }
                let tcPr = tc.child("tcPr")
                var fill: CGColor?
                var gradient: Gradient?
                if let tcPr, tcPr.child("noFill") != nil { fill = nil }
                else if let tcPr, let solid = tcPr.child("solidFill") { fill = Self.color(of: solid, theme: theme) }
                else if let tcPr, let found = Self.gradient(in: tcPr, theme: theme) { gradient = found }
                else {
                    for (layer, _) in list { if let value = layer.fill { if case .solid(let color) = value { fill = color } else { fill = nil } } }
                }
                var base = TextBase()
                for (layer, _) in list {
                    if let color = layer.textColor { base.color = color }
                    if let bold = layer.bold { base.bold = bold }
                    if let italic = layer.italic { base.italic = italic }
                }
                let paragraphs = self.paragraphs(in: tc, base: base)
                let hasText = paragraphs.contains { $0.runs.contains { !$0.text.isEmpty } }
                guard fill != nil || gradient != nil || hasText else { continue }

                let span = spans[r][c]
                let local = CGRect(x: xs[c], y: ys[r], width: xs[c + span.cols] - xs[c], height: ys[r + span.rows] - ys[r])
                var shape = Shape(frame: b.fraction(local), fill: .none, strokeColor: nil, strokeWidth: 0, outline: .rectangle,
                                  paragraphs: hasText ? paragraphs : [], rotation: 0, flipH: false, flipV: false,
                                  crop: Crop(left: 0, top: 0, right: 0, bottom: 0), anchor: "top",
                                  fontScale: 1, autofit: "none", shadow: nil, textShadow: nil)
                if let fill { shape.fill = .solid(fill) } else if let gradient { shape.fill = .gradient(gradient) }
                switch tcPr?.attr("anchor") {
                case "ctr": shape.anchor = "center"
                case "b": shape.anchor = "bottom"
                default: shape.anchor = "top"
                }
                func margin(_ name: String, _ fallback: Double) -> Double { Double(tcPr?.attr(name) ?? "") ?? fallback }
                shape.insets = [margin("marL", 91440) / canvasWidth, margin("marT", 45720) / canvasHeight,
                                margin("marR", 91440) / canvasWidth, margin("marB", 45720) / canvasHeight]
                shape.ancestry = b.ancestry
                shape.isDecoration = b.decoration
                bodies.append(shape)
            }
        }
        b.shapes.append(contentsOf: bodies)

        // У злитої клітинки межі записано на початковій: вони лежать на всьому зовнішньому краї злиття,
        // а не лише на першому стовпці чи рядку.
        for r in 0..<nr {
            for c in 0..<nc where origin[r][c] != (r, c) {
                let start = origin[r][c]
                let span = spans[start.0][start.1]
                let own = ownBorders[start.0][start.1]
                func fill(_ side: String, when edge: Bool) {
                    if edge, ownBorders[r][c][side] == nil, let value = own[side] { gridBorders[r][c][side] = value }
                }
                fill("top", when: r == start.0)
                fill("bottom", when: r == start.0 + span.rows - 1)
                fill("left", when: c == start.1)
                fill("right", when: c == start.1 + span.cols - 1)
            }
        }

        // Межі поверх заливок. Спільну межу двох клітинок обирає та, що своя, видима, товстіша (за рівності — друга).
        func pick(_ first: Border?, _ second: Border?) -> Border? {
            guard let first else { return second }
            guard let second else { return first }
            if first.explicit != second.explicit { return first.explicit ? first : second }
            if first.visible != second.visible { return first.visible ? first : second }
            return first.width > second.width ? first : second
        }
        // Горизонтальні межі: перед рядком r (r = 0…nr), на ділянці стовпця c.
        for r in 0...nr {
            for c in 0..<nc {
                let above = r > 0 ? gridBorders[r - 1][c]["bottom"] : nil
                let below = r < nr ? gridBorders[r][c]["top"] : nil
                if r > 0, r < nr, origin[r - 1][c] == origin[r][c] { continue }
                guard let edge = pick(above, below), edge.visible, let color = edge.color else { continue }
                b.line(from: CGPoint(x: xs[c], y: ys[r]), to: CGPoint(x: xs[c + 1], y: ys[r]), color: color, width: edge.width, extend: edge.width / 2)
            }
        }
        for c in 0...nc {
            for r in 0..<nr {
                let before = c > 0 ? gridBorders[r][c - 1]["right"] : nil
                let after = c < nc ? gridBorders[r][c]["left"] : nil
                if c > 0, c < nc, origin[r][c - 1] == origin[r][c] { continue }
                guard let edge = pick(before, after), edge.visible, let color = edge.color else { continue }
                b.line(from: CGPoint(x: xs[c], y: ys[r]), to: CGPoint(x: xs[c], y: ys[r + 1]), color: color, width: edge.width, extend: edge.width / 2)
            }
        }
    }

    // MARK: - SmartArt

    private func buildDiagram(_ ids: XMLElement, relations: [String: String], part: String, into b: inout GraphicBuilder) {
        guard let dataID = ids.attrLocal("dm"), let dataTarget = relations[dataID] else { return }
        let dataPart = Self.resolve(dataTarget, from: part)
        let dataText = try? archive.text(dataPart)
        let dataRoot = dataText.flatMap { try? XMLDocument(xmlString: $0, options: Self.xmlOptions) }?.rootElement()
        // Запасний малюнок: у моделі даних `dsp:dataModelExt relId` указує на зв'язок слайда з `drawingN.xml`.
        if let extension_ = dataRoot?.descendants(named: "dataModelExt").first, let id = extension_.attr("relId"),
           let target = relations[id] {
            let drawingPart = Self.resolve(target, from: part)
            if let text = try? archive.text(drawingPart),
               let root = (try? XMLDocument(xmlString: text, options: Self.xmlOptions))?.rootElement(),
               let tree = root.child("spTree") {
                let drawingRelations = Self.relations(of: drawingPart, in: archive)
                buildDrawing(tree, relations: drawingRelations, part: drawingPart, into: &b)
                if !b.shapes.isEmpty { return }
            }
        }
        if let dataRoot { buildDiagramFallback(dataRoot, into: &b) }
    }

    /// Параметри заготовки `a:avLst`: `adj1` → 50000.
    private static func adjustments(of geometry: XMLElement?) -> [String: Double] {
        var result: [String: Double] = [:]
        for guide in geometry?.child("avLst")?.elements ?? [] {
            let formula = guide.attr("fmla") ?? ""
            if formula.hasPrefix("val "), let value = Double(formula.dropFirst(4)), let name = guide.attr("name") {
                result[name] = value
            }
        }
        return result
    }

    private func buildDrawing(_ tree: XMLElement, relations: [String: String], part: String, into b: inout GraphicBuilder) {
        for node in tree.elements {
            switch node.local {
            case "sp", "cxnSp", "pic":
                buildDrawingShape(node, relations: relations, part: part, into: &b)
            case "grpSp":
                buildDrawing(node, relations: relations, part: part, into: &b)
            default:
                break
            }
        }
    }

    private func rectangle(of xfrm: XMLElement?) -> CGRect? {
        guard let off = xfrm?.child("off"), let ext = xfrm?.child("ext"),
              let x = Double(off.attr("x") ?? ""), let y = Double(off.attr("y") ?? ""),
              let cx = Double(ext.attr("cx") ?? ""), let cy = Double(ext.attr("cy") ?? "") else { return nil }
        return CGRect(x: x, y: y, width: cx, height: cy)
    }

    private func buildDrawingShape(_ node: XMLElement, relations: [String: String], part: String, into b: inout GraphicBuilder) {
        guard let spPr = node.child("spPr"), let xfrm = spPr.child("xfrm"), let local = rectangle(of: xfrm),
              local.width >= 0, local.height >= 0 else { return }
        let rotation = (Double(xfrm.attr("rot") ?? "") ?? 0) / 60_000
        let flipH = xfrm.attr("flipH") == "1", flipV = xfrm.attr("flipV") == "1"
        let geometry = spPr.child("prstGeom")
        let preset = geometry?.attr("prst") ?? "rect"
        let style = node.child("style")

        // Заливка: власна в spPr, інакше з посилання стилю (`fillRef`).
        var fill = Fill.none
        if spPr.child("noFill") != nil { fill = .none }
        else if let solid = spPr.child("solidFill"), let color = Self.color(of: solid, theme: theme) { fill = .solid(color) }
        else if let gradient = Self.gradient(in: spPr, theme: theme) { fill = .gradient(gradient) }
        else if let blip = spPr.descendants(named: "blip").first, let id = Self.embedID(of: blip), let target = relations[id] {
            fill = .picture(Self.resolve(target, from: part))
        }
        else if let reference = style?.child("fillRef"), (Int(reference.attr("idx") ?? "") ?? 0) > 0,
                let color = colour(in: reference) { fill = .solid(color) }

        // Обведення: `a:ln` у spPr, інакше `lnRef` стилю.
        var strokeColor: CGColor?
        var strokeWidth = 0.0
        if let line = spPr.child("ln") {
            if line.child("noFill") == nil {
                strokeWidth = Double(line.attr("w") ?? "") ?? 12700
                if let solid = line.child("solidFill") { strokeColor = Self.color(of: solid, theme: theme) }
                else if let reference = style?.child("lnRef") { strokeColor = colour(in: reference) }
            }
        } else if let reference = style?.child("lnRef"), let index = Int(reference.attr("idx") ?? ""), index > 0 {
            strokeColor = colour(in: reference)
            strokeWidth = [6350.0, 12700, 19050][min(index, 3) - 1]
        }

        let adjust = Self.adjustments(of: geometry)
        var outline = Outline.rectangle
        var points: [CGPoint] = []
        var closed = true
        switch preset {
        case "rect", "flowChartProcess": outline = .rectangle
        case "roundRect", "round1Rect", "round2SameRect", "round2DiagRect", "snip1Rect", "snip2SameRect", "snipRoundRect":
            outline = .roundedRectangle
        case "ellipse", "flowChartConnector": outline = .ellipse
        case "line", "straightConnector1", "bentConnector2", "curvedConnector3": outline = .line
        case "bentConnector3":
            outline = .polygon
            closed = false
            let middle = (adjust["adj1"] ?? 50000) / 100_000
            points = [CGPoint(x: 0, y: 0), CGPoint(x: middle, y: 0), CGPoint(x: middle, y: 1), CGPoint(x: 1, y: 1)]
        default:
            if let found = Self.presetPolygon(preset, width: local.width, height: local.height, adjust: adjust) {
                outline = .polygon
                points = found
            } else if Self.skippedPresets.contains(preset) {
                fill = .none
                strokeColor = nil
            }
        }

        // Текст: у власному прямокутнику `txXfrm` (він може відрізнятися від форми — у стрілок і шевронів), інакше у формі.
        var paragraphs: [Paragraph] = []
        var insets: [Double]?
        var anchor = "top"
        var textRect: CGRect?
        if let body = node.child("txBody") {
            var base = TextBase()
            base.color = colour(in: style?.child("fontRef"))
            paragraphs = self.paragraphs(in: node, base: base)
            if !paragraphs.contains(where: { $0.runs.contains { !$0.text.isEmpty } }) { paragraphs = [] }
            if let properties = body.child("bodyPr") {
                func inset(_ name: String, _ fallback: Double, _ divisor: Double) -> Double {
                    (Double(properties.attr(name) ?? "") ?? fallback) / divisor
                }
                insets = [inset("lIns", 91440, b.canvas.width), inset("tIns", 45720, b.canvas.height),
                          inset("rIns", 91440, b.canvas.width), inset("bIns", 45720, b.canvas.height)]
                switch properties.attr("anchor") {
                case "ctr": anchor = "center"
                case "b": anchor = "bottom"
                default: anchor = "top"
                }
            }
            textRect = rectangle(of: node.child("txXfrm"))
        }

        let carriesText = !paragraphs.isEmpty
        var body = Shape(frame: b.fraction(local), fill: fill, strokeColor: strokeColor,
                         strokeWidth: strokeColor == nil ? 0 : b.lineWidth(strokeWidth), outline: outline,
                         paragraphs: [], rotation: rotation, flipH: flipH, flipV: flipV,
                         crop: Crop(left: 0, top: 0, right: 0, bottom: 0), anchor: anchor,
                         fontScale: 1, autofit: "none", shadow: nil, textShadow: nil)
        body.points = points
        body.closed = closed
        body.ancestry = b.ancestry
        body.isDecoration = b.decoration
        if carriesText, textRect == nil {
            body.paragraphs = paragraphs
            body.insets = insets
        }
        if case .none = fill, strokeColor == nil, body.paragraphs.isEmpty { /* порожня — пропускаємо */ }
        else { b.shapes.append(body) }

        if carriesText, let textRect {
            let textRotation = (Double(node.child("txXfrm")?.attr("rot") ?? "") ?? 0) / 60_000
            var text = Shape(frame: b.fraction(textRect), fill: .none, strokeColor: nil, strokeWidth: 0, outline: .rectangle,
                             paragraphs: paragraphs, rotation: textRotation, flipH: false, flipV: false,
                             crop: Crop(left: 0, top: 0, right: 0, bottom: 0), anchor: anchor,
                             fontScale: 1, autofit: "none", shadow: nil, textShadow: nil)
            text.insets = insets
            text.ancestry = b.ancestry
            text.isDecoration = b.decoration
            b.shapes.append(text)
        }
    }

    /// Заготовки, яких ми не вміємо малювати (дуги й вигнуті стрілки циклів): краще нічого, ніж прямокутник.
    private static let skippedPresets: Set<String> = [
        "circularArrow", "blockArc", "arc", "curvedRightArrow", "curvedLeftArrow", "curvedUpArrow", "curvedDownArrow",
        "leftCircularArrow", "leftRightCircularArrow", "swooshArrow", "uturnArrow", "curvedConnector2",
    ]

    /// Вершини заготовок у частках рамки (0…1) — лише прямі: стрілки, шеврони, трикутники, ромб, шестикутник, плюс.
    static func presetPolygon(_ preset: String, width: Double, height: Double, adjust: [String: Double]) -> [CGPoint]? {
        let shortSide = min(width, height)
        guard width > 0, height > 0 else { return nil }
        func p(_ x: Double, _ y: Double) -> CGPoint { CGPoint(x: x, y: y) }
        switch preset {
        case "triangle":
            let apex = (adjust["adj"] ?? 50000) / 100_000
            return [p(apex, 0), p(1, 1), p(0, 1)]
        case "rtTriangle":
            return [p(0, 0), p(1, 1), p(0, 1)]
        case "diamond":
            return [p(0.5, 0), p(1, 0.5), p(0.5, 1), p(0, 0.5)]
        case "parallelogram":
            let shift = min(width * 2 / 3, shortSide * (adjust["adj"] ?? 25000) / 100_000) / width
            return [p(shift, 0), p(1, 0), p(1 - shift, 1), p(0, 1)]
        case "trapezoid":
            let shift = shortSide * (adjust["adj"] ?? 25000) / 100_000 / width
            return [p(shift, 0), p(1 - shift, 0), p(1, 1), p(0, 1)]
        case "homePlate":
            let head = min(1, shortSide * (adjust["adj"] ?? 50000) / 100_000 / width)
            return [p(0, 0), p(1 - head, 0), p(1, 0.5), p(1 - head, 1), p(0, 1)]
        case "chevron":
            let head = min(1, shortSide * (adjust["adj"] ?? 50000) / 100_000 / width)
            return [p(0, 0), p(1 - head, 0), p(1, 0.5), p(1 - head, 1), p(0, 1), p(head, 0.5)]
        case "rightArrow", "leftArrow":
            let shaft = (adjust["adj1"] ?? 50000) / 100_000
            let head = min(1, shortSide * (adjust["adj2"] ?? 50000) / 100_000 / width)
            let top = 0.5 - shaft / 2, bottom = 0.5 + shaft / 2
            let right = [p(0, top), p(1 - head, top), p(1 - head, 0), p(1, 0.5), p(1 - head, 1), p(1 - head, bottom), p(0, bottom)]
            return preset == "rightArrow" ? right : right.map { p(1 - $0.x, $0.y) }
        case "upArrow", "downArrow":
            let shaft = (adjust["adj1"] ?? 50000) / 100_000
            let head = min(1, shortSide * (adjust["adj2"] ?? 50000) / 100_000 / height)
            let left = 0.5 - shaft / 2, right = 0.5 + shaft / 2
            let down = [p(left, 0), p(right, 0), p(right, 1 - head), p(1, 1 - head), p(0.5, 1), p(0, 1 - head), p(left, 1 - head)]
            return preset == "downArrow" ? down : down.map { p($0.x, 1 - $0.y) }
        case "leftRightArrow":
            let shaft = (adjust["adj1"] ?? 50000) / 100_000
            let head = min(0.5, shortSide * (adjust["adj2"] ?? 50000) / 100_000 / width)
            let top = 0.5 - shaft / 2, bottom = 0.5 + shaft / 2
            return [p(0, 0.5), p(head, 0), p(head, top), p(1 - head, top), p(1 - head, 0), p(1, 0.5),
                    p(1 - head, 1), p(1 - head, bottom), p(head, bottom), p(head, 1)]
        case "hexagon":
            let shift = min(0.5, shortSide * (adjust["adj"] ?? 25000) / 100_000 / width)
            return [p(shift, 0), p(1 - shift, 0), p(1, 0.5), p(1 - shift, 1), p(shift, 1), p(0, 0.5)]
        case "plus", "mathPlus":
            let arm = min(0.5, (adjust["adj"] ?? 25000) / 100_000)
            return [p(arm, 0), p(1 - arm, 0), p(1 - arm, arm), p(1, arm), p(1, 1 - arm), p(1 - arm, 1 - arm),
                    p(1 - arm, 1), p(arm, 1), p(arm, 1 - arm), p(0, 1 - arm), p(0, arm), p(arm, arm)]
        case "pentagon":
            return (0..<5).map { index in
                let angle = -Double.pi / 2 + Double(index) * 2 * Double.pi / 5
                return p(0.5 + 0.5 * cos(angle), 0.5 + 0.5 * sin(angle))
            }
        default:
            return nil
        }
    }

    /// SmartArt без знімка: ряд блоків із текстами вузлів моделі даних (у довшу сторону рамки).
    private func buildDiagramFallback(_ model: XMLElement, into b: inout GraphicBuilder) {
        var items: [String] = []
        for point in model.descendants(named: "pt") {
            let type = point.attr("type") ?? "node"
            guard type == "node" else { continue }
            let text = point.child("t")?.descendants(named: "t").map { $0.stringValue ?? "" }.joined() ?? ""
            if !text.isEmpty { items.append(text) }
        }
        guard !items.isEmpty else { return }
        let count = Double(items.count)
        let horizontal = b.size.width >= b.size.height
        let gap = 0.2
        let colour = CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1)
        for (index, text) in items.enumerated() {
            let box: CGRect
            if horizontal {
                let width = b.size.width / (count + gap * (count - 1))
                let height = min(b.size.height, width * 0.9)
                box = CGRect(x: Double(index) * width * (1 + gap), y: (b.size.height - height) / 2, width: width, height: height)
            } else {
                let height = b.size.height / (count + gap * (count - 1))
                let width = min(b.size.width, height * 3)
                box = CGRect(x: (b.size.width - width) / 2, y: Double(index) * height * (1 + gap), width: width, height: height)
            }
            var shape = Shape(frame: b.fraction(box), fill: .solid(accent(0)), strokeColor: nil, strokeWidth: 0,
                              outline: .roundedRectangle,
                              paragraphs: [Paragraph(runs: [Run(text: text, size: 20, isBold: false, isItalic: false,
                                                                isUnderlined: false, color: colour,
                                                                fontName: resolved(font: "+mn-lt"))],
                                                     alignment: "center", indent: 0, bullet: nil)],
                              rotation: 0, flipH: false, flipV: false,
                              crop: Crop(left: 0, top: 0, right: 0, bottom: 0), anchor: "center",
                              fontScale: 1, autofit: "none", shadow: nil, textShadow: nil)
            shape.ancestry = b.ancestry
            shape.isDecoration = b.decoration
            b.shapes.append(shape)
        }
    }
}
