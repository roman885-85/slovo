// =============================================================================
//  EffectsCheck.cs — перевірка «Ефекти презентації» в залі (`--snapshot … --effects-check`)
// =============================================================================
//  Друга половина самоперевірки «презентація-ефекти» на Mac (`hallFrames`): пробна
//  презентація відкривається у справжньому показі, «Показати», клацання, і
//  дивимося, що саме бачить зал — не стан програвача, а піксель кадру залу
//  (`OutputDriver.HallFrame`). Звук і відео — через LibVLC програми; звук на час
//  перевірки приглушено (гучність плеєра 0), але програвач грає по-справжньому.
//  Перша половина (розбір, стан у часі, маски, кадри переходу) — у ядрі:
//  `--core-check <дані> --section presentation-effects`.
// =============================================================================

using SkiaSharp;
using Slovo.Core;

namespace Slovo.App;

public static class EffectsCheck
{
    public static string Run(string snapshotFolder)
    {
        // Пробні файли — у своїй теці: знімки поруч не чіпаємо.
        var folder = Path.Combine(snapshotFolder, "effects-work-" + Guid.NewGuid().ToString("N")[..8]);
        var state = AppState.Shared;
        var window = MainWindow.Shared;
        if (window == null) { window = new MainWindow(state) { Width = 1600, Height = 1000 }; window.Show(); }
        Snapshot.WaitForLibrary();
        var driver = window.Output;
        if (driver == null) return "Ефекти презентації: немає виводу";
        var lines = new List<string>();
        var ok = 0;
        var all = 0;
        void Add(string name, bool good, string detail)
        {
            all++;
            if (good) ok++;
            lines.Add($"{(good ? "ok  " : "FAIL")} {name} — {detail}");
        }
        void Wait(double seconds, Func<bool>? until = null)
        {
            var end = DateTime.Now.AddSeconds(seconds);
            do
            {
                Snapshot.Pump(2);
                Thread.Sleep(8);
                if (until != null && until()) break;
            } while (DateTime.Now < end);
            Snapshot.Pump(2);
        }

        var saved = (Effects: Defaults.Has(PresentationPlayer.EffectsKey) ? Defaults.Bool(PresentationPlayer.EffectsKey) : (bool?)null,
                     Auto: Defaults.Has(PresentationPlayer.AutoAdvanceKey) ? Defaults.Bool(PresentationPlayer.AutoAdvanceKey) : (bool?)null);
        var media = state.Media;
        var wasMuted = media.IsMuted;
        var mode = state.Mode;
        var presentation = ShowWorkspace.Presentation;
        try
        {
            Defaults.Set(PresentationPlayer.EffectsKey, true);
            Defaults.Set(PresentationPlayer.AutoAdvanceKey, false);
            media.IsMuted = true;
            var file = EffectsFixture.Build(folder);
            state.Mode = WorkMode.Presentation;
            Signals.Shared.Send(Signals.Kind.Mode);
            presentation.Model.Close();
            presentation.Open(new[] { file });
            Wait(1.0);
            var player = presentation.Player;
            if (player == null) return "Ефекти презентації: програвача немає";

            // Піксель кадру залу в частках кадру: те, що бачать люди.
            (int R, int G, int B)? Hall(double x, double y)
            {
                using var image = driver.HallFrame(640, 360);
                if (image == null) return null;
                using var bitmap = SKBitmap.FromImage(image);
                var p = bitmap.GetPixel((int)(bitmap.Width * x), (int)(bitmap.Height * y));
                return (p.Red, p.Green, p.Blue);
            }
            static bool Near((int R, int G, int B)? p, int r, int g, int b, int tolerance = 28) =>
                p is { } v && Math.Abs(v.R - r) <= tolerance && Math.Abs(v.G - g) <= tolerance && Math.Abs(v.B - b) <= tolerance;
            static string Rgb((int R, int G, int B)? p) => p is { } v ? $"{v.R},{v.G},{v.B}" : "кадру немає";

            // 1. Слайд 1 без власного переходу: одразу в залі, анімація чекає клацання.
            presentation.SelectPage(0);
            presentation.ShowCurrentPage();
            Wait(2.0, () => state.StillShown && SlideRenderQueue.Shared.IsIdle);
            Wait(0.3);
            var fadeBefore = Hall(0.5, 0.437);
            var flyBefore = Hall(0.5, 0.74);
            Add("Слайд 1 у залі до першого клацання", state.StillShown && state.IsLive && Near(fadeBefore, 0x20, 0x30, 0x50) && Near(flyBefore, 0x20, 0x30, 0x50),
                $"у залі кадр: {(state.StillShown ? "так" : "ні")}; піксель, де ще нема жовтого прямокутника: {Rgb(fadeBefore)} (чекали 32,48,80)");

            // 2. Клацання з'їдає крок анімації (слайд не міняється), кадри йдуть у зал. Проміжні кадри не пересобирають
            //    виводи (текст залу, веб, NDI, пульт — `LiveChanged`, веб-сторінки — `StillFrameSettled`): це робить
            //    лише кінцевий (на Mac — `onScreenChanged`).
            var startRevision = state.StillFrameRevision;
            var rebuilds = 0;
            void Rebuilt() => rebuilds++;
            state.LiveChanged += Rebuilt;
            state.StillFrameSettled += Rebuilt;
            presentation.Step(1);
            Wait(1.6);
            state.LiveChanged -= Rebuilt;
            state.StillFrameSettled -= Rebuilt;
            var frames = state.StillFrameRevision - startRevision;
            var fadeAfter = Hall(0.5, 0.437);
            Add("Клацання спершу з'їдає крок анімації: слайд лишається першим", presentation.Model.Index == 0 && player.CompletedSteps == 1,
                $"слайд {(presentation.Model.Index ?? -1) + 1}, виконано кроків {player.CompletedSteps}");
            Add("Крок анімації йде кадрами в зал", frames >= 5, $"за крок (0,5 с) у зал прийшло {frames} кадрів (чекали не менше п'яти)");
            Add("Проміжні кадри не пересобирають виводи", rebuilds <= 2 && frames >= 5,
                $"пересборок виводів за крок: {rebuilds} на {frames} кадрів (чекали не більше двох)");
            Add("Після кроку в залі з'явився об'єкт", Near(fadeAfter, 0xFF, 0xC0, 0x00), $"піксель на місці жовтого прямокутника: {Rgb(fadeAfter)} (чекали 255,192,0)");

            // 3. Другий крок — виліт зліва; клік під час анімації доводить її до кінця одразу.
            presentation.Step(1);
            Wait(0.12);
            presentation.Step(1);
            Wait(0.5);
            var flyAfter = Hall(0.5, 0.74);
            Add("Клік під час анімації доводить її до кінця", presentation.Model.Index == 0 && player.CompletedSteps == 2 && Near(flyAfter, 0x00, 0xB0, 0x50),
                $"слайд {(presentation.Model.Index ?? -1) + 1}, кроків {player.CompletedSteps}, піксель зеленого прямокутника {Rgb(flyAfter)} (чекали 0,176,80)");

            // 4. «Назад» знімає крок: жовтий/зелений об'єкти зникають по одному.
            presentation.Step(-1);
            Wait(0.5);
            var flyBack = Hall(0.5, 0.74);
            Add("«Назад» знімає останній крок анімації", presentation.Model.Index == 0 && player.CompletedSteps == 1 && Near(flyBack, 0x20, 0x30, 0x50),
                $"кроків {player.CompletedSteps}, піксель зеленого прямокутника {Rgb(flyBack)} (чекали фон 32,48,80)");

            // 5. Кроки вичерпано — наступне клацання веде на слайд 2 переходом (push 0,6 с). Машина буває завантажена
            //    (кадр 1080 — десятки мілісекунд): до трьох спроб, зараховується найкраща.
            var attempts = new List<int>();
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0)
                {
                    presentation.SelectPage(0);
                    presentation.ShowCurrentPage();
                    Wait(1.0);
                    presentation.Step(1);
                    Wait(0.9);
                    presentation.Step(1);
                    Wait(0.9);
                }
                else
                {
                    presentation.Step(1);
                    Wait(0.9);
                }
                var startFrames = state.StillFrameRevision;
                presentation.Step(1);
                Wait(1.3);
                attempts.Add(state.StillFrameRevision - startFrames);
                if (presentation.Model.Index != 1 || attempts[^1] >= 8) break;
            }
            var transitionFrames = attempts.Max();
            var corner = Hall(0.02, 0.02);
            var box = Hall(0.5, 0.33);
            Add("Перехід на слайд 2 іде кадрами в зал", presentation.Model.Index == 1 && transitionFrames >= 8,
                $"слайд {(presentation.Model.Index ?? -1) + 1}, кадрів переходу за спроби [{string.Join(", ", attempts)}] (чекали не менше восьми, перехід 0,6 с)");
            Add("Після переходу в залі новий слайд", Near(corner, 0x70, 0x20, 0x20) && Near(box, 0xFF, 0xFF, 0xFF),
                $"фон {Rgb(corner)} (чекали 112,32,32), білий прямокутник {Rgb(box)}");
            var stillMark = state.LiveStill;
            Add("Зал знає, що в ньому слайд 2 (знак сторінки)", stillMark != null && stillMark == presentation.Model.CurrentPageMark,
                $"знак у залі «{stillMark}»");

            // 6. Слайд 4: звук запускається сам, іде час у файлі, і замовкає, коли зал забирають.
            presentation.SelectPage(3);
            presentation.ShowCurrentPage();
            // Звук у файлі секунду й повторюється: стежимо за найбільшим місцем у файлі, яке програвач показав.
            var seenPosition = -1.0;
            var seenPlaying = 0;
            var audioUntil = DateTime.Now.AddSeconds(8);
            while (DateTime.Now < audioUntil && seenPosition < 0.2)
            {
                Snapshot.Pump(2);
                Thread.Sleep(20);
                seenPlaying = Math.Max(seenPlaying, presentation.PlayingMediaCount);
                foreach (var item in player.MediaState()) seenPosition = Math.Max(seenPosition, item.Position);
            }
            var playing = presentation.PlayingMediaCount;
            var position = seenPosition;
            var libvlc = MediaEngine.Unavailable;
            if (libvlc != null)
            {
                Add("Вставлений звук грає сам на слайді", false, $"плеєра LibVLC немає: {libvlc}");
                Add("«Сховати» зупиняє звук слайда", false, "без звуку нічого перевіряти");
            }
            else
            {
                Add("Вставлений звук грає сам на слайді", playing == 1 && position > 0.15,
                    $"звуків, що грають: {playing} (чекали 1), найдальше місце у файлі {position:0.00} с (чекали, що час іде)");
                presentation.HideCurrentPage();
                Wait(0.5);
                var silent = presentation.PlayingMediaCount;
                Add("«Сховати» зупиняє звук слайда", silent == 0 && !state.StillShown, $"звуків, що грають після «Сховати»: {silent}, зал порожній: {(state.StillShown ? "ні" : "так")}");
            }

            // 7. Слайд 5: ролик іде кадрами у рамку слайда — зал бачить різні кадри, зелений канал росте.
            presentation.SelectPage(4);
            presentation.ShowCurrentPage();
            var samples = new List<int>();
            var until = DateTime.Now.AddSeconds(6);
            var lastRevision = -1;
            (int R, int G, int B)? lastDecoder = null;
            while (DateTime.Now < until && samples.Count < 40)
            {
                Snapshot.Pump(2);
                Thread.Sleep(30);
                if (state.StillFrameRevision == lastRevision) continue;
                lastRevision = state.StillFrameRevision;
                if (Hall(0.5, 0.5) is { } p) samples.Add(p.G);
                lastDecoder = player.VideoCenter(7) ?? lastDecoder;
            }
            var distinct = samples.Distinct().Count();
            var video = player.MediaState().FirstOrDefault(m => m.Shape == 7);
            if (libvlc != null)
                Add("Ролик у слайді йде кадрами в зал", false, $"плеєра LibVLC немає: {libvlc}");
            else
                Add("Ролик у слайді йде кадрами в зал", samples.Count >= 10 && (samples.Max() > samples.Min() + 20),
                    $"кадрів залу {samples.Count}, різних відтінків зеленого у рамці {distinct}, діапазон {(samples.Count > 0 ? samples.Min() : 0)}…{(samples.Count > 0 ? samples.Max() : 0)}, "
                    + $"кадрів декодера {video.Frames}, місце у файлі {video.Position:0.00} с, центр кадра декодера {Rgb(lastDecoder)}");
            presentation.HideCurrentPage();
            Wait(0.4);
            Add("«Сховати» зупиняє й ролик", presentation.PlayingMediaCount == 0, $"що ще грає: {presentation.PlayingMediaCount}");

            // 8. Перемикач «Ефекти» вимкнено: слайд 1 — нерухома сторінка, клацання веде на наступний слайд.
            Defaults.Set(PresentationPlayer.EffectsKey, false);
            presentation.SelectPage(0);
            presentation.ShowCurrentPage();
            Wait(1.0, () => state.StillShown && SlideRenderQueue.Shared.IsIdle);
            var plainFade = Hall(0.5, 0.437);
            presentation.Step(1);
            Wait(0.5);
            Add("Без «Ефектів» слайд — нерухома сторінка, клацання веде далі",
                presentation.Model.Index == 1 && player.CompletedSteps == 0 && Near(plainFade, 0xFF, 0xC0, 0x00),
                $"слайд {(presentation.Model.Index ?? -1) + 1}; на нерухомій сторінці видно все одразу: піксель {Rgb(plainFade)} (чекали 255,192,0)");
            Defaults.Set(PresentationPlayer.EffectsKey, true);
            presentation.HideCurrentPage();
            Wait(0.3);

            // 9. Автоперехід: слайд 1 з переходом і advTm=0,3 с сам перегортається на слайд 2.
            var autoFile = EffectsFixture.BuildAutoAdvance(folder);
            presentation.Model.Close();
            presentation.Open(new[] { autoFile });
            Wait(0.8);
            Defaults.Set(PresentationPlayer.AutoAdvanceKey, true);
            presentation.SelectPage(0);
            presentation.ShowCurrentPage();
            Wait(3.0, () => presentation.Model.Index == 1);
            Add("Автоперехід листає слайд сам", presentation.Model.Index == 1, $"слайд {(presentation.Model.Index ?? -1) + 1} (чекали 2 за три секунди)");
            presentation.HideCurrentPage();
            // Слайд без переходу, кроків і медіа, лише з advTm=1 с: теж гортається сам при увімкненому «Автопереході».
            var plainFile = EffectsFixture.BuildAutoAdvance(folder, plain: true);
            presentation.Model.Close();
            presentation.Open(new[] { plainFile });
            Wait(0.8);
            var plainRef = ShowWorkspace.Presentation.Model.PresentationSlide(0);
            var plainSlide = plainRef is { } found ? found.Document.Slides[found.Slide] : null;
            presentation.SelectPage(0);
            presentation.ShowCurrentPage();
            Wait(0.5);
            var tooEarly = presentation.Model.Index;
            Wait(4.0, () => presentation.Model.Index == 1);
            Add("Автоперехід: слайд лише з advTm=1 с гортається сам", plainSlide != null && plainSlide.Transition.IsInstant && plainSlide.Timeline.Steps.Count == 0
                && PresentationPlayer.WantsPlayback(plainSlide, plainRef!.Value.Document) && tooEarly == 0 && presentation.Model.Index == 1,
                $"слайд без переходу й кроків: {(plainSlide != null && plainSlide.Transition.IsInstant ? "так" : "ні")}, через 0,5 с ще слайд {(tooEarly ?? -1) + 1}, далі слайд {(presentation.Model.Index ?? -1) + 1} (чекали 2)");
            // «Вручну» — такий слайд лишається, а програвач йому не потрібен.
            Defaults.Set(PresentationPlayer.AutoAdvanceKey, false);
            Add("«Вручну»: слайд лише з advTm програвача не просить", plainSlide != null && !PresentationPlayer.WantsPlayback(plainSlide, plainRef!.Value.Document), "WantsPlayback = false");
            presentation.HideCurrentPage();
            presentation.Model.Close();
            Wait(0.3);
            presentation.Open(new[] { file });
            Wait(0.5);
            presentation.SelectPage(1);
            presentation.ShowCurrentPage();
            Wait(0.5);
            presentation.Step(1);
            Wait(1.2);
            presentation.HideCurrentPage();

            // 10. Правила показу з файла (`правила.pptx`: чотири слайди по 0,4 с, другий схований, у властивостях
            //     показу — «по колу»): слайди йдуть самі, схований минається, після останнього — перший; «Вручну» це
            //     вимикає; при вимкнених ефектах час слайдів усе одно діє. Як `showRules` на Mac.
            var rulesFile = EffectsFixture.BuildRules(folder);
            presentation.Model.Close();
            presentation.Open(new[] { rulesFile });
            Wait(0.5);
            // Які слайди побували в залі (номери з одиниці), поки не набереться `enough` чи не мине `seconds`.
            List<int> Visited(double seconds, int enough)
            {
                var seen = new List<int>();
                void Look()
                {
                    if (state.StillShown && presentation.CurrentSlideNumber is { } number && (seen.Count == 0 || seen[^1] != number + 1)) seen.Add(number + 1);
                }
                // Перший погляд — одразу після «Показати», далі — на кожну зміну залу (`LiveChanged`), а не лише між
                // проходами циклу: на завантаженій машині головний потік буває зайнятий довше за 0,4 с, і слайд
                // устигає і прийти в зал, і піти далі, поки цикл не гляне.
                Look();
                void OnLive() => Look();
                state.LiveChanged += OnLive;
                try
                {
                    var end = DateTime.Now.AddSeconds(seconds);
                    while (DateTime.Now < end && seen.Count < enough)
                    {
                        Snapshot.Pump(2);
                        Thread.Sleep(10);
                        Look();
                    }
                }
                finally
                {
                    state.LiveChanged -= OnLive;
                }
                return seen;
            }
            Defaults.Set(PresentationPlayer.EffectsKey, true);
            Defaults.Set(PresentationPlayer.AutoAdvanceKey, true);
            presentation.SelectPage(0);
            presentation.ShowCurrentPage();
            var pending = presentation.AutoAdvancePending;
            var caption = presentation.CaptionText;
            // На Mac — 1,6 с; машина буває завантажена, тож чекаємо до трьох секунд, поки не набереться чотири слайди.
            var order = Visited(3.0, 4);
            var expected = new[] { 1, 3, 4, 1 };
            Add("Слайди йдуть самі за часом із файла, схований минається, по колу", pending && order.Take(4).SequenceEqual(expected),
                $"у залі побували [{string.Join(", ", order)}] (чекали початок [{string.Join(", ", expected)}]); таймер стояв: {(pending ? "так" : "ні")}");
            var countdownWord = Captions.T("дальше само через %s с", "").Trim().Split(' ').FirstOrDefault() ?? "—";
            Add("Підпис каже, що слайд зміниться сам", caption.Contains(countdownWord), $"«{caption}»");
            presentation.HideCurrentPage();
            Wait(0.2);

            // «Вручну»: час слайдів не діє.
            Defaults.Set(PresentationPlayer.AutoAdvanceKey, false);
            presentation.SelectPage(0);
            presentation.ShowCurrentPage();
            var manualOrder = Visited(1.0, 99);
            var manualPending = presentation.AutoAdvancePending;
            Add("«Вручну» — слайд стоїть, поки не клацнуть", manualOrder.SequenceEqual(new[] { 1 }) && !manualPending,
                $"у залі побували [{string.Join(", ", manualOrder)}] (чекали [1]); таймер: {(manualPending ? "стоїть" : "немає")}");
            // Клацання «далі» вручну теж минає схований слайд.
            presentation.Step(1);
            var afterClick = (presentation.CurrentSlideNumber ?? -1) + 1;
            Add("«Далі» минає схований слайд", afterClick == 3, $"після клацання на слайді {afterClick} (чекали 3)");
            presentation.HideCurrentPage();
            Wait(0.2);

            // Ефекти вимкнено, правила файла — ні: слайди все одно йдуть за часом.
            Defaults.Set(PresentationPlayer.EffectsKey, false);
            Defaults.Set(PresentationPlayer.AutoAdvanceKey, true);
            presentation.SelectPage(0);
            presentation.ShowCurrentPage();
            var plainOrder = Visited(2.0, 2);
            Add("Без ефектів час слайдів із файла теж діє", plainOrder.Take(2).SequenceEqual(new[] { 1, 3 }),
                $"у залі побували [{string.Join(", ", plainOrder)}] (чекали початок [1, 3])");
            presentation.HideCurrentPage();
            Defaults.Set(PresentationPlayer.EffectsKey, true);
            Defaults.Set(PresentationPlayer.AutoAdvanceKey, false);
            presentation.Model.Close();
            Wait(0.2);

            // Справжній файл (SLOVO_EFFECTS_PPTX): пройти показ з автопереходом і дивитися, що відбувається — слайди, час,
            // кадри, звук. Це не пункти ок/помилка, а протокол: що саме побачить зал.
            if (Environment.GetEnvironmentVariable("SLOVO_EFFECTS_PPTX") is { Length: > 0 } real)
            {
                try
                {
                    Defaults.Set(PresentationPlayer.EffectsKey, true);
                    Defaults.Set(PresentationPlayer.AutoAdvanceKey, true);
                    media.IsMuted = true;
                    presentation.Model.Close();
                    presentation.Open(new[] { real });
                    Wait(1.0);
                    var watch = double.TryParse(Environment.GetEnvironmentVariable("SLOVO_EFFECTS_SECONDS"), out var asked) ? asked : 25;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    presentation.SelectPage(0);
                    presentation.ShowCurrentPage();
                    var lastIndex = -1;
                    var protocolRevision = state.StillFrameRevision;
                    var maxPosition = -1.0;
                    var count = presentation.Model.Count;
                    lines.Add($"протокол справжнього файла {Path.GetFileName(real)}: слайдів {count}, автоперехід увімкнено, дивимось {watch:0} с");
                    while (clock.Elapsed.TotalSeconds < watch)
                    {
                        Snapshot.Pump(2);
                        Thread.Sleep(20);
                        var index = presentation.Model.Index ?? -1;
                        foreach (var item in presentation.Player?.MediaState() ?? new()) maxPosition = Math.Max(maxPosition, item.Position);
                        if (index != lastIndex)
                        {
                            var framesSince = state.StillFrameRevision - protocolRevision;
                            protocolRevision = state.StillFrameRevision;
                            lines.Add($"  {clock.Elapsed.TotalSeconds,5:0.0} с: слайд {index + 1}; кадрів до цього {framesSince}; звуків, що грають {presentation.PlayingMediaCount}, найдальше місце звуку {maxPosition:0.0} с");
                            lastIndex = index;
                            if (index >= count - 1 && count > 1) { Wait(2.0); break; }
                        }
                    }
                    lines.Add($"  підсумок: слайд {(presentation.Model.Index ?? -1) + 1} з {count}, усього кадрів у залі {state.StillFrameRevision}, звуків, що грають {presentation.PlayingMediaCount}");
                    presentation.HideCurrentPage();
                    Wait(0.5);
                    lines.Add($"  після «Сховати»: звуків, що грають {presentation.PlayingMediaCount}");
                }
                catch (Exception error)
                {
                    lines.Add("  протокол впав: " + error);
                }
            }
        }
        catch (Exception error)
        {
            Add("Перевірка ефектів не впала", false, error.ToString().Replace('\n', ' '));
        }
        finally
        {
            presentation.Player?.Stop();
            presentation.Model.Close();
            state.HideSlide();
            state.ClearStill();
            media.IsMuted = wasMuted;
            state.Mode = mode;
            if (saved.Effects is { } effects) Defaults.Set(PresentationPlayer.EffectsKey, effects); else Defaults.Remove(PresentationPlayer.EffectsKey);
            if (saved.Auto is { } auto) Defaults.Set(PresentationPlayer.AutoAdvanceKey, auto); else Defaults.Remove(PresentationPlayer.AutoAdvanceKey);
            try { Directory.Delete(folder, true); } catch { }
        }
        return $"Ефекти презентації в залі: {ok} з {all} пунктів ок, помилок {all - ok}\n    " + string.Join("\n    ", lines);
    }
}
