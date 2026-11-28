// =============================================================================
//  PPTXPlayback.cs — перехід слайда й анімація об'єктів (з Presentation/PPTXPlayback.swift)
// =============================================================================
//  Foundation XMLElement → System.Xml.XmlElement (ті самі розбори за локальним
//  іменем, `attrLocal` — атрибут без огляду на префікс `p14:`); CGVector/CGSize/
//  CGPoint/CGRect → PointD/SizeD/RectD; перелік Swift із прив'язаними значеннями
//  (`Action`) → ієрархія записів; структури-значення (`PPTXShapeState`) →
//  клас з явним `Clone()`, бо в C# присвоєння структури-контейнера не копіює її
//  вкладений словник.
// =============================================================================

using System.Globalization;
using System.Xml;

namespace Slovo.Core;

/// Те, що PowerPoint робить зі слайдом у часі: перехід між слайдами і анімація об'єктів усередині.
///
/// Формат — ECMA-376: `<p:transition>` (як слайд змінюється) і `<p:timing>` (дерево часу: кроки за
/// клацанням, у кожному — ефекти входу, виходу, виділення й руху). Ми читаємо дерево рівно настільки, щоб
/// порахувати для будь-якої миті стан кожної фігури — видимість, прозорість, зсув, масштаб, поворот і маску
/// «шторки». Саме малювання робить `PPTXRenderer`, а ця частина про картинки нічого не знає.
///
/// Чого тут немає — чесно: зміни кольору (`animClr`), кривих звуку, власних траєкторій по клацанню на
/// фігурі (`interactiveSeq`) і справжнього 3D (модель малюється своїм знімком).

// ── Сторона, напрямок, маска ────────────────────────────────────────────────

public enum PPTXSide { Left, Right, Top, Bottom, LeftTop, RightTop, LeftBottom, RightBottom }

public readonly record struct PointD(double X, double Y);

public static class PPTXSideExtensions
{
    /// Протилежна: перехід «dir=l» (рух ліворуч) починається з правого краю.
    public static PPTXSide Opposite(this PPTXSide side) => side switch
    {
        PPTXSide.Left => PPTXSide.Right,
        PPTXSide.Right => PPTXSide.Left,
        PPTXSide.Top => PPTXSide.Bottom,
        PPTXSide.Bottom => PPTXSide.Top,
        PPTXSide.LeftTop => PPTXSide.RightBottom,
        PPTXSide.RightBottom => PPTXSide.LeftTop,
        PPTXSide.RightTop => PPTXSide.LeftBottom,
        _ => PPTXSide.RightTop,
    };

    /// Куди рухається вміст, коли перехід починається з цього боку.
    public static (double Dx, double Dy) Travel(this PPTXSide side) => side switch
    {
        PPTXSide.Left => (1, 0),
        PPTXSide.Right => (-1, 0),
        PPTXSide.Top => (0, 1),
        PPTXSide.Bottom => (0, -1),
        PPTXSide.LeftTop => (1, 1),
        PPTXSide.RightTop => (-1, 1),
        PPTXSide.LeftBottom => (1, -1),
        _ => (-1, -1),
    };

    /// `l`, `u`, `r`, `d`, `lu`, `ru`, `ld`, `rd` — у файлі це напрямок РУХУ, а сторона початку — протилежна.
    public static PPTXSide FromMovement(string? code, PPTXSide fallback = PPTXSide.Right) => code switch
    {
        "l" => PPTXSide.Right,
        "r" => PPTXSide.Left,
        "u" => PPTXSide.Bottom,
        "d" => PPTXSide.Top,
        "lu" => PPTXSide.RightBottom,
        "ru" => PPTXSide.LeftBottom,
        "ld" => PPTXSide.RightTop,
        "rd" => PPTXSide.LeftTop,
        _ => fallback,
    };

    /// Назва боку у фільтрі ефекту: `wipe(left)`, `peek(up)`, `strips(downLeft)`.
    public static PPTXSide? FromName(string name) => name.ToLowerInvariant() switch
    {
        "left" => PPTXSide.Left,
        "right" => PPTXSide.Right,
        "up" or "top" => PPTXSide.Top,
        "down" or "bottom" => PPTXSide.Bottom,
        "leftup" or "lefttop" or "upleft" => PPTXSide.LeftTop,
        "rightup" or "righttop" or "upright" => PPTXSide.RightTop,
        "leftdown" or "leftbottom" or "downleft" => PPTXSide.LeftBottom,
        "rightdown" or "rightbottom" or "downright" => PPTXSide.RightBottom,
        _ => null,
    };
}

/// Маска відкриття: яка частина кадру вже видна, коли хід — `progress` (0…1).
public sealed record PPTXMask(PPTXMask.MaskKind Kind)
{
    public enum MaskKind { Wipe, Split, Blinds, Box, Circle, Diamond, Plus, Wedge, Wheel, Checker, Bars, Dissolve }

    /// З якого боку починається (шторка, смуги).
    public PPTXSide Side { get; set; } = PPTXSide.Left;
    /// Для `split` і `blinds`: смуги вертикальні (розходяться вздовж X) чи горизонтальні.
    public bool Vertical { get; set; }
    /// `split`, `box`, `circle`, `diamond`, `plus`: росте від центру (true) чи стискається до нього (false).
    public bool Outward { get; set; } = true;
    public int Spokes { get; set; } = 1;
}

// ── Перехід слайда ──────────────────────────────────────────────────────────

public sealed record PPTXTransition
{
    public enum TransitionKind
    {
        Cut, Fade, Push, Cover, Pull, Zoom, Flip, Morph, Spin,
        /// Відкриття маскою (шторка, шашки, коло тощо) — див. `Mask`.
        Mask,
    }

    public TransitionKind Kind { get; init; } = TransitionKind.Cut;
    public PPTXMask? Mask { get; init; }
    /// Для `push`, `cover`, `pull`, `flip`: звідки приходить новий слайд.
    public PPTXSide Side { get; init; } = PPTXSide.Right;
    /// `fade` через чорне (`thruBlk`).
    public bool ThroughBlack { get; init; }
    /// `zoom`: новий слайд наближається (true) чи віддаляється (false).
    public bool ZoomIn { get; init; } = true;
    /// Для morph: `byObject`, `byWord`, `byChar`.
    public string MorphOption { get; init; } = "byObject";
    /// Тривалість у секундах.
    public double Duration { get; init; } = 0.7;
    /// Чи листає клацання (`advClick`, за умовчанням так).
    public bool AdvanceOnClick { get; init; } = true;
    /// Автоперехід через стільки секунд (`advTm`); `null` — немає.
    public double? AdvanceAfter { get; init; }

    public static readonly PPTXTransition Cut = new();

    public bool IsInstant => Kind == TransitionKind.Cut || Duration <= 0.01;

    /// Читає `<p:transition>` зі слайда — і з `mc:AlternateContent`, у якому PowerPoint ховає нові види.
    internal static PPTXTransition Read(XmlElement root)
    {
        // Спершу все, що лежить поза AlternateContent (старі файли), потім Choice, потім Fallback.
        var candidates = new List<XmlElement>();
        foreach (var child in root.Elements())
        {
            if (child.Local() == "transition") candidates.Add(child);
            if (child.Local() == "AlternateContent")
            {
                foreach (var option in child.Elements().Where(o => o.Local() == "Choice"))
                    candidates.AddRange(option.Elements().Where(e => e.Local() == "transition"));
                foreach (var option in child.Elements().Where(o => o.Local() == "Fallback"))
                    candidates.AddRange(option.Elements().Where(e => e.Local() == "transition"));
            }
        }
        foreach (var node in candidates)
            if (Parse(node) is { } parsed) return parsed;
        return Cut;
    }

    private static PPTXTransition? Parse(XmlElement node)
    {
        // Швидкість: `spd` або точна тривалість p14:dur у мілісекундах.
        var duration = node.Attr("spd") switch
        {
            "fast" => 0.5,
            "slow" => 1.0,
            _ => 0.75,
        };
        if (node.AttrLocal("dur") is { } ms && SwiftText.ParseDouble(ms) is { } milliseconds) duration = milliseconds / 1000;
        var result = new PPTXTransition
        {
            Duration = duration,
            AdvanceOnClick = node.Attr("advClick") != "0",
            AdvanceAfter = node.Attr("advTm") is { } after && SwiftText.ParseDouble(after) is { } afterMs ? afterMs / 1000 : null,
        };

        var body = node.Elements().FirstOrDefault(e => e.Local() is not ("sndAc" or "extLst"));
        // Порожній `<p:transition/>` — це «без ефекту», але з параметрами автоперегортання.
        if (body == null) return result;

        var name = body.Local();
        var dir = body.Attr("dir");
        var orient = body.Attr("orient");
        PPTXMask Mask(PPTXMask.MaskKind kind) => new(kind);

        switch (name)
        {
            case "cut":
            {
                var through = body.Attr("thruBlk") == "1";
                return through
                    ? result with { Kind = TransitionKind.Fade, ThroughBlack = true, Duration = Math.Max(result.Duration, 0.4) }
                    : result with { Kind = TransitionKind.Cut };
            }
            case "fade":
                return result with { Kind = TransitionKind.Fade, ThroughBlack = body.Attr("thruBlk") == "1" };
            case "push":
                return result with { Kind = TransitionKind.Push, Side = PPTXSideExtensions.FromMovement(dir, PPTXSide.Right) };
            case "cover":
                return result with { Kind = TransitionKind.Cover, Side = PPTXSideExtensions.FromMovement(dir, PPTXSide.Right) };
            case "pull":
                return result with { Kind = TransitionKind.Pull, Side = PPTXSideExtensions.FromMovement(dir, PPTXSide.Right) };
            case "wipe":
            {
                var m = Mask(PPTXMask.MaskKind.Wipe);
                m.Side = PPTXSideExtensions.FromMovement(dir, PPTXSide.Right);
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "split":
            {
                var m = Mask(PPTXMask.MaskKind.Split);
                m.Vertical = orient == "vert";
                m.Outward = dir != "in";
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "blinds":
            {
                var m = Mask(PPTXMask.MaskKind.Blinds);
                m.Vertical = dir == "vert";
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "checker":
            {
                var m = Mask(PPTXMask.MaskKind.Checker);
                m.Vertical = dir == "vert";
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "comb":
            {
                var m = Mask(PPTXMask.MaskKind.Blinds);
                m.Vertical = dir == "vert";
                m.Side = m.Vertical ? PPTXSide.Top : PPTXSide.Left;
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "randomBar":
            {
                var m = Mask(PPTXMask.MaskKind.Bars);
                m.Vertical = dir == "vert";
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "strips":
            {
                var m = Mask(PPTXMask.MaskKind.Wipe);
                m.Side = PPTXSideExtensions.FromMovement(dir, PPTXSide.RightBottom);
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "circle":
                return result with { Kind = TransitionKind.Mask, Mask = Mask(PPTXMask.MaskKind.Circle) };
            case "diamond":
                return result with { Kind = TransitionKind.Mask, Mask = Mask(PPTXMask.MaskKind.Diamond) };
            case "plus":
                return result with { Kind = TransitionKind.Mask, Mask = Mask(PPTXMask.MaskKind.Plus) };
            case "wedge":
                return result with { Kind = TransitionKind.Mask, Mask = Mask(PPTXMask.MaskKind.Wedge) };
            case "wheel":
            {
                var m = Mask(PPTXMask.MaskKind.Wheel);
                m.Spokes = SwiftText.ParseInt(body.Attr("spokes")) ?? 4;
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "dissolve" or "glitter" or "honeycomb" or "shred" or "flash" or "newsflash":
                return name == "newsflash"
                    ? result with { Kind = TransitionKind.Spin }
                    : result with { Kind = TransitionKind.Mask, Mask = Mask(PPTXMask.MaskKind.Dissolve) };
            case "zoom":
                return result with { Kind = TransitionKind.Zoom, ZoomIn = dir != "out" };
            case "vortex" or "warp" or "flythrough":
                return result with { Kind = TransitionKind.Zoom, ZoomIn = dir != "out" && name != "warp" };
            case "flip":
                return result with { Kind = TransitionKind.Flip, Side = PPTXSideExtensions.FromMovement(dir, PPTXSide.Right) };
            case "switch" or "gallery" or "conveyor" or "pan" or "ferris":
                return result with { Kind = TransitionKind.Push, Side = PPTXSideExtensions.FromMovement(dir, PPTXSide.Right) };
            case "doors" or "window" or "prism" or "ripple":
            {
                var m = Mask(name == "ripple" ? PPTXMask.MaskKind.Circle : PPTXMask.MaskKind.Split);
                m.Vertical = (dir ?? "vert") != "horz";
                m.Outward = name != "window";
                return result with { Kind = TransitionKind.Mask, Mask = m };
            }
            case "reveal" or "wheelReverse" or "random":
                return result with { Kind = TransitionKind.Fade };
            case "morph":
                return result with { Kind = TransitionKind.Morph, MorphOption = body.Attr("option") ?? "byObject" };
            default:
                return null;
        }
    }
}

// ── Стани фігури ────────────────────────────────────────────────────────────

/// Стан однієї фігури в мить анімації. Усе — у частках полотна (зсув) чи множниками.
public sealed class PPTXShapeState
{
    public bool Visible = true;
    public double Opacity = 1.0;
    /// Зсув центра, частки ширини й висоти слайда.
    public double Dx, Dy;
    public double ScaleX = 1.0, ScaleY = 1.0;
    /// Поворот додатково до власного, градуси за годинниковою стрілкою.
    public double Rotation;
    /// Маска відкриття (ефект «шторка», «коло»): кадр показаний лише всередині неї.
    public RevealInfo? Reveal;
    /// Стани окремих абзаців: ефекти «по абзацах» чіпають лише їх.
    public Dictionary<int, ParagraphState> Paragraphs = new();

    /// `Leaving` — ефект виходу: видно те, що ЗА межами відкритого.
    public sealed record RevealInfo(PPTXMask Mask, double Progress, bool Leaving);

    public struct ParagraphState
    {
        public bool Visible;
        public double Opacity;
        public ParagraphState() { Visible = true; Opacity = 1.0; }
    }

    public bool IsIdentity =>
        Visible && Opacity >= 0.9999 && Dx == 0 && Dy == 0 && ScaleX == 1 && ScaleY == 1 && Rotation == 0
        && Reveal == null && Paragraphs.Count == 0;

    /// Копія: у Swift структура копіюється присвоєнням, тут — явно.
    public PPTXShapeState Clone()
    {
        var copy = (PPTXShapeState)MemberwiseClone();
        copy.Paragraphs = new Dictionary<int, ParagraphState>(Paragraphs);
        return copy;
    }
}

/// Усі стани слайда в мить: за номером фігури (`cNvPr id`).
public sealed class PPTXPlaybackState
{
    public Dictionary<int, PPTXShapeState> Shapes = new();
}

// ── Дерево часу ─────────────────────────────────────────────────────────────

public sealed class PPTXTimeline
{
    public sealed record Target(int ShapeID, (int First, int Last)? Paragraphs);

    public abstract record Action
    {
        private Action() { }

        /// `p:set` за `style.visibility`.
        public sealed record Visibility(bool Shown) : Action;
        /// Інше `p:set` — розуміємо лише прозорість.
        public sealed record SetOpacity(double Value) : Action;
        /// `p:animEffect`: поява/зникнення прозорістю або маскою.
        public sealed record Effect(PPTXMask? Mask, bool Entering) : Action;
        /// `p:anim` за числовою властивістю з ключами (час 0…1, вираз).
        public sealed record Property(string Name, IReadOnlyList<(double Time, string Expr)> Keys) : Action;
        /// `p:animScale`: множники від/до.
        public sealed record Scale(SizeD From, SizeD To) : Action;
        /// `p:animRot`: градуси від/до.
        public sealed record Rotate(double From, double To) : Action;
        /// `p:animMotion`: ламана в частках слайда відносно початкового місця.
        public sealed record Motion(IReadOnlyList<PointD> Points) : Action;
        /// `p:cmd` для звуку й відео.
        public sealed record Media(string Command) : Action;
    }

    public sealed class Behavior
    {
        public Target Target = new(0, null);
        /// Секунди від клацання, що запускає крок.
        public double Begin;
        public double Duration;
        /// `fill="hold"`: після кінця лишається в кінцевому стані.
        public bool Hold;
        public double Accel;
        public double Decel;
        public bool AutoReverse;
        public double RepeatCount = 1.0;
        public Action Action = new Action.Visibility(true);
    }

    public sealed class Step
    {
        /// Крок стартує сам, щойно слайд на екрані (без клацання).
        public bool Automatic;
        public List<Behavior> Behaviors = new();
        /// Коли закінчується останній ефект кроку.
        public double Duration => Behaviors.Count == 0 ? 0 : Behaviors.Max(b => b.Begin + b.Duration * b.RepeatCount);
    }

    /// Звук і відео слайда з `<p:audio>`/`<p:video>`.
    public sealed class MediaNode
    {
        public int ShapeID;
        public double Volume = 1.0;
        public bool Muted;
        /// Скільки слайдів грає без зупинки (`numSld`); 1 — лише цей.
        public int Slides = 1;
        public bool Loops;
        /// Показувати значок, коли не грає (`showWhenStopped`).
        public bool ShowWhenStopped = true;
        /// Сховати під час показу (`display="0"` на `cTn`).
        public bool HiddenInShow;
    }

    public List<Step> Steps = new();
    public List<MediaNode> Media = new();
    /// Фігури, що з'являються лише ефектом входу: до нього їх не видно.
    public HashSet<int> InitiallyHidden = new();

    /// Порожнє дерево — спільне, лише для читання (кожен слайд без `p:timing` бере його).
    public static readonly PPTXTimeline Empty = new();

    public bool IsEmpty => Steps.Count == 0;

    internal static PPTXTimeline Read(XmlElement root)
    {
        var result = new PPTXTimeline();
        var timing = root.Elements().FirstOrDefault(e => e.Local() == "timing");
        if (timing?.Child("tnLst") is not { } tree) return result;

        // Корінь: p:par → cTn → childTnLst → p:seq (mainSeq) і, окремо, p:audio / p:video.
        foreach (var node in tree.Descendants("seq"))
        {
            if (node.Child("cTn") is not { } cTn || cTn.Attr("nodeType") != "mainSeq") continue;
            var list = cTn.Child("childTnLst")?.Elements().ToList() ?? new List<XmlElement>();
            foreach (var clickPar in list.Where(e => e.Local() == "par"))
            {
                if (clickPar.Child("cTn") is not { } clickTn) continue;
                var step = new Step();
                // `delay="indefinite"` чекає клацання, а умова `onBegin` від самого mainSeq — старт без нього.
                var conditions = clickTn.Child("stCondLst")?.Elements().ToList() ?? new List<XmlElement>();
                step.Automatic = conditions.Any(c => c.Attr("evt") == "onBegin");
                Walk(clickTn, 0, true, step.Behaviors);
                if (step.Behaviors.Count > 0) result.Steps.Add(step);
            }
        }

        // Початкова видимість: якщо перша дія з видимістю — «стати видимою», фігури до кроку не видно.
        var seen = new HashSet<int>();
        foreach (var step in result.Steps)
        {
            foreach (var behavior in step.Behaviors.OrderBy(b => b.Begin))
            {
                if (behavior.Action is not Action.Visibility visibility) continue;
                if (seen.Add(behavior.Target.ShapeID) && visibility.Shown && behavior.Target.Paragraphs == null)
                    result.InitiallyHidden.Add(behavior.Target.ShapeID);
            }
        }

        // Звук і відео.
        foreach (var kind in new[] { "audio", "video" })
        {
            foreach (var node in tree.Descendants(kind))
            {
                if (node.Child("cMediaNode") is not { } cMedia
                    || cMedia.Child("tgtEl")?.Child("spTgt") is not { } target
                    || SwiftText.ParseInt(target.Attr("spid")) is not { } id) continue;
                var info = new MediaNode { ShapeID = id };
                info.Volume = (SwiftText.ParseDouble(cMedia.Attr("vol")) ?? 100_000) / 100_000;
                info.Muted = cMedia.Attr("mute") == "1";
                info.Slides = SwiftText.ParseInt(cMedia.Attr("numSld")) ?? 1;
                info.ShowWhenStopped = cMedia.Attr("showWhenStopped") != "0";
                if (cMedia.Child("cTn") is { } mediaTn)
                {
                    info.Loops = mediaTn.Attr("repeatCount") == "indefinite";
                    info.HiddenInShow = mediaTn.Attr("display") == "0";
                }
                result.Media.Add(info);
            }
        }
        return result;
    }

    /// Обхід вузлів часу: накопичує затримку й збирає поведінки.
    private static void Walk(XmlElement cTn, double offset, bool isClickRoot, List<Behavior> behaviors)
    {
        var baseOffset = offset;
        if (!isClickRoot) baseOffset += Delay(cTn);
        foreach (var child in cTn.Child("childTnLst")?.Elements() ?? Enumerable.Empty<XmlElement>())
        {
            switch (child.Local())
            {
                case "par" or "seq" or "excl":
                    if (child.Child("cTn") is { } inner) Walk(inner, baseOffset, false, behaviors);
                    break;
                case "set" or "anim" or "animEffect" or "animScale" or "animRot" or "animMotion" or "cmd":
                    if (MakeBehavior(child, baseOffset) is { } behavior) behaviors.Add(behavior);
                    break;
            }
        }
    }

    /// Затримка вузла в секундах з `stCondLst/cond@delay`; «indefinite» — 0 (його запускає клацання).
    private static double Delay(XmlElement cTn)
    {
        foreach (var cond in cTn.Child("stCondLst")?.Elements() ?? Enumerable.Empty<XmlElement>())
            if (cond.Attr("delay") is { } text && SwiftText.ParseDouble(text) is { } ms) return ms / 1000;
        return 0;
    }

    private static Behavior? MakeBehavior(XmlElement node, double offset)
    {
        if (node.Child("cBhvr") is not { } common || common.Child("cTn") is not { } cTn
            || common.Child("tgtEl")?.Child("spTgt") is not { } spTgt
            || SwiftText.ParseInt(spTgt.Attr("spid")) is not { } id) return null;
        (int, int)? paragraphs = null;
        if (spTgt.Child("txEl")?.Child("pRg") is { } range
            && SwiftText.ParseInt(range.Attr("st")) is { } start && SwiftText.ParseInt(range.Attr("end")) is { } end)
            paragraphs = (start, Math.Max(start, end));

        var durationMs = SwiftText.ParseDouble(cTn.Attr("dur")) ?? 0;
        var behavior = new Behavior
        {
            Target = new Target(id, paragraphs),
            Begin = offset + Delay(cTn),
            Duration = Math.Max(0, durationMs / 1000),
            Hold = cTn.Attr("fill") == "hold",
            Action = new Action.Visibility(true),
            Accel = (SwiftText.ParseDouble(cTn.Attr("accel")) ?? 0) / 100_000,
            Decel = (SwiftText.ParseDouble(cTn.Attr("decel")) ?? 0) / 100_000,
            AutoReverse = cTn.Attr("autoRev") == "1",
        };
        if (cTn.Attr("repeatCount") is { } repeatText)
            behavior.RepeatCount = repeatText == "indefinite" ? 1 : (SwiftText.ParseDouble(repeatText) ?? 1000) / 1000;

        switch (node.Local())
        {
            case "set":
            {
                var attribute = common.Child("attrNameLst")?.Child("attrName")?.Text() ?? "";
                var to = node.Child("to");
                var value = to?.Child("strVal")?.Attr("val") ?? to?.Child("fltVal")?.Attr("val") ?? "";
                if (attribute == "style.visibility") behavior.Action = new Action.Visibility(value == "visible");
                else if (attribute == "style.opacity") behavior.Action = new Action.SetOpacity(SwiftText.ParseDouble(value) ?? 1);
                else return null;
                break;
            }
            case "animEffect":
            {
                var entering = node.Attr("transition") != "out";
                var filter = node.Attr("filter") ?? "fade";
                behavior.Action = new Action.Effect(MaskFor(filter), entering);
                break;
            }
            case "anim":
            {
                var attribute = common.Child("attrNameLst")?.Child("attrName")?.Text() ?? "";
                var keys = new List<(double Time, string Expr)>();
                foreach (var tav in node.Child("tavLst")?.Elements() ?? Enumerable.Empty<XmlElement>())
                {
                    var time = (SwiftText.ParseDouble(tav.Attr("tm")) ?? 0) / 100_000;
                    var value = tav.Child("val");
                    var text = value?.Child("strVal")?.Attr("val") ?? value?.Child("fltVal")?.Attr("val")
                               ?? value?.Child("intVal")?.Attr("val") ?? "0";
                    keys.Add((time, text));
                }
                if (keys.Count == 0 && node.Attr("to") is { } to)
                    keys = new List<(double, string)> { (0, node.Attr("from") ?? "#" + attribute), (1, to) };
                if (keys.Count == 0) return null;
                behavior.Action = new Action.Property(attribute, keys);
                break;
            }
            case "animScale":
            {
                static SizeD? Factor(XmlElement? element)
                {
                    if (element == null) return null;
                    var x = (SwiftText.ParseDouble(element.Attr("x")) ?? 100_000) / 100_000;
                    var y = (SwiftText.ParseDouble(element.Attr("y")) ?? 100_000) / 100_000;
                    return new SizeD(x, y);
                }
                var from = Factor(node.Child("from")) ?? new SizeD(1, 1);
                if (Factor(node.Child("to")) is { } toScale) behavior.Action = new Action.Scale(from, toScale);
                else if (Factor(node.Child("by")) is { } by) behavior.Action = new Action.Scale(new SizeD(1, 1), by);
                else return null;
                break;
            }
            case "animRot":
            {
                double? by = SwiftText.ParseDouble(node.Attr("by")) is { } b ? b / 60_000 : null;
                var from = SwiftText.ParseDouble(node.Attr("from")) is { } f ? f / 60_000 : 0;
                double? to = SwiftText.ParseDouble(node.Attr("to")) is { } t ? t / 60_000 : null;
                if (to is { } finish) behavior.Action = new Action.Rotate(from, finish);
                else if (by is { } turn) behavior.Action = new Action.Rotate(0, turn);
                else return null;
                break;
            }
            case "animMotion":
            {
                if (node.Attr("path") is not { } path) return null;
                var points = MotionPath(path);
                if (points.Count < 2) return null;
                behavior.Action = new Action.Motion(points);
                break;
            }
            case "cmd":
                behavior.Action = new Action.Media(node.Attr("cmd") ?? "");
                break;
            default:
                return null;
        }
        return behavior;
    }

    /// Фільтр `animEffect` → маска. `null` — просто плавна поява.
    private static PPTXMask? MaskFor(string filter)
    {
        var open = filter.IndexOf('(');
        var name = (open >= 0 ? filter[..open] : filter).ToLowerInvariant();
        string[] arguments = open >= 0
            ? (filter.EndsWith(')') ? filter[(open + 1)..^1] : filter[(open + 1)..])
                .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(a => a.Trim().ToLowerInvariant()).ToArray()
            : Array.Empty<string>();
        var first = arguments.Length > 0 ? arguments[0] : "";
        switch (name)
        {
            case "wipe" or "peek":
                return new PPTXMask(PPTXMask.MaskKind.Wipe) { Side = PPTXSideExtensions.FromName(first) ?? PPTXSide.Left };
            case "strips":
                return new PPTXMask(PPTXMask.MaskKind.Wipe) { Side = PPTXSideExtensions.FromName(first) ?? PPTXSide.LeftTop };
            case "split":
                return new PPTXMask(PPTXMask.MaskKind.Split) { Vertical = arguments.Contains("vertical"), Outward = !arguments.Contains("in") };
            case "barn":
                return new PPTXMask(PPTXMask.MaskKind.Split) { Vertical = first.Contains("vertical"), Outward = first.StartsWith("out", StringComparison.Ordinal) };
            case "blinds":
                return new PPTXMask(PPTXMask.MaskKind.Blinds) { Vertical = first == "vertical" };
            case "box": return new PPTXMask(PPTXMask.MaskKind.Box) { Outward = first != "in" };
            case "circle": return new PPTXMask(PPTXMask.MaskKind.Circle) { Outward = first != "in" };
            case "diamond": return new PPTXMask(PPTXMask.MaskKind.Diamond) { Outward = first != "in" };
            case "plus": return new PPTXMask(PPTXMask.MaskKind.Plus) { Outward = first != "in" };
            case "wedge": return new PPTXMask(PPTXMask.MaskKind.Wedge);
            case "wheel": return new PPTXMask(PPTXMask.MaskKind.Wheel) { Spokes = SwiftText.ParseInt(first) ?? 4 };
            case "checkerboard": return new PPTXMask(PPTXMask.MaskKind.Checker) { Vertical = first == "down" };
            case "randombar": return new PPTXMask(PPTXMask.MaskKind.Bars) { Vertical = first == "vertical" };
            case "dissolve" or "pixelate" or "image": return new PPTXMask(PPTXMask.MaskKind.Dissolve);
            default: return null;
        }
    }

    /// Траєкторія `M x y L x y C … E` — частки слайда. Криву Безьє розкладаємо на відрізки.
    private static List<PointD> MotionPath(string path)
    {
        var tokens = path.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
        var points = new List<PointD>();
        var command = "M";
        var numbers = new List<double>();
        void Flush()
        {
            if (numbers.Count == 0) return;
            switch (command)
            {
                case "M" or "L" or "m" or "l":
                    for (var i = 0; i + 1 < numbers.Count; i += 2) points.Add(new PointD(numbers[i], numbers[i + 1]));
                    break;
                case "C" or "c":
                    for (var i = 0; i + 5 < numbers.Count; i += 6)
                    {
                        var start = points.Count > 0 ? points[^1] : new PointD(0, 0);
                        var c1 = new PointD(numbers[i], numbers[i + 1]);
                        var c2 = new PointD(numbers[i + 2], numbers[i + 3]);
                        var end = new PointD(numbers[i + 4], numbers[i + 5]);
                        for (var step = 1; step <= 12; step++)
                        {
                            double t = step / 12.0, u = 1 - t;
                            points.Add(new PointD(
                                u * u * u * start.X + 3 * u * u * t * c1.X + 3 * u * t * t * c2.X + t * t * t * end.X,
                                u * u * u * start.Y + 3 * u * u * t * c1.Y + 3 * u * t * t * c2.Y + t * t * t * end.Y));
                        }
                    }
                    break;
            }
            numbers.Clear();
        }
        foreach (var token in tokens)
        {
            if (SwiftText.ParseDouble(token) is { } value) numbers.Add(value);
            else if (token.Length == 1 && char.IsLetter(token[0]))
            {
                Flush();
                command = token;
            }
        }
        Flush();
        return points;
    }

    // ── Рахунок стану ───────────────────────────────────────────────────────

    /// Місце кожної фігури слайда за `cNvPr id` — потрібне, щоб порахувати вирази `#ppt_x`. У груп — об'єднання дітей.
    internal static Dictionary<int, RectD> Frames(PPTXDocument.Slide slide)
    {
        var frames = new Dictionary<int, RectD>();
        static RectD Union(RectD a, RectD b)
        {
            var x = Math.Min(a.X, b.X);
            var y = Math.Min(a.Y, b.Y);
            return new RectD(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
        }
        foreach (var shape in slide.Shapes.Where(s => !s.IsDecoration))
        {
            if (shape.Id != 0)
                frames[shape.Id] = frames.TryGetValue(shape.Id, out var known) ? Union(known, shape.Frame) : shape.Frame;
            foreach (var group in shape.Ancestry)
                frames[group] = frames.TryGetValue(group, out var known) ? Union(known, shape.Frame) : shape.Frame;
        }
        return frames;
    }

    /// Стан слайда, коли виконано `completed` кроків і (необов'язково) триває наступний на `time` секунді.
    public PPTXPlaybackState State(PPTXDocument.Slide slide, int completed, (int Step, double Time)? active = null)
    {
        var result = new PPTXPlaybackState();
        foreach (var id in InitiallyHidden) result.Shapes[id] = new PPTXShapeState { Visible = false };
        var frames = Frames(slide);
        for (var index = 0; index < Math.Min(completed, Steps.Count); index++)
            foreach (var behavior in Steps[index].Behaviors)
                Apply(behavior, double.PositiveInfinity, frames, result);
        if (active is { } current && current.Step >= 0 && current.Step < Steps.Count)
            foreach (var behavior in Steps[current.Step].Behaviors)
                Apply(behavior, current.Time, frames, result);
        return result;
    }

    private void Apply(Behavior behavior, double time, Dictionary<int, RectD> frames, PPTXPlaybackState result)
    {
        var local = time - behavior.Begin;
        if (!(local >= 0)) return;
        var id = behavior.Target.ShapeID;

        var progress = 1.0;
        bool ended;
        if (behavior.Duration > 0)
        {
            var total = behavior.Duration * behavior.RepeatCount * (behavior.AutoReverse ? 2 : 1);
            ended = local >= total;
            if (!ended)
            {
                var span = behavior.Duration * (behavior.AutoReverse ? 2 : 1);
                var cycle = local % span;
                progress = cycle / behavior.Duration;
                if (behavior.AutoReverse && progress > 1) progress = 2 - progress;
                progress = Shaped(progress, behavior.Accel, behavior.Decel);
            }
            else
            {
                progress = behavior.AutoReverse ? 0 : 1;
            }
        }
        else
        {
            ended = true;
        }
        // Дія без `fill="hold"` після кінця знімається (виділення: пульс, поворот).
        if (ended && !behavior.Hold)
        {
            if (behavior.Action is not (Action.Visibility or Action.SetOpacity)) return;
        }

        var state = result.Shapes.TryGetValue(id, out var known) ? known : new PPTXShapeState();
        var frame = frames.TryGetValue(id, out var placed) ? placed : new RectD(0, 0, 1, 1);
        var centerX = frame.X + frame.Width / 2;
        var centerY = frame.Y + frame.Height / 2;

        switch (behavior.Action)
        {
            case Action.Visibility visibility:
                if (behavior.Target.Paragraphs is { } range)
                {
                    for (var paragraph = range.First; paragraph <= range.Last; paragraph++)
                    {
                        var item = state.Paragraphs.TryGetValue(paragraph, out var existing) ? existing : new PPTXShapeState.ParagraphState();
                        item.Visible = visibility.Shown;
                        state.Paragraphs[paragraph] = item;
                    }
                }
                else state.Visible = visibility.Shown;
                break;
            case Action.SetOpacity opacity:
                state.Opacity = opacity.Value;
                break;
            case Action.Effect effect:
                if (behavior.Target.Paragraphs is { } effectRange && effect.Mask == null)
                {
                    for (var paragraph = effectRange.First; paragraph <= effectRange.Last; paragraph++)
                    {
                        var item = state.Paragraphs.TryGetValue(paragraph, out var existing) ? existing : new PPTXShapeState.ParagraphState();
                        item.Opacity = effect.Entering ? progress : 1 - progress;
                        state.Paragraphs[paragraph] = item;
                    }
                }
                else if (effect.Mask is { } mask)
                {
                    var finished = ended && behavior.Duration > 0;
                    if (effect.Entering)
                    {
                        state.Reveal = finished ? null : new PPTXShapeState.RevealInfo(mask, progress, false);
                    }
                    else
                    {
                        state.Reveal = new PPTXShapeState.RevealInfo(mask, progress, true);
                        if (finished) state.Visible = false;
                    }
                }
                else
                {
                    state.Opacity *= effect.Entering ? progress : 1 - progress;
                }
                break;
            case Action.Property property:
            {
                var value = Interpolate(property.Keys, progress, frame);
                switch (property.Name)
                {
                    case "ppt_x": state.Dx = value - centerX; break;
                    case "ppt_y": state.Dy = value - centerY; break;
                    case "ppt_w": state.ScaleX = frame.Width > 0 ? Math.Max(0, value) / frame.Width : 1; break;
                    case "ppt_h": state.ScaleY = frame.Height > 0 ? Math.Max(0, value) / frame.Height : 1; break;
                    case "style.rotation" or "r": state.Rotation = value; break;
                    case "style.opacity": state.Opacity = Math.Max(0, Math.Min(1, value)); break;
                }
                break;
            }
            case Action.Scale scale:
                state.ScaleX *= scale.From.Width + (scale.To.Width - scale.From.Width) * progress;
                state.ScaleY *= scale.From.Height + (scale.To.Height - scale.From.Height) * progress;
                break;
            case Action.Rotate rotate:
                state.Rotation += rotate.From + (rotate.To - rotate.From) * progress;
                break;
            case Action.Motion motion:
            {
                var point = Along(motion.Points, progress);
                state.Dx += point.X;
                state.Dy += point.Y;
                break;
            }
            case Action.Media:
                break;
        }
        result.Shapes[id] = state;
    }

    /// Прискорення і сповільнення: частки часу, що розганяється і гальмується.
    private static double Shaped(double t, double accel, double decel)
    {
        double a = Math.Max(0, Math.Min(1, accel)), d = Math.Max(0, Math.Min(1, decel));
        if (!(a > 0 || d > 0)) return t;
        var top = 1 / (1 - a / 2 - d / 2);
        if (t < a) return top * t * t / (2 * a);
        if (t <= 1 - d) return top * (t - a / 2);
        var rest = 1 - t;
        return 1 - top * rest * rest / (2 * d);
    }

    private static double Interpolate(IReadOnlyList<(double Time, string Expr)> keys, double progress, RectD frame)
    {
        var sorted = keys.OrderBy(k => k.Time).ToList();
        double Value(string expression) => PPTXExpression.Evaluate(expression, frame);
        if (sorted.Count == 0) return 0;
        if (progress <= sorted[0].Time) return Value(sorted[0].Expr);
        for (var index = 1; index < sorted.Count; index++)
        {
            var a = sorted[index - 1];
            var b = sorted[index];
            if (progress <= b.Time)
            {
                var span = b.Time - a.Time;
                var fraction = span > 0 ? (progress - a.Time) / span : 1;
                double va = Value(a.Expr), vb = Value(b.Expr);
                return va + (vb - va) * fraction;
            }
        }
        return Value(sorted[^1].Expr);
    }

    private static PointD Along(IReadOnlyList<PointD> points, double progress)
    {
        var lengths = new List<double>();
        var total = 0.0;
        for (var index = 1; index < points.Count; index++)
        {
            var length = Math.Sqrt(Math.Pow(points[index].X - points[index - 1].X, 2) + Math.Pow(points[index].Y - points[index - 1].Y, 2));
            lengths.Add(length);
            total += length;
        }
        if (!(total > 0)) return points.Count > 0 ? points[^1] : new PointD(0, 0);
        var distance = total * Math.Max(0, Math.Min(1, progress));
        for (var index = 0; index < lengths.Count; index++)
        {
            var length = lengths[index];
            if (distance <= length || index == lengths.Count - 1)
            {
                var f = length > 0 ? Math.Min(1, distance / length) : 1;
                var a = points[index];
                var b = points[index + 1];
                return new PointD(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
            }
            distance -= length;
        }
        return points.Count > 0 ? points[^1] : new PointD(0, 0);
    }
}

/// Вирази зі значень `p:anim`: `#ppt_x`, `0-#ppt_w/2`, `1+#ppt_w/2`, `#ppt_y-#ppt_h*0.5`.
internal static class PPTXExpression
{
    public static double Evaluate(string text, RectD frame)
    {
        var parser = new Parser(text.Replace(" ", ""), new Dictionary<string, double>
        {
            ["ppt_x"] = frame.X + frame.Width / 2,
            ["ppt_y"] = frame.Y + frame.Height / 2,
            ["ppt_w"] = frame.Width,
            ["ppt_h"] = frame.Height,
        });
        return parser.Sum();
    }

    private sealed class Parser
    {
        private readonly string characters;
        private readonly Dictionary<string, double> variables;
        private int position;

        public Parser(string characters, Dictionary<string, double> variables)
        {
            this.characters = characters;
            this.variables = variables;
        }

        public double Sum()
        {
            var value = Product();
            while (position < characters.Length && (characters[position] == '+' || characters[position] == '-'))
            {
                var op = characters[position];
                position++;
                var right = Product();
                value = op == '+' ? value + right : value - right;
            }
            return value;
        }

        private double Product()
        {
            var value = Atom();
            while (position < characters.Length && (characters[position] == '*' || characters[position] == '/'))
            {
                var op = characters[position];
                position++;
                var right = Atom();
                if (op == '*') value *= right; else value = right == 0 ? 0 : value / right;
            }
            return value;
        }

        private double Atom()
        {
            if (position >= characters.Length) return 0;
            var c = characters[position];
            if (c == '(')
            {
                position++;
                var value = Sum();
                if (position < characters.Length && characters[position] == ')') position++;
                return value;
            }
            if (c == '-')
            {
                position++;
                return -Atom();
            }
            if (c == '#')
            {
                position++;
                var name = new System.Text.StringBuilder();
                while (position < characters.Length && (char.IsLetter(characters[position]) || characters[position] == '_'))
                {
                    name.Append(characters[position]);
                    position++;
                }
                return variables.TryGetValue(name.ToString(), out var known) ? known : 0;
            }
            var number = new System.Text.StringBuilder();
            while (position < characters.Length && (char.IsDigit(characters[position]) || characters[position] == '.' || characters[position] == 'e'))
            {
                number.Append(characters[position]);
                position++;
            }
            if (number.Length == 0)
            {
                position++;
                return 0;
            }
            return double.TryParse(number.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        }
    }
}

// ── XML-помічники ───────────────────────────────────────────────────────────

internal static class PPTXXml
{
    /// Локальне ім'я без префікса: `p:cTn` → `cTn`.
    public static string Local(this XmlElement element) => element.LocalName;

    public static IEnumerable<XmlElement> Elements(this XmlElement element) => element.ChildNodes.OfType<XmlElement>();

    public static XmlElement? Child(this XmlElement element, string local) => element.Elements().FirstOrDefault(e => e.LocalName == local);

    public static string? Attr(this XmlElement element, string name) => element.GetAttributeNode(name)?.Value;

    /// Атрибут за локальним іменем, без огляду на префікс (`p14:dur`).
    public static string? AttrLocal(this XmlElement element, string local)
    {
        foreach (XmlAttribute attribute in element.Attributes)
            if (attribute.LocalName == local) return attribute.Value;
        return null;
    }

    public static List<XmlElement> Descendants(this XmlElement element, string local)
    {
        var found = new List<XmlElement>();
        foreach (var child in element.Elements())
        {
            if (child.LocalName == local) found.Add(child);
            found.AddRange(child.Descendants(local));
        }
        return found;
    }

    /// Текст вузла без пробілів по краях.
    public static string Text(this XmlElement element) => element.InnerText.Trim();
}
