// =============================================================================
//  PPTXTransitions.cs — маски відкриття, кадри переходу й morph
//  (з Presentation/PPTXTransitions.swift)
// =============================================================================
//  CGPath → SKPath, `context.clip()` → `canvas.ClipPath`. На Mac «зсередини до
//  центру» (`outward == false`) робиться двома контурами в один шлях — дірка
//  виходить від напрямку обходу; тут — явна різниця контурів (`SKPath.Op`), бо
//  напрямок обходу в Skia залежить від того, як шлях зібрано. Полотно Skia
//  вже «Y вниз» — перевертання, яке на Mac робиться при малюванні картинок,
//  тут не потрібне.
// =============================================================================

using SkiaSharp;

namespace Slovo.Core;

/// Маски відкриття: яка частина прямокутника вже видна на кроці `progress` (0…1).
///
/// Одні й ті самі маски — у переході слайда (`<p:wipe>`, `<p:split>`, `<p:circle>`…) і в ефектах входу чи виходу
/// об'єкта (`animEffect filter="wipe(left)"`). Малюємо в системі координат прямокутника: Y вниз.
public static class PPTXMasks
{
    public static SKPath Region(PPTXMask mask, double raw, SKRect r)
    {
        var p = (float)Math.Max(0, Math.Min(1, raw));
        var path = new SKPath();
        if (p <= 0) return path;
        if (p >= 1)
        {
            path.AddRect(r);
            return path;
        }
        float w = r.Width, h = r.Height, midX = r.MidX, midY = r.MidY;
        switch (mask.Kind)
        {
            case PPTXMask.MaskKind.Wipe:
                switch (mask.Side)
                {
                    case PPTXSide.Left: path.AddRect(SKRect.Create(r.Left, r.Top, w * p, h)); break;
                    case PPTXSide.Right: path.AddRect(SKRect.Create(r.Right - w * p, r.Top, w * p, h)); break;
                    case PPTXSide.Top: path.AddRect(SKRect.Create(r.Left, r.Top, w, h * p)); break;
                    case PPTXSide.Bottom: path.AddRect(SKRect.Create(r.Left, r.Bottom - h * p, w, h * p)); break;
                    default:
                    {
                        // Кутова смуга: півплощина, що росте від кута.
                        var travel = mask.Side.Travel();
                        var corner = new SKPoint(travel.Dx > 0 ? r.Left : r.Right, travel.Dy > 0 ? r.Top : r.Bottom);
                        var reach = (w + h) * p;
                        HalfPlane(corner, travel, reach, r, path);
                        break;
                    }
                }
                break;
            case PPTXMask.MaskKind.Split:
                if (mask.Vertical)
                {
                    // Вертикальна лінія розколу: смуги розходяться вздовж X.
                    var width = w * p;
                    if (mask.Outward) path.AddRect(SKRect.Create(midX - width / 2, r.Top, width, h));
                    else
                    {
                        path.AddRect(SKRect.Create(r.Left, r.Top, width / 2, h));
                        path.AddRect(SKRect.Create(r.Right - width / 2, r.Top, width / 2, h));
                    }
                }
                else
                {
                    var height = h * p;
                    if (mask.Outward) path.AddRect(SKRect.Create(r.Left, midY - height / 2, w, height));
                    else
                    {
                        path.AddRect(SKRect.Create(r.Left, r.Top, w, height / 2));
                        path.AddRect(SKRect.Create(r.Left, r.Bottom - height / 2, w, height / 2));
                    }
                }
                break;
            case PPTXMask.MaskKind.Blinds:
            {
                const int count = 6;
                for (var index = 0; index < count; index++)
                {
                    if (mask.Vertical)
                    {
                        var cell = w / count;
                        path.AddRect(SKRect.Create(r.Left + index * cell, r.Top, cell * p, h));
                    }
                    else
                    {
                        var cell = h / count;
                        path.AddRect(SKRect.Create(r.Left, r.Top + index * cell, w, cell * p));
                    }
                }
                break;
            }
            case PPTXMask.MaskKind.Box:
            {
                var q = mask.Outward ? p : 1 - p;
                using var box = new SKPath();
                box.AddRect(SKRect.Create(midX - w * q / 2, midY - h * q / 2, w * q, h * q));
                return Centered(box, mask.Outward, r, path);
            }
            case PPTXMask.MaskKind.Circle:
            {
                var radius = (float)(Math.Sqrt(w * w + h * h) / 2 * (mask.Outward ? p : 1 - p));
                using var circle = new SKPath();
                circle.AddOval(SKRect.Create(midX - radius, midY - radius, radius * 2, radius * 2));
                return Centered(circle, mask.Outward, r, path);
            }
            case PPTXMask.MaskKind.Diamond:
            {
                var q = mask.Outward ? p : 1 - p;
                using var diamond = new SKPath();
                diamond.MoveTo(midX - w * q, midY);
                diamond.LineTo(midX, midY - h * q);
                diamond.LineTo(midX + w * q, midY);
                diamond.LineTo(midX, midY + h * q);
                diamond.Close();
                return Centered(diamond, mask.Outward, r, path);
            }
            case PPTXMask.MaskKind.Plus:
            {
                var q = mask.Outward ? p : 1 - p;
                using var cross = new SKPath();
                cross.AddRect(SKRect.Create(r.Left, midY - h * q / 2, w, h * q));
                cross.AddRect(SKRect.Create(midX - w * q / 2, r.Top, w * q, h));
                return Centered(cross, mask.Outward, r, path);
            }
            case PPTXMask.MaskKind.Wedge:
            {
                var radius = (float)Math.Sqrt(w * w + h * h);
                var half = p * 180f;
                path.MoveTo(midX, midY);
                path.ArcTo(SKRect.Create(midX - radius, midY - radius, radius * 2, radius * 2), -90f - half, half * 2, false);
                path.Close();
                break;
            }
            case PPTXMask.MaskKind.Wheel:
            {
                var radius = (float)Math.Sqrt(w * w + h * h);
                var spokes = Math.Max(1, mask.Spokes);
                var oval = SKRect.Create(midX - radius, midY - radius, radius * 2, radius * 2);
                for (var index = 0; index < spokes; index++)
                {
                    var start = -90f + index * 360f / spokes;
                    path.MoveTo(midX, midY);
                    path.ArcTo(oval, start, p * 360f / spokes, false);
                    path.Close();
                }
                break;
            }
            case PPTXMask.MaskKind.Checker:
            {
                const int columns = 8, rows = 6;
                float cw = w / columns, ch = h / rows;
                for (var row = 0; row < rows; row++)
                {
                    for (var column = 0; column < columns; column++)
                    {
                        var odd = (row + column) % 2 == 1;
                        var local = odd ? Math.Max(0, p * 2 - 1) : Math.Min(1, p * 2);
                        if (local <= 0) continue;
                        if (mask.Vertical) path.AddRect(SKRect.Create(r.Left + column * cw, r.Top + row * ch, cw, ch * local));
                        else path.AddRect(SKRect.Create(r.Left + column * cw, r.Top + row * ch, cw * local, ch));
                    }
                }
                break;
            }
            case PPTXMask.MaskKind.Bars:
            {
                const int count = 24;
                for (var index = 0; index < count; index++)
                {
                    var threshold = Hash(index, 0) * 0.7;
                    var local = (float)Math.Max(0, Math.Min(1, (p - threshold) / 0.3));
                    if (local <= 0) continue;
                    if (mask.Vertical)
                    {
                        var cell = w / count;
                        path.AddRect(SKRect.Create(r.Left + index * cell, r.Top, cell, h * local));
                    }
                    else
                    {
                        var cell = h / count;
                        path.AddRect(SKRect.Create(r.Left, r.Top + index * cell, w * local, cell));
                    }
                }
                break;
            }
            case PPTXMask.MaskKind.Dissolve:
            {
                const int columns = 32, rows = 18;
                float cw = w / columns, ch = h / rows;
                for (var row = 0; row < rows; row++)
                    for (var column = 0; column < columns; column++)
                        if (Hash(column, row) < p)
                            path.AddRect(SKRect.Create(r.Left + column * cw, r.Top + row * ch, cw + 0.5f, ch + 0.5f));
                break;
            }
        }
        return path;
    }

    /// Рамка в центрі: ззовні — фігура росте, зсередини — лишається рамка навколо зникаючого центру
    /// (весь прямокутник мінус фігура).
    private static SKPath Centered(SKPath shape, bool outward, SKRect r, SKPath into)
    {
        if (outward)
        {
            into.AddPath(shape);
            return into;
        }
        using var whole = new SKPath();
        whole.AddRect(r);
        var hole = whole.Op(shape, SKPathOp.Difference);
        if (hole == null)
        {
            // Skia не змогла відняти — краще показати все, ніж нічого.
            into.AddRect(r);
            return into;
        }
        into.Dispose();
        return hole;
    }

    /// Півплощина від кута: усе, де (x−cx)·tx + (y−cy)·ty ≤ reach, обрізане прямокутником.
    private static void HalfPlane(SKPoint corner, (double Dx, double Dy) travel, double reach, SKRect r, SKPath path)
    {
        var corners = new[] { new SKPoint(r.Left, r.Top), new SKPoint(r.Right, r.Top), new SKPoint(r.Right, r.Bottom), new SKPoint(r.Left, r.Bottom) };
        double Distance(SKPoint point) => (point.X - corner.X) * travel.Dx + (point.Y - corner.Y) * travel.Dy;
        var output = new List<SKPoint>();
        for (var index = 0; index < corners.Length; index++)
        {
            var current = corners[index];
            var next = corners[(index + 1) % corners.Length];
            double dc = Distance(current) - reach, dn = Distance(next) - reach;
            if (dc <= 0) output.Add(current);
            if ((dc < 0 && dn > 0) || (dc > 0 && dn < 0))
            {
                var t = (float)(dc / (dc - dn));
                output.Add(new SKPoint(current.X + (next.X - current.X) * t, current.Y + (next.Y - current.Y) * t));
            }
        }
        if (output.Count == 0) return;
        path.MoveTo(output[0]);
        foreach (var point in output.Skip(1)) path.LineTo(point);
        path.Close();
    }

    /// Стійке «випадкове» число 0…1 з двох цілих: щоб кадр за кадром маска не мерехтіла.
    internal static double Hash(int a, int b)
    {
        unchecked
        {
            var x = (ulong)((long)a * 73_856_093L) ^ (ulong)((long)b * 19_349_663L) ^ 0x9E37_79B9_7F4A_7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D0_49BB_1331_11EBUL;
            x ^= x >> 31;
            return (double)(x % 10_000UL) / 10_000;
        }
    }
}

/// Кадри переходу між двома слайдами.
///
/// Усе, що повертають `Frame` і `MorphFrame`, — новий малюнок, який належить тому, хто викликав
/// (на Mac там ходять `CGImage`, що лічаться посиланнями, тут звільняти треба самим).
public static class PPTXTransitionRenderer
{
    /// Плавність, з якою PowerPoint веде перехід: повільно на початку й у кінці.
    public static double Eased(double t)
    {
        var x = Math.Max(0, Math.Min(1, t));
        return x * x * (3 - 2 * x);
    }

    /// Кадр переходу з готових картинок старого й нового слайда (усе, крім morph).
    public static SKBitmap? Frame(SKBitmap? old, SKBitmap @new, PPTXTransition transition, double raw, SizeD size)
    {
        var t = Math.Max(0, Math.Min(1, raw));
        if (t >= 1 || transition.IsInstant) return @new.Copy();
        var bitmap = MakeBitmap(size);
        if (bitmap == null) return null;
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        var width = (double)bitmap.Width;
        var height = (double)bitmap.Height;
        var rect = SKRect.Create(0, 0, bitmap.Width, bitmap.Height);

        void DrawImage(SKBitmap? image, double alpha = 1, double dx = 0, double dy = 0, double sx = 1, double sy = 1, double rotation = 0)
        {
            if (image == null) return;
            canvas.Save();
            canvas.Translate((float)(rect.MidX + dx), (float)(rect.MidY + dy));
            if (rotation != 0) canvas.RotateDegrees((float)(rotation * 180 / Math.PI));
            canvas.Scale((float)sx, (float)sy);
            using var paint = new SKPaint
            {
                Color = new SKColor(255, 255, 255, (byte)Math.Round(Math.Max(0, Math.Min(1, alpha)) * 255)),
                FilterQuality = SKFilterQuality.Medium,
            };
            canvas.DrawBitmap(image, SKRect.Create((float)(-width / 2), (float)(-height / 2), (float)width, (float)height), paint);
            canvas.Restore();
        }
        void FillBlack() => canvas.Clear(SKColors.Black);

        switch (transition.Kind)
        {
            case PPTXTransition.TransitionKind.Cut:
            case PPTXTransition.TransitionKind.Morph:
                DrawImage(@new);
                break;
            case PPTXTransition.TransitionKind.Fade:
                if (transition.ThroughBlack)
                {
                    FillBlack();
                    if (t < 0.5) DrawImage(old, 1 - t * 2); else DrawImage(@new, t * 2 - 1);
                }
                else
                {
                    DrawImage(old);
                    DrawImage(@new, t);
                }
                break;
            case PPTXTransition.TransitionKind.Push:
            {
                // Вміст їде в бік `travel`: старий уїжджає, новий приїжджає з протилежного боку.
                var v = transition.Side.Travel();
                DrawImage(old, 1, v.Dx * width * t, v.Dy * height * t);
                DrawImage(@new, 1, -v.Dx * width * (1 - t), -v.Dy * height * (1 - t));
                break;
            }
            case PPTXTransition.TransitionKind.Cover:
            {
                var v = transition.Side.Travel();
                DrawImage(old);
                DrawImage(@new, 1, -v.Dx * width * (1 - t), -v.Dy * height * (1 - t));
                break;
            }
            case PPTXTransition.TransitionKind.Pull:
            {
                var v = transition.Side.Travel();
                DrawImage(@new);
                DrawImage(old, 1, v.Dx * width * t, v.Dy * height * t);
                break;
            }
            case PPTXTransition.TransitionKind.Zoom:
                if (transition.ZoomIn)
                {
                    DrawImage(old, 1 - t);
                    var k = 0.2 + 0.8 * t;
                    DrawImage(@new, Math.Min(1, t * 1.5), 0, 0, k, k);
                }
                else
                {
                    DrawImage(@new);
                    var k = 1 + t * 0.8;
                    DrawImage(old, 1 - t, 0, 0, k, k);
                }
                break;
            case PPTXTransition.TransitionKind.Flip:
                FillBlack();
                if (t < 0.5) DrawImage(old, 1, 0, 0, Math.Max(0.001, Math.Cos(Math.PI * t)), 1);
                else DrawImage(@new, 1, 0, 0, Math.Max(0.001, Math.Cos(Math.PI * (1 - t))), 1);
                break;
            case PPTXTransition.TransitionKind.Spin:
            {
                DrawImage(old, 1 - t);
                var k = Math.Max(0.01, t);
                DrawImage(@new, Math.Min(1, t * 2), 0, 0, k, k, (1 - t) * Math.PI * 4);
                break;
            }
            case PPTXTransition.TransitionKind.Mask:
                DrawImage(old);
                if (transition.Mask is not { } mask)
                {
                    DrawImage(@new, t);
                    break;
                }
                canvas.Save();
                using (var region = PPTXMasks.Region(mask, t, rect))
                    canvas.ClipPath(region, SKClipOperation.Intersect, true);
                DrawImage(@new);
                canvas.Restore();
                break;
        }
        canvas.Flush();
        return bitmap;
    }

    private static SKBitmap? MakeBitmap(SizeD size)
    {
        var width = (int)Math.Round(size.Width, MidpointRounding.AwayFromZero);
        var height = (int)Math.Round(size.Height, MidpointRounding.AwayFromZero);
        if (width <= 0 || height <= 0) return null;
        return new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    // ── Morph ───────────────────────────────────────────────────────────────

    /// Кадр morph: однакові об'єкти двох слайдів пливуть з місця на місце, решта плавно зникає й з'являється.
    public static SKBitmap? MorphFrame(PPTXDocument.Slide old, PPTXDocument.Slide @new, PPTXDocument document, double raw, SizeD size,
                                       PPTXPlaybackState? oldState = null, PPTXPlaybackState? newState = null, string option = "byObject")
    {
        var t = Eased(raw);
        if (raw >= 1) return PPTXRenderer.Image(@new, document, size, newState);
        if (raw <= 0) return PPTXRenderer.Image(old, document, size, oldState);

        var oldAll = Shown(old, oldState);
        var newAll = Shown(@new, newState);
        var shared = SharedDecorations(oldAll, newAll);
        var oldShapes = oldAll.Where((_, index) => !shared.Old.Contains(index)).ToList();
        var newShapes = newAll.Where((_, index) => !shared.New.Contains(index)).ToList();
        var matches = Match(oldShapes, newShapes);
        var matchedOld = new HashSet<int>(matches.Values);

        // Спільні прикраси стоять на місці — першими, над фоном.
        var layers = shared.New.OrderBy(index => index)
            .Select(index => new PPTXRenderer.Layer(newAll[index], new PPTXShapeState())).ToList();
        // Зникаючі — під усім.
        for (var index = 0; index < oldShapes.Count; index++)
        {
            if (matchedOld.Contains(index)) continue;
            layers.Add(new PPTXRenderer.Layer(oldShapes[index], new PPTXShapeState { Opacity = 1 - t }));
        }
        for (var index = 0; index < newShapes.Count; index++)
        {
            var shape = newShapes[index];
            if (!matches.TryGetValue(index, out var oldIndex))
            {
                layers.Add(new PPTXRenderer.Layer(shape, new PPTXShapeState { Opacity = t }));
                continue;
            }
            var before = oldShapes[oldIndex];
            layers.AddRange(MorphLayers(before, shape, SameLook(before, shape), t));
        }
        return PPTXRenderer.Compose(new[] { (old.Background, 1.0), (@new.Background, t) }, layers, document, size);
    }

    /// Те, чого на екрані немає (ще не з'явилося ефектом, значок звуку), у перетіканні не бере участі.
    internal static List<PPTXDocument.Shape> Shown(PPTXDocument.Slide slide, PPTXPlaybackState? state)
    {
        var hidden = slide.HiddenInShow;
        return slide.Shapes.Where(shape =>
        {
            if (shape.IsDecoration) return true;
            if (hidden.Contains(shape.Id)) return false;
            if (state != null && !PPTXRenderer.Combined(state, shape).Visible) return false;
            return true;
        }).ToList();
    }

    /// Прикраси, що однаково стоять на обох слайдах (та сама назва, місце й контур), — їхні номери в першому і в другому
    /// слайді. Вони не перетікають: лежать на місці, як у PowerPoint (фіолетовий фон і біла рамка «Титульного слайда»
    /// не міняються, поки міняється слайд). Як `sharedDecorations` на Mac.
    internal static (HashSet<int> Old, HashSet<int> New) SharedDecorations(IReadOnlyList<PPTXDocument.Shape> old,
                                                                          IReadOnlyList<PPTXDocument.Shape> @new)
    {
        var oldIndices = new HashSet<int>();
        var newIndices = new HashSet<int>();
        for (var i = 0; i < old.Count; i++)
        {
            var o = old[i];
            if (!o.IsDecoration || o.Name.Length == 0) continue;
            for (var j = 0; j < @new.Count; j++)
            {
                if (newIndices.Contains(j)) continue;
                var n = @new[j];
                if (!n.IsDecoration || n.Name != o.Name || n.Frame != o.Frame || n.Outline != o.Outline) continue;
                oldIndices.Add(i);
                newIndices.Add(j);
                break;
            }
        }
        return (oldIndices, newIndices);
    }

    /// Шари однієї пари на частці `t`: рамка, поворот і обрізка пливуть; однаковий вигляд — один шар (колір
    /// заливки пливе), інакше стара розчиняється в нову.
    internal static List<PPTXRenderer.Layer> MorphLayers(PPTXDocument.Shape before, PPTXDocument.Shape shape, bool same, double t)
    {
        var fromShape = before.Clone();
        var toShape = shape.Clone();
        var frame = Lerp(before.Frame, shape.Frame, t);
        var rotation = LerpAngle(before.Rotation, shape.Rotation, t);
        var crop = Lerp(before.Crop, shape.Crop, t);
        // 3D-модель: поворот іде сферично (кватерніони), зсуви — лінійно (як на Mac).
        Model3D? model = null;
        if (before.Model is { } modelBefore && shape.Model is { } modelAfter)
        {
            model = modelAfter with
            {
                Rotation = PPTXModel3DRenderer.SlerpRotation(modelBefore.Rotation, modelAfter.Rotation, t),
                PreTrans = modelBefore.PreTrans + (modelAfter.PreTrans - modelBefore.PreTrans) * t,
                PostTrans = modelBefore.PostTrans + (modelAfter.PostTrans - modelBefore.PostTrans) * t,
            };
        }
        foreach (var s in new[] { fromShape, toShape })
        {
            s.Frame = frame;
            s.Rotation = rotation;
            s.Crop = crop;
            if (model != null) s.Model = model;
        }
        if (same)
        {
            // Колір заливки пливе між двома значеннями.
            if (before.Fill is PPTXDocument.Fill.Solid a && shape.Fill is PPTXDocument.Fill.Solid b)
                toShape.Fill = new PPTXDocument.Fill.Solid(Mix(a.Color, b.Color, t));
            return new List<PPTXRenderer.Layer> { new(toShape, new PPTXShapeState()) };
        }
        return new List<PPTXRenderer.Layer>
        {
            new(fromShape, new PPTXShapeState { Opacity = 1 - t }),
            new(toShape, new PPTXShapeState { Opacity = t }),
        };
    }

    /// Пари «новий ← старий». Збіг за ім'ям `!!…`, за тією самою картинкою, тим самим текстом, потім за видом.
    internal static Dictionary<int, int> Match(IReadOnlyList<PPTXDocument.Shape> old, IReadOnlyList<PPTXDocument.Shape> @new)
    {
        var result = new Dictionary<int, int>();
        var taken = new HashSet<int>();
        // Тексти рахуємо один раз на фігуру: кожна пара збирала б їх заново.
        var oldTexts = old.Select(PlainText).ToArray();
        var newTexts = @new.Select(PlainText).ToArray();
        for (var newIndex = 0; newIndex < @new.Count; newIndex++)
        {
            var candidate = @new[newIndex];
            (int Index, double Score)? best = null;
            for (var oldIndex = 0; oldIndex < old.Count; oldIndex++)
            {
                if (taken.Contains(oldIndex)) continue;
                var other = old[oldIndex];
                var score = Score(other, candidate, oldTexts[oldIndex], newTexts[newIndex]);
                if (!(score > 0)) continue;
                // Серед рівних — ближчий за місцем.
                var near = 1 - Math.Min(1, Math.Sqrt(Math.Pow(other.Frame.X + other.Frame.Width / 2 - (candidate.Frame.X + candidate.Frame.Width / 2), 2)
                                                     + Math.Pow(other.Frame.Y + other.Frame.Height / 2 - (candidate.Frame.Y + candidate.Frame.Height / 2), 2)));
                var total = score + near;
                if (best == null || total > best.Value.Score) best = (oldIndex, total);
            }
            if (best is { } found)
            {
                result[newIndex] = found.Index;
                taken.Add(found.Index);
            }
        }
        return result;
    }

    private static double Score(PPTXDocument.Shape a, PPTXDocument.Shape b, string ta, string tb)
    {
        // Та сама 3D-модель (один GLB) на двох слайдах — одна деталь, що повертається.
        if (a.Model is { } ma && b.Model is { } mb) return ma.Part == mb.Part ? 150 : 0;
        if (a.Name.StartsWith("!!", StringComparison.Ordinal) && a.Name == b.Name) return 200;
        if (a.Fill is PPTXDocument.Fill.Picture pa && b.Fill is PPTXDocument.Fill.Picture pb) return pa.Part == pb.Part ? 100 : 0;
        if (ta.Length > 0 || tb.Length > 0)
        {
            if (ta == tb) return 80;
            // Той самий напис, трохи змінений: збігаються перші слова.
            var wa = ta.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var wb = tb.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (wa.Length > 0 && wb.Length > 0 && wa[0] == wb[0]) return 30;
            return 0;
        }
        // Без тексту й картинки: однакова форма й заливка.
        if (a.Outline == b.Outline && a.Paragraphs.Count == 0 && b.Paragraphs.Count == 0)
        {
            if (a.Fill is PPTXDocument.Fill.Solid ca && b.Fill is PPTXDocument.Fill.Solid cb)
                return ColorDistance(ca.Color, cb.Color) < 0.25 ? 20 : 10;
            if (a.Fill is PPTXDocument.Fill.NoneCase && b.Fill is PPTXDocument.Fill.NoneCase) return 5;
        }
        return 0;
    }

    private static string PlainText(PPTXDocument.Shape shape) =>
        string.Join(" ", shape.Paragraphs.Select(paragraph => string.Concat(paragraph.Runs.Select(run => run.Text)))).Trim();

    /// Чи однаковий вигляд (картинка, текст) — тоді досить одного шару, а не перетікання двох.
    internal static bool SameLook(PPTXDocument.Shape a, PPTXDocument.Shape b)
    {
        // 3D-модель з того самого GLB — одна деталь: повертається, а не розчиняється.
        if (a.Model is { } ma && b.Model is { } mb) return ma.Part == mb.Part;
        // Прикраса розмітки з тим самим місцем і назвою — та сама на обох слайдах.
        if (a.IsDecoration && b.IsDecoration && a.Name == b.Name && a.Frame == b.Frame) return true;
        if (PlainText(a) != PlainText(b)) return false;
        return (a.Fill, b.Fill) switch
        {
            (PPTXDocument.Fill.Picture pa, PPTXDocument.Fill.Picture pb) => pa.Part == pb.Part,
            (PPTXDocument.Fill.Solid, PPTXDocument.Fill.Solid) => true,
            (PPTXDocument.Fill.NoneCase, PPTXDocument.Fill.NoneCase) => true,
            (PPTXDocument.Fill.GradientCase, PPTXDocument.Fill.GradientCase) => true,
            _ => false,
        };
    }

    internal static double Lerp(double a, double b, double t) => a + (b - a) * t;

    internal static RectD Lerp(RectD a, RectD b, double t) =>
        new(Lerp(a.X, b.X, t), Lerp(a.Y, b.Y, t), Lerp(a.Width, b.Width, t), Lerp(a.Height, b.Height, t));

    internal static PPTXDocument.Crop Lerp(PPTXDocument.Crop a, PPTXDocument.Crop b, double t) =>
        new(Lerp(a.Left, b.Left, t), Lerp(a.Top, b.Top, t), Lerp(a.Right, b.Right, t), Lerp(a.Bottom, b.Bottom, t));

    /// Поворот найкоротшим шляхом.
    internal static double LerpAngle(double a, double b, double t)
    {
        var delta = (b - a) % 360;
        if (delta > 180) delta -= 360;
        if (delta < -180) delta += 360;
        return a + delta * t;
    }

    internal static SlideStyle.RGBA Mix(SlideStyle.RGBA a, SlideStyle.RGBA b, double t) =>
        new(a.Red + (b.Red - a.Red) * t, a.Green + (b.Green - a.Green) * t, a.Blue + (b.Blue - a.Blue) * t, a.Alpha + (b.Alpha - a.Alpha) * t);

    internal static double ColorDistance(SlideStyle.RGBA a, SlideStyle.RGBA b) =>
        Math.Sqrt(Math.Pow(a.Red - b.Red, 2) + Math.Pow(a.Green - b.Green, 2) + Math.Pow(a.Blue - b.Blue, 2)) / Math.Sqrt(3);
}
