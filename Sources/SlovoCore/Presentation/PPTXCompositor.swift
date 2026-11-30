import Foundation
import CoreGraphics

/// Швидкі кадри анімації й morph: слайд не перемальовується цілком тридцять разів на секунду.
///
/// Раніше кожен кадр кроку анімації чи перетікання малював увесь слайд наново — фон, картинки з тінями, весь текст:
/// 20–35 мс на звичайному слайді, понад 100 мс на слайді з великими фото й тінями, а morph — до 200 мс на кадр. Зал
/// отримував 5–15 кадрів на секунду замість тридцяти: ефекти йшли повільно й ривками.
///
/// Тепер те, що в цьому кроці не рухається, малюється один раз (шари «до» і «після» рухомих фігур), а кожна рухома
/// фігура — один раз у свою картинку. Кадр лише складає готові картинки з рухом, масштабом, поворотом, маскою й
/// прозорістю анімації — кілька мілісекунд, хоч який складний слайд. Кінцевий нерухомий кадр і далі малює
/// `PPTXRenderer.image` — точно, як мініатюра.
public enum PPTXCompositor {

    /// Фігура, намальована один раз у свою картинку, і де ця картинка лежить на кадрі (точки, Y вниз).
    public struct Sprite {
        let image: PPTXPrepared
        let bounds: CGRect
    }

    static func pixelRect(_ shape: PPTXDocument.Shape, _ size: CGSize) -> CGRect {
        CGRect(x: shape.frame.minX * size.width, y: shape.frame.minY * size.height,
               width: shape.frame.width * size.width, height: shape.frame.height * size.height)
    }

    /// Фігура в окрему картинку — без руху анімації, з тими абзацами, що зараз видно. `unrotated` — без власного
    /// повороту (morph повертає сам). `nil` — від фігури на кадрі нічого не видно.
    static func sprite(of original: PPTXDocument.Shape, paragraphs: [Int: PPTXShapeState.ParagraphState],
                       document: PPTXDocument, size: CGSize, unrotated: Bool = false) -> Sprite? {
        var shape = original
        if unrotated { shape.rotation = 0 }
        let box = estimatedBox(shape, size)
        guard !box.isNull, box.width >= 1, box.height >= 1,
              let context = PPTXRenderer.canvas(box.size, origin: box.origin) else { return nil }
        var state = PPTXShapeState()
        state.paragraphs = paragraphs
        PPTXRenderer.drawLayer(.init(shape: shape, state: state), document: document, context: context,
                               size: size, overlays: [:])
        guard let image = context.makeImage(),
              let used = usedArea(context, width: Int(box.width), height: Int(box.height)) else { return nil }
        guard let cropped = image.cropping(to: used) else { return Sprite(image: PPTXPrepared(image), bounds: box) }
        return Sprite(image: PPTXPrepared(cropped),
                      bounds: CGRect(x: box.minX + used.minX, y: box.minY + used.minY,
                                     width: used.width, height: used.height))
    }

    /// Де на кадрі може бути видно фігуру (точки, Y вниз): рамка з поворотом, тінями й запасом на текст, що
    /// виходить за рамку.
    static func estimatedBox(_ shape: PPTXDocument.Shape, _ size: CGSize) -> CGRect {
        let rect = pixelRect(shape, size)
        var box = rect
        if shape.rotation != 0 {
            let turn = CGAffineTransform(translationX: rect.midX, y: rect.midY)
                .rotated(by: shape.rotation * .pi / 180)
                .translatedBy(x: -rect.midX, y: -rect.midY)
            box = rect.applying(turn)
        }
        var pad = 4.0 + shape.strokeWidth * size.height
        for shadow in [shape.shadow, shape.textShadow].compactMap({ $0 }) {
            pad += shadow.blur * size.height * 2
                + max(abs(shadow.offset.width), abs(shadow.offset.height)) * size.height
        }
        box = box.insetBy(dx: -pad, dy: -pad)
        let limit = CGRect(origin: .zero, size: size).insetBy(dx: -size.width * 0.25, dy: -size.height * 0.25)
        // Текст без автопідгонки виходить за свою рамку як завгодно далеко (великий заголовок у тонкій рамці — на
        // пів слайда): для фігури з текстом — увесь кадр із запасом, зайве потім обріже `usedArea`.
        if !shape.paragraphs.isEmpty { return limit.integral }
        return box.intersection(limit).integral
    }

    /// Рух анімації фігури (зсув, поворот, масштаб навколо центру) — як у `PPTXRenderer.drawLayer`.
    static func motion(_ shape: PPTXDocument.Shape, _ state: PPTXShapeState, _ size: CGSize) -> CGAffineTransform {
        guard state.dx != 0 || state.dy != 0 || state.scaleX != 1 || state.scaleY != 1 || state.rotation != 0
        else { return .identity }
        let rect = pixelRect(shape, size)
        var t = CGAffineTransform(translationX: state.dx * size.width + rect.midX, y: state.dy * size.height + rect.midY)
        if state.rotation != 0 { t = t.rotated(by: state.rotation * .pi / 180) }
        t = t.scaledBy(x: state.scaleX, y: state.scaleY)
        return t.translatedBy(x: -rect.midX, y: -rect.midY)
    }

    /// Шматок кадру, який доводиться малювати процесором (маска, поява абзацами, кадр ролика, текст, що міняє
    /// рамку): лише в межах `region`, а не на весь кадр.
    static func cpuPiece(region: CGRect, size: CGSize, draw: (CGContext) -> Void) -> PPTXFrameOp? {
        let box = region.intersection(CGRect(origin: .zero, size: size)).integral
        guard !box.isNull, box.width >= 1, box.height >= 1,
              let context = PPTXRenderer.canvas(box.size, origin: box.origin) else { return nil }
        draw(context)
        guard let image = context.makeImage() else { return nil }
        return PPTXFrameOp(image: PPTXPrepared(image), bounds: box)
    }

    /// Готова картинка фігури зі станом анімації як шматок кадру. Маска (шторка, коло) — процесором у межах фігури,
    /// решта (рух, масштаб, поворот, прозорість) — складанням.
    static func op(_ sprite: Sprite, shape: PPTXDocument.Shape, state: PPTXShapeState, size: CGSize) -> PPTXFrameOp? {
        guard state.visible, state.opacity > 0.001, state.scaleX > 0.0001, state.scaleY > 0.0001 else { return nil }
        if state.reveal != nil {
            let region = sprite.bounds.applying(motion(shape, state, size))
            return cpuPiece(region: region, size: size) { context in
                draw(sprite, shape: shape, state: state, context: context, size: size)
            }
        }
        return PPTXFrameOp(image: sprite.image, bounds: sprite.bounds, transform: motion(shape, state, size),
                           alpha: state.opacity)
    }

    /// Де на полотні щось намальовано (рядок 0 — верх). `nil` — полотно порожнє.
    private static func usedArea(_ context: CGContext, width: Int, height: Int) -> CGRect? {
        guard let data = context.data else { return CGRect(x: 0, y: 0, width: width, height: height) }
        let row = context.bytesPerRow / 4
        let pixels = data.bindMemory(to: UInt32.self, capacity: row * height)
        var top = -1, bottom = -1, left = width, right = -1
        for y in 0..<height {
            let line = pixels + y * row
            var first = -1, last = -1
            for x in 0..<width where line[x] >> 24 != 0 { first = x; break }
            guard first >= 0 else { continue }
            var x = width - 1
            while x >= first { if line[x] >> 24 != 0 { last = x; break }; x -= 1 }
            if top < 0 { top = y }
            bottom = y
            left = min(left, first)
            right = max(right, last)
        }
        guard top >= 0, right >= left else { return nil }
        return CGRect(x: left, y: top, width: right - left + 1, height: bottom - top + 1)
    }

    /// Готова картинка фігури зі станом анімації — ті самі рух, поворот, масштаб, маска й прозорість, що в
    /// `PPTXRenderer.drawLayer`.
    static func draw(_ sprite: Sprite, shape: PPTXDocument.Shape, state: PPTXShapeState,
                     context: CGContext, size: CGSize) {
        guard state.visible, state.opacity > 0.001, state.scaleX > 0.0001, state.scaleY > 0.0001 else { return }
        let rect = pixelRect(shape, size)
        context.saveGState()
        if state.dx != 0 || state.dy != 0 || state.scaleX != 1 || state.scaleY != 1 || state.rotation != 0 {
            context.translateBy(x: state.dx * size.width + rect.midX, y: state.dy * size.height + rect.midY)
            if state.rotation != 0 { context.rotate(by: state.rotation * .pi / 180) }
            context.scaleBy(x: state.scaleX, y: state.scaleY)
            context.translateBy(x: -rect.midX, y: -rect.midY)
        }
        if let reveal = state.reveal {
            let region = PPTXMasks.region(reveal.mask, progress: reveal.progress, in: rect.insetBy(dx: -1, dy: -1))
            if reveal.leaving {
                let outside = CGMutablePath()
                outside.addRect(rect.insetBy(dx: -size.width, dy: -size.height))
                outside.addPath(region)
                context.addPath(outside)
                context.clip(using: .evenOdd)
            } else {
                context.addPath(region)
                context.clip()
            }
        }
        if state.opacity < 0.999 { context.setAlpha(CGFloat(state.opacity)) }
        PPTXRenderer.drawUpright(sprite.image.image, in: sprite.bounds, context: context)
        context.restoreGState()
    }
}

// MARK: - Крок анімації

/// Готовий до кадрів крок анімації одного слайда: шари без руху вже намальовані, рухомі фігури — у своїх картинках.
/// Будується раз на крок (зазвичай заздалегідь, поки слайд стоїть), кадр — `frame(state:)`.
public final class PPTXStepPlan {

    private enum Item {
        /// Шар фігур, що в цьому кроці не рухаються (перший — разом із фоном).
        case still(PPTXPrepared)
        /// Рухома фігура, намальована один раз.
        case sprite(PPTXDocument.Shape, PPTXCompositor.Sprite?)
        /// Фігура, яку доводиться малювати щокадру (поява абзацами, кадр ролика), і де вона на кадрі без руху.
        case live(PPTXDocument.Shape, CGRect)
    }

    public let step: Int
    public let size: CGSize
    private let items: [Item]
    private let document: PPTXDocument
    private let hidden: Set<Int>

    /// Скільки фігур малюється картинкою і скільки щокадру — для перевірки.
    public var sprites: Int { items.filter { if case .sprite = $0 { return true } else { return false } }.count }
    public var liveShapes: Int { items.filter { if case .live = $0 { return true } else { return false } }.count }
    public var stillLayers: Int { items.filter { if case .still = $0 { return true } else { return false } }.count }

    public init?(slide: PPTXDocument.Slide, document: PPTXDocument, size: CGSize, step index: Int) {
        let timeline = slide.timeline
        guard timeline.steps.indices.contains(index) else { return nil }
        step = index
        self.size = size
        self.document = document
        let behaviors = timeline.steps[index].behaviors
        let targets = Set(behaviors.map { $0.target.shapeID })
        let byParagraph = Set(behaviors.filter { $0.target.paragraphs != nil }.map { $0.target.shapeID })
        let base = timeline.state(of: slide, completed: index)
        let hidden = Set(timeline.media.filter(\.hiddenInShow).map(\.shapeID))
        self.hidden = hidden

        var items: [Item] = []
        var run: [PPTXRenderer.Layer] = []
        var first = true
        func flush() {
            var image: CGImage?
            if first {
                image = PPTXRenderer.compose(backgrounds: [(slide.background, 1)], layers: run,
                                             document: document, size: size)
                first = false
            } else if !run.isEmpty, let context = PPTXRenderer.canvas(size) {
                for layer in run {
                    PPTXRenderer.drawLayer(layer, document: document, context: context, size: size, overlays: [:])
                }
                image = context.makeImage()
            }
            if let image { items.append(.still(PPTXPrepared(image))) }
            run = []
        }
        for shape in slide.shapes {
            let moving = !shape.isDecoration && !hidden.contains(shape.id)
                && (targets.contains(shape.id) || shape.ancestry.contains { targets.contains($0) })
            guard moving else {
                var own = PPTXShapeState()
                if !shape.isDecoration {
                    own = PPTXRenderer.combined(state: base, for: shape)
                    if hidden.contains(shape.id) { own.visible = false }
                }
                run.append(.init(shape: shape, state: own))
                continue
            }
            flush()
            if shape.isVideo || byParagraph.contains(shape.id) || shape.ancestry.contains(where: byParagraph.contains) {
                // Межі — за картинкою фігури з усіма абзацами: текст буває далеко за рамкою.
                let whole = shape.isVideo ? nil : PPTXCompositor.sprite(of: shape, paragraphs: [:], document: document,
                                                                        size: size)
                let region = (whole?.bounds ?? PPTXCompositor.pixelRect(shape, size)).insetBy(dx: -4, dy: -4)
                items.append(.live(shape, region))
            } else {
                let paragraphs = base.shapes[shape.id]?.paragraphs ?? [:]
                items.append(.sprite(shape, PPTXCompositor.sprite(of: shape, paragraphs: paragraphs,
                                                                  document: document, size: size)))
            }
        }
        flush()
        self.items = items
    }

    /// Завантажити готові шари й картинки у відеокарту заздалегідь (поки слайд стоїть), щоб перший кадр не чекав.
    public func warmUp() {
        var images: [PPTXPrepared] = []
        for item in items {
            switch item {
            case .still(let image): images.append(image)
            case .sprite(_, let sprite): if let sprite { images.append(sprite.image) }
            case .live: break
            }
        }
        PPTXFrameAssembler.warmUp(images)
    }

    /// Кадр кроку зі станом анімації `state` (`PPTXTimeline.state(… active:)`); `overlays` — кадри роликів.
    public func frame(state: PPTXPlaybackState, overlays: [Int: CGImage] = [:]) -> CGImage? {
        PPTXFrameAssembler.render(ops(state: state, overlays: overlays), size: size)
    }

    /// Те саме складання — шматками, які лишається покласти один на одного.
    public func ops(state: PPTXPlaybackState, overlays: [Int: CGImage] = [:]) -> [PPTXFrameOp] {
        let whole = CGRect(origin: .zero, size: size)
        var result: [PPTXFrameOp] = []
        for item in items {
            switch item {
            case .still(let image):
                result.append(PPTXFrameOp(image: image, bounds: whole))
            case .sprite(let shape, let sprite):
                guard let sprite,
                      let op = PPTXCompositor.op(sprite, shape: shape,
                                                 state: PPTXRenderer.combined(state: state, for: shape), size: size)
                else { continue }
                result.append(op)
            case .live(let shape, let bounds):
                var own = PPTXRenderer.combined(state: state, for: shape)
                if hidden.contains(shape.id) { own.visible = false }
                guard own.visible, own.opacity > 0.001 else { continue }
                let region = bounds.applying(PPTXCompositor.motion(shape, own, size))
                let document = self.document, canvas = self.size
                if let op = PPTXCompositor.cpuPiece(region: region, size: canvas, draw: { context in
                    PPTXRenderer.drawLayer(.init(shape: shape, state: own), document: document, context: context,
                                           size: canvas, overlays: overlays)
                }) { result.append(op) }
            }
        }
        return result
    }
}

// MARK: - Morph

/// Готове перетікання двох слайдів: фони й фігури намальовані один раз, кадр лише пересуває, масштабує й розчиняє
/// їхні картинки. Пари з текстом, що міняє розмір рамки, і обрізку картинки малюємо щокадру — як раніше.
public final class PPTXMorphPlan {

    private enum Piece {
        case fadeOut(PPTXCompositor.Sprite)
        case fadeIn(PPTXCompositor.Sprite)
        /// Пара картинок: звідки кожна, куди пливе, поворот; `blend` — розчиняти стару в нову, `overlay` — стара
        /// поверх нової (колір пливе), інакше лише нова.
        case pair(old: PPTXCompositor.Sprite?, new: PPTXCompositor.Sprite?, from: CGRect, to: CGRect,
                  turn: (Double, Double), mode: Mode)
        /// Пару малюємо щокадру, як `PPTXTransitionRenderer.morphFrame`, у межах `region`.
        case live(old: PPTXDocument.Shape, new: PPTXDocument.Shape, same: Bool, region: CGRect)
    }
    private enum Mode { case newOnly, overlay, blend }

    public let size: CGSize
    private let pieces: [Piece]
    private let oldBackground: PPTXPrepared?
    private let newBackground: PPTXPrepared?
    private let document: PPTXDocument
    private let oldSlide: PPTXDocument.Slide
    private let newSlide: PPTXDocument.Slide
    private let oldState: PPTXPlaybackState?
    private let newState: PPTXPlaybackState?

    /// Скільки пар малюється щокадру — для перевірки.
    public var livePairs: Int { pieces.filter { if case .live = $0 { return true } else { return false } }.count }
    public var spritePieces: Int { pieces.count - livePairs }
    /// Скільки площі слайда займають пари, що малюються щокадру (сума їхніх областей, частка від слайда).
    public var liveCoverage: Double {
        let area = pieces.reduce(0.0) { sum, piece in
            if case .live(_, _, _, let region) = piece { return sum + region.width * region.height }
            return sum
        }
        return area / Double(max(1, size.width * size.height))
    }

    public init(from old: PPTXDocument.Slide, to new: PPTXDocument.Slide, in document: PPTXDocument, size: CGSize,
                oldState: PPTXPlaybackState? = nil, newState: PPTXPlaybackState? = nil) {
        self.size = size
        self.document = document
        oldSlide = old
        newSlide = new
        self.oldState = oldState
        self.newState = newState
        let oldAll = PPTXTransitionRenderer.shown(old, oldState)
        let newAll = PPTXTransitionRenderer.shown(new, newState)
        // Спільні прикраси стоять на місці: вони в обох фонах, а не перетікають.
        let shared = PPTXTransitionRenderer.sharedDecorations(oldAll, newAll)
        let staticLayers = shared.new.sorted().map { PPTXRenderer.Layer(shape: newAll[$0], state: PPTXShapeState()) }
        oldBackground = PPTXRenderer.compose(backgrounds: [(old.background, 1)], layers: staticLayers, document: document,
                                             size: size).map(PPTXPrepared.init)
        newBackground = PPTXRenderer.compose(backgrounds: [(new.background, 1)], layers: staticLayers, document: document,
                                             size: size).map(PPTXPrepared.init)

        let oldShapes = oldAll.indices.filter { !shared.old.contains($0) }.map { oldAll[$0] }
        let newShapes = newAll.indices.filter { !shared.new.contains($0) }.map { newAll[$0] }
        let matches = PPTXTransitionRenderer.match(oldShapes, newShapes)
        let matchedOld = Set(matches.values)
        func paragraphs(_ shape: PPTXDocument.Shape, _ state: PPTXPlaybackState?) -> [Int: PPTXShapeState.ParagraphState] {
            state?.shapes[shape.id]?.paragraphs ?? [:]
        }

        var pieces: [Piece] = []
        // Зникаючі — під усім.
        for (index, shape) in oldShapes.enumerated() where !matchedOld.contains(index) {
            if let sprite = PPTXCompositor.sprite(of: shape, paragraphs: paragraphs(shape, oldState),
                                                  document: document, size: size) {
                pieces.append(.fadeOut(sprite))
            }
        }
        for (index, shape) in newShapes.enumerated() {
            guard let oldIndex = matches[index] else {
                if let sprite = PPTXCompositor.sprite(of: shape, paragraphs: paragraphs(shape, newState),
                                                      document: document, size: size) {
                    pieces.append(.fadeIn(sprite))
                }
                continue
            }
            let before = oldShapes[oldIndex]
            let same = PPTXTransitionRenderer.sameLook(before, shape)
            let a = PPTXCompositor.pixelRect(before, size), b = PPTXCompositor.pixelRect(shape, size)
            let hasText = !before.paragraphs.isEmpty || !shape.paragraphs.isEmpty
            let resized = abs(a.width - b.width) > max(a.width, b.width) * 0.01 + 0.5
                || abs(a.height - b.height) > max(a.height, b.height) * 0.01 + 0.5
            let cropMoves = before.crop.left != shape.crop.left || before.crop.top != shape.crop.top
                || before.crop.right != shape.crop.right || before.crop.bottom != shape.crop.bottom
            let thin = a.width < 1 || a.height < 1 || b.width < 1 || b.height < 1
                || before.outline == .line || shape.outline == .line
            // 3D-модель міняє поворот: її щокадру малюємо з GLB, а не переносимо готовий знімок.
            if (hasText && resized) || cropMoves || thin || before.isVideo || shape.isVideo
                || before.model != nil || shape.model != nil {
                // Межі — обидва кінці перетікання (з текстом, що за рамкою) і запас на перенос рядків посередині.
                var region = a.union(b)
                for (piece, state) in [(before, oldState), (shape, newState)] where !piece.paragraphs.isEmpty {
                    if let whole = PPTXCompositor.sprite(of: piece, paragraphs: paragraphs(piece, state),
                                                         document: document, size: size) {
                        region = region.union(whole.bounds)
                    }
                }
                let pad = max(region.width, region.height) * 0.1 + 8
                pieces.append(.live(old: before, new: shape, same: same, region: region.insetBy(dx: -pad, dy: -pad)))
                continue
            }
            let newSprite = PPTXCompositor.sprite(of: shape, paragraphs: paragraphs(shape, newState),
                                                  document: document, size: size, unrotated: true)
            var mode = Mode.blend
            if same {
                var recolours = false
                if case .solid(let x) = before.fill, case .solid(let y) = shape.fill {
                    recolours = PPTXTransitionRenderer.colorDistance(x, y) > 0.002
                }
                mode = recolours ? .overlay : .newOnly
            }
            let oldSprite = mode == .newOnly ? nil
                : PPTXCompositor.sprite(of: before, paragraphs: paragraphs(before, oldState),
                                        document: document, size: size, unrotated: true)
            pieces.append(.pair(old: oldSprite, new: newSprite, from: a, to: b,
                                turn: (before.rotation, shape.rotation), mode: mode))
        }
        self.pieces = pieces
    }

    /// Завантажити картинки у відеокарту заздалегідь.
    public func warmUp() {
        var images = [oldBackground, newBackground].compactMap { $0 }
        for piece in pieces {
            switch piece {
            case .fadeOut(let sprite), .fadeIn(let sprite): images.append(sprite.image)
            case .pair(let old, let new, _, _, _, _): images.append(contentsOf: [old?.image, new?.image].compactMap { $0 })
            case .live: break
            }
        }
        PPTXFrameAssembler.warmUp(images)
    }

    /// Кадр перетікання; `raw` — частка часу 0…1 (згладжування — тут, як у `morphFrame`).
    public func frame(progress raw: Double) -> CGImage? {
        if raw >= 1 { return PPTXRenderer.image(of: newSlide, in: document, size: size, state: newState) }
        if raw <= 0 { return PPTXRenderer.image(of: oldSlide, in: document, size: size, state: oldState) }
        return PPTXFrameAssembler.render(ops(progress: raw), size: size)
    }

    public func ops(progress raw: Double) -> [PPTXFrameOp] {
        let t = PPTXTransitionRenderer.eased(raw)
        let whole = CGRect(origin: .zero, size: size)
        var result: [PPTXFrameOp] = []
        if let oldBackground { result.append(PPTXFrameOp(image: oldBackground, bounds: whole)) }
        if let newBackground { result.append(PPTXFrameOp(image: newBackground, bounds: whole, alpha: t)) }
        func carry(_ sprite: PPTXCompositor.Sprite?, from source: CGRect, to target: CGRect, rotation: Double,
                   alpha: Double) {
            guard let sprite, alpha > 0.001 else { return }
            var move = CGAffineTransform(translationX: target.midX, y: target.midY)
            if rotation != 0 { move = move.rotated(by: rotation * .pi / 180) }
            move = move.scaledBy(x: source.width > 0.5 ? target.width / source.width : 1,
                                 y: source.height > 0.5 ? target.height / source.height : 1)
            move = move.translatedBy(x: -source.midX, y: -source.midY)
            result.append(PPTXFrameOp(image: sprite.image, bounds: sprite.bounds, transform: move, alpha: alpha))
        }
        // Пари, що малюються щокадру, ідуть підряд — одним шматком кадра на їхню спільну область. Окремий шматок
        // на весь слайд щокадру завантажувався у відеокарту: 24 таких шматки — 250 мс на кадр, а ціле перетікання — 33 мс.
        var run: [(region: CGRect, layers: [PPTXRenderer.Layer])] = []
        func flushRun() {
            guard let first = run.first else { return }
            let box = run.dropFirst().reduce(first.region) { $0.union($1.region) }
            let canvas = self.size, document = self.document
            let items = run
            if let op = PPTXCompositor.cpuPiece(region: box, size: canvas, draw: { context in
                for item in items {
                    for layer in item.layers {
                        PPTXRenderer.drawLayer(layer, document: document, context: context, size: canvas, overlays: [:])
                    }
                }
            }) { result.append(op) }
            run.removeAll()
        }
        for piece in pieces {
            if case .live(let old, let new, let same, let region) = piece {
                run.append((region: region, layers: PPTXTransitionRenderer.morphLayers(old, new, same: same, t: t)))
                continue
            }
            flushRun()
            switch piece {
            case .fadeOut(let sprite):
                result.append(PPTXFrameOp(image: sprite.image, bounds: sprite.bounds, alpha: 1 - t))
            case .fadeIn(let sprite):
                result.append(PPTXFrameOp(image: sprite.image, bounds: sprite.bounds, alpha: t))
            case .pair(let old, let new, let from, let to, let turn, let mode):
                let place = CGRect(x: from.minX + (to.minX - from.minX) * t, y: from.minY + (to.minY - from.minY) * t,
                                   width: from.width + (to.width - from.width) * t,
                                   height: from.height + (to.height - from.height) * t)
                let rotation = PPTXTransitionRenderer.lerpAngle(turn.0, turn.1, t)
                switch mode {
                case .newOnly:
                    carry(new, from: to, to: place, rotation: rotation, alpha: 1)
                case .overlay:
                    carry(new, from: to, to: place, rotation: rotation, alpha: 1)
                    carry(old, from: from, to: place, rotation: rotation, alpha: 1 - t)
                case .blend:
                    carry(old, from: from, to: place, rotation: rotation, alpha: 1 - t)
                    carry(new, from: to, to: place, rotation: rotation, alpha: t)
                }
            case .live:
                break
            }
        }
        flushRun()
        return result
    }
}
