// =============================================================================
//  CoreCheck.PresentationEffects.cs — перевірка ефектів презентації
//  (`--core-check <тека> --section presentation-effects`)
// =============================================================================
//  Аналог самоперевірки «презентація-ефекти» на Mac (Diagnostics+PresentationEffects.swift):
//  пробна презентація збирається тут же, чужих файлів нема. Розбір кроків,
//  переходу й звуку; плавна поява (прозорість посередині 0,5); виліт зліва
//  (зсув −0,74 → −0,37 → 0); різні кадри до й після кроку; кадри переходу
//  (початок = старий, кінець = новий); morph малює кадр. Понад Mac — площі
//  всіх масок, ефект виходу, прозорість абзаців, вирази `#ppt_x`, кеш картинок.
//
//  Для справжнього файла: `SLOVO_PPTX=файл ... --section presentation-play`
//  друкує перехід, кроки й медіа кожного слайда (як `slovo-scan --pptx-play`) і
//  кладе серії кадрів у `$SLOVO_CHECK_OUT/pptx-play`.
// =============================================================================

using System.IO.Compression;
using System.Text;
using SkiaSharp;

namespace Slovo.Core;

/// Пробна презентація з ефектами: п'ять слайдів, звук і ролик — усе збирається в коді.
internal static class EffectsFixture
{
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string MediaUri = "{DAA4B4D4-6D71-4841-9C94-3DE7FCFB9230}";

    /// Тон 440 Гц, секунда, 16-бітний моно WAV.
    public static byte[] Tone()
    {
        const int rate = 22_050;
        var samples = new byte[rate * 2];
        for (var index = 0; index < rate; index++)
        {
            var value = (short)(8_000 * Math.Sin(2 * Math.PI * 440 * index / rate));
            samples[index * 2] = (byte)(value & 0xFF);
            samples[index * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
        writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(samples.Length);
        writer.Write(samples);
        return stream.ToArray();
    }

    /// Ролик: секунда, 15 кадрів/с, 160×90 — AVI з кадрами JPEG (їх читає будь-який ffmpeg, а значить і LibVLC
    /// у Windows). Зелений канал кадра росте від 0 до 230: за кадром видно, що ролик справді йде.
    public static byte[] Movie()
    {
        const int width = 160, height = 90, frames = 15, fps = 15;
        var jpegs = new List<byte[]>();
        for (var index = 0; index < frames; index++)
        {
            using var bitmap = new SKBitmap(width, height);
            using (var canvas = new SKCanvas(bitmap)) canvas.Clear(new SKColor(30, (byte)(230 * index / (frames - 1)), 60));
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            jpegs.Add(data.ToArray());
        }
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Four(string text) => w.Write(Encoding.ASCII.GetBytes(text));
        void Chunk(string id, Action body)
        {
            Four(id);
            var sizeAt = stream.Position;
            w.Write(0);
            var start = stream.Position;
            body();
            var end = stream.Position;
            stream.Position = sizeAt;
            w.Write((int)(end - start));
            stream.Position = end;
            if ((end - start) % 2 == 1) w.Write((byte)0);
        }
        void ListChunk(string type, Action body) => Chunk("LIST", () => { Four(type); body(); });

        var maxFrame = jpegs.Max(j => j.Length);
        var offsets = new List<(int Offset, int Size)>();
        Four("RIFF");
        w.Write(0);
        Four("AVI ");
        ListChunk("hdrl", () =>
        {
            Chunk("avih", () =>
            {
                w.Write(1_000_000 / fps); w.Write(maxFrame * fps); w.Write(0); w.Write(0x10);
                w.Write(frames); w.Write(0); w.Write(1); w.Write(maxFrame); w.Write(width); w.Write(height);
                w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            });
            ListChunk("strl", () =>
            {
                Chunk("strh", () =>
                {
                    Four("vids"); Four("MJPG"); w.Write(0); w.Write((short)0); w.Write((short)0); w.Write(0);
                    w.Write(1); w.Write(fps); w.Write(0); w.Write(frames); w.Write(maxFrame); w.Write(-1); w.Write(0);
                    w.Write((short)0); w.Write((short)0); w.Write((short)width); w.Write((short)height);
                });
                Chunk("strf", () =>
                {
                    w.Write(40); w.Write(width); w.Write(height); w.Write((short)1); w.Write((short)24);
                    Four("MJPG"); w.Write(width * height * 3); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                });
            });
        });
        long moviStart = 0;
        ListChunk("movi", () =>
        {
            moviStart = stream.Position - 4;
            foreach (var jpeg in jpegs)
            {
                offsets.Add(((int)(stream.Position - moviStart), jpeg.Length));
                Chunk("00dc", () => w.Write(jpeg));
            }
        });
        Chunk("idx1", () =>
        {
            foreach (var (offset, size) in offsets)
            {
                Four("00dc"); w.Write(0x10); w.Write(offset); w.Write(size);
            }
        });
        var total = (int)stream.Length - 8;
        stream.Position = 4;
        w.Write(total);
        w.Flush();
        return stream.ToArray();
    }

    private static string Box(int id, string name, int x, int y, int w, int h, string color) =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"{name}\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>" +
        $"<a:xfrm><a:off x=\"{x}\" y=\"{y}\"/><a:ext cx=\"{w}\" cy=\"{h}\"/></a:xfrm><a:prstGeom prst=\"rect\"/>" +
        $"<a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill></p:spPr></p:sp>";

    /// Зібрати пробну презентацію в `.pptx`.
    public static string Build(string folder, byte[]? audio = null, byte[]? video = null, string videoName = "video.avi")
    {
        audio ??= Tone();
        video ??= Movie();
        var presentation = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:presentation xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="{Rel}" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
            <p:sldIdLst><p:sldId id="256" r:id="rId1"/><p:sldId id="257" r:id="rId2"/><p:sldId id="258" r:id="rId3"/><p:sldId id="259" r:id="rId4"/><p:sldId id="260" r:id="rId5"/></p:sldIdLst>
            <p:sldSz cx="12192000" cy="6858000"/></p:presentation>
            """;
        var rels = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="{Rel}">
            <Relationship Id="rId1" Type="{Rel}/slide" Target="slides/slide1.xml"/>
            <Relationship Id="rId2" Type="{Rel}/slide" Target="slides/slide2.xml"/>
            <Relationship Id="rId3" Type="{Rel}/slide" Target="slides/slide3.xml"/>
            <Relationship Id="rId4" Type="{Rel}/slide" Target="slides/slide4.xml"/>
            <Relationship Id="rId5" Type="{Rel}/slide" Target="slides/slide5.xml"/>
            </Relationships>
            """;
        var slide5Rels = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="{Rel}"><Relationship Id="rId8" Type="{Rel}/video" Target="../media/{videoName}"/></Relationships>
            """;
        var slide4Rels = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="{Rel}"><Relationship Id="rId9" Type="{Rel}/audio" Target="../media/tone.wav"/></Relationships>
            """;
        var header = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:sld xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="{Rel}" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:p14="http://schemas.microsoft.com/office/powerpoint/2010/main" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" xmlns:p159="http://schemas.microsoft.com/office/powerpoint/2015/09/main"><p:cSld>
            """;
        const string fade = """
            <p:par><p:cTn id="3" fill="hold"><p:stCondLst><p:cond delay="indefinite"/></p:stCondLst><p:childTnLst>
            <p:par><p:cTn id="4" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
            <p:par><p:cTn id="5" presetID="10" presetClass="entr" presetSubtype="0" fill="hold" nodeType="clickEffect">
            <p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
            <p:set><p:cBhvr><p:cTn id="6" dur="1" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst></p:cTn>
            <p:tgtEl><p:spTgt spid="4"/></p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr>
            <p:to><p:strVal val="visible"/></p:to></p:set>
            <p:animEffect transition="in" filter="fade"><p:cBhvr><p:cTn id="7" dur="500"/>
            <p:tgtEl><p:spTgt spid="4"/></p:tgtEl></p:cBhvr></p:animEffect>
            </p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par>
            """;
        const string fly = """
            <p:par><p:cTn id="8" fill="hold"><p:stCondLst><p:cond delay="indefinite"/></p:stCondLst><p:childTnLst>
            <p:par><p:cTn id="9" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
            <p:par><p:cTn id="10" presetID="2" presetClass="entr" presetSubtype="8" fill="hold" nodeType="clickEffect">
            <p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
            <p:set><p:cBhvr><p:cTn id="11" dur="1" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst></p:cTn>
            <p:tgtEl><p:spTgt spid="5"/></p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr>
            <p:to><p:strVal val="visible"/></p:to></p:set>
            <p:anim calcmode="lin" valueType="num"><p:cBhvr additive="base"><p:cTn id="12" dur="500" fill="hold"/>
            <p:tgtEl><p:spTgt spid="5"/></p:tgtEl><p:attrNameLst><p:attrName>ppt_x</p:attrName></p:attrNameLst></p:cBhvr>
            <p:tavLst><p:tav tm="0"><p:val><p:strVal val="0-#ppt_w/2"/></p:val></p:tav>
            <p:tav tm="100000"><p:val><p:strVal val="#ppt_x"/></p:val></p:tav></p:tavLst></p:anim>
            </p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par>
            """;
        const string media = """
            <p:audio><p:cMediaNode vol="50000" numSld="5" showWhenStopped="0"><p:cTn id="20" repeatCount="indefinite" fill="hold" display="0"><p:stCondLst><p:cond delay="indefinite"/></p:stCondLst></p:cTn>
            <p:tgtEl><p:spTgt spid="6"/></p:tgtEl></p:cMediaNode></p:audio>
            """;
        const string audioShape = """
            <p:pic><p:nvPicPr><p:cNvPr id="6" name="звук"/><p:cNvPicPr/><p:nvPr><a:audioFile r:link="rId9"/>
            <p:extLst><p:ext uri="{DAA4B4D4-6D71-4841-9C94-3DE7FCFB9230}"><p14:media r:embed="rId9"/></p:ext></p:extLst></p:nvPr></p:nvPicPr>
            <p:blipFill/><p:spPr><a:xfrm><a:off x="100000" y="100000"/><a:ext cx="200000" cy="200000"/></a:xfrm></p:spPr></p:pic>
            """;
        var one = header + $"""
            <p:bg><p:bgPr><a:solidFill><a:srgbClr val="203050"/></a:solidFill></p:bgPr></p:bg>
            <p:spTree>{Box(3, "Заголовок", 1219200, 500000, 9753600, 1200000, "FFFFFF")}
            {Box(4, "Текст", 1219200, 2300000, 9753600, 1400000, "FFC000")}
            {Box(5, "Виліт", 3000000, 4300000, 6000000, 1500000, "00B050")}
            </p:spTree></p:cSld>
            <p:timing><p:tnLst><p:par><p:cTn id="1" dur="indefinite" restart="never" nodeType="tmRoot"><p:childTnLst>
            <p:seq concurrent="1" nextAc="seek"><p:cTn id="2" dur="indefinite" nodeType="mainSeq"><p:childTnLst>
            {fade}{fly}</p:childTnLst></p:cTn></p:seq></p:childTnLst></p:cTn></p:par></p:tnLst></p:timing></p:sld>
            """;
        // Слайд 4: звук грає сам, щойно слайд у залі (крок «автоматично» з командою playFrom).
        const string play = """
            <p:par><p:cTn id="3" fill="hold"><p:stCondLst><p:cond delay="indefinite"/><p:cond evt="onBegin" delay="0"><p:tn val="2"/></p:cond></p:stCondLst><p:childTnLst>
            <p:par><p:cTn id="4" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
            <p:par><p:cTn id="5" presetID="1" presetClass="mediacall" presetSubtype="0" fill="hold" nodeType="afterEffect">
            <p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst>
            <p:cmd type="call" cmd="playFrom(0.0)"><p:cBhvr><p:cTn id="6" dur="1" fill="hold"/><p:tgtEl><p:spTgt spid="6"/></p:tgtEl></p:cBhvr></p:cmd>
            </p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par>
            """;
        var playVideo = play.Replace("spid=\"6\"", "spid=\"7\"");
        var videoShape = $"""
            <p:pic><p:nvPicPr><p:cNvPr id="7" name="ролик"/><p:cNvPicPr/><p:nvPr><a:videoFile r:link="rId8"/>
            <p:extLst><p:ext uri="{MediaUri}"><p14:media r:embed="rId8"/></p:ext></p:extLst></p:nvPr></p:nvPicPr>
            <p:blipFill/><p:spPr><a:xfrm><a:off x="3048000" y="1714500"/><a:ext cx="6096000" cy="3429000"/></a:xfrm></p:spPr></p:pic>
            """;
        var videoMedia = media.Replace("spid=\"6\"", "spid=\"7\"").Replace("<p:audio>", "<p:video>").Replace("</p:audio>", "</p:video>");
        var five = header + $"""
            <p:bg><p:bgPr><a:solidFill><a:srgbClr val="000000"/></a:solidFill></p:bgPr></p:bg>
            <p:spTree>{videoShape}</p:spTree></p:cSld>
            <p:timing><p:tnLst><p:par><p:cTn id="1" dur="indefinite" restart="never" nodeType="tmRoot"><p:childTnLst>
            <p:seq concurrent="1" nextAc="seek"><p:cTn id="2" dur="indefinite" nodeType="mainSeq"><p:childTnLst>
            {playVideo}</p:childTnLst></p:cTn></p:seq>{videoMedia}</p:childTnLst></p:cTn></p:par></p:tnLst></p:timing></p:sld>
            """;
        var four = header + $"""
            <p:bg><p:bgPr><a:solidFill><a:srgbClr val="105030"/></a:solidFill></p:bgPr></p:bg>
            <p:spTree>{Box(3, "Заголовок", 1219200, 1500000, 9753600, 1500000, "FFFFFF")}
            {audioShape}</p:spTree></p:cSld>
            <p:timing><p:tnLst><p:par><p:cTn id="1" dur="indefinite" restart="never" nodeType="tmRoot"><p:childTnLst>
            <p:seq concurrent="1" nextAc="seek"><p:cTn id="2" dur="indefinite" nodeType="mainSeq"><p:childTnLst>
            {play}</p:childTnLst></p:cTn></p:seq>{media}</p:childTnLst></p:cTn></p:par></p:tnLst></p:timing></p:sld>
            """;
        // Слайд 2: перехід «виїзд знизу» (push dir="u"), 0,6 с.
        var two = header + $"""
            <p:bg><p:bgPr><a:solidFill><a:srgbClr val="702020"/></a:solidFill></p:bgPr></p:bg>
            <p:spTree>{Box(3, "Заголовок", 1219200, 1500000, 9753600, 1500000, "FFFFFF")}</p:spTree></p:cSld>
            <p:transition spd="med" p14:dur="600"><p:push dir="u"/></p:transition></p:sld>
            """;
        // Слайд 3: morph у mc:AlternateContent.
        var three = header + $"""
            <p:bg><p:bgPr><a:solidFill><a:srgbClr val="702020"/></a:solidFill></p:bgPr></p:bg>
            <p:spTree>{Box(3, "Заголовок", 4000000, 3500000, 4000000, 2000000, "FFFFFF")}</p:spTree></p:cSld>
            <mc:AlternateContent><mc:Choice Requires="p159"><p:transition spd="slow" p14:dur="1000"><p159:morph option="byObject"/></p:transition></mc:Choice>
            <mc:Fallback><p:transition spd="slow"><p:fade/></p:transition></mc:Fallback></mc:AlternateContent></p:sld>
            """;
        var parts = new (string Name, byte[] Data)[]
        {
            ("ppt/presentation.xml", Encoding.UTF8.GetBytes(presentation)),
            ("ppt/_rels/presentation.xml.rels", Encoding.UTF8.GetBytes(rels)),
            ("ppt/slides/slide1.xml", Encoding.UTF8.GetBytes(one)),
            ("ppt/slides/slide2.xml", Encoding.UTF8.GetBytes(two)),
            ("ppt/slides/slide3.xml", Encoding.UTF8.GetBytes(three)),
            ("ppt/slides/slide4.xml", Encoding.UTF8.GetBytes(four)),
            ("ppt/slides/_rels/slide4.xml.rels", Encoding.UTF8.GetBytes(slide4Rels)),
            ("ppt/slides/slide5.xml", Encoding.UTF8.GetBytes(five)),
            ("ppt/slides/_rels/slide5.xml.rels", Encoding.UTF8.GetBytes(slide5Rels)),
            ("ppt/media/" + videoName, video),
            ("ppt/media/tone.wav", audio),
        };
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "ефекти.pptx");
        if (File.Exists(path)) File.Delete(path);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (name, data) in parts)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(data);
            }
        }
        return path;
    }

    /// Два слайди: перший з автоперегортанням (0,3 с з переходом; `plain` — 1 с без переходу, кроків і медіа), другий звичайний.
    public static string BuildAutoAdvance(string folder, bool plain = false)
    {
        var presentation = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:presentation xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="{Rel}" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
            <p:sldIdLst><p:sldId id="256" r:id="rId1"/><p:sldId id="257" r:id="rId2"/></p:sldIdLst>
            <p:sldSz cx="12192000" cy="6858000"/></p:presentation>
            """;
        var rels = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="{Rel}">
            <Relationship Id="rId1" Type="{Rel}/slide" Target="slides/slide1.xml"/>
            <Relationship Id="rId2" Type="{Rel}/slide" Target="slides/slide2.xml"/>
            </Relationships>
            """;
        var header = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:sld xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="{Rel}" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"><p:cSld>
            """;
        var one = header + $"""
            <p:bg><p:bgPr><a:solidFill><a:srgbClr val="203050"/></a:solidFill></p:bgPr></p:bg>
            <p:spTree>{Box(3, "Заголовок", 1219200, 500000, 9753600, 1200000, "FFFFFF")}</p:spTree></p:cSld>
            {(plain ? "<p:transition advTm=\"1000\"/>" : "<p:transition spd=\"fast\" advTm=\"300\"><p:fade/></p:transition>")}</p:sld>
            """;
        var two = header + $"""
            <p:bg><p:bgPr><a:solidFill><a:srgbClr val="702020"/></a:solidFill></p:bgPr></p:bg>
            <p:spTree>{Box(3, "Заголовок", 1219200, 500000, 9753600, 1200000, "FFFFFF")}</p:spTree></p:cSld></p:sld>
            """;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, plain ? "автоперехід-простий.pptx" : "автоперехід.pptx");
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in new[]
        {
            ("ppt/presentation.xml", presentation), ("ppt/_rels/presentation.xml.rels", rels),
            ("ppt/slides/slide1.xml", one), ("ppt/slides/slide2.xml", two),
        })
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
        return path;
    }

    /// Чотири слайди по 0,4 с, другий схований; у властивостях показу — «по колу» (`kiosk` — показ у кіоску з
    /// «вручну» в галочках: кіоск однаково йде по колу й за часом). Як `rulesFixture` на Mac.
    public static string BuildRules(string folder, bool kiosk = false)
    {
        var presentation = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:presentation xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="{Rel}" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
            <p:sldIdLst><p:sldId id="256" r:id="rId1"/><p:sldId id="257" r:id="rId2"/><p:sldId id="258" r:id="rId3"/><p:sldId id="259" r:id="rId4"/></p:sldIdLst>
            <p:sldSz cx="12192000" cy="6858000"/></p:presentation>
            """;
        var rels = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="{Rel}">
            <Relationship Id="rId1" Type="{Rel}/slide" Target="slides/slide1.xml"/>
            <Relationship Id="rId2" Type="{Rel}/slide" Target="slides/slide2.xml"/>
            <Relationship Id="rId3" Type="{Rel}/slide" Target="slides/slide3.xml"/>
            <Relationship Id="rId4" Type="{Rel}/slide" Target="slides/slide4.xml"/>
            <Relationship Id="rId9" Type="{Rel}/presProps" Target="presProps.xml"/>
            </Relationships>
            """;
        var show = kiosk ? "<p:showPr useTimings=\"0\"><p:kiosk/><p:sldAll/></p:showPr>"
                         : "<p:showPr loop=\"1\" showNarration=\"1\"><p:present/><p:sldAll/></p:showPr>";
        var props = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:presentationPr xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="{Rel}" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">{show}</p:presentationPr>
            """;
        string Slide(int number, string colour, bool hidden) => $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:sld xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="{Rel}" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"{(hidden ? " show=\"0\"" : "")}><p:cSld>
            <p:bg><p:bgPr><a:solidFill><a:srgbClr val="{colour}"/></a:solidFill><a:effectLst/></p:bgPr></p:bg>
            <p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>
            <p:sp><p:nvSpPr><p:cNvPr id="2" name="Напис"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>
            <p:spPr><a:xfrm><a:off x="1000000" y="2500000"/><a:ext cx="10000000" cy="1500000"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr>
            <p:txBody><a:bodyPr/><a:p><a:r><a:rPr lang="uk-UA" sz="6000"/><a:t>Слайд {number}</a:t></a:r></a:p></p:txBody></p:sp>
            </p:spTree></p:cSld><p:transition advTm="400"/></p:sld>
            """;
        var colours = new[] { "C0392B", "27AE60", "2980B9", "8E44AD" };
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, kiosk ? "правила-кіоск.pptx" : "правила.pptx");
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var parts = new List<(string Name, string Text)>
        {
            ("ppt/presentation.xml", presentation), ("ppt/_rels/presentation.xml.rels", rels), ("ppt/presProps.xml", props),
        };
        for (var number = 1; number <= 4; number++) parts.Add(($"ppt/slides/slide{number}.xml", Slide(number, colours[number - 1], number == 2)));
        foreach (var (name, text) in parts)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
        return path;
    }

    /// Частка пікселів, що відрізняються більш ніж на 24 за каналом (як `pixelDifference` на Mac).
    public static double PixelDifference(SKBitmap a, SKBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return 1;
        var differing = 0;
        var pa = a.GetPixelSpan();
        var pb = b.GetPixelSpan();
        var count = a.Width * a.Height;
        for (var pixel = 0; pixel < count; pixel++)
        {
            var i = pixel * 4;
            if (Math.Abs(pa[i] - pb[i]) > 24 || Math.Abs(pa[i + 1] - pb[i + 1]) > 24 || Math.Abs(pa[i + 2] - pb[i + 2]) > 24) differing++;
        }
        return (double)differing / Math.Max(1, count);
    }
}

public static partial class CoreCheck
{
    private static int effectsOk, effectsAll;

    private static void Effect(string name, bool ok, string detail)
    {
        effectsAll++;
        if (ok) effectsOk++;
        P($"{(ok ? "ok  " : "FAIL")} {name} — {detail}");
    }

    private static string F(double value, string format = "0.00") => value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);

    /// Площа маски в клітинках растру 100×100 (скільки з 10 000 точок вона закриває).
    private static int MaskArea(PPTXMask mask, double progress)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(100, 100, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var path = PPTXMasks.Region(mask, progress, SKRect.Create(0, 0, 100, 100));
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
        canvas.DrawPath(path, paint);
        var count = 0;
        var pixels = bitmap.GetPixelSpan();
        for (var i = 0; i < 100 * 100; i++) if (pixels[i * 4] > 127) count++;
        return count;
    }

    private static void PresentationEffects()
    {
        P("# presentation-effects");
        effectsOk = effectsAll = 0;
        var folder = Path.Combine(Path.GetTempPath(), "slovo-effects-" + Guid.NewGuid().ToString("N"));
        try
        {
            var file = EffectsFixture.Build(folder);
            var document = new PPTXDocument(file);
            var one = document.Slides[0];
            var two = document.Slides[1];
            var three = document.Slides[2];
            var four = document.Slides[3];
            var five = document.Slides[4];

            // 1. Розбір.
            Effect("Кроки анімації розібрано",
                   one.Timeline.Steps.Count == 2 && one.Timeline.InitiallyHidden.SetEquals(new[] { 4, 5 }),
                   $"кроків {one.Timeline.Steps.Count} (чекали 2), сховано до ефекту [{Join(one.Timeline.InitiallyHidden.OrderBy(i => i))}]");
            Effect("Перехід слайда розібрано",
                   two.Transition.Kind == PPTXTransition.TransitionKind.Push && Math.Abs(two.Transition.Duration - 0.6) < 0.01
                   && three.Transition.Kind == PPTXTransition.TransitionKind.Morph && one.Transition.IsInstant,
                   $"слайд 2: {two.Transition.Kind} {F(two.Transition.Duration)} с; слайд 3: {three.Transition.Kind}");
            Effect("Вставлений звук знайдено",
                   four.Shapes.Any(s => s.Media is { Kind: PPTXDocument.Media.MediaKind.Audio, Part: not null })
                   && four.Timeline.Media.FirstOrDefault()?.Slides == 5 && four.Timeline.Steps.FirstOrDefault()?.Automatic == true
                   && four.Timeline.Media[0].HiddenInShow && Math.Abs(four.Timeline.Media[0].Volume - 0.5) < 0.001 && four.Timeline.Media[0].Loops,
                   $"фігур зі звуком {four.Shapes.Count(s => s.Media != null)}, вузлів {four.Timeline.Media.Count}, гучність {F(four.Timeline.Media.FirstOrDefault()?.Volume ?? -1)}, "
                   + $"перший крок автоматичний: {(four.Timeline.Steps.FirstOrDefault()?.Automatic == true ? "так" : "ні")}");
            Effect("Вставлений ролик знайдено",
                   five.Shapes.Any(s => s.Media is { Kind: PPTXDocument.Media.MediaKind.Video, Part: not null } && s.IsVideo)
                   && five.Timeline.Media.FirstOrDefault()?.ShapeID == 7,
                   $"фігур-роликів {five.Shapes.Count(s => s.Media?.Kind == PPTXDocument.Media.MediaKind.Video)}");
            Effect("Значок звуку сховано під час показу, ролик — ні",
                   four.HiddenInShow.SetEquals(new[] { 6 }) && five.HiddenInShow.Count == 0,
                   $"слайд 4 ховає [{Join(four.HiddenInShow)}], слайд 5 ховає [{Join(five.HiddenInShow)}] (display=\"0\" у вузлі ролика його не ховає)");
            using (var overlay = new SKBitmap(16, 16))
            {
                using (var canvas = new SKCanvas(overlay)) canvas.Clear(new SKColor(30, 200, 60));
                using var frameWithVideo = PPTXRenderer.Image(five, document, new SizeD(320, 180), five.Timeline.State(five, 0),
                                                              new Dictionary<int, SKBitmap> { [7] = overlay })!;
                using var frameWithoutVideo = PPTXRenderer.Image(five, document, new SizeD(320, 180), five.Timeline.State(five, 0))!;
                var inside = frameWithVideo.GetPixel(160, 90);
                var plate = frameWithoutVideo.GetPixel(160, 100);
                Effect("Кадр ролика лягає в рамку фігури, без кадра — темна плашка",
                       Math.Abs(inside.Red - 30) < 4 && Math.Abs(inside.Green - 200) < 4 && Math.Abs(inside.Blue - 60) < 4 && plate.Red is > 15 and < 60 && frameWithVideo.GetPixel(10, 10).Red == 0,
                       $"центр з кадром {inside.Red},{inside.Green},{inside.Blue} (чекали 30,200,60); без кадра {plate.Red},{plate.Green},{plate.Blue} (чекали плашку ≈27); поза рамкою {frameWithVideo.GetPixel(10, 10).Red}");
            }
            var audioPart = four.Shapes.First(s => s.Media != null).Media!.Part!;
            Effect("Дані звуку дістаються з архіву",
                   document.MediaData(audioPart) is { Length: > 40_000 } data && data[0] == 'R' && data[1] == 'I',
                   $"частина {audioPart}, байтів {document.MediaData(audioPart)?.Length ?? -1}");

            // 2. Стан у часі: поява (прозорість) і виліт (зсув).
            var size = new SizeD(640, 360);
            var start = one.Timeline.State(one, 0);
            var half = one.Timeline.State(one, 0, (0, 0.25));
            var end = one.Timeline.State(one, 1);
            var hiddenAtStart = start.Shapes.TryGetValue(4, out var s4) && !s4.Visible;
            var opacityHalf = half.Shapes.TryGetValue(4, out var h4) ? h4.Opacity : -1;
            var shownAtEnd = end.Shapes.TryGetValue(4, out var e4) && e4.Visible && e4.Opacity > 0.99;
            Effect("Поява об'єкта йде плавно", hiddenAtStart && opacityHalf is > 0.3 and < 0.7 && shownAtEnd,
                   $"до кроку сховано: {(hiddenAtStart ? "так" : "ні")}, посередині прозорість {F(opacityHalf)}, після кроку видно: {(shownAtEnd ? "так" : "ні")}");

            var flyStart = one.Timeline.State(one, 1, (1, 0));
            var flyHalf = one.Timeline.State(one, 1, (1, 0.25));
            var flyEnd = one.Timeline.State(one, 2);
            double Dx(PPTXPlaybackState state, double fallback) => state.Shapes.TryGetValue(5, out var s) ? s.Dx : fallback;
            double dx0 = Dx(flyStart, 0), dxHalf = Dx(flyHalf, 0), dxEnd = Dx(flyEnd, 99);
            Effect("Виліт зліва рухається до місця", dx0 < -0.3 && dxHalf > dx0 && dxHalf < -0.01 && Math.Abs(dxEnd) < 0.001,
                   $"зсув: початок {F(dx0)}, середина {F(dxHalf)}, кінець {F(dxEnd, "0.000")}");

            // 3. Малювання: прихований об'єкт не потрапляє в кадр, видимий — потрапляє.
            using var before = PPTXRenderer.Image(one, document, size, start)!;
            using var after = PPTXRenderer.Image(one, document, size, end)!;
            var difference = EffectsFixture.PixelDifference(before, after);
            Effect("Кадр до й після кроку різний", difference > 0.003, $"різниця кадрів {F(difference, "0.0000")} (чекали понад 0,003)");

            // 4. Кадри переходу: початок — старий слайд, кінець — новий, посередині — зсув.
            using (var from = PPTXRenderer.Image(one, document, size, one.Timeline.State(one, 2))!)
            using (var to = PPTXRenderer.Image(two, document, size)!)
            using (var mid = PPTXTransitionRenderer.Frame(from, to, two.Transition, 0.5, size)!)
            using (var first = PPTXTransitionRenderer.Frame(from, to, two.Transition, 0.0001, size)!)
            using (var last = PPTXTransitionRenderer.Frame(from, to, two.Transition, 1, size)!)
            {
                var startMatches = EffectsFixture.PixelDifference(first, from) < 0.01;
                var endMatches = EffectsFixture.PixelDifference(last, to) < 0.001;
                var midDiffers = EffectsFixture.PixelDifference(mid, from) > 0.01 && EffectsFixture.PixelDifference(mid, to) > 0.01;
                Effect("Кадри переходу йдуть від старого до нового", startMatches && endMatches && midDiffers,
                       $"початок = старий: {(startMatches ? "так" : "ні")}, кінець = новий: {(endMatches ? "так" : "ні")}, середина інша: {(midDiffers ? "так" : "ні")}");
            }

            // 5. Morph малює проміжний кадр.
            using (var morph = PPTXTransitionRenderer.MorphFrame(two, three, document, 0.5, size))
                Effect("Morph малює проміжний кадр", morph != null, morph != null ? $"кадр {morph.Width}×{morph.Height}" : "кадр не вийшов");
            // Той самий «Заголовок» (білий прямокутник) пливе: посередині він між двома місцями.
            using (var morphMid = PPTXTransitionRenderer.MorphFrame(two, three, document, 0.5, size)!)
            using (var morphStart = PPTXTransitionRenderer.MorphFrame(two, three, document, 0.0, size)!)
            using (var morphEnd = PPTXTransitionRenderer.MorphFrame(two, three, document, 1.0, size)!)
            using (var slideTwo = PPTXRenderer.Image(two, document, size)!)
            using (var slideThree = PPTXRenderer.Image(three, document, size)!)
            {
                var a = EffectsFixture.PixelDifference(morphStart, slideTwo);
                var b = EffectsFixture.PixelDifference(morphEnd, slideThree);
                var c = EffectsFixture.PixelDifference(morphMid, slideTwo) > 0.01 && EffectsFixture.PixelDifference(morphMid, slideThree) > 0.01;
                Effect("Morph: початок — старий слайд, кінець — новий, посередині інакше", a < 0.001 && b < 0.001 && c,
                       $"відмінність початку {F(a, "0.0000")}, кінця {F(b, "0.0000")}, середина інша: {(c ? "так" : "ні")}");
            }
            // Збіг об'єктів: два «Заголовки» зіставлено (за видом), а не знищено й створено заново.
            var matched = PPTXTransitionRenderer.Match(two.Shapes.ToList(), three.Shapes.ToList());
            Effect("Morph зіставляє однакові об'єкти двох слайдів", matched.Count == 1 && matched.TryGetValue(0, out var m0) && m0 == 0,
                   $"пар {matched.Count} (чекали 1)");

            // 6. Усі переходи: початок = старий, кінець = новий, посередині щось інше.
            using (var from = PPTXRenderer.Image(one, document, size, one.Timeline.State(one, 2))!)
            using (var to = PPTXRenderer.Image(two, document, size)!)
            {
                var broken = new List<string>();
                foreach (var kind in new[]
                {
                    PPTXTransition.TransitionKind.Fade, PPTXTransition.TransitionKind.Push, PPTXTransition.TransitionKind.Cover,
                    PPTXTransition.TransitionKind.Pull, PPTXTransition.TransitionKind.Zoom, PPTXTransition.TransitionKind.Flip,
                    PPTXTransition.TransitionKind.Spin, PPTXTransition.TransitionKind.Mask,
                })
                {
                    var transition = new PPTXTransition { Kind = kind, Duration = 1, Mask = new PPTXMask(PPTXMask.MaskKind.Circle) };
                    using var first = PPTXTransitionRenderer.Frame(from, to, transition, 0.0001, size)!;
                    using var mid = PPTXTransitionRenderer.Frame(from, to, transition, 0.5, size)!;
                    using var last = PPTXTransitionRenderer.Frame(from, to, transition, 1, size)!;
                    var startDifference = EffectsFixture.PixelDifference(first, from);
                    // Flip у першу мить стискає старий слайд по ширині — початок майже старий, але з чорними краями.
                    var startOk = kind == PPTXTransition.TransitionKind.Flip ? startDifference < 0.05 : kind == PPTXTransition.TransitionKind.Spin ? startDifference < 0.5 : startDifference < 0.02;
                    var endOk = EffectsFixture.PixelDifference(last, to) < 0.001;
                    var midOk = EffectsFixture.PixelDifference(mid, from) > 0.005 || EffectsFixture.PixelDifference(mid, to) > 0.005;
                    if (!(startOk && endOk && midOk)) broken.Add($"{kind} (початок {F(startDifference, "0.000")}, кінець {F(EffectsFixture.PixelDifference(last, to), "0.000")}, середина {(midOk ? "інша" : "та сама")})");
                }
                Effect("Перехід кожного виду веде від старого до нового", broken.Count == 0, broken.Count == 0 ? "8 видів" : "не так: " + string.Join("; ", broken));
            }

            // 7. Маски: площа відкритого на ході 0,5 (з 10 000 точок).
            var masks = new List<(string Name, PPTXMask Mask, int Want, int Tolerance)>
            {
                ("шторка зліва", new PPTXMask(PPTXMask.MaskKind.Wipe) { Side = PPTXSide.Left }, 5000, 100),
                ("шторка знизу", new PPTXMask(PPTXMask.MaskKind.Wipe) { Side = PPTXSide.Bottom }, 5000, 100),
                ("шторка від кута", new PPTXMask(PPTXMask.MaskKind.Wipe) { Side = PPTXSide.LeftTop }, 5000, 120),
                ("розкол назовні", new PPTXMask(PPTXMask.MaskKind.Split) { Vertical = true, Outward = true }, 5000, 100),
                ("розкол досередини", new PPTXMask(PPTXMask.MaskKind.Split) { Vertical = false, Outward = false }, 5000, 100),
                ("жалюзі", new PPTXMask(PPTXMask.MaskKind.Blinds), 5000, 250),
                ("коло назовні", new PPTXMask(PPTXMask.MaskKind.Circle) { Outward = true }, 3936, 200),
                ("коло досередини", new PPTXMask(PPTXMask.MaskKind.Circle) { Outward = false }, 6064, 200),
                ("ромб досередини", new PPTXMask(PPTXMask.MaskKind.Diamond) { Outward = false }, 5000, 150),
                ("плюс досередини", new PPTXMask(PPTXMask.MaskKind.Plus) { Outward = false }, 2500, 150),
                ("плюс назовні", new PPTXMask(PPTXMask.MaskKind.Plus) { Outward = true }, 7500, 150),
                ("рамка досередини", new PPTXMask(PPTXMask.MaskKind.Box) { Outward = false }, 7500, 150),
                ("клин", new PPTXMask(PPTXMask.MaskKind.Wedge), 5000, 250),
                ("колесо", new PPTXMask(PPTXMask.MaskKind.Wheel) { Spokes = 4 }, 5000, 250),
                ("шашки", new PPTXMask(PPTXMask.MaskKind.Checker), 5000, 250),
                ("розчинення", new PPTXMask(PPTXMask.MaskKind.Dissolve), 5000, 900),
            };
            var wrong = new List<string>();
            var report = new List<string>();
            foreach (var (name, mask, want, tolerance) in masks)
            {
                var area = MaskArea(mask, 0.5);
                report.Add($"{name} {area}");
                if (Math.Abs(area - want) > tolerance) wrong.Add($"{name}: {area} (чекали {want}±{tolerance})");
            }
            Effect("Маски відкривають потрібну частку кадру на ході 0,5", wrong.Count == 0, wrong.Count == 0 ? string.Join(", ", report) : "не так: " + string.Join("; ", wrong));
            var edges = masks.All(m => MaskArea(m.Mask, 0) == 0 && MaskArea(m.Mask, 1) == 10000);
            Effect("Маска на початку закрита, у кінці відкрита повністю", edges, edges ? "усі 16" : "є маска, що не сходиться на краях");
            var barsHalf = MaskArea(new PPTXMask(PPTXMask.MaskKind.Bars), 0.5);
            Effect("Випадкові смуги й розчинення стабільні від кадру до кадру",
                   barsHalf == MaskArea(new PPTXMask(PPTXMask.MaskKind.Bars), 0.5) && barsHalf is > 1000 and < 9000
                   && Math.Abs(PPTXMasks.Hash(3, 7) - PPTXMasks.Hash(3, 7)) < 1e-12,
                   $"смуги на 0,5 — {barsHalf} точок");

            // 8. Ефект виходу маскою й перелік станів груп.
            var leaving = new PPTXShapeState { Reveal = new PPTXShapeState.RevealInfo(new PPTXMask(PPTXMask.MaskKind.Wipe) { Side = PPTXSide.Left }, 0.5, true) };
            var entering = new PPTXShapeState { Reveal = new PPTXShapeState.RevealInfo(new PPTXMask(PPTXMask.MaskKind.Wipe) { Side = PPTXSide.Left }, 0.5, false) };
            var wide = one.Shapes.First(s => s.Id == 3);
            var wideShape = wide.Clone();
            wideShape.Frame = new RectD(0, 0, 1, 1);
            wideShape.Fill = new PPTXDocument.Fill.Solid(new SlideStyle.RGBA(1, 0, 0));
            int Red(SKBitmap bitmap, double fx) { var p = bitmap.GetPixel((int)(bitmap.Width * fx), bitmap.Height / 2); return p.Red > 200 && p.Green < 60 ? 1 : 0; }
            using (var outBitmap = PPTXRenderer.Compose(new[] { (Fill: (PPTXDocument.Fill)PPTXDocument.Fill.None, Alpha: 1.0) },
                                                        new[] { new PPTXRenderer.Layer(wideShape, leaving) }, document, size)!)
            using (var inBitmap = PPTXRenderer.Compose(new[] { (Fill: (PPTXDocument.Fill)PPTXDocument.Fill.None, Alpha: 1.0) },
                                                       new[] { new PPTXRenderer.Layer(wideShape, entering) }, document, size)!)
            {
                var leavingOk = Red(outBitmap, 0.25) == 0 && Red(outBitmap, 0.75) == 1;
                var enteringOk = Red(inBitmap, 0.25) == 1 && Red(inBitmap, 0.75) == 0;
                Effect("Ефект виходу маскою: видно те, що за межами відкритого", leavingOk && enteringOk,
                       $"вихід: ліва половина {(Red(outBitmap, 0.25) == 1 ? "є" : "немає")}, права {(Red(outBitmap, 0.75) == 1 ? "є" : "немає")}; вхід: ліва {(Red(inBitmap, 0.25) == 1 ? "є" : "немає")}, права {(Red(inBitmap, 0.75) == 1 ? "є" : "немає")}");
            }
            // Прозорість усієї фігури — одним шаром: червоне на білому при 0,5 дає рожеве (255,128,128).
            using (var faded = PPTXRenderer.Compose(new[] { (Fill: (PPTXDocument.Fill)PPTXDocument.Fill.None, Alpha: 1.0) },
                                                    new[] { new PPTXRenderer.Layer(wideShape, new PPTXShapeState { Opacity = 0.5 }) }, document, size)!)
            {
                var pixel = faded.GetPixel(faded.Width / 2, faded.Height / 2);
                Effect("Прозорість фігури 0,5 дає напівтон", pixel.Red > 240 && Math.Abs(pixel.Green - 128) < 6 && Math.Abs(pixel.Blue - 128) < 6,
                       $"колір середини кадру {pixel.Red},{pixel.Green},{pixel.Blue} (чекали 255,128,128)");
            }
            // Фігура із заливкою й текстом при прозорості 0,5 — шаром навколо фігури (текст не просвічує крізь заливку);
            // заливка поза літерами все одно 255,128,128, а поза фігурою кадр не змінено.
            var texted = wide.Clone();
            texted.Frame = new RectD(0.25, 0.25, 0.5, 0.5);
            texted.Fill = new PPTXDocument.Fill.Solid(new SlideStyle.RGBA(1, 0, 0));
            texted.Paragraphs = new List<PPTXDocument.Paragraph>
            {
                new() { Runs = { new PPTXDocument.Run("ТЕКСТ", 48, true, false, false, new SlideStyle.RGBA(0, 0, 1), null) }, Alignment = "center" },
            };
            using (var withText = PPTXRenderer.Compose(new[] { (Fill: (PPTXDocument.Fill)PPTXDocument.Fill.None, Alpha: 1.0) },
                                                      new[] { new PPTXRenderer.Layer(texted, new PPTXShapeState { Opacity = 0.5 }) }, document, size)!)
            {
                var inFill = withText.GetPixel((int)(withText.Width * 0.28), (int)(withText.Height * 0.28));
                var outside = withText.GetPixel(5, 5);
                Effect("Фігура із заливкою й текстом при прозорості 0,5: шар навколо фігури", inFill.Red > 240 && Math.Abs(inFill.Green - 128) < 6 && outside.Red == 255 && outside.Green == 255,
                       $"заливка {inFill.Red},{inFill.Green},{inFill.Blue} (чекали 255,128,128), поза фігурою {outside.Red},{outside.Green},{outside.Blue} (чекали 255,255,255)");
            }
            // Рух і масштаб: зсув на чверть ширини зсуває червоний прямокутник, масштаб 0,5 стискає його.
            var square = wide.Clone();
            square.Frame = new RectD(0.4, 0.4, 0.2, 0.2);
            square.Fill = new PPTXDocument.Fill.Solid(new SlideStyle.RGBA(1, 0, 0));
            using (var moved = PPTXRenderer.Compose(new[] { (Fill: (PPTXDocument.Fill)PPTXDocument.Fill.None, Alpha: 1.0) },
                                                    new[] { new PPTXRenderer.Layer(square, new PPTXShapeState { Dx = 0.25 }) }, document, size)!)
            using (var scaled = PPTXRenderer.Compose(new[] { (Fill: (PPTXDocument.Fill)PPTXDocument.Fill.None, Alpha: 1.0) },
                                                     new[] { new PPTXRenderer.Layer(square, new PPTXShapeState { ScaleX = 0.5, ScaleY = 0.5 }) }, document, size)!)
            {
                var movedOk = Red(moved, 0.5) == 0 && Red(moved, 0.75) == 1;
                var scaledOk = Red(scaled, 0.5) == 1 && scaled.GetPixel((int)(scaled.Width * 0.43), scaled.Height / 2).Green > 200 && scaled.GetPixel((int)(scaled.Width * 0.57), scaled.Height / 2).Green > 200;
                Effect("Рух і масштаб зсувають і стискають фігуру навколо центру", movedOk && scaledOk,
                       $"після зсуву +0,25: центр {(Red(moved, 0.5) == 1 ? "червоний" : "порожній")}, праворуч {(Red(moved, 0.75) == 1 ? "червоний" : "порожній")}; масштаб 0,5: центр {(Red(scaled, 0.5) == 1 ? "червоний" : "порожній")}");
            }
            // Група: стан групи діє на її дітей, а стан самої фігури в словнику не псується.
            var child = new PPTXDocument.Shape { Id = 10, Frame = new RectD(0, 0, 1, 1), Ancestry = new List<int> { 9 } };
            var groupState = new PPTXPlaybackState();
            groupState.Shapes[9] = new PPTXShapeState { Opacity = 0.5, Dx = 0.1 };
            groupState.Shapes[10] = new PPTXShapeState { Opacity = 0.8 };
            var combined = PPTXRenderer.Combined(groupState, child);
            Effect("Стан групи складається зі станом дитини й не псує його", Math.Abs(combined.Opacity - 0.4) < 1e-9 && Math.Abs(combined.Dx - 0.1) < 1e-9
                   && Math.Abs(groupState.Shapes[10].Opacity - 0.8) < 1e-9 && groupState.Shapes[10].Dx == 0,
                   $"прозорість разом {F(combined.Opacity)} (0,5 × 0,8), у словнику лишилось {F(groupState.Shapes[10].Opacity)}");

            // 9. Вирази й шлях руху.
            var frame = new RectD(0.2, 0.3, 0.6, 0.2);
            double Expr(string text) => PPTXExpression.Evaluate(text, frame);
            Effect("Вирази #ppt_x, #ppt_w рахуються як у PowerPoint",
                   Math.Abs(Expr("#ppt_x") - 0.5) < 1e-9 && Math.Abs(Expr("0-#ppt_w/2") + 0.3) < 1e-9 && Math.Abs(Expr("1+#ppt_w/2") - 1.3) < 1e-9
                   && Math.Abs(Expr("#ppt_y-#ppt_h*0.5") - 0.3) < 1e-9 && Math.Abs(Expr("(1-#ppt_h)/2") - 0.4) < 1e-9,
                   $"#ppt_x={F(Expr("#ppt_x"))}, 0-#ppt_w/2={F(Expr("0-#ppt_w/2"))}, 1+#ppt_w/2={F(Expr("1+#ppt_w/2"))}, #ppt_y-#ppt_h*0.5={F(Expr("#ppt_y-#ppt_h*0.5"))}");

            // 10. Кеш розкодованих картинок: велика картинка стискається до 2560 і розкодовується один раз.
            var pictureFile = Path.Combine(folder, "картинка.pptx");
            using (var big = new SKBitmap(3200, 1800))
            {
                using (var canvas = new SKCanvas(big)) canvas.Clear(new SKColor(10, 120, 200));
                using var image = SKImage.FromBitmap(big);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                var slideXml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:sld xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" "
                    + "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"><p:cSld><p:spTree>"
                    + "<p:pic><p:nvPicPr><p:cNvPr id=\"2\" name=\"Фото\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"rId2\"/></p:blipFill>"
                    + "<p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"12192000\" cy=\"6858000\"/></a:xfrm></p:spPr></p:pic></p:spTree></p:cSld></p:sld>";
                var parts = new (string Name, byte[] Data)[]
                {
                    ("ppt/presentation.xml", Encoding.UTF8.GetBytes("<p:presentation xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"><p:sldIdLst><p:sldId id=\"256\" r:id=\"rId1\"/></p:sldIdLst><p:sldSz cx=\"12192000\" cy=\"6858000\"/></p:presentation>")),
                    ("ppt/_rels/presentation.xml.rels", Encoding.UTF8.GetBytes("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"slide\" Target=\"slides/slide1.xml\"/></Relationships>")),
                    ("ppt/slides/slide1.xml", Encoding.UTF8.GetBytes(slideXml)),
                    ("ppt/slides/_rels/slide1.xml.rels", Encoding.UTF8.GetBytes("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId2\" Type=\"image\" Target=\"../media/photo.png\"/></Relationships>")),
                    ("ppt/media/photo.png", png.ToArray()),
                };
                using (var zip = ZipFile.Open(pictureFile, ZipArchiveMode.Create))
                    foreach (var (entryName, bytes) in parts)
                    {
                        using var entryStream = zip.CreateEntry(entryName).Open();
                        entryStream.Write(bytes);
                    }
            }
            var withPicture = new PPTXDocument(pictureFile);
            var cachedA = withPicture.Image("ppt/media/photo.png");
            var cachedB = withPicture.Image("ppt/media/photo.png");
            Effect("Кеш картинок: велика картинка стиснута до 2560 і розкодована раз",
                   cachedA != null && ReferenceEquals(cachedA, cachedB) && Math.Max(cachedA.Width, cachedA.Height) == 2560 && cachedA.Width * 9 == cachedA.Height * 16,
                   cachedA == null ? "картинка не розкодувалась" : $"{cachedA.Width}×{cachedA.Height}, той самий об'єкт вдруге: {(ReferenceEquals(cachedA, cachedB) ? "так" : "ні")}");
            using (var photo = PPTXRenderer.Image(withPicture.Slides[0], withPicture, new SizeD(320, 180))!)
            {
                var pixel = photo.GetPixel(160, 90);
                Effect("Картинка слайда малюється з кешу", Math.Abs(pixel.Red - 10) < 6 && Math.Abs(pixel.Green - 120) < 6 && Math.Abs(pixel.Blue - 200) < 6,
                       $"колір середини кадру {pixel.Red},{pixel.Green},{pixel.Blue} (чекали 10,120,200)");
            }
            Effect("Відсутня частина архіву — порожньо, а не помилка", withPicture.Image("ppt/media/немає.png") == null && withPicture.MediaData("ppt/media/немає.mp3") == null, "обидва нічого");

            // 11. Швидкі кадри: план кроку й morph складають готові шари й картинки фігур — і виходить той самий кадр.
            CompositorChecks(document);

            // 12. Правила показу з файла: по колу, час слайдів, схований слайд; навігація з ними; кіоск.
            var rules = new PPTXDocument(EffectsFixture.BuildRules(folder));
            var parsed = rules.Show.Loop && rules.Show.UseTimings && !rules.Show.Kiosk && rules.Slides[1].Hidden && !rules.Slides[0].Hidden
                         && rules.Slides.All(slide => slide.Transition.AdvanceAfter is { } after && Math.Abs(after - 0.4) < 1e-9);
            Effect("Правила показу розібрано (по колу, час слайдів, схований слайд)", parsed,
                   $"по колу: {rules.Show.Loop}, час: {rules.Show.UseTimings}, схований другий: {rules.Slides[1].Hidden}, "
                   + $"час слайдів: [{string.Join(", ", rules.Slides.Select(slide => F(slide.Transition.AdvanceAfter ?? -1, "0.0")))}]");
            int? Next(int index, bool loop) => rules.NextShown(index, loop);
            var walk = new List<string>();
            var position = 0;
            for (var turn = 0; turn < 4; turn++) { position = Next(position, true) ?? -1; walk.Add((position + 1).ToString()); if (position < 0) break; }
            var navigation = Next(0, true) == 2 && Next(2, true) == 3 && Next(3, true) == 0 && Next(3, false) == null
                             && rules.PreviousShown(2) == 0 && rules.PreviousShown(0) == null && Next(1, false) == 2;
            var plain = new PPTXDocument(EffectsFixture.BuildAutoAdvance(folder));
            var kioskFile = new PPTXDocument(EffectsFixture.BuildRules(folder, kiosk: true));
            var defaults = !plain.Show.Loop && plain.Show.UseTimings && !plain.Show.Kiosk;
            var kioskOk = kioskFile.Show.Kiosk && kioskFile.Show.Loop && kioskFile.Show.UseTimings;
            Effect("Далі/назад минають схований слайд, по колу — знову перший; кіоск іде сам по колу", navigation && defaults && kioskOk,
                   $"по колу від першого: 1 → {string.Join(" → ", walk)}; з останнього без кола: {(Next(3, false) is { } n ? (n + 1).ToString() : "нічого")}; "
                   + $"назад з третього: {(rules.PreviousShown(2) is { } p ? (p + 1).ToString() : "нічого")}; без presProps — по колу {plain.Show.Loop}, час {plain.Show.UseTimings}; "
                   + $"кіоск з useTimings=\"0\" — по колу {kioskFile.Show.Loop}, час {kioskFile.Show.UseTimings}");
        }
        catch (Exception error)
        {
            Effect("Перевірка ефектів не впала", false, error.ToString().Replace('\n', ' '));
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
        P($"presentation-effects: {effectsOk} з {effectsAll} пунктів ок, помилок {effectsAll - effectsOk}");
    }

    /// План кроку (готові шари, картинки фігур) і план morph проти малювання всього слайда щокадру (як
    /// `compositorChecks` на Mac).
    private static void CompositorChecks(PPTXDocument document)
    {
        var one = document.Slides[0];
        var two = document.Slides[1];
        var three = document.Slides[2];
        var size = new SizeD(1280, 720);
        using var plan = PPTXStepPlan.Make(one, document, size, 0);
        using var fly = PPTXStepPlan.Make(one, document, size, 1);
        if (plan == null || fly == null)
        {
            Effect("План кроку анімації складається", false, "плану немає");
            return;
        }
        static double Diff(SKBitmap? a, SKBitmap? b) => a != null && b != null ? EffectsFixture.PixelDifference(a, b) : 1;

        // Кінець кроку — той самий кадр, що й точне малювання; посередині — та сама поява й виліт.
        var midState = one.Timeline.State(one, 1, (1, 0.25));
        using (var endExact = PPTXRenderer.Image(one, document, size, one.Timeline.State(one, 1)))
        using (var endPlan = plan.Frame(one.Timeline.State(one, 0, (0, 10))))
        using (var midExact = PPTXRenderer.Image(one, document, size, midState))
        using (var midPlan = fly.Frame(midState))
        {
            var endDiff = Diff(endPlan, endExact);
            var midDiff = Diff(midPlan, midExact);
            Effect("Кадр кроку з готових шарів — той самий, що й намальований увесь", endDiff < 0.002 && midDiff < 0.01,
                   $"кінець кроку: різниця {F(endDiff, "0.0000")}, середина вильоту: {F(midDiff, "0.0000")}; картинок фігур {fly.Sprites}, шарів {fly.StillLayers}");
        }

        // На Mac тут звіряються відеокарта й процесор. У Windows кадр складає лише процесор (растр Skia встигає — див.
        // `--section presentation-bench`), тож звіряємо саме складання: готовий кадр, покладений як є, і він же з
        // копією на прозорості 0,5 зверху — той самий кадр.
        using (var whole = PPTXRenderer.Image(one, document, size, midState))
        {
            if (whole == null)
            {
                Effect("Складання готових картинок не псує кадр", false, "кадру немає");
            }
            else
            {
                using var still = SKImage.FromBitmap(whole);
                var bounds = SKRect.Create(0, 0, still.Width, still.Height);
                using var same = PPTXFrameAssembler.Render(new[] { new PPTXFrameOp(still, bounds) }, size);
                using var half = PPTXFrameAssembler.Render(new[] { new PPTXFrameOp(still, bounds), new PPTXFrameOp(still, bounds, 0.5) }, size);
                var a = Diff(same, whole);
                var b = Diff(half, whole);
                Effect("Складання готових картинок не псує кадр (у Windows складає процесор)", a < 0.0001 && b < 0.004,
                       $"кадр як є: різниця {F(a, "0.0000")} ({BenchDifference(same, whole)}); з копією на 0,5: {F(b, "0.0000")}");
            }
        }

        // Morph із готових картинок проти старого (кожна фігура щокадру).
        using (var morphPlan = new PPTXMorphPlan(two, three, document, size))
        using (var planMid = morphPlan.Frame(0.5))
        using (var oldMid = PPTXTransitionRenderer.MorphFrame(two, three, document, 0.5, size))
        {
            var morphDiff = Diff(planMid, oldMid);
            Effect("Morph із готових картинок — той самий кадр", morphDiff < 0.02,
                   $"різниця посередині {F(morphDiff, "0.0000")}; картинок {morphPlan.SpritePieces}, щокадру {morphPlan.LivePairs}");
        }

        // Швидкість: кадр із плану проти всього слайда щокадру (маленький пробний слайд, тож запас невеликий; на
        // справжніх слайдах із фото й тінями — у рази). Медіана з десяти: машина буває завантажена, і поодинокий
        // кадр, якому не дали процесора, не має вирішувати.
        static double Millis(Action work)
        {
            work();
            var times = new List<double>();
            for (var i = 0; i < 10; i++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                work();
                times.Add(clock.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            return times[times.Count / 2];
        }
        var wholeMs = Millis(() => PPTXRenderer.Image(one, document, size, midState)?.Dispose());
        var plannedMs = Millis(() => fly.Frame(midState)?.Dispose());
        Effect("Кадр кроку з плану не довший за 33 мс (30 кадрів на секунду)", plannedMs < 33,
               $"план {F(plannedMs, "0.0")} мс, увесь слайд {F(wholeMs, "0.0")} мс (1280×720, медіана з десяти)");
    }

    /// Справжній файл: перехід, кроки й медіа кожного слайда та серії кадрів (як `slovo-scan --pptx-play`).
    private static void PresentationPlay()
    {
        P("# presentation-play");
        if (Environment.GetEnvironmentVariable("SLOVO_PPTX") is not { Length: > 0 } file)
        {
            P("presentation-play skipped: no SLOVO_PPTX");
            return;
        }
        var wanted = Environment.GetEnvironmentVariable("SLOVO_PLAY_SLIDES") is { Length: > 0 } list
            ? list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet() : null;
        var frames = int.TryParse(Environment.GetEnvironmentVariable("SLOVO_PLAY_FRAMES"), out var asked) ? Math.Max(2, asked) : 5;
        var width = double.TryParse(Environment.GetEnvironmentVariable("SLOVO_PLAY_WIDTH"), out var w) ? w : 960;
        var document = new PPTXDocument(file);
        var output = Environment.GetEnvironmentVariable("SLOVO_CHECK_OUT") is { Length: > 0 } custom ? Path.Combine(custom, "pptx-play") : null;
        if (output != null) Directory.CreateDirectory(output);
        var size = new SizeD(width, Math.Round(width * document.CanvasSize.Height / document.CanvasSize.Width));
        P($"файл: {SwiftPath.LastComponent(file)}, слайдів: {document.Count}");

        void Save(SKBitmap? bitmap, string name)
        {
            if (bitmap == null || output == null) return;
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, name), data.ToArray());
        }
        SKBitmap? Final(PPTXDocument.Slide slide) => PPTXRenderer.Image(slide, document, size, slide.Timeline.State(slide, slide.Timeline.Steps.Count));
        SKBitmap? Start(PPTXDocument.Slide slide) => PPTXRenderer.Image(slide, document, size, slide.Timeline.State(slide, 0));

        for (var index = 0; index < document.Slides.Count; index++)
        {
            var slide = document.Slides[index];
            var number = index + 1;
            var t = slide.Transition;
            var actions = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var step in slide.Timeline.Steps)
                foreach (var behavior in step.Behaviors)
                {
                    var key = behavior.Action switch
                    {
                        PPTXTimeline.Action.Visibility => "видимість",
                        PPTXTimeline.Action.SetOpacity => "прозорість",
                        PPTXTimeline.Action.Effect effect => effect.Mask == null ? "поява/зникнення" : "маска",
                        PPTXTimeline.Action.Property property => "властивість " + property.Name,
                        PPTXTimeline.Action.Scale => "масштаб",
                        PPTXTimeline.Action.Rotate => "поворот",
                        PPTXTimeline.Action.Motion => "шлях",
                        _ => "медіа-команда",
                    };
                    actions[key] = actions.TryGetValue(key, out var known) ? known + 1 : 1;
                }
            var media = slide.Shapes.Where(s => s.Media != null)
                .Select(s => $"{s.Id}:{(s.Media!.Kind == PPTXDocument.Media.MediaKind.Video ? "відео" : "звук")}:{s.Media.Part ?? s.Media.Link ?? "—"}"
                    + (s.Media.Part is { } mediaPart ? $" ({document.MediaData(mediaPart)?.Length.ToString() ?? "дані не дісталися"} байт)" : "")).ToList();
            var line = $"  {number}: перехід {t.Kind.ToString().ToLowerInvariant()} {F(t.Duration)}с";
            if (t.AdvanceAfter is { } after) line += $" авто через {D(after)}с";
            if (!t.AdvanceOnClick) line += " без клацання";
            line += $"; кроків {slide.Timeline.Steps.Count}";
            if (slide.Timeline.Steps.FirstOrDefault()?.Automatic == true) line += " (перший автоматичний)";
            line += $"; приховано до ефекту {slide.Timeline.InitiallyHidden.Count}";
            if (actions.Count > 0) line += "; " + string.Join(", ", actions.Select(a => $"{a.Key}×{a.Value}"));
            if (media.Count > 0) line += "; медіа " + string.Join(" ", media);
            if (slide.Timeline.Media.Count > 0) line += $"; вузлів звуку {slide.Timeline.Media.Count}";
            P(line);
            if (wanted != null && !wanted.Contains(number)) continue;

            // Кадри переходу від попереднього слайда.
            if (index > 0 && !t.IsInstant)
            {
                var previous = document.Slides[index - 1];
                using var from = Final(previous);
                using var to = Start(slide);
                for (var k = 0; k < frames; k++)
                {
                    var p = (double)k / (frames - 1);
                    SKBitmap? image;
                    if (t.Kind == PPTXTransition.TransitionKind.Morph)
                        image = PPTXTransitionRenderer.MorphFrame(previous, slide, document, p, size,
                            previous.Timeline.State(previous, previous.Timeline.Steps.Count), slide.Timeline.State(slide, 0));
                    else if (to != null)
                        image = PPTXTransitionRenderer.Frame(from, to, t, PPTXTransitionRenderer.Eased(p), size);
                    else image = null;
                    Save(image, $"s{number:D2}-trans-{k:D2}.png");
                    image?.Dispose();
                }
            }
            else
            {
                using var image = Start(slide);
                Save(image, $"s{number:D2}-start.png");
            }
            // Кроки анімації.
            for (var stepIndex = 0; stepIndex < slide.Timeline.Steps.Count; stepIndex++)
            {
                var duration = Math.Max(0.05, slide.Timeline.Steps[stepIndex].Duration);
                for (var k = 0; k < frames; k++)
                {
                    var time = duration * k / (frames - 1);
                    using var image = PPTXRenderer.Image(slide, document, size, slide.Timeline.State(slide, stepIndex, (stepIndex, time)));
                    Save(image, $"s{number:D2}-step{stepIndex + 1:D2}-{k:D2}.png");
                }
            }
        }
    }

    /// Скільки мілісекунд іде на кадр у повному розмірі залу: слайд, morph, кадр переходу (як `slovo-scan --pptx-bench`).
    private static void PresentationBench()
    {
        P("# presentation-bench");
        if (Environment.GetEnvironmentVariable("SLOVO_PPTX") is not { Length: > 0 } file)
        {
            P("presentation-bench skipped: no SLOVO_PPTX");
            return;
        }
        var number = int.TryParse(Environment.GetEnvironmentVariable("SLOVO_BENCH_SLIDE"), out var asked) ? asked : 2;
        var height = double.TryParse(Environment.GetEnvironmentVariable("SLOVO_PLAY_WIDTH"), out var h) ? h : 1080;
        var document = new PPTXDocument(file);
        var size = new SizeD(Math.Round(height * document.CanvasSize.Width / document.CanvasSize.Height), height);
        if (number < 1 || number > document.Count) { P("немає такого слайда"); return; }
        var slide = document.Slides[number - 1];
        // Час процесора поруч із часом на годиннику: на завантаженій машині (load 60–100) годинник показує в рази
        // більше, ніж кадр коштує насправді, — потік просто чекає своєї черги.
        void Measure(string label, int count, Action work)
        {
            work();   // перший прогін — розкодування картинок
            var process = System.Diagnostics.Process.GetCurrentProcess();
            var cpuBefore = process.TotalProcessorTime;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < count; i++) work();
            var ms = clock.Elapsed.TotalMilliseconds / count;
            process.Refresh();
            var cpu = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds / count;
            Console.Error.WriteLine($"{label}: {ms:0.0} мс на кадр ({1000 / ms:0} кадр/с), процесора {cpu:0.0} мс");
            P($"{label}: {F(ms, "0.0")} мс на кадр, процесора {F(cpu, "0.0")} мс");
        }
        var output = Environment.GetEnvironmentVariable("SLOVO_BENCH_OUT") is { Length: > 0 } benchOut ? benchOut : null;
        if (output != null) Directory.CreateDirectory(output);
        void Save(SKBitmap? bitmap, string name)
        {
            if (bitmap == null || output == null) return;
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, name), data.ToArray());
        }
        void Line(string text)
        {
            Console.Error.WriteLine(text);
            P(text);
        }
        P($"файл: {SwiftPath.LastComponent(file)}, слайд {number} з {document.Count}, кадр {size.Width:0}×{size.Height:0}");
        Measure($"слайд {number} статичний", 10, () => PPTXRenderer.Image(slide, document, size)?.Dispose());
        // Сам растр Skia: скільки коштує складання — порожній кадр і готова картинка на весь кадр (як є, на 0,5, зі
        // зсувом на півточки). Це те, що на Mac у CoreGraphics коштувало 18–38 мс і змусило складати на відеокарті.
        using (var still = PPTXRenderer.Image(slide, document, size))
        {
            if (still != null)
            {
                using var image = SKImage.FromBitmap(still);
                var bounds = SKRect.Create(0, 0, image.Width, image.Height);
                Measure("Skia: порожній кадр", 20, () => PPTXFrameAssembler.Render(Array.Empty<PPTXFrameOp>(), size)?.Dispose());
                Measure("Skia: картинка на весь кадр", 20, () => PPTXFrameAssembler.Render(new[] { new PPTXFrameOp(image, bounds) }, size)?.Dispose());
                Measure("Skia: картинка на весь кадр, прозорість 0,5", 20,
                        () => PPTXFrameAssembler.Render(new[] { new PPTXFrameOp(image, bounds, 0.5) }, size)?.Dispose());
                Measure("Skia: картинка на весь кадр, зсув на півточки", 20,
                        () => PPTXFrameAssembler.Render(new[] { new PPTXFrameOp(image, bounds, SKMatrix.CreateTranslation(0.5f, 0.5f)) }, size)?.Dispose());
            }
        }
        // Кроки анімації: старий шлях (увесь слайд щокадру) проти плану (готові шари й картинки фігур).
        for (var index = 0; index < Math.Min(slide.Timeline.Steps.Count, 3); index++)
        {
            var step = slide.Timeline.Steps[index];
            var middle = slide.Timeline.State(slide, index, (index, step.Duration / 2));
            Measure($"крок {index + 1}: увесь слайд щокадру", 10, () => PPTXRenderer.Image(slide, document, size, middle)?.Dispose());
            var built = System.Diagnostics.Stopwatch.StartNew();
            using var plan = PPTXStepPlan.Make(slide, document, size, index);
            if (plan == null) continue;
            var buildMs = built.Elapsed.TotalMilliseconds;
            Measure($"крок {index + 1}: план (готується {buildMs:0} мс; картинок {plan.Sprites}, щокадру {plan.LiveShapes}, шарів {plan.StillLayers})", 20,
                    () => plan.Frame(middle)?.Dispose());
            var end = slide.Timeline.State(slide, index, (index, step.Duration + 1));
            using (var planEnd = plan.Frame(end))
            using (var exact = PPTXRenderer.Image(slide, document, size, slide.Timeline.State(slide, index + 1)))
                Line($"  кінець кроку: план проти точного — {BenchDifference(planEnd, exact)}");
            var early = slide.Timeline.State(slide, index, (index, step.Duration * 0.3));
            using (var planEarly = plan.Frame(early))
            using (var exactEarly = PPTXRenderer.Image(slide, document, size, early))
            {
                Line($"  30 % кроку: план проти точного — {BenchDifference(planEarly, exactEarly)}");
                Save(planEarly, $"step{index + 1}-plan.png");
                Save(exactEarly, $"step{index + 1}-old.png");
            }
        }
        if (number > 1)
        {
            var previous = document.Slides[number - 2];
            Measure($"morph {number - 1}→{number}: увесь кадр щокадру", 10, () => PPTXTransitionRenderer.MorphFrame(previous, slide, document, 0.5, size)?.Dispose());
            var built = System.Diagnostics.Stopwatch.StartNew();
            using var morph = new PPTXMorphPlan(previous, slide, document, size);
            var buildMs = built.Elapsed.TotalMilliseconds;
            Measure($"morph: план (готується {buildMs:0} мс; картинок {morph.SpritePieces}, щокадру пар {morph.LivePairs})", 20,
                    () => morph.Frame(0.5)?.Dispose());
            Measure("morph: з них — шматки, що малюються щокадру (без складання)", 20,
                    () => { foreach (var op in morph.Ops(0.5)) if (op.Owned) op.Image.Dispose(); });
            foreach (var t in new[] { 0.25, 0.5, 0.75 })
            {
                using var planned = morph.Frame(t);
                using var old = PPTXTransitionRenderer.MorphFrame(previous, slide, document, t, size);
                Line($"  morph {t * 100:0} %: план проти старого — {BenchDifference(planned, old)}");
                if (Math.Abs(t - 0.5) < 0.01)
                {
                    Save(planned, $"morph-new-{number}.png");
                    Save(old, $"morph-old-{number}.png");
                }
            }
            using var a = PPTXRenderer.Image(previous, document, size);
            using var b = PPTXRenderer.Image(slide, document, size);
            if (a != null && b != null)
                Measure("push (готові кадри)", 10, () => PPTXTransitionRenderer.Frame(a, b, new PPTXTransition { Kind = PPTXTransition.TransitionKind.Push, Duration = 1 }, 0.5, size)?.Dispose());
        }
    }

    /// Наскільки два кадри різні: середня різниця каналів і частка пікселів, що відрізняються більше ніж на 8 з 255
    /// (як `benchDifference` у slovo-scan).
    private static string BenchDifference(SKBitmap? a, SKBitmap? b)
    {
        if (a == null || b == null || a.Width != b.Width || a.Height != b.Height) return "немає кадру";
        var x = a.GetPixelSpan();
        var y = b.GetPixelSpan();
        long sum = 0, off = 0;
        var pixels = a.Width * a.Height;
        for (var i = 0; i < pixels * 4; i += 4)
        {
            var d = Math.Max(Math.Abs(x[i] - y[i]), Math.Max(Math.Abs(x[i + 1] - y[i + 1]), Math.Abs(x[i + 2] - y[i + 2])));
            sum += d;
            if (d > 8) off++;
        }
        return $"середня різниця {F((double)sum / pixels)}, пікселів >8: {F(off * 100.0 / pixels)} %";
    }
}
