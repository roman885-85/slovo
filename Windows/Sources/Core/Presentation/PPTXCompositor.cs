// =============================================================================
//  PPTXCompositor.cs — швидкі кадри анімації й morph
//  (з Presentation/PPTXCompositor.swift і PPTXGPU.swift)
// =============================================================================
//  Раніше кожен кадр кроку анімації чи перетікання малював увесь слайд наново —
//  фон, картинки з тінями, весь текст. Тепер те, що в цьому кроці не рухається,
//  малюється один раз (шари «до» і «після» рухомих фігур), а кожна рухома
//  фігура — один раз у свою картинку. Кадр лише складає готові картинки з
//  рухом, масштабом, поворотом, маскою й прозорістю анімації. Кінцевий нерухомий
//  кадр і далі малює `PPTXRenderer.Image` — точно, як мініатюра.
//
//  Відмінність від Mac: Mac складає кадр на відеокарті (Core Image + Metal), бо
//  CoreGraphics на процесорі складає картинки з прозорістю й зсувом на півточки
//  повільно (18–38 мс на картинку на весь кадр). Растр Skia кладе картинку на весь
//  кадр за 1,3–3,8 мс, на прозорості 0,5 — за 5–17 (заміри 29.11.2026, 1920×1080,
//  завантажена машина; решта — у ПАРИТЕТ.md), тож складає процесор
//  (`PPTXFrameAssembler.Render`), а в залі з двома кадрами в роботі виходить
//  ~25–30 кадрів/с. Картинки — `SKImage` (незмінні, їх можна малювати з кількох
//  потоків одночасно); план звільняє їх сам (`Dispose`).
// =============================================================================

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Slovo.Core;

/// Одна картинка на кадрі: де вона лежить (точки кадру, Y вниз), як її зсунуто, повернуто й масштабовано
/// (перетворення в тих самих точках, поверх місця) і з якою прозорістю. `Owned` — картинку намальовано для цього
/// кадру (шматок процесором): її звільняє складання.
public readonly record struct PPTXFrameOp(SKImage Image, SKRect Bounds, SKMatrix Transform, double Alpha = 1, bool Owned = false)
{
    public PPTXFrameOp(SKImage image, SKRect bounds, double alpha = 1) : this(image, bounds, SKMatrix.Identity, alpha) { }
}

/// Складання кадру з готових картинок — растр Skia на процесорі (на Mac — Core Image на Metal, див. шапку файла).
public static class PPTXFrameAssembler
{
    /// Кадр розміру `size` із шматків по черзі. Новий малюнок належить тому, хто викликав.
    ///
    /// Заміри растру Skia (1920×1080, `--section presentation-bench`): картинка на весь кадр як є — кілька мілісекунд,
    /// а зі зсувом на півточки — у 3–4 рази довше (кожен піксель фільтрується з чотирьох). Тому шматок, що лише
    /// зсунутий, кладеться на цілі точки (≤ 0,5 точки — оком не видно, а кадр — копія рядків), фільтр — лише там, де
    /// є масштаб чи поворот; перший шматок на весь кадр (фон) просто копіюється, без очищення й змішування.
    public static SKBitmap? Render(IReadOnlyList<PPTXFrameOp> ops, SizeD size)
    {
        try
        {
            var width = (int)Math.Round(size.Width, MidpointRounding.AwayFromZero);
            var height = (int)Math.Round(size.Height, MidpointRounding.AwayFromZero);
            if (width <= 0 || height <= 0) return null;
            var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bitmap);
            using var exact = new SKPaint { FilterQuality = SKFilterQuality.None, IsAntialias = false };
            using var filtered = new SKPaint { FilterQuality = SKFilterQuality.Low, IsAntialias = true };
            var first = true;
            foreach (var op in ops)
            {
                if (!(op.Alpha > 0.001)) continue;
                var alpha = (byte)Math.Round(Math.Clamp(op.Alpha, 0, 1) * 255);
                var m = op.Transform;
                var shifted = m.ScaleX == 1 && m.ScaleY == 1 && m.SkewX == 0 && m.SkewY == 0 && m.Persp0 == 0 && m.Persp1 == 0
                              && op.Bounds.Width == op.Image.Width && op.Bounds.Height == op.Image.Height;
                if (shifted)
                {
                    var left = (float)Math.Round(op.Bounds.Left + m.TransX);
                    var top = (float)Math.Round(op.Bounds.Top + m.TransY);
                    var place = SKRect.Create(left, top, op.Image.Width, op.Image.Height);
                    if (first && alpha == 255 && left <= 0 && top <= 0 && place.Right >= width && place.Bottom >= height)
                    {
                        // Фон на весь кадр — копією: очищати й змішувати нема з чим.
                        exact.BlendMode = SKBlendMode.Src;
                        exact.Color = SKColors.White;
                        canvas.DrawImage(op.Image, place, exact);
                        exact.BlendMode = SKBlendMode.SrcOver;
                    }
                    else
                    {
                        if (first) canvas.Clear(SKColors.Transparent);
                        exact.Color = new SKColor(255, 255, 255, alpha);
                        canvas.DrawImage(op.Image, place, exact);
                    }
                }
                else
                {
                    if (first) canvas.Clear(SKColors.Transparent);
                    filtered.Color = new SKColor(255, 255, 255, alpha);
                    canvas.SetMatrix(m);
                    canvas.DrawImage(op.Image, op.Bounds, filtered);
                    canvas.ResetMatrix();
                }
                first = false;
            }
            if (first) canvas.Clear(SKColors.Transparent);
            canvas.Flush();
            return bitmap;
        }
        finally
        {
            foreach (var op in ops) if (op.Owned) op.Image.Dispose();
        }
    }
}

/// Швидкі кадри анімації й morph: слайд не перемальовується цілком тридцять разів на секунду.
public static class PPTXCompositor
{
    /// Фігура, намальована один раз у свою картинку, і де ця картинка лежить на кадрі (точки, Y вниз).
    public sealed class Sprite : IDisposable
    {
        public SKImage Image { get; }
        public SKRect Bounds { get; }
        public Sprite(SKImage image, SKRect bounds) { Image = image; Bounds = bounds; }
        public void Dispose() => Image.Dispose();
    }

    /// Рамка фігури в точках кадру — так само, як її рахує `PPTXRenderer.DrawLayer`.
    internal static SKRect PixelRect(PPTXDocument.Shape shape, SizeD size) =>
        SKRect.Create((float)(shape.Frame.X * size.Width), (float)(shape.Frame.Y * size.Height),
                      (float)(shape.Frame.Width * size.Width), (float)(shape.Frame.Height * size.Height));

    /// Найменша рамка з цілих точок, у яку вміщається `rect` (`CGRect.integral`).
    internal static SKRectI Integral(SKRect rect) =>
        new((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top), (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));

    /// Растр → незмінна картинка без копії (растр стає незмінним, і образ тримає його пам'ять сам).
    internal static SKImage ToImage(SKBitmap bitmap)
    {
        try
        {
            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    /// Прозоре полотно під шматок кадру `box`: точки слайда, лівий верхній кут `box` — у куті полотна.
    private static SKBitmap Blank(SKRectI box) =>
        new(new SKImageInfo(box.Width, box.Height, SKColorType.Bgra8888, SKAlphaType.Premul));

    /// Фігура в окрему картинку — без руху анімації, з тими абзацами, що зараз видно. `unrotated` — без власного
    /// повороту (morph повертає сам). `null` — від фігури на кадрі нічого не видно.
    internal static Sprite? SpriteOf(PPTXDocument.Shape original, Dictionary<int, PPTXShapeState.ParagraphState>? paragraphs,
                                     PPTXDocument document, SizeD size, bool unrotated = false)
    {
        var shape = original;
        if (unrotated && shape.Rotation != 0)
        {
            shape = original.Clone();
            shape.Rotation = 0;
        }
        var box = EstimatedBox(shape, size);
        if (box.Width < 1 || box.Height < 1) return null;
        var bitmap = Blank(box);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(-box.Left, -box.Top);
            var state = new PPTXShapeState();
            if (paragraphs != null) state.Paragraphs = new Dictionary<int, PPTXShapeState.ParagraphState>(paragraphs);
            PPTXRenderer.DrawLayer(new PPTXRenderer.Layer(shape, state), document, canvas, size, null);
            canvas.Flush();
        }
        if (UsedArea(bitmap) is not { } used)
        {
            bitmap.Dispose();
            return null;
        }
        var whole = ToImage(bitmap);
        if (used.Width == box.Width && used.Height == box.Height) return new Sprite(whole, SKRect.Create(box.Left, box.Top, box.Width, box.Height));
        // Обрізка за непрозорими пікселями: на кадр ляже лише те, що намальовано.
        var cropped = whole.Subset(used);
        if (cropped == null) return new Sprite(whole, SKRect.Create(box.Left, box.Top, box.Width, box.Height));
        whole.Dispose();
        return new Sprite(cropped, SKRect.Create(box.Left + used.Left, box.Top + used.Top, used.Width, used.Height));
    }

    /// Де на кадрі може бути видно фігуру (точки, Y вниз): рамка з поворотом, тінями й запасом на текст, що
    /// виходить за рамку.
    internal static SKRectI EstimatedBox(PPTXDocument.Shape shape, SizeD size)
    {
        var rect = PixelRect(shape, size);
        var box = rect;
        if (shape.Rotation != 0) box = SKMatrix.CreateRotationDegrees((float)shape.Rotation, rect.MidX, rect.MidY).MapRect(rect);
        var pad = 4.0 + shape.StrokeWidth * size.Height;
        foreach (var shadow in new[] { shape.Shadow, shape.TextShadow })
            if (shadow is { } s)
                pad += s.Blur * size.Height * 2 + Math.Max(Math.Abs(s.Offset.Width), Math.Abs(s.Offset.Height)) * size.Height;
        box.Inflate((float)pad, (float)pad);
        var limit = SKRect.Create(-(float)size.Width * 0.25f, -(float)size.Height * 0.25f, (float)size.Width * 1.5f, (float)size.Height * 1.5f);
        // Текст без автопідгонки виходить за свою рамку як завгодно далеко (великий заголовок у тонкій рамці — на
        // пів слайда): для фігури з текстом — увесь кадр із запасом, зайве потім обріже `UsedArea`.
        if (shape.Paragraphs.Count > 0) return Integral(limit);
        if (!box.IntersectsWith(limit)) return SKRectI.Empty;
        box.Intersect(limit);
        return Integral(box);
    }

    /// Рух анімації фігури (зсув, поворот, масштаб навколо центру) — як у `PPTXRenderer.DrawLayer`.
    internal static SKMatrix Motion(PPTXDocument.Shape shape, PPTXShapeState state, SizeD size)
    {
        if (state.Dx == 0 && state.Dy == 0 && state.ScaleX == 1 && state.ScaleY == 1 && state.Rotation == 0) return SKMatrix.Identity;
        var rect = PixelRect(shape, size);
        var m = SKMatrix.CreateTranslation((float)(state.Dx * size.Width + rect.MidX), (float)(state.Dy * size.Height + rect.MidY));
        if (state.Rotation != 0) m = m.PreConcat(SKMatrix.CreateRotationDegrees((float)state.Rotation));
        m = m.PreConcat(SKMatrix.CreateScale((float)state.ScaleX, (float)state.ScaleY));
        return m.PreConcat(SKMatrix.CreateTranslation(-rect.MidX, -rect.MidY));
    }

    /// Шматок кадру, який доводиться малювати щокадру (маска, поява абзацами, кадр ролика, текст, що міняє рамку):
    /// лише в межах `region`, а не на весь кадр.
    internal static PPTXFrameOp? CpuPiece(SKRect region, SizeD size, Action<SKCanvas> draw)
    {
        var whole = SKRect.Create(0, 0, (float)size.Width, (float)size.Height);
        if (!region.IntersectsWith(whole)) return null;
        var clipped = region;
        clipped.Intersect(whole);
        var box = Integral(clipped);
        if (box.Width < 1 || box.Height < 1) return null;
        var bitmap = Blank(box);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(-box.Left, -box.Top);
            draw(canvas);
            canvas.Flush();
        }
        return new PPTXFrameOp(ToImage(bitmap), SKRect.Create(box.Left, box.Top, box.Width, box.Height), SKMatrix.Identity, 1, true);
    }

    /// Готова картинка фігури зі станом анімації як шматок кадру. Маска (шторка, коло) — малюванням у межах фігури,
    /// решта (рух, масштаб, поворот, прозорість) — складанням.
    internal static PPTXFrameOp? Op(Sprite sprite, PPTXDocument.Shape shape, PPTXShapeState state, SizeD size)
    {
        if (!state.Visible || !(state.Opacity > 0.001) || !(state.ScaleX > 0.0001) || !(state.ScaleY > 0.0001)) return null;
        if (state.Reveal != null)
        {
            var region = Motion(shape, state, size).MapRect(sprite.Bounds);
            return CpuPiece(region, size, canvas => Draw(sprite, shape, state, canvas, size));
        }
        return new PPTXFrameOp(sprite.Image, sprite.Bounds, Motion(shape, state, size), state.Opacity);
    }

    /// Де на полотні щось намальовано (рядок 0 — верх). `null` — полотно порожнє.
    internal static SKRectI? UsedArea(SKBitmap bitmap)
    {
        int width = bitmap.Width, height = bitmap.Height;
        var pixels = MemoryMarshal.Cast<byte, uint>(bitmap.GetPixelSpan());
        var row = bitmap.RowBytes / 4;
        int top = -1, bottom = -1, left = width, right = -1;
        for (var y = 0; y < height; y++)
        {
            var line = pixels.Slice(y * row, width);
            var first = -1;
            for (var x = 0; x < width; x++) if (line[x] >> 24 != 0) { first = x; break; }
            if (first < 0) continue;
            var last = first;
            for (var x = width - 1; x >= first; x--) if (line[x] >> 24 != 0) { last = x; break; }
            if (top < 0) top = y;
            bottom = y;
            left = Math.Min(left, first);
            right = Math.Max(right, last);
        }
        if (top < 0 || right < left) return null;
        return new SKRectI(left, top, right + 1, bottom + 1);
    }

    /// Готова картинка фігури зі станом анімації — ті самі рух, поворот, масштаб, маска й прозорість, що в
    /// `PPTXRenderer.DrawLayer`.
    internal static void Draw(Sprite sprite, PPTXDocument.Shape shape, PPTXShapeState state, SKCanvas canvas, SizeD size)
    {
        if (!state.Visible || !(state.Opacity > 0.001) || !(state.ScaleX > 0.0001) || !(state.ScaleY > 0.0001)) return;
        var rect = PixelRect(shape, size);
        canvas.Save();
        if (state.Dx != 0 || state.Dy != 0 || state.ScaleX != 1 || state.ScaleY != 1 || state.Rotation != 0)
        {
            canvas.Translate((float)(state.Dx * size.Width + rect.MidX), (float)(state.Dy * size.Height + rect.MidY));
            if (state.Rotation != 0) canvas.RotateDegrees((float)state.Rotation);
            canvas.Scale((float)state.ScaleX, (float)state.ScaleY);
            canvas.Translate(-rect.MidX, -rect.MidY);
        }
        if (state.Reveal is { } reveal)
        {
            var inflated = SKRect.Create(rect.Left - 1, rect.Top - 1, rect.Width + 2, rect.Height + 2);
            using var region = PPTXMasks.Region(reveal.Mask, reveal.Progress, inflated);
            if (reveal.Leaving)
            {
                using var outside = new SKPath();
                outside.AddRect(SKRect.Create(rect.Left - (float)size.Width, rect.Top - (float)size.Height,
                                              rect.Width + 2 * (float)size.Width, rect.Height + 2 * (float)size.Height));
                using var visible = outside.Op(region, SKPathOp.Difference);
                canvas.ClipPath(visible ?? outside, SKClipOperation.Intersect, true);
            }
            else
            {
                canvas.ClipPath(region, SKClipOperation.Intersect, true);
            }
        }
        using var paint = new SKPaint
        {
            FilterQuality = SKFilterQuality.Low,
            IsAntialias = true,
            Color = new SKColor(255, 255, 255, (byte)Math.Round(Math.Clamp(state.Opacity, 0, 1) * 255)),
        };
        canvas.DrawImage(sprite.Image, sprite.Bounds, paint);
        canvas.Restore();
    }
}

// ── Крок анімації ───────────────────────────────────────────────────────────

/// Готовий до кадрів крок анімації одного слайда: шари без руху вже намальовані, рухомі фігури — у своїх картинках.
/// Будується раз на крок (зазвичай заздалегідь, поки слайд стоїть), кадр — `Frame(state)`. Кадри можна малювати з
/// двох потоків одночасно; звільняти (`Dispose`) — коли жоден потік його вже не малює.
public sealed class PPTXStepPlan : IDisposable
{
    private abstract record Item;
    /// Шар фігур, що в цьому кроці не рухаються (перший — разом із фоном), і де він лежить на кадрі. Шар над
    /// рухомою фігурою обрізано за намальованим: інакше кожен кадр змішував би весь прозорий кадр.
    private sealed record Still(SKImage Image, SKRect Bounds) : Item;
    /// Рухома фігура, намальована один раз.
    private sealed record Moving(PPTXDocument.Shape Shape, PPTXCompositor.Sprite? Sprite) : Item;
    /// Фігура, яку доводиться малювати щокадру (поява абзацами, кадр ролика), і де вона на кадрі без руху.
    private sealed record Live(PPTXDocument.Shape Shape, SKRect Bounds) : Item;

    public int Step { get; }
    public SizeD Size { get; }
    private readonly List<Item> items = new();
    private readonly PPTXDocument document;
    private readonly IReadOnlySet<int> hidden;

    /// Скільки фігур малюється картинкою і скільки щокадру — для перевірки.
    public int Sprites => items.Count(item => item is Moving);
    public int LiveShapes => items.Count(item => item is Live);
    public int StillLayers => items.Count(item => item is Still);

    /// План кроку `step`; `null` — такого кроку немає.
    public static PPTXStepPlan? Make(PPTXDocument.Slide slide, PPTXDocument document, SizeD size, int step) =>
        step >= 0 && step < slide.Timeline.Steps.Count ? new PPTXStepPlan(slide, document, size, step) : null;

    private PPTXStepPlan(PPTXDocument.Slide slide, PPTXDocument document, SizeD size, int index)
    {
        var timeline = slide.Timeline;
        Step = index;
        Size = size;
        this.document = document;
        var behaviors = timeline.Steps[index].Behaviors;
        var targets = behaviors.Select(b => b.Target.ShapeID).ToHashSet();
        var byParagraph = behaviors.Where(b => b.Target.Paragraphs != null).Select(b => b.Target.ShapeID).ToHashSet();
        var @base = timeline.State(slide, index);
        hidden = slide.HiddenInShow;

        var run = new List<PPTXRenderer.Layer>();
        var first = true;
        void Flush()
        {
            SKBitmap? bitmap = null;
            if (first)
            {
                bitmap = PPTXRenderer.Compose(new[] { (slide.Background, 1.0) }, run, document, size);
                first = false;
            }
            else if (run.Count > 0)
            {
                var width = (int)Math.Round(size.Width, MidpointRounding.AwayFromZero);
                var height = (int)Math.Round(size.Height, MidpointRounding.AwayFromZero);
                if (width > 0 && height > 0)
                {
                    bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
                    using var canvas = new SKCanvas(bitmap);
                    canvas.Clear(SKColors.Transparent);
                    foreach (var layer in run) PPTXRenderer.DrawLayer(layer, document, canvas, size, null);
                    canvas.Flush();
                }
            }
            if (bitmap != null)
            {
                var used = items.Count == 0 ? new SKRectI(0, 0, bitmap.Width, bitmap.Height) : PPTXCompositor.UsedArea(bitmap);
                if (used is not { } area) bitmap.Dispose();
                else
                {
                    var image = PPTXCompositor.ToImage(bitmap);
                    if (area.Width != image.Width || area.Height != image.Height)
                    {
                        var cropped = image.Subset(area);
                        if (cropped != null)
                        {
                            image.Dispose();
                            image = cropped;
                        }
                        else area = new SKRectI(0, 0, image.Width, image.Height);
                    }
                    items.Add(new Still(image, SKRect.Create(area.Left, area.Top, area.Width, area.Height)));
                }
            }
            run = new List<PPTXRenderer.Layer>();
        }
        foreach (var shape in slide.Shapes)
        {
            var moving = !shape.IsDecoration && !hidden.Contains(shape.Id)
                         && (targets.Contains(shape.Id) || shape.Ancestry.Any(targets.Contains));
            if (!moving)
            {
                var own = new PPTXShapeState();
                if (!shape.IsDecoration)
                {
                    own = PPTXRenderer.Combined(@base, shape);
                    if (hidden.Contains(shape.Id)) own.Visible = false;
                }
                run.Add(new PPTXRenderer.Layer(shape, own));
                continue;
            }
            Flush();
            if (shape.IsVideo || byParagraph.Contains(shape.Id) || shape.Ancestry.Any(byParagraph.Contains))
            {
                // Межі — за картинкою фігури з усіма абзацами: текст буває далеко за рамкою.
                using var whole = shape.IsVideo ? null : PPTXCompositor.SpriteOf(shape, null, document, size);
                var region = whole?.Bounds ?? PPTXCompositor.PixelRect(shape, size);
                region.Inflate(4, 4);
                items.Add(new Live(shape, region));
            }
            else
            {
                var paragraphs = @base.Shapes.TryGetValue(shape.Id, out var own) ? own.Paragraphs : null;
                items.Add(new Moving(shape, PPTXCompositor.SpriteOf(shape, paragraphs, document, size)));
            }
        }
        Flush();
    }

    /// Кадр кроку зі станом анімації `state` (`PPTXTimeline.State(… active)`); `overlays` — кадри роликів.
    public SKBitmap? Frame(PPTXPlaybackState state, IReadOnlyDictionary<int, SKBitmap>? overlays = null) =>
        PPTXFrameAssembler.Render(Ops(state, overlays), Size);

    /// Те саме складання — шматками, які лишається покласти один на одного.
    public List<PPTXFrameOp> Ops(PPTXPlaybackState state, IReadOnlyDictionary<int, SKBitmap>? overlays = null)
    {
        var result = new List<PPTXFrameOp>();
        foreach (var item in items)
        {
            switch (item)
            {
                case Still still:
                    result.Add(new PPTXFrameOp(still.Image, still.Bounds));
                    break;
                case Moving { Sprite: { } sprite } moving:
                    if (PPTXCompositor.Op(sprite, moving.Shape, PPTXRenderer.Combined(state, moving.Shape), Size) is { } op) result.Add(op);
                    break;
                case Live live:
                {
                    var own = PPTXRenderer.Combined(state, live.Shape);
                    if (hidden.Contains(live.Shape.Id)) own.Visible = false;
                    if (!own.Visible || !(own.Opacity > 0.001)) break;
                    var region = PPTXCompositor.Motion(live.Shape, own, Size).MapRect(live.Bounds);
                    var shape = live.Shape;
                    var canvasSize = Size;
                    if (PPTXCompositor.CpuPiece(region, canvasSize, canvas =>
                            PPTXRenderer.DrawLayer(new PPTXRenderer.Layer(shape, own), document, canvas, canvasSize, overlays)) is { } piece)
                        result.Add(piece);
                    break;
                }
            }
        }
        return result;
    }

    public void Dispose()
    {
        foreach (var item in items)
        {
            if (item is Still still) still.Image.Dispose();
            else if (item is Moving { Sprite: { } sprite }) sprite.Dispose();
        }
        items.Clear();
    }
}

// ── Morph ───────────────────────────────────────────────────────────────────

/// Готове перетікання двох слайдів: фони й фігури намальовані один раз, кадр лише пересуває, масштабує й розчиняє
/// їхні картинки. Пари з текстом, що міняє розмір рамки, і обрізку картинки малюємо щокадру — як раніше.
public sealed class PPTXMorphPlan : IDisposable
{
    private enum Mode { NewOnly, Overlay, Blend }
    private abstract record Piece;
    private sealed record FadeOut(PPTXCompositor.Sprite Sprite) : Piece;
    private sealed record FadeIn(PPTXCompositor.Sprite Sprite) : Piece;
    /// Пара картинок: звідки кожна, куди пливе, поворот; `Blend` — розчиняти стару в нову, `Overlay` — стара
    /// поверх нової (колір пливе), інакше лише нова.
    private sealed record Pair(PPTXCompositor.Sprite? Old, PPTXCompositor.Sprite? New, SKRect From, SKRect To,
                               double TurnFrom, double TurnTo, Mode Mode) : Piece;
    /// Пару малюємо щокадру, як `PPTXTransitionRenderer.MorphFrame`, у межах `Region`.
    private sealed record LivePair(PPTXDocument.Shape Old, PPTXDocument.Shape New, bool Same, SKRect Region) : Piece;

    public SizeD Size { get; }
    private readonly List<Piece> pieces = new();
    private readonly SKImage? oldBackground;
    private readonly SKImage? newBackground;
    private readonly PPTXDocument document;
    private readonly PPTXDocument.Slide oldSlide;
    private readonly PPTXDocument.Slide newSlide;
    private readonly PPTXPlaybackState? oldState;
    private readonly PPTXPlaybackState? newState;

    /// Скільки пар малюється щокадру — для перевірки.
    public int LivePairs => pieces.Count(piece => piece is LivePair);
    public int SpritePieces => pieces.Count - LivePairs;

    public PPTXMorphPlan(PPTXDocument.Slide old, PPTXDocument.Slide @new, PPTXDocument document, SizeD size,
                         PPTXPlaybackState? oldState = null, PPTXPlaybackState? newState = null)
    {
        Size = size;
        this.document = document;
        oldSlide = old;
        newSlide = @new;
        this.oldState = oldState;
        this.newState = newState;
        var oldAll = PPTXTransitionRenderer.Shown(old, oldState);
        var newAll = PPTXTransitionRenderer.Shown(@new, newState);
        // Спільні прикраси стоять на місці: вони в обох фонах, а не перетікають (як на Mac, sharedDecorations).
        var shared = PPTXTransitionRenderer.SharedDecorations(oldAll, newAll);
        var staticLayers = shared.New.OrderBy(index => index)
            .Select(index => new PPTXRenderer.Layer(newAll[index], new PPTXShapeState())).ToList();
        if (PPTXRenderer.Compose(new[] { (old.Background, 1.0) }, staticLayers, document, size) is { } a) oldBackground = PPTXCompositor.ToImage(a);
        // Той самий фон в обох слайдів (звичайно для morph) — один раз: перетікати нічому, а прозора копія на весь
        // кадр коштує стільки ж, скільки решта кадру. Кадр від цього не міняється.
        if (!Equals(old.Background, @new.Background)
            && PPTXRenderer.Compose(new[] { (@new.Background, 1.0) }, staticLayers, document, size) is { } b) newBackground = PPTXCompositor.ToImage(b);

        var oldShapes = oldAll.Where((_, index) => !shared.Old.Contains(index)).ToList();
        var newShapes = newAll.Where((_, index) => !shared.New.Contains(index)).ToList();
        var matches = PPTXTransitionRenderer.Match(oldShapes, newShapes);
        var matchedOld = new HashSet<int>(matches.Values);
        static Dictionary<int, PPTXShapeState.ParagraphState>? Paragraphs(PPTXDocument.Shape shape, PPTXPlaybackState? state) =>
            state != null && state.Shapes.TryGetValue(shape.Id, out var own) ? own.Paragraphs : null;

        // Зникаючі — під усім.
        for (var index = 0; index < oldShapes.Count; index++)
        {
            if (matchedOld.Contains(index)) continue;
            if (PPTXCompositor.SpriteOf(oldShapes[index], Paragraphs(oldShapes[index], oldState), document, size) is { } sprite)
                pieces.Add(new FadeOut(sprite));
        }
        for (var index = 0; index < newShapes.Count; index++)
        {
            var shape = newShapes[index];
            if (!matches.TryGetValue(index, out var oldIndex))
            {
                if (PPTXCompositor.SpriteOf(shape, Paragraphs(shape, newState), document, size) is { } sprite) pieces.Add(new FadeIn(sprite));
                continue;
            }
            var before = oldShapes[oldIndex];
            var same = PPTXTransitionRenderer.SameLook(before, shape);
            var ra = PPTXCompositor.PixelRect(before, size);
            var rb = PPTXCompositor.PixelRect(shape, size);
            var hasText = before.Paragraphs.Count > 0 || shape.Paragraphs.Count > 0;
            var resized = Math.Abs(ra.Width - rb.Width) > Math.Max(ra.Width, rb.Width) * 0.01 + 0.5
                          || Math.Abs(ra.Height - rb.Height) > Math.Max(ra.Height, rb.Height) * 0.01 + 0.5;
            var cropMoves = before.Crop != shape.Crop;
            var thin = ra.Width < 1 || ra.Height < 1 || rb.Width < 1 || rb.Height < 1
                       || before.Outline == PPTXDocument.Outline.Line || shape.Outline == PPTXDocument.Outline.Line;
            // 3D-модель міняє поворот: її щокадру малюємо з GLB (живою парою), а не переносимо готовий знімок.
            if ((hasText && resized) || cropMoves || thin || before.IsVideo || shape.IsVideo
                || before.Model != null || shape.Model != null)
            {
                // Межі — обидва кінці перетікання (з текстом, що за рамкою) і запас на перенос рядків посередині.
                var region = SKRect.Union(ra, rb);
                foreach (var (piece, state) in new[] { (before, oldState), (shape, newState) })
                {
                    if (piece.Paragraphs.Count == 0) continue;
                    using var whole = PPTXCompositor.SpriteOf(piece, Paragraphs(piece, state), document, size);
                    if (whole != null) region = SKRect.Union(region, whole.Bounds);
                }
                var pad = Math.Max(region.Width, region.Height) * 0.1f + 8;
                region.Inflate(pad, pad);
                pieces.Add(new LivePair(before, shape, same, region));
                continue;
            }
            var newSprite = PPTXCompositor.SpriteOf(shape, Paragraphs(shape, newState), document, size, unrotated: true);
            var mode = Mode.Blend;
            if (same)
            {
                var recolours = before.Fill is PPTXDocument.Fill.Solid x && shape.Fill is PPTXDocument.Fill.Solid y
                                && PPTXTransitionRenderer.ColorDistance(x.Color, y.Color) > 0.002;
                mode = recolours ? Mode.Overlay : Mode.NewOnly;
            }
            var oldSprite = mode == Mode.NewOnly ? null
                : PPTXCompositor.SpriteOf(before, Paragraphs(before, oldState), document, size, unrotated: true);
            pieces.Add(new Pair(oldSprite, newSprite, ra, rb, before.Rotation, shape.Rotation, mode));
        }
    }

    /// Кадр перетікання; `raw` — частка часу 0…1 (згладжування — тут, як у `MorphFrame`).
    public SKBitmap? Frame(double raw)
    {
        if (raw >= 1) return PPTXRenderer.Image(newSlide, document, Size, newState);
        if (raw <= 0) return PPTXRenderer.Image(oldSlide, document, Size, oldState);
        return PPTXFrameAssembler.Render(Ops(raw), Size);
    }

    public List<PPTXFrameOp> Ops(double raw)
    {
        var t = PPTXTransitionRenderer.Eased(raw);
        var result = new List<PPTXFrameOp>();
        if (oldBackground != null) result.Add(new PPTXFrameOp(oldBackground, SKRect.Create(0, 0, oldBackground.Width, oldBackground.Height)));
        if (newBackground != null) result.Add(new PPTXFrameOp(newBackground, SKRect.Create(0, 0, newBackground.Width, newBackground.Height), t));
        void Carry(PPTXCompositor.Sprite? sprite, SKRect source, SKRect target, double rotation, double alpha)
        {
            if (sprite == null || !(alpha > 0.001)) return;
            var move = SKMatrix.CreateTranslation(target.MidX, target.MidY);
            if (rotation != 0) move = move.PreConcat(SKMatrix.CreateRotationDegrees((float)rotation));
            move = move.PreConcat(SKMatrix.CreateScale(source.Width > 0.5f ? target.Width / source.Width : 1,
                                                        source.Height > 0.5f ? target.Height / source.Height : 1));
            move = move.PreConcat(SKMatrix.CreateTranslation(-source.MidX, -source.MidY));
            result.Add(new PPTXFrameOp(sprite.Image, sprite.Bounds, move, alpha));
        }
        // Пари, що малюються щокадру, ідуть підряд — одним шматком кадра на їхню спільну область. Окремий шматок
        // на весь слайд щокадру коштував дорого: 24 таких шматки на слайді 6 — 96 мс на кадр, а ціле перетікання — 52 мс
        // (заміри 30.11, слайд 6, `--section presentation-bench`).
        var run = new List<(SKRect Region, List<PPTXRenderer.Layer> Layers)>();
        void FlushRun()
        {
            if (run.Count == 0) return;
            var box = run[0].Region;
            for (var index = 1; index < run.Count; index++) box = SKRect.Union(box, run[index].Region);
            var canvasSize = Size;
            if (PPTXCompositor.CpuPiece(box, canvasSize, canvas =>
                {
                    foreach (var item in run)
                        foreach (var layer in item.Layers) PPTXRenderer.DrawLayer(layer, document, canvas, canvasSize, null);
                }) is { } op)
                result.Add(op);
            run.Clear();
        }
        foreach (var piece in pieces)
        {
            if (piece is LivePair live)
            {
                run.Add((live.Region, PPTXTransitionRenderer.MorphLayers(live.Old, live.New, live.Same, t)));
                continue;
            }
            FlushRun();
            switch (piece)
            {
                case FadeOut fade:
                    result.Add(new PPTXFrameOp(fade.Sprite.Image, fade.Sprite.Bounds, 1 - t));
                    break;
                case FadeIn fade:
                    result.Add(new PPTXFrameOp(fade.Sprite.Image, fade.Sprite.Bounds, t));
                    break;
                case Pair pair:
                {
                    var from = pair.From;
                    var to = pair.To;
                    var tt = (float)t;
                    var place = SKRect.Create(from.Left + (to.Left - from.Left) * tt, from.Top + (to.Top - from.Top) * tt,
                                              from.Width + (to.Width - from.Width) * tt, from.Height + (to.Height - from.Height) * tt);
                    var rotation = PPTXTransitionRenderer.LerpAngle(pair.TurnFrom, pair.TurnTo, t);
                    switch (pair.Mode)
                    {
                        case Mode.NewOnly:
                            Carry(pair.New, to, place, rotation, 1);
                            break;
                        case Mode.Overlay:
                            Carry(pair.New, to, place, rotation, 1);
                            Carry(pair.Old, from, place, rotation, 1 - t);
                            break;
                        case Mode.Blend:
                            Carry(pair.Old, from, place, rotation, 1 - t);
                            Carry(pair.New, to, place, rotation, t);
                            break;
                    }
                    break;
                }
            }
        }
        FlushRun();
        return result;
    }

    public void Dispose()
    {
        oldBackground?.Dispose();
        newBackground?.Dispose();
        foreach (var piece in pieces)
        {
            switch (piece)
            {
                case FadeOut fade: fade.Sprite.Dispose(); break;
                case FadeIn fade: fade.Sprite.Dispose(); break;
                case Pair pair: pair.Old?.Dispose(); pair.New?.Dispose(); break;
            }
        }
        pieces.Clear();
    }
}
