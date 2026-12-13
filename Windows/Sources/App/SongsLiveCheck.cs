// =============================================================================
//  SongsLiveCheck.cs — правки Пісенника одразу всій програмі (ключ --songs-check)
// =============================================================================
//  Те саме, що на Mac перевіряють розділи «пісня-вручну» і «пісні-на-льоту»
//  (Diagnostics+ManualSong.swift, Diagnostics+SongsLive.swift). Власник
//  13.12.2026: «после добавления новой песни путем ручного ввода, программа не
//  видит новую песню и путает старые уже внесенные ранее» і «все обновления
//  изменений должны происходить на лету и не приводить к конфликтам в
//  программе».
//
//  Перевірка тисне справжні кнопки вкладки «Пісні» (подіями миші у вікно —
//  тьмяна кнопка не спрацює, як і в людини), відповідає на питання їхніми ж
//  кнопками і після кожної правки відкриває пункти Плану й записи «Історії»:
//  чи ті самі пісні й частини, чи зал, вкладки й пульт бачать те, що список.
//
//      ./dev.sh run --snapshot <тека> --only головне --data <копія даних>
//                   --remote-port 18113 --songs-check [збірник]
//
//  Файл збірника наприкінці повертається байт у байт.
// =============================================================================

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Slovo.Core;

namespace Slovo.App;

public static class SongsLiveCheck
{
    static int _failures;
    static Window _window = null!;

    public static int Run(Window window, string[] args)
    {
        _window = window;
        _failures = 0;
        var state = AppState.Shared;
        Console.WriteLine("[Пісні: правки одразу всій програмі]");
        if (MainWindow.Shared?.Songs is not { } songs || state.SongLibrary is not { } library)
        {
            Console.WriteLine("  ✗ немає вкладки «Пісні» чи бібліотеки пісень");
            return 1;
        }
        var at = Array.IndexOf(args, "--songs-check");
        var wanted = at + 1 < args.Length && !args[at + 1].StartsWith("--") ? args[at + 1] : "pv3055";
        if (library.EntryFor(wanted) is not { } entry)
        {
            Console.WriteLine($"  ✗ збірника «{wanted}» немає");
            return 1;
        }
        var other = state.SongBooks.Where(b => !Same(b.Id, entry.Id)).Select(b => (SongLibrary.Entry?)b).FirstOrDefault();
        var fileBefore = File.ReadAllBytes(entry.Url);
        try
        {
            ManualSong(state, songs, library, entry);
            Restore(songs, entry, fileBefore);
            LiveEdits(state, songs, library, entry, other);
        }
        finally
        {
            Restore(songs, entry, fileBefore);
        }
        Console.WriteLine(_failures == 0 ? "  Помилок немає." : $"  Помилок: {_failures}.");
        return _failures;
    }

    // --- Пісня, набрана вручну (як «пісня-вручну» на Mac) ------------------------------

    static void ManualSong(AppState state, SongsWorkspace songs, SongLibrary library, SongLibrary.Entry entry)
    {
        var model = songs.Model;
        var planCount = state.Plan.Count;
        var historyIds = state.History.Records.Select(r => r.Id).ToHashSet();
        try
        {
            Go(state, WorkMode.Songs);
            songs.SelectBook(entry.Id);
            Settle();
            songs.TypeSongQuery("");
            Settle();
            if (model.Book?.Songs.Count is not { } before || before < 2) { Note("Пісня, набрана вручну", false, "збірник не відкрився"); return; }

            // 1. Стара пісня — остання в збірнику, як у власника: перед новою
            //    стоять пісні, внесені раніше вручну.
            var old = before - 1;
            songs.ClickSongForCheck(old);
            Settle();
            var oldTitle = model.Song?.Title ?? "—";
            var oldParts = model.Song?.Parts.Count ?? 0;

            // 2. «Редагувати» і «Створити пісню» — справжні кнопки, форма, «Ок».
            EnterEditing(songs);
            if (!model.IsEditing) { Note("Режим правки", false, "не ввімкнувся"); return; }
            Click(songs.SongButtonForCheck("add"));
            if (SongSheets.Current is not { } form) { Note("Форма нової пісні", false, "не відкрилася"); return; }
            var stamp = (DateTimeOffset.Now.ToUnixTimeSeconds() % 100_000).ToString();
            var newTitle = $"Перевірка ручного вводу {stamp}";
            if (form.GetLogicalDescendants().OfType<FormField>().FirstOrDefault() is { } titleField) titleField.Text = newTitle;
            if (form.GetLogicalDescendants().OfType<LyricsEditor>().FirstOrDefault() is { } lyrics)
                lyrics.Text = "#Куплет 1\nПерший рядок нової пісні\nДругий рядок\n#Приспів\nПриспів нової пісні";
            form.GetLogicalDescendants().OfType<PushButton>().LastOrDefault(b => b.Prominent)?.Pressed?.Invoke();
            Settle();

            var fresh = model.SongIndex ?? -1;
            Note("Нова пісня в списку одразу",
                 fresh == before && model.Song?.Title == newTitle && songs.SongRows.PositionOfSong(fresh) != null,
                 $"пісень {model.Book?.Songs.Count ?? 0} (було {before}), вибрано №{fresh + 1} «{model.Song?.Title ?? "—"}»");
            Note("Програма знає, що вибрано нову пісню, а не колишню", state.SongIndex == fresh,
                 $"у вкладці №{fresh + 1}, у стані програми №{(state.SongIndex ?? -1) + 1}"
                 + (state.SongIndex == old ? $" — колишня «{Cut(oldTitle, 30)}»" : ""));

            // «Додати в План» з планшета чи браузера (команда plan-add) — бере вибране у вкладці.
            var planBeforeTablet = state.Plan.Count;
            state.AddCurrentToPlan();
            Settle();
            var tabletItem = state.Plan.Count > planBeforeTablet ? state.Plan.Items[^1].Title : null;
            Note("«Додати в План» з планшета бере нову пісню", tabletItem?.StartsWith(newTitle) == true,
                 $"додано «{Cut(tabletItem ?? "нічого", 50)}»");
            if (state.Plan.Count > planBeforeTablet) state.DeletePlan(Enumerable.Range(planBeforeTablet, state.Plan.Count - planBeforeTablet).ToList());

            // 3. Куплет нової пісні — подвійним клацанням у зал.
            songs.ClickPartForCheck(0, true);
            Settle();
            var shown = state.ShownSong?.Title ?? "—";
            var record1 = state.History.Records.FirstOrDefault(r => !historyIds.Contains(r.Id));
            Note("Куплет нової пісні в залі", shown == newTitle, $"у залі «{Cut(shown, 40)}»");
            Note("«Історія» пише нову пісню", record1 != null && record1.SongIndex == fresh,
                 record1 != null ? $"запис: пісня №{record1.SongIndex + 1}, частина {record1.PartIndex}" : "запису немає");
            if (record1 != null)
            {
                OtherSongInHall(state, songs);
                Go(state, WorkMode.Bible);
                state.ActivateHistory(record1, true);
                Settle();
                var back = state.ShownSong?.Title ?? "—";
                Note("Запис «Історії» повертає нову пісню", back == newTitle && model.Song?.Title == newTitle,
                     $"у залі «{Cut(back, 40)}», у вкладці «{Cut(model.Song?.Title ?? "—", 40)}»");
                Go(state, WorkMode.Songs);
            }

            // 4. Пункт Плану з новою піснею — меню «Додати в План», поки не збережено.
            if (model.Song is { } created) model.OnAddToPlan?.Invoke(created, null);
            Settle();
            var newItem = state.Plan.Count > planCount ? state.Plan.Items[^1] : null;
            OtherSongInHall(state, songs);
            Go(state, WorkMode.Bible);
            if (newItem != null) state.ActivatePlanItem(newItem, true);
            Settle();
            var unsavedPlan = state.ShownSong?.Title ?? "—";
            Note("План бачить нову пісню ще до «Зберегти»",
                 newItem != null && unsavedPlan == newTitle && model.Song?.Title == newTitle,
                 newItem == null ? "пункт не додався" : $"у залі «{Cut(unsavedPlan, 40)}», у вкладці «{Cut(model.Song?.Title ?? "—", 40)}»");

            // 5. «Зберегти» — кнопка панелі.
            Go(state, WorkMode.Songs);
            Click(songs.SaveButtonForCheck);
            Note("Збережено", !model.IsModified && library.Book(entry.Id)?.Songs.Count == before + 1,
                 $"у каталозі пісень {library.Book(entry.Id)?.Songs.Count ?? 0}");

            // 6. Пункт Плану з новою піснею — після збереження.
            OtherSongInHall(state, songs);
            Go(state, WorkMode.Bible);
            if (newItem != null) state.ActivatePlanItem(newItem, true);
            Settle();
            var savedPlan = state.ShownSong?.Title ?? "—";
            Note("План бачить нову пісню після «Зберегти»", savedPlan == newTitle && model.Song?.Title == newTitle,
                 $"у залі «{Cut(savedPlan, 40)}», у вкладці «{Cut(model.Song?.Title ?? "—", 40)}»");

            // 7. Пункт Плану зі старою піснею: вкладка мусить піти за ним.
            if (library.Book(entry.Id)?.Songs is { } saved && old < saved.Count) state.AddToPlan(state.PlanItemsForSong(saved[old]));
            Settle();
            if (state.Plan.Count > 0) state.ActivatePlanItem(state.Plan.Items[^1], true);
            Settle();
            var hallOld = state.ShownSong?.Title ?? "—";
            var tabOld = model.Song?.Title ?? "—";
            Note("Пункт Плану зі старою піснею: зал і вкладка — та сама пісня",
                 hallOld == oldTitle && tabOld == oldTitle && songs.PartRows.RowCount == oldParts,
                 $"у залі «{Cut(hallOld, 30)}», у вкладці «{Cut(tabOld, 30)}», частин у списку {songs.PartRows.RowCount} (чекали {oldParts})");

            // 8. Пошук і номер у полі швидкого вибору.
            Go(state, WorkMode.Songs);
            state.RunSearch($"ручного вводу {stamp}");
            var until = DateTime.Now.AddSeconds(10);
            do Settle(2); while (state.IsSearching && DateTime.Now < until);
            Note("Пошук знаходить нову пісню", state.SongHits.Any(h => h.SongIndex == fresh), $"знайдено рядків {state.SongHits.Count}");
            state.RunSearch("");
            Settle();
            songs.TypeSongQuery((before + 1).ToString());
            Settle();
            var byNumber = songs.SongRows.SongAt(0);
            Note("Номер нової пісні в полі швидкого вибору", byNumber == fresh, $"за номером {before + 1} — пісня №{(byNumber ?? -1) + 1}");
            songs.TypeSongQuery("");
            Settle();
        }
        finally
        {
            // Прибрати за собою: пункти Плану й записи «Історії» цієї частини.
            if (state.Plan.Count > planCount) state.DeletePlan(Enumerable.Range(planCount, state.Plan.Count - planCount).ToList());
            foreach (var record in state.History.Records.Where(r => !historyIds.Contains(r.Id)).ToList()) state.RemoveHistory(record.Id);
            Settle();
        }
    }

    // --- Правки на льоту (як «пісні-на-льоту» на Mac) -----------------------------------

    static void LiveEdits(AppState state, SongsWorkspace songs, SongLibrary library, SongLibrary.Entry entry, SongLibrary.Entry? other)
    {
        var model = songs.Model;
        Go(state, WorkMode.Songs);
        songs.SelectBook(entry.Id);
        Settle();
        songs.TypeSongQuery("");
        Settle();
        if (model.Book is not { Songs.Count: >= 60 } opened) { Note("Правки на льоту", false, "збірник із 60 піснями не відкрився"); return; }
        if (other is not { } second) { Note("Правки на льоту", false, "потрібен другий збірник"); return; }
        // Збірник, як у файлі: з ним звіряємо після «Не зберігати».
        var book = opened.Copy();
        var total = book.Songs.Count;

        // Пісні з неповторною назвою і щонайменше двома частинами: за назвою
        // їх і впізнаємо після будь-якої перестановки.
        var titleCount = book.Songs.GroupBy(s => s.Title).ToDictionary(g => g.Key, g => g.Count());
        int? Pick(int start)
        {
            for (var i = start; i < book.Songs.Count; i++)
                if (book.Songs[i].Parts.Count >= 2 && book.Songs[i].Title.Length > 0 && titleCount[book.Songs[i].Title] == 1) return i;
            return null;
        }
        if (Pick(10) is not { } a || Pick(a + 10) is not { } b || Pick(b + 10) is not { } c || c + 5 >= total)
        {
            Note("Правки на льоту", false, "не знайшлося трьох пісень із частинами");
            return;
        }
        const int removed = 5;
        string titleA = book.Songs[a].Title, titleB = book.Songs[b].Title, titleC = book.Songs[c].Title;
        var partA0 = book.Songs[a].Parts[0].Text;
        var partA1 = book.Songs[a].Parts[1].Text;
        var partB1 = book.Songs[b].Parts[1].Text;
        var partC0 = book.Songs[c].Parts[0].Text;

        // План: пісня C цілком і друга частина пісні B — так їх кладе меню.
        var planCount = state.Plan.Count;
        var historyIds = state.History.Records.Select(r => r.Id).ToHashSet();
        model.OnAddToPlan?.Invoke(opened.Songs[c], null);
        model.OnAddToPlan?.Invoke(opened.Songs[b], opened.Songs[b].Parts[1]);
        Settle();
        if (state.Plan.Count != planCount + 2) { Note("Правки на льоту", false, "пункти Плану не додалися"); return; }
        var itemC = state.Plan.Items[planCount].Id;
        var itemB = state.Plan.Items[planCount + 1].Id;
        // «Історія»: перша частина пісні A — подвійним клацанням у зал.
        songs.ClickSongForCheck(a);
        Settle();
        songs.ClickPartForCheck(0, true);
        Settle();
        if (state.History.Records.FirstOrDefault(r => r.RecordKind == HistoryRecord.Kind.Song && r.SongIndex == a)?.Id is not { } recordA)
        {
            Note("Правки на льоту", false, "показ пісні не ліг в «Історію»");
            return;
        }

        try
        {
            (string Title, string Part) Hall() => (state.ShownSong?.Title ?? "—", state.ShownPart?.Text ?? "");
            (string Title, string Part) ShowPlan(Guid id)
            {
                if (state.Plan.Items.FirstOrDefault(i => i.Id == id) is not { } item) return ("пункту немає", "");
                state.ActivatePlanItem(item, true);
                Settle();
                return Hall();
            }
            (string Title, string Part) ShowHistory(Guid id)
            {
                if (state.History.Records.FirstOrDefault(r => r.Id == id) is not { } record) return ("запису немає", "");
                state.ActivateHistory(record, true);
                Settle();
                return Hall();
            }
            // Три посилання — на ті самі пісні й частини, що й до правки.
            void ExpectAll(string step)
            {
                var seenC = ShowPlan(itemC);
                var seenB = ShowPlan(itemB);
                var seenA = ShowHistory(recordA);
                var good = seenC.Title == titleC && seenC.Part == partC0 && seenB.Title == titleB && seenB.Part == partB1
                           && seenA.Title == titleA && seenA.Part == partA0;
                Note($"{step}: План і «Історія» ведуть на ті самі пісні", good,
                     $"План «{Cut(seenC.Title, 28)}» / «{FirstLine(seenC.Part)}», План «{Cut(seenB.Title, 28)}» / «{FirstLine(seenB.Part)}», "
                     + $"Історія «{Cut(seenA.Title, 28)}» / «{FirstLine(seenA.Part)}»");
            }
            int? Position(string title) => model.Book?.Songs.FindIndex(s => s.Title == title) is { } i and >= 0 ? i : null;
            // Вибір у вкладці й вибір програми — одна й та сама пісня.
            void ExpectSelection(string step, string title)
            {
                var tab = model.Song?.Title ?? "—";
                var program = state.SelectedSong?.Title ?? "—";
                Note($"{step}: вкладка і програма — та сама пісня", tab == title && program == title,
                     $"у вкладці «{Cut(tab, 30)}», у програмі «{Cut(program, 30)}», чекали «{Cut(title, 30)}»");
            }
            string Sign() => RemoteControlServer.Shared.StateJson()["songList"]?.ToString() ?? "";

            // 1. «Редагувати» і видалити пісню, що стоїть вище за всі три.
            EnterEditing(songs);
            if (!model.IsEditing) { Note("Режим правки", false, "не ввімкнувся"); return; }
            var signBefore = Sign();
            songs.ClickSongForCheck(removed);
            Settle();
            var removedTitle = model.Song?.Title ?? "";
            Click(songs.SongButtonForCheck("del"));
            var asked = Answer("Да");
            Note($"Видалили пісню №{removed + 1}", asked && model.Book?.Songs.Count == total - 1 && model.Book.Songs.All(s => s.Title != removedTitle),
                 $"пісень {model.Book?.Songs.Count ?? 0} (було {total}){(asked ? "" : ", питання не з'явилося")}");
            ExpectAll("Після видалення пісні вище");

            // 2. Пісню C — на одну вище кнопкою «Перемістити вище».
            if (Position(titleC) is { } placeC)
            {
                songs.ClickSongForCheck(placeC);
                Settle();
                Click(songs.SongButtonForCheck("up"));
                Note("Пісня C піднялася на одну", Position(titleC) == placeC - 1, $"була №{placeC + 1}, стала №{(Position(titleC) ?? -1) + 1}");
                ExpectSelection("Після переміщення", titleC);
            }
            ExpectAll("Після переміщення пісні");

            // 3. Сортування за назвою (меню кнопки «Сортування») — переставляє майже весь збірник.
            var sortMenu = songs.SongButtonForCheck("sort")?.MenuBuilder?.Invoke();
            var byTitle = sortMenu?.ItemsSource?.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == SongCaptions.Caption("NSortByLiter", "По Названию").Replace("&", ""));
            byTitle?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Settle();
            var sorted = Answer("Да");
            Note("Сортування за назвою", sorted && byTitle != null, byTitle == null ? "пункту меню немає" : sorted ? "питання — «Да»" : "питання не з'явилося");
            ExpectAll("Після сортування за назвою");

            // 4. У пісні B міняються місцями дві перші частини: пункт Плану з її
            //    другою частиною мусить вести на ту саму частину, що вже перша.
            if (Position(titleB) is { } placeB)
            {
                songs.ClickSongForCheck(placeB);
                Settle();
                songs.ClickPartForCheck(0, false);
                Settle();
                var down = songs.PartButtonForCheck("down");
                var ready = $"частина {(model.PartIndex is { } p ? $"№{p + 1}" : "не вибрана")}, кнопка «Нижче» {(down?.IsActive == true ? "жива" : "тьмяна")}";
                Note("Вибрали куплет — кнопки частини ожили", down?.IsActive == true && model.HasPart, ready);
                Click(down);
                var moved = model.Book?.Songs[placeB].Parts[0].Text == partB1;
                Note("Частини пісні B переставлено", moved, $"перша тепер «{FirstLine(model.Book?.Songs[placeB].Parts[0].Text ?? "")}»; {ready}");
            }
            ExpectAll("Після переставляння частин");

            // 5. Куплет, що саме в залі, виправили — зал показує виправлене одразу,
            //    а стрілка веде далі тією самою піснею.
            if (Position(titleA) is { } placeA && model.Book?.Songs[placeA].Parts[0] is { } part)
            {
                songs.ClickSongForCheck(placeA);
                Settle();
                songs.ClickPartForCheck(0, true);
                Settle();
                // Повторний показ піднімає запис «Історії» нагору новим записом.
                if (state.History.Records.FirstOrDefault(r => r.RecordKind == HistoryRecord.Kind.Song && r.SongIndex == placeA && r.PartIndex == 0)?.Id is { } freshA)
                    recordA = freshA;
                var fixedText = "Виправлено на льоту. " + part.Text;
                model.ApplyPart(placeA, 0, part.Kind, fixedText, part.Align);
                Settle();
                var live = state.LiveSlide.MainText;
                Note("Виправлений куплет — у залі одразу", live.Contains("Виправлено на льоту"), $"у залі «{FirstLine(live)}»");
                partA0 = fixedText;
                state.StepSongPart(1, true);
                Settle();
                Note("Стрілка після правки — наступна частина тієї самої пісні", Hall().Title == titleA && Hall().Part == partA1,
                     $"у залі «{Cut(Hall().Title, 30)}» / «{FirstLine(Hall().Part)}»");
            }
            ExpectAll("Після правки тексту");

            // 6. Нова назва пісні C — і пункт Плану підписаний нею.
            if (Position(titleC) is { } placeC2)
            {
                var renamed = titleC + " (нова назва)";
                model.ApplySongAttributes(placeC2, s => s.Title = renamed);
                Settle();
                titleC = renamed;
                var caption = state.Plan.Items.FirstOrDefault(i => i.Id == itemC)?.Title ?? "—";
                Note("Пункт Плану — з новою назвою пісні", caption == renamed, $"у Плані «{Cut(caption, 50)}»");
            }
            ExpectAll("Після перейменування пісні");

            // 7. Нова назва збірника — у вкладці одразу.
            var bookTitle = model.Book?.Title ?? "";
            if (model.Book is { } current)
            {
                model.ApplyBookAttributes(bookTitle + " (перевірка)", current.ShortName, current.Publisher, current.RevisionDate, current.Comment, current.Charset);
                Settle();
                var tabs = songs.BookTabTitlesForCheck;
                Note("Нова назва збірника — у вкладці одразу", tabs.Contains(bookTitle + " (перевірка)"), $"вкладки: {string.Join(", ", tabs.Take(4))}");
            }

            // 8. Пульт: відбиток списку змінився, у списку — нинішні пісні.
            var list = RemoteControlServer.SongListJson(state);
            var remote = list["songs"]?.AsArray();
            var remoteHasC = remote?.Any(s => s?["title"]?.ToString() == titleC) == true;
            Note("Пульт бачить новий список пісень",
                 Sign() != signBefore && Sign().Length > 0 && remote?.Count == model.Book?.Songs.Count && remoteHasC
                 && list["revision"]?.ToString() == Sign(),
                 $"відбиток «{signBefore}» → «{Sign()}», у списку «{list["revision"]}», пісень у пульта {remote?.Count ?? 0}");

            // 9. Копія пісні вище за B — B зсувається на одну.
            if (Position(titleB) is { } placeB2 && placeB2 > 0)
            {
                songs.ClickSongForCheck(placeB2 - 1);
                Settle();
                Click(songs.SongButtonForCheck("dup"));
                Note("Копія пісні над B", Position(titleB) == placeB2 + 1, $"B була №{placeB2 + 1}, стала №{(Position(titleB) ?? -1) + 1}");
            }
            ExpectAll("Після копіювання пісні");

            // 10. «Не зберігати»: перейти на інший збірник і повернутися — збірник
            //     знову такий, як у файлі, і посилання — до пісень у файлі.
            titleA = book.Songs[a].Title;
            titleB = book.Songs[b].Title;
            titleC = book.Songs[c].Title;
            partA0 = book.Songs[a].Parts[0].Text;
            songs.SelectBook(second.Id);
            Settle();
            var discarded = Answer("Не сохранять");
            songs.SelectBook(entry.Id);
            Settle();
            Note("«Не зберігати» повернуло збірник із файла",
                 discarded && model.Book != null && model.Book.Songs.SequenceEqual(book.Songs) && !model.IsModified,
                 $"пісень {model.Book?.Songs.Count ?? 0} (у файлі {total}){(discarded ? "" : ", питання не з'явилося")}");
            var captionC = state.Plan.Items.FirstOrDefault(i => i.Id == itemC)?.Title ?? "—";
            Note("Пункт Плану — знову з назвою з файла", captionC == titleC, $"у Плані «{Cut(captionC, 50)}»");
            var tabsBack = songs.BookTabTitlesForCheck;
            Note("Вкладка збірника — знову з назвою з файла", tabsBack.Contains(bookTitle) && !tabsBack.Contains(bookTitle + " (перевірка)"),
                 $"вкладки: {string.Join(", ", tabsBack.Take(4))}");
            ExpectAll("Після «Не зберігати»");

            // 11. «Зберегти»: видалити пісню вище і записати; потім перечитати файл.
            EnterEditing(songs);
            songs.ClickSongForCheck(removed);
            Settle();
            Click(songs.SongButtonForCheck("del"));
            Answer("Да");
            Click(songs.SaveButtonForCheck);
            Note("Збережено", !model.IsModified && library.Book(entry.Id)?.Songs.Count == total - 1,
                 $"у каталозі пісень {library.Book(entry.Id)?.Songs.Count ?? 0}");
            ExpectAll("Після «Зберегти»");
            _ = model.ReloadBook();
            Settle();
            ExpectAll("Після перечитування файла");
        }
        finally
        {
            if (state.Plan.Count > planCount) state.DeletePlan(Enumerable.Range(planCount, state.Plan.Count - planCount).ToList());
            foreach (var record in state.History.Records.Where(r => !historyIds.Contains(r.Id)).ToList()) state.RemoveHistory(record.Id);
            Settle();
        }
    }

    // --- Помічники ------------------------------------------------------------------------

    /// Файл збірника — як був; незбережене відкинути («Не сохранять»).
    static void Restore(SongsWorkspace songs, SongLibrary.Entry entry, byte[] fileBefore)
    {
        var model = songs.Model;
        if (!File.ReadAllBytes(entry.Url).SequenceEqual(fileBefore)) File.WriteAllBytes(entry.Url, fileBefore);
        if (!Same(model.BookId, entry.Id)) return;
        _ = model.ReloadBook();
        Settle();
        if (model.IsModified) Answer("Не сохранять");
        Settle();
        if (model.IsEditing) { _ = model.LeaveEditMode(); Settle(); }
        songs.Sync();
        Settle();
    }

    /// Перед показом із Плану чи «Історії» — у залі інша пісня (перша в
    /// збірнику): інакше крок «пройшов» би й тоді, коли показ не спрацював, а
    /// в залі просто лишилася пісня з попереднього кроку.
    static void OtherSongInHall(AppState state, SongsWorkspace songs)
    {
        Go(state, WorkMode.Songs);
        songs.ClickSongForCheck(0);
        Settle();
        songs.ClickPartForCheck(0, true);
        Settle();
        if (state.ShownSong?.Index != 0) Note("У залі — інша пісня перед показом", false, $"у залі «{Cut(state.ShownSong?.Title ?? "—", 40)}»");
    }

    static void EnterEditing(SongsWorkspace songs)
    {
        if (songs.Model.IsEditing) return;
        Click(songs.MainButtonsForCheck.FirstOrDefault());
    }

    static void Go(AppState state, WorkMode mode)
    {
        state.Mode = mode;
        Signals.Shared.Send(Signals.Kind.Mode);
        Settle();
    }

    static void Note(string name, bool good, string detail)
    {
        if (!good) _failures++;
        Console.WriteLine($"  {(good ? "ок     " : "ПОМИЛКА")} {name}: {detail}");
    }

    /// Дати програмі відпрацювати відкладене: звірку вкладки, кадри, таймери.
    static void Settle(int rounds = 8)
    {
        for (var i = 0; i < rounds; i++) { Snapshot.Pump(2); Thread.Sleep(15); }
    }

    /// Клацнути, як мишею: подія у вікно в середину кнопки. Невидима кнопка
    /// клацання не отримає, тьмяна — не спрацює, як і в людини.
    static void Click(Control? control)
    {
        if (control == null) return;
        if (control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), _window) is not { } point) return;
        _window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        _window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Settle();
    }

    /// Відповісти на питання його ж кнопкою («Да», «Не сохранять»…).
    static bool Answer(string caption)
    {
        var until = DateTime.Now.AddSeconds(3);
        while (Alert.Shown == null && DateTime.Now < until) Settle(1);
        if (Alert.Shown is not { } alert) return false;
        var wanted = Captions.T(caption);
        if (alert.GetLogicalDescendants().OfType<PushButton>().FirstOrDefault(b => b.Title == wanted)?.Pressed is not { } press)
        {
            alert.Close();
            Settle();
            return false;
        }
        press();
        Settle();
        return true;
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static string Cut(string text, int length) => text.Length <= length ? text : text[..length];
    static string FirstLine(string text) => Cut(text.Split('\n')[0], 30);
}
