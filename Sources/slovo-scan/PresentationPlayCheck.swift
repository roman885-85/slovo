import Foundation
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers
import SlovoCore

/// Перевірка переходів, анімації й morph на справжньому файлі: пише серії кадрів у папку.
///
///     slovo-scan <Modules> --pptx-play <файл> <куди> [слайди 1,3,5] [кадрів 5] [ширина 960]
func runPresentationPlayCheck(args: [String]) -> Int32 {
    guard let at = args.firstIndex(of: "--pptx-play"), args.count > at + 2 else {
        print("використання: … --pptx-play <файл.pptx> <папка> [слайди через кому] [кадрів] [ширина]")
        return 2
    }
    let url = URL(fileURLWithPath: args[at + 1])
    let output = URL(fileURLWithPath: args[at + 2])
    var wanted: Set<Int>?
    if args.count > at + 3, args[at + 3] != "all" {
        wanted = Set(args[at + 3].split(separator: ",").compactMap { Int($0) })
    }
    let frames = args.count > at + 4 ? max(2, Int(args[at + 4]) ?? 5) : 5
    let width = args.count > at + 5 ? Double(args[at + 5]) ?? 960 : 960

    let document: PPTXDocument
    do { document = try PPTXDocument(fileAt: url) } catch { print("не відкрилось: \(error)"); return 1 }
    try? FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
    let size = CGSize(width: width, height: (width * document.canvasSize.height / document.canvasSize.width).rounded())

    func save(_ image: CGImage?, _ name: String) {
        guard let image, let destination = CGImageDestinationCreateWithURL(
            output.appendingPathComponent(name) as CFURL, UTType.png.identifier as CFString, 1, nil) else { return }
        CGImageDestinationAddImage(destination, image, nil)
        CGImageDestinationFinalize(destination)
    }

    func finalImage(_ slide: PPTXDocument.Slide) -> CGImage? {
        let state = slide.timeline.state(of: slide, completed: slide.timeline.steps.count)
        return PPTXRenderer.image(of: slide, in: document, size: size, state: state)
    }
    func startImage(_ slide: PPTXDocument.Slide) -> CGImage? {
        let state = slide.timeline.state(of: slide, completed: 0)
        return PPTXRenderer.image(of: slide, in: document, size: size, state: state)
    }

    print("файл: \(url.lastPathComponent), слайдів: \(document.count)")
    for (index, slide) in document.slides.enumerated() {
        let number = index + 1
        let t = slide.transition
        var actions: [String: Int] = [:]
        for step in slide.timeline.steps {
            for behavior in step.behaviors {
                let key: String
                switch behavior.action {
                case .visibility: key = "видимість"
                case .setOpacity: key = "прозорість"
                case .effect(let mask, _): key = mask == nil ? "поява/зникнення" : "маска"
                case .property(let name, _): key = "властивість \(name)"
                case .scale: key = "масштаб"
                case .rotate: key = "поворот"
                case .motion: key = "шлях"
                case .media: key = "медіа-команда"
                }
                actions[key, default: 0] += 1
            }
        }
        var media: [String] = []
        for shape in slide.shapes {
            guard let info = shape.media else { continue }
            let kind = info.kind == .video ? "відео" : "звук"
            media.append("\(shape.id):\(kind):\(info.part ?? info.link ?? "—")")
        }
        var line = "  \(number): перехід \(t.kind) " + String(format: "%.2f", t.duration) + "с"
        if let after = t.advanceAfter { line += " авто через \(after)с" }
        if !t.advanceOnClick { line += " без клацання" }
        line += "; кроків \(slide.timeline.steps.count)"
        if slide.timeline.steps.first?.automatic == true { line += " (перший автоматичний)" }
        line += "; приховано до ефекту \(slide.timeline.initiallyHidden.count)"
        if !actions.isEmpty {
            let parts = actions.sorted { $0.key < $1.key }.map { "\($0.key)×\($0.value)" }
            line += "; " + parts.joined(separator: ", ")
        }
        if !media.isEmpty { line += "; медіа " + media.joined(separator: " ") }
        if !slide.timeline.media.isEmpty { line += "; вузлів звуку \(slide.timeline.media.count)" }
        print(line)

        guard wanted == nil || wanted!.contains(number) else { continue }

        // Кадри переходу від попереднього слайда.
        if index > 0, !t.isInstant {
            let previous = document.slides[index - 1]
            let from = finalImage(previous)
            let to = startImage(slide)
            for k in 0..<frames {
                let p = Double(k) / Double(frames - 1)
                let image: CGImage?
                if t.kind == .morph {
                    image = PPTXTransitionRenderer.morphFrame(
                        from: previous, to: slide, in: document, progress: p, size: size,
                        oldState: previous.timeline.state(of: previous, completed: previous.timeline.steps.count),
                        newState: slide.timeline.state(of: slide, completed: 0))
                } else if let to {
                    image = PPTXTransitionRenderer.frame(from: from, to: to, transition: t,
                                                         progress: PPTXTransitionRenderer.eased(p), size: size)
                } else { image = nil }
                save(image, String(format: "s%02d-trans-%02d.png", number, k))
            }
        } else {
            save(startImage(slide), String(format: "s%02d-start.png", number))
        }
        // Кроки анімації.
        for (stepIndex, step) in slide.timeline.steps.enumerated() {
            let duration = max(0.05, step.duration)
            for k in 0..<frames {
                let time = duration * Double(k) / Double(frames - 1)
                let state = slide.timeline.state(of: slide, completed: stepIndex, active: (stepIndex, time))
                save(PPTXRenderer.image(of: slide, in: document, size: size, state: state),
                     String(format: "s%02d-step%02d-%02d.png", number, stepIndex + 1, k))
            }
        }
    }
    return 0
}

/// Скільки мілісекунд іде на кадр: статичний слайд і кадр morph у повному розмірі залу.
///
///     slovo-scan <Modules> --pptx-bench <файл> <слайд> [висота]
func runPresentationBench(args: [String]) -> Int32 {
    guard let at = args.firstIndex(of: "--pptx-bench"), args.count > at + 2,
          let number = Int(args[at + 2]) else {
        print("використання: … --pptx-bench <файл.pptx> <слайд> [висота]")
        return 2
    }
    let height = args.count > at + 3 ? Double(args[at + 3]) ?? 1080 : 1080
    guard let document = try? PPTXDocument(fileAt: URL(fileURLWithPath: args[at + 1])),
          document.slides.indices.contains(number - 1) else { print("не відкрилось"); return 1 }
    let size = CGSize(width: (height * document.canvasSize.width / document.canvasSize.height).rounded(), height: height)
    let slide = document.slides[number - 1]
    func measure(_ label: String, _ count: Int, _ work: () -> Void) {
        work() // перший прогін — розкодування картинок
        let started = Date()
        for _ in 0..<count { work() }
        let ms = Date().timeIntervalSince(started) * 1000 / Double(count)
        print(String(format: "%@: %.1f мс на кадр (%.0f кадр/с)", label, ms, 1000 / ms))
    }
    measure("слайд \(number) статичний", 20) { _ = PPTXRenderer.image(of: slide, in: document, size: size) }
    // Відеокарта: готовий кадр, складений нею без змін, мусить вийти тим самим кадром — і не догори ногами.
    if let still = PPTXRenderer.image(of: slide, in: document, size: size) {
        let op = PPTXFrameOp(image: PPTXPrepared(still), bounds: CGRect(origin: .zero, size: size))
        PPTXFrameAssembler.useGPU = true
        let gpuStill = PPTXFrameAssembler.render([op], size: size)
        print("  відеокарта, той самий кадр: " + benchDifference(gpuStill, still))
        if let folder = ProcessInfo.processInfo.environment["SLOVO_BENCH_OUT"], let gpuStill {
            for (name, image) in [("still", still), ("gpu", gpuStill)] {
                let url = URL(fileURLWithPath: folder).appendingPathComponent(name + ".png")
                if let target = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil) {
                    CGImageDestinationAddImage(target, image, nil)
                    CGImageDestinationFinalize(target)
                }
            }
        }
        var half = op
        half.alpha = 0.5
        print("  відеокарта проти процесора, кадр із прозорістю 0,5: "
              + benchDifference(PPTXFrameAssembler.render([op, half], size: size),
                                PPTXFrameAssembler.renderCPU([op, half], size: size)))
    }
    // Кроки анімації: старий шлях (увесь слайд щокадру) проти плану (готові шари й картинки фігур).
    for index in 0..<min(slide.timeline.steps.count, 3) {
        let step = slide.timeline.steps[index]
        let middle = slide.timeline.state(of: slide, completed: index, active: (index, step.duration / 2))
        measure("крок \(index + 1): увесь слайд щокадру", 10) {
            _ = PPTXRenderer.image(of: slide, in: document, size: size, state: middle)
        }
        let built = Date()
        guard let plan = PPTXStepPlan(slide: slide, document: document, size: size, step: index) else { continue }
        let buildMs = Date().timeIntervalSince(built) * 1000
        _ = plan.frame(state: middle)
        measure(String(format: "крок %d: план на відеокарті (готується %.0f мс; картинок %d, щокадру %d, шарів %d)",
                       index + 1, buildMs, plan.sprites, plan.liveShapes, plan.stillLayers), 20) {
            _ = plan.frame(state: middle)
        }
        let end = slide.timeline.state(of: slide, completed: index, active: (index, step.duration + 1))
        let exact = PPTXRenderer.image(of: slide, in: document, size: size,
                                       state: slide.timeline.state(of: slide, completed: index + 1))
        print(String(format: "  кінець кроку: план проти точного — %@", benchDifference(plan.frame(state: end), exact)))
        let early = slide.timeline.state(of: slide, completed: index, active: (index, step.duration * 0.3))
        print(String(format: "  30 %% кроку: план проти точного — %@",
                     benchDifference(plan.frame(state: early),
                                     PPTXRenderer.image(of: slide, in: document, size: size, state: early))))
    }
    if number > 1 {
        let previous = document.slides[number - 2]
        measure("morph \(number - 1)→\(number)", 20) {
            _ = PPTXTransitionRenderer.morphFrame(from: previous, to: slide, in: document, progress: 0.5, size: size)
        }
        let built = Date()
        let morph = PPTXMorphPlan(from: previous, to: slide, in: document, size: size)
        let buildMs = Date().timeIntervalSince(built) * 1000
        _ = morph.frame(progress: 0.01) // перший кадр — завантаження картинок у відеокарту
        print(String(format: "  пари щокадру займають %.0f %% слайда (сума областей)", morph.liveCoverage * 100))
        measure(String(format: "morph: план на відеокарті (готується %.0f мс; картинок %d, щокадру пар %d)",
                       buildMs, morph.spritePieces, morph.livePairs), 20) { _ = morph.frame(progress: 0.5) }
        PPTXFrameAssembler.useGPU = false
        measure("morph: план на процесорі", 5) { _ = morph.frame(progress: 0.5) }
        let cpu = morph.frame(progress: 0.5)
        PPTXFrameAssembler.useGPU = true
        print("  morph 50 %: відеокарта проти процесора — " + benchDifference(morph.frame(progress: 0.5), cpu))
        if let folder = ProcessInfo.processInfo.environment["SLOVO_BENCH_OUT"] {
            let pairs: [(String, CGImage?)] = [
                ("morph-old", PPTXTransitionRenderer.morphFrame(from: previous, to: slide, in: document, progress: 0.5, size: size)),
                ("morph-new", morph.frame(progress: 0.5)),
            ]
            for (name, image) in pairs {
                guard let image else { continue }
                let url = URL(fileURLWithPath: folder).appendingPathComponent("\(name)-\(number).png")
                if let target = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil) {
                    CGImageDestinationAddImage(target, image, nil)
                    CGImageDestinationFinalize(target)
                }
            }
        }
        for t in [0.25, 0.5, 0.75] {
            print(String(format: "  morph %.0f %%: план проти старого — %@", t * 100,
                         benchDifference(morph.frame(progress: t),
                                         PPTXTransitionRenderer.morphFrame(from: previous, to: slide, in: document,
                                                                           progress: t, size: size))))
        }
        if let a = PPTXRenderer.image(of: previous, in: document, size: size),
           let b = PPTXRenderer.image(of: slide, in: document, size: size) {
            var push = PPTXTransition(); push.kind = .push; push.duration = 1
            measure("push (готові кадри)", 20) {
                _ = PPTXTransitionRenderer.frame(from: a, to: b, transition: push, progress: 0.5, size: size)
            }
        }
    }
    return 0
}


/// Наскільки два кадри різні: середня різниця каналів і частка пікселів, що відрізняються більше ніж на 8 з 255.
func benchDifference(_ a: CGImage?, _ b: CGImage?) -> String {
    guard let a, let b, a.width == b.width, a.height == b.height else { return "немає кадру" }
    func bytes(_ image: CGImage) -> [UInt8] {
        let context = CGContext(data: nil, width: image.width, height: image.height, bitsPerComponent: 8,
                                bytesPerRow: image.width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        return Array(UnsafeBufferPointer(start: context.data!.assumingMemoryBound(to: UInt8.self),
                                         count: image.width * image.height * 4))
    }
    let x = bytes(a), y = bytes(b)
    var sum = 0, off = 0
    for i in stride(from: 0, to: x.count, by: 4) {
        let d = max(abs(Int(x[i]) - Int(y[i])), abs(Int(x[i + 1]) - Int(y[i + 1])), abs(Int(x[i + 2]) - Int(y[i + 2])))
        sum += d
        if d > 8 { off += 1 }
    }
    let pixels = Double(x.count / 4)
    return String(format: "середня різниця %.2f, пікселів >8: %.2f %%", Double(sum) / pixels, Double(off) * 100 / pixels)
}
