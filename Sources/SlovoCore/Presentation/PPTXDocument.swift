import Foundation
import CoreGraphics
import CoreImage
import CoreText
import ImageIO

/// Розбір презентації PowerPoint (`.pptx`) — свій, без чужих бібліотек.
///
/// Формат відкритий: ECMA-376 OOXML. Файл — це архів ZIP, усередині XML на
/// кожен слайд, на кожну розмітку і на зразок, плюс тека `ppt/media` з
/// картинками. Ми читаємо рівно те, з чого складається вигляд слайда на екрані:
/// розмір полотна, фон, картинки і написи з їхнім місцем, кеглем і кольором.
///
/// Чого тут немає — і це сказано чесно: переходу кольору у фоні слайда й
/// в обведенні (у заливці фігур він є), таблиць, діаграм, тіні й об'єму, анімації всередині слайда. Для проповіді з
/// текстом на картинці цього не потрібно; якщо знадобиться — доберемо по одному,
/// а не будемо обіцяти «повну сумісність», якої не буває.
///
/// Одиниця довжини в OOXML — EMU: 914 400 на дюйм, 12 700 на пункт. Усе, що
/// приходить із файла, переводиться в частки полотна, і далі слайд малюється в
/// будь-якому розмірі: і в передпоказ, і на проектор, і в трансляцію.
public final class PPTXDocument {

    public struct Failure: Error, CustomStringConvertible {
        public let description: String
        init(_ text: String) { description = text }
    }

    /// Один слайд: фон і те, що на ньому стоїть.
    public struct Slide {
        public var background: Fill
        public var shapes: [Shape]
        /// Як слайд змінює попередній (`<p:transition>`).
        public var transition: PPTXTransition = .cut
        /// Анімація об'єктів у слайді (`<p:timing>`).
        public var timeline: PPTXTimeline = .empty
        /// Схований слайд (`<p:sld show="0">`): PowerPoint у показі його минає, а відкрити можна лише вибравши.
        public var hidden = false
    }

    /// Як показувати слайди — «Показ слайдів → Настроїти показ» у PowerPoint (`ppt/presProps.xml`, `p:showPr`).
    public struct ShowSettings {
        /// «Безперервний цикл до натискання Esc» (`loop="1"`) чи показ у кіоску: після останнього — знову перший.
        public var loop = false
        /// «Час показу слайдів»: `useTimings="0"` — «вручну», час слайдів не діє.
        public var useTimings = true
        /// Показ у кіоску (`p:kiosk`): слайди йдуть самі по колу.
        public var kiosk = false
        public init() {}
    }

    /// Вставлений звук чи ролик: де лежать байти й як грати.
    public struct Media {
        public enum Kind { case video, audio }
        public var kind: Kind
        /// Ім'я частини архіву з даними (`ppt/media/media1.mp4`); `nil` — зовнішнє посилання.
        public var part: String?
        /// Зовнішній файл чи адреса (`TargetMode="External"`), якщо даних у файлі немає.
        public var link: String?
        /// Обрізка в секундах (`p14:trim`).
        public var trimStart = 0.0
        public var trimEnd: Double?
        public var fadeIn = 0.0
        public var fadeOut = 0.0
    }

    /// Дуотон текстури: темні пікселі → перший колір, світлі → другий.
    public struct Duotone {
        public var dark: CGColor
        public var light: CGColor
    }

    public enum Fill {
        case none
        case solid(CGColor)
        /// Текстура зі стилю фону теми (`bgFillStyleLst`): замощена (`tile`
        /// з масштабом у частках) або розтягнута, часто з дуотоном у колір
        /// фону. Так зроблено фон у темах «Твердий переплет», «Пергамент».
        case texture(part: String, tileScale: Double?, duotone: Duotone?)
        /// Ім'я частини архіву з картинкою — її дістає сам документ.
        case picture(String)
        /// Перехід кольору (`gradFill`). Ним у темах роблять «пергамент»:
        /// прямокутник зразка на весь слайд, прозорий посередині й кремовий
        /// по краях. Без нього слайд лишався рівним сірим аркушем — власник:
        /// «сторінка має вигляд пергаменту, а в програмі просто білий лист».
        case gradient(Gradient)
    }

    public struct Gradient {
        public enum Kind {
            /// Прямий перехід; кут у градусах за стрілкою годинника від «вправо».
            case linear(angle: Double)
            /// Від прямокутника-осердя (у частках фігури) до її країв —
            /// `path="rect"`; рамка картини.
            case rectangular(focus: CGRect)
            /// Колами від осердя — `path="circle"`.
            case radial(focus: CGRect)
        }
        /// Місце зупинки (0…1, від осердя чи початку) і її колір із прозорістю.
        public var stops: [(position: Double, color: CGColor)]
        public var kind: Kind
    }

    /// Форма фігури. У презентаціях проповідей трапляються рівно ці:
    /// прямокутник, заокруглений прямокутник, овал і лінія.
    public enum Outline: String {
        case rectangle, roundedRectangle, ellipse, line
        /// Своя форма з `Shape.points`: стрілки SmartArt, частки круга діаграми, ламані ліній і ліній сітки.
        case polygon
    }

    /// Тінь — `<a:outerShdw>`: зсув і розмиття в частках висоти полотна,
    /// колір із прозорістю. Буває у фігури й картинки (своя або зі стилю
    /// теми через `effectRef`) і в тексту (своя в `rPr` або успадкована зі
    /// стилів заповнювача в розмітці чи зразку). Власник: «відсутні ефекти
    /// (немає тіней)».
    public struct Shadow {
        public var offset: CGSize
        public var blur: Double
        public var color: CGColor
    }

    /// Обрізка картинки частками її власного розміру — `<a:srcRect>`.
    /// У презентаціях так вставляють шматок фотографії, і без обрізки на слайд
    /// потрапляє вся картинка цілком, а потрібен був куток.
    public struct Crop {
        public var left, top, right, bottom: Double
        public var isEmpty: Bool { left == 0 && top == 0 && right == 0 && bottom == 0 }
    }

    public struct Shape {
        /// Місце і розмір у частках полотна, 0…1.
        public var frame: CGRect
        public var fill: Fill
        /// Обведення: колір і товщина в частках висоти полотна. Ним у презентаціях
        /// обводять слово в тексті — без нього кружечок перетворювався на залитий
        /// прямокутник поверх рядка.
        public var strokeColor: CGColor?
        public var strokeWidth: Double
        public var outline: Outline
        public var paragraphs: [Paragraph]
        /// Поворот у градусах — у написів на фотографіях він трапляється.
        public var rotation: Double
        /// Віддзеркалення по горизонталі і по вертикалі.
        public var flipH: Bool
        public var flipV: Bool
        /// Обрізка картинки.
        public var crop: Crop
        /// Куди притиснуто текст: `top`, `center`, `bottom`. У PowerPoint за
        /// умовчанням верх — притискати все до середини означало б рухати
        /// заголовки вниз на кожному слайді.
        public var anchor: String
        /// У скільки PowerPoint сам стиснув текст (`normAutofit fontScale`).
        /// Він уже порахував це при верстці — рахувати заново означає розійтися
        /// з тим, що людина бачила, коли робила слайд.
        public var fontScale: Double
        /// `normal` — PowerPoint стискає текст під рамку (`normAutofit`);
        /// `shape` — росте рамка (`spAutoFit`); `none` — текст виходить за
        /// рамку як є (`noAutofit` або нічого не сказано). Стискати самим
        /// можна лише в першому випадку: у решті PowerPoint не стискає.
        public var autofit: String = "none"
        /// Тінь самої фігури або картинки.
        public var shadow: Shadow?
        /// Тінь тексту в ній.
        public var textShadow: Shadow?
        /// Вставлений ролик (`videoFile`, `quickTimeFile`): без кадра-афіші малюємо темну плашку
        /// зі знаком «грати», як PowerPoint.
        public var isVideo: Bool = false
        /// Номер фігури (`cNvPr id`) — на нього посилається анімація.
        public var id: Int = 0
        public var name: String = ""
        /// Номери груп, у яких фігура стоїть (від зовнішньої до внутрішньої): ефект на групу діє й на неї.
        public var ancestry: [Int] = []
        /// Прикраса зі зразка чи розмітки: її номери з номерами слайда не пов'язані.
        public var isDecoration = false
        /// Вставлений звук чи ролик.
        public var media: Media?
        /// Поля тексту в частках ширини (ліве, праве) і висоти (верхнє, нижнє) полотна: `[ліве, верхнє, праве, нижнє]`.
        /// `nil` — звичайні поля напису. Клітинки таблиць і блоки SmartArt мають свої.
        public var insets: [Double]?
        /// Вершини `outline == .polygon` у частках рамки фігури (0…1).
        public var points: [CGPoint] = []
        /// Замкнена ли ломана: частка круга — так, лінія ряду діаграми — ні (вона лише обводиться).
        public var closed = true
        /// Інші замкнені контури того самого `custGeom` — дірки (рамка з вікном, як у розмітці «Титульний слайд»).
        /// Заливаються за правилом парно-непарного, як у PowerPoint: там, де контур вкладено, фон просвічує.
        public var holes: [[CGPoint]] = []
        /// Тривимірна модель (`am3d:model3d`): малюється з GLB, а не знімком. `nil` — звичайна фігура.
        public var model: Model3D?
    }

    public struct Paragraph {
        public var runs: [Run]
        /// `left`, `center`, `right`, `justify`.
        public var alignment: String
        /// Відступ рівня списку, в частках ширини полотна.
        public var indent: Double
        /// Маркер списку, якщо він є.
        public var bullet: String?
        /// Лівий відступ тексту (`marL`) і відступ першого рядка від нього
        /// (`indent`, у маркованому списку від'ємний) — у пунктах слайда.
        public var marginLeft: Double = 0
        public var firstIndent: Double = 0
        /// Шрифт маркера (`buFont`; `nil` — шрифт тексту), його колір і
        /// кегль у частках кеглю тексту (`buSzPct`).
        public var bulletFont: String? = nil
        public var bulletColor: CGColor? = nil
        public var bulletSize: Double? = nil
        /// Міжрядковий інтервал абзацу (`lnSpc/spcPct`), частка: 1,0 — одинарний, 1,1 — 110 %.
        public var lineSpacing: Double = 1
    }

    public struct Run {
        public var text: String
        /// Кегль у пунктах при полотні в його власний розмір.
        public var size: Double
        public var isBold: Bool
        public var isItalic: Bool
        public var isUnderlined: Bool
        public var color: CGColor
        public var fontName: String?
    }

    // MARK: - Стан

    let archive: ZipArchive.Reader
    /// Розмір полотна в EMU — за ним усе переводиться в частки.
    public let canvasSize: CGSize
    /// Слайди в тому порядку, в якому вони йдуть у презентації.
    public private(set) var slides: [Slide] = []
    /// Імена частин зі слайдами — потрібні для повідомлень і перевірки.
    public private(set) var slideParts: [String] = []
    /// Правила показу з файла: цикл і чи діє час слайдів.
    public private(set) var show = ShowSettings()

    public var count: Int { slides.count }

    // MARK: - Відкриття

    public init(fileAt url: URL) throws {
        do {
            archive = try ZipArchive.open(url)
        } catch {
            throw Failure(OurWords.t("не открылся архив презентации: %s", "\(error)"))
        }
        guard archive.contains("ppt/presentation.xml") else {
            throw Failure(OurWords.t("это не презентация PowerPoint — внутри нет ppt/presentation.xml"))
        }

        guard let presentationXML = try? archive.text("ppt/presentation.xml"),
              let presentation = try? XMLDocument(xmlString: presentationXML, options: Self.xmlOptions) else {
            throw Failure(OurWords.t("не разобрать ppt/presentation.xml"))
        }

        // Розмір полотна. За умовчанням 4:3 — так робить і сам PowerPoint,
        // коли розмір не записано.
        var width = 9_144_000.0, height = 6_858_000.0
        if let size = try? presentation.nodes(forXPath: "//*[local-name()='sldSz']").first as? XMLElement {
            width = Double(size.attribute(forName: "cx")?.stringValue ?? "") ?? width
            height = Double(size.attribute(forName: "cy")?.stringValue ?? "") ?? height
        }
        canvasSize = CGSize(width: width, height: height)

        let relations = Self.relations(of: "ppt/presentation.xml", in: archive)
        var parts: [String] = []
        for node in (try? presentation.nodes(forXPath: "//*[local-name()='sldId']")) ?? [] {
            guard let element = node as? XMLElement,
                  let id = element.attribute(forLocalName: "id", uri: Self.relationshipNamespace)?.stringValue
                    ?? element.attributes?.first(where: { $0.name?.hasSuffix("id") == true
                                                          && $0.name != "id" })?.stringValue,
                  let target = relations[id] else { continue }
            parts.append(Self.resolve(target, from: "ppt/presentation.xml"))
        }
        // Порядку немає — беремо всі слайди за іменами: краще показати в порядку
        // імен, ніж не показати зовсім.
        if parts.isEmpty {
            parts = archive.names
                .filter { $0.hasPrefix("ppt/slides/slide") && $0.hasSuffix(".xml") }
                .sorted { Self.slideNumber($0) < Self.slideNumber($1) }
        }
        slideParts = parts
        guard !parts.isEmpty else { throw Failure(OurWords.t("в презентации нет ни одного слайда")) }

        // Шрифти, вбудовані в саму презентацію, — до розбору слайдів: рендер має бачити їх одразу, як у PowerPoint.
        EmbeddedFonts.register(in: archive)

        theme = Self.readTheme(archive)
        themeFonts = Self.readThemeFonts(archive)
        presentationDocument = presentation
        defaultTextStyle = (try? presentation.nodes(forXPath: "//*[local-name()='defaultTextStyle']"))?.first as? XMLElement
        themeEffects = Self.readThemeEffects(archive, theme: theme)
        (themePart, themeBackgroundStyles, themeRelations) = Self.readThemeBackgrounds(archive)
        slides = parts.map { read(slide: $0) }
        show = Self.readShowSettings(archive, presentationRelations: relations)
    }

    /// Наступний слайд показу після `index`: схований (`show="0"`) минаємо, як PowerPoint; після останнього — перший,
    /// якщо `loop`. `nil` — далі нічого.
    public func nextShown(after index: Int, loop: Bool) -> Int? {
        var candidate = index + 1
        for _ in 0..<slides.count {
            if candidate >= slides.count {
                guard loop else { return nil }
                candidate = 0
            }
            if !slides[candidate].hidden { return candidate == index && !loop ? nil : candidate }
            candidate += 1
        }
        return nil
    }

    /// Попередній показаний слайд перед `index` (схований минаємо); `nil` — це перший.
    public func previousShown(before index: Int) -> Int? {
        var candidate = index - 1
        while candidate >= 0 {
            if !slides[candidate].hidden { return candidate }
            candidate -= 1
        }
        return nil
    }

    /// `p:showPr` з `ppt/presProps.xml` (шлях — зі зв'язків презентації; немає — за умовчанням PowerPoint).
    static func readShowSettings(_ archive: ZipArchive.Reader, presentationRelations: [String: String]) -> ShowSettings {
        var result = ShowSettings()
        let named = archive.names.first { $0.lowercased() == "ppt/presprops.xml" }
        guard let part = named, let xml = try? archive.text(part),
              let document = try? XMLDocument(xmlString: xml, options: xmlOptions),
              let settings = (try? document.nodes(forXPath: "//*[local-name()='showPr']"))?.first as? XMLElement
        else { return result }
        result.loop = settings.attribute(forName: "loop")?.stringValue == "1"
        result.useTimings = settings.attribute(forName: "useTimings")?.stringValue != "0"
        result.kiosk = ((try? settings.nodes(forXPath: "./*[local-name()='kiosk']")) ?? []).isEmpty == false
        // У кіоску PowerPoint сам іде по колу і за часом слайдів, хоч би що стояло в галочках.
        if result.kiosk { result.loop = true; result.useTimings = true }
        return result
    }

    /// Кольори теми: `schemeClr` посилається на них за іменем.
    var theme: [String: CGColor] = [:]
    /// Шрифти теми: «+mj-lt» (заголовки) і «+mn-lt» (текст) — це не імена
    /// шрифтів, а посилання сюди.
    var themeFonts: (major: String?, minor: String?) = (nil, nil)
    /// Стилі тексту презентації за умовчанням (`defaultTextStyle`) — останнє,
    /// звідки напис бере кегль і колір, якщо ніхто ближчий їх не назвав.
    private var defaultTextStyle: XMLElement?
    /// Тримає документ живим: `defaultTextStyle` — вузол усередині нього.
    private var presentationDocument: XMLDocument?
    /// Стилі фону теми (`bgFillStyleLst`), частина теми і її зв'язки — щоб
    /// `<p:bgRef idx="1002">` дійшов до текстури.
    private var themeBackgroundStyles: [XMLElement] = []
    private var themePart = ""
    private var themeRelations: [String: String] = [:]
    /// Стилі ефектів теми — на них фігура посилається через `effectRef idx`
    /// (1…3; 0 — без ефекту).
    private var themeEffects: [Shadow?] = []

    /// Картинка частини архіву — її просить малювання. Розкодовану тримаємо: анімація малює слайд
    /// тридцять разів на секунду, і розкодовувати велику картинку щоразу — це секунди на кадр.
    /// Завеликі стискаємо до 2560 точок по довшому боку — на екрані 1080 вона більшою не потрібна.
    public func image(part: String) -> CGImage? {
        archiveLock.lock()
        defer { archiveLock.unlock() }
        if let cached = imageCache[part] { return cached.image }
        var decoded: CGImage?
        if let bytes = try? archive.part(part), let data = bytes as CFData?,
           let source = CGImageSourceCreateWithData(data, nil) {
            let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any]
            let longSide = max((properties?[kCGImagePropertyPixelWidth] as? Int) ?? 0,
                               (properties?[kCGImagePropertyPixelHeight] as? Int) ?? 0)
            if longSide > 2560 {
                let options: [CFString: Any] = [
                    kCGImageSourceCreateThumbnailFromImageAlways: true,
                    kCGImageSourceCreateThumbnailWithTransform: true,
                    kCGImageSourceThumbnailMaxPixelSize: 2560,
                ]
                decoded = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
            }
            if decoded == nil { decoded = CGImageSourceCreateImageAtIndex(source, 0, nil) }
        }
        imageCache[part] = CachedImage(image: decoded)
        return decoded
    }

    /// Картинки з дуотоном, уже перефарбовані: кожна фарба один раз. Раніше фон з розмітки (повноекранна картинка)
    /// перефарбовувався на кожному кадрі анімації й перетікання, і кадр ставав у кілька разів довшим.
    private var tonedImages: [String: CGImage] = [:]
    private let toneLock = NSLock()
    private static let toneContext = CIContext(options: nil)

    public func tonedImage(part: String, duotone: Duotone) -> CGImage? {
        func key(_ c: CGColor) -> String { (c.components ?? []).map { String(format: "%.4f", $0) }.joined(separator: ",") }
        let id = part + "|" + key(duotone.dark) + "|" + key(duotone.light)
        toneLock.lock()
        defer { toneLock.unlock() }
        if let cached = tonedImages[id] { return cached }
        guard let base = image(part: part) else { return nil }
        let filter = CIFilter(name: "CIFalseColor")
        filter?.setValue(CIImage(cgImage: base), forKey: kCIInputImageKey)
        filter?.setValue(CIColor(cgColor: duotone.dark), forKey: "inputColor0")
        filter?.setValue(CIColor(cgColor: duotone.light), forKey: "inputColor1")
        guard let output = filter?.outputImage,
              let toned = Self.toneContext.createCGImage(output, from: CGRect(x: 0, y: 0, width: base.width, height: base.height))
        else { return nil }
        tonedImages[id] = toned
        return toned
    }

    private struct CachedImage { let image: CGImage? }
    private var imageCache: [String: CachedImage] = [:]
    /// GLB-моделі, розібрані один раз; `nil` — файл пошкоджено або його немає.
    private var modelAssets: [String: Model3DAsset?] = [:]
    private let archiveLock = NSLock()

    // MARK: - Розбір одного слайда

    private func read(slide part: String) -> Slide {
        guard let xml = try? archive.text(part),
              let document = try? XMLDocument(xmlString: xml, options: Self.xmlOptions),
              let root = document.rootElement() else {
            return Slide(background: .none, shapes: [])
        }
        // Слайд може переназвати кольори (`overrideClrMapping`: bg1 — темний, tx1 — світлий, як у «Титульний
        // слайд»). Усе, що на ньому і в його розмітці, береться з цієї перевірки; після розбору звичайна тема.
        let savedTheme = theme
        defer { theme = savedTheme }
        if let overrides = Self.colourOverride(in: root) {
            var mapped = theme
            for (name, target) in overrides {
                mapped[name] = theme[target] ?? Self.defaultScheme(target)
            }
            theme = mapped
        }
        let relations = Self.relations(of: part, in: archive)

        // Розмітка і зразок: із них беруться і фон, і місце заповнювачів.
        let layoutPart = relations.values
            .first { $0.contains("slideLayout") }
            .map { Self.resolve($0, from: part) }
        let layout = layoutPart.flatMap { name -> (XMLElement, [String: String], String)? in
            guard let text = try? archive.text(name),
                  let doc = try? XMLDocument(xmlString: text, options: Self.xmlOptions),
                  let root = doc.rootElement() else { return nil }
            return (root, Self.relations(of: name, in: archive), name)
        }
        let masterPart = layout.flatMap { item in
            item.1.values.first { $0.contains("slideMaster") }.map { Self.resolve($0, from: item.2) }
        }
        let master = masterPart.flatMap { name -> (XMLElement, [String: String], String)? in
            guard let text = try? archive.text(name),
                  let doc = try? XMLDocument(xmlString: text, options: Self.xmlOptions),
                  let root = doc.rootElement() else { return nil }
            return (root, Self.relations(of: name, in: archive), name)
        }

        // Фон: свій у слайда, інакше розмітки, інакше зразка.
        let background = fill(in: root, relations: relations, from: part)
            ?? layout.flatMap { fill(in: $0.0, relations: $0.1, from: $0.2) }
            ?? master.flatMap { fill(in: $0.0, relations: $0.1, from: $0.2) }
            ?? .none

        var shapes: [Shape] = []
        // Прикраси зразка й розмітки — лінії, орнаменти, емблеми — стоять під
        // усім, що на слайді. Заповнювачі звідти не малюються: це лише місця
        // для тексту слайда. Слайд може вимкнути їх (`showMasterSp="0"`).
        let showsMaster = root.attribute(forName: "showMasterSp")?.stringValue != "0"
        if showsMaster {
            for source in [master, layout] {
                guard let source,
                      let tree = (try? source.0.nodes(inside: ".//*[local-name()='spTree']"))?.first as? XMLElement
                else { continue }
                collect(from: tree, into: &shapes, relations: source.1, part: source.2,
                        layout: nil, master: nil, transform: nil, decorationsOnly: true)
            }
        }
        if let tree = (try? root.nodes(inside: ".//*[local-name()='spTree']"))?.first as? XMLElement {
            collect(from: tree, into: &shapes, relations: relations, part: part,
                    layout: layout?.0, master: master?.0, transform: nil)
        }
        var slide = Slide(background: background, shapes: shapes)
        slide.transition = PPTXTransition.read(from: root)
        slide.timeline = PPTXTimeline.read(from: root)
        slide.hidden = root.attribute(forName: "show")?.stringValue == "0"
        return slide
    }

    /// Дані вставленого звуку чи ролика — з архіву.
    public func mediaData(part: String) -> Data? {
        archiveLock.lock()
        defer { archiveLock.unlock() }
        return (try? archive.part(part)) ?? nil
    }

    /// Номер і ім'я фігури: `p:nvSpPr/p:cNvPr`, `p:nvPicPr/p:cNvPr`, `p:nvGrpSpPr/p:cNvPr`.
    static func shapeID(of element: XMLElement) -> Int {
        Int(properties(of: element)?.attribute(forName: "id")?.stringValue ?? "") ?? 0
    }

    static func shapeName(of element: XMLElement) -> String {
        properties(of: element)?.attribute(forName: "name")?.stringValue ?? ""
    }

    static func properties(of element: XMLElement) -> XMLElement? {
        for child in element.elements where child.local.hasPrefix("nv") {
            if let found = child.child("cNvPr") { return found }
        }
        return nil
    }

    /// Перерахунок місця всередині групи.
    ///
    /// У групи своя система координат: `<a:chOff>` і `<a:chExt>` кажуть, у
    /// яких числах записано дітей, а `<a:off>` і `<a:ext>` — куди цю групу
    /// поставлено на слайді. Без перерахунку фігури з групи їдуть за край:
    /// їхні числа стосуються іншої сітки.
    struct GroupTransform {
        let childOrigin: CGPoint
        let childSize: CGSize
        let placedOrigin: CGPoint
        let placedSize: CGSize
        /// Поворот групи в радіанах, за годинниковою стрілкою (як у PowerPoint), разом із поворотами груп,
        /// у яких вона лежить. Група повертається як ціле навколо свого центру: лінія з `rot="-5400000"`
        /// стає вертикальною, а не лежить поперек слайда.
        var rotation: Double = 0

        func apply(_ box: CGRect) -> CGRect {
            let scaleX = childSize.width > 0 ? placedSize.width / childSize.width : 1
            let scaleY = childSize.height > 0 ? placedSize.height / childSize.height : 1
            let unrotated = CGRect(x: placedOrigin.x + (box.minX - childOrigin.x) * scaleX,
                                   y: placedOrigin.y + (box.minY - childOrigin.y) * scaleY,
                                   width: box.width * scaleX,
                                   height: box.height * scaleY)
            guard rotation != 0 else { return unrotated }
            // Y іде вниз, тож додатний кут повертає за годинниковою стрілкою на екрані.
            let pivot = CGPoint(x: placedOrigin.x + placedSize.width / 2, y: placedOrigin.y + placedSize.height / 2)
            let dx = unrotated.midX - pivot.x, dy = unrotated.midY - pivot.y
            let cosine = cos(rotation), sine = sin(rotation)
            let centre = CGPoint(x: pivot.x + dx * cosine - dy * sine, y: pivot.y + dx * sine + dy * cosine)
            return CGRect(x: centre.x - unrotated.width / 2, y: centre.y - unrotated.height / 2,
                          width: unrotated.width, height: unrotated.height)
        }
    }

    /// `decorationsOnly` — зі зразка чи розмітки: беремо лише те, що не є
    /// заповнювачем.
    private func collect(from tree: XMLElement, into shapes: inout [Shape],
                         relations: [String: String], part: String,
                         layout: XMLElement?, master: XMLElement?,
                         transform: GroupTransform?, decorationsOnly: Bool = false,
                         groups: [Int] = []) {
        for child in tree.children ?? [] {
            guard let element = child as? XMLElement, let name = element.name else { continue }
            let local = name.contains(":") ? String(name.split(separator: ":").last!) : name
            // Схована фігура (`<p:cNvPr hidden="1"/>`) у PowerPoint не показується.
            if Self.attribute(element, path: ".//*[local-name()='cNvPr']", name: "hidden") == "1" { continue }
            if decorationsOnly, local != "grpSp", Self.placeholder(of: element) != nil { continue }
            switch local {
            case "sp", "pic", "cxnSp":
                if var shape = read(shape: element, relations: relations, part: part,
                                    layout: layout, master: master) {
                    if let transform {
                        // Місце фігури вже переведено в частки полотна — повернемо
                        // його в EMU, перерахуємо і переведемо назад.
                        let emu = CGRect(x: shape.frame.minX * canvasSize.width,
                                         y: shape.frame.minY * canvasSize.height,
                                         width: shape.frame.width * canvasSize.width,
                                         height: shape.frame.height * canvasSize.height)
                        let moved = transform.apply(emu)
                        shape.frame = CGRect(x: moved.minX / canvasSize.width,
                                             y: moved.minY / canvasSize.height,
                                             width: moved.width / canvasSize.width,
                                             height: moved.height / canvasSize.height)
                        // Група повернута — повертається і фігура всередині (градуси, як у її власному `rot`).
                        shape.rotation += transform.rotation * 180 / .pi
                    }
                    shape.id = Self.shapeID(of: element)
                    shape.name = Self.shapeName(of: element)
                    shape.ancestry = groups
                    shape.isDecoration = decorationsOnly
                    shapes.append(shape)
                }
            case "grpSp":
                var inner = transform
                if let xfrm = (try? element.nodes(forXPath: "./*[local-name()='grpSpPr']/*[local-name()='xfrm']"))?
                    .first as? XMLElement,
                   let off = (try? xfrm.nodes(forXPath: "./*[local-name()='off']"))?.first as? XMLElement,
                   let ext = (try? xfrm.nodes(forXPath: "./*[local-name()='ext']"))?.first as? XMLElement,
                   let chOff = (try? xfrm.nodes(forXPath: "./*[local-name()='chOff']"))?.first as? XMLElement,
                   let chExt = (try? xfrm.nodes(forXPath: "./*[local-name()='chExt']"))?.first as? XMLElement {
                    func value(_ node: XMLElement, _ key: String) -> Double {
                        Double(node.attribute(forName: key)?.stringValue ?? "") ?? 0
                    }
                    var placed = CGRect(x: value(off, "x"), y: value(off, "y"),
                                        width: value(ext, "cx"), height: value(ext, "cy"))
                    if let transform { placed = transform.apply(placed) }
                    // Поворот самої групи (`grpSpPr/xfrm@rot`, у 60 000-х градуса) додається до поворотів батьківських.
                    let own = value(xfrm, "rot") / 60_000 * .pi / 180
                    inner = GroupTransform(
                        childOrigin: CGPoint(x: value(chOff, "x"), y: value(chOff, "y")),
                        childSize: CGSize(width: value(chExt, "cx"), height: value(chExt, "cy")),
                        placedOrigin: placed.origin,
                        placedSize: placed.size,
                        rotation: (transform?.rotation ?? 0) + own)
                }
                var inside = groups
                let groupID = Self.shapeID(of: element)
                if groupID != 0 { inside.append(groupID) }
                collect(from: element, into: &shapes, relations: relations, part: part,
                        layout: layout, master: master, transform: inner, decorationsOnly: decorationsOnly,
                        groups: inside)
            case "AlternateContent":
                // PowerPoint кладе в mc:AlternateContent усе, чого не знають старіші читачі: 3D-моделі, ролики й
                // звук з ефектами, morph, масштаб слайда. До кожного такого вибору є запасний варіант
                // (mc:Fallback) — зазвичай картинка-знімок, — без нього береться mc:Choice. Раніше такі слайди
                // виходили порожніми.
                func localName(_ node: XMLElement) -> String {
                    let full = node.name ?? ""
                    return full.contains(":") ? String(full.split(separator: ":").last!) : full
                }
                let options = (element.children ?? []).compactMap { $0 as? XMLElement }
                let before = shapes.count
                // 3D-модель PowerPoint: фігура з GLB, а не знімок. Без файла лишається знімок з mc:Fallback.
                if let choice = options.first(where: { localName($0) == "Choice" }),
                   let placed = model3DShape(in: choice, relations: relations, part: part, layout: layout,
                                             master: master, transform: transform, groups: groups,
                                             decorationsOnly: decorationsOnly) {
                    shapes.append(placed)
                    continue
                }
                for option in options where localName(option) == "Fallback" {
                    collect(from: option, into: &shapes, relations: relations, part: part,
                            layout: layout, master: master, transform: transform, decorationsOnly: decorationsOnly,
                            groups: groups)
                }
                if shapes.count == before {
                    for option in options where localName(option) == "Choice" {
                        collect(from: option, into: &shapes, relations: relations, part: part,
                                layout: layout, master: master, transform: transform, decorationsOnly: decorationsOnly,
                                groups: groups)
                        if shapes.count > before { break }
                    }
                }
            case "graphicFrame":
                // Таблиця (`a:tbl`), діаграма (`c:chart`), SmartArt (`dgm:relIds`) і вставлений об'єкт OLE:
                // розкладаємо на звичайні фігури — прямокутники, лінії, многокутники й текст, — далі їх малює
                // той самий код, що й решту слайда (див. PPTXGraphicFrames.swift).
                // Інше (вставлений об'єкт OLE) — запасна картинка всередині `graphicData`.
                let built = graphicFrame(element, relations: relations, part: part,
                                         transform: transform, groups: groups, decoration: decorationsOnly)
                if !built.isEmpty {
                    shapes.append(contentsOf: built)
                } else if let data = element.descendants(named: "graphicData").first {
                    collect(from: data, into: &shapes, relations: relations, part: part,
                            layout: layout, master: master, transform: transform, decorationsOnly: decorationsOnly,
                            groups: groups)
                }
            case "oleObj":
                // Запасна картинка вставленого об'єкта (`p:oleObj/p:pic`) — усередині graphicFrame.
                collect(from: element, into: &shapes, relations: relations, part: part,
                        layout: layout, master: master, transform: transform, decorationsOnly: decorationsOnly,
                        groups: groups)
            default:
                continue
            }
        }
    }

    /// Фігура-модель з `mc:Choice`: місце — з `p:graphicFrame`, запасний вигляд — знімок (`raster/blip`).
    /// `nil`, якщо модель не розпізнано: тоді лишається звичайний знімок з `mc:Fallback`.
    private func model3DShape(in choice: XMLElement, relations: [String: String], part: String,
                              layout: XMLElement?, master: XMLElement?, transform: GroupTransform?,
                              groups: [Int], decorationsOnly: Bool) -> Shape? {
        guard let frameElement = (try? choice.nodes(inside: ".//*[local-name()='graphicFrame']"))?.first as? XMLElement,
              let model = Self.model3D(in: frameElement, relations: relations, part: part),
              var shape = read(shape: frameElement, relations: relations, part: part, layout: layout, master: master)
        else { return nil }
        if let raster = (try? frameElement.nodes(inside: ".//*[local-name()='raster']//*[local-name()='blip']"))?
            .first as? XMLElement, let id = Self.embedID(of: raster), let target = relations[id] {
            shape.fill = .picture(Self.resolve(target, from: part))
        }
        shape.model = model
        if let transform {
            let emu = CGRect(x: shape.frame.minX * canvasSize.width, y: shape.frame.minY * canvasSize.height,
                             width: shape.frame.width * canvasSize.width, height: shape.frame.height * canvasSize.height)
            let moved = transform.apply(emu)
            shape.frame = CGRect(x: moved.minX / canvasSize.width, y: moved.minY / canvasSize.height,
                                 width: moved.width / canvasSize.width, height: moved.height / canvasSize.height)
            shape.rotation += transform.rotation * 180 / .pi
        }
        shape.id = Self.shapeID(of: frameElement)
        shape.name = Self.shapeName(of: frameElement)
        shape.ancestry = groups
        shape.isDecoration = decorationsOnly
        return shape
    }

    /// GLB-модель з архіву; розбирається один раз. `nil`, якщо файла немає або він пошкоджений.
    public func model3DAsset(part: String) -> Model3DAsset? {
        archiveLock.lock()
        defer { archiveLock.unlock() }
        if let cached = modelAssets[part] { return cached }
        let asset = ((try? archive.part(part)) ?? nil).flatMap { Model3DAsset.load($0) }
        modelAssets[part] = asset
        return asset
    }

    private func read(shape element: XMLElement,
                      relations: [String: String],
                      part: String,
                      layout: XMLElement?,
                      master: XMLElement?) -> Shape? {
        // Місце: своє, а в заповнювача — з розмітки або зразка.
        var box = Self.frame(in: element)
        if box == nil, let placeholder = Self.placeholder(of: element) {
            box = Self.placeholderFrame(placeholder, in: layout) ?? Self.placeholderFrame(placeholder, in: master)
        }
        guard let box else { return nil }

        let rect = CGRect(x: box.minX / canvasSize.width, y: box.minY / canvasSize.height,
                          width: box.width / canvasSize.width, height: box.height / canvasSize.height)
        guard rect.width > 0, rect.height > 0 else { return nil }

        // Властивості фігури. Заливку і обведення беремо ЛИШЕ звідси і лише
        // прямими дітьми: колір обведення лежить усередині `<a:ln>`, і пошук «десь
        // усередині» фарбував ним усю фігуру — кружечок навколо слова перетворювався на
        // залитий прямокутник поверх рядка.
        let properties = (try? element.nodes(forXPath: "./*[local-name()='spPr']"))?
            .first as? XMLElement

        var shapeFill = Fill.none
        if let blip = (try? element.nodes(inside: ".//*[local-name()='blipFill']/*[local-name()='blip']"))?
            .first as? XMLElement,
           let id = Self.embedID(of: blip), let target = relations[id] {
            shapeFill = blipFill(blip, path: Self.resolve(target, from: part))
        } else if let properties, Self.hasDirect(properties, name: "noFill") {
            shapeFill = .none
        } else if let properties, let solid = Self.directColor(in: properties, theme: theme) {
            shapeFill = .solid(solid)
        } else if let properties, let gradient = Self.gradient(in: properties, theme: theme) {
            shapeFill = .gradient(gradient)
        }

        var strokeColor: CGColor?
        var strokeWidth = 0.0
        if let line = (try? properties?.nodes(forXPath: "./*[local-name()='ln']"))?
            .flatMap({ $0.first as? XMLElement }), !Self.hasDirect(line, name: "noFill") {
            strokeColor = Self.directColor(in: line, theme: theme)
            // Товщина в EMU; нуль означає «тонка лінія», а не «немає лінії».
            let emu = Double(line.attribute(forName: "w")?.stringValue ?? "") ?? 9525
            strokeWidth = emu / canvasSize.height
            if strokeColor == nil { strokeWidth = 0 }
        }

        let shape: Outline
        switch Self.attribute(element, path: "./*[local-name()='spPr']/*[local-name()='prstGeom']",
                              name: "prst") ?? "rect" {
        case "ellipse", "circle":       shape = .ellipse
        case "roundRect":               shape = .roundedRectangle
        case "line", "straightConnector1": shape = .line
        default:                        shape = .rectangle
        }

        let xfrm = (try? element.nodes(inside: ".//*[local-name()='xfrm']"))?.first as? XMLElement
        let rotation = Double(xfrm?.attribute(forName: "rot")?.stringValue ?? "0").map { $0 / 60_000 } ?? 0
        let flipH = xfrm?.attribute(forName: "flipH")?.stringValue == "1"
        let flipV = xfrm?.attribute(forName: "flipV")?.stringValue == "1"

        var crop = Crop(left: 0, top: 0, right: 0, bottom: 0)
        if let source = (try? element.nodes(inside: ".//*[local-name()='srcRect']"))?
            .first as? XMLElement {
            func part(_ name: String) -> Double {
                (Double(source.attribute(forName: name)?.stringValue ?? "") ?? 0) / 100_000
            }
            crop = Crop(left: part("l"), top: part("t"), right: part("r"), bottom: part("b"))
        }

        let body = (try? element.nodes(inside: ".//*[local-name()='bodyPr']"))?.first as? XMLElement
        // Куди притиснуто текст, заповнювач успадковує: у слайді `bodyPr`
        // здебільшого порожній, а «посередині» сказано в розмітці чи зразку.
        // Без цього заголовок сідав на верх рамки, вище, ніж у PowerPoint.
        var anchorValue = body?.attribute(forName: "anchor")?.stringValue
        if anchorValue == nil, let wanted = Self.placeholder(of: element) {
            for root in [layout, master] {
                guard let root, let twin = Self.placeholderElement(wanted, in: root) else { continue }
                if let found = Self.attribute(twin, path: ".//*[local-name()='bodyPr']", name: "anchor") {
                    anchorValue = found
                    break
                }
            }
        }
        let anchor: String
        switch anchorValue {
        case "ctr": anchor = "center"
        case "b":   anchor = "bottom"
        default:    anchor = "top"
        }
        // PowerPoint уже порахував, у скільки стиснути текст, щоб він уліз, —
        // беремо його число, а не своє: людина бачила саме такий слайд.
        let autofit = (try? body?.nodes(forXPath: "./*[local-name()='normAutofit']"))?
            .flatMap { $0.first as? XMLElement }
        let scale = Double(autofit?.attribute(forName: "fontScale")?.stringValue ?? "")
            .map { $0 / 100_000 } ?? 1
        let autofitMode: String
        if autofit != nil { autofitMode = "normal" }
        else if let body, Self.has(body, child: "spAutoFit") { autofitMode = "shape" }
        else { autofitMode = "none" }

        // Тінь фігури: своя в `spPr/effectLst`, інакше зі стилю теми.
        var shadow: Shadow?
        if let properties, let own = (try? properties.nodes(forXPath: "./*[local-name()='effectLst']"))?.first as? XMLElement {
            shadow = Self.shadow(in: own, theme: theme)
        } else if let index = Self.attribute(element, path: "./*[local-name()='style']/*[local-name()='effectRef']", name: "idx")
                    .flatMap(Int.init), index >= 1, themeEffects.indices.contains(index - 1) {
            shadow = themeEffects[index - 1]
        }

        let embedsVideo = ((try? element.nodes(inside: ".//*[local-name()='videoFile' or local-name()='quickTimeFile']")) ?? []).isEmpty == false
        var result = Shape(frame: rect, fill: shapeFill,
                     strokeColor: strokeColor, strokeWidth: strokeWidth,
                     outline: shape,
                     paragraphs: paragraphs(in: element, layout: layout, master: master),
                     rotation: rotation,
                     flipH: flipH, flipV: flipV,
                     crop: crop, anchor: anchor,
                     fontScale: max(0.1, min(1, scale)),
                     autofit: autofitMode,
                     shadow: shadow,
                     textShadow: textShadow(of: element, layout: layout, master: master))
        result.isVideo = embedsVideo
        result.media = Self.media(in: element, relations: relations, part: part)
        // Власний контур (`custGeom`): трапеції, стрілки, шеврони в експортах Google Slides і Canva. Без нього такі
        // фігури ставали прямокутниками.
        if let custom = Self.customPoints(in: element) {
            result.outline = .polygon
            result.points = custom.points
            result.closed = custom.closed
            result.holes = custom.holes
        }
        // Поля тексту з `bodyPr` (lIns, tIns, rIns, bIns), а коли їх нема на слайді — з розмітки чи зразка, далі
        // за умовчанням PowerPoint: 0,1 дюйма збоку, 0,05 дюйма зверху й знизу. Раніше всім текстовим фігурам
        // ставилося 0,6 % полотна зверху й знизу, і текст сидів нижче, ніж у PowerPoint.
        func inset(_ name: String, _ fallback: Double) -> Double {
            if let value = body?.attribute(forName: name)?.stringValue, let number = Double(value) { return number }
            if let wanted = Self.placeholder(of: element) {
                for root in [layout, master] {
                    guard let root, let twin = Self.placeholderElement(wanted, in: root),
                          let found = Self.attribute(twin, path: ".//*[local-name()='bodyPr']", name: name),
                          let number = Double(found) else { continue }
                    return number
                }
            }
            return fallback
        }
        result.insets = [inset("lIns", 91440) / canvasSize.width, inset("tIns", 45720) / canvasSize.height,
                         inset("rIns", 91440) / canvasSize.width, inset("bIns", 45720) / canvasSize.height]
        return result
    }

    /// Вершини першого контуру (`custGeom/pathLst/path`) у частках рамки, і чи замкнений він. Криві Безьє
    /// розбиваємо на відрізки, дуги пропускаємо: для малювання цього досить. Наступні контури — дірки.
    static func customPoints(in element: XMLElement) -> (points: [CGPoint], closed: Bool, holes: [[CGPoint]])? {
        guard let path = (try? element.nodes(forXPath: ".//*[local-name()='custGeom']//*[local-name()='path']"))?
            .first as? XMLElement else { return nil }
        let width = Double(path.attribute(forName: "w")?.stringValue ?? "") ?? 0
        let height = Double(path.attribute(forName: "h")?.stringValue ?? "") ?? 0
        guard width > 0, height > 0 else { return nil }
        let commands = (path.children ?? []).compactMap { $0 as? XMLElement }
        func points(of command: XMLElement) -> [CGPoint] {
            (command.children ?? []).compactMap { node -> CGPoint? in
                guard let pt = node as? XMLElement, pt.local == "pt",
                      let x = Double(pt.attribute(forName: "x")?.stringValue ?? ""),
                      let y = Double(pt.attribute(forName: "y")?.stringValue ?? "") else { return nil }
                return CGPoint(x: x / width, y: y / height)
            }
        }
        var outline: [CGPoint] = []
        var closed = false
        // Готові контури: перший — сама фігура, решта — дірки.
        var contours: [(points: [CGPoint], closed: Bool)] = []
        for command in commands {
            switch command.local {
            case "moveTo":
                // Новий контур: попередній лишаємо, а не викидаємо, як раніше. Раніш вікно рамки з розмітки
                // «Титульний слайд» губилося, і замість фіолетового фону виходила суцільна біла заливка.
                if !outline.isEmpty { contours.append((outline, closed)) }
                outline = points(of: command)
                closed = false
            case "lnTo":
                outline += points(of: command)
            case "cubicBezTo", "quadBezTo":
                // Опорні точки: 3 для кубічної, 2 для квадратичної. Кінцева точка — останній елемент.
                let control = points(of: command)
                guard let start = outline.last, control.count >= 2 else { continue }
                let end = control[control.count - 1]
                let c1 = control[0]
                let c2 = control.count >= 3 ? control[1] : control[0]
                let steps = 8
                for step in 1...steps {
                    let t = Double(step) / Double(steps)
                    let u = 1 - t
                    let x: Double, y: Double
                    if control.count >= 3 {
                        x = u*u*u*start.x + 3*u*u*t*c1.x + 3*u*t*t*c2.x + t*t*t*end.x
                        y = u*u*u*start.y + 3*u*u*t*c1.y + 3*u*t*t*c2.y + t*t*t*end.y
                    } else {
                        x = u*u*start.x + 2*u*t*c1.x + t*t*end.x
                        y = u*u*start.y + 2*u*t*c1.y + t*t*end.y
                    }
                    outline.append(CGPoint(x: x, y: y))
                }
            case "close":
                closed = true
            default:
                // Дуги (`arcTo`) не малюємо: їх немає серед тих, що зустрічаються в експортах; фігуру лишаємо як є.
                continue
            }
        }
        if !outline.isEmpty { contours.append((outline, closed)) }
        let usable = contours.filter { $0.points.count > 1 }
        guard let first = usable.first else { return nil }
        return (first.points, first.closed, usable.dropFirst().map(\.points))
    }

    /// Звук чи ролик, вставлений у фігуру: `a:audioFile`/`a:videoFile` (посилання) і `p14:media` (дані в архіві).
    private static func media(in element: XMLElement, relations: [String: String], part: String) -> Media? {
        guard let nvPr = element.elements.first(where: { $0.local.hasPrefix("nv") })?.child("nvPr") else { return nil }
        var kind: Media.Kind?
        var linked: String?
        for child in nvPr.elements {
            switch child.local {
            case "videoFile", "quickTimeFile": kind = .video; linked = child.attrLocal("link")
            case "audioFile", "wavAudioFile": kind = .audio; linked = child.attrLocal("link") ?? child.attrLocal("embed")
            default: break
            }
        }
        guard let kind else { return nil }
        var result = Media(kind: kind, part: nil, link: nil)
        if let extra = nvPr.descendants(named: "media").first {
            if let embed = extra.attrLocal("embed"), let target = relations[embed] {
                result.part = resolve(target, from: part)
            }
            if let trim = extra.child("trim") {
                result.trimStart = (Double(trim.attr("st") ?? "") ?? 0) / 1000
                result.trimEnd = trim.attr("end").flatMap(Double.init).map { $0 / 1000 }
            }
            if let fade = extra.child("fade") {
                result.fadeIn = (Double(fade.attr("in") ?? "") ?? 0) / 1000
                result.fadeOut = (Double(fade.attr("out") ?? "") ?? 0) / 1000
            }
        }
        if result.part == nil, let linked, let target = relations[linked] {
            if target.contains("://") { result.link = target } else { result.part = resolve(target, from: part) }
        }
        return result
    }

    // MARK: - Тіні

    /// Тінь тексту фігури.
    ///
    /// Своя — у `rPr` будь-якого шматка або в `defRPr` абзацу чи `lstStyle`
    /// напису. Далі — успадкована: заповнювач розмітки з тим самим типом чи
    /// номером, заповнювач зразка, і нарешті загальні стилі тексту зразка
    /// (`titleStyle`, `bodyStyle`). Саме там у більшості шаблонів і лежить
    /// тінь заголовка.
    private func textShadow(of element: XMLElement, layout: XMLElement?, master: XMLElement?) -> Shadow? {
        if let body = (try? element.nodes(forXPath: "./*[local-name()='txBody']"))?.first as? XMLElement,
           let found = Self.firstShadow(under: body, theme: theme) {
            return found
        }
        guard let wanted = Self.placeholder(of: element) else { return nil }
        for root in [layout, master] {
            guard let root, let twin = Self.placeholderElement(wanted, in: root),
                  let body = (try? twin.nodes(forXPath: "./*[local-name()='txBody']"))?.first as? XMLElement
            else { continue }
            if let found = Self.firstShadow(under: body, theme: theme) { return found }
        }
        guard let master else { return nil }
        let styleName: String
        switch wanted.type {
        case "title", "ctrTitle": styleName = "titleStyle"
        case "body", "subTitle", "obj": styleName = "bodyStyle"
        default: styleName = "otherStyle"
        }
        if let styles = (try? master.nodes(inside: ".//*[local-name()='txStyles']/*[local-name()='\(styleName)']"))?
            .first as? XMLElement {
            return Self.firstShadow(under: styles, theme: theme)
        }
        return nil
    }

    /// Звідки абзаци фігури успадковують властивості рівнів (`lvlNpPr`):
    /// свій `lstStyle`, заповнювач-двійник у розмітці й зразку, стиль зразка.
    private static func levelStyles(of element: XMLElement, layout: XMLElement?, master: XMLElement?) -> [XMLElement] {
        var roots: [XMLElement] = []
        if let own = (try? element.nodes(forXPath: "./*[local-name()='txBody']/*[local-name()='lstStyle']"))?.first as? XMLElement {
            roots.append(own)
        }
        guard let wanted = placeholder(of: element) else { return roots }
        for root in [layout, master] {
            guard let root, let twin = placeholderElement(wanted, in: root),
                  let list = (try? twin.nodes(forXPath: "./*[local-name()='txBody']/*[local-name()='lstStyle']"))?.first as? XMLElement
            else { continue }
            roots.append(list)
        }
        if let master {
            let styleName: String
            switch wanted.type {
            case "title", "ctrTitle": styleName = "titleStyle"
            case "body", "subTitle", "obj": styleName = "bodyStyle"
            default: styleName = "otherStyle"
            }
            if let styles = (try? master.nodes(inside: ".//*[local-name()='txStyles']/*[local-name()='\(styleName)']"))?
                .first as? XMLElement {
                roots.append(styles)
            }
        }
        return roots
    }

    /// Номер автонумерації в тому вигляді, який просить `buAutoNum type`.
    private static func numbered(_ number: Int, type: String) -> String {
        let alpha = String(UnicodeScalar(96 + max(1, min(26, number)))!)
        let roman: String = {
            let table = [(1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"),
                         (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")]
            var left = max(1, number), text = ""
            for (value, mark) in table { while left >= value { text += mark; left -= value } }
            return text
        }()
        switch type {
        case "arabicParenR": return "\(number))"
        case "arabicParenBoth": return "(\(number))"
        case "arabicPlain": return "\(number)"
        case "alphaLcPeriod": return alpha + "."
        case "alphaUcPeriod": return alpha.uppercased() + "."
        case "alphaLcParenR": return alpha + ")"
        case "alphaUcParenR": return alpha.uppercased() + ")"
        case "romanLcPeriod": return roman + "."
        case "romanUcPeriod": return roman.uppercased() + "."
        default: return "\(number)."
        }
    }

    /// Чи є в елемента прямий нащадок із таким іменем (без простору імен).
    static func has(_ element: XMLElement, child name: String) -> Bool {
        ((try? element.nodes(forXPath: "./*[local-name()='\(name)']")) ?? []).isEmpty == false
    }

    private static func firstShadow(under root: XMLElement, theme: [String: CGColor]) -> Shadow? {
        guard let list = (try? root.nodes(inside: ".//*[local-name()='effectLst']"))?.first as? XMLElement
        else { return nil }
        return shadow(in: list, theme: theme)
    }

    /// Заповнювач розмітки або зразка з тим самим номером чи типом.
    private static func placeholderElement(_ wanted: (type: String, index: String),
                                           in root: XMLElement) -> XMLElement? {
        var byType: XMLElement?
        for node in (try? root.nodes(inside: ".//*[local-name()='sp']")) ?? [] {
            guard let shape = node as? XMLElement, let found = placeholder(of: shape) else { continue }
            if !wanted.index.isEmpty, found.index == wanted.index { return shape }
            if byType == nil, found.type == wanted.type { byType = shape }
        }
        return byType
    }

    /// `<a:effectLst>` → тінь, якщо в ньому є `<a:outerShdw>`.
    private static func shadow(in list: XMLElement, theme: [String: CGColor]) -> Shadow? {
        guard let outer = (try? list.nodes(forXPath: "./*[local-name()='outerShdw']"))?.first as? XMLElement
        else { return nil }
        func number(_ name: String, _ fallback: Double) -> Double {
            Double(outer.attribute(forName: name)?.stringValue ?? "") ?? fallback
        }
        // Відстань і розмиття — в EMU; кут — у 60 000-х градуса, за стрілкою
        // годинника від напрямку «вправо» (90° — униз).
        let distance = number("dist", 0), blur = number("blurRad", 0)
        let angle = number("dir", 5_400_000) / 60_000 * Double.pi / 180
        // Висота полотна в EMU: слайд PowerPoint — 6 858 000 EMU (7,5 дюйма).
        let unit = 6_858_000.0
        var color = CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 0.5)
        if let base = self.color(of: outer, theme: theme) {
            var alpha = 1.0
            if let node = (try? outer.nodes(inside: ".//*[local-name()='alpha']"))?.first as? XMLElement,
               let value = Double(node.attribute(forName: "val")?.stringValue ?? "") {
                alpha = value / 100_000
            }
            color = base.copy(alpha: alpha) ?? base
        }
        return Shadow(offset: CGSize(width: cos(angle) * distance / unit, height: sin(angle) * distance / unit),
                      blur: blur / unit, color: color)
    }

    private static func readThemeEffects(_ archive: ZipArchive.Reader, theme: [String: CGColor]) -> [Shadow?] {
        guard let part = archive.names.first(where: { $0.hasPrefix("ppt/theme/") && $0.hasSuffix(".xml") }),
              let xml = try? archive.text(part),
              let document = try? XMLDocument(xmlString: xml, options: xmlOptions),
              let root = document.rootElement(),
              let list = (try? root.nodes(inside: ".//*[local-name()='effectStyleLst']"))?.first as? XMLElement
        else { return [] }
        return ((try? list.nodes(forXPath: "./*[local-name()='effectStyle']")) ?? []).map { node in
            guard let style = node as? XMLElement,
                  let effects = (try? style.nodes(forXPath: "./*[local-name()='effectLst']"))?.first as? XMLElement
            else { return nil }
            return shadow(in: effects, theme: theme)
        }
    }

    /// Властивості тексту, що йдуть «знизу»: стиль таблиці (`tcTxStyle`) і посилання на шрифт блока SmartArt
    /// (`dsp:style/fontRef`). Власні властивості шматка сильніші, стилі презентації за умовчанням — слабші.
    struct TextBase {
        var color: CGColor?
        var bold = false
        var italic = false
    }

    func paragraphs(in element: XMLElement, layout: XMLElement? = nil, master: XMLElement? = nil,
                    base: TextBase = TextBase()) -> [Paragraph] {
        var result: [Paragraph] = []
        // Властивості рівнів списку, звідки абзац успадковує маркер і відступи:
        // свій `lstStyle`, той самий заповнювач у розмітці й зразку, стилі
        // зразка. Доти брався лише `pPr` самого абзацу, і маркери, задані
        // рівнем, пропадали.
        var inherited = Self.levelStyles(of: element, layout: layout, master: master)
        if let defaultTextStyle { inherited.append(defaultTextStyle) }
        var numbering: [Int: Int] = [:]
        for node in (try? element.nodes(inside: ".//*[local-name()='txBody']/*[local-name()='p']")) ?? [] {
            guard let paragraph = node as? XMLElement else { continue }
            let properties = (try? paragraph.nodes(forXPath: "./*[local-name()='pPr']"))?
                .first as? XMLElement
            let levelNumber = Int(properties?.attribute(forName: "lvl")?.stringValue ?? "0") ?? 0
            let level = Double(levelNumber)
            // Ланцюжок: свій pPr, далі lvlNpPr звідусіль, де він є.
            var chain: [XMLElement] = []
            if let properties { chain.append(properties) }
            for root in inherited {
                if let found = (try? root.nodes(forXPath: "./*[local-name()='lvl\(levelNumber + 1)pPr']"))?.first as? XMLElement {
                    chain.append(found)
                }
            }
            func attribute(_ name: String) -> Double? {
                for item in chain {
                    if let value = item.attribute(forName: name)?.stringValue, let number = Double(value) { return number }
                }
                return nil
            }
            // Вирівнювання — теж за ланцюжком: заголовок «посередині» сказано
            // в стилі зразка, а не в кожному абзаці.
            let alignment: String
            switch chain.lazy.compactMap({ $0.attribute(forName: "algn")?.stringValue }).first {
            case "ctr":  alignment = "center"
            case "r":    alignment = "right"
            case "just": alignment = "justify"
            default:     alignment = "left"
            }
            // Міжрядковий інтервал (`lnSpc/spcPct`, у тисячних відсотка) — теж за ланцюжком.
            let lineSpacing = chain.lazy.compactMap { item -> Double? in
                let percent = (try? item.nodes(forXPath: "./*[local-name()='lnSpc']/*[local-name()='spcPct']"))?
                    .first as? XMLElement
                return percent?.attribute(forName: "val")?.stringValue.flatMap(Double.init).map { $0 / 100_000 }
            }.first ?? 1
            // Властивості літер за умовчанням (`defRPr`) з того ж ланцюжка.
            // Доти кегль брався лише з самого шматка тексту, а коли його там
            // не було — ставало 18 пунктів. У презентаціях же кегль часто
            // названо один раз, у стилі напису (54 пункти), і весь текст
            // виходив утричі дрібнішим — власник: «сторінка має великий
            // шрифт, а на виході дрібні літери, які важко прочитати».
            let defaults = chain.compactMap {
                (try? $0.nodes(forXPath: "./*[local-name()='defRPr']"))?.first as? XMLElement
            }
            func inheritedText(_ name: String) -> String? {
                defaults.lazy.compactMap { $0.attribute(forName: name)?.stringValue }.first
            }
            // Маркер: перший у ланцюжку, хто щось про нього каже — `buNone`,
            // `buChar` чи `buAutoNum`; шрифт і колір маркера — так само.
            var bullet: String?
            var bulletFont: String?
            var bulletColor: CGColor?
            var bulletSize: Double?
            for item in chain {
                if Self.has(item, child: "buNone") { break }
                if let mark = (try? item.nodes(forXPath: "./*[local-name()='buChar']"))?.first as? XMLElement,
                   let char = mark.attribute(forName: "char")?.stringValue {
                    bullet = char
                    break
                }
                if let auto = (try? item.nodes(forXPath: "./*[local-name()='buAutoNum']"))?.first as? XMLElement {
                    let start = Int(auto.attribute(forName: "startAt")?.stringValue ?? "") ?? 1
                    let number = numbering[levelNumber] ?? start
                    numbering[levelNumber] = number + 1
                    bullet = Self.numbered(number, type: auto.attribute(forName: "type")?.stringValue ?? "arabicPeriod")
                    break
                }
            }
            if bullet != nil {
                for item in chain {
                    if bulletFont == nil, let font = (try? item.nodes(forXPath: "./*[local-name()='buFont']"))?.first as? XMLElement,
                       let face = font.attribute(forName: "typeface")?.stringValue {
                        bulletFont = face
                    }
                    if bulletFont == nil, Self.has(item, child: "buFontTx") { bulletFont = "" }
                    if bulletColor == nil, let colour = (try? item.nodes(forXPath: "./*[local-name()='buClr']"))?.first as? XMLElement {
                        bulletColor = Self.color(of: colour, theme: theme)
                    }
                    if bulletSize == nil, let size = (try? item.nodes(forXPath: "./*[local-name()='buSzPct']"))?.first as? XMLElement,
                       let value = Double(size.attribute(forName: "val")?.stringValue ?? "") {
                        bulletSize = value / 100_000
                    }
                }
                if bulletFont == "" { bulletFont = nil }
            }
            // Відступи в EMU → пункти (12700 EMU в пункті).
            let marginLeft = (attribute("marL") ?? 0) / 12700
            let firstIndent = (attribute("indent") ?? 0) / 12700

            var runs: [Run] = []
            // Діти абзацу по порядку: шматки тексту `r`, поля `fld` (номер слайда,
            // дата) і розриви рядка `br`. Доти бралися лише `r`: поле пропадало,
            // а текст після розриву приклеювався до попереднього рядка.
            for item in (try? paragraph.nodes(forXPath: "./*[local-name()='r' or local-name()='fld' or local-name()='br']")) ?? [] {
                guard let run = item as? XMLElement else { continue }
                let local = (run.name ?? "").split(separator: ":").last.map(String.init) ?? ""
                let text: String
                if local == "br" {
                    text = "\n"
                } else {
                    guard let node = (try? run.nodes(forXPath: "./*[local-name()='t']"))?
                        .first as? XMLElement else { continue }
                    text = Self.text(of: node)
                }
                let style = (try? run.nodes(forXPath: "./*[local-name()='rPr']"))?.first as? XMLElement
                func own(_ name: String) -> String? {
                    style?.attribute(forName: name)?.stringValue ?? inheritedText(name)
                }
                let size = Double(own("sz") ?? "") ?? 1800
                let color = style.flatMap { Self.solidColor(in: $0, theme: theme) }
                    ?? base.color
                    ?? defaults.lazy.compactMap { Self.directColor(in: $0, theme: self.theme) }.first
                    ?? CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1)
                let font = Self.fontName(in: style)
                    ?? defaults.lazy.compactMap { Self.fontName(in: $0) }.first
                runs.append(Run(text: text,
                                size: size / 100,
                                isBold: (style?.attribute(forName: "b")?.stringValue ?? (base.bold ? "1" : inheritedText("b"))) == "1",
                                isItalic: (style?.attribute(forName: "i")?.stringValue ?? (base.italic ? "1" : inheritedText("i"))) == "1",
                                isUnderlined: (own("u") ?? "none") != "none",
                                color: color,
                                fontName: resolved(font: font)))
            }
            // Порожній абзац — це порожній рядок між блоками тексту, і він
            // тримає вигляд слайда: викидати його не можна.
            var made = Paragraph(runs: runs, alignment: alignment,
                                 indent: level * 0.03, bullet: bullet)
            made.marginLeft = marginLeft
            made.firstIndent = firstIndent
            made.bulletFont = bulletFont
            made.bulletColor = bulletColor
            made.bulletSize = bulletSize
            made.lineSpacing = lineSpacing
            result.append(made)
        }
        // Абзаци в кінці без жодного слова нічого не тримають — вони лише
        // розтягують блок і збивають добір кегля.
        while let last = result.last, last.runs.isEmpty { result.removeLast() }
        return result
    }

    // MARK: - Дрібниці розбору

    static let relationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"

    /// Текст шматка рядка — із сирого XML, а не зі `stringValue`.
    ///
    /// `XMLDocument` віддає для `<a:t> </a:t>` порожній рядок: одиночний
    /// пробіл він вважає «незначущим» і викидає, і жодні
    /// `nodePreserveWhitespace` цього не міняють — перевірено. А в презентації
    /// пробіл між словами часто стоїть окремим шматком, бо в нього
    /// другое начертание. Из-за этого выходило «розсіялисяпо околицях».
    static func text(of node: XMLElement) -> String {
        let raw = node.xmlString
        guard let open = raw.firstIndex(of: ">"), let close = raw.lastIndex(of: "<"),
              open < close else { return node.stringValue ?? "" }
        return HTMLText.decodeEntities(String(raw[raw.index(after: open)..<close]))
    }

    /// Пробіли зберігаємо. Без цього XMLDocument «прибирає» їх, і сусідні
    /// куски строки слипаются: «розсіялисяпо околицях» вместо «розсіялися по
    /// околицях». У презентації пробіл часто стоїть окремим шматком, бо
    /// в нього інше накреслення.
    static let xmlOptions: XMLNode.Options = [.nodePreserveWhitespace,
                                                      .nodeLoadExternalEntitiesNever]

    /// Зв'язки частини: `rId7` → куди він веде.
    static func relations(of part: String, in archive: ZipArchive.Reader) -> [String: String] {
        let folder = (part as NSString).deletingLastPathComponent
        let name = (part as NSString).lastPathComponent
        let path = folder.isEmpty ? "_rels/\(name).rels" : "\(folder)/_rels/\(name).rels"
        guard let text = try? archive.text(path),
              let document = try? XMLDocument(xmlString: text, options: Self.xmlOptions) else { return [:] }
        var result: [String: String] = [:]
        for node in (try? document.nodes(forXPath: "//*[local-name()='Relationship']")) ?? [] {
            guard let element = node as? XMLElement,
                  let id = element.attribute(forName: "Id")?.stringValue,
                  let target = element.attribute(forName: "Target")?.stringValue else { continue }
            result[id] = target
        }
        return result
    }

    /// Шлях зв'язку — відносний. Зводимо його до імені частини архіву.
    static func resolve(_ target: String, from part: String) -> String {
        if target.hasPrefix("/") { return String(target.dropFirst()) }
        var pieces = (part as NSString).deletingLastPathComponent.split(separator: "/").map(String.init)
        for piece in target.split(separator: "/") {
            if piece == ".." { if !pieces.isEmpty { pieces.removeLast() } }
            else if piece != "." { pieces.append(String(piece)) }
        }
        return pieces.joined(separator: "/")
    }

    private static func slideNumber(_ name: String) -> Int {
        let digits = name.drop { !$0.isNumber }.prefix { $0.isNumber }
        return Int(digits) ?? 0
    }

    static func embedID(of blip: XMLElement) -> String? {
        if let value = blip.attribute(forLocalName: "embed", uri: relationshipNamespace)?.stringValue {
            return value
        }
        return blip.attributes?.first { $0.name?.hasSuffix(":embed") == true }?.stringValue
    }

    static func attribute(_ element: XMLElement, path: String, name: String) -> String? {
        ((try? element.nodes(inside: path))?.first as? XMLElement)?
            .attribute(forName: name)?.stringValue
    }

    /// Місце фігури: `<a:off>` і `<a:ext>` в EMU.
    static func frame(in element: XMLElement) -> CGRect? {
        guard let xfrm = (try? element.nodes(inside: ".//*[local-name()='xfrm']"))?.first as? XMLElement,
              let off = (try? xfrm.nodes(forXPath: "./*[local-name()='off']"))?.first as? XMLElement,
              let ext = (try? xfrm.nodes(forXPath: "./*[local-name()='ext']"))?.first as? XMLElement,
              let x = Double(off.attribute(forName: "x")?.stringValue ?? ""),
              let y = Double(off.attribute(forName: "y")?.stringValue ?? ""),
              let cx = Double(ext.attribute(forName: "cx")?.stringValue ?? ""),
              let cy = Double(ext.attribute(forName: "cy")?.stringValue ?? "") else { return nil }
        return CGRect(x: x, y: y, width: cx, height: cy)
    }

    /// Заповнювач: його місце записано не в слайді, а в розмітці або зразку.
    private static func placeholder(of element: XMLElement) -> (type: String, index: String)? {
        guard let ph = (try? element.nodes(inside: ".//*[local-name()='ph']"))?.first as? XMLElement
        else { return nil }
        return (ph.attribute(forName: "type")?.stringValue ?? "body",
                ph.attribute(forName: "idx")?.stringValue ?? "")
    }

    private static func placeholderFrame(_ wanted: (type: String, index: String),
                                         in root: XMLElement?) -> CGRect? {
        guard let root else { return nil }
        for node in (try? root.nodes(inside: ".//*[local-name()='sp']")) ?? [] {
            guard let shape = node as? XMLElement, let found = placeholder(of: shape) else { continue }
            let sameIndex = !wanted.index.isEmpty && found.index == wanted.index
            let sameType = found.type == wanted.type
            guard sameIndex || sameType else { continue }
            if let box = frame(in: shape) { return box }
        }
        return nil
    }

    static func fontName(in style: XMLElement?) -> String? {
        guard let style else { return nil }
        for path in ["./*[local-name()='latin']", "./*[local-name()='cs']"] {
            if let font = (try? style.nodes(forXPath: path))?.first as? XMLElement,
               let name = font.attribute(forName: "typeface")?.stringValue, !name.isEmpty {
                return name
            }
        }
        return nil
    }

    /// Ім'я шрифту з посилання на шрифт теми: «+mj-lt» — заголовний,
    /// «+mn-lt» — основний. Звичайне ім'я повертається як є.
    func resolved(font name: String?) -> String? {
        guard let name, name.hasPrefix("+") else { return name }
        return name.hasPrefix("+mj") ? themeFonts.major : themeFonts.minor
    }

    /// Шрифти теми. Латинського шрифту теми на цьому комп'ютері може не
    /// бути (Book Antiqua ставить лише Office) — тоді беремо той, що тема
    /// сама називає для кирилиці: ним PowerPoint і малює український текст,
    /// а системний шрифт без зарубок на його місці міняв би вигляд слайда.
    private static func readThemeFonts(_ archive: ZipArchive.Reader) -> (major: String?, minor: String?) {
        let part = archive.names.first { $0.hasPrefix("ppt/theme/") && $0.hasSuffix(".xml") }
        guard let part, let text = try? archive.text(part),
              let document = try? XMLDocument(xmlString: text, options: xmlOptions) else { return (nil, nil) }
        func installed(_ name: String) -> Bool {
            let wanted = CTFontDescriptorCreateWithAttributes([kCTFontFamilyNameAttribute: name] as CFDictionary)
            let mandatory: Set<String> = [kCTFontFamilyNameAttribute as String]
            return CTFontDescriptorCreateMatchingFontDescriptor(wanted, mandatory as CFSet) != nil
        }
        func face(_ group: String) -> String? {
            let base = "//*[local-name()='fontScheme']/*[local-name()='\(group)']"
            let latin = ((try? document.nodes(forXPath: base + "/*[local-name()='latin']"))?.first as? XMLElement)?
                .attribute(forName: "typeface")?.stringValue
            let cyrillic = ((try? document.nodes(forXPath: base + "/*[local-name()='font'][@script='Cyrl']"))?.first as? XMLElement)?
                .attribute(forName: "typeface")?.stringValue
            for candidate in [latin, cyrillic] {
                if let candidate, !candidate.isEmpty, installed(candidate) { return candidate }
            }
            return [latin, cyrillic].compactMap { $0 }.first { !$0.isEmpty }
        }
        return (face("majorFont"), face("minorFont"))
    }

    /// Перехід кольору ПРЯМОГО нащадка `<a:gradFill>`.
    static func gradient(in element: XMLElement, theme: [String: CGColor]) -> Gradient? {
        guard let fill = (try? element.nodes(forXPath: "./*[local-name()='gradFill']"))?.first as? XMLElement
        else { return nil }
        var stops: [(position: Double, color: CGColor)] = []
        for node in (try? fill.nodes(forXPath: "./*[local-name()='gsLst']/*[local-name()='gs']")) ?? [] {
            guard let stop = node as? XMLElement, let colour = color(of: stop, theme: theme) else { continue }
            let position = (Double(stop.attribute(forName: "pos")?.stringValue ?? "") ?? 0) / 100_000
            stops.append((min(1, max(0, position)), colour))
        }
        guard !stops.isEmpty else { return nil }
        stops.sort { $0.position < $1.position }
        if let path = (try? fill.nodes(forXPath: "./*[local-name()='path']"))?.first as? XMLElement {
            var focus = CGRect(x: 0.5, y: 0.5, width: 0, height: 0)
            if let to = (try? path.nodes(forXPath: "./*[local-name()='fillToRect']"))?.first as? XMLElement {
                func part(_ name: String) -> Double {
                    (Double(to.attribute(forName: name)?.stringValue ?? "") ?? 0) / 100_000
                }
                focus = CGRect(x: part("l"), y: part("t"),
                               width: max(0, 1 - part("l") - part("r")),
                               height: max(0, 1 - part("t") - part("b")))
            }
            let kind: Gradient.Kind = path.attribute(forName: "path")?.stringValue == "circle"
                ? .radial(focus: focus) : .rectangular(focus: focus)
            return Gradient(stops: stops, kind: kind)
        }
        let angle = ((try? fill.nodes(forXPath: "./*[local-name()='lin']"))?.first as? XMLElement)
            .flatMap { Double($0.attribute(forName: "ang")?.stringValue ?? "") }
            .map { $0 / 60_000 } ?? 0
        return Gradient(stops: stops, kind: .linear(angle: angle))
    }

    /// Чи є в елемента такий прямий нащадок — наприклад `<a:noFill/>`.
    static func hasDirect(_ element: XMLElement, name: String) -> Bool {
        ((try? element.nodes(forXPath: "./*[local-name()='\(name)']")) ?? []).isEmpty == false
    }

    /// Суцільний колір ПРЯМОГО нащадка — заливка самого елемента, а не того,
    /// що лежить у нього всередині.
    static func directColor(in element: XMLElement, theme: [String: CGColor]) -> CGColor? {
        guard let solid = (try? element.nodes(forXPath: "./*[local-name()='solidFill']"))?
                .first as? XMLElement else { return nil }
        return color(of: solid, theme: theme)
    }

    /// Суцільний колір: свій шістнадцятковий або посилання на колір теми.
    static func solidColor(in element: XMLElement, theme: [String: CGColor]) -> CGColor? {
        guard let solid = (try? element.nodes(inside: ".//*[local-name()='solidFill']"))?
                .first as? XMLElement else { return nil }
        return color(of: solid, theme: theme)
    }

    /// `phClr` — колір-підстановка стилю теми (той, що в `bgRef`/`fillRef`).
    static func color(of solid: XMLElement, theme: [String: CGColor], phClr: CGColor? = nil) -> CGColor? {
        if let own = (try? solid.nodes(forXPath: "./*[local-name()='srgbClr']"))?.first as? XMLElement,
           let hex = own.attribute(forName: "val")?.stringValue {
            return color(hex: hex).map { transformed($0, by: own) }
        }
        if let scheme = (try? solid.nodes(forXPath: "./*[local-name()='schemeClr']"))?.first as? XMLElement,
           let name = scheme.attribute(forName: "val")?.stringValue {
            let base = name == "phClr" ? phClr : (theme[name] ?? defaultScheme(name))
            return base.map { transformed($0, by: scheme) }
        }
        return nil
    }

    /// Дочірні перетворення кольору: `tint`, `shade`, `lumMod`, `lumOff`,
    /// `satMod`. PowerPoint рахує tint/shade у лінійному світлі, а не в sRGB:
    /// «shade 85 %» білого — це 238, а не 217. Без цього фон теми виходив
    /// сірішим і темнішим, ніж у PowerPoint.
    static func transformed(_ color: CGColor, by element: XMLElement) -> CGColor {
        let children = (element.children ?? []).compactMap { $0 as? XMLElement }
        guard !children.isEmpty, let parts = color.components, parts.count >= 3 else { return color }
        func value(_ node: XMLElement) -> Double {
            (Double(node.attribute(forName: "val")?.stringValue ?? "") ?? 100_000) / 100_000
        }
        func linear(_ c: Double) -> Double { c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4) }
        func gamma(_ c: Double) -> Double { c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1 / 2.4) - 0.055 }
        var r = Double(parts[0]), g = Double(parts[1]), b = Double(parts[2])
        var alpha = Double(color.alpha)
        for node in children {
            let local = (node.name ?? "").split(separator: ":").last.map(String.init) ?? ""
            switch local {
            case "tint":
                let t = value(node)
                (r, g, b) = (gamma(linear(r) * t + (1 - t)), gamma(linear(g) * t + (1 - t)), gamma(linear(b) * t + (1 - t)))
            case "shade":
                let t = value(node)
                (r, g, b) = (gamma(linear(r) * t), gamma(linear(g) * t), gamma(linear(b) * t))
            case "lumMod", "lumOff", "satMod", "satOff", "hueOff", "hueMod":
                var (h, sat, l) = hsl(r, g, b)
                if local == "lumMod" { l = min(1, max(0, l * value(node))) }
                if local == "lumOff" { l = min(1, max(0, l + value(node))) }
                if local == "satMod" { sat = min(1, max(0, sat * value(node))) }
                if local == "satOff" { sat = min(1, max(0, sat + value(node))) }
                if local == "hueMod" {
                    // Відтінок множиться на частку кола: дуотон фону «Титульний слайд» (dk2 з hueMod 124 %)
                    // стає малиновим, а без цього лишався синьо-фіолетовим.
                    h *= value(node)
                    h -= h.rounded(.down)
                }
                if local == "hueOff" {
                    // Зсув відтінку — у 60 000-х градуса; у SmartArt «різнобарвний» ряд кольорів зроблено саме ним.
                    h += (Double(node.attribute(forName: "val")?.stringValue ?? "") ?? 0) / 21_600_000
                    h -= h.rounded(.down)
                }
                (r, g, b) = rgb(h, sat, l)
            case "alpha":
                alpha = min(1, max(0, value(node)))
            default:
                break
            }
        }
        return CGColor(srgbRed: r, green: g, blue: b, alpha: alpha)
    }

    static func hsl(_ r: Double, _ g: Double, _ b: Double) -> (Double, Double, Double) {
        let hi = max(r, g, b), lo = min(r, g, b)
        let l = (hi + lo) / 2
        guard hi > lo else { return (0, 0, l) }
        let d = hi - lo
        let s = l > 0.5 ? d / (2 - hi - lo) : d / (hi + lo)
        var h: Double
        if hi == r { h = (g - b) / d + (g < b ? 6 : 0) }
        else if hi == g { h = (b - r) / d + 2 }
        else { h = (r - g) / d + 4 }
        h /= 6
        return (h, s, l)
    }

    static func rgb(_ h: Double, _ s: Double, _ l: Double) -> (Double, Double, Double) {
        guard s > 0 else { return (l, l, l) }
        func channel(_ p: Double, _ q: Double, _ t0: Double) -> Double {
            var t = t0
            if t < 0 { t += 1 }
            if t > 1 { t -= 1 }
            if t < 1 / 6 { return p + (q - p) * 6 * t }
            if t < 1 / 2 { return q }
            if t < 2 / 3 { return p + (q - p) * (2 / 3 - t) * 6 }
            return p
        }
        let q = l < 0.5 ? l * (1 + s) : l + s - l * s
        let p = 2 * l - q
        return (channel(p, q, h + 1 / 3), channel(p, q, h), channel(p, q, h - 1 / 3))
    }

    /// Стилі фону теми та зв'язки її частини (картинки текстур).
    private static func readThemeBackgrounds(_ archive: ZipArchive.Reader) -> (String, [XMLElement], [String: String]) {
        let part = archive.names.first { $0.hasPrefix("ppt/theme/") && $0.hasSuffix(".xml") }
        guard let part, let text = try? archive.text(part),
              let document = try? XMLDocument(xmlString: text, options: Self.xmlOptions) else { return ("", [], [:]) }
        let styles = ((try? document.nodes(forXPath: "//*[local-name()='bgFillStyleLst']/*")) ?? [])
            .compactMap { $0 as? XMLElement }
        var relations: [String: String] = [:]
        let relsPart = part.replacingOccurrences(of: "theme/", with: "theme/_rels/") + ".rels"
        if let relsText = try? archive.text(relsPart),
           let rels = try? XMLDocument(xmlString: relsText, options: Self.xmlOptions) {
            for node in (try? rels.nodes(forXPath: "//*[local-name()='Relationship']")) ?? [] {
                guard let element = node as? XMLElement,
                      let id = element.attribute(forName: "Id")?.stringValue,
                      let target = element.attribute(forName: "Target")?.stringValue else { continue }
                relations[id] = target
            }
        }
        return (part, styles, relations)
    }

    static func color(hex: String) -> CGColor? {
        var value: UInt64 = 0
        guard Scanner(string: hex).scanHexInt64(&value), hex.count >= 6 else { return nil }
        return CGColor(srgbRed: Double((value >> 16) & 0xFF) / 255,
                       green: Double((value >> 8) & 0xFF) / 255,
                       blue: Double(value & 0xFF) / 255, alpha: 1)
    }

    /// `<a:overrideClrMapping bg1="dk1" tx1="lt1" …/>` слайда: назва схеми → назва кольору теми. Нема — `nil`.
    static func colourOverride(in root: XMLElement) -> [String: String]? {
        guard let node = (try? root.nodes(inside: ".//*[local-name()='overrideClrMapping']"))?.first as? XMLElement
        else { return nil }
        var map: [String: String] = [:]
        for name in ["bg1", "tx1", "bg2", "tx2"] {
            if let target = node.attribute(forName: name)?.stringValue { map[name] = target }
        }
        return map.isEmpty ? nil : map
    }

    /// Якщо теми немає, кольори все одно мають бути осмисленими: текст темний,
    /// фон світлий. Порожній слайд краще показати чорним по білому, ніж ніяк.
    static func defaultScheme(_ name: String) -> CGColor? {
        switch name {
        case "bg1", "lt1", "background1": return CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1)
        case "tx1", "dk1", "text1":       return CGColor(srgbRed: 0, green: 0, blue: 0, alpha: 1)
        case "bg2", "lt2":                return CGColor(srgbRed: 0.93, green: 0.93, blue: 0.93, alpha: 1)
        case "tx2", "dk2":                return CGColor(srgbRed: 0.16, green: 0.16, blue: 0.16, alpha: 1)
        default:                           return nil
        }
    }

    private static func readTheme(_ archive: ZipArchive.Reader) -> [String: CGColor] {
        let part = archive.names.first { $0.hasPrefix("ppt/theme/") && $0.hasSuffix(".xml") }
        guard let part, let text = try? archive.text(part),
              let document = try? XMLDocument(xmlString: text, options: Self.xmlOptions) else { return [:] }
        var result: [String: CGColor] = [:]
        for node in (try? document.nodes(forXPath: "//*[local-name()='clrScheme']/*")) ?? [] {
            guard let element = node as? XMLElement, let key = element.name else { continue }
            let short = key.contains(":") ? String(key.split(separator: ":").last!) : key
            if let own = (try? element.nodes(forXPath: "./*[local-name()='srgbClr']"))?.first as? XMLElement,
               let hex = own.attribute(forName: "val")?.stringValue, let value = color(hex: hex) {
                result[short] = value
            } else if let system = (try? element.nodes(forXPath: "./*[local-name()='sysClr']"))?
                        .first as? XMLElement,
                      let hex = system.attribute(forName: "lastClr")?.stringValue,
                      let value = color(hex: hex) {
                result[short] = value
            }
        }
        // Імена кольорів теми та імена в посиланнях розходяться: у темі «lt1», у
        // посиланні «bg1». Розводимо їх тут, а не в кожному місці розбору.
        for (from, to) in [("lt1", "bg1"), ("dk1", "tx1"), ("lt2", "bg2"), ("dk2", "tx2")] {
            if result[to] == nil, let value = result[from] { result[to] = value }
        }
        return result
    }

    /// Картинка в заливці фігури чи фону. З дуотоном (або з мозаїкою) — текстура, як у
    /// теми: PowerPoint перефарбовує картинку в два кольори схеми. Без дуотону — як є.
    /// Раніше дуотон відкидався, і «Прямокутник 8» з розмітки «Титульний слайд» малювався
    /// сірою картинкою (або не малювався), а не фіолетовим фоном.
    private func blipFill(_ blip: XMLElement, path: String, phClr: CGColor? = nil) -> Fill {
        var duotone: Duotone?
        if let tone = (try? blip.nodes(forXPath: "./*[local-name()='duotone']"))?.first as? XMLElement {
            let colours = ((try? tone.nodes(forXPath: "./*")) ?? []).compactMap { $0 as? XMLElement }
            if colours.count >= 2,
               let dark = Self.color(ofColour: colours[0], theme: theme, phClr: phClr),
               let light = Self.color(ofColour: colours[1], theme: theme, phClr: phClr) {
                duotone = Duotone(dark: dark, light: light)
            }
        }
        var tileScale: Double?
        if let tile = (try? blip.nodes(forXPath: "../*[local-name()='tile']"))?.first as? XMLElement {
            tileScale = (Double(tile.attribute(forName: "sx")?.stringValue ?? "") ?? 100_000) / 100_000
        }
        guard duotone != nil || tileScale != nil else { return .picture(path) }
        return .texture(part: path, tileScale: tileScale, duotone: duotone)
    }

    /// Фон частини: слайда, розмітки або зразка.
    private func fill(in root: XMLElement, relations: [String: String], from part: String) -> Fill? {
        guard let background = (try? root.nodes(inside: ".//*[local-name()='bg']"))?
                .first as? XMLElement else { return nil }
        if let blip = (try? background.nodes(inside: ".//*[local-name()='blip']"))?.first as? XMLElement,
           let id = Self.embedID(of: blip), let target = relations[id] {
            return blipFill(blip, path: Self.resolve(target, from: part))
        }
        if let solid = Self.solidColor(in: background, theme: theme) { return .solid(solid) }
        // `<p:bgRef idx="1002"><a:schemeClr val="bg2"/>` — посилання на стиль фону
        // теми з кольором, який у той стиль підставляється. Стилі теми — це
        // здебільшого той самий колір із ледь помітним відтінком, тому беремо
        // колір як є. Доти такий фон лишався білим, хоч у PowerPoint слайд
        // кремовий.
        if let reference = (try? background.nodes(forXPath: "./*[local-name()='bgRef']"))?.first as? XMLElement,
           let solid = Self.color(of: reference, theme: theme) {
            // Сам стиль: 1001–1003 → перший–третій у `bgFillStyleLst`. Суцільний —
            // колір із перетвореннями; текстура — картинка теми з дуотоном
            // (так зроблено «Твердий переплет»: слайд світло-сірий, зернистий,
            // а не білий). Градієнт — середнім із кінців.
            if let index = Int(reference.attribute(forName: "idx")?.stringValue ?? ""),
               index >= 1001, themeBackgroundStyles.indices.contains(index - 1001) {
                let style = themeBackgroundStyles[index - 1001]
                let local = (style.name ?? "").split(separator: ":").last.map(String.init) ?? ""
                switch local {
                case "solidFill":
                    return .solid(Self.color(of: style, theme: theme, phClr: solid) ?? solid)
                case "blipFill":
                    if let blip = (try? style.nodes(forXPath: "./*[local-name()='blip']"))?.first as? XMLElement,
                       let id = Self.embedID(of: blip), let target = themeRelations[id] {
                        var duotone: Duotone?
                        if let tone = (try? blip.nodes(forXPath: "./*[local-name()='duotone']"))?.first as? XMLElement {
                            let colours = ((try? tone.nodes(forXPath: "./*")) ?? []).compactMap { $0 as? XMLElement }
                            if colours.count >= 2,
                               let dark = Self.color(ofColour: colours[0], theme: theme, phClr: solid),
                               let light = Self.color(ofColour: colours[1], theme: theme, phClr: solid) {
                                duotone = Duotone(dark: dark, light: light)
                            }
                        }
                        var tileScale: Double?
                        if let tile = (try? style.nodes(forXPath: "./*[local-name()='tile']"))?.first as? XMLElement {
                            tileScale = (Double(tile.attribute(forName: "sx")?.stringValue ?? "") ?? 100_000) / 100_000
                        }
                        return .texture(part: Self.resolve(target, from: themePart), tileScale: tileScale, duotone: duotone)
                    }
                case "gradFill":
                    let stops = ((try? style.nodes(inside: ".//*[local-name()='gs']")) ?? [])
                        .compactMap { $0 as? XMLElement }
                        .compactMap { Self.color(of: $0, theme: theme, phClr: solid) }
                    if let first = stops.first, let last = stops.last,
                       let a = first.components, let b = last.components, a.count >= 3, b.count >= 3 {
                        return .solid(CGColor(srgbRed: (a[0] + b[0]) / 2, green: (a[1] + b[1]) / 2,
                                              blue: (a[2] + b[2]) / 2, alpha: 1))
                    }
                default:
                    break
                }
            }
            return .solid(solid)
        }
        return nil
    }

    /// Колір із самого елемента кольору (`srgbClr`/`schemeClr`), а не з
    /// обгортки `solidFill`.
    static func color(ofColour element: XMLElement, theme: [String: CGColor], phClr: CGColor?) -> CGColor? {
        let local = (element.name ?? "").split(separator: ":").last.map(String.init) ?? ""
        switch local {
        case "srgbClr":
            return element.attribute(forName: "val")?.stringValue.flatMap(color(hex:)).map { transformed($0, by: element) }
        case "schemeClr":
            guard let name = element.attribute(forName: "val")?.stringValue else { return nil }
            let base = name == "phClr" ? phClr : (theme[name] ?? defaultScheme(name))
            return base.map { transformed($0, by: element) }
        default:
            return nil
        }
    }
}
