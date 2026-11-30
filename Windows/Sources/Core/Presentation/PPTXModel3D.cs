// =============================================================================
//  PPTXModel3D.cs — тривимірна модель PowerPoint (am3d:model3d) з GLB-файла
// =============================================================================
//  Перенесено з Mac (SlovoCore/Presentation/PPTXModel3D.swift). Геометрія, матеріали й текстури — з GLB 2.0 в архіві;
//  камера, положення, освітлення — з XML слайда. Малюється програмно: z-буфер, освітлення обчислюється за вершинами
//  (Ламберт від точкових джерел і фонове світло), значення інтерполюються перспективною корекцією, як у PowerPoint.
//  Перевірено на «3D animation example» (Mac): силует збігається з картинкою PowerPoint з IoU 0,998–0,999.
// =============================================================================

using System.Buffers.Binary;
using System.Text.Json;
using System.Xml;
using SkiaSharp;

namespace Slovo.Core;

/// Вектор у світових координатах (EMU) або напрямок.
public readonly record struct V3D(double X, double Y, double Z)
{
    public static V3D operator +(V3D a, V3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3D operator -(V3D a, V3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3D operator *(V3D a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static V3D operator *(double s, V3D a) => new(a.X * s, a.Y * s, a.Z * s);
    public static V3D operator *(V3D a, V3D b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
    public static V3D operator -(V3D a) => new(-a.X, -a.Y, -a.Z);
    public double Dot(V3D b) => X * b.X + Y * b.Y + Z * b.Z;
    public double Length => Math.Sqrt(Dot(this));
}

/// Точкове джерело сцени: положення (EMU), колір 0…1, інтенсивність.
public sealed record Model3DLight(V3D Position, V3D Colour, double Intensity);

/// Параметри моделі з `am3d:model3d`. Поворот — кути Ейлера в радіанах (Rz·Ry·Rx), зсуви — EMU.
public sealed record Model3D(string Part, V3D Rotation, V3D PreTrans, V3D PostTrans, double UnitScale, V3D AxisScale,
                             double Viewport, double EyeDistance, double FovDegrees, double Ambient,
                             IReadOnlyList<Model3DLight> Lights);

/// Текстура GLB: RGB по рядках зверху вниз.
public sealed record Model3DTexture(int Width, int Height, byte[] Rgb);

/// Матеріал: номер текстури або -1, і колір (множник).
public readonly record struct Model3DMaterial(int Texture, V3D Colour);

/// Розібраний GLB: вершини у системі glTF після матриць вузлів, нормалі, координати текстури, матеріали.
public sealed class Model3DAsset
{
    internal V3D[] Positions = Array.Empty<V3D>();
    internal V3D[] Normals = Array.Empty<V3D>();
    internal (double U, double V)[] Uvs = Array.Empty<(double, double)>();
    /// По три індекси на трикутник.
    internal int[] Indices = Array.Empty<int>();
    /// Матеріал кожного трикутника.
    internal int[] TriangleMaterial = Array.Empty<int>();
    internal Model3DMaterial[] Materials = Array.Empty<Model3DMaterial>();
    internal Model3DTexture[] Textures = Array.Empty<Model3DTexture>();

    /// Розбирає GLB 2.0. `null`, якщо файл пошкоджено або це не GLB.
    public static Model3DAsset? Load(byte[] data)
    {
        if (data.Length < 20 || data[0] != (byte)'g' || data[1] != (byte)'l' || data[2] != (byte)'T' || data[3] != (byte)'F')
            return null;
        var jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12, 4));
        var jsonStart = 20;
        var jsonEnd = jsonStart + jsonLength;
        if (jsonLength < 0 || jsonEnd > data.Length) return null;

        JsonDocument document;
        try { document = JsonDocument.Parse(data.AsMemory(jsonStart, jsonLength)); }
        catch (JsonException) { return null; }
        using (document)
        {
            var bin = Array.Empty<byte>();
            var binStart = jsonEnd;
            if (binStart + 8 <= data.Length)
            {
                var binLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(binStart, 4));
                var start = binStart + 8;
                if (binLength >= 0 && start + binLength <= data.Length) bin = data[start..(start + binLength)];
            }
            return new GlbReader(document.RootElement, bin).Read();
        }
    }

    /// Читання GLB: доступи (accessors), буфери, вузли сцени, матеріали, текстури.
    private sealed class GlbReader
    {
        private readonly byte[] bin;
        private readonly JsonElement[] accessors, views, nodes, meshes, materials, textures, images;
        private readonly JsonElement root;

        public GlbReader(JsonElement root, byte[] bin)
        {
            this.root = root;
            this.bin = bin;
            accessors = Items(Child(root, "accessors"));
            views = Items(Child(root, "bufferViews"));
            nodes = Items(Child(root, "nodes"));
            meshes = Items(Child(root, "meshes"));
            materials = Items(Child(root, "materials"));
            textures = Items(Child(root, "textures"));
            images = Items(Child(root, "images"));
        }

        private static JsonElement[] Items(JsonElement? element) =>
            element is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().ToArray() : Array.Empty<JsonElement>();

        private static JsonElement? Child(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

        private static JsonElement? Child(JsonElement? element, string name) =>
            element is { } known ? Child(known, name) : null;

        private static int? Int(JsonElement? element) =>
            element is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var value) ? value : null;

        private static double? Num(JsonElement? element) =>
            element is { ValueKind: JsonValueKind.Number } number ? number.GetDouble() : null;

        private static double[]? Numbers(JsonElement? element)
        {
            if (element is not { ValueKind: JsonValueKind.Array } array) return null;
            var result = new List<double>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number) return null;
                result.Add(item.GetDouble());
            }
            return result.ToArray();
        }

        private static bool InBounds(long at, int size, int length) => at >= 0 && at + size <= length;

        /// Доступ: зсув у BIN, крок, кількість, тип компонента, компонентів у елементі.
        private (int Offset, int Stride, int Count, int ComponentType, int Components)? Access(int index)
        {
            if (index < 0 || index >= accessors.Length) return null;
            var acc = accessors[index];
            var count = Int(Child(acc, "count"));
            var componentType = Int(Child(acc, "componentType"));
            var view = Int(Child(acc, "bufferView"));
            if (count is null || componentType is null || view is null || view < 0 || view >= views.Length) return null;
            var bufferView = views[view.Value];
            var viewOffset = Int(Child(bufferView, "byteOffset")) ?? 0;
            var accessorOffset = Int(Child(acc, "byteOffset")) ?? 0;
            var type = Child(acc, "type") is { ValueKind: JsonValueKind.String } text ? text.GetString() : "SCALAR";
            var components = type switch { "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 1 };
            var size = componentType.Value switch { 5121 => 1, 5123 => 2, _ => 4 };
            var stride = Int(Child(bufferView, "byteStride")) ?? size * components;
            return (viewOffset + accessorOffset, stride, count.Value, componentType.Value, components);
        }

        private double[]? Floats(int accessorIndex, int components)
        {
            if (Access(accessorIndex) is not { } a || a.Components != components) return null;
            var result = new double[a.Count * components];
            for (var i = 0; i < a.Count; i++)
            {
                for (var c = 0; c < components; c++)
                {
                    var at = a.Offset + i * a.Stride + 4 * c;
                    if (!InBounds(at, 4, bin.Length)) return null;
                    result[i * components + c] = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(at, 4));
                }
            }
            return result;
        }

        private int[]? Indices(int accessorIndex)
        {
            if (Access(accessorIndex) is not { } a) return null;
            var size = a.ComponentType switch { 5121 => 1, 5123 => 2, _ => 4 };
            var result = new int[a.Count];
            for (var i = 0; i < a.Count; i++)
            {
                var at = a.Offset + i * a.Stride;
                if (!InBounds(at, size, bin.Length)) return null;
                result[i] = a.ComponentType switch
                {
                    5121 => bin[at],
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(at, 2)),
                    _ => (int)BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(at, 4)),
                };
            }
            return result;
        }

        /// Текстура GLB: картинка з буфера, декодована SkiaSharp; рядки зверху вниз, як у картинки.
        private Model3DTexture? DecodeTexture(int textureIndex)
        {
            if (textureIndex < 0 || textureIndex >= textures.Length) return null;
            var source = Int(Child(textures[textureIndex], "source"));
            if (source is null || source < 0 || source >= images.Length) return null;
            var view = Int(Child(images[source.Value], "bufferView"));
            if (view is null || view < 0 || view >= views.Length) return null;
            var start = Int(Child(views[view.Value], "byteOffset")) ?? 0;
            var length = Int(Child(views[view.Value], "byteLength")) ?? 0;
            if (length <= 0 || !InBounds(start, length, bin.Length)) return null;
            using var bitmap = SKBitmap.Decode(bin.AsSpan(start, length));
            if (bitmap == null) return null;
            var pixels = bitmap.Pixels;
            var rgb = new byte[pixels.Length * 3];
            for (var i = 0; i < pixels.Length; i++)
            {
                rgb[3 * i] = pixels[i].Red;
                rgb[3 * i + 1] = pixels[i].Green;
                rgb[3 * i + 2] = pixels[i].Blue;
            }
            return new Model3DTexture(bitmap.Width, bitmap.Height, rgb);
        }

        /// Матеріал: дифузна текстура й колір із KHR_materials_pbrSpecularGlossiness, або базовий колір PBR.
        private (int Texture, V3D Colour) MaterialOf(int index)
        {
            if (index < 0 || index >= materials.Length) return (-1, new V3D(1, 1, 1));
            var m = materials[index];
            var texture = -1;
            var colour = new V3D(1, 1, 1);
            if (Child(m, "pbrMetallicRoughness") is { } pbr)
            {
                if (Int(Child(Child(pbr, "baseColorTexture"), "index")) is { } baseTexture) texture = baseTexture;
                if (Numbers(Child(pbr, "baseColorFactor")) is { Length: >= 3 } factor) colour = new V3D(factor[0], factor[1], factor[2]);
            }
            if (Child(Child(m, "extensions"), "KHR_materials_pbrSpecularGlossiness") is { } spec)
            {
                if (Int(Child(Child(spec, "diffuseTexture"), "index")) is { } diffuse) texture = diffuse;
                if (Numbers(Child(spec, "diffuseFactor")) is { Length: >= 3 } factor) colour = new V3D(factor[0], factor[1], factor[2]);
            }
            return (texture, colour);
        }

        /// Локальна матриця вузла (рядками): `matrix` (стовпчиками, як у glTF) або перенесення, поворот, масштаб.
        private static double[] LocalMatrix(JsonElement node)
        {
            if (Numbers(Child(node, "matrix")) is { Length: 16 } columns)
            {
                var r = Identity();
                for (var c = 0; c < 4; c++)
                    for (var row = 0; row < 4; row++)
                        r[row * 4 + c] = columns[c * 4 + row];
                return r;
            }
            var t = Numbers(Child(node, "translation")) is { Length: 3 } tv ? tv : new double[] { 0, 0, 0 };
            var q = Numbers(Child(node, "rotation")) is { Length: 4 } qv ? qv : new double[] { 0, 0, 0, 1 };
            var s = Numbers(Child(node, "scale")) is { Length: 3 } sv ? sv : new double[] { 1, 1, 1 };
            return Trs(t, q, s);
        }

        private static double[] Identity() => new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

        private static double[] Trs(double[] t, double[] q, double[] s)
        {
            var x = q[0]; var y = q[1]; var z = q[2]; var w = q[3];
            var rot = new double[]
            {
                1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w), 0,
                2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w), 0,
                2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y), 0,
                0, 0, 0, 1,
            };
            var scale = new double[] { s[0], 0, 0, 0, 0, s[1], 0, 0, 0, 0, s[2], 0, 0, 0, 0, 1 };
            var translate = new double[] { 1, 0, 0, t[0], 0, 1, 0, t[1], 0, 0, 1, t[2], 0, 0, 0, 1 };
            return Mul(translate, Mul(rot, scale));
        }

        private static double[] Mul(double[] a, double[] b)
        {
            var r = new double[16];
            for (var i = 0; i < 4; i++)
                for (var j = 0; j < 4; j++)
                {
                    var sum = 0.0;
                    for (var k = 0; k < 4; k++) sum += a[i * 4 + k] * b[k * 4 + j];
                    r[i * 4 + j] = sum;
                }
            return r;
        }

        private static V3D Point(double[] m, double x, double y, double z) => new(
            m[0] * x + m[1] * y + m[2] * z + m[3],
            m[4] * x + m[5] * y + m[6] * z + m[7],
            m[8] * x + m[9] * y + m[10] * z + m[11]);

        private static V3D Direction(double[] m, double x, double y, double z) => new(
            m[0] * x + m[1] * y + m[2] * z,
            m[4] * x + m[5] * y + m[6] * z,
            m[8] * x + m[9] * y + m[10] * z);

        public Model3DAsset? Read()
        {
            var positions = new List<V3D>();
            var normals = new List<V3D>();
            var uvs = new List<(double, double)>();
            var indices = new List<int>();
            var triangleMaterial = new List<int>();

            // Текстури — за номерами glTF; декодуємо лише ті, що читаються. Матеріал — як у Mac: з номером текстури
            // з декодованого списку або -1.
            var textureMap = new Dictionary<int, int>();
            var decoded = new List<Model3DTexture>();
            for (var t = 0; t < textures.Length; t++)
            {
                if (DecodeTexture(t) is { } texture)
                {
                    textureMap[t] = decoded.Count;
                    decoded.Add(texture);
                }
            }
            var materialMap = new Dictionary<int, int>();
            var resolved = new List<Model3DMaterial>();
            int MaterialIndex(int gltfIndex)
            {
                if (materialMap.TryGetValue(gltfIndex, out var known)) return known;
                var (texture, colour) = MaterialOf(gltfIndex);
                var mapped = texture >= 0 && textureMap.TryGetValue(texture, out var local) ? local : -1;
                resolved.Add(new Model3DMaterial(mapped, colour));
                materialMap[gltfIndex] = resolved.Count - 1;
                return resolved.Count - 1;
            }

            var sceneIndex = Int(Child(root, "scene")) ?? 0;
            var scenes = Items(Child(root, "scenes"));
            if (sceneIndex < 0 || sceneIndex >= scenes.Length) return null;
            var rootNodes = Items(Child(scenes[sceneIndex], "nodes")).Select(item => Int(item) ?? -1).ToList();
            var visited = 0;

            void Visit(int index, double[] parent)
            {
                if (index < 0 || index >= nodes.Length || visited >= 4096) return;
                visited++;
                var node = nodes[index];
                var world = Mul(parent, LocalMatrix(node));
                if (Int(Child(node, "mesh")) is { } meshIndex && meshIndex >= 0 && meshIndex < meshes.Length)
                {
                    foreach (var primitive in Items(Child(meshes[meshIndex], "primitives")))
                    {
                        // Лише трикутники (режим 4 за умовчанням).
                        if (Int(Child(primitive, "mode")) is { } mode && mode != 4) continue;
                        var attributes = Child(primitive, "attributes");
                        if (Int(Child(attributes, "POSITION")) is not { } positionAccessor) continue;
                        if (Floats(positionAccessor, 3) is not { } position) continue;
                        var normal = Int(Child(attributes, "NORMAL")) is { } normalAccessor ? Floats(normalAccessor, 3) : null;
                        var uv = Int(Child(attributes, "TEXCOORD_0")) is { } uvAccessor ? Floats(uvAccessor, 2) : null;
                        int[] order;
                        if (Int(Child(primitive, "indices")) is { } indexAccessor && Indices(indexAccessor) is { } read) order = read;
                        else order = Enumerable.Range(0, position.Length / 3).ToArray();

                        var vertexCount = position.Length / 3;
                        var baseIndex = positions.Count;
                        for (var v = 0; v < vertexCount; v++)
                        {
                            positions.Add(Point(world, position[3 * v], position[3 * v + 1], position[3 * v + 2]));
                            if (normal is { } nrm && nrm.Length >= 3 * (v + 1))
                                normals.Add(Direction(world, nrm[3 * v], nrm[3 * v + 1], nrm[3 * v + 2]));
                            else
                                normals.Add(new V3D(0, 0, 1));
                            if (uv is { } uvs2 && uvs2.Length >= 2 * (v + 1)) uvs.Add((uvs2[2 * v], uvs2[2 * v + 1]));
                            else uvs.Add((0, 0));
                        }

                        var materialIndex = MaterialIndex(Int(Child(primitive, "material")) ?? -1);
                        for (var t = 0; t + 2 < order.Length; t += 3)
                        {
                            var a = order[t]; var b = order[t + 1]; var c = order[t + 2];
                            if (a < 0 || b < 0 || c < 0 || a >= vertexCount || b >= vertexCount || c >= vertexCount) continue;
                            indices.Add(baseIndex + a);
                            indices.Add(baseIndex + b);
                            indices.Add(baseIndex + c);
                            triangleMaterial.Add(materialIndex);
                        }
                    }
                }
                foreach (var child in Items(Child(node, "children")).Select(item => Int(item) ?? -1))
                    Visit(child, world);
            }

            foreach (var rootNode in rootNodes) Visit(rootNode, Identity());
            if (indices.Count == 0) return null;

            return new Model3DAsset
            {
                Positions = positions.ToArray(),
                Normals = normals.ToArray(),
                Uvs = uvs.ToArray(),
                Indices = indices.ToArray(),
                TriangleMaterial = triangleMaterial.ToArray(),
                Materials = resolved.ToArray(),
                Textures = decoded.ToArray(),
            };
        }
    }
}

/// Малювання моделі в рамку слайда: проєкція камери на квадрат viewport, z-буфер, освітлення за вершинами, текстура.
public static class PPTXModel3DRenderer
{
    /// Калібрування яскравості за картинкою PowerPoint — множник точкових джерел. Не міняти без перевірки (Mac).
    internal const double LightScale = 0.12;

    /// Картинка моделі розміром `width`×`height` пікселів; рамка — `frame` у EMU. Рядок 0 — верх.
    public static SKBitmap? Image(Model3D model, Model3DAsset asset, int width, int height, SizeD frame)
    {
        if (width <= 0 || height <= 0 || !(frame.Width > 0) || !(frame.Height > 0) || (long)width * height > 8_000_000) return null;
        var rotation = RotationMatrix(model.Rotation);
        var k = model.UnitScale;
        var tanHalf = Math.Tan(model.FovDegrees * Math.PI / 360);
        var halfSquare = model.Viewport / 2;
        var pxX = width / frame.Width;
        var pxY = height / frame.Height;
        double w0 = width, h0 = height;

        // Вершини: світові координати, екранні координати, 1/глибина і освітлення — один раз на вершину.
        var count = asset.Positions.Length;
        var sx = new double[count];
        var sy = new double[count];
        var inverseDepth = new double[count];
        var valid = new bool[count];
        var lit = new V3D[count];
        var normalsWorld = new V3D[count];
        for (var v = 0; v < count; v++)
        {
            var p = asset.Positions[v] * k * model.AxisScale + model.PreTrans;
            var w = Apply(rotation, p) + model.PostTrans;
            var d = model.EyeDistance - w.Z;
            if (d > 1)
            {
                valid[v] = true;
                sx[v] = w0 / 2 + (w.X / (d * tanHalf)) * halfSquare * pxX;
                sy[v] = h0 / 2 - (w.Y / (d * tanHalf)) * halfSquare * pxY;
                inverseDepth[v] = 1 / d;
            }
            var n = Apply(rotation, asset.Normals[v]);
            var length = n.Length;
            if (length > 0) n *= 1 / length;
            normalsWorld[v] = n;

            // Освітлення у вершині: фонове світло і Ламберт від кожного точкового джерела (Mac, 0.12 — калібровка).
            var sum = new V3D(model.Ambient, model.Ambient, model.Ambient);
            foreach (var light in model.Lights)
            {
                var dir = light.Position - w;
                var dl = dir.Length;
                if (dl > 0) dir *= 1 / dl;
                var ndl = Math.Max(0, n.Dot(dir));
                sum += light.Colour * (light.Intensity * ndl * LightScale);
            }
            lit[v] = sum;
        }

        var pixels = new byte[width * height * 4];
        var depthBuffer = new double[width * height];
        Array.Fill(depthBuffer, double.NegativeInfinity);
        var indices = asset.Indices;
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            var ia = indices[t]; var ib = indices[t + 1]; var ic = indices[t + 2];
            var material = asset.Materials[asset.TriangleMaterial[t / 3]];
            if (!valid[ia] || !valid[ib] || !valid[ic]) continue;
            var ax = sx[ia]; var ay = sy[ia];
            var bx = sx[ib]; var by = sy[ib];
            var cx = sx[ic]; var cy = sy[ic];
            var minX = Clamp(Math.Floor(Math.Min(ax, Math.Min(bx, cx))), width - 1);
            var maxX = Clamp(Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))), width - 1);
            var minY = Clamp(Math.Floor(Math.Min(ay, Math.Min(by, cy))), height - 1);
            var maxY = Clamp(Math.Ceiling(Math.Max(ay, Math.Max(by, cy))), height - 1);
            if (minX > maxX || minY > maxY) continue;
            var den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
            if (Math.Abs(den) < 1e-12) continue;
            var uvA = asset.Uvs[ia]; var uvB = asset.Uvs[ib]; var uvC = asset.Uvs[ic];
            var texture = material.Texture >= 0 ? asset.Textures[material.Texture] : (Model3DTexture?)null;

            for (var y = minY; y <= maxY; y++)
            {
                for (var x = minX; x <= maxX; x++)
                {
                    var px = x + 0.5;
                    var py = y + 0.5;
                    var w1 = ((by - cy) * (px - cx) + (cx - bx) * (py - cy)) / den;
                    var w2 = ((cy - ay) * (px - cx) + (ax - cx) * (py - cy)) / den;
                    var w3 = 1 - w1 - w2;
                    if (w1 < 0 || w2 < 0 || w3 < 0) continue;

                    // Перспективна корекція: ваги на екрані → ваги в просторі (через 1/d).
                    var qa = w1 * inverseDepth[ia];
                    var qb = w2 * inverseDepth[ib];
                    var qc = w3 * inverseDepth[ic];
                    var q = qa + qb + qc;
                    var pixel = y * width + x;
                    if (q <= depthBuffer[pixel]) continue;
                    depthBuffer[pixel] = q;
                    var l1 = qa / q; var l2 = qb / q; var l3 = qc / q;

                    // Колір поверхні: текстура (найближчий піксель) або суцільний колір матеріалу.
                    var baseColour = material.Colour;
                    if (texture is { } tex)
                    {
                        var u = l1 * uvA.U + l2 * uvB.U + l3 * uvC.U;
                        var v = l1 * uvA.V + l2 * uvB.V + l3 * uvC.V;
                        var tx = Clamp((u - Math.Floor(u)) * tex.Width, tex.Width - 1);
                        var ty = Clamp((v - Math.Floor(v)) * tex.Height, tex.Height - 1);
                        var i = (ty * tex.Width + tx) * 3;
                        baseColour = new V3D(tex.Rgb[i] / 255.0, tex.Rgb[i + 1] / 255.0, tex.Rgb[i + 2] / 255.0);
                    }
                    var light = lit[ia] * l1 + lit[ib] * l2 + lit[ic] * l3;
                    var output = baseColour * light;
                    var o = pixel * 4;
                    pixels[o] = ToByte(output.X);
                    pixels[o + 1] = ToByte(output.Y);
                    pixels[o + 2] = ToByte(output.Z);
                    pixels[o + 3] = 255;
                }
            }
        }

        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        return bitmap;
    }

    /// Картинка моделі для рамки фігури в пікселях полотна; `null`, якщо GLB не розібрався (тоді малюється знімок).
    public static SKBitmap? Image(PPTXDocument.Shape shape, PPTXDocument document, SKRect rect)
    {
        if (shape.Model is not { } model || document.Model3DAssetOf(model.Part) is not { } asset) return null;
        var frame = new SizeD(shape.Frame.Width * document.CanvasSize.Width, shape.Frame.Height * document.CanvasSize.Height);
        return Image(model, asset, (int)Math.Round(rect.Width), (int)Math.Round(rect.Height), frame);
    }

    /// Поворот між двома положеннями моделі: сферична інтерполяція кватерніонів (найкоротший шлях). Результат —
    /// кути Ейлера Rz·Ry·Rx (як у Mac: `PPTXModel3DRenderer.slerpRotation`).
    public static V3D SlerpRotation(V3D a, V3D b, double t)
    {
        var qa = Quaternion(RotationMatrix(a));
        var qb = Quaternion(RotationMatrix(b));
        var dot = Dot4(qa, qb);
        if (dot < 0) { qb = Scale4(qb, -1); dot = -dot; }
        double[] q;
        if (dot > 0.9995)
        {
            q = new double[4];
            for (var i = 0; i < 4; i++) q[i] = qa[i] + (qb[i] - qa[i]) * t;
        }
        else
        {
            var theta = Math.Acos(Math.Min(1, dot));
            var sinTheta = Math.Sin(theta);
            var wa = Math.Sin((1 - t) * theta) / sinTheta;
            var wb = Math.Sin(t * theta) / sinTheta;
            q = new double[4];
            for (var i = 0; i < 4; i++) q[i] = qa[i] * wa + qb[i] * wb;
        }
        var length = Math.Sqrt(Dot4(q, q));
        if (length > 0) q = Scale4(q, 1 / length);
        return EulerAngles(MatrixFrom(q));
    }

    /// Матриця повороту Rz·Ry·Rx (кути в радіанах), рядками.
    internal static double[] RotationMatrix(V3D angles)
    {
        var (cx, sx) = (Math.Cos(angles.X), Math.Sin(angles.X));
        var (cy, sy) = (Math.Cos(angles.Y), Math.Sin(angles.Y));
        var (cz, sz) = (Math.Cos(angles.Z), Math.Sin(angles.Z));
        var rx = new double[] { 1, 0, 0, 0, cx, -sx, 0, sx, cx };
        var ry = new double[] { cy, 0, sy, 0, 1, 0, -sy, 0, cy };
        var rz = new double[] { cz, -sz, 0, sz, cz, 0, 0, 0, 1 };
        return Multiply3(rz, Multiply3(ry, rx));
    }

    private static double[] Multiply3(double[] a, double[] b)
    {
        var r = new double[9];
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
            {
                var sum = 0.0;
                for (var k = 0; k < 3; k++) sum += a[i * 3 + k] * b[k * 3 + j];
                r[i * 3 + j] = sum;
            }
        return r;
    }

    private static V3D Apply(double[] r, V3D p) => new(
        r[0] * p.X + r[1] * p.Y + r[2] * p.Z,
        r[3] * p.X + r[4] * p.Y + r[5] * p.Z,
        r[6] * p.X + r[7] * p.Y + r[8] * p.Z);

    private static int Clamp(double value, int max) => (int)Math.Max(0, Math.Min(max, value));

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

    private static double Dot4(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3];

    private static double[] Scale4(double[] a, double s) => new[] { a[0] * s, a[1] * s, a[2] * s, a[3] * s };

    /// Кватерніон (x, y, z, w) з матриці повороту, рядками (метод Шепперда).
    private static double[] Quaternion(double[] m)
    {
        var trace = m[0] + m[4] + m[8];
        double x, y, z, w;
        if (trace > 0)
        {
            var s = Math.Sqrt(trace + 1) * 2;
            w = 0.25 * s; x = (m[7] - m[5]) / s; y = (m[2] - m[6]) / s; z = (m[3] - m[1]) / s;
        }
        else if (m[0] > m[4] && m[0] > m[8])
        {
            var s = Math.Sqrt(1 + m[0] - m[4] - m[8]) * 2;
            w = (m[7] - m[5]) / s; x = 0.25 * s; y = (m[1] + m[3]) / s; z = (m[2] + m[6]) / s;
        }
        else if (m[4] > m[8])
        {
            var s = Math.Sqrt(1 + m[4] - m[0] - m[8]) * 2;
            w = (m[2] - m[6]) / s; x = (m[1] + m[3]) / s; y = 0.25 * s; z = (m[5] + m[7]) / s;
        }
        else
        {
            var s = Math.Sqrt(1 + m[8] - m[0] - m[4]) * 2;
            w = (m[3] - m[1]) / s; x = (m[2] + m[6]) / s; y = (m[5] + m[7]) / s; z = 0.25 * s;
        }
        return new[] { x, y, z, w };
    }

    /// Матриця повороту з кватерніона (x, y, z, w), рядками.
    private static double[] MatrixFrom(double[] q)
    {
        var x = q[0]; var y = q[1]; var z = q[2]; var w = q[3];
        return new[]
        {
            1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w),
            2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w),
            2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y),
        };
    }

    /// Кути Ейлера для Rz·Ry·Rx з матриці.
    private static V3D EulerAngles(double[] m)
    {
        var y = Math.Asin(Math.Min(1, Math.Max(-1, -m[6])));
        if (Math.Abs(Math.Cos(y)) > 1e-6) return new V3D(Math.Atan2(m[7], m[8]), y, Math.Atan2(m[3], m[0]));
        return new V3D(0, y, Math.Atan2(-m[1], m[4]));
    }
}

public sealed partial class PPTXDocument
{
    /// GLB-моделі, розібрані раз; `null` — файла немає або він пошкоджений.
    private readonly Dictionary<string, Model3DAsset?> modelAssets = new(StringComparer.Ordinal);

    internal Model3DAsset? Model3DAssetOf(string part)
    {
        lock (cacheLock)
        {
            if (modelAssets.TryGetValue(part, out var cached)) return cached;
            var bytes = MediaData(part);
            var asset = bytes == null ? null : Model3DAsset.Load(bytes);
            modelAssets[part] = asset;
            return asset;
        }
    }

    /// Параметри моделі з `am3d:model3d` всередині `p:graphicFrame` (`mc:Choice`). `null`, якщо GLB не вказано.
    internal static Model3D? ReadModel3D(XmlElement frame, Dictionary<string, string> relations, string part)
    {
        if (First(frame, ".//*[local-name()='model3d']") is not { } modelElement) return null;
        if (EmbedID(modelElement) is not { } id || !relations.TryGetValue(id, out var target)) return null;

        static double? Number(XmlNode root, string xpath, string name) =>
            First(root, xpath) is { } node && SwiftText.ParseDouble(Attr(node, name) ?? "") is { } value ? value : null;
        // `n/d` — дріб у XML (`meterPerModelUnit`, масштаби, інтенсивність).
        static double? Fraction(XmlNode root, string xpath)
        {
            var n = Number(root, xpath, "n");
            var d = Number(root, xpath, "d");
            return n is { } numerator && d is { } denominator && denominator != 0 ? numerator / denominator : null;
        }
        // Кольори `scrgbClr` записано у сотих відсотка: 100000 — це 1.
        static V3D? Colour(XmlNode root, string xpath)
        {
            if (Number(root, xpath, "r") is not { } r || Number(root, xpath, "g") is not { } g || Number(root, xpath, "b") is not { } b)
                return null;
            return new V3D(r, g, b) * (1.0 / 100_000);
        }

        var eye = Number(modelElement, ".//*[local-name()='camera']/*[local-name()='pos']", "z") ?? 70_664_418;
        var fov = (Number(modelElement, ".//*[local-name()='perspective']", "fov") ?? 2_700_000) / 60_000;
        var unit = Fraction(modelElement, ".//*[local-name()='meterPerModelUnit']") ?? 1;
        const string trans = ".//*[local-name()='trans']";
        V3D Vector(string path) => new(
            Number(modelElement, trans + path, "dx") ?? 0,
            Number(modelElement, trans + path, "dy") ?? 0,
            Number(modelElement, trans + path, "dz") ?? 0);
        var pre = Vector("/*[local-name()='preTrans']");
        var post = Vector("/*[local-name()='postTrans']");
        double Axis(string name) => Fraction(modelElement, trans + "/*[local-name()='scale']/*[local-name()='" + name + "']") ?? 1;
        var scale = new V3D(Axis("sx"), Axis("sy"), Axis("sz"));
        // Поворот записано в 60 000-х градуса.
        double Angle(string name) => (Number(modelElement, trans + "/*[local-name()='rot']", name) ?? 0) / 60_000 * Math.PI / 180;
        var rotation = new V3D(Angle("ax"), Angle("ay"), Angle("az"));
        var viewport = Number(modelElement, ".//*[local-name()='objViewport']", "viewportSz") ?? 6_000_000;

        var ambient = 0.0;
        if (Colour(modelElement, ".//*[local-name()='ambientLight']/*[local-name()='clr']/*[local-name()='scrgbClr']") is { } tone)
            ambient = (tone.X + tone.Y + tone.Z) / 3;
        var lights = new List<Model3DLight>();
        foreach (var light in All(modelElement, ".//*[local-name()='ptLight']"))
        {
            if (Colour(light, "./*[local-name()='clr']/*[local-name()='scrgbClr']") is not { } colour) continue;
            if (Number(light, "./*[local-name()='pos']", "x") is not { } x
                || Number(light, "./*[local-name()='pos']", "y") is not { } y
                || Number(light, "./*[local-name()='pos']", "z") is not { } z) continue;
            lights.Add(new Model3DLight(new V3D(x, y, z), colour, Fraction(light, "./*[local-name()='intensity']") ?? 1));
        }

        return new Model3D(Resolve(target, part), rotation, pre, post, unit * 36_000_000, scale, viewport, eye, fov, ambient, lights);
    }
}
