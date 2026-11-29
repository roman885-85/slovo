// =============================================================================
//  PresentationPlayer.cs — показ презентації з ефектами PowerPoint
//  (Native/Show/PresentationPlayer.swift)
// =============================================================================
//  Перехід між слайдами, анімація об'єктів за клацаннями, вставлені звук і відео,
//  зміна слайдів за часом із файла.
//
//  Зал отримує готові кадри тією самою дорогою, що й нерухома сторінка
//  (`AppState.PushStillFrame`), тому анімація одразу йде і на проектор, і в
//  дзеркала, і в NDI та «Відео по Wi-Fi» — нових вікон і шарів немає. Кадри
//  малюються поза головним потоком: крок анімації й morph — з готових шарів і
//  картинок фігур (`PPTXStepPlan`, `PPTXMorphPlan`); наступний крок і наступний
//  слайд готуються заздалегідь, поки слайд стоїть. Якщо малювання не встигає,
//  зайвий такт просто пропускається. Проміжні кадри — `PushStillFrame(settled:
//  false)`: лише кадр залу, дзеркал і мережі (`StillFrameChanged`), без
//  `LiveChanged` (повна пересборка виводів: текст залу, веб, NDI зі стилем, пульт);
//  кінцевий точний кадр — `settled: true`, малюється у фоні.
//
//  Перемикачі біля слайд-шоу: «Ефекти» (вимкнено — нерухомі сторінки) і «Вручну»
//  (час слайдів і цикл із файла не діють — слайди міняються лише клацанням).
//
//  Відмінності від Mac: такт — таймер потоку з передачею в головний (а не
//  NSTimer; так само працює й без вікна, у самоперевірці); кадри — SKBitmap,
//  а не CGImage, тож їх звільняємо самі, і із запізненням: фоновий потік може
//  ще малювати попередній; звук і ролик слайда — у `EmbeddedMedia` (LibVLC), і
//  звуки різних слайдів з однаковим номером фігури не плутаються (ключ —
//  слайд і фігура); кадр складає процесор (Skia), а не відеокарта.
// =============================================================================

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using SkiaSharp;
using Slovo.Core;

namespace Slovo.App;

public sealed class PresentationPlayer
{
    public const string EffectsKey = "presentationEffects";
    /// Зберігає «правила файла діють» (true) — перемикач «Вручну» показує протилежне.
    public const string AutoAdvanceKey = "presentationAutoAdvance";

    public static bool EffectsEnabled => !Defaults.Has(EffectsKey) || Defaults.Bool(EffectsKey);
    /// Час слайдів і цикл із файла діють (перемикач «Вручну» вимкнено).
    public static bool AutoAdvanceEnabled => !Defaults.Has(AutoAdvanceKey) || Defaults.Bool(AutoAdvanceKey);
    public static bool ManualAdvance => !AutoAdvanceEnabled;

    /// Чи діють у цьому файлі час слайдів: перемикач «Вручну» вимкнено і в самому файлі не сказано «вручну».
    public static bool UsesTimings(PPTXDocument document) => AutoAdvanceEnabled && document.Show.UseTimings;
    /// Чи йде показ по колу: так сказано у файлі (цикл чи кіоск) і перемикач «Вручну» вимкнено.
    public static bool Loops(PPTXDocument document) => AutoAdvanceEnabled && document.Show.Loop;

    /// Кадрів на секунду.
    const int FramesPerSecond = 30;

    readonly AppState _state;
    /// Автоперехід за таймером слайда: просить воркспейс гортнути.
    public Action? OnAdvanceRequest;
    /// Таймер автопереходу поставлено чи знято — підпис під слайдом каже, коли слайд зміниться сам.
    public Action? OnAutoAdvanceChange;
    /// Коли слайд зміниться сам (час із файла, UTC); `null` — чекає клацання.
    public DateTime? AutoAdvanceDeadline { get; private set; }

    public PresentationPlayer(AppState state) { _state = state; }

    // ── Що в залі ──────────────────────────────────────────────────────────

    PPTXDocument? _document;
    int _slideIndex;
    int _completed;
    string _title = "";
    SizeD _size = new(1920, 1080);
    /// `StillSerial` залу після останнього, що віддав цей програвач: інший — зал уже не його.
    int _lastSerial = -1;
    (PPTXDocument Document, int Index)? _lastSlide;
    /// Лічильник того, що показано: кадр, домальований у фоні для старого стану, у зал не йде.
    int _epoch;

    PPTXDocument.Slide? Slide =>
        _document != null && _slideIndex >= 0 && _slideIndex < _document.Slides.Count ? _document.Slides[_slideIndex] : null;

    /// Скільки вставлених звуків і роликів грає зараз — самоперевірці.
    public int PlayingMediaCount { get { lock (_embeddedLock) return _embedded.Values.Count(item => item.IsPlaying); } }

    /// Колір центра останнього кадра ролика (за номером фігури) — самоперевірці.
    public (int R, int G, int B)? VideoCenter(int shape)
    {
        lock (_embeddedLock)
            return _embedded.FirstOrDefault(pair => pair.Key.Shape == shape).Value?.CenterPixel();
    }

    /// Стан вставлених звуків і роликів — самоперевірці: чи грає, де в файлі, скільки кадрів ролика прийшло.
    public List<(int Slide, int Shape, bool Playing, double Position, long Frames)> MediaState()
    {
        lock (_embeddedLock)
            return _embedded.Select(pair => (pair.Key.Slide, pair.Key.Shape, pair.Value.IsPlaying, pair.Value.Position, pair.Value.FramesDecoded)).ToList();
    }

    /// Скільки кроків анімації слайда вже виконано.
    public int CompletedSteps => _completed;

    /// Чи йде зараз перехід чи крок.
    public bool IsBusy => _job is { IsWatch: false };

    /// Чи стоїть у залі те, що віддав цей програвач.
    public bool IsHoldingHall => _state.StillShown && _state.StillSerial == _lastSerial;

    /// Чи слайду потрібен програвач: перехід, кроки анімації, вставлене медіа чи зміна за часом.
    public static bool WantsPlayback(PPTXDocument.Slide slide, PPTXDocument document)
    {
        // Слайд зі зміною за часом: сам він може нічого не малювати, але гортатися за таймером має — і тоді, коли
        // ефекти вимкнено (час слайдів — правило показу, а не ефект).
        if (UsesTimings(document) && slide.Transition.AdvanceAfter != null) return true;
        if (!EffectsEnabled) return false;
        if (!slide.Transition.IsInstant) return true;
        if (slide.Timeline.Steps.Count > 0) return true;
        return slide.Shapes.Any(shape => shape.Media != null);
    }

    // ── Показати слайд ─────────────────────────────────────────────────────

    /// Слайд у зал. `mark` — знак сторінки показу (за ним воркспейс пізнає, що саме в залі). `fromBack` — на слайд
    /// повернулися стрілкою «назад»: PowerPoint показує його вже зібраним, а не з початку анімації, і без свого
    /// переходу (той грає лише вперед).
    public void Present(PPTXDocument document, int slideIndex, string mark, string title, bool fromBack = false)
    {
        if (slideIndex < 0 || slideIndex >= document.Slides.Count) return;

        // Те, що зараз у залі: з нього піде перехід. Копія — свій SKBitmap, його малює фоновий потік.
        SKBitmap? previousHall = null;
        if (_state.IsLive && _state.HallStillImage is { } hallImage)
        {
            try { previousHall = SKBitmap.FromImage(hallImage); }
            catch (Exception error) { Journal.Say($"презентація: кадр залу не прочитався — {error.Message}"); }
        }
        var previousSlide = IsHoldingHall ? _lastSlide : null;
        var previousCompleted = _completed;

        CancelJob();
        RetireMediaForNewSlide();
        _epoch++;
        _document = document;
        _slideIndex = slideIndex;
        var slide = document.Slides[slideIndex];
        var effects = EffectsEnabled;
        // Ефекти вимкнено — слайд одразу зібраний, без переходу й кроків (лише час слайдів).
        _completed = fromBack || !effects ? slide.Timeline.Steps.Count : 0;
        _title = title;
        const double height = 1080.0;
        _size = new SizeD(Math.Round(height * document.CanvasSize.Width / Math.Max(document.CanvasSize.Height, 1)), height);
        _lastSlide = (document, slideIndex);

        var target = PreparedImage(document, slideIndex, _completed) ?? RenderStatic(_completed);
        if (target == null)
        {
            previousHall?.Dispose();
            return;
        }
        var transition = fromBack || !effects ? PPTXTransition.Cut : slide.Transition;

        if (previousHall != null && !transition.IsInstant)
        {
            // Слайд став «тим, що в залі», а малюнок — ще колишній: до першого кадру переходу.
            var keep = ToImage(previousHall.Copy());
            if (keep != null)
            {
                _state.AnnounceStill(mark, title, keep);
                _lastSerial = _state.StillSerial;
            }
            // Для morph беремо ще й сам попередній слайд цього ж файла.
            PPTXMorphPlan? morph = null;
            (PPTXDocument.Slide Slide, PPTXPlaybackState? State)? morphFrom = null;
            if (transition.Kind == PPTXTransition.TransitionKind.Morph && previousSlide is { } before
                && ReferenceEquals(before.Document, document) && before.Index >= 0 && before.Index < document.Slides.Count)
            {
                var old = document.Slides[before.Index];
                morph = PreparedMorph(document, before.Index, previousCompleted, slideIndex);
                morphFrom = (old, old.Timeline.State(old, previousCompleted));
            }
            var size = _size;
            var effective = transition;
            if (transition.Kind == PPTXTransition.TransitionKind.Morph && morphFrom == null)
                effective = transition with { Kind = PPTXTransition.TransitionKind.Fade };
            var nextState = slide.Timeline.State(slide, 0);
            var oldBitmap = previousHall;
            var newBitmap = target;
            var box = new PlanBox<PPTXMorphPlan>(morph);
            var job = new Job(JobKind.Transition, Math.Max(0.05, transition.Duration));
            job.Resources.Add(oldBitmap);
            job.Resources.Add(newBitmap);
            job.Resources.Add(box);
            Start(job,
                (_, progress, _) =>
                {
                    if (morphFrom is { } from)
                    {
                        // Готовий план, якщо слайд постояв; ні — складеться на першому кадрі (час переходу почнеться
                        // після нього, тож перетікання не перескочить).
                        var plan = box.Get(() => new PPTXMorphPlan(from.Slide, slide, document, size, from.State, nextState));
                        return plan?.Frame(progress);
                    }
                    return PPTXTransitionRenderer.Frame(oldBitmap, newBitmap, effective, PPTXTransitionRenderer.Eased(progress), size);
                },
                () => AfterTransition(newBitmap.Copy()));
            // Понад Mac (там — лише коли слайд став): наступне готується вже під час переходу. Слайд із часом 0 с
            // (`advTm="0"`, як у «3D animation example») міняється одразу після переходу, і без цього наступний кадр
            // і morph малювалися б щоразу заново, поки зал чекає; кадри складає процесор, і запасне ядро в нього є.
            PrepareAhead();
        }
        else
        {
            previousHall?.Dispose();
            // Без власного переходу в слайда зал міняє сторінку так, як налаштовано в програмі.
            var image = ToImage(target);
            if (image == null) return;
            _state.ShowStill(mark, image, title, asFrame: true);
            _lastSerial = _state.StillSerial;
            AfterTransition(null);
        }
    }

    void AfterTransition(SKBitmap? target)
    {
        if (target != null)
        {
            var image = ToImage(target);
            if (image != null) Deliver(image, true);
        }
        if (Slide is not { } slide) return;
        if (_completed == 0 && slide.Timeline.Steps.Count > 0 && slide.Timeline.Steps[0].Automatic) RunStep(0);
        else SettleIdle();
    }

    // ── Клацання ───────────────────────────────────────────────────────────

    /// «Далі»: з'їсти крок анімації. `false` — кроків не лишилось, час на наступний слайд.
    public bool Advance()
    {
        if (_document == null || !(IsHoldingHall || _job != null)) return false;
        // Стеження за роликом — не анімація: клацання його не з'їдає.
        if (_job is { IsWatch: false } running)
        {
            SkipJob(running);
            return true;
        }
        if (!EffectsEnabled || Slide is not { } slide || _completed >= slide.Timeline.Steps.Count) return false;
        RunStep(_completed);
        return true;
    }

    /// «Назад»: зняти останній крок анімації. `false` — кроків немає, треба на попередній слайд.
    public bool Retreat()
    {
        if (_document == null || !(IsHoldingHall || _job != null)) return false;
        if (_job is { IsWatch: false })
        {
            CancelJob();
            _epoch++;
            DeliverExact();
            return true;
        }
        if (!EffectsEnabled || _completed <= 0) return false;
        _completed--;
        _epoch++;
        DeliverExact();
        SettleIdle();
        return true;
    }

    /// Усе зупинити: зал очищено чи там інше.
    public void Stop()
    {
        CancelJob();
        _epoch++;
        lock (_embeddedLock)
        {
            foreach (var item in _embedded.Values) item.Dispose();
            _embedded.Clear();
        }
        _watchdog?.Dispose();
        _watchdog = null;
        ClearAutoAdvance();
        _document = null;
        _completed = 0;
        _lastSerial = -1;
        _lastSlide = null;
        DropPrepared();
    }

    /// Перемикач «Вручну» чи «Ефекти» змінили, поки слайд у залі: таймер ставимо чи знімаємо одразу.
    public void SettingsChanged()
    {
        if (_document == null || !IsHoldingHall) return;
        ScheduleAutoAdvance();
        PrepareAhead();
    }

    // ── Кроки анімації ─────────────────────────────────────────────────────

    void RunStep(int index)
    {
        if (Slide is not { } slide || _document is not { } document || index < 0 || index >= slide.Timeline.Steps.Count)
        {
            SettleIdle();
            return;
        }
        ClearAutoAdvance();
        var step = slide.Timeline.Steps[index];
        var job = new Job(JobKind.Step, Math.Max(0.01, step.Duration)) { StepIndex = index };
        for (var offset = 0; offset < step.Behaviors.Count; offset++)
        {
            var behavior = step.Behaviors[offset];
            if (behavior.Action is PPTXTimeline.Action.Media media)
                job.PendingCommands.Add((behavior.Begin, behavior.Target.ShapeID, media.Command));
        }
        var size = _size;
        // Шари й картинки фігур кроку — готові, якщо слайд постояв; ні — складуться на першому кадрі (час кроку
        // почнеться після нього, тож анімація не перескочить).
        var box = new PlanBox<PPTXStepPlan>(PreparedStep(document, _slideIndex, index));
        job.Resources.Add(box);
        Start(job,
            (time, _, overlays) =>
            {
                var plan = box.Get(() => PPTXStepPlan.Make(slide, document, size, index));
                var state = slide.Timeline.State(slide, index, (index, time));
                if (plan != null) return plan.Frame(state, overlays);
                return PPTXRenderer.Image(slide, document, size, state, overlays);
            },
            () =>
            {
                _completed = index + 1;
                _epoch++;
                // Останній кадр анімації вже в залі; точний (як мініатюра) домальовується у фоні.
                DeliverExact();
                SettleIdle();
            });
    }

    /// Після всіх дій: чекаємо клацання, але стежимо за відео й таймером автопереходу; поки стоїмо — готуємо
    /// наступний крок і наступний слайд.
    void SettleIdle()
    {
        ScheduleAutoAdvance();
        if (HasPlayingVideo && Slide is { } slide && _document is { } document)
        {
            var size = _size;
            var state = slide.Timeline.State(slide, _completed);
            Start(new Job(JobKind.Watch, double.PositiveInfinity),
                (_, _, overlays) => PPTXRenderer.Image(slide, document, size, state, overlays),
                () => { });
        }
        else
        {
            StartWatchdogIfNeeded();
        }
        PrepareAhead();
    }

    bool HasPlayingVideo { get { lock (_embeddedLock) return _embedded.Values.Any(item => item.IsPlaying && item.HasVideo); } }

    // ── Автоперехід ────────────────────────────────────────────────────────

    Timer? _advanceTimer;
    int _advanceToken;

    void CancelAutoAdvance()
    {
        _advanceToken++;
        _advanceTimer?.Dispose();
        _advanceTimer = null;
    }

    /// Таймер знято (крок анімації, стоп): підпис під слайдом більше не відлічує.
    void ClearAutoAdvance()
    {
        CancelAutoAdvance();
        if (AutoAdvanceDeadline == null) return;
        AutoAdvanceDeadline = null;
        OnAutoAdvanceChange?.Invoke();
    }

    void ScheduleAutoAdvance()
    {
        CancelAutoAdvance();
        AutoAdvanceDeadline = null;
        try
        {
            if (_document is not { } document || !UsesTimings(document) || Slide?.Transition.AdvanceAfter is not { } seconds) return;
            var delay = Math.Max(0.05, seconds);
            AutoAdvanceDeadline = DateTime.UtcNow.AddSeconds(delay);
            var token = _advanceToken;
            _advanceTimer = new Timer(_ => Dispatcher.UIThread.Post(() =>
            {
                if (token != _advanceToken) return;
                AutoAdvanceDeadline = null;
                OnAutoAdvanceChange?.Invoke();
                if (!IsHoldingHall) return;
                // Клацання, а не просто наступний слайд: крок анімації, що лишився, теж іде.
                OnAdvanceRequest?.Invoke();
            }), null, (int)Math.Round(delay * 1000), Timeout.Infinite);
        }
        finally
        {
            OnAutoAdvanceChange?.Invoke();
        }
    }

    // ── Наперед ────────────────────────────────────────────────────────────

    /// План, який фоновий потік складає на першому кадрі, якщо готового не було. Звільняється разом із роботою.
    sealed class PlanBox<T> : IDisposable where T : class, IDisposable
    {
        T? _plan;
        bool _tried;
        public PlanBox(T? plan) { _plan = plan; _tried = plan != null; }
        public T? Get(Func<T?> make)
        {
            lock (this)
            {
                if (!_tried)
                {
                    _tried = true;
                    try { _plan = make(); }
                    catch (Exception error) { Journal.Say($"презентація: план кадрів не склався — {error.Message}"); }
                }
                return _plan;
            }
        }
        public void Dispose() { lock (this) { _plan?.Dispose(); _plan = null; } }
    }

    /// Готове заздалегідь: план наступного кроку, кадр наступного слайда, morph до нього. Ключ — що саме готували.
    (PPTXDocument Document, string Key, PPTXStepPlan Plan)? _readyStep;
    (PPTXDocument Document, string Key, SKBitmap Image)? _readyImage;
    (PPTXDocument Document, string Key, PPTXMorphPlan Plan)? _readyMorph;
    readonly HashSet<string> _preparing = new();
    /// Підготовка йде по одній, у фоні (як черга `presentation-ahead` на Mac): кадрам залу вистачає процесора.
    Task _aheadChain = Task.CompletedTask;

    string Key(PPTXDocument document, params object[] parts) =>
        RuntimeHelpers.GetHashCode(document) + "|" + string.Join("|", parts) + $"|{(int)_size.Width}x{(int)_size.Height}";

    PPTXStepPlan? PreparedStep(PPTXDocument document, int index, int step)
    {
        if (_readyStep is not { } ready || !ReferenceEquals(ready.Document, document) || ready.Key != Key(document, "step", index, step)) return null;
        _readyStep = null;
        return ready.Plan;
    }

    /// Кадр наступного слайда, готовий заздалегідь, — копією (готовий лишається на «назад» і повтор).
    SKBitmap? PreparedImage(PPTXDocument document, int index, int completed)
    {
        if (_readyImage is not { } ready || !ReferenceEquals(ready.Document, document) || ready.Key != Key(document, "image", index, completed)) return null;
        return ready.Image.Copy();
    }

    PPTXMorphPlan? PreparedMorph(PPTXDocument document, int from, int completed, int to)
    {
        if (_readyMorph is not { } ready || !ReferenceEquals(ready.Document, document) || ready.Key != Key(document, "morph", from, completed, to)) return null;
        _readyMorph = null;
        return ready.Plan;
    }

    /// Забути готове (файл закрито, зал чужий): фоновий потік його не малює — звільняємо одразу.
    void DropPrepared()
    {
        _readyStep?.Plan.Dispose();
        _readyStep = null;
        _readyImage?.Image.Dispose();
        _readyImage = null;
        _readyMorph?.Plan.Dispose();
        _readyMorph = null;
    }

    /// Фонова підготовка: `make` — у черзі по одному, `done` — у головному потоці.
    void Ahead<T>(string key, Func<T?> make, Action<T> done) where T : class, IDisposable
    {
        _preparing.Add(key);
        _aheadChain = _aheadChain.ContinueWith(_ =>
        {
            T? made = null;
            try { made = make(); }
            catch (Exception error) { Journal.Say($"презентація: наперед не склалося — {error.Message}"); }
            Dispatcher.UIThread.Post(() =>
            {
                _preparing.Remove(key);
                if (made != null) done(made);
            });
        }, TaskScheduler.Default);
    }

    /// Поки слайд стоїть: наступний крок (шари й картинки фігур), кадр наступного слайда і, якщо до нього morph, —
    /// перетікання. Клацання тоді не чекає на малювання.
    void PrepareAhead()
    {
        if (_document is not { } document || Slide is not { } slide) return;
        var size = _size;
        var index = _slideIndex;
        var done = _completed;
        var effects = EffectsEnabled;
        if (effects && done < slide.Timeline.Steps.Count)
        {
            var wanted = Key(document, "step", index, done);
            if (_readyStep?.Key != wanted && !_preparing.Contains(wanted))
                Ahead(wanted, () => PPTXStepPlan.Make(slide, document, size, done), plan =>
                {
                    _readyStep?.Plan.Dispose();
                    _readyStep = (document, wanted, plan);
                });
            return;
        }
        // Кроків не лишилось: наступне клацання веде на наступний слайд цього файла.
        if (document.NextShown(index, Loops(document)) is not { } next) return;
        var nextSlide = document.Slides[next];
        var nextCompleted = effects ? 0 : nextSlide.Timeline.Steps.Count;
        var imageKey = Key(document, "image", next, nextCompleted);
        if (_readyImage?.Key != imageKey && !_preparing.Contains(imageKey))
            Ahead(imageKey, () => PPTXRenderer.Image(nextSlide, document, size, nextSlide.Timeline.State(nextSlide, nextCompleted)), image =>
            {
                _readyImage?.Image.Dispose();
                _readyImage = (document, imageKey, image);
            });
        if (effects && nextSlide.Transition.Kind == PPTXTransition.TransitionKind.Morph)
        {
            var morphKey = Key(document, "morph", index, done, next);
            if (_readyMorph?.Key != morphKey && !_preparing.Contains(morphKey))
                Ahead(morphKey, () => new PPTXMorphPlan(slide, nextSlide, document, size, slide.Timeline.State(slide, done),
                                                        nextSlide.Timeline.State(nextSlide, 0)), plan =>
                {
                    _readyMorph?.Plan.Dispose();
                    _readyMorph = (document, morphKey, plan);
                });
        }
    }

    // ── Рушій кадрів ───────────────────────────────────────────────────────

    enum JobKind { Transition, Step, Watch }

    sealed class Job
    {
        public readonly JobKind Kind;
        public readonly double Duration;
        public long Started = Stopwatch.GetTimestamp();
        /// Перший кадр уже в залі — з нього й іде час ефекту (план міг складатися на першому кадрі).
        public bool Primed;
        public int StepIndex;
        public readonly List<(double Begin, int ShapeID, string Command)> PendingCommands = new();
        /// Малюнки й плани, що потрібні фоновому потоку, поки йде робота; звільняються із запізненням.
        public readonly List<IDisposable> Resources = new();
        public Job(JobKind kind, double duration) { Kind = kind; Duration = duration; }
        public bool IsWatch => Kind == JobKind.Watch;
    }

    delegate SKBitmap? FrameRender(double time, double progress, IReadOnlyDictionary<int, SKBitmap> overlays);

    Job? _job;
    FrameRender? _jobRender;
    Action? _jobFinish;
    Timer? _ticker;
    int _generation;
    /// Скільки кадрів малюється зараз. Два — щоб наступний кадр уже малювався, поки попередній іде в зал:
    /// по одному виходило ~20 кадрів на секунду замість тридцяти.
    int _inFlight;
    /// Номер кадру за часом: кадр, що домалювався пізніше за новіший, у зал не йде (два в роботі).
    long _frameNumber, _deliveredNumber;
    int _tickQueued;
    Timer? _watchdog;

    void Start(Job next, FrameRender render, Action finish)
    {
        CancelJob();
        _job = next;
        _jobRender = render;
        _jobFinish = finish;
        _generation++;
        _ticker = new Timer(_ =>
        {
            // Один такт у черзі за раз: головний потік зайнятий — зайві такти не накопичуються.
            if (Interlocked.Exchange(ref _tickQueued, 1) == 1) return;
            Dispatcher.UIThread.Post(() => { Interlocked.Exchange(ref _tickQueued, 0); Tick(); }, DispatcherPriority.Render);
        }, null, 0, 1000 / FramesPerSecond);
    }

    void CancelJob()
    {
        _ticker?.Dispose();
        _ticker = null;
        if (_job is { } old && old.Resources.Count > 0)
        {
            // Фоновий потік міг узяти малюнки перед скасуванням — звільняємо їх не одразу.
            var resources = old.Resources.ToList();
            Task.Delay(3000).ContinueWith(_ => { foreach (var resource in resources) { try { resource.Dispose(); } catch { } } });
        }
        _job = null;
        _jobRender = null;
        _jobFinish = null;
        _generation++;
        _inFlight = 0;
    }

    /// Такт: головний потік. Малювання — у фоні, до двох кадрів разом (на першому кадрі — один).
    void Tick()
    {
        if (_job is not { } current || _jobRender is not { } render) return;
        // Зал став чужим — гасимо все.
        if (!IsHoldingHall) { Stop(); return; }
        // Поки не прийшов перший кадр (план міг складатися на ньому) — по одному; далі — два в роботі.
        if (_inFlight >= (current.Primed ? 2 : 1)) return;
        var time = current.Primed ? Stopwatch.GetElapsedTime(current.Started).TotalSeconds : 0;
        var progress = double.IsFinite(current.Duration) ? Math.Min(1, time / current.Duration) : 0;

        // Команди звуку й відео, чий час настав.
        if (current.PendingCommands.Count > 0)
        {
            var left = new List<(double Begin, int ShapeID, string Command)>();
            foreach (var command in current.PendingCommands)
            {
                if (command.Begin <= time) Run(command.Command, command.ShapeID);
                else left.Add(command);
            }
            current.PendingCommands.Clear();
            current.PendingCommands.AddRange(left);
        }

        var overlays = new Dictionary<int, SKBitmap>();
        lock (_embeddedLock)
        {
            foreach (var ((_, slideIndex, shapeID), item) in _embedded)
            {
                if (!item.HasVideo || slideIndex != _slideIndex) continue;
                if (item.CurrentFrame() is { } frame) overlays[shapeID] = frame;
            }
        }
        _inFlight++;
        var id = _generation;
        var number = ++_frameNumber;
        var finishing = progress >= 1;
        if (finishing)
        {
            _ticker?.Dispose();
            _ticker = null;
        }
        Task.Run(() =>
        {
            SKBitmap? image = null;
            try { image = render(time, progress, overlays); }
            catch (Exception error) { Journal.Say($"презентація: кадр не намалювався — {error.Message}"); }
            finally { foreach (var frame in overlays.Values) frame.Dispose(); }
            Dispatcher.UIThread.Post(() =>
            {
                if (_generation != id) { image?.Dispose(); return; }
                _inFlight--;
                if (image != null)
                {
                    if (number < _deliveredNumber) image.Dispose();
                    else if (ToImage(image) is { } frame)
                    {
                        _deliveredNumber = number;
                        Deliver(frame, false);
                    }
                }
                if (_job is { Primed: false } running)
                {
                    running.Primed = true;
                    running.Started = Stopwatch.GetTimestamp();
                }
                if (finishing)
                {
                    var done = _jobFinish;
                    CancelJob();
                    done?.Invoke();
                }
                else if (current.IsWatch && !HasPlayingVideo)
                {
                    CancelJob();
                    SettleIdle();
                }
            });
        });
    }

    void SkipJob(Job running)
    {
        // Клацання під час анімації доводить її до кінця одразу.
        var done = _jobFinish;
        CancelJob();
        if (running.Kind is JobKind.Transition or JobKind.Step) done?.Invoke();
    }

    void Deliver(SKImage image, bool settled)
    {
        _state.PushStillFrame(image, settled);
        _lastSerial = _state.StillSerial;
    }

    /// SKBitmap → SKImage без копії: растр стає незмінним, і образ тримає його пам'ять сам.
    static SKImage? ToImage(SKBitmap bitmap)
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

    // ── Статичний кадр ─────────────────────────────────────────────────────

    SKBitmap? RenderStatic(int count, IReadOnlyDictionary<int, SKBitmap>? overlays = null)
    {
        if (_document is not { } document || Slide is not { } slide) return null;
        var state = slide.Timeline.State(slide, count);
        return PPTXRenderer.Image(slide, document, _size, state, overlays);
    }

    /// Точний кадр поточного стану (як мініатюра) — малюється у фоні й іде в зал, якщо за цей час нічого не
    /// змінилося. Головний потік не чекає.
    void DeliverExact()
    {
        if (_document is not { } document || Slide is not { } slide) return;
        var overlays = new Dictionary<int, SKBitmap>();
        lock (_embeddedLock)
        {
            foreach (var ((_, slideIndex, shapeID), item) in _embedded)
                if (item.HasVideo && slideIndex == _slideIndex && item.CurrentFrame() is { } frame) overlays[shapeID] = frame;
        }
        var size = _size;
        var count = _completed;
        var mark = _epoch;
        Task.Run(() =>
        {
            SKBitmap? image = null;
            try { image = PPTXRenderer.Image(slide, document, size, slide.Timeline.State(slide, count), overlays); }
            catch (Exception error) { Journal.Say($"презентація: точний кадр не намалювався — {error.Message}"); }
            finally { foreach (var frame in overlays.Values) frame.Dispose(); }
            Dispatcher.UIThread.Post(() =>
            {
                if (image == null) return;
                if (_epoch != mark || _job is { IsWatch: false } || !IsHoldingHall) { image.Dispose(); return; }
                if (ToImage(image) is { } frame) Deliver(frame, true);
            });
        });
    }

    // ── Звук і відео ───────────────────────────────────────────────────────

    readonly object _embeddedLock = new();
    readonly Dictionary<(PPTXDocument Document, int Slide, int Shape), EmbeddedMedia> _embedded = new();

    /// Команда `p:cmd` для вставленого звуку чи ролика: `playFrom(0.0)`, `play`, `pause`, `togglePause`, `stop`, `stopAll`.
    void Run(string raw, int shapeID)
    {
        if (_document is not { } document || Slide is not { } slide) return;
        var command = raw.Trim();
        var open = command.IndexOf('(');
        var name = open >= 0 ? command[..open] : command;
        var offset = 0.0;
        if (open >= 0 && command.IndexOf(')') is var close and > 0 && close > open)
            offset = SwiftText.ParseDouble(command[(open + 1)..close]) ?? 0;
        if (name == "stopAll")
        {
            lock (_embeddedLock) foreach (var item in _embedded.Values) item.Stop();
            return;
        }
        var key = (document, _slideIndex, shapeID);
        Journal.Say($"презентація: слайд {_slideIndex + 1}, команда «{command}» для фігури {shapeID}");
        EmbeddedMedia? existing;
        lock (_embeddedLock) _embedded.TryGetValue(key, out existing);
        if (existing != null)
        {
            Apply(name, offset, existing);
            return;
        }
        // Не прикраса зі зразка: номери фігур зразка з номерами слайда не пов'язані й можуть збігатися.
        var shape = slide.Shapes.FirstOrDefault(s => s.Id == shapeID && !s.IsDecoration);
        if (shape?.Media is not { Part: { } part } info || document.MediaData(part) is not { } data)
        {
            Journal.Say($"презентація: у фігури {shapeID} немає даних звуку чи ролика — грати нічого");
            return;
        }
        var media = _state.Media;
        var gain = media.IsMuted ? 0 : MediaPlayerModel.Gain(media.Volume);
        var created = EmbeddedMedia.Create(data, part, info, slide.Timeline.Media.FirstOrDefault(m => m.ShapeID == shapeID),
                                           media.AudioDeviceId, gain);
        if (created == null)
        {
            Journal.Say($"презентація: звук чи ролик слайда не заграв — {EmbeddedMedia.Unavailable ?? "файл не записався"}");
            return;
        }
        lock (_embeddedLock) _embedded[key] = created;
        Apply(name, offset, created);
    }

    static void Apply(string name, double offset, EmbeddedMedia item)
    {
        switch (name)
        {
            case "playFrom": item.PlayFrom(offset); break;
            case "play" or "resume": item.Resume(); break;
            case "pause": item.Pause(); break;
            case "togglePause": item.TogglePause(); break;
            case "stop": item.Stop(); break;
        }
    }

    /// Новий слайд: звук із `numSld > 1` грає далі, решта замовкає.
    void RetireMediaForNewSlide()
    {
        lock (_embeddedLock)
        {
            foreach (var (key, item) in _embedded.ToList())
            {
                item.SlidesLeft--;
                if (item.SlidesLeft <= 0 || item.HasVideo)
                {
                    item.Dispose();
                    _embedded.Remove(key);
                }
            }
        }
    }

    void StartWatchdogIfNeeded()
    {
        bool any;
        lock (_embeddedLock) any = _embedded.Count > 0;
        if (_watchdog != null || !any) return;
        _watchdog = new Timer(_ => Dispatcher.UIThread.Post(() =>
        {
            if (!IsHoldingHall) Stop();
        }), null, 500, 500);
    }
}
