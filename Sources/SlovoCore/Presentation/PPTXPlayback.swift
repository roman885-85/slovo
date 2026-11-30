import Foundation
import CoreGraphics

/// Те, що PowerPoint робить зі слайдом у часі: перехід між слайдами і анімація об'єктів усередині.
///
/// Формат — ECMA-376: `<p:transition>` (як слайд змінюється) і `<p:timing>` (дерево часу: кроки за
/// клацанням, у кожному — ефекти входу, виходу, виділення й руху). Ми читаємо дерево рівно настільки, щоб
/// порахувати для будь-якої миті стан кожної фігури — видимість, прозорість, зсув, масштаб, поворот і маску
/// «шторки». Саме малювання робить `PPTXRenderer`, а ця частина про картинки нічого не знає.
///
/// Чого тут немає — чесно: зміни кольору (`animClr`), кривих звуку, власних траєкторій по клацанню на
/// фігурі (`interactiveSeq`) і справжнього 3D (модель малюється своїм знімком).

// MARK: - Сторона, напрямок, маска

public enum PPTXSide: String {
    case left, right, top, bottom, leftTop, rightTop, leftBottom, rightBottom

    /// Протилежна: перехід «dir=l» (рух ліворуч) починається з правого краю.
    var opposite: PPTXSide {
        switch self {
        case .left: return .right
        case .right: return .left
        case .top: return .bottom
        case .bottom: return .top
        case .leftTop: return .rightBottom
        case .rightBottom: return .leftTop
        case .rightTop: return .leftBottom
        case .leftBottom: return .rightTop
        }
    }

    /// Куди рухається вміст, коли перехід починається з цього боку.
    var travel: CGVector {
        switch self {
        case .left: return CGVector(dx: 1, dy: 0)
        case .right: return CGVector(dx: -1, dy: 0)
        case .top: return CGVector(dx: 0, dy: 1)
        case .bottom: return CGVector(dx: 0, dy: -1)
        case .leftTop: return CGVector(dx: 1, dy: 1)
        case .rightTop: return CGVector(dx: -1, dy: 1)
        case .leftBottom: return CGVector(dx: 1, dy: -1)
        case .rightBottom: return CGVector(dx: -1, dy: -1)
        }
    }

    /// `l`, `u`, `r`, `d`, `lu`, `ru`, `ld`, `rd` — у файлі це напрямок РУХУ, а сторона початку — протилежна.
    static func fromMovement(_ code: String?, default fallback: PPTXSide = .right) -> PPTXSide {
        switch code {
        case "l": return .right
        case "r": return .left
        case "u": return .bottom
        case "d": return .top
        case "lu": return .rightBottom
        case "ru": return .leftBottom
        case "ld": return .rightTop
        case "rd": return .leftTop
        default: return fallback
        }
    }

    /// Назва боку у фільтрі ефекту: `wipe(left)`, `peek(up)`, `strips(downLeft)`.
    static func fromName(_ name: String) -> PPTXSide? {
        switch name.lowercased() {
        case "left": return .left
        case "right": return .right
        case "up", "top": return .top
        case "down", "bottom": return .bottom
        case "leftup", "lefttop", "upleft": return .leftTop
        case "rightup", "righttop", "upright": return .rightTop
        case "leftdown", "leftbottom", "downleft": return .leftBottom
        case "rightdown", "rightbottom", "downright": return .rightBottom
        default: return nil
        }
    }
}

/// Маска відкриття: яка частина кадру вже видна, коли хід — `progress` (0…1).
public struct PPTXMask {
    public enum Kind {
        case wipe, split, blinds, box, circle, diamond, plus, wedge, wheel, checker, bars, dissolve
    }
    public var kind: Kind
    /// З якого боку починається (шторка, смуги).
    public var side: PPTXSide = .left
    /// Для `split` і `blinds`: смуги вертикальні (розходяться вздовж X) чи горизонтальні.
    public var vertical = false
    /// `split`, `box`, `circle`, `diamond`, `plus`: росте від центру (true) чи стискається до нього (false).
    public var outward = true
    public var spokes = 1

    public init(_ kind: Kind) { self.kind = kind }
}

// MARK: - Перехід слайда

public struct PPTXTransition {
    public enum Kind {
        case cut, fade, push, cover, pull, zoom, flip, morph, spin
        /// Відкриття маскою (шторка, шашки, коло тощо) — див. `mask`.
        case mask
    }

    public var kind: Kind = .cut
    public var mask: PPTXMask?
    /// Для `push`, `cover`, `pull`, `flip`: звідки приходить новий слайд.
    public var side: PPTXSide = .right
    /// `fade` через чорне (`thruBlk`).
    public var throughBlack = false
    /// `zoom`: новий слайд наближається (true) чи віддаляється (false).
    public var zoomIn = true
    /// Для morph: `byObject`, `byWord`, `byChar`.
    public var morphOption = "byObject"
    /// Тривалість у секундах.
    public var duration: Double = 0.7
    /// Чи листає клацання (`advClick`, за умовчанням так).
    public var advanceOnClick = true
    /// Автоперехід через стільки секунд (`advTm`); `nil` — немає.
    public var advanceAfter: Double?

    public static let cut = PPTXTransition()

    public init() {}

    public var isInstant: Bool { kind == .cut || duration <= 0.01 }
}

extension PPTXTransition {

    /// Читає `<p:transition>` зі слайда — і з `mc:AlternateContent`, у якому PowerPoint ховає нові види.
    static func read(from root: XMLElement) -> PPTXTransition {
        // Спершу все, що лежить поза AlternateContent (старі файли), потім Choice, потім Fallback.
        var candidates: [XMLElement] = []
        for child in root.elements {
            if child.local == "transition" { candidates.append(child) }
            if child.local == "AlternateContent" {
                for option in child.elements where option.local == "Choice" {
                    candidates.append(contentsOf: option.elements.filter { $0.local == "transition" })
                }
                for option in child.elements where option.local == "Fallback" {
                    candidates.append(contentsOf: option.elements.filter { $0.local == "transition" })
                }
            }
        }
        for node in candidates {
            if let parsed = parse(node) { return parsed }
        }
        return .cut
    }

    private static func parse(_ node: XMLElement) -> PPTXTransition? {
        var result = PPTXTransition()
        // Швидкість: `spd` або точна тривалість p14:dur у мілісекундах.
        switch node.attr("spd") {
        case "fast": result.duration = 0.5
        case "slow": result.duration = 1.0
        default: result.duration = 0.75
        }
        if let ms = node.attrLocal("dur").flatMap(Double.init) { result.duration = ms / 1000 }
        result.advanceOnClick = node.attr("advClick") != "0"
        if let ms = node.attr("advTm").flatMap(Double.init) { result.advanceAfter = ms / 1000 }

        guard let body = node.elements.first(where: { !["sndAc", "extLst"].contains($0.local) }) else {
            // Порожній `<p:transition/>` — це «без ефекту», але з параметрами автоперегортання.
            return result
        }
        let name = body.local
        let dir = body.attr("dir")
        let orient = body.attr("orient")
        func mask(_ kind: PPTXMask.Kind) -> PPTXMask { PPTXMask(kind) }

        switch name {
        case "cut":
            result.kind = .cut
            result.throughBlack = body.attr("thruBlk") == "1"
            if result.throughBlack { result.kind = .fade; result.duration = max(result.duration, 0.4) }
        case "fade":
            result.kind = .fade
            result.throughBlack = body.attr("thruBlk") == "1"
        case "push":
            result.kind = .push
            result.side = PPTXSide.fromMovement(dir, default: .right)
        case "cover":
            result.kind = .cover
            result.side = PPTXSide.fromMovement(dir, default: .right)
        case "pull":
            result.kind = .pull
            result.side = PPTXSide.fromMovement(dir, default: .right)
        case "wipe":
            var m = mask(.wipe)
            m.side = PPTXSide.fromMovement(dir, default: .right)
            result.kind = .mask; result.mask = m
        case "split":
            var m = mask(.split)
            m.vertical = orient == "vert"
            m.outward = dir != "in"
            result.kind = .mask; result.mask = m
        case "blinds":
            var m = mask(.blinds)
            m.vertical = dir == "vert"
            result.kind = .mask; result.mask = m
        case "checker":
            var m = mask(.checker)
            m.vertical = dir == "vert"
            result.kind = .mask; result.mask = m
        case "comb":
            var m = mask(.blinds)
            m.vertical = dir == "vert"
            m.side = m.vertical ? .top : .left
            result.kind = .mask; result.mask = m
        case "randomBar":
            var m = mask(.bars)
            m.vertical = dir == "vert"
            result.kind = .mask; result.mask = m
        case "strips":
            var m = mask(.wipe)
            m.side = PPTXSide.fromMovement(dir, default: .rightBottom)
            result.kind = .mask; result.mask = m
        case "circle":
            result.kind = .mask; result.mask = mask(.circle)
        case "diamond":
            result.kind = .mask; result.mask = mask(.diamond)
        case "plus":
            result.kind = .mask; result.mask = mask(.plus)
        case "wedge":
            result.kind = .mask; result.mask = mask(.wedge)
        case "wheel":
            var m = mask(.wheel)
            m.spokes = Int(body.attr("spokes") ?? "") ?? 4
            result.kind = .mask; result.mask = m
        case "dissolve", "glitter", "honeycomb", "shred", "flash", "newsflash":
            result.kind = name == "newsflash" ? .spin : .mask
            if name != "newsflash" { result.mask = mask(.dissolve) }
        case "zoom":
            result.kind = .zoom
            result.zoomIn = dir != "out"
        case "vortex", "warp", "flythrough":
            result.kind = .zoom
            result.zoomIn = dir != "out" && name != "warp"
        case "flip":
            result.kind = .flip
            result.side = PPTXSide.fromMovement(dir, default: .right)
        case "switch", "gallery", "conveyor", "pan", "ferris":
            result.kind = .push
            result.side = PPTXSide.fromMovement(dir, default: .right)
        case "doors", "window", "prism", "ripple":
            var m = mask(name == "ripple" ? .circle : .split)
            m.vertical = (dir ?? "vert") != "horz"
            m.outward = name != "window"
            result.kind = .mask; result.mask = m
        case "reveal", "wheelReverse", "random":
            result.kind = .fade
        case "morph":
            result.kind = .morph
            result.morphOption = body.attr("option") ?? "byObject"
        default:
            return nil
        }
        return result
    }
}

// MARK: - Станы фигуры

/// Стан однієї фігури в мить анімації. Усе — у частках полотна (зсув) чи множниками.
public struct PPTXShapeState {
    public var visible = true
    public var opacity = 1.0
    /// Зсув центра, частки ширини й висоти слайда.
    public var dx = 0.0, dy = 0.0
    public var scaleX = 1.0, scaleY = 1.0
    /// Поворот додатково до власного, градуси за годинниковою стрілкою.
    public var rotation = 0.0
    /// Маска відкриття (ефект «шторка», «коло»): кадр показаний лише всередині неї.
    public var reveal: Reveal?
    /// Стани окремих абзаців: ефекти «по абзацах» чіпають лише їх.
    public var paragraphs: [Int: ParagraphState] = [:]

    public struct Reveal {
        public var mask: PPTXMask
        public var progress: Double
        /// Ефект виходу: видно те, що ЗА межами відкритого.
        public var leaving: Bool
    }

    public struct ParagraphState {
        public var visible = true
        public var opacity = 1.0
    }

    public init() {}

    public var isIdentity: Bool {
        visible && opacity >= 0.9999 && dx == 0 && dy == 0 && scaleX == 1 && scaleY == 1 && rotation == 0
            && reveal == nil && paragraphs.isEmpty
    }
}

/// Усі стани слайда в мить: за номером фігури (`cNvPr id`).
public struct PPTXPlaybackState {
    public var shapes: [Int: PPTXShapeState] = [:]
    public init() {}
}

// MARK: - Дерево часу

public struct PPTXTimeline {

    public struct Target {
        public var shapeID: Int
        public var paragraphs: ClosedRange<Int>?
    }

    public enum Action {
        /// `p:set` за `style.visibility`.
        case visibility(Bool)
        /// Інше `p:set` — розуміємо лише прозорість.
        case setOpacity(Double)
        /// `p:animEffect`: поява/зникнення прозорістю або маскою.
        case effect(mask: PPTXMask?, entering: Bool)
        /// `p:anim` за числовою властивістю з ключами (час 0…1, вираз).
        case property(String, keys: [(time: Double, expr: String)])
        /// `p:animScale`: множники від/до.
        case scale(from: CGSize, to: CGSize)
        /// `p:animRot`: градуси від/до.
        case rotate(from: Double, to: Double)
        /// `p:animMotion`: ламана в частках слайда відносно початкового місця.
        case motion([CGPoint])
        /// `p:cmd` для звуку й відео.
        case media(String)
    }

    public struct Behavior {
        public var target: Target
        /// Секунди від клацання, що запускає крок.
        public var begin: Double
        public var duration: Double
        /// `fill="hold"`: після кінця лишається в кінцевому стані.
        public var hold: Bool
        public var accel = 0.0
        public var decel = 0.0
        public var autoReverse = false
        public var repeatCount = 1.0
        public var action: Action
    }

    public struct Step {
        /// Крок стартує сам, щойно слайд на екрані (без клацання).
        public var automatic = false
        public var behaviors: [Behavior] = []
        /// Коли закінчується останній ефект кроку.
        public var duration: Double { behaviors.map { $0.begin + $0.duration * $0.repeatCount }.max() ?? 0 }
    }

    /// Звук і відео слайда з `<p:audio>`/`<p:video>`.
    public struct MediaNode {
        public var shapeID: Int
        public var volume = 1.0
        public var muted = false
        /// Скільки слайдів грає без зупинки (`numSld`); 1 — лише цей.
        public var slides = 1
        public var loops = false
        /// Показувати значок, коли не грає (`showWhenStopped`).
        public var showWhenStopped = true
        /// Сховати під час показу (`display="0"` на `cTn`).
        public var hiddenInShow = false
    }

    public var steps: [Step] = []
    public var media: [MediaNode] = []
    /// Фігури, що з'являються лише ефектом входу: до нього їх не видно.
    public var initiallyHidden: Set<Int> = []

    public static let empty = PPTXTimeline()

    public var isEmpty: Bool { steps.isEmpty }
}

extension PPTXTimeline {

    static func read(from root: XMLElement) -> PPTXTimeline {
        var result = PPTXTimeline()
        guard let timing = root.elements.first(where: { $0.local == "timing" }),
              let tree = timing.child("tnLst") else { return result }

        // Корінь: p:par → cTn → childTnLst → p:seq (mainSeq) і, окремо, p:audio / p:video.
        for node in tree.descendants(named: "seq") {
            guard let cTn = node.child("cTn"), cTn.attr("nodeType") == "mainSeq" else { continue }
            let list = cTn.child("childTnLst")?.elements ?? []
            for clickPar in list where clickPar.local == "par" {
                guard let clickTn = clickPar.child("cTn") else { continue }
                var step = Step()
                // `delay="indefinite"` чекає клацання, а умова `onBegin` від самого mainSeq — старт без нього.
                let conditions = clickTn.child("stCondLst")?.elements ?? []
                step.automatic = conditions.contains { $0.attr("evt") == "onBegin" }
                walk(clickTn, offset: 0, isClickRoot: true, into: &step.behaviors)
                if !step.behaviors.isEmpty { result.steps.append(step) }
            }
        }

        // Початкова видимість: якщо перша дія з видимістю — «стати видимою», фігури до кроку не видно.
        var seen = Set<Int>()
        for step in result.steps {
            for behavior in step.behaviors.sorted(by: { $0.begin < $1.begin }) {
                guard case .visibility(let shown) = behavior.action else { continue }
                if !seen.contains(behavior.target.shapeID) {
                    seen.insert(behavior.target.shapeID)
                    if shown, behavior.target.paragraphs == nil { result.initiallyHidden.insert(behavior.target.shapeID) }
                }
            }
        }

        // Звук і відео.
        for kind in ["audio", "video"] {
            for node in tree.descendants(named: kind) {
                guard let cMedia = node.child("cMediaNode"),
                      let target = cMedia.child("tgtEl")?.child("spTgt"),
                      let id = target.attr("spid").flatMap(Int.init) else { continue }
                var info = MediaNode(shapeID: id)
                info.volume = (Double(cMedia.attr("vol") ?? "") ?? 100_000) / 100_000
                info.muted = cMedia.attr("mute") == "1"
                info.slides = Int(cMedia.attr("numSld") ?? "") ?? 1
                info.showWhenStopped = cMedia.attr("showWhenStopped") != "0"
                if let cTn = cMedia.child("cTn") {
                    info.loops = cTn.attr("repeatCount") == "indefinite"
                    // «Сховати під час показу» — лише у значка звуку; ролик мусить бути видно.
                    info.hiddenInShow = kind == "audio" && cTn.attr("display") == "0"
                }
                result.media.append(info)
            }
        }
        return result
    }

    /// Обхід вузлів часу: накопичує затримку й збирає поведінки.
    private static func walk(_ cTn: XMLElement, offset: Double, isClickRoot: Bool = false,
                             into behaviors: inout [Behavior]) {
        var base = offset
        if !isClickRoot { base += delay(of: cTn) }
        for child in cTn.child("childTnLst")?.elements ?? [] {
            switch child.local {
            case "par", "seq", "excl":
                if let inner = child.child("cTn") { walk(inner, offset: base, into: &behaviors) }
            case "set", "anim", "animEffect", "animScale", "animRot", "animMotion", "cmd":
                if let behavior = behavior(from: child, offset: base) { behaviors.append(behavior) }
            default:
                continue
            }
        }
    }

    /// Затримка вузла в секундах з `stCondLst/cond@delay`; «indefinite» — 0 (його запускає клацання).
    private static func delay(of cTn: XMLElement) -> Double {
        for cond in cTn.child("stCondLst")?.elements ?? [] {
            if let text = cond.attr("delay"), let ms = Double(text) { return ms / 1000 }
        }
        return 0
    }

    private static func behavior(from node: XMLElement, offset: Double) -> Behavior? {
        guard let common = node.child("cBhvr"), let cTn = common.child("cTn"),
              let spTgt = common.child("tgtEl")?.child("spTgt"),
              let id = spTgt.attr("spid").flatMap(Int.init) else { return nil }
        var target = Target(shapeID: id, paragraphs: nil)
        if let range = spTgt.child("txEl")?.child("pRg"),
           let start = range.attr("st").flatMap(Int.init), let end = range.attr("end").flatMap(Int.init) {
            target.paragraphs = start...max(start, end)
        }

        let durationMs = Double(cTn.attr("dur") ?? "") ?? 0
        let begin = offset + delay(of: cTn)
        var behavior = Behavior(target: target, begin: begin, duration: max(0, durationMs / 1000),
                                hold: cTn.attr("fill") == "hold", action: .visibility(true))
        behavior.accel = (Double(cTn.attr("accel") ?? "") ?? 0) / 100_000
        behavior.decel = (Double(cTn.attr("decel") ?? "") ?? 0) / 100_000
        behavior.autoReverse = cTn.attr("autoRev") == "1"
        if let repeatText = cTn.attr("repeatCount") {
            behavior.repeatCount = repeatText == "indefinite" ? 1 : (Double(repeatText) ?? 1000) / 1000
        }

        switch node.local {
        case "set":
            let attribute = common.child("attrNameLst")?.child("attrName")?.text ?? ""
            let value = node.child("to")?.child("strVal")?.attr("val") ?? node.child("to")?.child("fltVal")?.attr("val") ?? ""
            if attribute == "style.visibility" {
                behavior.action = .visibility(value == "visible")
            } else if attribute == "style.opacity" {
                behavior.action = .setOpacity(Double(value) ?? 1)
            } else {
                return nil
            }
        case "animEffect":
            let entering = node.attr("transition") != "out"
            let filter = node.attr("filter") ?? "fade"
            behavior.action = .effect(mask: Self.mask(for: filter), entering: entering)
        case "anim":
            let attribute = common.child("attrNameLst")?.child("attrName")?.text ?? ""
            var keys: [(time: Double, expr: String)] = []
            for tav in node.child("tavLst")?.elements ?? [] {
                let time = (Double(tav.attr("tm") ?? "") ?? 0) / 100_000
                let value = tav.child("val")
                let text = value?.child("strVal")?.attr("val") ?? value?.child("fltVal")?.attr("val")
                    ?? value?.child("intVal")?.attr("val") ?? "0"
                keys.append((time, text))
            }
            if keys.isEmpty, let to = node.attr("to") {
                keys = [(0, node.attr("from") ?? "#\(attribute)"), (1, to)]
            }
            guard !keys.isEmpty else { return nil }
            behavior.action = .property(attribute, keys: keys)
        case "animScale":
            func factor(_ element: XMLElement?, key: String) -> CGSize? {
                guard let element else { return nil }
                let x = (Double(element.attr("x") ?? "") ?? 100_000) / 100_000
                let y = (Double(element.attr("y") ?? "") ?? 100_000) / 100_000
                return CGSize(width: x, height: y)
            }
            let from = factor(node.child("from"), key: "from") ?? CGSize(width: 1, height: 1)
            if let to = factor(node.child("to"), key: "to") {
                behavior.action = .scale(from: from, to: to)
            } else if let by = factor(node.child("by"), key: "by") {
                behavior.action = .scale(from: CGSize(width: 1, height: 1), to: by)
            } else {
                return nil
            }
        case "animRot":
            let by = Double(node.attr("by") ?? "").map { $0 / 60_000 }
            let from = Double(node.attr("from") ?? "").map { $0 / 60_000 } ?? 0
            let to = Double(node.attr("to") ?? "").map { $0 / 60_000 }
            if let to { behavior.action = .rotate(from: from, to: to) }
            else if let by { behavior.action = .rotate(from: 0, to: by) }
            else { return nil }
        case "animMotion":
            guard let path = node.attr("path") else { return nil }
            let points = Self.motionPath(path)
            guard points.count >= 2 else { return nil }
            behavior.action = .motion(points)
        case "cmd":
            behavior.action = .media(node.attr("cmd") ?? "")
        default:
            return nil
        }
        return behavior
    }

    /// Фільтр `animEffect` → маска. `nil` — просто плавна поява.
    private static func mask(for filter: String) -> PPTXMask? {
        let open = filter.firstIndex(of: "(")
        let name = (open.map { String(filter[..<$0]) } ?? filter).lowercased()
        let arguments: [String] = open.map {
            filter[filter.index(after: $0)...].dropLast(filter.hasSuffix(")") ? 1 : 0)
                .split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces).lowercased() }
        } ?? []
        let first = arguments.first ?? ""
        switch name {
        case "wipe", "peek":
            var m = PPTXMask(.wipe)
            m.side = PPTXSide.fromName(first) ?? .left
            return m
        case "strips":
            var m = PPTXMask(.wipe)
            m.side = PPTXSide.fromName(first) ?? .leftTop
            return m
        case "split":
            var m = PPTXMask(.split)
            m.vertical = arguments.contains("vertical")
            m.outward = !arguments.contains("in")
            return m
        case "barn":
            var m = PPTXMask(.split)
            m.vertical = first.contains("vertical")
            m.outward = first.hasPrefix("out")
            return m
        case "blinds":
            var m = PPTXMask(.blinds)
            m.vertical = first == "vertical"
            return m
        case "box": var m = PPTXMask(.box); m.outward = first != "in"; return m
        case "circle": var m = PPTXMask(.circle); m.outward = first != "in"; return m
        case "diamond": var m = PPTXMask(.diamond); m.outward = first != "in"; return m
        case "plus": var m = PPTXMask(.plus); m.outward = first != "in"; return m
        case "wedge": return PPTXMask(.wedge)
        case "wheel": var m = PPTXMask(.wheel); m.spokes = Int(first) ?? 4; return m
        case "checkerboard": var m = PPTXMask(.checker); m.vertical = first == "down"; return m
        case "randombar": var m = PPTXMask(.bars); m.vertical = first == "vertical"; return m
        case "dissolve", "pixelate", "image": return PPTXMask(.dissolve)
        default: return nil
        }
    }

    /// Траєкторія `M x y L x y C … E` — частки слайда. Криву Безьє розкладаємо на відрізки.
    private static func motionPath(_ path: String) -> [CGPoint] {
        let tokens = path.split(whereSeparator: { $0 == " " || $0 == "," }).map(String.init)
        var points: [CGPoint] = []
        var command = "M"
        var numbers: [Double] = []
        func flush() {
            guard !numbers.isEmpty else { return }
            switch command {
            case "M", "L", "m", "l":
                var i = 0
                while i + 1 < numbers.count {
                    points.append(CGPoint(x: numbers[i], y: numbers[i + 1]))
                    i += 2
                }
            case "C", "c":
                var i = 0
                while i + 5 < numbers.count {
                    let start = points.last ?? .zero
                    let c1 = CGPoint(x: numbers[i], y: numbers[i + 1])
                    let c2 = CGPoint(x: numbers[i + 2], y: numbers[i + 3])
                    let end = CGPoint(x: numbers[i + 4], y: numbers[i + 5])
                    for step in 1...12 {
                        let t = Double(step) / 12, u = 1 - t
                        points.append(CGPoint(
                            x: u * u * u * start.x + 3 * u * u * t * c1.x + 3 * u * t * t * c2.x + t * t * t * end.x,
                            y: u * u * u * start.y + 3 * u * u * t * c1.y + 3 * u * t * t * c2.y + t * t * t * end.y))
                    }
                    i += 6
                }
            default: break
            }
            numbers.removeAll()
        }
        for token in tokens {
            if let value = Double(token) {
                numbers.append(value)
            } else if token.count == 1, token.first!.isLetter {
                flush()
                command = token
            }
        }
        flush()
        return points
    }
}

// MARK: - Рахунок стану

extension PPTXTimeline {

    /// Місце кожної фігури слайда за `cNvPr id` — потрібне, щоб порахувати вирази `#ppt_x`. У груп — об'єднання дітей.
    struct Frames {
        var byID: [Int: CGRect] = [:]
    }

    static func frames(of slide: PPTXDocument.Slide) -> Frames {
        var frames = Frames()
        for shape in slide.shapes where !shape.isDecoration {
            if shape.id != 0 {
                frames.byID[shape.id] = (frames.byID[shape.id]?.union(shape.frame)) ?? shape.frame
            }
            for group in shape.ancestry {
                frames.byID[group] = (frames.byID[group]?.union(shape.frame)) ?? shape.frame
            }
        }
        return frames
    }

    /// Стан слайда, коли виконано `completed` кроків і (необов'язково) триває наступний на `time` секунді.
    public func state(of slide: PPTXDocument.Slide, completed: Int,
                      active: (step: Int, time: Double)? = nil) -> PPTXPlaybackState {
        var result = PPTXPlaybackState()
        for id in initiallyHidden {
            var hidden = PPTXShapeState()
            hidden.visible = false
            result.shapes[id] = hidden
        }
        let frames = Self.frames(of: slide)
        for index in 0..<min(completed, steps.count) {
            for behavior in steps[index].behaviors {
                apply(behavior, at: .infinity, frames: frames, into: &result)
            }
        }
        if let active, steps.indices.contains(active.step) {
            for behavior in steps[active.step].behaviors {
                apply(behavior, at: active.time, frames: frames, into: &result)
            }
        }
        return result
    }

    private func apply(_ behavior: Behavior, at time: Double, frames: Frames, into result: inout PPTXPlaybackState) {
        let local = time - behavior.begin
        guard local >= 0 else { return }
        let id = behavior.target.shapeID

        var cycle = local
        var progress = 1.0
        let ended: Bool
        if behavior.duration > 0 {
            let total = behavior.duration * behavior.repeatCount * (behavior.autoReverse ? 2 : 1)
            ended = local >= total
            if !ended {
                let span = behavior.duration * (behavior.autoReverse ? 2 : 1)
                cycle = local.truncatingRemainder(dividingBy: span)
                progress = cycle / behavior.duration
                if behavior.autoReverse && progress > 1 { progress = 2 - progress }
                progress = Self.shaped(progress, accel: behavior.accel, decel: behavior.decel)
            } else {
                progress = behavior.autoReverse ? 0 : 1
            }
        } else {
            ended = true
        }
        // Дія без `fill="hold"` після кінця знімається (виділення: пульс, поворот).
        if ended && !behavior.hold {
            if case .visibility = behavior.action {} else if case .setOpacity = behavior.action {} else { return }
        }

        var state = result.shapes[id] ?? PPTXShapeState()
        let frame = frames.byID[id] ?? CGRect(x: 0, y: 0, width: 1, height: 1)
        let center = CGPoint(x: frame.midX, y: frame.midY)

        switch behavior.action {
        case .visibility(let shown):
            if let range = behavior.target.paragraphs {
                for paragraph in range {
                    var item = state.paragraphs[paragraph] ?? PPTXShapeState.ParagraphState()
                    item.visible = shown
                    state.paragraphs[paragraph] = item
                }
            } else {
                state.visible = shown
            }
        case .setOpacity(let value):
            state.opacity = value
        case .effect(let mask, let entering):
            if let range = behavior.target.paragraphs, mask == nil {
                for paragraph in range {
                    var item = state.paragraphs[paragraph] ?? PPTXShapeState.ParagraphState()
                    item.opacity = entering ? progress : 1 - progress
                    state.paragraphs[paragraph] = item
                }
            } else if let mask {
                let finished = ended && behavior.duration > 0
                if entering {
                    state.reveal = finished ? nil : PPTXShapeState.Reveal(mask: mask, progress: progress, leaving: false)
                } else {
                    state.reveal = PPTXShapeState.Reveal(mask: mask, progress: progress, leaving: true)
                    if finished { state.visible = false }
                }
            } else {
                state.opacity *= entering ? progress : 1 - progress
            }
        case .property(let attribute, let keys):
            let value = Self.interpolate(keys, at: progress, frame: frame)
            switch attribute {
            case "ppt_x": state.dx = value - center.x
            case "ppt_y": state.dy = value - center.y
            case "ppt_w": state.scaleX = frame.width > 0 ? max(0, value) / frame.width : 1
            case "ppt_h": state.scaleY = frame.height > 0 ? max(0, value) / frame.height : 1
            case "style.rotation", "r": state.rotation = value
            case "style.opacity": state.opacity = max(0, min(1, value))
            default: break
            }
        case .scale(let from, let to):
            state.scaleX *= from.width + (to.width - from.width) * progress
            state.scaleY *= from.height + (to.height - from.height) * progress
        case .rotate(let from, let to):
            state.rotation += from + (to - from) * progress
        case .motion(let points):
            let point = Self.along(points, at: progress)
            state.dx += point.x
            state.dy += point.y
        case .media:
            break
        }
        result.shapes[id] = state
    }

    /// Прискорення і сповільнення: частки часу, що розганяється і гальмується.
    private static func shaped(_ t: Double, accel: Double, decel: Double) -> Double {
        let a = max(0, min(1, accel)), d = max(0, min(1, decel))
        guard a > 0 || d > 0 else { return t }
        let top = 1 / (1 - a / 2 - d / 2)
        if t < a { return top * t * t / (2 * a) }
        if t <= 1 - d { return top * (t - a / 2) }
        let rest = 1 - t
        return 1 - top * rest * rest / (2 * d)
    }

    private static func interpolate(_ keys: [(time: Double, expr: String)], at progress: Double, frame: CGRect) -> Double {
        let sorted = keys.sorted { $0.time < $1.time }
        func value(_ expression: String) -> Double { PPTXExpression.evaluate(expression, frame: frame) }
        guard let first = sorted.first else { return 0 }
        if progress <= first.time { return value(first.expr) }
        for index in 1..<max(sorted.count, 1) where index < sorted.count {
            let a = sorted[index - 1], b = sorted[index]
            if progress <= b.time {
                let span = b.time - a.time
                let fraction = span > 0 ? (progress - a.time) / span : 1
                let va = value(a.expr), vb = value(b.expr)
                return va + (vb - va) * fraction
            }
        }
        return value(sorted.last!.expr)
    }

    private static func along(_ points: [CGPoint], at progress: Double) -> CGPoint {
        var lengths: [Double] = []
        var total = 0.0
        for index in 1..<points.count {
            let length = hypot(points[index].x - points[index - 1].x, points[index].y - points[index - 1].y)
            lengths.append(length)
            total += length
        }
        guard total > 0 else { return points.last ?? .zero }
        var distance = total * max(0, min(1, progress))
        for (index, length) in lengths.enumerated() {
            if distance <= length || index == lengths.count - 1 {
                let f = length > 0 ? min(1, distance / length) : 1
                let a = points[index], b = points[index + 1]
                return CGPoint(x: a.x + (b.x - a.x) * f, y: a.y + (b.y - a.y) * f)
            }
            distance -= length
        }
        return points.last ?? .zero
    }
}

/// Вирази зі значень `p:anim`: `#ppt_x`, `0-#ppt_w/2`, `1+#ppt_w/2`, `#ppt_y-#ppt_h*0.5`.
enum PPTXExpression {

    static func evaluate(_ text: String, frame: CGRect) -> Double {
        var parser = Parser(characters: Array(text.replacingOccurrences(of: " ", with: "")),
                            variables: ["ppt_x": frame.midX, "ppt_y": frame.midY,
                                        "ppt_w": frame.width, "ppt_h": frame.height])
        return parser.sum()
    }

    private struct Parser {
        let characters: [Character]
        let variables: [String: Double]
        var position = 0

        init(characters: [Character], variables: [String: Double]) {
            self.characters = characters
            self.variables = variables
        }

        mutating func sum() -> Double {
            var value = product()
            while position < characters.count, characters[position] == "+" || characters[position] == "-" {
                let op = characters[position]
                position += 1
                let right = product()
                value = op == "+" ? value + right : value - right
            }
            return value
        }

        mutating func product() -> Double {
            var value = atom()
            while position < characters.count, characters[position] == "*" || characters[position] == "/" {
                let op = characters[position]
                position += 1
                let right = atom()
                if op == "*" { value *= right } else { value = right == 0 ? 0 : value / right }
            }
            return value
        }

        mutating func atom() -> Double {
            guard position < characters.count else { return 0 }
            let c = characters[position]
            if c == "(" {
                position += 1
                let value = sum()
                if position < characters.count, characters[position] == ")" { position += 1 }
                return value
            }
            if c == "-" {
                position += 1
                return -atom()
            }
            if c == "#" {
                position += 1
                var name = ""
                while position < characters.count, characters[position].isLetter || characters[position] == "_" {
                    name.append(characters[position])
                    position += 1
                }
                return variables[name] ?? 0
            }
            var number = ""
            while position < characters.count, characters[position].isNumber || characters[position] == "." || characters[position] == "e" {
                number.append(characters[position])
                position += 1
            }
            if number.isEmpty { position += 1; return 0 }
            return Double(number) ?? 0
        }
    }
}

// MARK: - XML-помічники

extension XMLElement {
    var local: String {
        let full = name ?? ""
        if let colon = full.lastIndex(of: ":") { return String(full[full.index(after: colon)...]) }
        return full
    }

    var elements: [XMLElement] { (children ?? []).compactMap { $0 as? XMLElement } }

    func child(_ local: String) -> XMLElement? { elements.first { $0.local == local } }

    func attr(_ name: String) -> String? { attribute(forName: name)?.stringValue }

    /// Атрибут за локальним іменем, без огляду на префікс (`p14:dur`).
    func attrLocal(_ local: String) -> String? {
        for attribute in attributes ?? [] {
            let full = attribute.name ?? ""
            let short = full.lastIndex(of: ":").map { String(full[full.index(after: $0)...]) } ?? full
            if short == local { return attribute.stringValue }
        }
        return nil
    }

    func descendants(named local: String) -> [XMLElement] {
        var found: [XMLElement] = []
        for child in elements {
            if child.local == local { found.append(child) }
            found.append(contentsOf: child.descendants(named: local))
        }
        return found
    }

    var text: String { (stringValue ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
}

extension XMLNode {
    /// `nodes(forXPath:)` для запитів «десь усередині» (`.//…`) — але справді лише всередині цього вузла.
    ///
    /// XPath у Foundation на осі нащадків не зупиняється на вузлі, якщо той останній серед своїх сусідів, і йде
    /// далі документом. Остання клітинка таблиці брала так абзац заголовка, що стоїть на слайді після таблиці, —
    /// і в п'ятому стовпці з'являвся вертикальний дубль «TAB / LE / SMA…»; так само фігура, остання в групі, без
    /// тексту, картинки чи рамки, брала їх у наступної фігури. Відсіюємо все, що не лежить у цьому вузлі.
    func nodes(inside query: String) throws -> [XMLNode] {
        try nodes(forXPath: query).filter { $0.lies(in: self) }
    }

    /// Чи лежить вузол усередині `root` (сам `root` — ні).
    func lies(in root: XMLNode) -> Bool {
        var node = parent
        while let current = node {
            if current === root { return true }
            node = current.parent
        }
        return false
    }
}
