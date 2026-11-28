import AppKit
import AVFoundation
import VideoToolbox
import SlovoCore

/// Показ презентації з тим, що PowerPoint робить у часі: перехід між слайдами, анімація об'єктів за клацаннями,
/// вставлені звук і відео.
///
/// Зал отримує готові кадри тією самою дорогою, що й нерухома сторінка (`MediaPlayerModel.pushStillFrame`), тому
/// анімація одразу йде і на проектор, і в передпоказ, і в мережеву трансляцію — нових вікон і шарів немає.
/// Кадри малюються поза головним потоком, а якщо малювання не встигає, зайвий такт просто пропускається.
///
/// Усе вимикається одним перемикачем «Ефекти» біля слайд-шоу: тоді презентація показується нерухомими сторінками,
/// як раніше.
@MainActor
final class PresentationPlayer {

    static let effectsKey = "presentationEffects"
    static let autoAdvanceKey = "presentationAutoAdvance"

    static var effectsEnabled: Bool {
        UserDefaults.standard.object(forKey: effectsKey) as? Bool ?? true
    }
    static var autoAdvanceEnabled: Bool {
        UserDefaults.standard.object(forKey: autoAdvanceKey) as? Bool ?? true
    }

    private weak var media: MediaPlayerModel?
    /// Автоперехід за таймером слайда: просить воркспейс гортнути.
    var onAdvanceRequest: (() -> Void)?

    init(media: MediaPlayerModel) { self.media = media }

    // MARK: - Що в залі

    private var document: PPTXDocument?
    private var slideIndex = 0
    private var completed = 0
    private var title = ""
    private var size = CGSize(width: 1920, height: 1080)
    /// Останній кадр, який віддали залу: якщо там уже щось інше, анімація зупиняється.
    private var lastDelivered: CGImage?
    private var lastSlide: (document: PPTXDocument, index: Int)?

    private var slide: PPTXDocument.Slide? {
        guard let document, document.slides.indices.contains(slideIndex) else { return nil }
        return document.slides[slideIndex]
    }

    /// Скільки вставлених звуків і роликів грає зараз — для самоперевірки.
    var playingMediaCount: Int { embedded.values.filter { $0.isPlaying }.count }

    /// Чи стоїть у залі те, що віддав цей програвач.
    var isHoldingHall: Bool {
        guard let media, let lastDelivered, let still = media.still else { return false }
        return still === lastDelivered
    }

    /// Чи слайду потрібен програвач: перехід, кроки анімації чи вставлене медіа.
    static func wantsPlayback(_ slide: PPTXDocument.Slide) -> Bool {
        guard effectsEnabled else { return false }
        if !slide.transition.isInstant { return true }
        if !slide.timeline.steps.isEmpty { return true }
        // Слайд лише з автопереходом за часом: сам він нічого не малює, але гортатися за таймером має.
        if autoAdvanceEnabled, slide.transition.advanceAfter != nil { return true }
        return slide.shapes.contains { $0.media != nil }
    }

    // MARK: - Показати слайд

    /// `fromBack` — на слайд повернулися стрілкою «назад»: PowerPoint показує його вже зібраним, а не з початку
    /// анімації, і без свого переходу (той грає лише вперед).
    func present(document: PPTXDocument, slideIndex: Int, title: String, fromBack: Bool = false) {
        guard document.slides.indices.contains(slideIndex), let media else { return }
        let previousHall = media.still
        let previousSlide = isHoldingHall ? lastSlide : nil
        let previousCompleted = completed
        let previousState: PPTXPlaybackState? = previousSlide.flatMap { ref in
            ref.document.slides.indices.contains(ref.index)
                ? ref.document.slides[ref.index].timeline.state(of: ref.document.slides[ref.index],
                                                                 completed: previousCompleted)
                : nil
        }

        cancelJob()
        retireMediaForNewSlide()
        self.document = document
        self.slideIndex = slideIndex
        let slide = document.slides[slideIndex]
        self.completed = fromBack ? slide.timeline.steps.count : 0
        self.title = title
        let height = 1080.0
        size = CGSize(width: (height * document.canvasSize.width / max(document.canvasSize.height, 1)).rounded(),
                      height: height)
        lastSlide = (document, slideIndex)

        guard let target = renderStatic(completed: completed) else { return }
        let transition = fromBack ? PPTXTransition.cut : slide.transition

        if let previousHall, !transition.isInstant {
            lastDelivered = previousHall
            // Старий кадр — той, що зараз у залі; для morph беремо ще й сам попередній слайд цього ж файлу.
            var morphFrom: (slide: PPTXDocument.Slide, state: PPTXPlaybackState?)?
            if transition.kind == .morph, let previousSlide, previousSlide.document === document,
               document.slides.indices.contains(previousSlide.index) {
                morphFrom = (document.slides[previousSlide.index], previousState)
            }
            let size = self.size
            var effective = transition
            if transition.kind == .morph, morphFrom == nil {
                effective.kind = .fade
            }
            let nextState = slide.timeline.state(of: slide, completed: 0)
            start(job: Job(kind: .transition, duration: max(0.05, transition.duration)),
                  render: { _, progress, _ in
                      if let morphFrom {
                          return PPTXTransitionRenderer.morphFrame(
                            from: morphFrom.slide, to: slide, in: document, progress: progress, size: size,
                            oldState: morphFrom.state, newState: nextState)
                      }
                      return PPTXTransitionRenderer.frame(from: previousHall, to: target, transition: effective,
                                                          progress: PPTXTransitionRenderer.eased(progress), size: size)
                  },
                  finish: { [weak self] in self?.afterTransition(target: target) })
        } else {
            // Без власного переходу в слайда зал міняє сторінку так, як налаштовано в програмі.
            media.showStill(target, title: title)
            lastDelivered = media.still
            afterTransition(target: nil)
        }
    }

    private func afterTransition(target: CGImage?) {
        if let target, let media {
            media.showStill(target, title: title, animated: false)
            lastDelivered = media.still
        }
        guard let slide else { return }
        if completed == 0, let first = slide.timeline.steps.first, first.automatic {
            runStep(0)
        } else {
            settleIdle()
        }
    }

    // MARK: - Клацання

    /// «Далі»: з'їсти крок анімації. `false` — кроків не лишилось, час на наступний слайд.
    func advance() -> Bool {
        guard document != nil, isHoldingHall || job != nil else { return false }
        // Стеження за роликом — не анімація: клацання його не з'їдає.
        if let running = job, !running.isWatch {
            skipJob(running)
            return true
        }
        guard let slide, completed < slide.timeline.steps.count else { return false }
        runStep(completed)
        return true
    }

    /// «Назад»: зняти останній крок анімації. `false` — кроків немає, треба на попередній слайд.
    func retreat() -> Bool {
        guard document != nil, isHoldingHall || job != nil else { return false }
        if let running = job, !running.isWatch {
            cancelJob()
            deliverStatic()
            return true
        }
        guard completed > 0 else { return false }
        completed -= 1
        deliverStatic()
        scheduleAutoAdvance()
        return true
    }

    /// Усе зупинити: зал очищено чи там інше.
    func stop() {
        cancelJob()
        for item in embedded.values { item.stop() }
        embedded.removeAll()
        watchdog?.invalidate()
        watchdog = nil
        advanceTimer?.invalidate()
        advanceTimer = nil
        document = nil
        lastDelivered = nil
        lastSlide = nil
    }

    // MARK: - Кроки анімації

    private func runStep(_ index: Int) {
        guard let slide, slide.timeline.steps.indices.contains(index) else { settleIdle(); return }
        advanceTimer?.invalidate()
        let step = slide.timeline.steps[index]
        var job = Job(kind: .step(index), duration: max(0.01, step.duration))
        job.pendingCommands = step.behaviors.enumerated().compactMap { offset, behavior in
            if case .media(let command) = behavior.action { return (offset, behavior.begin, behavior.target.shapeID, command) }
            return nil
        }
        let document = self.document!
        let size = self.size
        start(job: job,
              render: { time, _, overlays in
                  let state = slide.timeline.state(of: slide, completed: index, active: (index, time))
                  return PPTXRenderer.image(of: slide, in: document, size: size, state: state, overlays: overlays)
              },
              finish: { [weak self] in
                  guard let self else { return }
                  self.completed = index + 1
                  self.deliverStatic()
                  self.settleIdle()
              })
    }

    /// Після всіх дій: чекаємо клацання, але стежимо за відео й таймером автопереходу.
    private func settleIdle() {
        scheduleAutoAdvance()
        if embedded.values.contains(where: { $0.isPlaying && $0.hasVideo }), let document, let slide {
            let size = self.size
            let state = slide.timeline.state(of: slide, completed: completed)
            start(job: Job(kind: .watch, duration: .infinity),
                  render: { _, _, overlays in
                      PPTXRenderer.image(of: slide, in: document, size: size, state: state, overlays: overlays)
                  },
                  finish: {})
        } else {
            startWatchdogIfNeeded()
        }
    }

    private func scheduleAutoAdvance() {
        advanceTimer?.invalidate()
        advanceTimer = nil
        guard Self.autoAdvanceEnabled, let seconds = slide?.transition.advanceAfter else { return }
        advanceTimer = Timer.scheduledTimer(withTimeInterval: max(0.05, seconds), repeats: false) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, self.isHoldingHall else { return }
                // Клацання, а не просто наступний слайд: крок анімації, що лишився, теж іде.
                self.onAdvanceRequest?()
            }
        }
    }

    // MARK: - Рушій кадрів

    private struct Job {
        enum Kind { case transition, step(Int), watch }
        var kind: Kind
        var duration: TimeInterval
        var started: TimeInterval = 0
        var pendingCommands: [(index: Int, begin: Double, shapeID: Int, command: String)] = []
        var isWatch: Bool { if case .watch = kind { return true } else { return false } }
    }

    private var job: Job?
    private var jobRender: ((_ time: Double, _ progress: Double, _ overlays: [Int: CGImage]) -> CGImage?)?
    private var jobFinish: (() -> Void)?
    private var timer: Timer?
    private var generation = 0
    private var rendering = false
    private let renderQueue = DispatchQueue(label: "ua.church.slovo.presentation-frames", qos: .userInteractive)
    private var advanceTimer: Timer?
    private var watchdog: Timer?

    private func start(job newJob: Job,
                        render: @escaping (_ time: Double, _ progress: Double, _ overlays: [Int: CGImage]) -> CGImage?,
                        finish: @escaping () -> Void) {
        cancelJob()
        var next = newJob
        next.started = CACurrentMediaTime()
        job = next
        jobRender = render
        jobFinish = finish
        generation += 1
        let ticker = Timer(timeInterval: 1.0 / 30.0, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
        RunLoop.main.add(ticker, forMode: .common)
        timer = ticker
        tick()
    }

    private func cancelJob() {
        timer?.invalidate()
        timer = nil
        job = nil
        jobRender = nil
        jobFinish = nil
        generation += 1
        rendering = false
    }

    private func tick() {
        guard var current = job, let render = jobRender else { return }
        // Зал став чужим — гасимо все.
        guard let still = media?.still else { stop(); return }
        if let lastDelivered, still !== lastDelivered { stop(); return }
        guard !rendering else { return }
        let now = CACurrentMediaTime()
        let time = now - current.started
        let progress = current.duration.isFinite ? min(1, time / current.duration) : 0

        // Команди звуку й відео, чий час настав.
        if !current.pendingCommands.isEmpty {
            var left: [(index: Int, begin: Double, shapeID: Int, command: String)] = []
            for command in current.pendingCommands {
                if command.begin <= time { run(command: command.command, shapeID: command.shapeID) } else { left.append(command) }
            }
            current.pendingCommands = left
            job = current
        }

        var overlays: [Int: CGImage] = [:]
        for (id, item) in embedded where item.hasVideo {
            if let frame = item.currentFrame() { overlays[id] = frame }
        }
        rendering = true
        let id = generation
        let finishing = progress >= 1
        renderQueue.async { [weak self] in
            let image = render(time, progress, overlays)
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    guard let self, self.generation == id else { return }
                    self.rendering = false
                    if let image { self.deliver(image) }
                    if finishing {
                        let done = self.jobFinish
                        self.cancelJob()
                        done?()
                    } else if case .watch = current.kind, !(self.embedded.values.contains { $0.isPlaying && $0.hasVideo }) {
                        self.cancelJob()
                        self.settleIdle()
                    }
                }
            }
        }
    }

    private func skipJob(_ running: Job) {
        // Клацання під час анімації доводить її до кінця одразу.
        let done = jobFinish
        cancelJob()
        switch running.kind {
        case .transition, .step:
            done?()
        case .watch:
            break
        }
    }

    private func deliver(_ image: CGImage) {
        media?.pushStillFrame(image)
        lastDelivered = media?.still
    }

    // MARK: - Статичний кадр

    private func renderStatic(completed count: Int, overlays: [Int: CGImage] = [:]) -> CGImage? {
        guard let document, let slide else { return nil }
        let state = slide.timeline.state(of: slide, completed: count)
        return PPTXRenderer.image(of: slide, in: document, size: size, state: state, overlays: overlays)
    }

    private func deliverStatic() {
        var overlays: [Int: CGImage] = [:]
        for (id, item) in embedded where item.hasVideo {
            if let frame = item.currentFrame() { overlays[id] = frame }
        }
        if let image = renderStatic(completed: completed, overlays: overlays) { deliver(image) }
    }

    // MARK: - Звук і відео

    private var embedded: [Int: EmbeddedMedia] = [:]

    private func run(command raw: String, shapeID: Int) {
        guard let document, let slide else { return }
        let command = raw.trimmingCharacters(in: .whitespaces)
        let name = command.split(separator: "(").first.map(String.init) ?? command
        var offset = 0.0
        if let open = command.firstIndex(of: "("), let close = command.firstIndex(of: ")") {
            offset = Double(command[command.index(after: open)..<close]) ?? 0
        }
        if name == "stopAll" {
            for item in embedded.values { item.stop() }
            return
        }
        if let item = embedded[shapeID] {
            apply(name: name, offset: offset, to: item)
            return
        }
        // Номери фігур зразка й розмітки з номерами слайда не пов'язані — прикраси не беремо.
        guard let shape = slide.shapes.first(where: { $0.id == shapeID && !$0.isDecoration }), let info = shape.media,
              let part = info.part, let data = document.mediaData(part: part),
              let item = EmbeddedMedia(data: data, part: part, info: info,
                                       node: slide.timeline.media.first { $0.shapeID == shapeID },
                                       deviceUID: media?.audioDeviceUID, masterVolume: media.map { $0.isMuted ? 0 : $0.volume } ?? 1)
        else { return }
        embedded[shapeID] = item
        apply(name: name, offset: offset, to: item)
    }

    private func apply(name: String, offset: Double, to item: EmbeddedMedia) {
        switch name {
        case "playFrom": item.play(from: offset)
        case "play", "resume": item.resume()
        case "pause": item.pause()
        case "togglePause": item.togglePause()
        case "stop": item.stop()
        default: break
        }
    }

    /// Новий слайд: звук із `numSld > 1` грає далі, решта замовкає.
    private func retireMediaForNewSlide() {
        for (id, item) in embedded {
            item.slidesLeft -= 1
            if item.slidesLeft <= 0 || item.hasVideo {
                item.stop()
                embedded[id] = nil
            }
        }
    }

    private func startWatchdogIfNeeded() {
        guard watchdog == nil, !embedded.isEmpty else { return }
        watchdog = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                if !self.isHoldingHall { self.stop() }
            }
        }
    }
}

// MARK: - Одне вставлене медіа

/// Звук чи ролик зі слайда: свій AVPlayer, кадри для відео — через `AVPlayerItemVideoOutput`.
@MainActor
final class EmbeddedMedia {
    private let player: AVPlayer
    private let output: AVPlayerItemVideoOutput?
    private let file: URL
    private let info: PPTXDocument.Media
    private let node: PPTXTimeline.MediaNode?
    private let masterVolume: Double
    var slidesLeft: Int
    let hasVideo: Bool
    private var endObserver: NSObjectProtocol?
    private var ramp: Timer?

    init?(data: Data, part: String, info: PPTXDocument.Media, node: PPTXTimeline.MediaNode?,
          deviceUID: String?, masterVolume: Double) {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("slovo-pptx-media", isDirectory: true)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        // Одне ім'я в різних файлах бути може («media1.mp3»), тож до нього — розмір і відбиток початку даних.
        var fingerprint = 5381
        for byte in data.prefix(65_536) { fingerprint = (fingerprint &* 33) &+ Int(byte) }
        let name = "\(data.count)-\(abs(fingerprint))-" + (part as NSString).lastPathComponent
        let url = folder.appendingPathComponent(name)
        if !FileManager.default.fileExists(atPath: url.path) {
            guard (try? data.write(to: url)) != nil else { return nil }
        }
        file = url
        self.info = info
        self.node = node
        self.masterVolume = masterVolume
        hasVideo = info.kind == .video
        slidesLeft = max(1, node?.slides ?? 1)
        let item = AVPlayerItem(url: url)
        if let end = info.trimEnd, end > 0 { item.forwardPlaybackEndTime = CMTime(seconds: end, preferredTimescale: 600) }
        if info.kind == .video {
            let attributes: [String: Any] = [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA]
            let videoOutput = AVPlayerItemVideoOutput(pixelBufferAttributes: attributes)
            item.add(videoOutput)
            output = videoOutput
        } else {
            output = nil
        }
        player = AVPlayer(playerItem: item)
        player.audioOutputDeviceUniqueID = deviceUID
        player.volume = Float((node?.volume ?? 1) * masterVolume)
        player.isMuted = node?.muted ?? false
        player.actionAtItemEnd = .pause
        endObserver = NotificationCenter.default.addObserver(
            forName: .AVPlayerItemDidPlayToEndTime, object: item, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                if self.node?.loops == true {
                    self.player.seek(to: CMTime(seconds: self.info.trimStart, preferredTimescale: 600))
                    self.player.play()
                }
            }
        }
    }

    deinit {
        if let endObserver { NotificationCenter.default.removeObserver(endObserver) }
    }

    var isPlaying: Bool { player.timeControlStatus != .paused }

    func play(from seconds: Double) {
        let start = max(0, info.trimStart + seconds)
        player.seek(to: CMTime(seconds: start, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
        resume()
        // Плавне наростання звуку (`p14:fade in`).
        if info.fadeIn > 0.01 {
            let target = Float((node?.volume ?? 1) * masterVolume)
            player.volume = 0
            let began = CACurrentMediaTime()
            ramp?.invalidate()
            ramp = Timer.scheduledTimer(withTimeInterval: 0.05, repeats: true) { [weak self] timer in
                MainActor.assumeIsolated {
                    guard let self else { timer.invalidate(); return }
                    let k = min(1, (CACurrentMediaTime() - began) / self.info.fadeIn)
                    self.player.volume = target * Float(k)
                    if k >= 1 { timer.invalidate(); self.ramp = nil }
                }
            }
        }
    }

    func resume() { player.play() }
    func pause() { player.pause() }
    func togglePause() { if player.rate == 0 { player.play() } else { player.pause() } }

    func stop() {
        ramp?.invalidate()
        ramp = nil
        player.pause()
        player.replaceCurrentItem(with: nil)
    }

    /// Поточний кадр ролика.
    func currentFrame() -> CGImage? {
        guard let output else { return nil }
        let time = output.itemTime(forHostTime: CACurrentMediaTime())
        if let buffer = output.copyPixelBuffer(forItemTime: time, itemTimeForDisplay: nil) {
            var image: CGImage?
            VTCreateCGImageFromCVPixelBuffer(buffer, options: nil, imageOut: &image)
            if let image { lastFrame = image }
        }
        return lastFrame
    }

    private var lastFrame: CGImage?
}
