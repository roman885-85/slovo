import Foundation
import CoreGraphics
import CoreImage
import Metal

/// Картинка, готова до кадрів: CoreGraphics-картинка і (раз завантажена) її текстура у відеопам'яті.
public final class PPTXPrepared {
    public let image: CGImage
    fileprivate var gpu: CIImage?
    public init(_ image: CGImage) { self.image = image }
}

/// Одна картинка на кадрі: де вона лежить (точки кадру, Y вниз), як її зсунуто, повернуто й масштабовано
/// (перетворення в тих самих точках, поверх місця) і з якою прозорістю.
public struct PPTXFrameOp {
    public var image: PPTXPrepared
    public var bounds: CGRect
    public var transform: CGAffineTransform = .identity
    public var alpha: Double = 1
    public init(image: PPTXPrepared, bounds: CGRect, transform: CGAffineTransform = .identity, alpha: Double = 1) {
        self.image = image
        self.bounds = bounds
        self.transform = transform
        self.alpha = alpha
    }
}

/// Складання кадру з готових картинок. На відеокарті (Core Image на Metal) — 15–20 мс на кадр 1920×1080 хоч із
/// п'ятнадцятьма картинками на весь кадр; CoreGraphics на процесорі ту саму роботу робить за 100–400 мс (прозорість і
/// зсув на півточки кожної картинки там перераховуються піксель за пікселем). Без відеокарти — CoreGraphics.
public enum PPTXFrameAssembler {

    /// Чи складати на відеокарті. Самоперевірка вмикає й вимикає, щоб звірити обидва шляхи.
    nonisolated(unsafe) public static var useGPU = true

    public static func render(_ ops: [PPTXFrameOp], size: CGSize) -> CGImage? {
        if useGPU, let gpu = PPTXGPUCanvas.shared, let image = gpu.render(ops, size: size) { return image }
        return renderCPU(ops, size: size)
    }

    /// Завантажити картинки у відеокарту заздалегідь: перший кадр анімації тоді не чекає на них.
    public static func warmUp(_ images: [PPTXPrepared]) {
        guard useGPU, let gpu = PPTXGPUCanvas.shared else { return }
        gpu.warmUp(images)
    }

    /// Те саме на процесорі — запасний шлях і зразок для перевірки.
    public static func renderCPU(_ ops: [PPTXFrameOp], size: CGSize) -> CGImage? {
        guard let context = PPTXRenderer.canvas(size) else { return nil }
        for op in ops where op.alpha > 0.001 {
            context.saveGState()
            if !op.transform.isIdentity { context.concatenate(op.transform) }
            if op.alpha < 0.999 { context.setAlpha(CGFloat(op.alpha)) }
            PPTXRenderer.drawUpright(op.image.image, in: op.bounds, context: context)
            context.restoreGState()
        }
        return context.makeImage()
    }
}

/// Відеокарта для кадрів презентації: Core Image на Metal, без керування кольором (як CoreGraphics у кадрі залу:
/// числа пікселів не перераховуються, змішування — у тих самих числах).
final class PPTXGPUCanvas {
    nonisolated(unsafe) static let shared: PPTXGPUCanvas? = PPTXGPUCanvas()

    private let device: MTLDevice
    private let queue: MTLCommandQueue
    private let context: CIContext
    private let lock = NSLock()
    private var output: MTLTexture?

    private init?() {
        guard let device = MTLCreateSystemDefaultDevice(), let queue = device.makeCommandQueue() else { return nil }
        self.device = device
        self.queue = queue
        context = CIContext(mtlDevice: device, options: [
            .workingColorSpace: NSNull(), .outputColorSpace: NSNull(),
            .cacheIntermediates: false, .name: "slovo-presentation",
        ])
    }

    /// Текстура картинки — раз на картинку (перший кадр, де вона є).
    private func upload(_ prepared: PPTXPrepared) -> CIImage? {
        if let ready = prepared.gpu { return ready }
        let image = prepared.image
        let width = image.width, height = image.height
        guard width > 0, height > 0 else { return nil }
        // Байти в тому самому порядку, що й полотно кадру (BGRA, альфа помножена); інша картинка — перемальовуємо.
        var bytes: Data?
        var rowBytes = image.bytesPerRow
        let wanted = CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        if image.bitsPerPixel == 32, image.bitmapInfo.rawValue == wanted, let data = image.dataProvider?.data {
            bytes = data as Data
        } else if let canvas = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                         bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                         bitmapInfo: wanted), let data = canvas.data {
            canvas.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
            rowBytes = canvas.bytesPerRow
            bytes = Data(bytes: data, count: rowBytes * height)
        }
        guard let bytes else { return nil }
        let descriptor = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: width,
                                                                  height: height, mipmapped: false)
        descriptor.usage = [.shaderRead]
        descriptor.storageMode = .managed
        guard let texture = device.makeTexture(descriptor: descriptor) else { return nil }
        bytes.withUnsafeBytes { raw in
            if let base = raw.baseAddress {
                texture.replace(region: MTLRegionMake2D(0, 0, width, height), mipmapLevel: 0,
                                withBytes: base, bytesPerRow: rowBytes)
            }
        }
        // Усе складання на відеокарті — у «рядках»: рядок 0 текстури — верх картинки і верх кадру (Y вниз, як полотно
        // кадру), тож нічого не перевертаємо ні тут, ні при читанні готового кадру.
        guard let ready = CIImage(mtlTexture: texture, options: [.colorSpace: NSNull()]) else { return nil }
        prepared.gpu = ready
        return ready
    }

    func warmUp(_ images: [PPTXPrepared]) {
        lock.lock()
        defer { lock.unlock() }
        for image in images { _ = upload(image) }
    }

    func render(_ ops: [PPTXFrameOp], size: CGSize) -> CGImage? {
        let width = Int(size.width.rounded()), height = Int(size.height.rounded())
        guard width > 0, height > 0 else { return nil }
        lock.lock()
        defer { lock.unlock() }
        var picture = CIImage(color: CIColor(red: 0, green: 0, blue: 0, alpha: 0))
            .cropped(to: CGRect(x: 0, y: 0, width: width, height: height))
        for op in ops where op.alpha > 0.001 {
            guard let source = upload(op.image) else { continue }
            let h = CGFloat(op.image.image.height)
            let w = CGFloat(op.image.image.width)
            // Картинка (свій розмір) → її місце на кадрі (розмір bounds) → рух анімації.
            let local = CGAffineTransform(a: op.bounds.width / w, b: 0, c: 0, d: op.bounds.height / h,
                                          tx: op.bounds.minX, ty: op.bounds.minY)
            var placed = source.transformed(by: local.concatenating(op.transform))
            if op.alpha < 0.999 {
                // Фільтр кольору працює з кольором без помноженої альфи — міняємо лише альфу.
                placed = placed.applyingFilter("CIColorMatrix", parameters: [
                    "inputAVector": CIVector(x: 0, y: 0, z: 0, w: CGFloat(op.alpha)),
                ])
            }
            picture = placed.composited(over: picture)
        }

        if output == nil || output!.width != width || output!.height != height {
            let descriptor = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: width,
                                                                      height: height, mipmapped: false)
            descriptor.usage = [.shaderWrite, .shaderRead, .renderTarget]
            descriptor.storageMode = .managed
            output = device.makeTexture(descriptor: descriptor)
        }
        guard let target = output, let buffer = queue.makeCommandBuffer() else { return nil }
        context.render(picture, to: target, commandBuffer: buffer,
                       bounds: CGRect(x: 0, y: 0, width: width, height: height),
                       colorSpace: CGColorSpaceCreateDeviceRGB())
        if let blit = buffer.makeBlitCommandEncoder() {
            blit.synchronize(resource: target)
            blit.endEncoding()
        }
        buffer.commit()
        buffer.waitUntilCompleted()
        guard buffer.status == .completed,
              let canvas = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                     bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                     bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue
                                        | CGBitmapInfo.byteOrder32Little.rawValue),
              let data = canvas.data else { return nil }
        let row = canvas.bytesPerRow
        target.getBytes(data, bytesPerRow: row, from: MTLRegionMake2D(0, 0, width, height), mipmapLevel: 0)
        return canvas.makeImage()
    }
}
