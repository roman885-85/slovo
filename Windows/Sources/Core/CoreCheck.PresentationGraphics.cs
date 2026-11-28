// =============================================================================
//  CoreCheck.PresentationGraphics.cs — таблиці, діаграми й SmartArt
//  (`--core-check <тека> --section presentation-graphics`)
// =============================================================================
//  Аналог `slovo-scan --pptx-graphics` і самоперевірки «презентація-графіка» на
//  Mac: ті самі 10 пунктів (PPTXGraphicsCheck). Пробний файл — той, що збирає
//  `Scripts/make-graphics-pptx.py`, вшитий нижче як base64 (перезібрати:
//  `python3 Scripts/make-graphics-pptx.py x.pptx && base64 -i x.pptx`); інший
//  файл — `SLOVO_GRAPHICS_PPTX=файл`. Кадри 8 слайдів (1920×1080) лягають PNG у
//  `$SLOVO_CHECK_OUT/pptx-graphics`, щоб звірити з Mac на око.
// =============================================================================

using SkiaSharp;

namespace Slovo.Core;

public static partial class CoreCheck
{
    private static void PresentationGraphics()
    {
        P("# presentation-graphics");
        var folder = Path.Combine(Path.GetTempPath(), "slovo-graphics-" + Guid.NewGuid().ToString("N"));
        try
        {
            string file;
            if (Environment.GetEnvironmentVariable("SLOVO_GRAPHICS_PPTX") is { Length: > 0 } custom)
            {
                file = custom;
            }
            else
            {
                Directory.CreateDirectory(folder);
                file = Path.Combine(folder, "графіка.pptx");
                File.WriteAllBytes(file, Convert.FromBase64String(GraphicsFixture));
            }
            var document = new PPTXDocument(file);
            var results = PPTXGraphicsCheck.Run(document);
            foreach (var result in results) P($"{(result.Ok ? "ok  " : "FAIL")} {result.Name} — {result.Detail}");
            P($"presentation-graphics: {results.Count(r => r.Ok)} з {results.Count} пунктів ок, помилок {results.Count(r => !r.Ok)}");

            if (Environment.GetEnvironmentVariable("SLOVO_CHECK_OUT") is { Length: > 0 } output)
            {
                var target = Path.Combine(output, "pptx-graphics");
                Directory.CreateDirectory(target);
                var size = new SizeD(1920, Math.Round(1920 * document.CanvasSize.Height / document.CanvasSize.Width));
                for (var index = 0; index < document.Slides.Count; index++)
                {
                    using var image = PPTXRenderer.Image(document.Slides[index], document, size);
                    if (image == null) continue;
                    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                    File.WriteAllBytes(Path.Combine(target, $"slide-{index + 1:D2}.png"), data.ToArray());
                }
                P($"кадри: {target}");
            }
        }
        catch (Exception error)
        {
            P($"FAIL presentation-graphics: {error.GetType().Name}: {error.Message}");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    /// `Scripts/make-graphics-pptx.py` (28.11.2026): 8 слайдів — 2 таблиці, 6 діаграм, 2 SmartArt, група.
    private const string GraphicsFixture =
        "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" +
        "CAB4AX1dBkfuZO4AAAC/AQAAIQAAAAAAAAAAAAAAgAGMDAAAcHB0L3NsaWRlTGF5b3V0cy9zbGlkZUxheW91dDEueG1sUEsBAhQDFAAAAAgAeAF9XUD7cFq0" +
        "AAAANgEAACwAAAAAAAAAAAAAAIABuQ0AAHBwdC9zbGlkZUxheW91dHMvX3JlbHMvc2xpZGVMYXlvdXQxLnhtbC5yZWxzUEsBAhQDFAAAAAgAeAF9Xbglklfb" +
        "AwAAhRIAABUAAAAAAAAAAAAAAIABtw4AAHBwdC9zbGlkZXMvc2xpZGUxLnhtbFBLAQIUAxQAAAAIAHgBfV32dsEftQAAADYBAAAgAAAAAAAAAAAAAACAAcUS" +
        "AABwcHQvc2xpZGVzL19yZWxzL3NsaWRlMS54bWwucmVsc1BLAQIUAxQAAAAIAHgBfV2HeTRWeAQAABstAAAVAAAAAAAAAAAAAACAAbgTAABwcHQvc2xpZGVz" +
        "L3NsaWRlMi54bWxQSwECFAMUAAAACAB4AX1d9nbBH7UAAAA2AQAAIAAAAAAAAAAAAAAAgAFjGAAAcHB0L3NsaWRlcy9fcmVscy9zbGlkZTIueG1sLnJlbHNQ" +
        "SwECFAMUAAAACAB4AX1dRLBjzicCAAAlBQAAFQAAAAAAAAAAAAAAgAFWGQAAcHB0L3NsaWRlcy9zbGlkZTMueG1sUEsBAhQDFAAAAAgAeAF9XVFdSpzKAAAA" +
        "vgEAACAAAAAAAAAAAAAAAIABsBsAAHBwdC9zbGlkZXMvX3JlbHMvc2xpZGUzLnhtbC5yZWxzUEsBAhQDFAAAAAgAeAF9XTKiMwlrAgAAugYAABUAAAAAAAAA" +
        "AAAAAIABuBwAAHBwdC9zbGlkZXMvc2xpZGU0LnhtbFBLAQIUAxQAAAAIAHgBfV3mFqBr0gAAAEYCAAAgAAAAAAAAAAAAAACAAVYfAABwcHQvc2xpZGVzL19y" +
        "ZWxzL3NsaWRlNC54bWwucmVsc1BLAQIUAxQAAAAIAHgBfV3bl71pKgIAAB8FAAAVAAAAAAAAAAAAAACAAWYgAABwcHQvc2xpZGVzL3NsaWRlNS54bWxQSwEC" +
        "FAMUAAAACAB4AX1dKaZpdMsAAAC+AQAAIAAAAAAAAAAAAAAAgAHDIgAAcHB0L3NsaWRlcy9fcmVscy9zbGlkZTUueG1sLnJlbHNQSwECFAMUAAAACAB4AX1d" +
        "hpeHR1YCAABUBQAAFQAAAAAAAAAAAAAAgAHMIwAAcHB0L3NsaWRlcy9zbGlkZTYueG1sUEsBAhQDFAAAAAgAeAF9XePKPtMdAQAADgQAACAAAAAAAAAAAAAA" +
        "AIABVSYAAHBwdC9zbGlkZXMvX3JlbHMvc2xpZGU2LnhtbC5yZWxzUEsBAhQDFAAAAAgAeAF9XRLEO1k6AgAAQQUAABUAAAAAAAAAAAAAAIABsCcAAHBwdC9z" +
        "bGlkZXMvc2xpZGU3LnhtbFBLAQIUAxQAAAAIAHgBfV1mrxD9/wAAAIYDAAAgAAAAAAAAAAAAAACAAR0qAABwcHQvc2xpZGVzL19yZWxzL3NsaWRlNy54bWwu" +
        "cmVsc1BLAQIUAxQAAAAIAHgBfV0A43xmpQMAAMoNAAAVAAAAAAAAAAAAAACAAVorAABwcHQvc2xpZGVzL3NsaWRlOC54bWxQSwECFAMUAAAACAB4AX1d/US8" +
        "RtMAAABGAgAAIAAAAAAAAAAAAAAAgAEyLwAAcHB0L3NsaWRlcy9fcmVscy9zbGlkZTgueG1sLnJlbHNQSwECFAMUAAAACAB4AX1dUGJcQWwFAADdGwAAFQAA" +
        "AAAAAAAAAAAAgAFDMAAAcHB0L2NoYXJ0cy9jaGFydDEueG1sUEsBAhQDFAAAAAgAeAF9XXXS2xLFBAAAZBQAABUAAAAAAAAAAAAAAIAB4jUAAHBwdC9jaGFy" +
        "dHMvY2hhcnQyLnhtbFBLAQIUAxQAAAAIAHgBfV1IIPTx5gMAAMYRAAAVAAAAAAAAAAAAAACAAdo6AABwcHQvY2hhcnRzL2NoYXJ0My54bWxQSwECFAMUAAAA" +
        "CAB4AX1dJJr8ggUEAADkDgAAFQAAAAAAAAAAAAAAgAHzPgAAcHB0L2NoYXJ0cy9jaGFydDQueG1sUEsBAhQDFAAAAAgAeAF9XVBiXEFsBQAA3RsAABUAAAAA" +
        "AAAAAAAAAIABK0MAAHBwdC9jaGFydHMvY2hhcnQ1LnhtbFBLAQIUAxQAAAAIAHgBfV0lU1yzGAQAAG4OAAAVAAAAAAAAAAAAAACAAcpIAABwcHQvY2hhcnRz" +
        "L2NoYXJ0Ni54bWxQSwECFAMUAAAACAB4AX1dNm81Lz8CAACYCAAAFgAAAAAAAAAAAAAAgAEVTQAAcHB0L2RpYWdyYW1zL2RhdGExLnhtbFBLAQIUAxQAAAAI" +
        "AHgBfV2FNIY+FgIAAAkJAAAWAAAAAAAAAAAAAACAAYhPAABwcHQvZGlhZ3JhbXMvZGF0YTIueG1sUEsBAhQDFAAAAAgAeAF9XSAjuIvyAAAAoQEAABgAAAAA" +
        "AAAAAAAAAIAB0lEAAHBwdC9kaWFncmFtcy9sYXlvdXQxLnhtbFBLAQIUAxQAAAAIAHgBfV14vC2F5wAAAIQBAAAcAAAAAAAAAAAAAACAAfpSAABwcHQvZGlh" +
        "Z3JhbXMvcXVpY2tTdHlsZTEueG1sUEsBAhQDFAAAAAgAeAF9XfkcL/XlAAAAhQEAABgAAAAAAAAAAAAAAIABG1QAAHBwdC9kaWFncmFtcy9jb2xvcnMxLnht" +
        "bFBLAQIUAxQAAAAIAHgBfV0qg+XzvAMAAEkcAAAZAAAAAAAAAAAAAACAATZVAABwcHQvZGlhZ3JhbXMvZHJhd2luZzEueG1sUEsFBgAAAAAmACYAnQoAAClZ" +
        "AAAAAA==";
}
