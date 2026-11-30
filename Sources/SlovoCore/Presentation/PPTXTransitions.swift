import Foundation
import CoreGraphics

/// Маски відкриття: яка частина прямокутника вже видна на кроці `progress` (0…1).
///
/// Одні й ті самі маски — у переході слайда (`<p:wipe>`, `<p:split>`, `<p:circle>`…) і в ефектах входу чи виходу
/// об'єкта (`animEffect filter="wipe(left)"`). Малюємо в системі координат прямокутника: Y вниз.
public enum PPTXMasks {

    public static func region(_ mask: PPTXMask, progress raw: Double, in r: CGRect) -> CGPath {
        let p = max(0, min(1, raw))
        let path = CGMutablePath()
        if p <= 0 { return path }
        if p >= 1 {
            path.addRect(r)
            return path
        }
        switch mask.kind {
        case .wipe:
            switch mask.side {
            case .left:   path.addRect(CGRect(x: r.minX, y: r.minY, width: r.width * p, height: r.height))
            case .right:  path.addRect(CGRect(x: r.maxX - r.width * p, y: r.minY, width: r.width * p, height: r.height))
            case .top:    path.addRect(CGRect(x: r.minX, y: r.minY, width: r.width, height: r.height * p))
            case .bottom: path.addRect(CGRect(x: r.minX, y: r.maxY - r.height * p, width: r.width, height: r.height * p))
            default:
                // Кутова смуга: півплощина, що росте від кута.
                let travel = mask.side.travel
                let corner = CGPoint(x: travel.dx > 0 ? r.minX : r.maxX, y: travel.dy > 0 ? r.minY : r.maxY)
                let reach = (r.width + r.height) * p
                let a = CGPoint(x: corner.x + travel.dx * min(reach, r.width * 1.0 + r.height), y: corner.y)
                let b = CGPoint(x: corner.x, y: corner.y + travel.dy * min(reach, r.width + r.height))
                polygon(clipping: [a, b], corner: corner, travel: travel, reach: reach, in: r, into: path)
            }
        case .split:
            if mask.vertical {
                // Вертикальна лінія розколу: смуги розходяться вздовж X.
                let w = r.width * p
                if mask.outward {
                    path.addRect(CGRect(x: r.midX - w / 2, y: r.minY, width: w, height: r.height))
                } else {
                    path.addRect(CGRect(x: r.minX, y: r.minY, width: w / 2, height: r.height))
                    path.addRect(CGRect(x: r.maxX - w / 2, y: r.minY, width: w / 2, height: r.height))
                }
            } else {
                let h = r.height * p
                if mask.outward {
                    path.addRect(CGRect(x: r.minX, y: r.midY - h / 2, width: r.width, height: h))
                } else {
                    path.addRect(CGRect(x: r.minX, y: r.minY, width: r.width, height: h / 2))
                    path.addRect(CGRect(x: r.minX, y: r.maxY - h / 2, width: r.width, height: h / 2))
                }
            }
        case .blinds:
            let count = 6
            for index in 0..<count {
                if mask.vertical {
                    let cell = r.width / Double(count)
                    path.addRect(CGRect(x: r.minX + Double(index) * cell, y: r.minY, width: cell * p, height: r.height))
                } else {
                    let cell = r.height / Double(count)
                    path.addRect(CGRect(x: r.minX, y: r.minY + Double(index) * cell, width: r.width, height: cell * p))
                }
            }
        case .box:
            let q = mask.outward ? p : 1 - p
            let box = CGRect(x: r.midX - r.width * q / 2, y: r.midY - r.height * q / 2,
                             width: r.width * q, height: r.height * q)
            addCentered(box, outward: mask.outward, in: r, into: path)
        case .circle:
            let radius = hypot(r.width, r.height) / 2 * (mask.outward ? p : 1 - p)
            let circle = CGRect(x: r.midX - radius, y: r.midY - radius, width: radius * 2, height: radius * 2)
            if mask.outward {
                path.addEllipse(in: circle)
            } else {
                path.addRect(r)
                path.addEllipse(in: circle)
            }
        case .diamond:
            let q = mask.outward ? p : 1 - p
            let diamond = CGMutablePath()
            diamond.move(to: CGPoint(x: r.midX - r.width * q, y: r.midY))
            diamond.addLine(to: CGPoint(x: r.midX, y: r.midY - r.height * q))
            diamond.addLine(to: CGPoint(x: r.midX + r.width * q, y: r.midY))
            diamond.addLine(to: CGPoint(x: r.midX, y: r.midY + r.height * q))
            diamond.closeSubpath()
            if mask.outward {
                path.addPath(diamond)
            } else {
                path.addRect(r)
                path.addPath(diamond)
            }
        case .plus:
            let q = mask.outward ? p : 1 - p
            let cross = CGMutablePath()
            cross.addRect(CGRect(x: r.minX, y: r.midY - r.height * q / 2, width: r.width, height: r.height * q))
            cross.addRect(CGRect(x: r.midX - r.width * q / 2, y: r.minY, width: r.width * q, height: r.height))
            if mask.outward {
                path.addPath(cross)
            } else {
                path.addRect(r)
                path.addPath(cross)
            }
        case .wedge:
            let center = CGPoint(x: r.midX, y: r.midY)
            let radius = hypot(r.width, r.height)
            let half = p * .pi
            path.move(to: center)
            path.addArc(center: center, radius: radius, startAngle: -.pi / 2 - half, endAngle: -.pi / 2 + half, clockwise: false)
            path.closeSubpath()
        case .wheel:
            let center = CGPoint(x: r.midX, y: r.midY)
            let radius = hypot(r.width, r.height)
            let spokes = max(1, mask.spokes)
            for index in 0..<spokes {
                let start = -Double.pi / 2 + Double(index) * 2 * .pi / Double(spokes)
                path.move(to: center)
                path.addArc(center: center, radius: radius, startAngle: start,
                            endAngle: start + p * 2 * .pi / Double(spokes), clockwise: false)
                path.closeSubpath()
            }
        case .checker:
            let columns = 8, rows = 6
            let cw = r.width / Double(columns), ch = r.height / Double(rows)
            for row in 0..<rows {
                for column in 0..<columns {
                    let odd = (row + column) % 2 == 1
                    let local = odd ? max(0, p * 2 - 1) : min(1, p * 2)
                    if local <= 0 { continue }
                    if mask.vertical {
                        path.addRect(CGRect(x: r.minX + Double(column) * cw, y: r.minY + Double(row) * ch,
                                            width: cw, height: ch * local))
                    } else {
                        path.addRect(CGRect(x: r.minX + Double(column) * cw, y: r.minY + Double(row) * ch,
                                            width: cw * local, height: ch))
                    }
                }
            }
        case .bars:
            let count = 24
            for index in 0..<count {
                let threshold = hash(index, 0) * 0.7
                let local = max(0, min(1, (p - threshold) / 0.3))
                if local <= 0 { continue }
                if mask.vertical {
                    let cell = r.width / Double(count)
                    path.addRect(CGRect(x: r.minX + Double(index) * cell, y: r.minY, width: cell, height: r.height * local))
                } else {
                    let cell = r.height / Double(count)
                    path.addRect(CGRect(x: r.minX, y: r.minY + Double(index) * cell, width: r.width * local, height: cell))
                }
            }
        case .dissolve:
            let columns = 32, rows = 18
            let cw = r.width / Double(columns), ch = r.height / Double(rows)
            for row in 0..<rows {
                for column in 0..<columns where hash(column, row) < p {
                    path.addRect(CGRect(x: r.minX + Double(column) * cw, y: r.minY + Double(row) * ch,
                                        width: cw + 0.5, height: ch + 0.5))
                }
            }
        }
        return path
    }

    /// Рамка в центрі: ззовні — квадрат росте, зсередини — лишається рамка навколо зникаючого центру.
    private static func addCentered(_ box: CGRect, outward: Bool, in r: CGRect, into path: CGMutablePath) {
        if outward {
            path.addRect(box)
        } else {
            path.addRect(r)
            path.addRect(box)
        }
    }

    /// Півплощина від кута: усе, де (x−cx)·tx + (y−cy)·ty ≤ reach, обрізане прямокутником.
    private static func polygon(clipping _: [CGPoint], corner: CGPoint, travel: CGVector, reach: Double,
                                in r: CGRect, into path: CGMutablePath) {
        let corners = [CGPoint(x: r.minX, y: r.minY), CGPoint(x: r.maxX, y: r.minY),
                       CGPoint(x: r.maxX, y: r.maxY), CGPoint(x: r.minX, y: r.maxY)]
        func distance(_ point: CGPoint) -> Double {
            (point.x - corner.x) * travel.dx + (point.y - corner.y) * travel.dy
        }
        var output: [CGPoint] = []
        for index in 0..<corners.count {
            let current = corners[index], next = corners[(index + 1) % corners.count]
            let dc = distance(current) - reach, dn = distance(next) - reach
            if dc <= 0 { output.append(current) }
            if (dc < 0 && dn > 0) || (dc > 0 && dn < 0) {
                let t = dc / (dc - dn)
                output.append(CGPoint(x: current.x + (next.x - current.x) * t, y: current.y + (next.y - current.y) * t))
            }
        }
        guard let first = output.first else { return }
        path.move(to: first)
        for point in output.dropFirst() { path.addLine(to: point) }
        path.closeSubpath()
    }

    /// Стійке «випадкове» число 0…1 з двох цілих: щоб кадр за кадром маска не мерехтіла.
    static func hash(_ a: Int, _ b: Int) -> Double {
        var x = UInt64(truncatingIfNeeded: a &* 73_856_093) ^ UInt64(truncatingIfNeeded: b &* 19_349_663) ^ 0x9E37_79B9_7F4A_7C15
        x = (x ^ (x >> 30)) &* 0xBF58_476D_1CE4_E5B9
        x = (x ^ (x >> 27)) &* 0x94D0_49BB_1331_11EB
        x ^= x >> 31
        return Double(x % 10_000) / 10_000
    }
}

/// Кадри переходу між двома слайдами.
public enum PPTXTransitionRenderer {

    /// Плавність, з якою PowerPoint веде перехід: повільно на початку й у кінці.
    public static func eased(_ t: Double) -> Double {
        let x = max(0, min(1, t))
        return x * x * (3 - 2 * x)
    }

    /// Кадр переходу з готових картинок старого й нового слайда (усе, крім morph).
    public static func frame(from old: CGImage?, to new: CGImage, transition: PPTXTransition,
                             progress raw: Double, size: CGSize) -> CGImage? {
        let t = max(0, min(1, raw))
        if t >= 1 || transition.isInstant { return new }
        guard let context = makeContext(size) else { return nil }
        let rect = CGRect(origin: .zero, size: size)
        let width = size.width, height = size.height

        func drawImage(_ image: CGImage?, alpha: Double = 1, offset: CGVector = .zero,
                       scale: CGSize = CGSize(width: 1, height: 1), rotation: Double = 0) {
            guard let image else { return }
            context.saveGState()
            context.setAlpha(CGFloat(max(0, min(1, alpha))))
            context.translateBy(x: rect.midX + offset.dx, y: rect.midY + offset.dy)
            if rotation != 0 { context.rotate(by: rotation) }
            context.scaleBy(x: scale.width, y: -scale.height)
            context.draw(image, in: CGRect(x: -width / 2, y: -height / 2, width: width, height: height))
            context.restoreGState()
        }
        func fillBlack() {
            context.setFillColor(CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1))
            context.fill(rect)
        }

        switch transition.kind {
        case .cut, .morph:
            drawImage(new)
        case .fade:
            if transition.throughBlack {
                fillBlack()
                if t < 0.5 { drawImage(old, alpha: 1 - t * 2) } else { drawImage(new, alpha: t * 2 - 1) }
            } else {
                drawImage(old)
                drawImage(new, alpha: t)
            }
        case .push:
            // Вміст їде в бік `travel`: старий уїжджає, новий приїжджає з протилежного боку.
            let v = transition.side.travel
            drawImage(old, offset: CGVector(dx: v.dx * width * t, dy: v.dy * height * t))
            drawImage(new, offset: CGVector(dx: -v.dx * width * (1 - t), dy: -v.dy * height * (1 - t)))
        case .cover:
            let v = transition.side.travel
            drawImage(old)
            drawImage(new, offset: CGVector(dx: -v.dx * width * (1 - t), dy: -v.dy * height * (1 - t)))
        case .pull:
            let v = transition.side.travel
            drawImage(new)
            drawImage(old, offset: CGVector(dx: v.dx * width * t, dy: v.dy * height * t))
        case .zoom:
            if transition.zoomIn {
                drawImage(old, alpha: 1 - t)
                let k = 0.2 + 0.8 * t
                drawImage(new, alpha: min(1, t * 1.5), scale: CGSize(width: k, height: k))
            } else {
                drawImage(new)
                let k = 1 + t * 0.8
                drawImage(old, alpha: 1 - t, scale: CGSize(width: k, height: k))
            }
        case .flip:
            fillBlack()
            if t < 0.5 {
                drawImage(old, scale: CGSize(width: max(0.001, cos(.pi * t)), height: 1))
            } else {
                drawImage(new, scale: CGSize(width: max(0.001, cos(.pi * (1 - t))), height: 1))
            }
        case .spin:
            drawImage(old, alpha: 1 - t)
            let k = max(0.01, t)
            drawImage(new, alpha: min(1, t * 2), scale: CGSize(width: k, height: k), rotation: (1 - t) * .pi * 4)
        case .mask:
            drawImage(old)
            guard let mask = transition.mask else {
                drawImage(new, alpha: t)
                break
            }
            context.saveGState()
            context.addPath(PPTXMasks.region(mask, progress: t, in: rect))
            context.clip()
            drawImage(new)
            context.restoreGState()
        }
        return context.makeImage()
    }

    private static func makeContext(_ size: CGSize) -> CGContext? {
        let width = Int(size.width.rounded()), height = Int(size.height.rounded())
        guard width > 0, height > 0 else { return nil }
        let info = CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedFirst.rawValue
            | CGBitmapInfo.byteOrder32Little.rawValue)
        guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: info.rawValue) else { return nil }
        // Верх угорі, як у PowerPoint: далі рахуємо «Y вниз»; картинки при малюванні перевертаємо назад.
        context.translateBy(x: 0, y: size.height)
        context.scaleBy(x: 1, y: -1)
        return context
    }

    // MARK: - Morph

    /// Кадр morph: однакові об'єкти двох слайдів пливуть з місця на місце, решта плавно зникає й з'являється.
    public static func morphFrame(from old: PPTXDocument.Slide, to new: PPTXDocument.Slide,
                                  in document: PPTXDocument, progress raw: Double, size: CGSize,
                                  oldState: PPTXPlaybackState? = nil, newState: PPTXPlaybackState? = nil,
                                  option: String = "byObject") -> CGImage? {
        let t = eased(raw)
        if raw >= 1 { return PPTXRenderer.image(of: new, in: document, size: size, state: newState) }
        if raw <= 0 { return PPTXRenderer.image(of: old, in: document, size: size, state: oldState) }

        let oldAll = shown(old, oldState), newAll = shown(new, newState)
        let shared = sharedDecorations(oldAll, newAll)
        let oldShapes = oldAll.indices.filter { !shared.old.contains($0) }.map { oldAll[$0] }
        let newShapes = newAll.indices.filter { !shared.new.contains($0) }.map { newAll[$0] }
        let matches = match(oldShapes, newShapes)
        let matchedOld = Set(matches.values)

        // Спільні прикраси стоять на місці — першими, над фоном.
        var layers: [PPTXRenderer.Layer] = shared.new.sorted().map { .init(shape: newAll[$0], state: PPTXShapeState()) }
        // Зникаючі — під усім.
        for (index, shape) in oldShapes.enumerated() where !matchedOld.contains(index) {
            var state = PPTXShapeState()
            state.opacity = 1 - t
            layers.append(.init(shape: shape, state: state))
        }
        for (index, shape) in newShapes.enumerated() {
            guard let oldIndex = matches[index] else {
                var state = PPTXShapeState()
                state.opacity = t
                layers.append(.init(shape: shape, state: state))
                continue
            }
            let before = oldShapes[oldIndex]
            layers.append(contentsOf: morphLayers(before, shape, same: sameLook(before, shape), t: t))
        }
        return PPTXRenderer.compose(backgrounds: [(old.background, 1), (new.background, t)],
                                    layers: layers, document: document, size: size)
    }

    /// Те, чого на екрані немає (ще не з'явилося ефектом, значок звуку), у перетіканні не бере участі.
    static func shown(_ slide: PPTXDocument.Slide, _ state: PPTXPlaybackState?) -> [PPTXDocument.Shape] {
        let hidden = Set(slide.timeline.media.filter(\.hiddenInShow).map(\.shapeID))
        return slide.shapes.filter { shape in
            if shape.isDecoration { return true }
            if hidden.contains(shape.id) { return false }
            if let state, !PPTXRenderer.combined(state: state, for: shape).visible { return false }
            return true
        }
    }

    /// Шари однієї пари на частці `t`: рамка, поворот і обрізка пливуть; однаковий вигляд — один шар (колір
    /// заливки пливе), інакше стара розчиняється в нову.
    static func morphLayers(_ before: PPTXDocument.Shape, _ shape: PPTXDocument.Shape, same: Bool,
                            t: Double) -> [PPTXRenderer.Layer] {
        var fromShape = before, toShape = shape
        let frame = lerp(before.frame, shape.frame, t)
        let rotation = lerpAngle(before.rotation, shape.rotation, t)
        // 3D-модель: поворот і зсуви йдуть між положеннями двох слайдів (ту саму модель PowerPoint повертає в перетіканні).
        var model: Model3D?
        if let a = before.model, let b = shape.model {
            var m = b
            m.rotation = PPTXModel3DRenderer.slerpRotation(a.rotation, b.rotation, t)
            m.preTrans = a.preTrans + (b.preTrans - a.preTrans) * t
            m.postTrans = a.postTrans + (b.postTrans - a.postTrans) * t
            model = m
        }
        for index in 0..<2 {
            var s = index == 0 ? fromShape : toShape
            s.frame = frame
            s.rotation = rotation
            s.crop = lerp(before.crop, shape.crop, t)
            if model != nil { s.model = model }
            if index == 0 { fromShape = s } else { toShape = s }
        }
        if same {
            // Колір заливки пливе між двома значеннями.
            if case .solid(let a) = before.fill, case .solid(let b) = shape.fill {
                toShape.fill = .solid(mix(a, b, t))
            }
            return [.init(shape: toShape, state: PPTXShapeState())]
        }
        var out = PPTXShapeState(), into = PPTXShapeState()
        out.opacity = 1 - t
        into.opacity = t
        return [.init(shape: fromShape, state: out), .init(shape: toShape, state: into)]
    }

    /// Пари «новий ← старий». Збіг за ім'ям `!!…`, за тією самою картинкою, тим самим текстом, потім за видом.
    static func match(_ old: [PPTXDocument.Shape], _ new: [PPTXDocument.Shape]) -> [Int: Int] {
        var result: [Int: Int] = [:]
        var taken = Set<Int>()
        // Тексти рахуємо один раз: кожна пара їх би збирала заново.
        let oldTexts = old.map(plainText), newTexts = new.map(plainText)
        for (newIndex, candidate) in new.enumerated() {
            var best: (index: Int, score: Double)?
            for (oldIndex, other) in old.enumerated() where !taken.contains(oldIndex) {
                let score = score(other, candidate, oldTexts[oldIndex], newTexts[newIndex])
                guard score > 0 else { continue }
                // Серед рівних — ближчий за місцем.
                let near = 1 - min(1, hypot(other.frame.midX - candidate.frame.midX, other.frame.midY - candidate.frame.midY))
                let total = score + near
                if best == nil || total > best!.score { best = (oldIndex, total) }
            }
            if let best {
                result[newIndex] = best.index
                taken.insert(best.index)
            }
        }
        return result
    }

    private static func score(_ a: PPTXDocument.Shape, _ b: PPTXDocument.Shape,
                              _ ta: String, _ tb: String) -> Double {
        // Та сама 3D-модель (один GLB) на двох слайдах — це одна деталь, що повертається.
        if let ma = a.model, let mb = b.model { return ma.part == mb.part ? 150 : 0 }
        if a.name.hasPrefix("!!"), a.name == b.name { return 200 }
        if case .picture(let pa) = a.fill, case .picture(let pb) = b.fill { return pa == pb ? 100 : 0 }
        if !ta.isEmpty || !tb.isEmpty {
            if ta == tb { return 80 }
            // Той самий напис, трохи змінений: збігаються перші слова.
            let wa = ta.split(separator: " "), wb = tb.split(separator: " ")
            if let fa = wa.first, let fb = wb.first, fa == fb, !wa.isEmpty { return 30 }
            return 0
        }
        // Без тексту й картинки: однакова форма й заливка.
        if a.outline == b.outline, a.paragraphs.isEmpty, b.paragraphs.isEmpty {
            if case .solid(let ca) = a.fill, case .solid(let cb) = b.fill {
                return colorDistance(ca, cb) < 0.25 ? 20 : 10
            }
            if case .none = a.fill, case .none = b.fill { return 5 }
        }
        return 0
    }

    private static func plainText(_ shape: PPTXDocument.Shape) -> String {
        shape.paragraphs.map { $0.runs.map(\.text).joined() }.joined(separator: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// Прикраси зі зразка чи розмітки, що стоять однаково на обох слайдах (та сама назва, місце й контур), — номери
    /// в першому і в другому слайді. Вони не перетікають і не розчиняються: лежать на місці, як і в PowerPoint
    /// (фіолетовий фон і біла рамка «Титульного слайда» лишаються, поки міняється слайд).
    static func sharedDecorations(_ old: [PPTXDocument.Shape], _ new: [PPTXDocument.Shape]) -> (old: Set<Int>, new: Set<Int>) {
        var oldIndices = Set<Int>(), newIndices = Set<Int>()
        for (i, o) in old.enumerated() where o.isDecoration && !o.name.isEmpty {
            if let j = new.indices.first(where: { index in
                !newIndices.contains(index) && new[index].isDecoration && new[index].name == o.name
                    && new[index].frame == o.frame && new[index].outline == o.outline
            }) {
                oldIndices.insert(i)
                newIndices.insert(j)
            }
        }
        return (oldIndices, newIndices)
    }

    /// Чи однаковий вигляд (картинка, текст) — тоді досить одного шару, а не перетікання двох.
    static func sameLook(_ a: PPTXDocument.Shape, _ b: PPTXDocument.Shape) -> Bool {
        // 3D-модель з того самого GLB — одна й та сама деталь: вона повертається, а не розчиняється.
        if let ma = a.model, let mb = b.model { return ma.part == mb.part }
        // Прикраса розмітки з тим самим місцем і назвою — та сама на обох слайдах: стоїть на місці.
        if a.isDecoration, b.isDecoration, a.name == b.name, a.frame == b.frame { return true }
        if plainText(a) != plainText(b) { return false }
        switch (a.fill, b.fill) {
        case (.picture(let pa), .picture(let pb)): return pa == pb
        case (.solid, .solid), (.none, .none): return true
        case (.gradient, .gradient): return true
        default: return false
        }
    }

    static func lerp(_ a: Double, _ b: Double, _ t: Double) -> Double { a + (b - a) * t }

    static func lerp(_ a: CGRect, _ b: CGRect, _ t: Double) -> CGRect {
        CGRect(x: lerp(a.minX, b.minX, t), y: lerp(a.minY, b.minY, t),
               width: lerp(a.width, b.width, t), height: lerp(a.height, b.height, t))
    }

    static func lerp(_ a: PPTXDocument.Crop, _ b: PPTXDocument.Crop, _ t: Double) -> PPTXDocument.Crop {
        PPTXDocument.Crop(left: lerp(a.left, b.left, t), top: lerp(a.top, b.top, t),
                          right: lerp(a.right, b.right, t), bottom: lerp(a.bottom, b.bottom, t))
    }

    /// Поворот найкоротшим шляхом.
    static func lerpAngle(_ a: Double, _ b: Double, _ t: Double) -> Double {
        var delta = (b - a).truncatingRemainder(dividingBy: 360)
        if delta > 180 { delta -= 360 }
        if delta < -180 { delta += 360 }
        return a + delta * t
    }

    static func mix(_ a: CGColor, _ b: CGColor, _ t: Double) -> CGColor {
        let space = CGColorSpaceCreateDeviceRGB()
        let ca = a.converted(to: space, intent: .defaultIntent, options: nil)?.components ?? [0, 0, 0, 1]
        let cb = b.converted(to: space, intent: .defaultIntent, options: nil)?.components ?? [0, 0, 0, 1]
        guard ca.count >= 3, cb.count >= 3 else { return b }
        let alphaA = ca.count > 3 ? ca[3] : 1, alphaB = cb.count > 3 ? cb[3] : 1
        return CGColor(srgbRed: ca[0] + (cb[0] - ca[0]) * t, green: ca[1] + (cb[1] - ca[1]) * t,
                       blue: ca[2] + (cb[2] - ca[2]) * t, alpha: alphaA + (alphaB - alphaA) * t)
    }

    static func colorDistance(_ a: CGColor, _ b: CGColor) -> Double {
        let space = CGColorSpaceCreateDeviceRGB()
        let ca = a.converted(to: space, intent: .defaultIntent, options: nil)?.components ?? [0, 0, 0]
        let cb = b.converted(to: space, intent: .defaultIntent, options: nil)?.components ?? [0, 0, 0]
        guard ca.count >= 3, cb.count >= 3 else { return 1 }
        return sqrt(pow(ca[0] - cb[0], 2) + pow(ca[1] - cb[1], 2) + pow(ca[2] - cb[2], 2)) / sqrt(3)
    }
}
