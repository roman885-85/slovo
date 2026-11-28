// =============================================================================
//  EmbeddedMedia.cs — звук чи ролик, вставлений у слайд презентації
//  (клас EmbeddedMedia у Native/Show/PresentationPlayer.swift)
// =============================================================================
//  На Mac — свій AVPlayer і AVPlayerItemVideoOutput, тут — свій LibVLC-програвач
//  програми (`MediaEngine`) з власним сховищем кадрів: звук і ролик слайда не
//  чіпають плеєр вкладки «Медіа». Дані беремо з архіву презентації й кладемо в
//  тимчасову теку під ім'ям із розміром і відбитком початку — одне й те саме
//  «media1.mp3» у різних презентаціях бути може.
//  Звідки гучність: `vol` вузла × гучність плеєра програми; пристрій виводу — той
//  самий, що в плеєра («Параметри» → «Медіа»).
// =============================================================================

using SkiaSharp;
using Slovo.Core;

namespace Slovo.App;

/// Звук чи ролик зі слайда: свій LibVLC, кадри для відео — у власному `VideoFrames`.
public sealed class EmbeddedMedia : IDisposable
{
    readonly MediaEngine _engine;
    readonly VideoFrames _frames = new();
    readonly PPTXDocument.Media _info;
    readonly PPTXTimeline.MediaNode? _node;
    readonly double _masterGain;
    readonly string _file;
    bool _playing, _opened, _disposed;
    Timer? _ramp;
    SKBitmap? _lastFrame;

    /// Скільки слайдів ще грати (`numSld`): новий слайд зменшує, на нулі — стоп.
    public int SlidesLeft;
    public bool HasVideo { get; }
    /// Чи йде звук/кадри: від «грати» до паузи, зупинки чи кінця файла.
    public bool IsPlaying => _playing && !_disposed;
    public string TempFile => _file;
    /// Чому не вийшло (немає LibVLC, файл не записався).
    public static string? Unavailable => MediaEngine.Unavailable;

    EmbeddedMedia(string file, PPTXDocument.Media info, PPTXTimeline.MediaNode? node, string? deviceId, double masterGain)
    {
        _file = file;
        _info = info;
        _node = node;
        _masterGain = masterGain;
        HasVideo = info.Kind == PPTXDocument.Media.MediaKind.Video;
        SlidesLeft = Math.Max(1, node?.Slides ?? 1);
        _engine = new MediaEngine(_frames);
        // Системний вихід — так, як лишає плеєр програми: свій вибраний пристрій задаємо, інакше не чіпаємо.
        if (deviceId != null) _engine.SetAudioDevice(deviceId);
        _engine.SetMute(node?.Muted ?? false);
        _engine.SetVolume(TargetGain);
        _engine.EndReached += OnEnd;
        _engine.TimeChanged += seconds => Position = seconds;
    }

    /// Де зараз програвач у файлі, секунди (самоперевірці: чи справді йде час).
    public double Position { get; private set; }

    float TargetGain => (float)Math.Clamp((_node?.Volume ?? 1) * _masterGain, 0, 1);

    /// Назва тимчасового файла: розмір і відбиток початку даних — до імені частини.
    public static string TempName(byte[] data, string part)
    {
        ulong fingerprint = 5381;
        foreach (var value in data.Take(65_536)) fingerprint = unchecked(fingerprint * 33 + value);
        return $"{data.Length}-{fingerprint % 1_000_000_007UL}-{Path.GetFileName(part)}";
    }

    /// Записати дані у тимчасову теку й підготувати програвач. `null` — немає LibVLC чи файл не записався.
    public static EmbeddedMedia? Create(byte[] data, string part, PPTXDocument.Media info, PPTXTimeline.MediaNode? node,
                                        string? deviceId, double masterGain)
    {
        if (MediaEngine.Unavailable != null) return null;
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "slovo-pptx-media");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, TempName(data, part));
            if (!System.IO.File.Exists(path) || new FileInfo(path).Length != data.Length) System.IO.File.WriteAllBytes(path, data);
            return new EmbeddedMedia(path, info, node, deviceId, masterGain);
        }
        catch (Exception error)
        {
            Journal.Say($"презентація: медіа слайда не записалось — {error.Message}");
            return null;
        }
    }

    void OnEnd()
    {
        if (_disposed) return;
        if (_node?.Loops == true) _engine.Restart();
        else _playing = false;
    }

    /// Грати з секунди `seconds` від початку (з урахуванням обрізки `p14:trim`).
    public void PlayFrom(double seconds)
    {
        if (_disposed) return;
        var start = Math.Max(0, _info.TrimStart + seconds);
        var options = new List<string> { $":start-time={start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}" };
        if (_info.TrimEnd is { } end && end > 0) options.Add($":stop-time={end.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}");
        _ramp?.Dispose();
        _ramp = null;
        // Плавне наростання звуку (`p14:fade in`).
        var fade = _info.FadeIn > 0.01;
        _engine.SetVolume(fade ? 0 : TargetGain);
        _engine.Open(_file, false, options: options);
        _opened = true;
        _playing = true;
        if (fade)
        {
            var began = System.Diagnostics.Stopwatch.GetTimestamp();
            var target = TargetGain;
            var duration = _info.FadeIn;
            _ramp = new Timer(_ =>
            {
                var k = Math.Min(1, System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalSeconds / duration);
                if (!_disposed) _engine.SetVolume(target * (float)k);
                if (k >= 1) { _ramp?.Dispose(); _ramp = null; }
            }, null, 50, 50);
        }
    }

    public void Resume()
    {
        if (_disposed) return;
        if (!_opened) { PlayFrom(0); return; }
        _engine.Play();
        _playing = true;
    }

    public void Pause()
    {
        if (_disposed || !_opened) return;
        _engine.Pause();
        _playing = false;
    }

    public void TogglePause()
    {
        if (_playing) Pause(); else Resume();
    }

    public void Stop()
    {
        if (_disposed) return;
        _playing = false;
        _ramp?.Dispose();
        _ramp = null;
        if (_opened) _engine.Close();
    }

    /// Поточний кадр ролика — власна копія (малює потік кадрів, а декодер пише далі). Немає кадра — останній.
    public SKBitmap? CurrentFrame()
    {
        if (!HasVideo || _disposed) return null;
        if (_frames.Latest is { } latest)
        {
            _lastFrame?.Dispose();
            _lastFrame = latest.Copy();
        }
        return _lastFrame?.Copy();
    }

    /// Колір центра останнього кадра декодера (самоперевірці: чи в кадрі справді картинка).
    public (int R, int G, int B)? CenterPixel()
    {
        if (_frames.Latest is not { Width: > 0 } latest) return null;
        var p = latest.GetPixel(latest.Width / 2, latest.Height / 2);
        return (p.Red, p.Green, p.Blue);
    }

    /// Скільки кадрів ролика вже прийшло (самоперевірці).
    public long FramesDecoded => _frames.Count;

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        var engine = _engine;
        // Зупинка LibVLC чекає на його потоки — не з головного.
        ThreadPool.QueueUserWorkItem(_ => { try { engine.Dispose(); } catch { } });
        _lastFrame?.Dispose();
        _lastFrame = null;
    }
}
