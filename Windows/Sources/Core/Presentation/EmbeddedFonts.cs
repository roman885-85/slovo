// =============================================================================
//  EmbeddedFonts.cs — шрифти, вбудовані в саму презентацію
//  (з Presentation/EmbeddedFonts.swift)
// =============================================================================
//  На Mac розпакований шрифт реєструється в процесі (CTFontManager) і далі
//  шукається за ім'ям, як установлений. Skia так не вміє, тож тут свій реєстр:
//  сімейство → шрифти з їхньою справжньою вагою й нахилом, звідки вибирається
//  найближчий.
// =============================================================================

using SkiaSharp;

namespace Slovo.Core;

/// Шрифти, вбудовані в саму презентацію (`ppt/fonts/*.fntdata`), — як у PowerPoint.
///
/// PowerPoint показує такий слайд без жодної установки: шрифт лежить у файлі (EOT зі стисненням MTX). Тут так само:
/// контейнер розпаковує `EotDecoder`, а `Add` робить шрифт доступним за ім'ям сімейства. Вшитих у програму шрифтів і
/// замін для шрифтів Office немає (рішення власника, як на Mac): чого немає у файлі й у системі — системний шрифт.
///
/// Вибір: з усіх шрифтів сімейства — вбудованих і установленого в системі — той, у якого нахил як треба і вага
/// найближча (жирний — 700, звичайний — 400); за рівності — вбудований (як і в PowerPoint, він сильніший за
/// установлений). Вагу беремо з самого шрифту, а не з того, у який слот його поклав файл: у «Table SmartArt» у слоті
/// «жирний» лежить DM Sans Black. Немає накреслення — не підробляємо: Anton жирним — звичайний Anton, як на Mac.
public static class EmbeddedFonts
{
    private sealed record Face(SKTypeface Typeface, int Weight, bool Italic, bool Embedded);

    private static readonly object Lock = new();
    /// Вбудовані у відкриті презентації: сімейство з `embeddedFontLst` (див. `Key`) → шрифти.
    private static readonly Dictionary<string, List<Face>> Embedded = new();
    private static readonly Dictionary<(string, bool, bool), SKTypeface?> Resolved = new();

    /// Скільки шрифтів, вбудованих у відкриті презентації, додано.
    public static int Count
    {
        get
        {
            lock (Lock) return Embedded.Values.Sum(list => list.Count);
        }
    }

    /// Шрифт, вбудований у презентацію: `family` — ім'я з `embeddedFontLst` (так на нього посилаються абзаци),
    /// `ttf` — уже розпакований шрифт. Той самий шрифт з іншої презентації (та сама вага й нахил) замінює
    /// попередній — показують зазвичай ту, що відкрили останньою. Вибір імен після цього рахується наново.
    public static bool Add(string family, byte[] ttf)
    {
        if (string.IsNullOrWhiteSpace(family) || ttf.Length == 0) return false;
        SKTypeface? typeface;
        try
        {
            typeface = SKTypeface.FromData(SKData.CreateCopy(ttf));
        }
        catch
        {
            return false;
        }
        if (typeface == null) return false;
        var face = new Face(typeface, typeface.FontWeight, typeface.FontSlant != SKFontStyleSlant.Upright, Embedded: true);
        lock (Lock)
        {
            var key = Key(family);
            if (!Embedded.TryGetValue(key, out var list)) Embedded[key] = list = new List<Face>();
            list.RemoveAll(old => old.Weight == face.Weight && old.Italic == face.Italic);
            list.Add(face);
            Resolved.Clear();
        }
        return true;
    }

    /// Шрифт для презентації: вбудований або установлений (див. опис класу); null — нічого немає, тоді системний.
    public static SKTypeface? Resolve(string family, bool bold, bool italic)
    {
        if (string.IsNullOrWhiteSpace(family)) return null;
        var cacheKey = (family, bold, italic);
        lock (Lock)
        {
            if (Resolved.TryGetValue(cacheKey, out var known)) return known;
            var key = Key(family);
            var candidates = new List<Face>();
            if (Embedded.TryGetValue(key, out var embedded)) candidates.AddRange(embedded);
            // Установлений: Skia для невідомого імені віддає «щось», тож звіряємо сімейство (як на Mac).
            var style = new SKFontStyle(bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
                                        italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            var installed = SKFontManager.Default.MatchFamily(family, style);
            if (installed != null && Key(installed.FamilyName) == key)
                candidates.Add(new Face(installed, installed.FontWeight, installed.FontSlant != SKFontStyleSlant.Upright, Embedded: false));
            else
                installed?.Dispose();
            var weight = bold ? 700 : 400;
            var chosen = candidates.Count == 0
                ? null
                : candidates.OrderBy(face => face.Italic == italic ? 0 : 1)
                            .ThenBy(face => Math.Abs(face.Weight - weight))
                            .ThenBy(face => face.Embedded ? 0 : 1)
                            .First().Typeface;
            Resolved[cacheKey] = chosen;
            return chosen;
        }
    }

    /// Ключ сімейства: без пропусків і регістру — «DM Sans», «DMSans» і «dm sans» — те саме.
    private static string Key(string family) => family.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
}
