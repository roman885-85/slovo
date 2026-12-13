import Foundation

/// Куди переїхали пісні й частини Пісенника після правки.
///
/// План та «Історія» тримають пісню номером — місцем у збірнику, як і
/// стара програма у PlanDef.ini та History.ini. Видалили пісню вище,
/// пересортували, вставили копію — і номер уже вказує на чужу пісню: пункт
/// Плану виводив у зал не те. Власник 13.12: «все обновления изменений
/// должны происходить на лету и не приводить к конфликтам в программе».
/// Редактор знає, куди перейшла кожна пісня (`SongBookEditor.songMarks`),
/// і посилання переїжджають слідом.
public struct SongMoves: Sendable, Equatable {
    /// Старе місце пісні → нове. Немає ключа — пісні більше немає.
    public var songs: [Int: Int]
    /// Лише для пісень, у яких частини додавали, прибирали чи переставляли:
    /// старе місце пісні → (старе місце частини → нове). Немає ключа
    /// частини — її прибрали.
    public var parts: [Int: [Int: Int]]

    public init(songs: [Int: Int], parts: [Int: [Int: Int]] = [:]) {
        self.songs = songs
        self.parts = parts
    }

    /// Нове місце пісні, що стояла на `old`; `nil` — її прибрали.
    public func song(_ old: Int) -> Int? { songs[old] }

    /// Нове місце частини `old` пісні, що стояла на `song`; `nil` — частину
    /// прибрали. Пісня мусить лишитися — це питають у `song(_:)`.
    public func part(_ old: Int, ofSong song: Int) -> Int? {
        guard let map = parts[song] else { return old }
        return map[old]
    }

    /// Де стояла до правки пісня, що тепер на `new`; `nil` — пісня нова.
    public func oldSong(_ new: Int) -> Int? {
        songs.first { $0.value == new }?.key
    }

    /// Де стояла до правки частина, що тепер на `new`, у пісні, яка до
    /// правки стояла на `song`; `nil` — частина нова.
    public func oldPart(_ new: Int, ofOldSong song: Int) -> Int? {
        guard let map = parts[song] else { return new }
        return map.first { $0.value == new }?.key
    }

    /// Мітка пісні чи частини, якої немає у файлі.
    static let gone = -1

    /// Переїзд за знімками міток «до» і «після»: мітка — це пісня, а не
    /// місце, тож нове місце пісні там, де тепер її мітка.
    static func between(_ before: SongBookEditor.Marks, _ after: SongBookEditor.Marks) -> SongMoves? {
        guard before != after else { return nil }
        var place: [Int: Int] = [:]
        place.reserveCapacity(after.songs.count)
        for (position, mark) in after.songs.enumerated() { place[mark] = position }
        var songs: [Int: Int] = [:]
        songs.reserveCapacity(before.songs.count)
        var parts: [Int: [Int: Int]] = [:]
        for (old, mark) in before.songs.enumerated() {
            guard let new = place[mark] else { continue }
            songs[old] = new
            let was = before.parts[old], now = after.parts[new]
            guard was != now else { continue }
            var partPlace: [Int: Int] = [:]
            for (position, partMark) in now.enumerated() { partPlace[partMark] = position }
            var map: [Int: Int] = [:]
            for (position, partMark) in was.enumerated() {
                if let target = partPlace[partMark] { map[position] = target }
            }
            parts[old] = map
        }
        return SongMoves(songs: songs, parts: parts)
    }
}

// MARK: - План і «Історія» їдуть за піснями

public extension ServicePlan {

    /// Пункти з піснями збірника, на який вказує `isBook`, — на нові місця
    /// пісень. Пісню прибрали — пункт лишається, але вже ні на що не вказує
    /// (номер −1): показати чужу пісню гірше, ніж не показати нічого.
    /// Повертає, чи щось змінилося.
    @discardableResult
    mutating func followSongs(_ moves: SongMoves, isBook: (String) -> Bool) -> Bool {
        var changed = false
        for position in items.indices {
            guard case .song(var reference) = items[position].content,
                  reference.songIndex >= 0, isBook(reference.bookFileName) else { continue }
            let old = reference.songIndex
            if let song = moves.song(old) {
                reference.songIndex = song
                if let part = reference.partIndex {
                    // Частину прибрали — пункт веде на пісню цілком.
                    reference.partIndex = moves.part(part, ofSong: old)
                }
            } else {
                reference.songIndex = SongMoves.gone
                reference.partIndex = nil
            }
            guard case .song(let was) = items[position].content, was != reference else { continue }
            var item = items[position]
            item.content = .song(reference)
            replace(at: position, with: item)
            changed = true
        }
        return changed
    }
}

public extension ServiceHistory {

    /// Записи з піснями збірника `isBook` — на нові місця пісень; запис
    /// прибраної пісні лишається в журналі, але показати його вже нічого.
    @discardableResult
    mutating func followSongs(_ moves: SongMoves, isBook: (String) -> Bool) -> Bool {
        var changed = false
        for position in records.indices {
            let record = records[position]
            guard record.kind == .song, record.songIndex >= 0, isBook(record.songBookFileName) else { continue }
            var moved = record
            if let song = moves.song(record.songIndex) {
                moved.songIndex = song
                moved.partIndex = moves.part(record.partIndex, ofSong: record.songIndex) ?? 0
            } else {
                moved.songIndex = SongMoves.gone
            }
            guard moved != record else { continue }
            replace(at: position, with: moved)
            changed = true
        }
        return changed
    }
}
