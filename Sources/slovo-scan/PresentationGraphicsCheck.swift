import Foundation
import SlovoCore

/// Таблиці, діаграми й SmartArt у презентації — перевірка числами й пікселями.
///
///     python3 Scripts/make-graphics-pptx.py /tmp/g.pptx
///     slovo-scan <Modules> --pptx-graphics /tmp/g.pptx
func runPresentationGraphicsCheck(args: [String]) -> Int32 {
    guard let at = args.firstIndex(of: "--pptx-graphics"), args.count > at + 1 else {
        print("використання: … --pptx-graphics <файл.pptx> (зібраний Scripts/make-graphics-pptx.py)")
        return 2
    }
    let document: PPTXDocument
    do { document = try PPTXDocument(fileAt: URL(fileURLWithPath: args[at + 1])) } catch {
        print("не відкрилась: \(error)")
        return 1
    }
    let results = PPTXGraphicsCheck.run(document)
    for result in results { print((result.ok ? "✓ " : "✗ ") + result.name + " — " + result.detail) }
    print("пройдено \(results.filter(\.ok).count) з \(results.count)")
    return results.allSatisfy(\.ok) ? 0 : 1
}
