import Foundation
import CoreGraphics
import CoreText
import AppKit

/// Малювання слайда презентації в картинку.
///
/// Картинкою, а не своїм видом на екрані, — навмисно: готовий кадр іде тією
/// ж дорогою, що відео і фото, і тому одразу опиняється скрізь, де потрібен:
/// у вікні слайда, у передпоказі і в трансляції. Жодного нового вікна, жодного
/// нового шару.
///
/// Усе, що прийшло з файла, лежить у частках полотна, тому малювати можна в
/// будь-якому розмірі: мініатюру в список і повний кадр у зал рахує один і той
/// самий код.
public enum PPTXRenderer {

    /// Одна фігура з її станом анімації — що і як малювати.
    public struct Layer {
        public var shape: PPTXDocument.Shape
        public var state: PPTXShapeState
        public init(shape: PPTXDocument.Shape, state: PPTXShapeState = PPTXShapeState()) {
            self.shape = shape
            self.state = state
        }
    }

    /// Слайд у картинку. `state` — стан анімації (`PPTXTimeline.state`); без нього слайд малюється весь, як у
    /// мініатюрі. `overlays` — кадри роликів за номером фігури: вони лягають замість афіші.
    public static func image(of slide: PPTXDocument.Slide,
                             in document: PPTXDocument,
                             size: CGSize,
                             state: PPTXPlaybackState? = nil,
                             overlays: [Int: CGImage] = [:]) -> CGImage? {
        var layers: [Layer] = []
        let hidden = Set(slide.timeline.media.filter(\.hiddenInShow).map(\.shapeID))
        for shape in slide.shapes {
            var own = PPTXShapeState()
            if let state, !shape.isDecoration {
                own = combined(state: state, for: shape)
                // Значок звуку, схований під час показу (`display="0"`), малюється лише в мініатюрі.
                if hidden.contains(shape.id) { own.visible = false }
            }
            layers.append(Layer(shape: shape, state: own))
        }
        return compose(backgrounds: [(slide.background, 1)], layers: layers,
                       document: document, size: size, overlays: overlays)
    }

    /// Стан фігури з урахуванням груп, у яких вона стоїть.
    static func combined(state: PPTXPlaybackState, for shape: PPTXDocument.Shape) -> PPTXShapeState {
        var result = state.shapes[shape.id] ?? PPTXShapeState()
        for group in shape.ancestry {
            guard let outer = state.shapes[group] else { continue }
            result.visible = result.visible && outer.visible
            result.opacity *= outer.opacity
            result.dx += outer.dx
            result.dy += outer.dy
            result.scaleX *= outer.scaleX
            result.scaleY *= outer.scaleY
            result.rotation += outer.rotation
            if result.reveal == nil { result.reveal = outer.reveal }
        }
        return result
    }

    /// Складає кадр: фони (кілька — при перетіканні), потім шари по черзі.
    public static func compose(backgrounds: [(fill: PPTXDocument.Fill, alpha: Double)],
                               layers: [Layer],
                               document: PPTXDocument,
                               size: CGSize,
                               overlays: [Int: CGImage] = [:]) -> CGImage? {
        guard let context = canvas(size) else { return nil }
        drawBackgrounds(backgrounds, document: document, context: context, size: size)
        for layer in layers {
            drawLayer(layer, document: document, context: context, size: size, overlays: overlays)
        }
        return context.makeImage()
    }

    /// Прозоре полотно слайда: верх угорі (Y вниз), простір пристрою, як у кадру залу. `origin` — який кут слайда
    /// лягає в лівий верхній кут полотна (для картинки однієї фігури, а не всього слайда).
    static func canvas(_ size: CGSize, origin: CGPoint = .zero) -> CGContext? {
        let width = Int(size.width.rounded()), height = Int(size.height.rounded())
        guard width > 0, height > 0 else { return nil }
        let info = CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedFirst.rawValue
            | CGBitmapInfo.byteOrder32Little.rawValue)
        guard let context = CGContext(data: nil, width: width, height: height,
                                      bitsPerComponent: 8, bytesPerRow: width * 4,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: info.rawValue) else { return nil }
        // Слайд малюється згори вниз, як його читає людина, а CoreGraphics
        // рахує знизу вгору. Перевертаємо один раз тут, а не в кожному
        // місці: інакше текст неминуче опиниться догори ногами.
        context.translateBy(x: 0, y: size.height)
        context.scaleBy(x: 1, y: -1)
        if origin != .zero { context.translateBy(x: -origin.x, y: -origin.y) }
        return context
    }

    /// Готова картинка на полотні з Y вниз — не догори ногами.
    static func drawUpright(_ image: CGImage, in rect: CGRect, context: CGContext) {
        context.saveGState()
        context.translateBy(x: rect.minX, y: rect.maxY)
        context.scaleBy(x: 1, y: -1)
        context.draw(image, in: CGRect(origin: .zero, size: rect.size))
        context.restoreGState()
    }

    /// Фони слайда (кілька — при перетіканні) на полотно, без фігур. Білий за умовчанням: у PowerPoint порожній
    /// слайд білий, і чорний прямокутник замість нього читався б як поломка.
    static func drawBackgrounds(_ backgrounds: [(fill: PPTXDocument.Fill, alpha: Double)],
                                document: PPTXDocument, context: CGContext, size: CGSize) {
        context.setFillColor(CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1))
        context.fill(CGRect(origin: .zero, size: size))
        for background in backgrounds {
            context.saveGState()
            context.setAlpha(CGFloat(max(0, min(1, background.alpha))))
            draw(fill: background.fill, in: CGRect(origin: .zero, size: size),
                 document: document, context: context, size: size)
            context.restoreGState()
        }
    }

    static func drawLayer(_ layer: Layer, document: PPTXDocument, context: CGContext,
                          size: CGSize, overlays: [Int: CGImage]) {
        let shape = layer.shape
        let state = layer.state
        guard state.visible, state.opacity > 0.001, state.scaleX > 0.0001, state.scaleY > 0.0001 else { return }

        let rect = CGRect(x: shape.frame.minX * size.width,
                          y: shape.frame.minY * size.height,
                          width: shape.frame.width * size.width,
                          height: shape.frame.height * size.height)
        context.saveGState()

        // Рух, масштаб і поворот анімації — навколо центру фігури.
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
        // Прозорість усієї фігури разом: лише коли в ній і заливка, і текст (інакше шари просвічували б один крізь
        // одного). Решті досить прозорості на малюванні — прозорий шар на весь кадр на кожну фігуру коштує
        // десятки мілісекунд, а morph малює їх сотнями.
        let hasBody: Bool = {
            if case .none = shape.fill { return shape.strokeColor != nil && shape.strokeWidth > 0 }
            return true
        }()
        let needsLayer = state.opacity < 0.999 && hasBody && !shape.paragraphs.isEmpty
        let grouped = state.opacity < 0.999
        if grouped {
            context.setAlpha(CGFloat(state.opacity))
        }
        if needsLayer {
            let margin = max(rect.width, rect.height) * 0.1 + 8
            context.beginTransparencyLayer(in: rect.insetBy(dx: -margin, dy: -margin), auxiliaryInfo: nil)
        }

        context.saveGState()
        if shape.rotation != 0 || shape.flipH || shape.flipV {
            context.translateBy(x: rect.midX, y: rect.midY)
            if shape.rotation != 0 { context.rotate(by: shape.rotation * .pi / 180) }
            if shape.flipH || shape.flipV {
                context.scaleBy(x: shape.flipH ? -1 : 1, y: shape.flipV ? -1 : 1)
            }
            context.translateBy(x: -rect.midX, y: -rect.midY)
        }
        draw(shape: shape, in: rect, document: document, context: context, size: size,
             overlay: shape.isVideo ? overlays[shape.id] : nil)
        draw(paragraphs: shape.paragraphs, in: rect, context: context, size: size,
             anchor: shape.anchor, fontScale: shape.fontScale, autofit: shape.autofit,
             shadow: shape.textShadow, states: state.paragraphs, insets: shape.insets,
             slidePoints: document.canvasSize.height / 12700)
        context.restoreGState()

        if needsLayer { context.endTransparencyLayer() }
        context.restoreGState()
    }

    /// Фігура: заливка своєю формою і обведення поверх неї.
    ///
    /// Форма важлива: кружечком у презентаціях обводять слово в рядку, і залитий
    /// прямокутник на його місці закриває собою те, заради чого його й малювали.
    private static func draw(shape: PPTXDocument.Shape, in rect: CGRect,
                             document: PPTXDocument, context: CGContext, size: CGSize,
                             overlay: CGImage? = nil) {
        let path: CGPath
        switch shape.outline {
        case .ellipse:
            path = CGPath(ellipseIn: rect, transform: nil)
        case .roundedRectangle:
            let radius = min(rect.width, rect.height) * 0.12
            path = CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil)
        case .line:
            let line = CGMutablePath()
            line.move(to: CGPoint(x: rect.minX, y: rect.minY))
            line.addLine(to: CGPoint(x: rect.maxX, y: rect.maxY))
            path = line
        case .polygon:
            // Свій многокутник: вершини в частках рамки. Незамкнена ломана лише обводиться (лінія ряду діаграми).
            let polygon = CGMutablePath()
            for (index, point) in shape.points.enumerated() {
                let place = CGPoint(x: rect.minX + point.x * rect.width, y: rect.minY + point.y * rect.height)
                if index == 0 { polygon.move(to: place) } else { polygon.addLine(to: place) }
            }
            if shape.closed { polygon.closeSubpath() }
            // Дірки — окремі замкнені контури в тому самому шляху (заливаються парно-непарним правилом).
            for hole in shape.holes {
                for (index, point) in hole.enumerated() {
                    let place = CGPoint(x: rect.minX + point.x * rect.width, y: rect.minY + point.y * rect.height)
                    if index == 0 { polygon.move(to: place) } else { polygon.addLine(to: place) }
                }
                polygon.closeSubpath()
            }
            path = polygon
        case .rectangle:
            path = CGPath(rect: rect, transform: nil)
        }

        // Тінь під фігурою чи картинкою. Зсув — у базовому просторі полотна
        // (у CoreGraphics вісь Y іде вгору), тому «вниз» слайда — це мінус.
        context.saveGState()
        if let shadow = shape.shadow {
            context.setShadow(offset: CGSize(width: shadow.offset.width * size.height,
                                             height: -shadow.offset.height * size.height),
                              blur: shadow.blur * size.height, color: shadow.color)
        }
        if shape.model != nil, let model3D = PPTXModel3DRenderer.image(of: shape, document: document, rect: rect) {
            // 3D-модель: рахуємо з GLB під камеру слайда; без файла малюється знімок (нижче, як картинка).
            drawUpright(model3D, in: rect, context: context)
        } else if let overlay {
            // Кадр ролика замість афіші — розтягнутий на рамку фігури.
            context.saveGState()
            context.translateBy(x: 0, y: rect.midY * 2)
            context.scaleBy(x: 1, y: -1)
            context.draw(overlay, in: rect)
            context.restoreGState()
        } else if case .picture(let part) = shape.fill {
            draw(picture: part, crop: shape.crop, in: rect, document: document, context: context)
        } else if case .texture(let part, let tileScale, let duotone) = shape.fill {
            // Картинка з дуотоном (фон розмітки «Титульний слайд») — раніше фігура з такою
            // заливкою взагалі не малювалася: гілки для текстури тут не було.
            context.saveGState()
            context.addPath(path)
            context.clip(using: shape.holes.isEmpty ? .winding : .evenOdd)
            draw(texture: part, tileScale: tileScale, duotone: duotone, in: rect, document: document, context: context)
            context.restoreGState()
        } else if case .solid(let color) = shape.fill {
            context.saveGState()
            context.addPath(path)
            context.setFillColor(color)
            context.fillPath(using: shape.holes.isEmpty ? .winding : .evenOdd)
            context.restoreGState()
        } else if case .gradient(let gradient) = shape.fill {
            context.saveGState()
            context.addPath(path)
            context.clip(using: shape.holes.isEmpty ? .winding : .evenOdd)
            draw(gradient: gradient, in: rect, context: context)
            context.restoreGState()
        }
        context.restoreGState()

        if shape.isVideo, overlay == nil {
            var hasPoster = false
            if case .picture(let part) = shape.fill, document.image(part: part) != nil { hasPoster = true }
            if !hasPoster { drawVideoPlate(in: rect, context: context) }
        }

        if let stroke = shape.strokeColor, shape.strokeWidth > 0 {
            context.saveGState()
            context.addPath(path)
            context.setStrokeColor(stroke)
            context.setLineWidth(max(1, shape.strokeWidth * size.height))
            if shape.outline == .polygon { context.setLineJoin(.round); context.setLineCap(.round) }
            context.strokePath()
            context.restoreGState()
        }
    }

    /// Ролик без афіші: темна плашка й знак «грати» посередині.
    private static func drawVideoPlate(in rect: CGRect, context: CGContext) {
        context.saveGState()
        context.setFillColor(CGColor(srgbRed: 0.106, green: 0.106, blue: 0.106, alpha: 1))
        context.fill(rect)
        let size = min(rect.width, rect.height) * 0.28
        let cx = rect.midX, cy = rect.midY
        context.move(to: CGPoint(x: cx - size * 0.35, y: cy - size * 0.5))
        context.addLine(to: CGPoint(x: cx - size * 0.35, y: cy + size * 0.5))
        context.addLine(to: CGPoint(x: cx + size * 0.55, y: cy))
        context.closePath()
        context.setFillColor(CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1))
        context.fillPath()
        context.restoreGState()
    }

    // MARK: - Заливка

    private static func draw(fill: PPTXDocument.Fill, in rect: CGRect,
                             document: PPTXDocument, context: CGContext, size: CGSize) {
        switch fill {
        case .none:
            break
        case .solid(let color):
            context.setFillColor(color)
            context.fill(rect)
        case .picture(let part):
            draw(picture: part, crop: PPTXDocument.Crop(left: 0, top: 0, right: 0, bottom: 0),
                 in: rect, document: document, context: context)
        case .texture(let part, let tileScale, let duotone):
            draw(texture: part, tileScale: tileScale, duotone: duotone,
                 in: rect, document: document, context: context)
        case .gradient(let gradient):
            context.saveGState()
            context.clip(to: rect)
            draw(gradient: gradient, in: rect, context: context)
            context.restoreGState()
        }
    }

    /// Перехід кольору в рамці. Обрізку формою фігури ставить той, хто кличе.
    ///
    /// Зупинки рахуються від осердя (чи від початку прямого переходу) до
    /// краю: у темі «Твердий переплет» прозоре біле стоїть на 83 %, а
    /// кремове — на 100 %, тобто по самому краю слайда.
    private static func draw(gradient: PPTXDocument.Gradient, in rect: CGRect, context: CGContext) {
        let colors = gradient.stops.map(\.color) as CFArray
        let places = gradient.stops.map { CGFloat($0.position) }
        guard let space = CGColorSpace(name: CGColorSpace.sRGB),
              let shade = CGGradient(colorsSpace: space, colors: colors, locations: places) else { return }
        let both: CGGradientDrawingOptions = [.drawsBeforeStartLocation, .drawsAfterEndLocation]
        func absolute(_ focus: CGRect) -> CGRect {
            CGRect(x: rect.minX + focus.minX * rect.width, y: rect.minY + focus.minY * rect.height,
                   width: focus.width * rect.width, height: focus.height * rect.height)
        }
        switch gradient.kind {
        case .linear(let angle):
            let radians = angle * .pi / 180
            let direction = CGPoint(x: cos(radians), y: sin(radians))
            let half = (abs(direction.x) * rect.width + abs(direction.y) * rect.height) / 2
            context.drawLinearGradient(shade,
                                       start: CGPoint(x: rect.midX - direction.x * half, y: rect.midY - direction.y * half),
                                       end: CGPoint(x: rect.midX + direction.x * half, y: rect.midY + direction.y * half),
                                       options: both)
        case .radial(let focus):
            let core = absolute(focus)
            let center = CGPoint(x: core.midX, y: core.midY)
            let reach = [CGPoint(x: rect.minX, y: rect.minY), CGPoint(x: rect.maxX, y: rect.minY),
                         CGPoint(x: rect.minX, y: rect.maxY), CGPoint(x: rect.maxX, y: rect.maxY)]
                .map { hypot($0.x - center.x, $0.y - center.y) }.max() ?? 0
            context.drawRadialGradient(shade, startCenter: center, startRadius: 0,
                                       endCenter: center, endRadius: reach, options: both)
        case .rectangular(let focus):
            // Рамка картини: чотири трапеції від осердя до країв, у кожній
            // свій прямий перехід. Згладжування на цей час вимикаємо: інакше
            // по діагоналях, де трапеції сходяться, напівпрозорі краї
            // накладалися б і давали видимі промені з кутів.
            let core = absolute(focus)
            context.setShouldAntialias(false)
            let sides: [(points: [CGPoint], from: CGPoint, to: CGPoint)] = [
                ([CGPoint(x: rect.minX, y: rect.minY), CGPoint(x: rect.maxX, y: rect.minY),
                  CGPoint(x: core.maxX, y: core.minY), CGPoint(x: core.minX, y: core.minY)],
                 CGPoint(x: rect.midX, y: core.minY), CGPoint(x: rect.midX, y: rect.minY)),
                ([CGPoint(x: rect.minX, y: rect.maxY), CGPoint(x: rect.maxX, y: rect.maxY),
                  CGPoint(x: core.maxX, y: core.maxY), CGPoint(x: core.minX, y: core.maxY)],
                 CGPoint(x: rect.midX, y: core.maxY), CGPoint(x: rect.midX, y: rect.maxY)),
                ([CGPoint(x: rect.minX, y: rect.minY), CGPoint(x: rect.minX, y: rect.maxY),
                  CGPoint(x: core.minX, y: core.maxY), CGPoint(x: core.minX, y: core.minY)],
                 CGPoint(x: core.minX, y: rect.midY), CGPoint(x: rect.minX, y: rect.midY)),
                ([CGPoint(x: rect.maxX, y: rect.minY), CGPoint(x: rect.maxX, y: rect.maxY),
                  CGPoint(x: core.maxX, y: core.maxY), CGPoint(x: core.maxX, y: core.minY)],
                 CGPoint(x: core.maxX, y: rect.midY), CGPoint(x: rect.maxX, y: rect.midY)),
            ]
            for side in sides {
                context.saveGState()
                context.beginPath()
                context.addLines(between: side.points)
                context.closePath()
                context.clip()
                context.drawLinearGradient(shade, start: side.from, end: side.to, options: both)
                context.restoreGState()
            }
            if core.width > 0, core.height > 0, let first = gradient.stops.first {
                context.setFillColor(first.color)
                context.fill(core)
            }
        }
    }

    /// Текстура фону теми: з дуотоном у колір фону, замощена чи розтягнута.
    ///
    /// Дуотон — через CoreImage (`CIFalseColor`): яскравість пікселя → колір
    /// між темним і світлим. Розмір плитки PowerPoint рахує від розміру
    /// картинки в дюймах (72 dpi) помножено на масштаб плитки; слайд —
    /// 10 дюймів завширшки, тож текстура 1440 точок при 60 % — це 12 дюймів,
    /// трохи ширша за слайд.
    private static func draw(texture part: String, tileScale: Double?, duotone: PPTXDocument.Duotone?,
                             in rect: CGRect, document: PPTXDocument, context: CGContext) {
        let image: CGImage
        if let duotone {
            guard let toned = document.tonedImage(part: part, duotone: duotone) else { return }
            image = toned
        } else {
            guard let plain = document.image(part: part) else { return }
            image = plain
        }
        context.saveGState()
        context.clip(to: rect)
        // Полотно перевернуте (початок згори); картинку кладемо як є, без
        // дзеркала — вона текстура, і низ від верху в ній не відрізнити.
        if let tileScale {
            let slideInches = 10.0
            let tileWidth = Double(image.width) / 72 * tileScale / slideInches * rect.width
            let tileHeight = tileWidth * Double(image.height) / Double(image.width)
            var y = rect.minY
            while y < rect.maxY {
                var x = rect.minX
                while x < rect.maxX {
                    context.draw(image, in: CGRect(x: x, y: y, width: tileWidth, height: tileHeight))
                    x += tileWidth
                }
                y += tileHeight
            }
        } else {
            context.draw(image, in: rect)
        }
        context.restoreGState()
    }

    private static let duotoneContext = CIContext(options: nil)

    /// Картинка в рамку, з обрізкою, якщо її задано.
    ///
    /// Обрізка — не прикраса: нею в презентаціях беруть шматок фотографії, і
    /// без неї на слайд потрапляє вся картинка цілком, а потрібен був куток.
    private static func draw(picture part: String, crop: PPTXDocument.Crop,
                             in rect: CGRect, document: PPTXDocument, context: CGContext) {
        guard var image = document.image(part: part) else { return }
        if !crop.isEmpty {
            let width = Double(image.width), height = Double(image.height)
            let box = CGRect(x: width * crop.left, y: height * crop.top,
                             width: width * (1 - crop.left - crop.right),
                             height: height * (1 - crop.top - crop.bottom))
            if box.width > 1, box.height > 1, let cut = image.cropping(to: box) { image = cut }
        }
        // Розтягуємо в рамку, як PowerPoint: рамка — це те, що людина бачила,
        // коли ставила картинку, і саме такою вона хоче її на стіні.
        // Раніше картинка вписувалася цілком, і з боків лишалися білі поля з
        // чорною обвідкою — власник: «частини інформації немає, елементи
        // спотворені».
        let place = rect
        context.saveGState()
        // Кадр малюємо в неперевернутих координатах: `CGContext.draw` кладе
        // картинку знизу вгору, а ми перевернули полотно.
        context.translateBy(x: 0, y: place.midY * 2)
        context.scaleBy(x: 1, y: -1)
        context.draw(image, in: place)
        context.restoreGState()
    }

    // MARK: - Текст

    private static func draw(paragraphs: [PPTXDocument.Paragraph], in rect: CGRect,
                             context: CGContext, size: CGSize,
                             anchor: String, fontScale: Double, autofit: String = "none",
                             shadow: PPTXDocument.Shadow? = nil,
                             states: [Int: PPTXShapeState.ParagraphState] = [:],
                             insets: [Double]? = nil,
                             slidePoints: Double = 540) {
        guard !paragraphs.isEmpty else { return }
        let text = attributed(paragraphs, canvasHeight: size.height, scale: fontScale, states: states,
                              slidePoints: slidePoints)
        guard text.length > 0 else { return }

        // Внутрішні поля напису в PowerPoint за умовчанням 0,1 і 0,05 дюйма;
        // у частках полотна це приблизно один відсоток — так текст не липне до
        // краю рамки, як і в самому PowerPoint.
        // Свої поля (клітинка таблиці, блок SmartArt, підпис діаграми) — `[ліве, верхнє, праве, нижнє]` у частках полотна.
        let padded: CGRect
        if let insets, insets.count == 4 {
            let left = insets[0] * size.width, top = insets[1] * size.height
            let right = insets[2] * size.width, bottom = insets[3] * size.height
            padded = CGRect(x: rect.minX + left, y: rect.minY + top,
                            width: rect.width - left - right, height: rect.height - top - bottom)
        } else {
            padded = rect.insetBy(dx: size.width * 0.006, dy: size.height * 0.006)
        }
        guard padded.width > 1, padded.height > 1 else { return }

        // Текст у рамку не вміщається — стискаємо лише тоді, коли так робить
        // сам PowerPoint (`normAutofit`), і починаємо з його числа. При
        // `noAutofit` і `spAutoFit` PowerPoint не стискає: текст виходить за
        // рамку, і слайд саме такий люди й бачили. Доти ми стискали завжди,
        // і текст виходив дрібнішим, а рядки переносилися інакше.
        let shrinks = autofit == "normal"
        var scale = fontScale
        var line = CTFramesetterCreateWithAttributedString(text)
        var needed = CTFramesetterSuggestFrameSizeWithConstraints(
            line, CFRange(location: 0, length: 0), nil,
            CGSize(width: padded.width, height: .greatestFiniteMagnitude), nil)
        var shrunk = text
        var guard_ = 0
        while shrinks, needed.height > padded.height, scale > 0.3, guard_ < 12 {
            scale -= 0.08
            guard_ += 1
            shrunk = attributed(paragraphs, canvasHeight: size.height, scale: scale, states: states,
                                slidePoints: slidePoints)
            line = CTFramesetterCreateWithAttributedString(shrunk)
            needed = CTFramesetterSuggestFrameSizeWithConstraints(
                line, CFRange(location: 0, length: 0), nil,
                CGSize(width: padded.width, height: .greatestFiniteMagnitude), nil)
        }

        // Куди притиснуто текст. У PowerPoint за умовчанням — верх; притискати все
        // до середини означало б рухати заголовки вниз на кожному слайді.
        let visible = shrinks ? min(needed.height, padded.height) : needed.height
        let top: Double
        switch anchor {
        case "center": top = padded.midY - visible / 2
        case "bottom": top = padded.maxY - visible
        default:       top = padded.minY
        }
        let box = CGRect(x: padded.minX, y: top, width: padded.width, height: visible)

        context.saveGState()
        if let shadow {
            context.setShadow(offset: CGSize(width: shadow.offset.width * size.height,
                                             height: -shadow.offset.height * size.height),
                              blur: shadow.blur * size.height, color: shadow.color)
        }
        // Рядки CoreText ідуть знизу вгору — на перевернутому полотні це
        // означає ще один переворот, інакше абзаци стануть задом наперед.
        context.translateBy(x: 0, y: box.midY * 2)
        context.scaleBy(x: 1, y: -1)
        let path = CGPath(rect: box, transform: nil)
        let frame = CTFramesetterCreateFrame(line, CFRange(location: 0, length: 0), path, nil)
        CTFrameDraw(frame, context)
        context.restoreGState()
    }

    private static func attributed(_ paragraphs: [PPTXDocument.Paragraph],
                                   canvasHeight: Double,
                                   scale: Double = 1,
                                   states: [Int: PPTXShapeState.ParagraphState] = [:],
                                   slidePoints: Double = 540) -> NSAttributedString {
        // Кегль записано в справжніх пунктах (1 пт = 12 700 EMU), тож переводимо
        // через висоту слайда в пунктах: 7,5 дюйма — 540 пт, 11,25 дюйма — 810 пт.
        // Раніше тут була стала 540, і на високих слайдах текст виходив у 1,5 раза більшим.
        let pointsPerCanvas = canvasHeight / slidePoints
        let result = NSMutableAttributedString()
        for (index, paragraph) in paragraphs.enumerated() {
            if index > 0 { result.append(NSAttributedString(string: "\n")) }
            // Абзац, якого ще не показав ефект, лишається на місці, але прозорий — як у PowerPoint.
            let paragraphState = states[index]
            let factor = paragraphState.map { $0.visible ? $0.opacity : 0 } ?? 1
            func tint(_ color: CGColor) -> CGColor { factor >= 0.999 ? color : color.copy(alpha: color.alpha * CGFloat(factor)) ?? color }
            let style = NSMutableParagraphStyle()
            switch paragraph.alignment {
            case "center":  style.alignment = .center
            case "right":   style.alignment = .right
            case "justify": style.alignment = .justified
            default:        style.alignment = .left
            }
            style.lineBreakMode = .byWordWrapping
            // Висота рядка, як у PowerPoint: одинарний інтервал — 1,2 кегля, помножений на інтервал абзацу.
            // Метрики шрифту не беремо: у Anton вони дають 1,5 кегля, і багаторядкові заголовки наповзали б
            // одне на одне. Кегль — найбільший у абзаці (рядок висотою з більшою літерою).
            let tallest = paragraph.runs.map(\.size).max() ?? 18
            let lineHeight = tallest * pointsPerCanvas * scale * 1.2 * paragraph.lineSpacing
            style.minimumLineHeight = lineHeight
            style.maximumLineHeight = lineHeight
            // Відступи з `marL`/`indent`; коли їх нема — за рівнем списку.
            var head = paragraph.marginLeft * pointsPerCanvas
            var first = (paragraph.marginLeft + paragraph.firstIndent) * pointsPerCanvas
            if paragraph.marginLeft == 0, paragraph.firstIndent == 0 {
                head = paragraph.indent * canvasHeight
                first = head
                // Маркер без відступів: висячий на чверть дюйма, як у PowerPoint.
                if paragraph.bullet != nil { head += 18 * pointsPerCanvas }
            }
            style.headIndent = head
            style.firstLineHeadIndent = first
            // Табуляція в PowerPoint — дюйм (`defTabSz` 914400 EMU); CoreText за
            // умовчанням ставить її куди дрібніше, і адреса, яку автор відсунув
            // табуляціями до правого краю, у нас стояла посеред рядка.
            style.tabStops = []
            style.defaultTabInterval = 72 * pointsPerCanvas

            if let bullet = paragraph.bullet, let lead = paragraph.runs.first(where: { !$0.text.isEmpty }) {
                // Маркер: кегль і колір тексту (чи свої), шрифт свій — Wingdings
                // «ü» це галочка, і малювати її треба саме нею, а не системним
                // шрифтом у 12 пунктів, як виходило доти (крапка замість галочки).
                let points = lead.size * pointsPerCanvas * scale * (paragraph.bulletSize ?? 1)
                let mark = bulletText(bullet, font: paragraph.bulletFont)
                let font = font(named: mark.font ?? lead.fontName, size: max(4, points), traits: [])
                // Після маркера — табуляція до лівого відступу тексту.
                style.tabStops = [NSTextTab(textAlignment: .left, location: head, options: [:])]
                // Великий маркер буває ширший за свій відступ (стрілка кеглем
                // 54 при відступі 45 пунктів). Табуляція тоді стрибає аж до
                // наступної зупинки, і текст від'їжджає на пів слайда; у
                // PowerPoint він стає одразу за маркером.
                let width = NSAttributedString(string: mark.text, attributes: [.font: font]).size().width
                let gap = width >= head - first ? "" : "\t"
                result.append(NSAttributedString(string: mark.text + gap,
                                                 attributes: [.font: font,
                                                              .foregroundColor: tint(paragraph.bulletColor ?? lead.color),
                                                              .paragraphStyle: style]))
            }
            for run in paragraph.runs {
                let points = run.size * pointsPerCanvas * scale
                var traits: CTFontSymbolicTraits = []
                if run.isBold { traits.insert(.traitBold) }
                if run.isItalic { traits.insert(.traitItalic) }
                let font = font(named: run.fontName, size: max(4, points), traits: traits)
                var attributes: [NSAttributedString.Key: Any] = [
                    .font: font,
                    .foregroundColor: tint(run.color),
                    .paragraphStyle: style,
                ]
                if run.isUnderlined { attributes[.underlineStyle] = 1 }
                result.append(NSAttributedString(string: run.text, attributes: attributes))
            }
        }
        return result
    }

    /// Знак маркера для малювання. Символьні шрифти (Wingdings, Symbol,
    /// Webdings) у системі бувають не ті чи не ті кодові точки, тож найчастіші
    /// знаки переводимо в Unicode і малюємо шрифтом тексту.
    private static func bulletText(_ char: String, font: String?) -> (text: String, font: String?) {
        let face = (font ?? "").lowercased()
        guard face.hasPrefix("wingdings") || face == "symbol" || face.hasPrefix("webdings") else {
            return (char, font)
        }
        let wingdings: [String: String] = [
            "ü": "✓", "þ": "☑", "ý": "✗", "l": "●", "n": "■", "u": "◆", "w": "◆", "q": "❑",
            "v": "❖", "Ø": "➢", "§": "▪", "ð": "☞", "J": "☺", "o": "○", "p": "□", "r": "❍",
            "s": "▲", "t": "▼", "à": "→", "è": "⇒", "ä": "★", "«": "◉", "¨": "▫", "·": "•",
            "-": "–", "•": "•", "Ú": "✧", "¤": "✦",
        ]
        if face == "symbol" {
            return ([ "·": "•", "-": "–", "¾": "—", "Ø": "➢", "Þ": "✓" ][char] ?? "•", nil)
        }
        return (wingdings[char] ?? "•", nil)
    }

    private static func font(named name: String?, size: Double, traits: CTFontSymbolicTraits) -> CTFont {
        // Шрифт береться з системи (зокрема вбудований у файл презентації, див. EmbeddedFonts). Якщо його немає —
        // системний того самого накреслення: він може бути ширшим, тож рядки переноситимуться інакше.
        let base: CTFont
        if let name, !name.isEmpty {
            base = CTFontCreateWithName(name as CFString, size, nil)
        } else {
            base = CTFontCreateUIFontForLanguage(.system, size, nil)
                ?? CTFontCreateWithName("Helvetica" as CFString, size, nil)
        }
        guard !traits.isEmpty else { return base }
        return CTFontCreateCopyWithSymbolicTraits(base, size, nil, traits, traits) ?? base
    }
}
