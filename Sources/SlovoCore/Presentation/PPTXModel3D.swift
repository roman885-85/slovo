import Foundation
import CoreGraphics
import ImageIO

/// Тривимірна модель PowerPoint (`am3d:model3d`, «3D-моделі» з PowerPoint 2019 і 365). Геометрія, матеріали
/// і текстури — з GLB-файла в архіві; камера, положення, освітлення — з XML слайда. Малюється програмно: z-буфер,
/// Ламберт від точкових джерел і фонове світло, як у PowerPoint.
///
/// Перевірено на «3D animation example» (Microsoft, Scripts/morph): силует збігається з картинкою PowerPoint
/// на 99,8–99,9 % (IoU) для всіх чотирьох положень; колір — у межах 0,1 від шкали 0…1.
public struct Model3D {
    /// Частина GLB в архіві (`ppt/media/model3d1.glb`).
    public var part: String
    /// Поворот Ейлера в радіанах, по осях X, Y, Z. Застосовується як Rz·Ry·Rx: спершу поворот навколо X.
    public var rotation: SIMD3<Double>
    /// Зсув до масштабу й повороту (`trans/preTrans`), EMU.
    public var preTrans: SIMD3<Double>
    /// Зсув після повороту (`trans/postTrans`), EMU.
    public var postTrans: SIMD3<Double>
    /// Множник одиниць моделі в EMU: `meterPerModelUnit` (метрів на одиницю) × 36 000 000 EMU на метр.
    public var unitScale: Double
    /// Масштаб по осях (`trans/scale`), за умовчанням одиниці.
    public var axisScale: SIMD3<Double>
    /// Сторона квадрата, на який камера проєктує модель (`objViewport/viewportSz`), EMU. Квадрат центровано в рамці.
    public var viewport: Double
    /// Відстань камери від початку координат (`camera/pos`), EMU, і поле зору за вертикаллю, градуси.
    public var eyeDistance: Double
    public var fovDegrees: Double
    /// Фонове світло (`ambientLight`), 0…1.
    public var ambient: Double
    /// Точкові джерела у системі сцени (EMU), колір 0…1, інтенсивність.
    public var lights: [Light]

    public struct Light {
        public var position: SIMD3<Double>
        public var color: SIMD3<Double>
        public var intensity: Double
    }
}

/// Розібраний GLB: вершини у системі glTF (після матриць вузлів), нормалі, координати текстури, матеріали, текстури.
public final class Model3DAsset {
    public struct Texture {
        public let width: Int
        public let height: Int
        /// RGB по рядках зверху вниз, по три байти на піксель.
        public let rgb: [UInt8]
    }

    public struct Material {
        /// Номер текстури в `textures` або -1, якщо колір суцільний.
        public var texture: Int
        public var color: SIMD3<Double>
    }

    var positions: [SIMD3<Double>] = []
    var normals: [SIMD3<Double>] = []
    var uvs: [SIMD2<Double>] = []
    /// По три індекси на трикутник.
    var indices: [Int] = []
    /// Матеріал кожного трикутника.
    var triangleMaterial: [Int] = []
    var materials: [Material] = []
    var textures: [Texture] = []
    /// Усі текстури одним масивом RGB (для швидкого доступу в растеризації), і зсув кожної в ньому.
    var atlas: [UInt8] = []
    var textureOffsets: [Int] = []

    /// Розбирає GLB 2.0. `nil`, якщо файл пошкоджено або це не GLB.
    public static func load(_ data: Data) -> Model3DAsset? {
        guard data.count >= 20, data.prefix(4) == Data("glTF".utf8) else { return nil }
        let jsonLength = Int(uint32(data, at: 12))
        let jsonStart = 20, jsonEnd = jsonStart + jsonLength
        guard jsonEnd <= data.count,
              let json = try? JSONSerialization.jsonObject(with: data.subdata(in: jsonStart..<jsonEnd)) as? [String: Any]
        else { return nil }
        var bin = Data()
        let binStart = jsonEnd
        if binStart + 8 <= data.count {
            let binLength = Int(uint32(data, at: binStart))
            let start = binStart + 8
            if start + binLength <= data.count { bin = data.subdata(in: start..<(start + binLength)) }
        }
        let reader = GLBReader(json: json, bin: bin)
        return reader.asset()
    }

    static func uint32(_ data: Data, at offset: Int) -> UInt32 {
        data.withUnsafeBytes { $0.loadUnaligned(fromByteOffset: offset, as: UInt32.self) }
    }
}

/// Читання GLB: доступи (accessors), буфери, вузли сцени, матеріали, текстури.
private struct GLBReader {
    let json: [String: Any]
    let bin: Data

    private var accessors: [[String: Any]] { json["accessors"] as? [[String: Any]] ?? [] }
    private var views: [[String: Any]] { json["bufferViews"] as? [[String: Any]] ?? [] }
    private var nodes: [[String: Any]] { json["nodes"] as? [[String: Any]] ?? [] }
    private var meshes: [[String: Any]] { json["meshes"] as? [[String: Any]] ?? [] }
    private var materialsJSON: [[String: Any]] { json["materials"] as? [[String: Any]] ?? [] }
    private var texturesJSON: [[String: Any]] { json["textures"] as? [[String: Any]] ?? [] }
    private var imagesJSON: [[String: Any]] { json["images"] as? [[String: Any]] ?? [] }

    /// Байти доступу: буфер подання + зсув доступу, крок і розмір елемента.
    private func bytes(of accessorIndex: Int) -> (base: Int, stride: Int, count: Int, type: Int)? {
        guard accessors.indices.contains(accessorIndex) else { return nil }
        let accessor = accessors[accessorIndex]
        guard let count = accessor["count"] as? Int, let componentType = accessor["componentType"] as? Int,
              let viewIndex = accessor["bufferView"] as? Int, views.indices.contains(viewIndex) else { return nil }
        let view = views[viewIndex]
        let viewOffset = view["byteOffset"] as? Int ?? 0
        let accessorOffset = accessor["byteOffset"] as? Int ?? 0
        let components: Int
        switch accessor["type"] as? String ?? "SCALAR" {
        case "VEC2": components = 2
        case "VEC3": components = 3
        case "VEC4": components = 4
        default: components = 1
        }
        let size = componentType == 5121 ? 1 : (componentType == 5123 ? 2 : 4)
        let stride = view["byteStride"] as? Int ?? size * components
        return (viewOffset + accessorOffset, stride, count, componentType * 10 + components)
    }

    private func floats(_ accessorIndex: Int, components: Int) -> [Double]? {
        guard let info = bytes(of: accessorIndex), info.type % 10 == components else { return nil }
        var out = [Double]()
        out.reserveCapacity(info.count * components)
        bin.withUnsafeBytes { raw in
            for i in 0..<info.count {
                let base = info.base + i * info.stride
                for c in 0..<components {
                    out.append(Double(raw.loadUnaligned(fromByteOffset: base + 4 * c, as: Float.self)))
                }
            }
        }
        return out
    }

    private func indices(_ accessorIndex: Int) -> [Int]? {
        guard let info = bytes(of: accessorIndex) else { return nil }
        let componentType = info.type / 10
        var out = [Int]()
        out.reserveCapacity(info.count)
        bin.withUnsafeBytes { raw in
            for i in 0..<info.count {
                let base = info.base + i * info.stride
                switch componentType {
                case 5121: out.append(Int(raw.loadUnaligned(fromByteOffset: base, as: UInt8.self)))
                case 5123: out.append(Int(raw.loadUnaligned(fromByteOffset: base, as: UInt16.self)))
                default: out.append(Int(raw.loadUnaligned(fromByteOffset: base, as: UInt32.self)))
                }
            }
        }
        return out
    }

    private func decodeTexture(_ textureIndex: Int) -> Model3DAsset.Texture? {
        guard texturesJSON.indices.contains(textureIndex),
              let source = texturesJSON[textureIndex]["source"] as? Int, imagesJSON.indices.contains(source),
              let viewIndex = imagesJSON[source]["bufferView"] as? Int, views.indices.contains(viewIndex) else { return nil }
        let view = views[viewIndex]
        let start = view["byteOffset"] as? Int ?? 0
        let length = view["byteLength"] as? Int ?? 0
        guard start + length <= bin.count, length > 0 else { return nil }
        let data = bin.subdata(in: start..<(start + length))
        guard let source = CGImageSourceCreateWithData(data as CFData, nil),
              let image = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return nil }
        let width = image.width, height = image.height
        // Малюємо в RGBA-полотно: рядок 0 у пам'яті — верх картинки.
        var rgba = [UInt8](repeating: 0, count: width * height * 4)
        guard let context = CGContext(data: &rgba, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        var rgb = [UInt8](repeating: 0, count: width * height * 3)
        for i in 0..<(width * height) {
            rgb[3 * i] = rgba[4 * i]; rgb[3 * i + 1] = rgba[4 * i + 1]; rgb[3 * i + 2] = rgba[4 * i + 2]
        }
        return Model3DAsset.Texture(width: width, height: height, rgb: rgb)
    }

    private func material(_ index: Int) -> Model3DAsset.Material {
        guard materialsJSON.indices.contains(index) else { return .init(texture: -1, color: SIMD3(1, 1, 1)) }
        let m = materialsJSON[index]
        var texture = -1
        var color = SIMD3<Double>(1, 1, 1)
        if let pbr = m["pbrMetallicRoughness"] as? [String: Any] {
            if let base = pbr["baseColorTexture"] as? [String: Any], let t = base["index"] as? Int { texture = t }
            if let f = pbr["baseColorFactor"] as? [Double], f.count >= 3 { color = SIMD3(f[0], f[1], f[2]) }
        }
        // KHR_materials_pbrSpecularGlossiness (так зберігає модель PowerPoint): дифузна текстура і колір.
        if let ext = (m["extensions"] as? [String: Any])?["KHR_materials_pbrSpecularGlossiness"] as? [String: Any] {
            if let d = ext["diffuseTexture"] as? [String: Any], let t = d["index"] as? Int { texture = t }
            if let f = ext["diffuseFactor"] as? [Double], f.count >= 3 { color = SIMD3(f[0], f[1], f[2]) }
        }
        return .init(texture: texture, color: color)
    }

    func asset() -> Model3DAsset? {
        let result = Model3DAsset()
        // Текстури — за номерами glTF; декодуємо лише ті, на які посилаються матеріали.
        var textureMap: [Int: Int] = [:]
        for index in 0..<texturesJSON.count {
            if let texture = decodeTexture(index) {
                textureMap[index] = result.textures.count
                result.textureOffsets.append(result.atlas.count)
                result.atlas.append(contentsOf: texture.rgb)
                result.textures.append(texture)
            }
        }
        var materialMap: [Int: Int] = [:]
        func materialIndex(_ gltfIndex: Int) -> Int {
            if let known = materialMap[gltfIndex] { return known }
            var m = material(gltfIndex)
            if m.texture >= 0, let mapped = textureMap[m.texture] { m.texture = mapped } else { m.texture = -1 }
            result.materials.append(m)
            materialMap[gltfIndex] = result.materials.count - 1
            return result.materials.count - 1
        }
        let sceneIndex = json["scene"] as? Int ?? 0
        let scenes = json["scenes"] as? [[String: Any]] ?? []
        guard scenes.indices.contains(sceneIndex) else { return nil }
        let roots = scenes[sceneIndex]["nodes"] as? [Int] ?? []
        var visited = 0

        func visit(_ index: Int, parent: Mat4) {
            guard nodes.indices.contains(index), visited < 4096 else { return }
            visited += 1
            let node = nodes[index]
            let world = parent * localMatrix(node)
            if let meshIndex = node["mesh"] as? Int, meshes.indices.contains(meshIndex) {
                for primitive in meshes[meshIndex]["primitives"] as? [[String: Any]] ?? [] {
                    // Лише трикутники (режим 4 за умовчанням).
                    if let mode = primitive["mode"] as? Int, mode != 4 { continue }
                    guard let attributes = primitive["attributes"] as? [String: Int],
                          let positionAccessor = attributes["POSITION"],
                          let position = floats(positionAccessor, components: 3) else { continue }
                    let normal = attributes["NORMAL"].flatMap { floats($0, components: 3) }
                    let uv = attributes["TEXCOORD_0"].flatMap { floats($0, components: 2) }
                    let order: [Int]
                    if let indexAccessor = primitive["indices"] as? Int, let read = indices(indexAccessor) {
                        order = read
                    } else {
                        order = Array(0..<(position.count / 3))
                    }
                    let base = result.positions.count
                    let vertexCount = position.count / 3
                    for v in 0..<vertexCount {
                        let p = SIMD3(position[3 * v], position[3 * v + 1], position[3 * v + 2])
                        result.positions.append(world.transformPoint(p))
                        if let normal, normal.count >= 3 * (v + 1) {
                            result.normals.append(world.transformDirection(SIMD3(normal[3 * v], normal[3 * v + 1], normal[3 * v + 2])))
                        } else {
                            result.normals.append(SIMD3(0, 0, 1))
                        }
                        if let uv, uv.count >= 2 * (v + 1) {
                            result.uvs.append(SIMD2(uv[2 * v], uv[2 * v + 1]))
                        } else {
                            result.uvs.append(SIMD2(0, 0))
                        }
                    }
                    let material = materialIndex(primitive["material"] as? Int ?? -1)
                    var t = 0
                    while t + 2 < order.count {
                        let a = order[t], b = order[t + 1], c = order[t + 2]
                        if a < vertexCount, b < vertexCount, c < vertexCount {
                            result.indices.append(base + a); result.indices.append(base + b); result.indices.append(base + c)
                            result.triangleMaterial.append(material)
                        }
                        t += 3
                    }
                }
            }
            for child in node["children"] as? [Int] ?? [] { visit(child, parent: world) }
        }
        for root in roots { visit(root, parent: .identity) }
        guard !result.indices.isEmpty else { return nil }
        return result
    }

    private func localMatrix(_ node: [String: Any]) -> Mat4 {
        if let m = node["matrix"] as? [Double], m.count == 16 {
            // glTF: матриця записана стовпчиками.
            return Mat4(columnMajor: m)
        }
        let t = node["translation"] as? [Double] ?? [0, 0, 0]
        let q = node["rotation"] as? [Double] ?? [0, 0, 0, 1]
        let s = node["scale"] as? [Double] ?? [1, 1, 1]
        return Mat4.trs(translation: SIMD3(t[0], t[1], t[2]), rotation: SIMD4(q[0], q[1], q[2], q[3]),
                        scale: SIMD3(s[0], s[1], s[2]))
    }
}

/// Матриця 4×4 для вузлів glTF (зберігається за рядками).
struct Mat4 {
    var m: [Double]

    static let identity = Mat4(m: [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1])

    init(m: [Double]) { self.m = m }

    init(columnMajor values: [Double]) {
        var r = Mat4.identity.m
        for c in 0..<4 { for row in 0..<4 { r[row * 4 + c] = values[c * 4 + row] } }
        self.m = r
    }

    static func trs(translation t: SIMD3<Double>, rotation q: SIMD4<Double>, scale s: SIMD3<Double>) -> Mat4 {
        let x = q.x, y = q.y, z = q.z, w = q.w
        let rot: [Double] = [
            1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w), 0,
            2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w), 0,
            2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y), 0,
            0, 0, 0, 1,
        ]
        let scale: [Double] = [s.x, 0, 0, 0, 0, s.y, 0, 0, 0, 0, s.z, 0, 0, 0, 0, 1]
        let translate: [Double] = [1, 0, 0, t.x, 0, 1, 0, t.y, 0, 0, 1, t.z, 0, 0, 0, 1]
        return translate.mat4 * (rot.mat4 * scale.mat4)
    }

    static func * (a: Mat4, b: Mat4) -> Mat4 {
        var r = [Double](repeating: 0, count: 16)
        for i in 0..<4 {
            for j in 0..<4 {
                var s = 0.0
                for k in 0..<4 { s += a.m[i * 4 + k] * b.m[k * 4 + j] }
                r[i * 4 + j] = s
            }
        }
        return Mat4(m: r)
    }

    func transformPoint(_ p: SIMD3<Double>) -> SIMD3<Double> {
        SIMD3(m[0] * p.x + m[1] * p.y + m[2] * p.z + m[3],
              m[4] * p.x + m[5] * p.y + m[6] * p.z + m[7],
              m[8] * p.x + m[9] * p.y + m[10] * p.z + m[11])
    }

    func transformDirection(_ p: SIMD3<Double>) -> SIMD3<Double> {
        SIMD3(m[0] * p.x + m[1] * p.y + m[2] * p.z,
              m[4] * p.x + m[5] * p.y + m[6] * p.z,
              m[8] * p.x + m[9] * p.y + m[10] * p.z)
    }
}

private extension Array where Element == Double {
    var mat4: Mat4 { Mat4(m: self) }
}

/// Малювання моделі в рамку слайда: проєкція камери на квадрат viewport, z-буфер, освітлення, текстура.
public enum PPTXModel3DRenderer {
    /// Калібрування яскравості за картинкою PowerPoint: множник точкових джерел (див. розділ у журналі).
    static let lightScale = 0.12

    /// Картинка моделі розміром `width`×`height` пікселів; рамка — `frame` у EMU. Рядок 0 — верх.
    public static func image(model: Model3D, asset: Model3DAsset, width: Int, height: Int,
                             frame: SIMD2<Double>) -> CGImage? {
        guard width > 0, height > 0, frame.x > 0, frame.y > 0, width * height <= 8_000_000 else { return nil }
        let rotation = rotationMatrix(model.rotation)
        let k = model.unitScale
        let tanHalf = tan(model.fovDegrees * Double.pi / 360)
        let halfSquare = model.viewport / 2
        let pxX = Double(width) / frame.x, pxY = Double(height) / frame.y
        let W = Double(width), H = Double(height)

        // Вершини: світові координати, екранні координати й глибина — один раз на вершину.
        let count = asset.positions.count
        var world = [SIMD3<Double>](repeating: .zero, count: count)
        var sx = [Double](repeating: 0, count: count)
        var sy = [Double](repeating: 0, count: count)
        var depth = [Double](repeating: 0, count: count)
        var valid = [Bool](repeating: false, count: count)
        for v in 0..<count {
            let p = asset.positions[v] * k * model.axisScale + model.preTrans
            let w = apply(rotation, p) + model.postTrans
            world[v] = w
            let d = model.eyeDistance - w.z
            guard d > 1 else { continue }
            valid[v] = true
            sx[v] = W / 2 + (w.x / (d * tanHalf)) * halfSquare * pxX
            sy[v] = H / 2 - (w.y / (d * tanHalf)) * halfSquare * pxY
            // Глибину зберігаємо як 1/d: так її лінійно інтерполюють на екрані (перспективна корекція).
            depth[v] = 1 / d
        }
        var normalsWorld = [SIMD3<Double>](repeating: SIMD3(0, 0, 1), count: count)
        for v in 0..<count {
            var n = apply(rotation, asset.normals[v])
            let length = (n * n).sum().squareRoot()
            if length > 0 { n /= length }
            normalsWorld[v] = n
        }
        // Світло у вершинах: фонове + точкові джерела (Ламберт), з множником lightScale — як у калібруванні.
        let ambient = model.ambient
        let lights = model.lights
        var litVertex = [SIMD3<Double>](repeating: SIMD3(repeating: ambient), count: count)
        for v in 0..<count {
            var lit = SIMD3(repeating: ambient)
            for light in lights {
                var dir = light.position - world[v]
                let dl = (dir * dir).sum().squareRoot()
                if dl > 0 { dir /= dl }
                let ndl = max(0, (normalsWorld[v] * dir).sum())
                lit += light.color * (light.intensity * ndl * lightScale)
            }
            litVertex[v] = lit
        }

        var pixels = [UInt8](repeating: 0, count: width * height * 4)
        // Буфер зберігає 1/d: більше — ближче до камери.
        var depthBuffer = [Double](repeating: -.infinity, count: width * height)
        RasterKernel.run(indices: asset.indices, materialOf: asset.triangleMaterial, materials: asset.materials,
                         textureSize: asset.textures.map { ($0.width, $0.height) }, textureOffset: asset.textureOffsets,
                         atlas: asset.atlas, uvs: asset.uvs, valid: valid, sx: sx, sy: sy, depth: depth,
                         lit: litVertex, width: width, height: height, pixels: &pixels, depthBuffer: &depthBuffer)

        guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let base = context.data else { return nil }
        let destination = base.bindMemory(to: UInt8.self, capacity: width * height * 4)
        pixels.withUnsafeBufferPointer { source in
            destination.update(from: source.baseAddress!, count: width * height * 4)
        }
        return context.makeImage()
    }

    /// Матриця повороту Rz·Ry·Rx (кути в радіанах), як у PowerPoint.
    static func rotationMatrix(_ angles: SIMD3<Double>) -> [Double] {
        let (cx, sx) = (cos(angles.x), sin(angles.x))
        let (cy, sy) = (cos(angles.y), sin(angles.y))
        let (cz, sz) = (cos(angles.z), sin(angles.z))
        let rx: [Double] = [1, 0, 0, 0, cx, -sx, 0, sx, cx]
        let ry: [Double] = [cy, 0, sy, 0, 1, 0, -sy, 0, cy]
        let rz: [Double] = [cz, -sz, 0, sz, cz, 0, 0, 0, 1]
        return multiply3(rz, multiply3(ry, rx))
    }

    private static func multiply3(_ a: [Double], _ b: [Double]) -> [Double] {
        var r = [Double](repeating: 0, count: 9)
        for i in 0..<3 {
            for j in 0..<3 {
                var s = 0.0
                for k in 0..<3 { s += a[i * 3 + k] * b[k * 3 + j] }
                r[i * 3 + j] = s
            }
        }
        return r
    }

    private static func apply(_ r: [Double], _ p: SIMD3<Double>) -> SIMD3<Double> {
        SIMD3(r[0] * p.x + r[1] * p.y + r[2] * p.z,
              r[3] * p.x + r[4] * p.y + r[5] * p.z,
              r[6] * p.x + r[7] * p.y + r[8] * p.z)
    }
}

extension PPTXDocument {
    /// Параметри моделі з `am3d:model3d` (всередині `p:graphicFrame` з `mc:Choice`): камера, зсуви, поворот,
    /// viewport, освітлення. Частина GLB — за `r:embed` моделі. `nil`, якщо GLB не вказано.
    static func model3D(in frame: XMLElement, relations: [String: String], part: String) -> Model3D? {
        guard let modelElement = (try? frame.nodes(inside: ".//*[local-name()='model3d']"))?.first as? XMLElement,
              let id = embedID(of: modelElement), let target = relations[id] else { return nil }

        func number(_ root: XMLElement, _ xpath: String, _ name: String) -> Double? {
            guard let node = (try? root.nodes(forXPath: xpath))?.first as? XMLElement,
                  let text = node.attribute(forName: name)?.stringValue else { return nil }
            return Double(text)
        }
        // `n/d` — дріб у XML (`meterPerModelUnit`, масштаби, інтенсивність).
        func fraction(_ root: XMLElement, _ xpath: String) -> Double? {
            guard let n = number(root, xpath, "n"), let d = number(root, xpath, "d"), d != 0 else { return nil }
            return n / d
        }
        // Кольори `scrgbClr` записано у сотих відсотка: 100000 — це 1.
        func colour(_ root: XMLElement, _ xpath: String) -> SIMD3<Double>? {
            guard let r = number(root, xpath, "r"), let g = number(root, xpath, "g"), let b = number(root, xpath, "b") else {
                return nil
            }
            return SIMD3(r, g, b) / 100_000
        }

        let eye = number(modelElement, ".//*[local-name()='camera']/*[local-name()='pos']", "z") ?? 70_664_418
        let fov = (number(modelElement, ".//*[local-name()='perspective']", "fov") ?? 2_700_000) / 60_000
        let unit = fraction(modelElement, ".//*[local-name()='meterPerModelUnit']") ?? 1
        let base = ".//*[local-name()='trans']"
        func vector(_ path: String) -> SIMD3<Double> {
            SIMD3(number(modelElement, base + path, "dx") ?? 0, number(modelElement, base + path, "dy") ?? 0,
                  number(modelElement, base + path, "dz") ?? 0)
        }
        let pre = SIMD3(number(modelElement, base + "/*[local-name()='preTrans']", "dx") ?? 0,
                        number(modelElement, base + "/*[local-name()='preTrans']", "dy") ?? 0,
                        number(modelElement, base + "/*[local-name()='preTrans']", "dz") ?? 0)
        let post = vector("/*[local-name()='postTrans']")
        func axis(_ name: String) -> Double {
            fraction(modelElement, base + "/*[local-name()='scale']/*[local-name()='\(name)']") ?? 1
        }
        let scale = SIMD3(axis("sx"), axis("sy"), axis("sz"))
        let turnPath = base + "/*[local-name()='rot']"
        // Поворот записано в 60 000-х градуса.
        func angle(_ name: String) -> Double {
            (number(modelElement, turnPath, name) ?? 0) / 60_000 * Double.pi / 180
        }
        let rotation = SIMD3(angle("ax"), angle("ay"), angle("az"))
        let viewport = number(modelElement, ".//*[local-name()='objViewport']", "viewportSz") ?? 6_000_000

        var ambient = 0.0
        if let color = colour(modelElement, ".//*[local-name()='ambientLight']/*[local-name()='clr']/*[local-name()='scrgbClr']") {
            ambient = (color.x + color.y + color.z) / 3
        }
        var lights: [Model3D.Light] = []
        for node in (try? modelElement.nodes(forXPath: ".//*[local-name()='ptLight']")) ?? [] {
            guard let light = node as? XMLElement,
                  let color = colour(light, "./*[local-name()='clr']/*[local-name()='scrgbClr']"),
                  let x = number(light, "./*[local-name()='pos']", "x"),
                  let y = number(light, "./*[local-name()='pos']", "y"),
                  let z = number(light, "./*[local-name()='pos']", "z") else { continue }
            lights.append(Model3D.Light(position: SIMD3(x, y, z), color: color,
                                        intensity: fraction(light, "./*[local-name()='intensity']") ?? 1))
        }

        return Model3D(part: resolve(target, from: part), rotation: rotation, preTrans: pre, postTrans: post,
                       unitScale: unit * 36_000_000, axisScale: scale, viewport: viewport, eyeDistance: eye,
                       fovDegrees: fov, ambient: ambient, lights: lights)
    }
}

extension PPTXModel3DRenderer {
    /// Картинка моделі для рамки фігури в пікселях полотна; `nil`, якщо GLB не розібрався (тоді — знімок).
    static func image(of shape: PPTXDocument.Shape, document: PPTXDocument, rect: CGRect) -> CGImage? {
        guard let model = shape.model, let asset = document.model3DAsset(part: model.part) else { return nil }
        let frame = SIMD2(shape.frame.width * Double(document.canvasSize.width),
                          shape.frame.height * Double(document.canvasSize.height))
        let width = Int(rect.width.rounded()), height = Int(rect.height.rounded())
        return image(model: model, asset: asset, width: width, height: height, frame: frame)
    }
}

extension PPTXModel3DRenderer {
    /// Поворот між двома положеннями моделі: сферична інтерполяція кватерніонів (найкоротший шлях), а не
    /// покомпонентна — інакше модель між позами крутиться по дузі з перекосом. Результат — кути Ейлера Rz·Ry·Rx.
    public static func slerpRotation(_ a: SIMD3<Double>, _ b: SIMD3<Double>, _ t: Double) -> SIMD3<Double> {
        var qa = quaternion(rotationMatrix(a))
        var qb = quaternion(rotationMatrix(b))
        var dot = (qa * qb).sum()
        if dot < 0 { qb = -qb; dot = -dot }
        var q: SIMD4<Double>
        if dot > 0.9995 {
            q = qa + (qb - qa) * t
        } else {
            let theta = acos(min(1, dot))
            let sinTheta = sin(theta)
            q = qa * (sin((1 - t) * theta) / sinTheta) + qb * (sin(t * theta) / sinTheta)
        }
        let length = (q * q).sum().squareRoot()
        if length > 0 { q /= length }
        return eulerAngles(matrix(from: q))
    }

    private static func quaternion(_ m: [Double]) -> SIMD4<Double> {
        let trace = m[0] + m[4] + m[8]
        var x = 0.0, y = 0.0, z = 0.0, w = 0.0
        if trace > 0 {
            let s = (trace + 1).squareRoot() * 2
            w = 0.25 * s; x = (m[7] - m[5]) / s; y = (m[2] - m[6]) / s; z = (m[3] - m[1]) / s
        } else if m[0] > m[4] && m[0] > m[8] {
            let s = (1 + m[0] - m[4] - m[8]).squareRoot() * 2
            w = (m[7] - m[5]) / s; x = 0.25 * s; y = (m[1] + m[3]) / s; z = (m[2] + m[6]) / s
        } else if m[4] > m[8] {
            let s = (1 + m[4] - m[0] - m[8]).squareRoot() * 2
            w = (m[2] - m[6]) / s; x = (m[1] + m[3]) / s; y = 0.25 * s; z = (m[5] + m[7]) / s
        } else {
            let s = (1 + m[8] - m[0] - m[4]).squareRoot() * 2
            w = (m[3] - m[1]) / s; x = (m[2] + m[6]) / s; y = (m[5] + m[7]) / s; z = 0.25 * s
        }
        return SIMD4(x, y, z, w)
    }

    private static func matrix(from q: SIMD4<Double>) -> [Double] {
        let x = q.x, y = q.y, z = q.z, w = q.w
        return [
            1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w),
            2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w),
            2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y),
        ]
    }

    /// Кути Ейлера для Rz·Ry·Rx з матриці.
    private static func eulerAngles(_ m: [Double]) -> SIMD3<Double> {
        let sy = min(1, max(-1, -m[6]))
        let y = asin(sy)
        if abs(cos(y)) > 1e-6 {
            return SIMD3(atan2(m[7], m[8]), y, atan2(m[3], m[0]))
        }
        return SIMD3(0, y, atan2(-m[1], m[4]))
    }
}

/// Ядро растеризації: трикутники з z-буфером і перспективною корекцією. Окремою функцією, щоб масиви
/// були незмінні параметри (без перевірки доступу в гарячому циклі).
private enum RasterKernel {
    static func run(indices: [Int], materialOf: [Int], materials: [Model3DAsset.Material],
                    textureSize: [(Int, Int)], textureOffset: [Int], atlas: [UInt8],
                    uvs: [SIMD2<Double>], valid: [Bool], sx: [Double], sy: [Double], depth: [Double],
                    lit: [SIMD3<Double>], width: Int, height: Int,
                    pixels: inout [UInt8], depthBuffer: inout [Double]) {
        // Смуги рядків малює окремий потік: смуги не перетинаються, тож буфери не конфліктують.
        let bands = max(1, min(8, height / 32))
        atlas.withUnsafeBufferPointer { atlas in
        pixels.withUnsafeMutableBufferPointer { out in
        depthBuffer.withUnsafeMutableBufferPointer { zbuf in
        DispatchQueue.concurrentPerform(iterations: bands) { band in
        let bandTop = band * height / bands, bandBottom = (band + 1) * height / bands - 1
        for tri in 0..<(indices.count / 3) {
            let ia = indices[3 * tri], ib = indices[3 * tri + 1], ic = indices[3 * tri + 2]
            guard valid[ia], valid[ib], valid[ic] else { continue }
            let material = materials[materialOf[tri]]
            let ax = sx[ia], ay = sy[ia], bx = sx[ib], by = sy[ib], cx = sx[ic], cy = sy[ic]
            let minX = max(0, Int(floor(min(ax, bx, cx)))), maxX = min(width - 1, Int(ceil(max(ax, bx, cx))))
            let minY = max(bandTop, Int(floor(min(ay, by, cy)))), maxY = min(bandBottom, Int(ceil(max(ay, by, cy))))
            if minX > maxX || minY > maxY { continue }
            let den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy)
            if abs(den) < 1e-12 { continue }
            let invDen = 1 / den
            let dA = depth[ia], dB = depth[ib], dC = depth[ic]
            let litA = lit[ia], litB = lit[ib], litC = lit[ic]
            let uvA = uvs[ia], uvB = uvs[ib], uvC = uvs[ic]
            let hasTexture = material.texture >= 0
            let texW = hasTexture ? textureSize[material.texture].0 : 1
            let texH = hasTexture ? textureSize[material.texture].1 : 1
            let texBase = hasTexture ? textureOffset[material.texture] : 0
            let colour = material.color
            for y in minY...maxY {
                let rowBase = y * width
                let py = Double(y) + 0.5
                for x in minX...maxX {
                    let px = Double(x) + 0.5
                    let w1 = ((by - cy) * (px - cx) + (cx - bx) * (py - cy)) * invDen
                    let w2 = ((cy - ay) * (px - cx) + (ax - cx) * (py - cy)) * invDen
                    let w3 = 1 - w1 - w2
                    if w1 < 0 || w2 < 0 || w3 < 0 { continue }
                    // Перспективна корекція: ваги на екрані → ваги в просторі (через 1/d).
                    let qa = w1 * dA, qb = w2 * dB, qc = w3 * dC
                    let q = qa + qb + qc
                    let pixel = rowBase + x
                    if q <= zbuf[pixel] { continue }
                    zbuf[pixel] = q
                    let l1 = qa / q, l2 = qb / q, l3 = qc / q

                    // Колір поверхні: текстура (найближчий піксель) або суцільний колір матеріалу.
                    var r = colour.x, g = colour.y, b = colour.z
                    if hasTexture {
                        let u = l1 * uvA.x + l2 * uvB.x + l3 * uvC.x
                        let v = l1 * uvA.y + l2 * uvB.y + l3 * uvC.y
                        let tx = min(texW - 1, max(0, Int((u - floor(u)) * Double(texW))))
                        let ty = min(texH - 1, max(0, Int((v - floor(v)) * Double(texH))))
                        let i = texBase + (ty * texW + tx) * 3
                        r = Double(atlas[i]) / 255
                        g = Double(atlas[i + 1]) / 255
                        b = Double(atlas[i + 2]) / 255
                    }

                    // Освітлення рахується у вершинах, а в пікселі — інтерполюється.
                    let light = litA * l1 + litB * l2 + litC * l3
                    let o = pixel * 4
                    out[o] = UInt8(clamping: Int((min(1, r * light.x) * 255).rounded()))
                    out[o + 1] = UInt8(clamping: Int((min(1, g * light.y) * 255).rounded()))
                    out[o + 2] = UInt8(clamping: Int((min(1, b * light.z) * 255).rounded()))
                    out[o + 3] = 255
                }
            }
        }
        }
        }
        }
        }
    }
}
