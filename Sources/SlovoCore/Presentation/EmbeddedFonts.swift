import Foundation
import CoreGraphics
import CoreText
import CLibEOT

/// Шрифти, вбудовані в саму презентацію (`ppt/fonts/*.fntdata`), — як у PowerPoint.
///
/// PowerPoint бере їх із файлу, тож такий слайд показується без жодної установки. Тут так само: контейнер EOT
/// розпаковує libeot (зі стисненням MTX), а TTF реєструється в системі на час роботи. Вбудований шрифт має перевагу
/// над установленим з тим самим ім'ям, як і в PowerPoint.
enum EmbeddedFonts {
    private static let lock = NSLock()
    private static var registered = Set<String>()

    /// Реєструє всі шрифти, вбудовані в презентацію. Повторний виклик безпечний: уже зареєстровані пропускаються.
    static func register(in archive: ZipArchive.Reader) {
        guard let presentationXML = try? archive.text("ppt/presentation.xml"),
              let presentation = try? XMLDocument(xmlString: presentationXML, options: []),
              let relsXML = try? archive.text("ppt/_rels/presentation.xml.rels"),
              let rels = try? XMLDocument(xmlString: relsXML, options: []) else { return }

        // Id зв'язку → ціль (наприклад, «fonts/DMSans-bold.fntdata»), відносно ppt/.
        var targets: [String: String] = [:]
        for case let node as XMLElement in (try? rels.nodes(forXPath: "//*[local-name()='Relationship']")) ?? [] {
            if let id = node.attribute(forName: "Id")?.stringValue, let target = node.attribute(forName: "Target")?.stringValue {
                targets[id] = target
            }
        }

        // Для кожного вбудованого шрифту — його накреслення з r:id.
        let styles = ["regular", "bold", "italic", "boldItalic"]
        for case let entry as XMLElement in (try? presentation.nodes(forXPath: "//*[local-name()='embeddedFont']")) ?? [] {
            for style in styles {
                guard let holder = (try? entry.nodes(forXPath: "./*[local-name()='\(style)']"))?.first as? XMLElement,
                      let rid = holder.attributes?.first(where: { $0.name == "r:id" || $0.name == "id" })?.stringValue,
                      let target = targets[rid] else { continue }
                let part = target.hasPrefix("/") ? String(target.dropFirst()) : "ppt/" + target
                guard let data = try? archive.part(part), let ttf = decode(data) else { continue }
                registerFont(ttf)
            }
        }
    }

    /// EOT → TTF. Стиснення MTX і шифрування розпаковує libeot; помилку попередження (≥ 1000) пропускаємо.
    static func decode(_ eot: Data) -> Data? {
        var metadata = EOTMetadata()
        var output: UnsafeMutablePointer<UInt8>?
        var size: UInt32 = 0
        let status = eot.withUnsafeBytes { raw -> EOTError in
            EOT2ttf_buffer(raw.bindMemory(to: UInt8.self).baseAddress, UInt32(eot.count),
                           &metadata, &output, &size)
        }
        defer { EOTfreeMetadata(&metadata) }
        // Буфера немає — помилка розбору. Попередження (код ≥ 1000) libeot віддає разом із готовим шрифтом.
        guard let output, size > 0 else { return nil }
        let ttf = Data(bytes: output, count: Int(size))
        EOTfreeBuffer(output)
        _ = status
        return ttf
    }

    /// Реєстрація в пам'яті на час процесу. PostScript-ім'я відрізняє шрифт, тож однакові не реєструємо двічі.
    private static func registerFont(_ ttf: Data) {
        guard let provider = CGDataProvider(data: ttf as CFData), let font = CGFont(provider) else { return }
        let name = (font.postScriptName as String?) ?? UUID().uuidString
        lock.lock()
        defer { lock.unlock() }
        guard !registered.contains(name) else { return }
        var error: Unmanaged<CFError>?
        if CTFontManagerRegisterGraphicsFont(font, &error) {
            registered.insert(name)
        }
        error?.release()
    }
}
