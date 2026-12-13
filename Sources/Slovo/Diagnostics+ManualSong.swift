import AppKit
import SlovoCore

/// Пісня, набрана вручну, — уся програма бачить її одразу, без перезапуску.
///
/// Власник 13.12.2026: «после добавления новой песни путем ручного ввода,
/// программа не видит новую песню и путает старые уже внесенные ранее. После
/// перезапуска программы начинает работать». Перевірка проходить шлях
/// оператора кнопками вкладки «Пісні»: клацнув стару пісню → «Редагувати» →
/// «Створити пісню» (форма, «Ок») → куплет нової в зал → пункт Плану з новою
/// → «Зберегти» → знову План і «Історія» → пункт Плану зі старою піснею →
/// «Додати в План» з планшета → пошук і номер у полі швидкого вибору.
/// Наприкінці файл збірника, План і «Історія» повертаються як були.
extension Diagnostics {

    static func manualSongSection(state: AppState) -> [Check] {
        let area = "Пісні"
        let name = "Пісня, набрана вручну: видна всім одразу"
        wait(untilTrue: { state.songLibrary != nil && !state.songBooks.isEmpty }, seconds: 30)
        guard let library = state.songLibrary else {
            return [Check(area: area, name: name, status: .skipped, detail: "бібліотека пісень не прочиталася")]
        }
        // Збірник — названий у SLOVO_CHECK_BOOK або найбільший із видимих:
        // у власника пісні додають у «Песнь Возрождения 3055» (3182 пісні).
        let wanted = ProcessInfo.processInfo.environment["SLOVO_CHECK_BOOK"] ?? ""
        let entry = library.entry(wanted) ?? state.songBooks.max {
            (library.book($0.id)?.songs.count ?? 0) < (library.book($1.id)?.songs.count ?? 0)
        }
        guard let entry, (library.book(entry.id)?.songs.count ?? 0) >= 2 else {
            return [Check(area: area, name: name, status: .skipped, detail: "немає збірника з піснями")]
        }

        let songs = NativeSongsWorkspace.shared
        let model = songs.model
        let desk = DeskModel.shared
        let wasMode = state.mode, wasLive = state.isLive
        let planCount = desk.plan.items.count
        let historyIDs = Set(desk.history.records.map(\.id))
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
            // Прибрати за собою: пункти Плану, записи «Історії», файл збірника.
            if desk.plan.items.count > planCount {
                desk.deletePlan(atOffsets: IndexSet(integersIn: planCount..<desk.plan.items.count))
            }
            for record in desk.history.records where !historyIDs.contains(record.id) {
                desk.removeHistory(record.id)
            }
            if model.isEditing, !model.isModified { model.leaveEditMode() }
            if let fileBefore, !model.isModified {
                try? fileBefore.write(to: model.editor?.url ?? entry.url, options: .atomic)
                model.reloadBook()
            }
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
        guard let before = model.book?.songs.count, before >= 2 else {
            return [Check(area: area, name: name, status: .skipped, detail: "збірник не відкрився")]
        }

        // 1. Стара пісня — остання в збірнику, як у власника: перед новою
        //    стоять пісні, внесені раніше вручну.
        let old = before - 1
        songs.clickSong(row: old)
        settle()
        let oldTitle = model.song?.title ?? "—"
        let oldParts = model.song?.parts.count ?? 0

        // 2. «Редагувати» і «Створити пісню» — справжні кнопки.
        pressSongButton(songs.mainButtons.first)
        settle()
        guard model.isEditing else {
            return [Check(area: area, name: name, status: .failed, detail: "режим правки не ввімкнувся")]
        }
        pressSongButton(songs.songButtons["add"])
        settle(0.5)
        guard let form = NSApp.windows.lazy.compactMap({ $0.contentView as? NativeSongSheets.SongAttributes }).first else {
            return [Check(area: area, name: name, status: .failed, detail: "форма нової пісні не відкрилася")]
        }
        let stamp = String(Int(Date().timeIntervalSince1970) % 100_000)
        let newTitle = "Перевірка ручного вводу \(stamp)"
        let fields = form.subviews.compactMap { $0 as? NSTextField }.filter(\.isEditable)
        fields.first?.stringValue = newTitle
        if let lyrics = form.subviews.lazy.compactMap({ $0 as? NativeSongLyricsView }).first {
            lyrics.text = "#Куплет 1\nПерший рядок нової пісні\nДругий рядок\n#Приспів\nПриспів нової пісні"
        }
        form.buttons.last?.performClick(nil)
        settle(0.5)

        let fresh = model.songIndex ?? -1
        note("Нова пісня в списку одразу",
             fresh == before && model.song?.title == newTitle && songs.songRows.position(ofSong: fresh) != nil,
             "пісень \(model.book?.songs.count ?? 0) (було \(before)), вибрано №\(fresh + 1) «\(model.song?.title ?? "—")»")
        note("Програма знає, що вибрано нову пісню, а не колишню",
             state.songIndex == fresh,
             "у вкладці №\(fresh + 1), у стані програми №\((state.songIndex ?? -1) + 1)"
                + (state.songIndex == old ? " — колишня «\(oldTitle.prefix(30))»" : ""))

        // «Додати в План» з планшета чи браузера — одразу після «Ок»: бере те,
        // що вибране у вкладці, тобто нову пісню (чи її частину).
        let planBeforeTablet = desk.plan.items.count
        desk.addCurrentToPlan(state: state)
        settle()
        let tabletItem = desk.plan.items.count > planBeforeTablet ? desk.plan.items.last?.title : nil
        note("«Додати в План» з планшета бере нову пісню",
             tabletItem?.hasPrefix(newTitle) == true, "додано «\((tabletItem ?? "нічого").prefix(50))»")
        if desk.plan.items.count > planBeforeTablet {
            desk.deletePlan(atOffsets: IndexSet(integersIn: planBeforeTablet..<desk.plan.items.count))
        }

        // 3. Куплет нової пісні — подвійним клацанням у зал.
        songs.clickPart(row: 0, live: true)
        settle()
        let shown = state.shownSongForCheck?.title ?? "—"
        let record1 = desk.history.records.first { !historyIDs.contains($0.id) }
        note("Куплет нової пісні в залі", shown == newTitle, "у залі «\(shown.prefix(40))»")
        note("«Історія» пише нову пісню",
             record1.map { $0.songIndex == fresh } ?? false,
             record1.map { "запис: пісня №\($0.songIndex + 1), частина \($0.partIndex)" } ?? "запису немає")
        /// Перед показом із Плану чи «Історії» — у залі інша пісня (перша в
        /// збірнику): інакше крок «пройшов» би й тоді, коли показ не спрацював,
        /// а в залі просто лишилася пісня з попереднього кроку.
        func otherSongInHall() {
            go(.songs)
            songs.clickSong(row: 0)
            settle()
            songs.clickPart(row: 0, live: true)
            settle()
            if state.shownSongForCheck?.index != 0 {
                note("У залі — інша пісня перед показом", false, "у залі «\((state.shownSongForCheck?.title ?? "—").prefix(40))»")
            }
        }
        if let record1 {
            otherSongInHall()
            go(.bible)
            desk.activate(record1, state: state, show: true)
            settle(0.5)
            let back = state.shownSongForCheck?.title ?? "—"
            note("Запис «Історії» повертає нову пісню", back == newTitle && model.song?.title == newTitle,
                 "у залі «\(back.prefix(40))», у вкладці «\((model.song?.title ?? "—").prefix(40))»")
            go(.songs)
        }

        // 4. Пункт Плану з новою піснею — меню «Додати в План», поки не збережено.
        if let song = model.song { model.onAddToPlan?(song, nil) }
        settle()
        let newItem = desk.plan.items.count > planCount ? desk.plan.items.last : nil
        otherSongInHall()
        go(.bible)
        if let newItem { desk.activate(newItem, state: state, live: true) }
        settle(0.5)
        let unsavedPlan = state.shownSongForCheck?.title ?? "—"
        note("План бачить нову пісню ще до «Зберегти»",
             newItem != nil && unsavedPlan == newTitle && model.song?.title == newTitle,
             newItem == nil ? "пункт не додався"
                : "у залі «\(unsavedPlan.prefix(40))», у вкладці «\((model.song?.title ?? "—").prefix(40))»")

        // 5. «Зберегти» — кнопка панелі.
        go(.songs)
        pressSongButton(songs.saveButton)
        settle()
        note("Збережено", !model.isModified && library.book(entry.id)?.songs.count == before + 1,
             "у файлі-копії каталогу пісень \(library.book(entry.id)?.songs.count ?? 0)")

        // 6. Пункт Плану з новою піснею — після збереження.
        otherSongInHall()
        go(.bible)
        if let newItem { desk.activate(newItem, state: state, live: true) }
        settle(0.5)
        let savedPlan = state.shownSongForCheck?.title ?? "—"
        note("План бачить нову пісню після «Зберегти»",
             savedPlan == newTitle && model.song?.title == newTitle,
             "у залі «\(savedPlan.prefix(40))», у вкладці «\((model.song?.title ?? "—").prefix(40))»")

        // 7. Пункт Плану зі старою піснею: вкладка мусить піти за ним.
        if let song = library.book(entry.id)?.songs[old] {
            desk.addToPlan(desk.planItems(forSong: song, state: state))
        }
        settle()
        if let oldItem = desk.plan.items.last {
            desk.activate(oldItem, state: state, live: true)
        }
        settle(0.5)
        let hallOld = state.shownSongForCheck?.title ?? "—"
        let tabOld = model.song?.title ?? "—"
        note("Пункт Плану зі старою піснею: зал і вкладка — та сама пісня",
             hallOld == oldTitle && tabOld == oldTitle && songs.partRows.rowCount == oldParts,
             "у залі «\(hallOld.prefix(30))», у вкладці «\(tabOld.prefix(30))», частин у списку \(songs.partRows.rowCount) (чекали \(oldParts))")

        // 8. Пошук і номер у полі швидкого вибору.
        desk.runSearch("ручного вводу \(stamp)", state: state)
        wait(untilTrue: { !desk.isSearching }, seconds: 10)
        let found = desk.songHits.contains { $0.songIndex == fresh }
        note("Пошук знаходить нову пісню", found, "знайдено рядків \(desk.songHits.count)")
        desk.runSearch("", state: state)
        songs.typeSongQuery(String(before + 1))
        settle()
        let byNumber = songs.songRows.song(at: 0)
        note("Номер нової пісні в полі швидкого вибору", byNumber == fresh,
             "за номером \(before + 1) — пісня №\((byNumber ?? -1) + 1)")
        songs.typeSongQuery("")
        settle()
        return checks
    }

    /// Натиснути кнопку панелі Пісенника так, як мишею: подією `mouseDown`.
    static func pressSongButton(_ button: NativeSongButton?) {
        guard let button, let window = button.window else { return }
        let point = button.convert(NSPoint(x: button.bounds.midX, y: button.bounds.midY), to: nil)
        guard let event = NSEvent.mouseEvent(with: .leftMouseDown, location: point, modifierFlags: [],
                                             timestamp: ProcessInfo.processInfo.systemUptime,
                                             windowNumber: window.windowNumber, context: nil,
                                             eventNumber: 0, clickCount: 1, pressure: 1) else { return }
        button.mouseDown(with: event)
    }
}
