import Foundation
import CoreGraphics

/// Діаграми PowerPoint (`ppt/charts/chartN.xml`): стовпці, смуги, лінії, області, кругова, кільцева й точкова.
///
/// Дані беремо з кешу в самому файлі (`c:numCache`, `c:strCache`) — вбудованої книги Excel відкривати не треба й не
/// можна. Розкладка наша: PowerPoint сам розставляє підписи й поля під шрифти, яких тут немає, тому збігу піксель у
/// піксель не буде — збігаються дані, кольори, порядок, шкала осі й місця елементів. Усе складається з тих самих
/// фігур, що й решта слайда (див. `GraphicBuilder`). Ті самі числа й правила — у Windows (`PPTXCharts.cs`) і
/// Android (`PptxCharts.java`).

private struct ChartLabels {
    var value = false, percent = false, category = false, series = false
    var position: String?
    var size: Double?
    var color: CGColor?
    var bold = false
    var format: String?
    var deleted = false
    /// Роздільник частин підпису (`c:separator`); без нього — «; », як в українському Office.
    var separator = "; "
    var any: Bool { !deleted && (value || percent || category || series) }
}

private struct ChartSeries {
    var index = 0
    var name = ""
    var categories: [String] = []
    var values: [Double?] = []
    var xValues: [Double?] = []
    var fill: CGColor?
    var noFill = false
    var line: CGColor?
    var noLine = false
    var lineWidth: Double?
    var pointFills: [Int: CGColor] = [:]
    var marker: String?          // nil — не задано (авто), "none" — без маркера
    var markerSize = 5.0
    var markerFill: CGColor?
    var smooth = false
    var labels: ChartLabels?
    var format = "General"
}

private struct ChartGroup {
    var kind = "bar"             // bar, line, area, pie, doughnut, scatter
    var horizontal = false
    var grouping = "standard"
    var series: [ChartSeries] = []
    var gap = 150.0
    var overlap = 0.0
    var axes: [Int] = []
    var markers = false
    var varyColors = false
    var hole = 50.0
    var firstAngle = 0.0
    var labels: ChartLabels?
    var stacked: Bool { grouping == "stacked" || grouping == "percentStacked" }
}

private struct ChartAxis {
    var id = 0
    var isCategory = true
    var deleted = false
    var position = "b"
    var reversed = false
    var min: Double?, max: Double?, major: Double?
    var gridlines = false
    var gridColor: CGColor?
    var gridWidth = 9525.0
    var lineColor: CGColor?
    var lineWidth = 9525.0
    var lineVisible = false
    /// Чи є в осі своє оформлення (`c:spPr`): без нього PowerPoint малює лінію горизонтальної осі точкової діаграми.
    var hasShapeProperties = false
    var format: String?
    var sourceLinked = true
    var title: String?
    var titleSize: Double?
    var labelSize: Double?
    var labelColor: CGColor?
    var labelsHidden = false
    var labelsLow = false
    var crossAx = 0
    var crossBetween = "between"
}

private struct AxisScale {
    var min: Double
    var max: Double
    var step: Double
    var ticks: [Double]
    func fraction(_ value: Double) -> Double { max > min ? (value - min) / (max - min) : 0 }
}

private struct ChartTextProps {
    var size: Double?
    var bold: Bool?
    var color: CGColor?
    var font: String?
}

extension PPTXDocument {

    // MARK: - Числа

    /// Число за кодом формату Excel: `General`, `0.00`, `#,##0`, `0%`, `0" шт."`. Дат і умов у квадратних дужках немає.
    static func formatNumber(_ value: Double, code rawCode: String?) -> String {
        let code = (rawCode ?? "General").isEmpty ? "General" : rawCode!
        func general(_ number: Double) -> String {
            if number == number.rounded(), abs(number) < 1e15 { return String(format: "%.0f", number) }
            var text = String(format: "%.10g", number)
            if text.contains("e") { return text }
            if text.contains(".") {
                while text.hasSuffix("0") { text.removeLast() }
                if text.hasSuffix(".") { text.removeLast() }
            }
            return text
        }
        if code == "General" || code.lowercased() == "standard" { return general(value) }
        // Секції: `додатні;від'ємні;нуль`.
        let sections = code.components(separatedBy: ";")
        var section = sections[0]
        var number = value
        var minus = ""
        if value < 0 {
            if sections.count > 1 { section = sections[1]; number = -value } else { number = -value; minus = "-" }
        } else if value == 0, sections.count > 2 { section = sections[2] }
        // Розбираємо: літерали (в лапках, після `\`, символи валюти), цифрова частина (`0#?,.`) і `%`.
        var prefix = "", suffix = "", core = ""
        var percent = false
        var quoted = false
        var escaped = false
        var coreStarted = false, coreEnded = false
        var bracket: String?
        for character in section {
            // `[$₴-422]` — грошова одиниця (лишаємо знак), решта в квадратних дужках (колір, умова) ігнорується.
            if let open = bracket {
                if character == "]" {
                    if open.hasPrefix("$") {
                        let symbol = String(open.dropFirst().prefix { $0 != "-" })
                        if coreStarted { suffix.append(symbol); coreEnded = true } else { prefix.append(symbol) }
                    }
                    bracket = nil
                } else { bracket = open + String(character) }
                continue
            }
            if character == "[" && !quoted && !escaped { bracket = ""; continue }
            if escaped { if coreEnded || coreStarted && !core.isEmpty { suffix.append(character) } else { prefix.append(character) }; escaped = false; continue }
            if character == "\\" { escaped = true; continue }
            if character == "\"" { quoted.toggle(); continue }
            if quoted { if coreStarted { suffix.append(character); coreEnded = true } else { prefix.append(character) }; continue }
            switch character {
            case "0", "#", "?", ".", ",":
                if coreEnded { suffix.append(character) } else { core.append(character); coreStarted = true }
            case "%":
                percent = true
                if coreStarted { suffix.append("%"); coreEnded = true } else { prefix.append("%") }
            case "_", "*": break
            default:
                if coreStarted { coreEnded = true; suffix.append(character) } else { prefix.append(character) }
            }
        }
        if core.isEmpty { return minus + prefix + general(number) + suffix }
        if percent { number *= 100 }
        let decimals = core.contains(".") ? core.split(separator: ".", omittingEmptySubsequences: false).last!.filter { $0 == "0" || $0 == "#" || $0 == "?" }.count : 0
        let optional = core.contains(".") ? core.split(separator: ".", omittingEmptySubsequences: false).last!.filter { $0 == "#" }.count : 0
        var text = String(format: "%.\(decimals)f", number)
        if optional > 0, text.contains(".") {
            var removable = optional
            while removable > 0, text.hasSuffix("0") { text.removeLast(); removable -= 1 }
            if text.hasSuffix(".") { text.removeLast() }
        }
        if core.contains(",") {
            let parts = text.split(separator: ".", omittingEmptySubsequences: false)
            var whole = String(parts[0])
            var grouped = ""
            while whole.count > 3 {
                grouped = "," + whole.suffix(3) + grouped
                whole = String(whole.dropLast(3))
            }
            text = whole + grouped + (parts.count > 1 ? "." + parts[1] : "")
        }
        return minus + prefix + text + suffix
    }

    // MARK: - Розбір

    fileprivate func chartColor(_ properties: XMLElement?, _ name: String) -> CGColor? {
        guard let solid = properties?.child(name) else { return nil }
        return Self.color(of: solid, theme: theme)
    }

    /// Заливка з `c:spPr`: (колір, «без заливки»); перехід кольору → перша зупинка.
    fileprivate func chartFill(_ shapeProperties: XMLElement?) -> (color: CGColor?, none: Bool) {
        guard let shapeProperties else { return (nil, false) }
        if shapeProperties.child("noFill") != nil { return (nil, true) }
        if let color = chartColor(shapeProperties, "solidFill") { return (color, false) }
        if let gradient = Self.gradient(in: shapeProperties, theme: theme), let first = gradient.stops.first { return (first.color, false) }
        return (nil, false)
    }

    fileprivate func chartLine(_ shapeProperties: XMLElement?) -> (color: CGColor?, none: Bool, width: Double?) {
        guard let line = shapeProperties?.child("ln") else { return (nil, false, nil) }
        let width = line.attr("w").flatMap(Double.init)
        if line.child("noFill") != nil { return (nil, true, width) }
        return (chartColor(line, "solidFill"), false, width)
    }

    fileprivate func chartText(_ holder: XMLElement?) -> ChartTextProps {
        var result = ChartTextProps()
        guard let holder else { return result }
        let properties = holder.descendants(named: "defRPr").first ?? holder.descendants(named: "rPr").first
        guard let properties else { return result }
        result.size = properties.attr("sz").flatMap(Double.init).map { $0 / 100 }
        if let bold = properties.attr("b") { result.bold = bold == "1" || bold == "true" }
        result.color = chartColor(properties, "solidFill")
        if let latin = properties.child("latin")?.attr("typeface"), !latin.isEmpty { result.font = resolved(font: latin) }
        return result
    }

    /// Текст `c:tx/c:rich` (або `a:p` напряму): абзаци через пробіл; перший `rPr` дає кегль, товщину й колір.
    fileprivate func richText(_ holder: XMLElement?) -> (text: String, props: ChartTextProps)? {
        guard let rich = holder?.descendants(named: "rich").first else { return nil }
        var lines: [String] = []
        var props = chartText(rich)
        for paragraph in rich.elements where paragraph.local == "p" {
            var line = ""
            for run in paragraph.elements where run.local == "r" || run.local == "fld" {
                line += run.child("t")?.stringValue ?? ""
                if let rPr = run.child("rPr") {
                    if let size = rPr.attr("sz").flatMap(Double.init) { props.size = size / 100 }
                    if let bold = rPr.attr("b") { props.bold = bold == "1" || bold == "true" }
                    if let color = chartColor(rPr, "solidFill") { props.color = color }
                }
            }
            if !line.isEmpty { lines.append(line) }
        }
        guard !lines.isEmpty else { return nil }
        return (lines.joined(separator: " "), props)
    }

    fileprivate func cache(_ holder: XMLElement?) -> (points: [Int: String], count: Int, format: String?) {
        guard let holder else { return ([:], 0, nil) }
        var node = holder.descendants(named: "strCache").first ?? holder.descendants(named: "numCache").first
        if node == nil, let level = holder.descendants(named: "lvl").first { node = level }
        guard let node else {
            // `c:tx/c:v` — текст без посилання.
            if let value = holder.child("v") { return ([0: value.stringValue ?? ""], 1, nil) }
            return ([:], 0, nil)
        }
        var points: [Int: String] = [:]
        for point in node.elements where point.local == "pt" {
            if let index = Int(point.attr("idx") ?? "") { points[index] = point.child("v")?.stringValue ?? "" }
        }
        let count = Int(node.child("ptCount")?.attr("val") ?? "") ?? ((points.keys.max() ?? -1) + 1)
        return (points, max(count, (points.keys.max() ?? -1) + 1), node.child("formatCode")?.stringValue)
    }

    fileprivate func readLabels(_ element: XMLElement?) -> ChartLabels? {
        guard let element else { return nil }
        var labels = ChartLabels()
        func on(_ name: String) -> Bool {
            guard let node = element.child(name) else { return false }
            let value = node.attr("val") ?? "1"
            return value == "1" || value == "true"
        }
        labels.deleted = on("delete")
        labels.value = on("showVal")
        labels.percent = on("showPercent")
        labels.category = on("showCatName")
        labels.series = on("showSerName")
        labels.position = element.child("dLblPos")?.attr("val")
        let props = chartText(element.child("txPr"))
        labels.size = props.size
        labels.color = props.color
        labels.bold = props.bold ?? false
        if let format = element.child("numFmt"), format.attr("sourceLinked") != "1" { labels.format = format.attr("formatCode") }
        if let separator = element.child("separator")?.stringValue, !separator.isEmpty { labels.separator = separator }
        return labels
    }

    fileprivate func readSeries(_ element: XMLElement, kind: String) -> ChartSeries {
        var series = ChartSeries()
        series.index = Int(element.child("idx")?.attr("val") ?? "") ?? 0
        if let name = element.child("tx") { series.name = cache(name).points[0] ?? "" }
        let categories = cache(element.child("cat") ?? element.child("xVal"))
        series.categories = (0..<categories.count).map { index in
            let raw = categories.points[index] ?? ""
            if (element.child("cat") ?? element.child("xVal"))?.descendants(named: "numCache").isEmpty == false, let number = Double(raw) {
                return Self.formatNumber(number, code: categories.format)
            }
            return raw
        }
        let values = cache(element.child("val") ?? element.child("yVal"))
        series.values = (0..<values.count).map { values.points[$0].flatMap { Double($0) } }
        series.format = values.format ?? "General"
        if kind == "scatter" {
            let xs = cache(element.child("xVal"))
            series.xValues = (0..<xs.count).map { xs.points[$0].flatMap { Double($0) } }
        }
        let shapeProperties = element.child("spPr")
        let fill = chartFill(shapeProperties)
        series.fill = fill.color
        series.noFill = fill.none
        let line = chartLine(shapeProperties)
        series.line = line.color
        series.noLine = line.none
        series.lineWidth = line.width
        for point in element.elements where point.local == "dPt" {
            guard let index = Int(point.child("idx")?.attr("val") ?? "") else { continue }
            let pointFill = chartFill(point.child("spPr"))
            if let color = pointFill.color ?? chartLine(point.child("spPr")).color { series.pointFills[index] = color }
        }
        if let marker = element.child("marker") {
            series.marker = marker.child("symbol")?.attr("val")
            if let size = marker.child("size")?.attr("val").flatMap(Double.init) { series.markerSize = size }
            series.markerFill = chartFill(marker.child("spPr")).color ?? chartLine(marker.child("spPr")).color
        }
        if let smooth = element.child("smooth") { series.smooth = (smooth.attr("val") ?? "1") != "0" }
        series.labels = readLabels(element.child("dLbls"))
        return series
    }

    fileprivate func readGroups(_ plot: XMLElement) -> [ChartGroup] {
        var groups: [ChartGroup] = []
        for element in plot.elements where element.local.hasSuffix("Chart") {
            var group = ChartGroup()
            switch element.local {
            case "barChart", "bar3DChart": group.kind = "bar"
            case "lineChart", "line3DChart", "stockChart": group.kind = "line"
            case "areaChart", "area3DChart": group.kind = "area"
            case "pieChart", "pie3DChart", "ofPieChart": group.kind = "pie"
            case "doughnutChart": group.kind = "doughnut"
            case "scatterChart", "bubbleChart": group.kind = "scatter"
            default: continue
            }
            group.horizontal = element.child("barDir")?.attr("val") == "bar"
            group.grouping = element.child("grouping")?.attr("val") ?? (group.kind == "bar" ? "clustered" : "standard")
            group.gap = Double(element.child("gapWidth")?.attr("val") ?? "") ?? 150
            group.overlap = Double(element.child("overlap")?.attr("val") ?? "") ?? 0
            group.axes = element.elements.filter { $0.local == "axId" }.compactMap { Int($0.attr("val") ?? "") }
            group.markers = (element.child("marker")?.attr("val") ?? "0") != "0"
            let vary = element.child("varyColors")
            group.varyColors = vary.map { ($0.attr("val") ?? "1") != "0" } ?? (group.kind == "pie" || group.kind == "doughnut")
            group.hole = Double(element.child("holeSize")?.attr("val") ?? "") ?? 50
            group.firstAngle = Double(element.child("firstSliceAng")?.attr("val") ?? "") ?? 0
            group.labels = readLabels(element.child("dLbls"))
            group.series = element.elements.filter { $0.local == "ser" }.map { readSeries($0, kind: group.kind) }
            if group.grouping == "clustered" || group.grouping == "standard" { /* як є */ }
            if group.stacked { group.overlap = 100 }
            groups.append(group)
        }
        return groups
    }

    fileprivate func readAxes(_ plot: XMLElement) -> [Int: ChartAxis] {
        var axes: [Int: ChartAxis] = [:]
        for element in plot.elements where ["catAx", "dateAx", "valAx", "serAx"].contains(element.local) {
            var axis = ChartAxis()
            axis.id = Int(element.child("axId")?.attr("val") ?? "") ?? 0
            axis.isCategory = element.local != "valAx"
            axis.deleted = (element.child("delete")?.attr("val") ?? "0") == "1"
            axis.position = element.child("axPos")?.attr("val") ?? (axis.isCategory ? "b" : "l")
            let scaling = element.child("scaling")
            axis.reversed = scaling?.child("orientation")?.attr("val") == "maxMin"
            axis.min = scaling?.child("min")?.attr("val").flatMap(Double.init)
            axis.max = scaling?.child("max")?.attr("val").flatMap(Double.init)
            axis.major = element.child("majorUnit")?.attr("val").flatMap(Double.init)
            if let grid = element.child("majorGridlines") {
                axis.gridlines = true
                let line = chartLine(grid.child("spPr"))
                axis.gridColor = line.color
                if let width = line.width { axis.gridWidth = width }
                if line.none { axis.gridlines = false }
            }
            if let shapeProperties = element.child("spPr") {
                axis.hasShapeProperties = true
                let line = chartLine(shapeProperties)
                axis.lineVisible = !line.none && line.color != nil
                axis.lineColor = line.color
                if let width = line.width { axis.lineWidth = width }
            } else {
                // Без свого оформлення PowerPoint малює вісь категорій тонкою лінією.
                axis.lineVisible = axis.isCategory
            }
            if let format = element.child("numFmt") {
                axis.format = format.attr("formatCode")
                axis.sourceLinked = format.attr("sourceLinked") == "1"
            }
            if let title = element.child("title"), let rich = richText(title) {
                axis.title = rich.text
                axis.titleSize = rich.props.size
            }
            let props = chartText(element.child("txPr"))
            axis.labelSize = props.size
            axis.labelColor = props.color
            let labelPosition = element.child("tickLblPos")?.attr("val")
            axis.labelsHidden = labelPosition == "none"
            axis.labelsLow = labelPosition == "low"
            axis.crossAx = Int(element.child("crossAx")?.attr("val") ?? "") ?? 0
            axis.crossBetween = element.child("crossBetween")?.attr("val") ?? "between"
            axes[axis.id] = axis
        }
        return axes
    }

    // MARK: - Вхід

    func buildChart(part: String, into b: inout GraphicBuilder) {
        guard let text = try? archive.text(part),
              let root = (try? XMLDocument(xmlString: text, options: Self.xmlOptions))?.rootElement(),
              let chart = root.child("chart"), let plot = chart.child("plotArea") else { return }
        let groups = readGroups(plot)
        guard !groups.isEmpty else { return }
        var painter = ChartPainter(document: self, builder: b, groups: groups, axes: readAxes(plot))
        let baseProps = chartText(root.child("txPr"))
        painter.baseSize = baseProps.size ?? 18
        painter.baseColor = baseProps.color ?? CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1)
        painter.font = baseProps.font ?? resolved(font: "+mn-lt")

        // Область діаграми.
        let areaFill = chartFill(root.child("spPr")).color
        let areaLine = chartLine(root.child("spPr"))
        painter.builder.rect(CGRect(origin: .zero, size: painter.size), fill: areaFill,
                             stroke: areaLine.color, strokeWidth: areaLine.width ?? 9525)
        let plotFill = chartFill(plot.child("spPr")).color

        // Заголовок: свій текст; порожній `c:title` — назва єдиного ряду (так робить PowerPoint).
        if let title = chart.child("title") {
            let rich = richText(title)
            let single = groups.count == 1 && groups[0].series.count == 1 ? groups[0].series[0].name : ""
            let text = rich?.text ?? single
            if !text.isEmpty {
                painter.title = text
                painter.titleSize = rich?.props.size ?? painter.baseSize * 1.2
                painter.titleBold = rich?.props.bold ?? false
                painter.titleColor = rich?.props.color ?? painter.baseColor
            }
        }
        if let legend = chart.child("legend") {
            painter.legendPosition = legend.child("legendPos")?.attr("val") ?? "r"
            let props = chartText(legend.child("txPr"))
            painter.legendSize = props.size ?? painter.baseSize
            painter.legendColor = props.color ?? painter.baseColor
            painter.hasLegend = true
        }
        if let manual = plot.child("layout")?.child("manualLayout") {
            func fraction(_ name: String) -> Double? { manual.child(name)?.attr("val").flatMap(Double.init) }
            if let x = fraction("x"), let y = fraction("y"), let w = fraction("w"), let h = fraction("h"), w > 0, h > 0 {
                painter.manualPlot = CGRect(x: x * painter.size.width, y: y * painter.size.height,
                                            width: w * painter.size.width, height: h * painter.size.height)
                painter.manualIsInner = manual.child("layoutTarget")?.attr("val") != "outer"
            }
        }
        painter.plotFill = plotFill
        painter.paint()
        b = painter.builder
    }
}

// MARK: - Малювання

private struct ChartPainter {
    let document: PPTXDocument
    var builder: GraphicBuilder
    let groups: [ChartGroup]
    let axes: [Int: ChartAxis]
    var baseSize = 18.0
    var baseColor = CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1)
    var font: String?
    var title: String?
    var titleSize = 18.0
    var titleBold = false
    var titleColor = CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1)
    var hasLegend = false
    var legendPosition = "r"
    var legendSize = 18.0
    var legendColor = CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1)
    var manualPlot: CGRect?
    var manualIsInner = true
    var plotFill: CGColor?

    var size: CGSize { builder.size }
    var pt: Double { builder.pt }

    init(document: PPTXDocument, builder: GraphicBuilder, groups: [ChartGroup], axes: [Int: ChartAxis]) {
        self.document = document
        self.builder = builder
        self.groups = groups
        self.axes = axes
    }

    func width(of text: String, size points: Double) -> Double { Double(text.count) * points * pt * 0.55 }
    func gray(_ value: Double) -> CGColor { CGColor(srgbRed: value, green: value, blue: value, alpha: 1) }

    mutating func text(_ string: String, _ rect: CGRect, size points: Double, color: CGColor, bold: Bool = false,
                       alignment: String = "center", anchor: String = "center", rotation: Double = 0) {
        builder.label(string, in: rect, size: points, color: color, bold: bold, alignment: alignment,
                      anchor: anchor, rotation: rotation, font: font)
    }

    // MARK: Розкладка

    mutating func paint() {
        let pad = 0.4 * baseSize * pt
        var region = CGRect(x: pad, y: pad, width: size.width - 2 * pad, height: size.height - 2 * pad)

        if let title {
            let height = titleSize * pt * 1.35
            text(title, CGRect(x: region.minX, y: region.minY, width: region.width, height: height),
                 size: titleSize, color: titleColor, bold: titleBold)
            let used = height + 0.35 * baseSize * pt
            region = CGRect(x: region.minX, y: region.minY + used, width: region.width, height: region.height - used)
        }

        let entries = legendEntries()
        var legendRect: CGRect?
        if hasLegend, !entries.isEmpty {
            let rowHeight = legendSize * pt * 1.5
            let swatch = legendSize * pt * 0.8
            let gap = 0.5 * legendSize * pt
            let widths = entries.map { swatch + gap + width(of: $0.name, size: legendSize) + gap }
            switch legendPosition {
            case "b", "t":
                let total = widths.reduce(0, +)
                let rect = CGRect(x: region.minX + max(0, (region.width - total) / 2),
                                  y: legendPosition == "b" ? region.maxY - rowHeight : region.minY,
                                  width: min(total, region.width), height: rowHeight)
                legendRect = rect
                let used = rowHeight + 0.3 * baseSize * pt
                region = CGRect(x: region.minX, y: legendPosition == "b" ? region.minY : region.minY + used,
                                width: region.width, height: region.height - used)
            default:
                let columnWidth = (widths.max() ?? 0)
                let total = rowHeight * Double(entries.count)
                let left = legendPosition == "l"
                let rect = CGRect(x: left ? region.minX : region.maxX - columnWidth,
                                  y: region.minY + max(0, (region.height - total) / 2),
                                  width: columnWidth, height: min(total, region.height))
                legendRect = rect
                let used = columnWidth + 0.5 * baseSize * pt
                region = CGRect(x: left ? region.minX + used : region.minX, y: region.minY,
                                width: region.width - used, height: region.height)
            }
        }
        if let manualPlot, !manualIsInner { region = manualPlot }

        let pieOnly = groups.allSatisfy { $0.kind == "pie" || $0.kind == "doughnut" }
        if pieOnly {
            let plot = manualPlot ?? region
            if let plotFill { builder.rect(plot, fill: plotFill) }
            paintPies(in: plot)
        } else {
            paintCartesian(region: region)
        }
        if let legendRect { paintLegend(entries, in: legendRect) }
    }

    struct LegendEntry { var name: String; var color: CGColor; var line: Bool; var marker: String? }

    func legendEntries() -> [LegendEntry] {
        var result: [LegendEntry] = []
        for group in groups {
            if (group.kind == "pie" || group.kind == "doughnut"), let series = group.series.first {
                let count = max(series.values.count, series.categories.count)
                for index in 0..<count {
                    result.append(LegendEntry(name: index < series.categories.count ? series.categories[index] : "\(index + 1)",
                                              color: series.pointFills[index] ?? document.accent(index), line: false, marker: nil))
                }
            } else {
                for series in group.series {
                    let isLine = group.kind == "line" || group.kind == "scatter"
                    let color = seriesColor(series, group: group, line: isLine)
                    result.append(LegendEntry(name: series.name.isEmpty ? "Ряд \(series.index + 1)" : series.name,
                                              color: color, line: isLine, marker: markerSymbol(series, group: group)))
                }
            }
        }
        return result
    }

    mutating func paintLegend(_ entries: [LegendEntry], in rect: CGRect) {
        let rowHeight = legendSize * pt * 1.5
        let swatch = legendSize * pt * 0.8
        let gap = 0.5 * legendSize * pt
        var x = rect.minX, y = rect.minY
        let horizontal = legendPosition == "b" || legendPosition == "t"
        for entry in entries {
            let textWidth = width(of: entry.name, size: legendSize)
            let centerY = y + rowHeight / 2
            if entry.line {
                builder.line(from: CGPoint(x: x, y: centerY), to: CGPoint(x: x + swatch, y: centerY), color: entry.color, width: 2.25 * 12700)
                if let marker = entry.marker, marker != "none" {
                    drawMarker(marker, at: CGPoint(x: x + swatch / 2, y: centerY), size: 5 * pt, color: entry.color)
                }
            } else {
                builder.rect(CGRect(x: x, y: centerY - swatch / 2, width: swatch, height: swatch), fill: entry.color)
            }
            text(entry.name, CGRect(x: x + swatch + gap, y: y, width: textWidth * 1.1 + gap, height: rowHeight),
                 size: legendSize, color: legendColor, alignment: "left")
            if horizontal { x += swatch + gap + textWidth + gap } else { y += rowHeight }
        }
    }

    // MARK: Кольори й маркери

    func seriesColor(_ series: ChartSeries, group: ChartGroup, line: Bool) -> CGColor {
        if line { return series.line ?? series.fill ?? document.accent(series.index) }
        return series.fill ?? series.line ?? document.accent(series.index)
    }

    func markerSymbol(_ series: ChartSeries, group: ChartGroup) -> String? {
        guard group.kind == "line" || group.kind == "scatter" else { return nil }
        if let marker = series.marker { return marker == "auto" ? ["diamond", "square", "triangle", "circle"][series.index % 4] : marker }
        if group.kind == "scatter" { return ["diamond", "square", "triangle", "circle"][series.index % 4] }
        return group.markers ? ["diamond", "square", "triangle", "circle"][series.index % 4] : "none"
    }

    mutating func drawMarker(_ symbol: String, at point: CGPoint, size extent: Double, color: CGColor, edge: CGColor? = nil) {
        let half = extent / 2
        let box = CGRect(x: point.x - half, y: point.y - half, width: extent, height: extent)
        switch symbol {
        case "square":
            builder.rect(box, fill: color, stroke: edge, strokeWidth: 9525)
        case "diamond":
            builder.polygon([CGPoint(x: point.x, y: point.y - half), CGPoint(x: point.x + half, y: point.y),
                             CGPoint(x: point.x, y: point.y + half), CGPoint(x: point.x - half, y: point.y)],
                            closed: true, fill: color, stroke: edge, strokeWidth: 9525)
        case "triangle":
            builder.polygon([CGPoint(x: point.x, y: point.y - half), CGPoint(x: point.x + half, y: point.y + half),
                             CGPoint(x: point.x - half, y: point.y + half)],
                            closed: true, fill: color, stroke: edge, strokeWidth: 9525)
        case "none":
            break
        default:
            builder.rect(box, fill: color, stroke: edge, strokeWidth: 9525, outline: .ellipse)
        }
    }

    // MARK: Шкала

    func niceStep(_ raw: Double) -> Double {
        guard raw > 0, raw.isFinite else { return 1 }
        let power = pow(10, floor(log10(raw)))
        let fraction = raw / power
        let factor: Double = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10
        return factor * power
    }

    func makeScale(low: Double, high: Double, axis: ChartAxis?, maxTicks: Int, zeroBased: Bool, percent: Bool) -> AxisScale {
        if percent {
            let step = axis?.major ?? (maxTicks >= 9 ? 0.1 : 0.2)
            let ticks = stride(from: 0.0, through: 1.0 + 1e-9, by: step).map { $0 }
            return AxisScale(min: 0, max: 1, step: step, ticks: ticks)
        }
        var lo = low, hi = high
        var includeZero = zeroBased
        if !includeZero, lo > 0, lo <= hi * 5 / 6 { includeZero = true }
        if includeZero { lo = Swift.min(lo, 0); hi = Swift.max(hi, 0) }
        if hi <= lo { hi = lo + 1 }
        let span = hi - lo
        let step = axis?.major ?? niceStep(span / Double(Swift.max(1, maxTicks)))
        var maximum: Double
        if let fixed = axis?.max { maximum = fixed }
        else if hi <= 0 { maximum = 0 }
        else { maximum = ceil((hi + 0.05 * span) / step - 1e-9) * step }
        var minimum: Double
        if let fixed = axis?.min { minimum = fixed }
        else if lo >= 0 && includeZero { minimum = 0 }
        else if lo >= 0 { minimum = floor((lo - 0.05 * span) / step + 1e-9) * step }
        else { minimum = floor((lo - 0.05 * span) / step + 1e-9) * step }
        if maximum <= minimum { maximum = minimum + step }
        var ticks: [Double] = []
        var value = minimum
        var guardCount = 0
        while value <= maximum + step * 1e-6, guardCount < 200 {
            ticks.append((value * 1e9).rounded() / 1e9)
            value += step
            guardCount += 1
        }
        return AxisScale(min: minimum, max: maximum, step: step, ticks: ticks)
    }

    // MARK: Осі й область побудови

    /// Потрібні значення ряду шкали: мін/макс за даними групи (зі складанням у стопку).
    func dataRange(of groups: [ChartGroup]) -> (Double, Double)? {
        var low = Double.infinity, high = -Double.infinity
        for group in groups {
            switch group.kind {
            case "scatter":
                for series in group.series { for v in series.values { if let v { low = Swift.min(low, v); high = Swift.max(high, v) } } }
            default:
                let count = group.series.map { $0.values.count }.max() ?? 0
                if group.stacked {
                    for index in 0..<count {
                        var positive = 0.0, negative = 0.0
                        for series in group.series { if index < series.values.count, let v = series.values[index] { if v >= 0 { positive += v } else { negative += v } } }
                        low = Swift.min(low, negative); high = Swift.max(high, positive)
                    }
                } else {
                    for series in group.series { for v in series.values { if let v { low = Swift.min(low, v); high = Swift.max(high, v) } } }
                }
            }
        }
        return low <= high ? (low, high) : nil
    }

    mutating func paintCartesian(region: CGRect) {
        let primary = groups.filter { $0.kind != "pie" && $0.kind != "doughnut" }
        guard let first = primary.first else { return }
        let horizontal = first.horizontal && first.kind == "bar"
        let isScatter = first.kind == "scatter"

        // Осі: перша пара — основні, друга вісь значень (якщо є) — допоміжна.
        var valueAxisIDs: [Int] = []
        var categoryAxisID: Int?
        for group in primary {
            for id in group.axes {
                guard let axis = axes[id] else { continue }
                if !axis.isCategory && !isScatter { if !valueAxisIDs.contains(id) { valueAxisIDs.append(id) } }
                else if axis.isCategory, categoryAxisID == nil { categoryAxisID = id }
                else if isScatter, !valueAxisIDs.contains(id) { valueAxisIDs.append(id) }
            }
        }
        // Кожна вісь значень — свої групи.
        func groupsFor(_ id: Int) -> [ChartGroup] { primary.filter { $0.axes.contains(id) } }

        let percent = first.grouping == "percentStacked"
        // У точковій діаграмі горизонтальна вісь — теж вісь значень (перша); її підписи — числа шкали X.
        let categoryAxis = isScatter ? valueAxisIDs.first.flatMap { axes[$0] } : categoryAxisID.flatMap { axes[$0] }
        let categoryCount: Int = {
            if isScatter { return 0 }
            return primary.flatMap { $0.series }.map { Swift.max($0.categories.count, $0.values.count) }.max() ?? 0
        }()
        let categories: [String] = {
            for series in primary.flatMap({ $0.series }) where !series.categories.isEmpty { return series.categories }
            return (0..<categoryCount).map { "\($0 + 1)" }
        }()

        // Попередня шкала (для ширини підписів): за приблизним розміром області.
        let nominalExtent = horizontal ? region.width * 0.7 : region.height * 0.7
        var scales: [Int: AxisScale] = [:]
        var scatterX: AxisScale?
        for (order, id) in valueAxisIDs.enumerated() {
            let axis = axes[id]
            let labelSize = axis?.labelSize ?? baseSize
            let ticks = Swift.max(3, Swift.min(10, Int(nominalExtent / (labelSize * pt * 2.2))))
            let dataGroups = isScatter ? primary : groupsFor(id)
            if isScatter {
                // Точкова діаграма: перша вісь значень — X (за xVal), друга — Y.
                if order == 0 {
                    var low = Double.infinity, high = -Double.infinity
                    for series in primary.flatMap({ $0.series }) { for v in series.xValues { if let v { low = Swift.min(low, v); high = Swift.max(high, v) } } }
                    if low <= high { scatterX = makeScale(low: low, high: high, axis: axis, maxTicks: ticks, zeroBased: false, percent: false) }
                    continue
                }
            }
            guard let range = dataRange(of: dataGroups.isEmpty ? primary : dataGroups) else { continue }
            let zeroBased = primary.contains { $0.kind == "bar" || $0.kind == "area" }
            scales[id] = makeScale(low: range.0, high: range.1, axis: axis, maxTicks: ticks, zeroBased: zeroBased, percent: percent && !isScatter)
        }
        guard let mainID = isScatter ? (valueAxisIDs.count > 1 ? valueAxisIDs[1] : valueAxisIDs.first) : valueAxisIDs.first,
              let mainScale = scales[mainID] else { return }
        let mainAxis = axes[mainID]
        let secondID = isScatter ? nil : (valueAxisIDs.count > 1 ? valueAxisIDs[1] : nil)
        let secondScale = secondID.flatMap { scales[$0] }

        func format(for axis: ChartAxis?, group: [ChartGroup], percent: Bool) -> String {
            if percent { return "0%" }
            if let axis, !axis.sourceLinked, let code = axis.format { return code }
            return group.first?.series.first?.format ?? "General"
        }
        let mainFormat = format(for: mainAxis, group: groupsFor(mainID).isEmpty ? primary : groupsFor(mainID), percent: percent)

        // Поля під підписи осей.
        let valueLabelSize = mainAxis?.labelSize ?? baseSize
        let categoryLabelSize = categoryAxis?.labelSize ?? mainAxis?.labelSize ?? baseSize
        let valueLabels = mainScale.ticks.map { Document.formatNumber($0, code: mainFormat) }
        let showValueLabels = !(mainAxis?.deleted ?? false) && !(mainAxis?.labelsHidden ?? false)
        let showCategoryLabels = !isScatter && !(categoryAxis?.deleted ?? false) && !(categoryAxis?.labelsHidden ?? false)
        let showXLabels = isScatter && scatterX != nil && !(categoryAxis?.deleted ?? false) && !(categoryAxis?.labelsHidden ?? false)
        let xFormat = (categoryAxis.flatMap { !$0.sourceLinked ? $0.format : nil }) ?? "General"
        let xLabels = scatterX?.ticks.map { Document.formatNumber($0, code: xFormat) } ?? []
        let valueLabelWidth = showValueLabels ? (valueLabels.map { width(of: $0, size: valueLabelSize) }.max() ?? 0) + 0.5 * valueLabelSize * pt : 0
        let valueTitleSize = mainAxis?.titleSize ?? baseSize
        let valueTitle = mainAxis?.title
        let valueTitleSpace = valueTitle == nil ? 0.0 : valueTitleSize * pt * 1.6
        let categoryAxisTitle = categoryAxis?.title
        let categoryTitleSize = categoryAxis?.titleSize ?? baseSize
        let categoryTitleSpace = categoryAxisTitle == nil ? 0.0 : categoryTitleSize * pt * 1.6
        let rightSpace = (secondScale != nil ? (secondScale!.ticks.map { width(of: Document.formatNumber($0, code: nil), size: valueLabelSize) }.max() ?? 0) + 0.5 * valueLabelSize * pt : 0)
            + 0.5 * baseSize * pt

        var inner: CGRect
        var categoryLines = 1
        var categorySkip = 1
        if let manualPlot, manualIsInner {
            inner = manualPlot
        } else {
            // Підписи категорій: по рядках у слоті, або через один, якщо не влізають.
            let maxLabel = categories.map { width(of: $0, size: categoryLabelSize) }.max() ?? 0
            var categoryLabelSpace = 0.0
            if showXLabels { categoryLabelSpace = categoryLabelSize * pt * 1.25 + 0.5 * categoryLabelSize * pt }
            if showCategoryLabels {
                if horizontal {
                    categoryLabelSpace = Swift.min(maxLabel * 1.05, region.width * 0.35) + 0.5 * categoryLabelSize * pt
                } else {
                    let slot = (region.width - valueLabelWidth - valueTitleSpace - rightSpace) / Double(Swift.max(1, categoryCount))
                    categoryLines = Swift.max(1, Int(ceil(maxLabel * 1.05 / Swift.max(slot, 1))))
                    if categoryLines > 2 { categorySkip = Swift.max(1, Int(ceil(maxLabel * 1.15 / Swift.max(slot, 1)))); categoryLines = 1 }
                    categoryLabelSpace = Double(categoryLines) * categoryLabelSize * pt * 1.25 + 0.5 * categoryLabelSize * pt
                }
            }
            if horizontal {
                // Горизонтальні смуги: підписи категорій ліворуч, значень унизу.
                let bottomSpace = (showValueLabels ? valueLabelSize * pt * 1.25 + 0.5 * valueLabelSize * pt : 0) + valueTitleSpace
                inner = CGRect(x: region.minX + categoryLabelSpace + categoryTitleSpace, y: region.minY + 0.3 * baseSize * pt,
                               width: region.width - categoryLabelSpace - categoryTitleSpace - rightSpace,
                               height: region.height - bottomSpace - 0.3 * baseSize * pt)
            } else {
                inner = CGRect(x: region.minX + valueLabelWidth + valueTitleSpace, y: region.minY + 0.3 * baseSize * pt,
                               width: region.width - valueLabelWidth - valueTitleSpace - rightSpace,
                               height: region.height - categoryLabelSpace - categoryTitleSpace - 0.3 * baseSize * pt)
            }
        }
        guard inner.width > 10, inner.height > 10 else { return }
        if let plotFill { builder.rect(inner, fill: plotFill) }

        let reversedCategories = categoryAxis?.reversed ?? false
        let reversedValues = mainAxis?.reversed ?? false

        // Відображення значень у місце.
        func valuePosition(_ scale: AxisScale, _ value: Double, reversed: Bool = false) -> Double {
            var fraction = scale.fraction(value)
            if reversed { fraction = 1 - fraction }
            return horizontal ? inner.minX + fraction * inner.width : inner.maxY - fraction * inner.height
        }
        func scaleFor(_ group: ChartGroup) -> AxisScale {
            for id in group.axes { if let found = scales[id], !(axes[id]?.isCategory ?? true) { return found } }
            return mainScale
        }
        let between = (axes[valueAxisIDs.first ?? 0]?.crossBetween ?? "between") == "between" || first.kind == "bar"
        let slotCount = Swift.max(1, categoryCount)
        // Місце категорії вздовж її осі: (початок, довжина слота).
        func slot(_ index: Int) -> (start: Double, length: Double) {
            let order = reversedCategories ? slotCount - 1 - index : index
            if horizontal {
                let length = inner.height / Double(slotCount)
                return (inner.maxY - Double(order + 1) * length, length)
            }
            let length = inner.width / Double(slotCount)
            return (inner.minX + Double(order) * length, length)
        }
        func categoryCenter(_ index: Int) -> Double {
            if between || slotCount < 2 { let s = slot(index); return s.start + s.length / 2 }
            let order = reversedCategories ? slotCount - 1 - index : index
            let step = (horizontal ? inner.height : inner.width) / Double(slotCount - 1)
            return horizontal ? inner.maxY - Double(order) * step : inner.minX + Double(order) * step
        }

        // Сітка й осі значень.
        let gridColor = mainAxis?.gridColor ?? CGColor(srgbRed: 0.851, green: 0.851, blue: 0.851, alpha: 1)
        if mainAxis?.gridlines ?? false {
            for tick in mainScale.ticks {
                let position = valuePosition(mainScale, tick, reversed: reversedValues)
                if horizontal { builder.line(from: CGPoint(x: position, y: inner.minY), to: CGPoint(x: position, y: inner.maxY), color: gridColor, width: mainAxis?.gridWidth ?? 9525) }
                else { builder.line(from: CGPoint(x: inner.minX, y: position), to: CGPoint(x: inner.maxX, y: position), color: gridColor, width: mainAxis?.gridWidth ?? 9525) }
            }
        }
        if let secondID, let axis = axes[secondID], axis.gridlines, let scale = scales[secondID], mainAxis?.gridlines != true {
            for tick in scale.ticks {
                let y = inner.maxY - scale.fraction(tick) * inner.height
                builder.line(from: CGPoint(x: inner.minX, y: y), to: CGPoint(x: inner.maxX, y: y), color: gridColor, width: axis.gridWidth)
            }
        }

        // Точкова: сітка по X.
        if isScatter, let scatterX, let xAxis = categoryAxis, xAxis.gridlines {
            for tick in scatterX.ticks {
                let x = inner.minX + scatterX.fraction(tick) * inner.width
                builder.line(from: CGPoint(x: x, y: inner.minY), to: CGPoint(x: x, y: inner.maxY), color: xAxis.gridColor ?? gridColor, width: xAxis.gridWidth)
            }
        }

        // Ряди.
        for group in primary {
            switch group.kind {
            case "bar": paintBars(group, categories: categories, count: categoryCount, inner: inner, scale: scaleFor(group),
                                  slot: slot, horizontal: horizontal, reversedValues: reversedValues, percent: group.grouping == "percentStacked")
            case "line", "area": paintLines(group, count: categoryCount, inner: inner, scale: scaleFor(group), center: categoryCenter,
                                            area: group.kind == "area", percent: group.grouping == "percentStacked", reversedValues: reversedValues)
            case "scatter":
                if let scatterX { paintScatter(group, inner: inner, x: scatterX, y: mainScale) }
            default: break
            }
        }

        // Лінії осей. Вісь категорій — на нулі шкали (у межах шкали).
        if isScatter, let xAxis = categoryAxis, !xAxis.deleted, xAxis.lineVisible || !xAxis.hasShapeProperties {
            let zero = Swift.min(Swift.max(0, mainScale.min), mainScale.max)
            let y = valuePosition(mainScale, zero, reversed: reversedValues)
            builder.line(from: CGPoint(x: inner.minX, y: y), to: CGPoint(x: inner.maxX, y: y), color: xAxis.lineColor ?? gray(0.5), width: xAxis.lineWidth)
        } else if let categoryAxis, categoryAxis.lineVisible, !categoryAxis.deleted {
            let zero = Swift.min(Swift.max(0, mainScale.min), mainScale.max)
            let color = categoryAxis.lineColor ?? gray(0.5)
            if horizontal {
                let x = valuePosition(mainScale, zero, reversed: reversedValues)
                builder.line(from: CGPoint(x: x, y: inner.minY), to: CGPoint(x: x, y: inner.maxY), color: color, width: categoryAxis.lineWidth)
            } else {
                let y = valuePosition(mainScale, zero, reversed: reversedValues)
                builder.line(from: CGPoint(x: inner.minX, y: y), to: CGPoint(x: inner.maxX, y: y), color: color, width: categoryAxis.lineWidth)
            }
        }
        if let mainAxis, mainAxis.lineVisible, !mainAxis.deleted, mainAxis.lineColor != nil {
            let color = mainAxis.lineColor!
            if horizontal { builder.line(from: CGPoint(x: inner.minX, y: inner.maxY), to: CGPoint(x: inner.maxX, y: inner.maxY), color: color, width: mainAxis.lineWidth) }
            else { builder.line(from: CGPoint(x: inner.minX, y: inner.minY), to: CGPoint(x: inner.minX, y: inner.maxY), color: color, width: mainAxis.lineWidth) }
        }

        // Підписи осей.
        let labelColorValue = mainAxis?.labelColor ?? baseColor
        let labelColorCategory = categoryAxis?.labelColor ?? baseColor
        if showValueLabels {
            for (tick, label) in zip(mainScale.ticks, valueLabels) {
                let position = valuePosition(mainScale, tick, reversed: reversedValues)
                if horizontal {
                    let boxWidth = width(of: label, size: valueLabelSize) * 1.2 + 4 * pt
                    text(label, CGRect(x: position - boxWidth / 2, y: inner.maxY + 0.25 * valueLabelSize * pt, width: boxWidth, height: valueLabelSize * pt * 1.3),
                         size: valueLabelSize, color: labelColorValue)
                } else {
                    let boxHeight = valueLabelSize * pt * 1.3
                    text(label, CGRect(x: inner.minX - valueLabelWidth, y: position - boxHeight / 2, width: valueLabelWidth - 0.35 * valueLabelSize * pt, height: boxHeight),
                         size: valueLabelSize, color: labelColorValue, alignment: "right")
                }
            }
        }
        if let secondScale, let secondID, let axis = axes[secondID], !axis.deleted, !axis.labelsHidden {
            let secondFormat = format(for: axis, group: groupsFor(secondID), percent: false)
            for tick in secondScale.ticks {
                let label = Document.formatNumber(tick, code: secondFormat)
                let y = inner.maxY - secondScale.fraction(tick) * inner.height
                let boxHeight = (axis.labelSize ?? baseSize) * pt * 1.3
                text(label, CGRect(x: inner.maxX + 0.35 * valueLabelSize * pt, y: y - boxHeight / 2,
                                   width: rightSpace, height: boxHeight), size: axis.labelSize ?? baseSize,
                     color: axis.labelColor ?? baseColor, alignment: "left")
            }
        }
        if showCategoryLabels {
            for index in stride(from: 0, to: categoryCount, by: categorySkip) {
                let label = index < categories.count ? categories[index] : ""
                let place = slot(index)
                if horizontal {
                    text(label, CGRect(x: region.minX + categoryTitleSpace, y: place.start, width: inner.minX - region.minX - categoryTitleSpace - 0.35 * categoryLabelSize * pt, height: place.length),
                         size: categoryLabelSize, color: labelColorCategory, alignment: "right")
                } else {
                    let center = categoryCenter(index)
                    let boxWidth = place.length * Double(categorySkip)
                    text(label, CGRect(x: center - boxWidth / 2, y: inner.maxY + 0.3 * categoryLabelSize * pt, width: boxWidth,
                                       height: Double(categoryLines) * categoryLabelSize * pt * 1.25),
                         size: categoryLabelSize, color: labelColorCategory, anchor: "top")
                }
            }
        }
        if showXLabels, let scatterX {
            for (tick, label) in zip(scatterX.ticks, xLabels) {
                let x = inner.minX + scatterX.fraction(tick) * inner.width
                let boxWidth = width(of: label, size: categoryLabelSize) * 1.2 + 4 * pt
                text(label, CGRect(x: x - boxWidth / 2, y: inner.maxY + 0.3 * categoryLabelSize * pt, width: boxWidth, height: categoryLabelSize * pt * 1.3),
                     size: categoryLabelSize, color: labelColorCategory)
            }
        }
        if let valueTitle {
            let length = Swift.min(inner.height, width(of: valueTitle, size: valueTitleSize) * 1.2 + 10 * pt)
            if horizontal {
                text(valueTitle, CGRect(x: inner.minX, y: region.maxY - valueTitleSize * pt * 1.4, width: inner.width, height: valueTitleSize * pt * 1.4), size: valueTitleSize, color: baseColor)
            } else {
                let center = CGPoint(x: region.minX + valueTitleSpace / 2, y: inner.midY)
                text(valueTitle, CGRect(x: center.x - length / 2, y: center.y - valueTitleSize * pt * 0.7, width: length, height: valueTitleSize * pt * 1.4),
                     size: valueTitleSize, color: baseColor, rotation: -90)
            }
        }
        if let categoryAxisTitle {
            if horizontal {
                let length = Swift.min(inner.height, width(of: categoryAxisTitle, size: categoryTitleSize) * 1.2 + 10 * pt)
                let center = CGPoint(x: region.minX + categoryTitleSpace / 2, y: inner.midY)
                text(categoryAxisTitle, CGRect(x: center.x - length / 2, y: center.y - categoryTitleSize * pt * 0.7, width: length, height: categoryTitleSize * pt * 1.4),
                     size: categoryTitleSize, color: baseColor, rotation: -90)
            } else {
                text(categoryAxisTitle, CGRect(x: inner.minX, y: region.maxY - categoryTitleSize * pt * 1.4, width: inner.width, height: categoryTitleSize * pt * 1.4),
                     size: categoryTitleSize, color: baseColor)
            }
        }
    }

    // MARK: Стовпці

    mutating func paintBars(_ group: ChartGroup, categories: [String], count: Int, inner: CGRect, scale: AxisScale,
                            slot: (Int) -> (start: Double, length: Double), horizontal: Bool, reversedValues: Bool, percent: Bool) {
        let stacked = group.stacked
        let clusters = stacked ? 1 : Swift.max(1, group.series.count)
        let gap = group.gap / 100
        let overlap = stacked ? 1.0 : Swift.max(-1, Swift.min(1, group.overlap / 100))
        let span = Double(clusters) - Double(clusters - 1) * overlap
        let zero = Swift.min(Swift.max(0, scale.min), scale.max)

        func position(_ value: Double) -> Double {
            var fraction = scale.fraction(value)
            if reversedValues { fraction = 1 - fraction }
            return horizontal ? inner.minX + fraction * inner.width : inner.maxY - fraction * inner.height
        }
        for index in 0..<count {
            let place = slot(index)
            let barLength = place.length / (span + gap)
            let groupStart = place.start + (place.length - barLength * span) / 2
            var positive = 0.0, negative = 0.0
            let total = group.series.reduce(0.0) { sum, series in
                index < series.values.count ? sum + abs(series.values[index] ?? 0) : sum
            }
            for (order, series) in group.series.enumerated() {
                guard index < series.values.count, let raw = series.values[index] else { continue }
                var value = raw
                if percent { value = total > 0 ? raw / total : 0 }
                var from = zero, to = value
                if stacked {
                    if value >= 0 { from = positive; positive += value; to = positive } else { from = negative; negative += value; to = negative }
                }
                let start = groupStart + (stacked ? 0 : Double(order) * barLength * (1 - overlap))
                let p0 = position(from), p1 = position(to)
                let box: CGRect = horizontal
                    ? CGRect(x: Swift.min(p0, p1), y: start, width: abs(p1 - p0), height: barLength)
                    : CGRect(x: start, y: Swift.min(p0, p1), width: barLength, height: abs(p1 - p0))
                let color: CGColor? = series.noFill ? nil : (series.pointFills[index] ?? (group.varyColors && group.series.count == 1 ? document.accent(index) : seriesColor(series, group: group, line: false)))
                let edge = series.noLine ? nil : (series.fill != nil || series.pointFills[index] != nil ? series.line : series.line)
                if box.width > 0 || box.height > 0 {
                    builder.rect(CGRect(x: box.minX, y: box.minY, width: Swift.max(box.width, horizontal ? 0 : box.width), height: Swift.max(box.height, horizontal ? box.height : 0)),
                                 fill: color, stroke: edge, strokeWidth: series.lineWidth ?? 9525)
                }
                // Підпис значення.
                let labels = series.labels ?? group.labels
                if let labels, labels.any {
                    let shown = percent ? (value) : raw
                    var parts: [String] = []
                    if labels.category, index < categories.count { parts.append(categories[index]) }
                    if labels.series { parts.append(series.name) }
                    if labels.value || labels.percent {
                        let code = labels.format ?? (percent ? "0%" : series.format)
                        parts.append(Document.formatNumber(shown, code: code))
                    }
                    let label = parts.joined(separator: labels.separator)
                    let labelSize = labels.size ?? baseSize
                    let boxWidth = width(of: label, size: labelSize) * 1.2 + 4 * pt, boxHeight = labelSize * pt * 1.3
                    let defaultPosition = stacked ? "ctr" : "outEnd"
                    let positionName = labels.position ?? defaultPosition
                    let isNegative = value < 0
                    var center = CGPoint(x: box.midX, y: box.midY)
                    var inside = false
                    switch positionName {
                    case "outEnd":
                        if horizontal { center.x = isNegative ? box.minX - boxWidth / 2 - 2 * pt : box.maxX + boxWidth / 2 + 2 * pt }
                        else { center.y = isNegative ? box.maxY + boxHeight / 2 + 2 * pt : box.minY - boxHeight / 2 - 2 * pt }
                    case "inEnd":
                        inside = true
                        if horizontal { center.x = isNegative ? box.minX + boxWidth / 2 + 2 * pt : box.maxX - boxWidth / 2 - 2 * pt }
                        else { center.y = isNegative ? box.maxY - boxHeight / 2 - 2 * pt : box.minY + boxHeight / 2 + 2 * pt }
                    case "inBase":
                        inside = true
                        if horizontal { center.x = isNegative ? box.maxX - boxWidth / 2 - 2 * pt : box.minX + boxWidth / 2 + 2 * pt }
                        else { center.y = isNegative ? box.minY + boxHeight / 2 + 2 * pt : box.maxY - boxHeight / 2 - 2 * pt }
                    default:
                        inside = true
                    }
                    var textColor = labels.color ?? baseColor
                    if labels.color == nil, inside, let color { textColor = contrast(on: color) }
                    text(label, CGRect(x: center.x - boxWidth / 2, y: center.y - boxHeight / 2, width: boxWidth, height: boxHeight),
                         size: labelSize, color: textColor, bold: labels.bold)
                }
            }
        }
    }

    /// Білий або чорний — що читається на цьому тлі.
    func contrast(on color: CGColor) -> CGColor {
        let parts = color.components ?? [0, 0, 0]
        let luma = parts.count >= 3 ? 0.299 * Double(parts[0]) + 0.587 * Double(parts[1]) + 0.114 * Double(parts[2]) : 0
        return luma < 0.55 ? CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1) : CGColor(srgbRed: 0.1, green: 0.1, blue: 0.1, alpha: 1)
    }

    // MARK: Лінії й області

    /// Згладжена крива Катмулла — Рома через точки (8 кроків на відрізок).
    func smoothed(_ points: [CGPoint]) -> [CGPoint] {
        guard points.count > 2 else { return points }
        var result: [CGPoint] = []
        for index in 0..<(points.count - 1) {
            let p0 = points[Swift.max(0, index - 1)], p1 = points[index], p2 = points[index + 1], p3 = points[Swift.min(points.count - 1, index + 2)]
            for step in 0..<8 {
                let t = Double(step) / 8
                let t2 = t * t, t3 = t2 * t
                func blend(_ a: Double, _ b: Double, _ c: Double, _ d: Double) -> Double {
                    0.5 * ((2 * b) + (-a + c) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (-a + 3 * b - 3 * c + d) * t3)
                }
                result.append(CGPoint(x: blend(p0.x, p1.x, p2.x, p3.x), y: blend(p0.y, p1.y, p2.y, p3.y)))
            }
        }
        result.append(points[points.count - 1])
        return result
    }

    mutating func paintLines(_ group: ChartGroup, count: Int, inner: CGRect, scale: AxisScale, center: (Int) -> Double,
                             area: Bool, percent: Bool, reversedValues: Bool) {
        func y(_ value: Double) -> Double {
            var fraction = scale.fraction(value)
            if reversedValues { fraction = 1 - fraction }
            return inner.maxY - fraction * inner.height
        }
        var lower = [Double](repeating: Swift.min(Swift.max(0, scale.min), scale.max), count: count)
        var cumulative = [Double](repeating: 0, count: count)
        var markersToDraw: [(String, CGPoint, Double, CGColor)] = []
        var labelsToDraw: [(String, CGPoint, ChartLabels)] = []
        for series in group.series {
            var runs: [[CGPoint]] = [[]]
            var floors: [[CGPoint]] = [[]]
            for index in 0..<count {
                guard index < series.values.count, var value = series.values[index] else { runs.append([]); floors.append([]); continue }
                if percent {
                    let total = group.series.reduce(0.0) { sum, other in index < other.values.count ? sum + abs(other.values[index] ?? 0) : sum }
                    value = total > 0 ? value / total : 0
                }
                let base = group.stacked ? cumulative[index] : 0
                if group.stacked { cumulative[index] += value }
                let top = base + value
                let point = CGPoint(x: center(index), y: y(top))
                runs[runs.count - 1].append(point)
                floors[floors.count - 1].append(CGPoint(x: point.x, y: y(group.stacked ? lower[index] : Swift.min(Swift.max(0, scale.min), scale.max))))
                let color = seriesColor(series, group: group, line: true)
                if !area, let symbol = markerSymbol(series, group: group), symbol != "none" {
                    markersToDraw.append((symbol, point, series.markerSize * pt, series.markerFill ?? color))
                }
                if let labels = series.labels ?? group.labels, labels.any {
                    var parts: [String] = []
                    if labels.series { parts.append(series.name) }
                    if labels.value { parts.append(Document.formatNumber(percent ? value : value, code: labels.format ?? (percent ? "0%" : series.format))) }
                    labelsToDraw.append((parts.joined(separator: labels.separator), point, labels))
                }
            }
            let color = seriesColor(series, group: group, line: true)
            let widthEMU = series.lineWidth ?? (area ? 9525 : 28575)
            for (runIndex, run) in runs.enumerated() where !run.isEmpty {
                let path = series.smooth && !area ? smoothed(run) : run
                if area {
                    guard run.count >= 1 else { continue }
                    let floor = floors[runIndex]
                    let shape = path + floor.reversed()
                    builder.polygon(shape, closed: true, fill: series.noFill ? nil : (series.fill ?? document.accent(series.index)),
                                    stroke: series.noLine || series.line == nil ? nil : series.line, strokeWidth: widthEMU)
                } else if !series.noLine, run.count >= 2 {
                    builder.polygon(path, closed: false, fill: nil, stroke: color, strokeWidth: widthEMU)
                }
            }
            if group.stacked { for index in 0..<count { lower[index] = cumulative[index] } }
        }
        for (symbol, point, extent, color) in markersToDraw {
            drawMarker(symbol, at: point, size: extent, color: color, edge: color)
        }
        for (label, point, labels) in labelsToDraw where !label.isEmpty {
            let labelSize = labels.size ?? baseSize
            let boxWidth = width(of: label, size: labelSize) * 1.2 + 4 * pt, boxHeight = labelSize * pt * 1.3
            var center = point
            switch labels.position ?? "r" {
            case "t": center.y -= boxHeight / 2 + 4 * pt
            case "b": center.y += boxHeight / 2 + 4 * pt
            case "l": center.x -= boxWidth / 2 + 4 * pt
            case "ctr": break
            default: center.x += boxWidth / 2 + 4 * pt
            }
            text(label, CGRect(x: center.x - boxWidth / 2, y: center.y - boxHeight / 2, width: boxWidth, height: boxHeight),
                 size: labelSize, color: labels.color ?? baseColor, bold: labels.bold)
        }
    }

    // MARK: Точки

    mutating func paintScatter(_ group: ChartGroup, inner: CGRect, x: AxisScale, y: AxisScale) {
        for series in group.series {
            var points: [CGPoint] = []
            for index in 0..<series.values.count {
                guard index < series.xValues.count, let xv = series.xValues[index], let yv = series.values[index] else { continue }
                points.append(CGPoint(x: inner.minX + x.fraction(xv) * inner.width, y: inner.maxY - y.fraction(yv) * inner.height))
            }
            let color = seriesColor(series, group: group, line: true)
            if !series.noLine, points.count >= 2, series.line != nil || series.marker == nil || series.marker == "none" || group.kind == "scatter" {
                builder.polygon(series.smooth ? smoothed(points) : points, closed: false, fill: nil, stroke: color, strokeWidth: series.lineWidth ?? 28575)
            }
            if let symbol = markerSymbol(series, group: group), symbol != "none" {
                for point in points { drawMarker(symbol, at: point, size: series.markerSize * pt, color: series.markerFill ?? color, edge: series.markerFill ?? color) }
            }
        }
    }

    // MARK: Кругова й кільцева

    mutating func paintPies(in plot: CGRect) {
        guard let group = groups.first, let series = group.series.first else { return }
        let values = series.values.map { max(0, $0 ?? 0) }
        let total = values.reduce(0, +)
        guard total > 0 else { return }
        let labels = series.labels ?? group.labels
        let outside = labels?.position == "outEnd" || (labels?.position == nil && false)
        let labelSize = labels?.size ?? baseSize
        let margin = (labels?.any ?? false) && outside ? labelSize * pt * 2.5 : 0.05 * Swift.min(plot.width, plot.height)
        let diameter = Swift.min(plot.width, plot.height) - 2 * margin
        guard diameter > 10 else { return }
        let center = CGPoint(x: plot.midX, y: plot.midY)
        let radius = diameter / 2
        let hole = group.kind == "doughnut" ? radius * Swift.max(0.1, Swift.min(0.9, group.hole / 100)) : 0
        var angle = (group.firstAngle - 90) * .pi / 180   // 0° — 12 годин, за годинниковою стрілкою
        for (index, value) in values.enumerated() where value > 0 {
            let sweep = value / total * 2 * .pi
            let color = series.pointFills[index] ?? (group.varyColors ? document.accent(index) : seriesColor(series, group: group, line: false))
            let steps = Swift.max(2, Int(ceil(sweep / (.pi / 90))))
            var outer: [CGPoint] = []
            for step in 0...steps {
                let a = angle + sweep * Double(step) / Double(steps)
                outer.append(CGPoint(x: center.x + radius * cos(a), y: center.y + radius * sin(a)))
            }
            var shape: [CGPoint]
            if hole > 0 {
                var inner: [CGPoint] = []
                for step in stride(from: steps, through: 0, by: -1) {
                    let a = angle + sweep * Double(step) / Double(steps)
                    inner.append(CGPoint(x: center.x + hole * cos(a), y: center.y + hole * sin(a)))
                }
                shape = outer + inner
            } else {
                shape = [center] + outer
            }
            let edge = series.line ?? CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1)
            builder.polygon(shape, closed: true, fill: color, stroke: series.noLine ? nil : edge,
                            strokeWidth: series.lineWidth ?? 12700)
            if let labels, labels.any {
                var parts: [String] = []
                if labels.category, index < series.categories.count { parts.append(series.categories[index]) }
                if labels.series { parts.append(series.name) }
                if labels.value { parts.append(Document.formatNumber(series.values[index] ?? 0, code: labels.format ?? series.format)) }
                if labels.percent { parts.append(Document.formatNumber(value / total, code: labels.format.flatMap { $0.contains("%") ? $0 : nil } ?? "0%")) }
                let label = parts.joined(separator: labels.separator)
                let middle = angle + sweep / 2
                let boxWidth = width(of: label, size: labelSize) * 1.2 + 4 * pt, boxHeight = labelSize * pt * 1.3
                var distance = hole > 0 ? (radius + hole) / 2 : radius * 0.65
                var inside = true
                switch labels.position ?? "bestFit" {
                case "outEnd": distance = radius + Swift.max(boxWidth, boxHeight) / 2 * 0.9 + 2 * pt; inside = false
                case "ctr": distance = hole > 0 ? (radius + hole) / 2 : radius * 0.5
                case "inEnd": distance = hole > 0 ? (radius + hole) / 2 : radius * 0.78
                default:
                    if value / total < 0.06 { distance = radius + Swift.max(boxWidth, boxHeight) / 2 * 0.9 + 2 * pt; inside = false }
                }
                let point = CGPoint(x: center.x + distance * cos(middle), y: center.y + distance * sin(middle))
                var textColor = labels.color ?? baseColor
                if labels.color == nil, inside { textColor = contrast(on: color) }
                text(label, CGRect(x: point.x - boxWidth / 2, y: point.y - boxHeight / 2, width: boxWidth, height: boxHeight),
                     size: labelSize, color: textColor, bold: labels.bold)
            }
            angle += sweep
        }
    }
}

private typealias Document = PPTXDocument
