// =============================================================================
//  AppState.Songs.cs — пісні в стані програми (як пісенна частина AppState.swift)
// =============================================================================
//  Пісенники — ті, що лишили ввімкненими на вкладці «Модулі» (кого там немає —
//  показуємо). Частина пісні йде на слайд так само, як вірш: SongSlideComposer
//  ділить довгий куплет на сторінки, ставить номер пісні в адресу й знак кінця
//  після останньої частини. Стрілки на вкладці «Пісні» гортають сторінки й
//  частини, а не Біблію — навіть на краю пісні.
// =============================================================================

using Slovo.Core;

namespace Slovo.App;

public sealed partial class AppState
{
    public SongLibrary? SongLibrary { get; private set; }
    /// Пісенники, лишені ввімкненими на вкладці «Модулі».
    public List<SongLibrary.Entry> SongBooks { get; private set; } = new();
    /// Увесь каталог (і вимкнені) — вікну «Параметри».
    public IReadOnlyList<SongLibrary.Entry> AllSongBooks => SongLibrary?.Books ?? (IReadOnlyList<SongLibrary.Entry>)Array.Empty<SongLibrary.Entry>();
    public int SongRosterRevision { get; private set; }

    string _songBookId = "";
    public string SongBookID
    {
        get => _songBookId;
        set { if (_songBookId == value) return; _songBookId = value; Signals.Shared.Send(Signals.Kind.SongBook); RememberSongState(); }
    }
    public string SongQuery = "";
    /// Номер пісні в пісеннику (як songIndex на Mac).
    public int? SongIndex { get; set; }
    /// НОМЕР частини (SongPart.Index), а не її місце в списку — так його ставлять і
    /// список частин, і план, і історія.
    public int? SongPartIndex { get; set; }

    SongSlideComposer _songComposer = new();
    List<SongSlide> _songPages = new();
    int _songPageIndex;
    (Song Song, SongPart Part)? _shownSong;
    /// Збірник пісні на слайді. Пісню могли показати з Плану, а потім перейти
    /// на іншу вкладку збірника: правка того, іншого, збірника пісні на слайді
    /// не стосується. Порожньо — пісня вже ні з чим не пов'язана.
    string _shownSongBookId = "";
    string _liveSongTitle = "";

    /// Пісня на слайді (тримаємо, а не шукаємо заново: збирання слайда — на будь-яку зміну).
    public Song? ShownSong => _shownSong?.Song;
    public SongPart? ShownPart => _shownSong?.Part;
    public SongChunkPalette SongPalette => SettingsStore.Shared.Settings.SongPalette;

    /// Як підписувати пісню: номер у збірнику, у дужках, крапка після номера.
    public SongTitleFormat SongTitleFormat
    {
        get
        {
            var o = SettingsStore.Shared.Settings.Options;
            return new SongTitleFormat(o.SongNumberInCollection, o.SongDotAfterNumber, o.SongNumberInBrackets);
        }
    }

    /// Пісенники — разом із бібліотекою (applyLoaded на Mac).
    void LoadSongs(ModuleLibrary? loaded, IniSettings? config)
    {
        SongLibrary = new SongLibrary(loaded?.SongFiles ?? (IReadOnlyList<string>)Array.Empty<string>());
        RebuildSongBooks(SettingsStore.Shared.Settings.Modules);
        if (config != null) _songComposer = new SongSlideComposer(config);
        var remembered = Defaults.String("lastSongBook");
        if (remembered is { Length: > 0 } && SongBooks.Any(b => b.Id == remembered))
        {
            _songBookId = remembered;
            SongIndex = Defaults.Has("lastSongIndex") ? Defaults.Int("lastSongIndex") : null;
            SongPartIndex = Defaults.Has("lastSongPart") ? Defaults.Int("lastSongPart") : null;
        }
        if (_songBookId.Length == 0) _songBookId = SongBooks.FirstOrDefault().Id ?? "";
        Signals.Shared.Send(Signals.Kind.SongBook);
    }

    /// Видимий список пісенників за галочками «Модулів»; кого галочки не стосувалися —
    /// показуємо (ховати те, чого людина не вимикала, не можна).
    public void RebuildSongBooks(IEnumerable<ModuleRosterEntry> entries)
    {
        var flags = new Dictionary<string, bool>();
        foreach (var entry in entries.Where(e => e.IsSongBook)) flags[entry.Name.ToLowerInvariant()] = entry.IsEnabled;
        // Галочку ставили на «pv3055.vbm», а збірник уже «pv3055.songbook»: шукаємо й за старим ім'ям.
        var visible = AllSongBooks.Where(b =>
            flags.TryGetValue(Path.GetFileName(b.Url).ToLowerInvariant(), out var on) ? on
            : flags.TryGetValue(b.Id.ToLowerInvariant() + ".vbm", out var old) ? old : true).ToList();
        if (visible.Select(b => b.Id).SequenceEqual(SongBooks.Select(b => b.Id))) return;
        SongBooks = visible;
        SongRosterRevision++;
        // Відкритий пісенник вимкнули — на перший, що лишився.
        if (!visible.Any(b => b.Id == _songBookId))
        {
            _songBookId = visible.FirstOrDefault().Id ?? "";
            SongIndex = null;
            SongPartIndex = null;
        }
        Signals.Shared.Send(Signals.Kind.SongBook);
    }

    public List<SongMatch> SongMatches =>
        SongLibrary is { } library && _songBookId.Length > 0 ? library.Search(SongQuery, _songBookId) : new List<SongMatch>();

    /// Пісенник, відкритий у вкладці «Пісні», разом із правками, що ще не лягли
    /// на диск. Ставить вкладка; `null` — цього збірника в ній немає.
    public Func<string, SongBook?>? OpenSongBook;

    /// Пісенник за ім'ям — таким, яким його бачить оператор у вкладці.
    ///
    /// Каталог знає збірник лише таким, яким той лежить на диску, а вкладка
    /// показує й незбережене: нову пісню, набрану вручну, видно в списку і в
    /// залі одразу. План, «Історія» і планшет брали пісню з каталогу — і нової
    /// пісні не бачили, поки програму не перезапустять (власник 13.12.2026:
    /// «программа не видит новую песню… После перезапуска начинает работать»).
    public SongBook? SongBookFor(string id) => OpenSongBook?.Invoke(id) ?? SongLibrary?.Book(id);

    /// Номер — місце пісні в збірнику; беремо її з того самого збірника, що й
    /// список: інакше щойно набраної пісні немає.
    public Song? SelectedSong =>
        SongIndex is { } index && SongBookFor(_songBookId)?.Songs is { } songs && index >= 0 && index < songs.Count ? songs[index] : null;

    /// Стрілки на вкладці «Пісні» гортають частини пісні. Край пісні теж наш: інакше
    /// стрілка на останньому куплеті підмінила б слайд місцем Писання.
    public bool StepSongPart(int delta, bool live)
    {
        if ((_shownSong?.Song ?? SelectedSong) is not { Parts.Count: > 0 } song) return false;
        // Спершу сторінки всередині частини.
        var nextPage = _songPageIndex + delta;
        if (_songPages.Count > 1 && nextPage >= 0 && nextPage < _songPages.Count)
        {
            _songPageIndex = nextPage;
            ShowSongPage();
            if (live) ShowCurrentSlide();
            return true;
        }
        var current = SongPartIndex ?? song.Parts[0].Index;
        var position = song.Parts.FindIndex(p => p.Index == current);
        if (position < 0) position = 0;
        var next = position + delta;
        if (next < 0 || next >= song.Parts.Count) return true;
        var part = song.Parts[next];
        SongPartIndex = part.Index;
        // Крок усередині пісні на слайді — збірник той самий, що й був, хоч би
        // яку вкладку збірника оператор відтоді відкрив.
        if (_shownSong != null) { ComposeSongPart(song, part); RememberSongState(); }
        else ShowSongPart(song, part);
        // Назад — на ОСТАННЮ сторінку попередньої частини.
        if (delta < 0 && _songPages.Count > 1)
        {
            _songPageIndex = _songPages.Count - 1;
            ShowSongPage();
        }
        if (live) ShowCurrentSlide();
        Signals.Shared.Send(Signals.Kind.SongPart);
        return true;
    }

    /// Частина пісні йде на слайд так само, як вірш: свій текст, своя адреса.
    public void ShowSongPart(Song song, SongPart part)
    {
        _shownSongBookId = _songBookId;
        ComposeSongPart(song, part);
        RememberSongState();
    }

    /// Сторінки частини — без зміни збірника, з якого пісня на слайді.
    void ComposeSongPart(Song song, SongPart part, int page = 0)
    {
        _shownSong = (song, part);
        var isLast = song.Parts.Count > 0 && song.Parts[^1].Index == part.Index;
        _songPages = _songComposer.Slides(part, song, ShortNameOfSongBook(_shownSongBookId), isLast);
        _songPageIndex = page >= 0 && page < _songPages.Count ? page : 0;
        ShowSongPage();
    }

    /// Коротке ім'я Пісенника — ним підписується адреса, як у Біблії. Відкритий
    /// у вкладці збірник — з його ще не збереженими атрибутами.
    string ShortNameOfSongBook(string id)
    {
        var book = id.Length == 0 ? _songBookId : id;
        if (OpenSongBook?.Invoke(book) is { } open) return open.ShortName;
        return AllSongBooks.FirstOrDefault(b => string.Equals(b.Id, book, StringComparison.OrdinalIgnoreCase)).ShortName ?? "";
    }

    /// Пісенник поправили у вкладці. Пісня на слайді переїжджає разом із
    /// правкою і бере новий текст; зал, що показує ту саму сторінку, бачить
    /// виправлене одразу — без повторного показу (власник 13.12.2026: «все
    /// обновления изменений должны происходить на лету»). `book` — збірник
    /// після правки; `null` — правки відкинули.
    public void FollowSongEdit(string id, SongMoves? moves, SongBook? book)
    {
        if (_shownSong is not { } shown || _shownSongBookId.Length == 0
            || !string.Equals(_shownSongBookId, id, StringComparison.OrdinalIgnoreCase)) return;
        var oldSong = shown.Song.Index;
        var oldPart = shown.Song.Parts.FindIndex(p => p.Index == shown.Part.Index);
        if (oldPart < 0) oldPart = 0;
        var place = moves == null ? oldSong : moves.Song(oldSong);
        // Пісню видалили чи правки відкинули — на слайді лишається показане, а
        // наступні правки збірника цієї пісні вже не стосуються.
        if (place is not { } at || book == null || at < 0 || at >= book.Songs.Count || book.Songs[at].Parts.Count == 0)
        {
            _shownSongBookId = "";
            return;
        }
        var song = book.Songs[at];
        var partPlace = (moves == null ? oldPart : moves.Part(oldPart, oldSong)) ?? oldPart;
        var part = song.Parts[Math.Clamp(partPlace, 0, song.Parts.Count - 1)];
        if (song.Equals(shown.Song) && part == shown.Part) return;
        // Зал показує рівно ту сторінку, що й передпоказ, — тоді й він бере
        // виправлене. Показує інше — його не чіпаємо.
        var inHall = IsLive && !IsBlackout && !IsTextHidden && LiveSlide == Slide;
        if (SongPartIndex == shown.Part.Index) SongPartIndex = part.Index;
        ComposeSongPart(song, part, _songPageIndex);
        if (!inHall || LiveSlide == Slide) return;
        // Не «Показати»: той самий куплет у залі — нового запису «Історії» немає.
        LiveSlide = Slide;
        MarkLive();
        Signals.Shared.Send(Signals.Kind.Live);
        LiveChanged?.Invoke();
    }

    void ShowSongPage()
    {
        Slide = _songPageIndex >= 0 && _songPageIndex < _songPages.Count ? _songPages[_songPageIndex].Slide : Slide.Blank;
        Publish();
    }

    /// Перезбирання на вкладці «Пісні»: ту саму сторінку, на якій стоїмо.
    void RefreshSongSlide()
    {
        if (_songPages.Count > 0) ShowSongPage();
        else if (_shownSong is { } shown) ComposeSongPart(shown.Song, shown.Part);
        else { Slide = Slide.Blank; Publish(); }
    }

    /// Запис «Історії» для частини пісні.
    HistoryRecord? SongRecord(Slide slide, string quote)
    {
        if ((_shownSong?.Song ?? SelectedSong) is not { } song) return null;
        if (SongLibrary?.EntryFor(_songBookId) is not { } entry) return null;
        return new HistoryRecord(HistoryRecord.Kind.Song, HistoryRecord.CaptionFor(slide.Reference, quote), slide.Reference, quote,
                                 songBookFileName: Path.GetFileName(entry.Url), songIndex: song.Index, partIndex: SongPartIndex ?? 0);
    }

    /// Відкрити запис пісні з «Історії» (і показати).
    void OpenSongRecord(HistoryRecord record, bool show)
    {
        if (SongLibrary?.EntryForFileName(record.SongBookFileName) is not { } entry)
        {
            Journal.Say($"історія: пісенника «{record.SongBookFileName}» немає");
            return;
        }
        // Збірник — такий, яким його бачить вкладка. Пісню із запису могли
        // видалити: тоді не показуємо нічого — а не сусідню, що стала на її місце.
        if (SongBookFor(entry.Id) is not { } book || record.SongIndex < 0 || record.SongIndex >= book.Songs.Count)
        {
            Journal.Say($"історія: пісні №{record.SongIndex + 1} у «{entry.Id}» вже немає");
            return;
        }
        if (Mode != WorkMode.Songs) { Mode = WorkMode.Songs; Signals.Shared.Send(Signals.Kind.Mode); }
        SongBookID = entry.Id;
        SongIndex = record.SongIndex;
        SongPartIndex = record.PartIndex;
        Signals.Shared.Send(Signals.Kind.SongSelection);
        if (show)
        {
            var song = book.Songs[record.SongIndex];
            var part = song.Parts.FirstOrDefault(p => p.Index == record.PartIndex);
            if (song.Parts.Count > 0)
            {
                ShowSongPart(song, part.Text != null ? part : song.Parts[0]);
                ShowCurrentSlide();
            }
        }
    }

    void RememberSongState()
    {
        if (!_isRestored) return;
        Defaults.Set("lastSongBook", _songBookId);
        if (SongIndex is { } song) Defaults.Set("lastSongIndex", song); else Defaults.Remove("lastSongIndex");
        if (SongPartIndex is { } part) Defaults.Set("lastSongPart", part); else Defaults.Remove("lastSongPart");
    }

    /// «Додати в План» із пісні чи частини (підключається з перенесенням Плану).
    public Action<Song, SongPart?>? AddSongToPlan;

    /// Пісенник зберегли чи перечитали — каталог бере нову книгу.
    public void AdoptSongBook(string id, SongBook book)
    {
        SongLibrary?.Adopt(book, id);
        SongRosterRevision++;
        Signals.Shared.Send(Signals.Kind.SongBook);
    }
}
