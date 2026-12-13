import AppKit
import SlovoCore

/// Правки Пісенника — уся програма бачить їх одразу і не плутає пісні.
///
/// Власник 13.12.2026: «все обновления изменений должны происходить на лету
/// и не приводить к конфликтам в программе». План та «Історія» тримають
/// пісню номером: видалили пісню вище, перемістили, відсортували — і номер
/// уже вказував на чужу. Перевірка ставить у План пісню цілком і частину
/// іншої пісні, третю виводить у зал (запис «Історії»), а тоді править
/// збірник кнопками вкладки й після кожної правки відкриває всі три: чи ті
/// самі пісні й частини. Далі — правка куплета, що саме в залі, нова назва
/// пісні й збірника, список для пульта, «Не зберігати» і «Зберегти».
/// Наприкінці файл збірника повертається як був.
extension Diagnostics {

    static func songsLiveSection(state: AppState) -> [Check] {
        let area = "Пісні"
        let name = "Правки Пісенника на льоту"
        wait(untilTrue: { state.songLibrary != nil && !state.songBooks.isEmpty }, seconds: 30)
        guard let library = state.songLibrary else {
            return [Check(area: area, name: name, status: .skipped, detail: "бібліотека пісень не прочиталася")]
        }
        let wanted = ProcessInfo.processInfo.environment["SLOVO_CHECK_BOOK"] ?? ""
        let entry = library.entry(wanted) ?? state.songBooks.max {
            (library.book($0.id)?.songs.count ?? 0) < (library.book($1.id)?.songs.count ?? 0)
        }
        guard let entry, (library.book(entry.id)?.songs.count ?? 0) >= 60 else {
            return [Check(area: area, name: name, status: .skipped, detail: "немає збірника з 60 піснями")]
        }
        guard let other = state.songBooks.first(where: { $0.id.caseInsensitiveCompare(entry.id) != .orderedSame }) else {
            return [Check(area: area, name: name, status: .skipped, detail: "потрібен другий збірник")]
        }

        let songs = NativeSongsWorkspace.shared
        let model = songs.model
        let desk = DeskModel.shared
        let wasMode = state.mode, wasLive = state.isLive
        let fileBefore = try? Data(contentsOf: entry.url)
        func settle(_ seconds: Double = 0.35) { wait(untilTrue: { false }, seconds: seconds) }
        func go(_ mode: AppState.WorkMode) {
            state.mode = mode
            Signals.shared.send(.mode)
            settle(0.3)
        }
        var checks: [Check] = []
        func note(_ title: String, _ good: Bool, _ detail: String) {
            checks.append(Check(area: area, name: title, status: good ? .ok : .failed, detail: detail))
        }

        defer {
            // Незбережене — відкинути («Не зберігати»), файл — як був.
            if model.isModified { answerNextAlert(.alertSecondButtonReturn) }
            if model.isEditing { model.leaveEditMode() }
            if let fileBefore {
                try? fileBefore.write(to: entry.url, options: .atomic)
            }
            if model.isModified { answerNextAlert(.alertSecondButtonReturn) }
            model.reloadBook()
            songs.bridge.sync()
            state.isLive = wasLive
            state.mode = wasMode
            Signals.shared.send(.mode)
        }

        state.isLive = true
        go(.songs)
        songs.selectBook(id: entry.id)
        settle()
        songs.typeSongQuery("")
        settle()
        guard let book = model.book, book.songs.count >= 60 else {
            return [Check(area: area, name: name, status: .skipped, detail: "збірник не відкрився")]
        }
        let total = book.songs.count

        // Пісні з неповторною назвою і щонайменше двома частинами: за назвою
        // їх і впізнаємо після будь-якої перестановки.
        let titleCount = Dictionary(book.songs.map { ($0.title, 1) }, uniquingKeysWith: +)
        func pick(from start: Int) -> Int? {
            (start..<book.songs.count).first {
                book.songs[$0].parts.count >= 2 && titleCount[book.songs[$0].title] == 1
                    && !book.songs[$0].title.isEmpty
            }
        }
        guard let a = pick(from: 10), let b = pick(from: a + 10), let c = pick(from: b + 10),
              c + 5 < total else {
            return [Check(area: area, name: name, status: .skipped, detail: "не знайшлося трьох пісень із частинами")]
        }
        let removed = 5
        var titleA = book.songs[a].title, titleB = book.songs[b].title, titleC = book.songs[c].title
        var partA0 = book.songs[a].parts[0].text
        let partA1 = book.songs[a].parts[1].text
        let partB1 = book.songs[b].parts[1].text
        let partC0 = book.songs[c].parts[0].text

        // План: пісня C цілком і друга частина пісні B — так їх кладе меню.
        let planCount = desk.plan.items.count
        model.onAddToPlan?(book.songs[c], nil)
        model.onAddToPlan?(book.songs[b], book.songs[b].parts[1])
        settle()
        guard desk.plan.items.count == planCount + 2 else {
            return [Check(area: area, name: name, status: .failed, detail: "пункти Плану не додалися")]
        }
        let itemC = desk.plan.items[planCount].id, itemB = desk.plan.items[planCount + 1].id
        // «Історія»: перша частина пісні A — подвійним клацанням у зал.
        songs.clickSong(row: a)
        settle()
        songs.clickPart(row: 0, live: true)
        settle()
        guard var recordA = desk.history.records.first(where: { $0.kind == .song && $0.songIndex == a })?.id else {
            return [Check(area: area, name: name, status: .failed, detail: "показ пісні не ліг в «Історію»")]
        }

        func firstLine(_ text: String) -> String {
            String((text.split(separator: "\n").first.map(String.init) ?? text).prefix(30))
        }
        /// Що зараз на слайді: пісня і перший рядок частини.
        func hall() -> (title: String, part: String) {
            (state.shownSongForCheck?.title ?? "—", state.shownSongPartForCheck?.text ?? "")
        }
        func showPlan(_ id: UUID) -> (title: String, part: String) {
            guard let item = desk.plan.items.first(where: { $0.id == id }) else { return ("пункту немає", "") }
            state.mode = .songs
            desk.activate(item, state: state)
            settle()
            return hall()
        }
        func showHistory(_ id: UUID) -> (title: String, part: String) {
            guard let record = desk.history.records.first(where: { $0.id == id }) else { return ("запису немає", "") }
            desk.activate(record, state: state, show: true)
            settle()
            return hall()
        }
        /// Три посилання — на ті самі пісні й частини, що й до правки.
        func expectAll(_ step: String) {
            let seenC = showPlan(itemC), seenB = showPlan(itemB), seenA = showHistory(recordA)
            let good = seenC.title == titleC && seenC.part == partC0
                && seenB.title == titleB && seenB.part == partB1
                && seenA.title == titleA && seenA.part == partA0
            note("\(step): План і «Історія» ведуть на ті самі пісні", good,
                 "План «\(seenC.title.prefix(28))» / «\(firstLine(seenC.part))», "
                    + "План «\(seenB.title.prefix(28))» / «\(firstLine(seenB.part))», "
                    + "Історія «\(seenA.title.prefix(28))» / «\(firstLine(seenA.part))»")
        }
        func position(of title: String) -> Int? { model.book?.songs.firstIndex { $0.title == title } }
        /// Вибір у вкладці і вибір програми — одна й та сама пісня.
        func expectSelection(_ step: String, _ title: String) {
            let tab = model.song?.title ?? "—"
            let program = state.selectedSong?.title ?? "—"
            note("\(step): вкладка і програма — та сама пісня", tab == title && program == title,
                 "у вкладці «\(tab.prefix(30))», у програмі «\(program.prefix(30))», чекали «\(title.prefix(30))»")
        }

        /// «Редагувати» — лише коли правки ще не ввімкнено: у режимі правки на
        /// тому місці інша кнопка.
        func enterEditing() {
            guard !model.isEditing else { return }
            pressSongButton(songs.mainButtons.first)
            settle()
        }

        // 1. «Редагувати» і видалити пісню, що стоїть вище за всі три.
        enterEditing()
        guard model.isEditing else {
            return [Check(area: area, name: name, status: .failed, detail: "режим правки не ввімкнувся")]
        }
        let signBefore = songs.songListSign
        songs.clickSong(row: removed)
        settle()
        let removedTitle = model.song?.title ?? ""
        answerNextAlert(.alertFirstButtonReturn)
        pressSongButton(songs.songButtons["del"])
        settle()
        note("Видалили пісню №\(removed + 1)", model.book?.songs.count == total - 1
                && model.book?.songs.contains { $0.title == removedTitle } == false,
             "пісень \(model.book?.songs.count ?? 0) (було \(total))")
        expectAll("Після видалення пісні вище")

        // 2. Пісню C — на одну вище кнопкою «Перемістити вище».
        if let placeC = position(of: titleC) {
            songs.clickSong(row: placeC)
            settle()
            pressSongButton(songs.songButtons["up"])
            settle()
            note("Пісня C піднялася на одну", position(of: titleC) == placeC - 1,
                 "була №\(placeC + 1), стала №\((position(of: titleC) ?? -1) + 1)")
            expectSelection("Після переміщення", titleC)
        }
        expectAll("Після переміщення пісні")

        // 3. Сортування за назвою — переставляє майже весь збірник.
        answerNextAlert(.alertFirstButtonReturn)
        model.sortSongs(.byTitle)
        settle()
        expectAll("Після сортування за назвою")

        // 4. У пісні B міняються місцями дві перші частини: пункт Плану з її
        //    другою частиною мусить вести на ту саму частину, що вже перша.
        if let placeB = position(of: titleB) {
            songs.clickSong(row: placeB)
            settle()
            songs.clickPart(row: 0, live: false)
            settle()
            let down = songs.partButtons["down"]
            let ready = "частина \(model.partIndex.map { "№\($0 + 1)" } ?? "не вибрана"), кнопка «Нижче» "
                + (down?.isEnabled == true ? "жива" : "тьмяна")
            note("Вибрали куплет — кнопки частини ожили", down?.isEnabled == true && model.hasPart, ready)
            pressSongButton(down)
            settle()
            let moved = model.book?.songs[placeB].parts.first?.text == partB1
            note("Частини пісні B переставлено", moved,
                 "перша тепер «\(firstLine(model.book?.songs[placeB].parts.first?.text ?? ""))»; \(ready)")
        }
        expectAll("Після переставляння частин")

        // 5. Куплет, що саме в залі, виправили — зал показує виправлене одразу,
        //    а стрілка веде далі тією самою піснею.
        if let placeA = position(of: titleA), let part = model.book?.songs[placeA].parts.first {
            songs.clickSong(row: placeA)
            settle()
            songs.clickPart(row: 0, live: true)
            settle()
            // Повторний показ піднімає запис «Історії» нагору новим записом.
            if let fresh = desk.history.records.first(where: { $0.kind == .song && $0.songIndex == placeA && $0.partIndex == 0 })?.id {
                recordA = fresh
            }
            let fixed = "Виправлено на льоту. " + part.text
            model.applyPart(songAt: placeA, partAt: 0, kind: part.kind, text: fixed, align: part.align)
            settle()
            let live = state.liveSlide.mainText
            note("Виправлений куплет — у залі одразу", live.contains("Виправлено на льоту"),
                 "у залі «\(firstLine(live))»")
            partA0 = fixed
            state.stepSongPart(by: 1, live: true)
            settle()
            note("Стрілка після правки — наступна частина тієї самої пісні",
                 hall().title == titleA && hall().part == partA1,
                 "у залі «\(hall().title.prefix(30))» / «\(firstLine(hall().part))»")
        }
        expectAll("Після правки тексту")

        // 6. Нова назва пісні C — і пункт Плану підписаний нею.
        if let placeC = position(of: titleC) {
            let renamed = titleC + " (нова назва)"
            model.applySongAttributes(at: placeC) { $0.title = renamed }
            settle()
            titleC = renamed
            let caption = desk.plan.items.first { $0.id == itemC }?.title ?? "—"
            note("Пункт Плану — з новою назвою пісні", caption == renamed, "у Плані «\(caption.prefix(50))»")
        }
        expectAll("Після перейменування пісні")

        // 7. Нова назва збірника — у вкладці одразу.
        let bookTitle = model.book?.title ?? ""
        if let current = model.book {
            model.applyBookAttributes(title: bookTitle + " (перевірка)", shortName: current.shortName,
                                      publisher: current.publisher, revisionDate: current.revisionDate,
                                      comment: current.comment, charset: current.charset)
            settle()
            let tabs = songs.bookTabTitlesForCheck
            note("Нова назва збірника — у вкладці одразу", tabs.contains(bookTitle + " (перевірка)"),
                 "вкладки: \(tabs.prefix(4).joined(separator: ", "))")
        }

        // 8. Пульт: відбиток списку змінився, у списку — нинішні пісні.
        let list = RemoteControlServer.shared.songListJSON(state: state)
        let remoteSongs = list["songs"] as? [[String: Any]] ?? []
        let remoteHasC = remoteSongs.contains { ($0["title"] as? String) == titleC }
        note("Пульт бачить новий список пісень", songs.songListSign != signBefore
                && remoteSongs.count == model.book?.songs.count && remoteHasC,
             "відбиток \(signBefore) → \(songs.songListSign), пісень у пульта \(remoteSongs.count)")

        // 9. Копія пісні вище за B — B зсувається на одну.
        if let placeB = position(of: titleB), placeB > 0 {
            songs.clickSong(row: placeB - 1)
            settle()
            pressSongButton(songs.songButtons["dup"])
            settle()
            note("Копія пісні над B", position(of: titleB) == placeB + 1,
                 "B була №\(placeB + 1), стала №\((position(of: titleB) ?? -1) + 1)")
        }
        expectAll("Після копіювання пісні")

        // 10. «Не зберігати»: перейти на інший збірник і повернутися — збірник
        //     знову такий, як у файлі, і посилання — до пісень у файлі.
        titleA = book.songs[a].title
        titleB = book.songs[b].title
        titleC = book.songs[c].title
        partA0 = book.songs[a].parts[0].text
        answerNextAlert(.alertSecondButtonReturn)
        songs.selectBook(id: other.id)
        settle()
        songs.selectBook(id: entry.id)
        settle()
        note("«Не зберігати» повернуло збірник із файла", model.book?.songs == book.songs && !model.isModified,
             "пісень \(model.book?.songs.count ?? 0) (у файлі \(total))")
        let captionC = desk.plan.items.first { $0.id == itemC }?.title ?? "—"
        note("Пункт Плану — знову з назвою з файла", captionC == titleC, "у Плані «\(captionC.prefix(50))»")
        let tabs = songs.bookTabTitlesForCheck
        note("Вкладка збірника — знову з назвою з файла", tabs.contains(bookTitle) && !tabs.contains(bookTitle + " (перевірка)"),
             "вкладки: \(tabs.prefix(4).joined(separator: ", "))")
        expectAll("Після «Не зберігати»")

        // 11. «Зберегти»: видалити пісню вище і записати; потім перечитати файл.
        enterEditing()
        songs.clickSong(row: removed)
        settle()
        answerNextAlert(.alertFirstButtonReturn)
        pressSongButton(songs.songButtons["del"])
        settle()
        pressSongButton(songs.saveButton)
        settle()
        note("Збережено", !model.isModified && library.book(entry.id)?.songs.count == total - 1,
             "у файлі-копії каталогу пісень \(library.book(entry.id)?.songs.count ?? 0)")
        expectAll("Після «Зберегти»")
        model.reloadBook()
        settle()
        expectAll("Після перечитування файла")

        return checks
    }

    /// Відповісти на наступне модальне питання (NSAlert) так, як оператор:
    /// натиснути його кнопку. Кнопки NSAlert мають мітки 1000, 1001, 1002 —
    /// це й є відповідь `runModal`.
    static func answerNextAlert(_ response: NSApplication.ModalResponse) {
        let deadline = Date().addingTimeInterval(5)
        let timer = Timer(timeInterval: 0.15, repeats: true) { timer in
            MainActor.assumeIsolated {
                if Date() > deadline { timer.invalidate(); return }
                guard let window = NSApp.modalWindow else { return }
                timer.invalidate()
                if let button = alertButton(in: window.contentView, tag: response.rawValue) {
                    button.performClick(nil)
                } else {
                    NSApp.stopModal(withCode: response)
                }
            }
        }
        RunLoop.main.add(timer, forMode: .default)
        RunLoop.main.add(timer, forMode: .modalPanel)
    }

    private static func alertButton(in view: NSView?, tag: Int) -> NSButton? {
        guard let view else { return nil }
        if let button = view as? NSButton, button.tag == tag { return button }
        for child in view.subviews {
            if let found = alertButton(in: child, tag: tag) { return found }
        }
        return nil
    }
}
