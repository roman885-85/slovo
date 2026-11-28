import AppKit
import AVFoundation
import SlovoCore

/// Самоперевірка ефектів презентації: переходи, анімація об'єктів, звук. Пробний файл збирається тут же —
/// чужих файлів у самоперевірці бути не повинно.
///
///     Slovo --check=презентація-ефекти
extension Diagnostics {

    private static let area = "Ефекти презентації"

    @MainActor
    static func presentationEffectsSection(state: AppState) -> [Check] {
        var checks: [Check] = []
        let folder = FileManager.default.temporaryDirectory
            .appendingPathComponent("slovo-effects-\(UUID().uuidString)")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }

        let file = folder.appendingPathComponent("ефекти.pptx")
        guard let movieURL = makeMovie(named: "проба.mov", in: folder), let movie = try? Data(contentsOf: movieURL) else {
            return [Check(area: area, name: "Пробний ролик зібрався", status: .failed, detail: "не вийшов mov")]
        }
        guard let tone = makeTone(in: folder) else {
            return [Check(area: area, name: "Пробний звук зібрався", status: .failed, detail: "не вийшов wav")]
        }
        do {
            try makeZip(effectsFixture(audio: tone, video: movie)).write(to: file)
        } catch {
            return [Check(area: area, name: "Пробна презентація зібралася", status: .failed, detail: "\(error)")]
        }
        let document: PPTXDocument
        do { document = try PPTXDocument(fileAt: file) } catch {
            return [Check(area: area, name: "Презентація з ефектами відкривається", status: .failed, detail: "\(error)")]
        }

        // 1. Розбір.
        let one = document.slides[0], two = document.slides[1], three = document.slides[2], four = document.slides[3]
        checks.append(Check(
            area: area, name: "Кроки анімації розібрано",
            status: one.timeline.steps.count == 2 && one.timeline.initiallyHidden == [4, 5] ? .ok : .failed,
            detail: "кроків \(one.timeline.steps.count) (чекали 2), сховано до ефекту \(one.timeline.initiallyHidden.sorted())"))
        checks.append(Check(
            area: area, name: "Перехід слайда розібрано",
            status: two.transition.kind == .push && abs(two.transition.duration - 0.6) < 0.01
                && three.transition.kind == .morph && one.transition.isInstant ? .ok : .failed,
            detail: "слайд 2: \(two.transition.kind) \(two.transition.duration) с; слайд 3: \(three.transition.kind)"))
        checks.append(Check(
            area: area, name: "Вставлений звук знайдено",
            status: four.shapes.contains { $0.media?.kind == .audio && $0.media?.part != nil }
                && four.timeline.media.first?.slides == 5 && four.timeline.steps.first?.automatic == true ? .ok : .failed,
            detail: "фігур зі звуком \(four.shapes.filter { $0.media != nil }.count), вузлів \(four.timeline.media.count), "
                + "перший крок автоматичний: \(four.timeline.steps.first?.automatic == true ? "так" : "ні")"))

        // 2. Стан у часі: поява (прозорість) і виліт (зсув).
        let size = CGSize(width: 640, height: 360)
        let start = one.timeline.state(of: one, completed: 0)
        let half = one.timeline.state(of: one, completed: 0, active: (0, 0.25))
        let end = one.timeline.state(of: one, completed: 1)
        let hiddenAtStart = start.shapes[4]?.visible == false
        let opacityHalf = half.shapes[4]?.opacity ?? -1
        let shownAtEnd = end.shapes[4]?.visible == true && (end.shapes[4]?.opacity ?? 0) > 0.99
        checks.append(Check(
            area: area, name: "Поява об'єкта йде плавно",
            status: hiddenAtStart && opacityHalf > 0.3 && opacityHalf < 0.7 && shownAtEnd ? .ok : .failed,
            detail: "до кроку сховано: \(hiddenAtStart ? "так" : "ні"), посередині прозорість "
                + String(format: "%.2f", opacityHalf) + ", після кроку видно: \(shownAtEnd ? "так" : "ні")"))

        let flyStart = one.timeline.state(of: one, completed: 1, active: (1, 0))
        let flyHalf = one.timeline.state(of: one, completed: 1, active: (1, 0.25))
        let flyEnd = one.timeline.state(of: one, completed: 2)
        let dx0 = flyStart.shapes[5]?.dx ?? 0, dxHalf = flyHalf.shapes[5]?.dx ?? 0, dxEnd = flyEnd.shapes[5]?.dx ?? 99
        checks.append(Check(
            area: area, name: "Виліт зліва рухається до місця",
            status: dx0 < -0.3 && dxHalf > dx0 && dxHalf < -0.01 && abs(dxEnd) < 0.001 ? .ok : .failed,
            detail: String(format: "зсув: початок %.2f, середина %.2f, кінець %.3f", dx0, dxHalf, dxEnd)))

        // 3. Малювання: прихований об'єкт не потрапляє в кадр, видимий — потрапляє.
        let before = PPTXRenderer.image(of: one, in: document, size: size, state: start)
        let after = PPTXRenderer.image(of: one, in: document, size: size, state: end)
        var difference = 0.0
        if let before, let after { difference = pixelDifference(before, after) }
        checks.append(Check(
            area: area, name: "Кадр до й після кроку різний",
            status: difference > 0.003 ? .ok : .failed,
            detail: String(format: "різниця кадрів %.4f (чекали понад 0,003)", difference)))

        // 4. Кадри переходу: початок — старий слайд, кінець — новий, посередині — зсув.
        if let from = PPTXRenderer.image(of: one, in: document, size: size,
                                         state: one.timeline.state(of: one, completed: 2)),
           let to = PPTXRenderer.image(of: two, in: document, size: size) {
            let mid = PPTXTransitionRenderer.frame(from: from, to: to, transition: two.transition, progress: 0.5, size: size)
            let first = PPTXTransitionRenderer.frame(from: from, to: to, transition: two.transition, progress: 0.0001, size: size)
            let last = PPTXTransitionRenderer.frame(from: from, to: to, transition: two.transition, progress: 1, size: size)
            let startMatches = first.map { pixelDifference($0, from) < 0.01 } ?? false
            let endMatches = last.map { pixelDifference($0, to) < 0.001 } ?? false
            let midDiffers = mid.map { pixelDifference($0, from) > 0.01 && pixelDifference($0, to) > 0.01 } ?? false
            checks.append(Check(
                area: area, name: "Кадри переходу йдуть від старого до нового",
                status: startMatches && endMatches && midDiffers ? .ok : .failed,
                detail: "початок = старий: \(startMatches ? "так" : "ні"), кінець = новий: \(endMatches ? "так" : "ні"), "
                    + "середина інша: \(midDiffers ? "так" : "ні")"))
        } else {
            checks.append(Check(area: area, name: "Кадри переходу йдуть від старого до нового",
                                status: .failed, detail: "слайди не намалювалися"))
        }

        // 5. Morph не падає й дає проміжний кадр.
        let morph = PPTXTransitionRenderer.morphFrame(from: two, to: three, in: document, progress: 0.5, size: size)
        checks.append(Check(area: area, name: "Morph малює проміжний кадр",
                            status: morph != nil ? .ok : .failed,
                            detail: morph != nil ? "кадр \(morph!.width)×\(morph!.height)" : "кадр не вийшов"))

        // 6. У залі: «Показати» слайд із переходом — кадри йдуть, а не одна картинка.
        checks.append(contentsOf: hallFrames(state: state, file: file))
        return checks
    }

    @MainActor
    private static func hallFrames(state: AppState, file: URL) -> [Check] {
        var checks: [Check] = []
        let workspace = NativeShowWorkspace.presentation
        let defaults = UserDefaults.standard
        let savedEffects = defaults.object(forKey: PresentationPlayer.effectsKey)
        let savedAuto = defaults.object(forKey: PresentationPlayer.autoAdvanceKey)
        defaults.set(true, forKey: PresentationPlayer.effectsKey)
        defaults.set(false, forKey: PresentationPlayer.autoAdvanceKey)
        let mode = state.mode, live = state.isLive
        defer {
            if let savedEffects { defaults.set(savedEffects, forKey: PresentationPlayer.effectsKey) }
            else { defaults.removeObject(forKey: PresentationPlayer.effectsKey) }
            if let savedAuto { defaults.set(savedAuto, forKey: PresentationPlayer.autoAdvanceKey) }
            else { defaults.removeObject(forKey: PresentationPlayer.autoAdvanceKey) }
            state.media.showStill(nil)
            workspace.model.close()
            state.mode = mode
            state.isLive = live
        }
        state.mode = .presentation
        workspace.model.close()
        workspace.model.open([file])
        workspace.selectPage(0)
        workspace.showCurrentPage()
        // Слайд 1 без власного переходу: одразу в залі, анімація чекає клацання.
        let firstStill = state.media.still
        checks.append(Check(area: area, name: "Слайд 1 у залі до першого клацання",
                            status: firstStill != nil ? .ok : .failed,
                            detail: firstStill != nil ? "у залі кадр" : "зал порожній"))

        // Клацання: крок анімації дає послідовність кадрів.
        var frames: [CGImage] = []
        var last: CGImage? = state.media.still
        _ = workspace.step(by: 1)
        let finish = Date().addingTimeInterval(1.5)
        while Date() < finish {
            RunLoop.current.run(mode: .default, before: Date().addingTimeInterval(0.01))
            if let still = state.media.still, still !== last { frames.append(still); last = still }
        }
        checks.append(Check(area: area, name: "Крок анімації йде кадрами в зал",
                            status: frames.count >= 5 ? .ok : .failed,
                            detail: "за крок у зал прийшло \(frames.count) кадрів (чекали не менше п'яти)"))
        if let first = firstStill, let final = state.media.still {
            checks.append(Check(area: area, name: "Після кроку кадр змінився",
                                status: pixelDifference(first, final) > 0.003 ? .ok : .failed,
                                detail: String(format: "різниця %.4f", pixelDifference(first, final))))
        }

        // Два кроки анімації вичерпано — наступне клацання веде на слайд 2 переходом.
        _ = workspace.step(by: 1)
        wait(untilTrue: { false }, seconds: 1.2)
        var transitionFrames: [CGImage] = []
        last = state.media.still
        _ = workspace.step(by: 1)
        let finish2 = Date().addingTimeInterval(1.2)
        while Date() < finish2 {
            RunLoop.current.run(mode: .default, before: Date().addingTimeInterval(0.01))
            if let still = state.media.still, still !== last { transitionFrames.append(still); last = still }
        }
        checks.append(Check(area: area, name: "Перехід на слайд 2 іде кадрами в зал",
                            status: transitionFrames.count >= 8 ? .ok : .failed,
                            detail: "кадрів переходу \(transitionFrames.count) (чекали не менше восьми, перехід 0,6 с)"))
        // Слайд 4: звук запускається сам, і зупиняється, коли зал забирають.
        workspace.selectPage(3)
        workspace.showCurrentPage()
        wait(untilTrue: { workspace.playingMediaCount > 0 }, seconds: 2)
        let playing = workspace.playingMediaCount
        checks.append(Check(area: area, name: "Вставлений звук грає сам на слайді",
                            status: playing == 1 ? .ok : .failed,
                            detail: "звуків, що грають: \(playing) (чекали 1)"))
        workspace.hideCurrentPage()
        let silent = workspace.playingMediaCount
        checks.append(Check(area: area, name: "«Сховати» зупиняє звук слайда",
                            status: silent == 0 ? .ok : .failed,
                            detail: "звуків, що грають після «Сховати»: \(silent)"))

        // Слайд 5: ролик іде кадрами у рамку слайда — зал бачить різні кадри, зелений канал росте.
        workspace.selectPage(4)
        workspace.showCurrentPage()
        var samples: [Int] = []
        var lastSeen: CGImage?
        let until = Date().addingTimeInterval(2.0)
        while Date() < until {
            RunLoop.current.run(mode: .default, before: Date().addingTimeInterval(0.02))
            guard let still = state.media.still, still !== lastSeen else { continue }
            lastSeen = still
            if let frame = readableFrame(still) {
                // Центр рамки ролика: там кадр ролика, зелений канал міняється від 0 до 230.
                samples.append(frame.pixel(x: frame.width / 2, y: frame.height / 2).green)
            }
        }
        let distinct = Set(samples).count
        let grew = (samples.max() ?? 0) > (samples.min() ?? 0) + 20
        checks.append(Check(area: area, name: "Ролик у слайді йде кадрами в зал",
                            status: samples.count >= 10 && grew ? .ok : .failed,
                            detail: "кадрів у залі \(samples.count), різних відтінків у рамці \(distinct), "
                                + "діапазон зеленого \(samples.min() ?? 0)…\(samples.max() ?? 0)"))
        workspace.hideCurrentPage()
        return checks
    }

    private struct Frame {
        let bytes: [UInt8]
        let width: Int
        let height: Int
        func pixel(x: Int, y: Int) -> (red: Int, green: Int, blue: Int) {
            let at = (y * width + x) * 4
            return (Int(bytes[at]), Int(bytes[at + 1]), Int(bytes[at + 2]))
        }
    }

    private static func readableFrame(_ image: CGImage) -> Frame? {
        let width = image.width, height = image.height
        var bytes = [UInt8](repeating: 0, count: width * height * 4)
        let info = CGImageAlphaInfo.premultipliedLast.rawValue
        guard let context = bytes.withUnsafeMutableBytes({ raw -> CGContext? in
            CGContext(data: raw.baseAddress, width: width, height: height, bitsPerComponent: 8,
                      bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: info)
        }) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        return Frame(bytes: bytes, width: width, height: height)
    }

    /// Тон 440 Гц, секунда, 16-бітний моно WAV.
    private static func makeTone(in folder: URL) -> Data? {
        let rate = 22_050, seconds = 1
        var samples = Data()
        for index in 0..<(rate * seconds) {
            let value = Int16(8_000 * sin(2 * Double.pi * 440 * Double(index) / Double(rate)))
            withUnsafeBytes(of: value.littleEndian) { samples.append(contentsOf: $0) }
        }
        var header = Data()
        func put32(_ v: UInt32) { withUnsafeBytes(of: v.littleEndian) { header.append(contentsOf: $0) } }
        func put16(_ v: UInt16) { withUnsafeBytes(of: v.littleEndian) { header.append(contentsOf: $0) } }
        header.append(contentsOf: Array("RIFF".utf8)); put32(UInt32(36 + samples.count))
        header.append(contentsOf: Array("WAVEfmt ".utf8)); put32(16); put16(1); put16(1)
        put32(UInt32(rate)); put32(UInt32(rate * 2)); put16(2); put16(16)
        header.append(contentsOf: Array("data".utf8)); put32(UInt32(samples.count))
        return header + samples
    }

    private static func effectsFixture(audio: Data, video: Data) -> [(name: String, data: Data, deflate: Bool)] {
        let rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
        let presentation = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <p:presentation xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="\(rel)" \
        xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
        <p:sldIdLst><p:sldId id="256" r:id="rId1"/><p:sldId id="257" r:id="rId2"/><p:sldId id="258" r:id="rId3"/><p:sldId id="259" r:id="rId4"/><p:sldId id="260" r:id="rId5"/></p:sldIdLst>
        <p:sldSz cx="12192000" cy="6858000"/></p:presentation>
        """
        let rels = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="\(rel)">
        <Relationship Id="rId1" Type="\(rel)/slide" Target="slides/slide1.xml"/>
        <Relationship Id="rId2" Type="\(rel)/slide" Target="slides/slide2.xml"/>
        <Relationship Id="rId3" Type="\(rel)/slide" Target="slides/slide3.xml"/>
        <Relationship Id="rId4" Type="\(rel)/slide" Target="slides/slide4.xml"/>
        <Relationship Id="rId5" Type="\(rel)/slide" Target="slides/slide5.xml"/>
        </Relationships>
        """
        let slide5Rels = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="\(rel)">
        <Relationship Id="rId8" Type="\(rel)/video" Target="../media/video.mov"/>
        </Relationships>
        """
        let slide1Rels = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="\(rel)">
        <Relationship Id="rId9" Type="\(rel)/audio" Target="../media/tone.wav"/>
        </Relationships>
        """
        let header = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <p:sld xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="\(rel)" \
        xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" \
        xmlns:p14="http://schemas.microsoft.com/office/powerpoint/2010/main" \
        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" \
        xmlns:p159="http://schemas.microsoft.com/office/powerpoint/2015/09/main"><p:cSld>
        """
        func box(_ id: Int, _ name: String, x: Int, y: Int, w: Int, h: Int, color: String) -> String {
            """
            <p:sp><p:nvSpPr><p:cNvPr id="\(id)" name="\(name)"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>
            <a:xfrm><a:off x="\(x)" y="\(y)"/><a:ext cx="\(w)" cy="\(h)"/></a:xfrm><a:prstGeom prst="rect"/>
            <a:solidFill><a:srgbClr val="\(color)"/></a:solidFill></p:spPr></p:sp>
            """
        }
        // Слайд 1: фон, два об'єкти з ефектами (fade за клацанням, виліт зліва за клацанням) і звук.
        let fade = """
        <p:par><p:cTn id="3" fill="hold"><p:stCondLst><p:cond delay="indefinite"/></p:stCondLst><p:childTnLst>
        <p:par><p:cTn id="4" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
        <p:par><p:cTn id="5" presetID="10" presetClass="entr" presetSubtype="0" fill="hold" nodeType="clickEffect">
        <p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
        <p:set><p:cBhvr><p:cTn id="6" dur="1" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst></p:cTn>
        <p:tgtEl><p:spTgt spid="4"/></p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr>
        <p:to><p:strVal val="visible"/></p:to></p:set>
        <p:animEffect transition="in" filter="fade"><p:cBhvr><p:cTn id="7" dur="500"/>
        <p:tgtEl><p:spTgt spid="4"/></p:tgtEl></p:cBhvr></p:animEffect>
        </p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par>
        """
        let fly = """
        <p:par><p:cTn id="8" fill="hold"><p:stCondLst><p:cond delay="indefinite"/></p:stCondLst><p:childTnLst>
        <p:par><p:cTn id="9" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
        <p:par><p:cTn id="10" presetID="2" presetClass="entr" presetSubtype="8" fill="hold" nodeType="clickEffect">
        <p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
        <p:set><p:cBhvr><p:cTn id="11" dur="1" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst></p:cTn>
        <p:tgtEl><p:spTgt spid="5"/></p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr>
        <p:to><p:strVal val="visible"/></p:to></p:set>
        <p:anim calcmode="lin" valueType="num"><p:cBhvr additive="base"><p:cTn id="12" dur="500" fill="hold"/>
        <p:tgtEl><p:spTgt spid="5"/></p:tgtEl><p:attrNameLst><p:attrName>ppt_x</p:attrName></p:attrNameLst></p:cBhvr>
        <p:tavLst><p:tav tm="0"><p:val><p:strVal val="0-#ppt_w/2"/></p:val></p:tav>
        <p:tav tm="100000"><p:val><p:strVal val="#ppt_x"/></p:val></p:tav></p:tavLst></p:anim>
        </p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par>
        """
        let media = """
        <p:audio><p:cMediaNode vol="50000" numSld="5" showWhenStopped="0"><p:cTn id="20" repeatCount="indefinite" \
        fill="hold" display="0"><p:stCondLst><p:cond delay="indefinite"/></p:stCondLst></p:cTn>
        <p:tgtEl><p:spTgt spid="6"/></p:tgtEl></p:cMediaNode></p:audio>
        """
        let audioShape = """
        <p:pic><p:nvPicPr><p:cNvPr id="6" name="звук"/><p:cNvPicPr/><p:nvPr><a:audioFile r:link="rId9"/>
        <p:extLst><p:ext uri="{DAA4B4D4-6D71-4841-9C94-3DE7FCFB9230}"><p14:media r:embed="rId9"/></p:ext></p:extLst></p:nvPr></p:nvPicPr>
        <p:blipFill/><p:spPr><a:xfrm><a:off x="100000" y="100000"/><a:ext cx="200000" cy="200000"/></a:xfrm></p:spPr></p:pic>
        """
        let one = header + """
        <p:bg><p:bgPr><a:solidFill><a:srgbClr val="203050"/></a:solidFill></p:bgPr></p:bg>
        <p:spTree>\(box(3, "Заголовок", x: 1219200, y: 500000, w: 9753600, h: 1200000, color: "FFFFFF"))
        \(box(4, "Текст", x: 1219200, y: 2300000, w: 9753600, h: 1400000, color: "FFC000"))
        \(box(5, "Виліт", x: 3000000, y: 4300000, w: 6000000, h: 1500000, color: "00B050"))
        </p:spTree></p:cSld>
        <p:timing><p:tnLst><p:par><p:cTn id="1" dur="indefinite" restart="never" nodeType="tmRoot"><p:childTnLst>
        <p:seq concurrent="1" nextAc="seek"><p:cTn id="2" dur="indefinite" nodeType="mainSeq"><p:childTnLst>
        \(fade)\(fly)</p:childTnLst></p:cTn></p:seq></p:childTnLst></p:cTn></p:par></p:tnLst></p:timing></p:sld>
        """
        // Слайд 4: звук грає сам, щойно слайд у залі (крок «автоматично» з командою playFrom).
        let play = """
        <p:par><p:cTn id="3" fill="hold"><p:stCondLst><p:cond delay="indefinite"/><p:cond evt="onBegin" delay="0"><p:tn val="2"/></p:cond></p:stCondLst><p:childTnLst>
        <p:par><p:cTn id="4" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
        <p:par><p:cTn id="5" presetID="1" presetClass="mediacall" presetSubtype="0" fill="hold" nodeType="afterEffect">
        <p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
        <p:cmd type="call" cmd="playFrom(0.0)"><p:cBhvr><p:cTn id="6" dur="1" fill="hold"/><p:tgtEl><p:spTgt spid="6"/></p:tgtEl></p:cBhvr></p:cmd>
        </p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par>
        """
        // Слайд 5: ролик у рамці посередині слайда, без афіші; запускається сам.
        let playVideo = play.replacingOccurrences(of: "spid=\"6\"", with: "spid=\"7\"")
        let videoShape = """
        <p:pic><p:nvPicPr><p:cNvPr id="7" name="ролик"/><p:cNvPicPr/><p:nvPr><a:videoFile r:link="rId8"/>
        <p:extLst><p:ext uri="{DAA4B4D4-6D71-4841-9C94-3DE7FCFB9230}"><p14:media r:embed="rId8"/></p:ext></p:extLst></p:nvPr></p:nvPicPr>
        <p:blipFill/><p:spPr><a:xfrm><a:off x="3048000" y="1714500"/><a:ext cx="6096000" cy="3429000"/></a:xfrm></p:spPr></p:pic>
        """
        let videoMedia = media.replacingOccurrences(of: "spid=\"6\"", with: "spid=\"7\"")
            .replacingOccurrences(of: "<p:audio>", with: "<p:video>").replacingOccurrences(of: "</p:audio>", with: "</p:video>")
        let five = header + """
        <p:bg><p:bgPr><a:solidFill><a:srgbClr val="000000"/></a:solidFill></p:bgPr></p:bg>
        <p:spTree>\(videoShape)</p:spTree></p:cSld>
        <p:timing><p:tnLst><p:par><p:cTn id="1" dur="indefinite" restart="never" nodeType="tmRoot"><p:childTnLst>
        <p:seq concurrent="1" nextAc="seek"><p:cTn id="2" dur="indefinite" nodeType="mainSeq"><p:childTnLst>
        \(playVideo)</p:childTnLst></p:cTn></p:seq>\(videoMedia)</p:childTnLst></p:cTn></p:par></p:tnLst></p:timing></p:sld>
        """
        let four = header + """
        <p:bg><p:bgPr><a:solidFill><a:srgbClr val="105030"/></a:solidFill></p:bgPr></p:bg>
        <p:spTree>\(box(3, "Заголовок", x: 1219200, y: 1500000, w: 9753600, h: 1500000, color: "FFFFFF"))
        \(audioShape)</p:spTree></p:cSld>
        <p:timing><p:tnLst><p:par><p:cTn id="1" dur="indefinite" restart="never" nodeType="tmRoot"><p:childTnLst>
        <p:seq concurrent="1" nextAc="seek"><p:cTn id="2" dur="indefinite" nodeType="mainSeq"><p:childTnLst>
        \(play)</p:childTnLst></p:cTn></p:seq>\(media)</p:childTnLst></p:cTn></p:par></p:tnLst></p:timing></p:sld>
        """
        // Слайд 2: перехід «виїзд знизу» (push dir="u"), 0,6 с.
        let two = header + """
        <p:bg><p:bgPr><a:solidFill><a:srgbClr val="702020"/></a:solidFill></p:bgPr></p:bg>
        <p:spTree>\(box(3, "Заголовок", x: 1219200, y: 1500000, w: 9753600, h: 1500000, color: "FFFFFF"))</p:spTree></p:cSld>
        <p:transition spd="med" p14:dur="600"><p:push dir="u"/></p:transition></p:sld>
        """
        // Слайд 3: morph у mc:AlternateContent.
        let three = header + """
        <p:bg><p:bgPr><a:solidFill><a:srgbClr val="702020"/></a:solidFill></p:bgPr></p:bg>
        <p:spTree>\(box(3, "Заголовок", x: 4000000, y: 3500000, w: 4000000, h: 2000000, color: "FFFFFF"))</p:spTree></p:cSld>
        <mc:AlternateContent><mc:Choice Requires="p159"><p:transition spd="slow" p14:dur="1000"><p159:morph option="byObject"/></p:transition></mc:Choice>
        <mc:Fallback><p:transition spd="slow"><p:fade/></p:transition></mc:Fallback></mc:AlternateContent></p:sld>
        """
        return [
            ("ppt/presentation.xml", Data(presentation.utf8), false),
            ("ppt/_rels/presentation.xml.rels", Data(rels.utf8), false),
            ("ppt/slides/slide1.xml", Data(one.utf8), false),
            ("ppt/slides/_rels/slide4.xml.rels", Data(slide1Rels.utf8), false),
            ("ppt/slides/slide2.xml", Data(two.utf8), false),
            ("ppt/slides/slide3.xml", Data(three.utf8), false),
            ("ppt/slides/slide4.xml", Data(four.utf8), false),
            ("ppt/slides/slide5.xml", Data(five.utf8), false),
            ("ppt/slides/_rels/slide5.xml.rels", Data(slide5Rels.utf8), false),
            ("ppt/media/video.mov", video, false),
            ("ppt/media/tone.wav", audio, false),
        ]
    }
}
