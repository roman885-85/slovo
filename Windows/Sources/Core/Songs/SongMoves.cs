// =============================================================================
//  SongMoves.cs — куди переїхали пісні й частини після правки Пісенника
//  (з Songs/SongMoves.swift)
// =============================================================================
//  План та «Історія» тримають пісню номером — місцем у збірнику, як і стара
//  програма у PlanDef.ini та History.ini. Видалили пісню вище, пересортували,
//  вставили копію — і номер уже вказує на чужу пісню: пункт Плану виводив у
//  зал не те. Власник 13.12.2026: «все обновления изменений должны
//  происходить на лету и не приводить к конфликтам в программе». Редактор
//  знає, куди перейшла кожна пісня (`SongBookEditor.SongMarks`), і посилання
//  переїжджають слідом.
// =============================================================================

namespace Slovo.Core;

public sealed class SongMoves
{
    /// Старе місце пісні → нове. Немає ключа — пісні більше немає.
    public readonly Dictionary<int, int> Songs;
    /// Лише для пісень, у яких частини додавали, прибирали чи переставляли:
    /// старе місце пісні → (старе місце частини → нове). Немає ключа частини —
    /// її прибрали.
    public readonly Dictionary<int, Dictionary<int, int>> Parts;

    public SongMoves(Dictionary<int, int> songs, Dictionary<int, Dictionary<int, int>>? parts = null)
    {
        Songs = songs;
        Parts = parts ?? new Dictionary<int, Dictionary<int, int>>();
    }

    /// Нове місце пісні, що стояла на `old`; `null` — її прибрали.
    public int? Song(int old) => Songs.TryGetValue(old, out var place) ? place : null;

    /// Нове місце частини `old` пісні, що стояла на `song`; `null` — частину
    /// прибрали. Пісня мусить лишитися — це питають у `Song`.
    public int? Part(int old, int song)
    {
        if (!Parts.TryGetValue(song, out var map)) return old;
        return map.TryGetValue(old, out var place) ? place : null;
    }

    /// Де стояла до правки пісня, що тепер на `now`; `null` — пісня нова.
    public int? OldSong(int now)
    {
        foreach (var (old, place) in Songs) if (place == now) return old;
        return null;
    }

    /// Де стояла до правки частина, що тепер на `now`, у пісні, яка до правки
    /// стояла на `song`; `null` — частина нова.
    public int? OldPart(int now, int song)
    {
        if (!Parts.TryGetValue(song, out var map)) return now;
        foreach (var (old, place) in map) if (place == now) return old;
        return null;
    }

    /// Номер пісні, якої немає у збірнику.
    public const int Gone = -1;

    /// Переїзд за знімками міток «до» і «після»: мітка — це пісня, а не місце,
    /// тож нове місце пісні там, де тепер її мітка.
    public static SongMoves? Between(SongBookEditor.Marks before, SongBookEditor.Marks after)
    {
        if (before.SameAs(after)) return null;
        var place = new Dictionary<int, int>(after.Songs.Count);
        for (var position = 0; position < after.Songs.Count; position++) place[after.Songs[position]] = position;
        var songs = new Dictionary<int, int>(before.Songs.Count);
        var parts = new Dictionary<int, Dictionary<int, int>>();
        for (var old = 0; old < before.Songs.Count; old++)
        {
            if (!place.TryGetValue(before.Songs[old], out var now)) continue;
            songs[old] = now;
            var was = before.Parts[old];
            var then = after.Parts[now];
            if (was.SequenceEqual(then)) continue;
            var partPlace = new Dictionary<int, int>(then.Count);
            for (var position = 0; position < then.Count; position++) partPlace[then[position]] = position;
            var map = new Dictionary<int, int>();
            for (var position = 0; position < was.Count; position++)
                if (partPlace.TryGetValue(was[position], out var target)) map[position] = target;
            parts[old] = map;
        }
        return new SongMoves(songs, parts);
    }
}

// ── План і «Історія» їдуть за піснями ──────────────────────────────────────

public static class SongMovesFollowing
{
    /// Пункти з піснями збірника, на який вказує `isBook`, — на нові місця
    /// пісень. Пісню прибрали — пункт лишається, але вже ні на що не вказує
    /// (номер −1): показати чужу пісню гірше, ніж не показати нічого.
    /// Повертає, чи щось змінилося.
    public static bool FollowSongs(this ServicePlan plan, SongMoves moves, Func<string, bool> isBook)
    {
        var changed = false;
        for (var position = 0; position < plan.Items.Count; position++)
        {
            var item = plan.Items[position];
            if (item.SongPart is not { } was || was.SongIndex < 0 || !isBook(was.BookFileName)) continue;
            var reference = was;
            if (moves.Song(was.SongIndex) is { } song)
            {
                // Частину прибрали — пункт веде на пісню цілком.
                reference = reference with
                {
                    SongIndex = song,
                    PartIndex = was.PartIndex is { } part ? moves.Part(part, was.SongIndex) : null,
                };
            }
            else reference = reference with { SongIndex = SongMoves.Gone, PartIndex = null };
            if (reference == was) continue;
            plan.Replace(position, item with { Content = PlanContent.OfSong(reference) });
            changed = true;
        }
        return changed;
    }

    /// Записи з піснями збірника `isBook` — на нові місця пісень; запис
    /// прибраної пісні лишається в журналі, але показати його вже нічого.
    public static bool FollowSongs(this ServiceHistory history, SongMoves moves, Func<string, bool> isBook)
    {
        var changed = false;
        for (var position = 0; position < history.Records.Count; position++)
        {
            var record = history.Records[position];
            if (record.RecordKind != HistoryRecord.Kind.Song || record.SongIndex < 0 || !isBook(record.SongBookFileName)) continue;
            var moved = record.Copy();
            if (moves.Song(record.SongIndex) is { } song)
            {
                moved.SongIndex = song;
                moved.PartIndex = moves.Part(record.PartIndex, record.SongIndex) ?? 0;
            }
            else moved.SongIndex = SongMoves.Gone;
            if (moved.SongIndex == record.SongIndex && moved.PartIndex == record.PartIndex) continue;
            history.Replace(position, moved);
            changed = true;
        }
        return changed;
    }
}
