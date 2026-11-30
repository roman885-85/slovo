// =============================================================================
//  CoreCheck.PresentationModel3D.cs — тривимірна модель PowerPoint
//  (`--core-check <тека> --section presentation-model3d`, файл — SLOVO_MODEL3D_PPTX)
// =============================================================================
//  Аналог перевірки на Mac: слайди 2–5 приклада «3D animation example» (Microsoft). Картинки PowerPoint, що лежать
//  у самому файлі (ppt/media/image4…7.png), — еталон. Рахуємо силует (IoU) і середню різницю кольору там, де
//  силуети збігаються. На Mac: IoU 0,998–0,999, колір близько 0,09–0,16 (калібровка освітлення).
// =============================================================================

using SkiaSharp;

namespace Slovo.Core;

public static partial class CoreCheck
{
    private static void PresentationModel3D()
    {
        P("# presentation-model3d");
        try
        {
            if (Environment.GetEnvironmentVariable("SLOVO_MODEL3D_PPTX") is not { Length: > 0 } file)
            {
                P("presentation-model3d skipped: no SLOVO_MODEL3D_PPTX");
                return;
            }
            var document = new PPTXDocument(file);
            var passed = 0;
            var total = 0;
            for (var index = 1; index < document.Slides.Count; index++)
            {
                var shape = document.Slides[index].Shapes.FirstOrDefault(candidate => candidate.Model != null);
                if (shape?.Model is not { } model) continue;
                total++;
                var asset = document.Model3DAssetOf(model.Part);
                if (asset == null || shape.Fill is not PPTXDocument.Fill.Picture reference
                    || document.Image(reference.Part) is not { } reference3D)
                {
                    P($"FAIL слайд {index + 1}: немає GLB або знімка PowerPoint");
                    continue;
                }
                var frame = new SizeD(shape.Frame.Width * document.CanvasSize.Width, shape.Frame.Height * document.CanvasSize.Height);
                using var rendered = PPTXModel3DRenderer.Image(model, asset, reference3D.Width, reference3D.Height, frame);
                if (rendered == null)
                {
                    P($"FAIL слайд {index + 1}: модель не намальована");
                    continue;
                }

                var intersection = 0;
                var union = 0;
                double colourError = 0;
                var overlap = 0;
                for (var y = 0; y < reference3D.Height; y++)
                {
                    for (var x = 0; x < reference3D.Width; x++)
                    {
                        var ours = rendered.GetPixel(x, y);
                        var theirs = reference3D.GetPixel(x, y);
                        var a = ours.Alpha > 127;
                        var b = theirs.Alpha > 127;
                        if (a && b)
                        {
                            intersection++;
                            colourError += (Math.Abs(ours.Red - theirs.Red) + Math.Abs(ours.Green - theirs.Green)
                                            + Math.Abs(ours.Blue - theirs.Blue)) / (3.0 * 255);
                            overlap++;
                        }
                        if (a || b) union++;
                    }
                }
                var iou = union == 0 ? 0 : (double)intersection / union;
                var error = overlap == 0 ? 1 : colourError / overlap;
                var good = iou >= 0.99 && error <= 0.2;
                if (good) passed++;
                P($"{(good ? "ok  " : "FAIL")} слайд {index + 1}: IoU {D(iou)}, різниця кольору {D(error)}");
            }
            P($"presentation-model3d: {passed} з {total} слайдів ок, помилок {total - passed}");
        }
        catch (Exception error)
        {
            P($"FAIL presentation-model3d: {error.GetType().Name}: {error.Message}");
        }
    }
}
