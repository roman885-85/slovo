#!/usr/bin/python3
# -*- coding: utf-8 -*-
"""Пробна презентація з таблицями, діаграмами й SmartArt — для перевірки «Слова» на Mac, Windows і Android.

Файл збирається вручну (без python-pptx): XML такий, як його пише PowerPoint — із `tableStyles.xml`,
`ppt/charts/chartN.xml` (кеш значень `c:numCache`/`c:strCache`, без вбудованої книги Excel) і
`ppt/diagrams/{data,layout,quickStyle,colors,drawing}N.xml` (SmartArt із запасною картинкою `dsp:drawing`).
Слайди (16:9, 12192000 × 6858000):

  1. таблиця зі стилем «Medium Style 2 – Accent 1» (шапка, смуги, об'єднана клітинка gridSpan);
  2. таблиця без стилю: свої заливки, межі `lnL/lnR/lnT/lnB`, rowSpan, текст по центру/знизу;
  3. стовпчаста діаграма (кластер, 3 ряди, заголовок, легенда знизу, сітка, підписи значень);
  4. лінійна діаграма з маркерами (2 ряди, легенда праворуч) + складена гістограма (без spPr — кольори теми);
  5. кругова діаграма (кольори часток `c:dPt`, відсотки, легенда праворуч);
  6. SmartArt «процес» (3 заокруглені блоки й 2 стрілки), знімок у `drawing1.xml`;
  7. SmartArt без знімка (лише модель даних) — малюється запасним рядом блоків;
  8. таблиця й діаграма в групі (`grpSp`) із масштабом, плюс горизонтальна смугова діаграма.

    Scripts/make-graphics-pptx.py <куди>.pptx
"""
import os
import sys
import zipfile

REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
NS_A = "http://schemas.openxmlformats.org/drawingml/2006/main"
NS_P = "http://schemas.openxmlformats.org/presentationml/2006/main"
NS_C = "http://schemas.openxmlformats.org/drawingml/2006/chart"
NS_DGM = "http://schemas.openxmlformats.org/drawingml/2006/diagram"
NS_DSP = "http://schemas.microsoft.com/office/drawing/2008/diagram"
XML = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n'

CONTENT_TYPES_HEAD = XML + '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'

THEME = XML + """<a:theme xmlns:a="%(a)s" name="Office Theme"><a:themeElements>
<a:clrScheme name="Office"><a:dk1><a:sysClr val="windowText" lastClr="000000"/></a:dk1><a:lt1><a:sysClr val="window" lastClr="FFFFFF"/></a:lt1>
<a:dk2><a:srgbClr val="44546A"/></a:dk2><a:lt2><a:srgbClr val="E7E6E6"/></a:lt2>
<a:accent1><a:srgbClr val="4472C4"/></a:accent1><a:accent2><a:srgbClr val="ED7D31"/></a:accent2><a:accent3><a:srgbClr val="A5A5A5"/></a:accent3>
<a:accent4><a:srgbClr val="FFC000"/></a:accent4><a:accent5><a:srgbClr val="5B9BD5"/></a:accent5><a:accent6><a:srgbClr val="70AD47"/></a:accent6>
<a:hlink><a:srgbClr val="0563C1"/></a:hlink><a:folHlink><a:srgbClr val="954F72"/></a:folHlink></a:clrScheme>
<a:fontScheme name="Office"><a:majorFont><a:latin typeface="Helvetica Neue"/><a:ea typeface=""/><a:cs typeface=""/></a:majorFont>
<a:minorFont><a:latin typeface="Helvetica Neue"/><a:ea typeface=""/><a:cs typeface=""/></a:minorFont></a:fontScheme>
<a:fmtScheme name="Office"><a:fillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:fillStyleLst>
<a:lnStyleLst><a:ln w="6350"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="12700"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="19050"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln></a:lnStyleLst>
<a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle></a:effectStyleLst>
<a:bgFillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:bgFillStyleLst></a:fmtScheme>
</a:themeElements></a:theme>""" % {"a": NS_A}

# Стиль таблиці, як його записує PowerPoint, коли ним користуються.
STYLE_ID = "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}"


def _ln(w):
    return '<a:ln w="%d" cmpd="sng"><a:solidFill><a:schemeClr val="lt1"/></a:solidFill></a:ln>' % w


TABLE_STYLES = XML + """<a:tblStyleLst xmlns:a="%(a)s" def="%(id)s"><a:tblStyle styleId="%(id)s" styleName="Medium Style 2 - Accent 1">
<a:wholeTbl><a:tcTxStyle><a:fontRef idx="minor"><a:prstClr val="black"/></a:fontRef><a:schemeClr val="dk1"/></a:tcTxStyle>
<a:tcStyle><a:tcBdr><a:left>%(l12)s</a:left><a:right>%(l12)s</a:right><a:top>%(l12)s</a:top><a:bottom>%(l12)s</a:bottom><a:insideH>%(l12)s</a:insideH><a:insideV>%(l12)s</a:insideV></a:tcBdr>
<a:fill><a:solidFill><a:schemeClr val="accent1"><a:tint val="20000"/></a:schemeClr></a:solidFill></a:fill></a:tcStyle></a:wholeTbl>
<a:band1H><a:tcStyle><a:tcBdr/><a:fill><a:solidFill><a:schemeClr val="accent1"><a:tint val="40000"/></a:schemeClr></a:solidFill></a:fill></a:tcStyle></a:band1H>
<a:band2H><a:tcStyle><a:tcBdr/></a:tcStyle></a:band2H>
<a:band1V><a:tcStyle><a:tcBdr/><a:fill><a:solidFill><a:schemeClr val="accent1"><a:tint val="40000"/></a:schemeClr></a:solidFill></a:fill></a:tcStyle></a:band1V>
<a:band2V><a:tcStyle><a:tcBdr/></a:tcStyle></a:band2V>
<a:lastCol><a:tcTxStyle b="on"><a:fontRef idx="minor"><a:prstClr val="black"/></a:fontRef><a:schemeClr val="lt1"/></a:tcTxStyle><a:tcStyle><a:tcBdr/><a:fill><a:solidFill><a:schemeClr val="accent1"/></a:solidFill></a:fill></a:tcStyle></a:lastCol>
<a:firstCol><a:tcTxStyle b="on"><a:fontRef idx="minor"><a:prstClr val="black"/></a:fontRef><a:schemeClr val="lt1"/></a:tcTxStyle><a:tcStyle><a:tcBdr/><a:fill><a:solidFill><a:schemeClr val="accent1"/></a:solidFill></a:fill></a:tcStyle></a:firstCol>
<a:lastRow><a:tcTxStyle b="on"><a:fontRef idx="minor"><a:prstClr val="black"/></a:fontRef><a:schemeClr val="lt1"/></a:tcTxStyle><a:tcStyle><a:tcBdr><a:top>%(l38)s</a:top></a:tcBdr><a:fill><a:solidFill><a:schemeClr val="accent1"/></a:solidFill></a:fill></a:tcStyle></a:lastRow>
<a:firstRow><a:tcTxStyle b="on"><a:fontRef idx="minor"><a:prstClr val="black"/></a:fontRef><a:schemeClr val="lt1"/></a:tcTxStyle><a:tcStyle><a:tcBdr><a:bottom>%(l38)s</a:bottom></a:tcBdr><a:fill><a:solidFill><a:schemeClr val="accent1"/></a:solidFill></a:fill></a:tcStyle></a:firstRow>
</a:tblStyle></a:tblStyleLst>""" % {"a": NS_A, "id": STYLE_ID, "l12": _ln(12700), "l38": _ln(38100)}

MASTER = XML + """<p:sldMaster xmlns:a="%(a)s" xmlns:r="%(r)s" xmlns:p="%(p)s"><p:cSld><p:bg><p:bgPr><a:solidFill><a:schemeClr val="bg1"/></a:solidFill><a:effectLst/></p:bgPr></p:bg>
<p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/></p:spTree></p:cSld>
<p:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/>
<p:sldLayoutIdLst><p:sldLayoutId id="2147483649" r:id="rId1"/></p:sldLayoutIdLst></p:sldMaster>""" % {"a": NS_A, "r": REL, "p": NS_P}

LAYOUT = XML + """<p:sldLayout xmlns:a="%(a)s" xmlns:r="%(r)s" xmlns:p="%(p)s" type="blank"><p:cSld name="Blank">
<p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/></p:spTree></p:cSld></p:sldLayout>""" % {"a": NS_A, "r": REL, "p": NS_P}

SLIDE_HEAD = (XML + '<p:sld xmlns:a="%s" xmlns:r="%s" xmlns:p="%s" xmlns:c="%s" xmlns:dgm="%s"><p:cSld><p:spTree>'
              '<p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>') % (NS_A, REL, NS_P, NS_C, NS_DGM)
SLIDE_TAIL = "</p:spTree></p:cSld></p:sld>"

W, H = 12192000, 6858000


def esc(text):
    return text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")


def title(ident, text):
    return ('<p:sp><p:nvSpPr><p:cNvPr id="%d" name="Заголовок %d"/><p:cNvSpPr txBox="1"/><p:nvPr/></p:nvSpPr><p:spPr>'
            '<a:xfrm><a:off x="609600" y="228600"/><a:ext cx="10972800" cy="640080"/></a:xfrm><a:prstGeom prst="rect"/><a:noFill/></p:spPr>'
            '<p:txBody><a:bodyPr anchor="ctr"/><a:lstStyle/><a:p><a:r><a:rPr lang="uk-UA" sz="2800" b="1"/><a:t>%s</a:t></a:r></a:p></p:txBody></p:sp>'
            % (ident, ident, esc(text)))


def run(text, sz=None, b=None, color=None):
    attrs = ' lang="uk-UA"' + (' sz="%d"' % sz if sz else "") + (' b="1"' if b else "")
    inner = '<a:solidFill><a:srgbClr val="%s"/></a:solidFill>' % color if color else ""
    return '<a:r><a:rPr%s>%s</a:rPr><a:t>%s</a:t></a:r>' % (attrs, inner, esc(text))


# ---------- таблиці ----------

def cell(text, sz=1800, attrs="", pr="", algn=None, bold=False, color=None):
    ppr = '<a:pPr algn="%s"/>' % algn if algn else ""
    body = ('<a:txBody><a:bodyPr/><a:lstStyle/><a:p>%s%s</a:p></a:txBody>' % (ppr, run(text, sz, bold, color))) if text is not None else \
           '<a:txBody><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang="uk-UA"/></a:p></a:txBody>'
    return '<a:tc%s>%s<a:tcPr%s</a:tc>' % (attrs, body, pr if pr else "/>")


def table_frame(ident, name, x, y, cols, rows, flags, style=None):
    grid = "".join('<a:gridCol w="%d"/>' % w for w in cols)
    trs = "".join('<a:tr h="%d">%s</a:tr>' % (h, "".join(cells)) for h, cells in rows)
    style_xml = '<a:tableStyleId>%s</a:tableStyleId>' % style if style else ""
    return ('<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="%d" name="%s"/><p:cNvGraphicFramePr><a:graphicFrameLocks noGrp="1"/></p:cNvGraphicFramePr><p:nvPr/></p:nvGraphicFramePr>'
            '<p:xfrm><a:off x="%d" y="%d"/><a:ext cx="%d" cy="%d"/></p:xfrm><a:graphic><a:graphicData uri="%s/table">'
            '<a:tbl><a:tblPr %s>%s</a:tblPr><a:tblGrid>%s</a:tblGrid>%s</a:tbl></a:graphicData></a:graphic></p:graphicFrame>'
            % (ident, name, x, y, sum(cols), sum(h for h, _ in rows), NS_A, flags, style_xml, grid, trs))


def slide_table_styled():
    cols = [3000000, 2600000, 2600000, 2600000]
    rows = [
        (640000, [cell("Служіння", 2000, ' gridSpan="2"'), cell(None, 2000, ' hMerge="1"'), cell("Час", 2000), cell("Місце", 2000)]),
        (600000, [cell("Недільне зібрання"), cell("Молитва"), cell("10:00"), cell("Велика зала")]),
        (600000, [cell("Молодіжне"), cell("Спів"), cell("17:00"), cell("Мала зала")]),
        (600000, [cell("Біблійна школа"), cell("Вивчення"), cell("11:30"), cell("Клас 2")]),
        (600000, [cell("Недільна школа"), cell("Діти"), cell("10:00"), cell("Клас 1")]),
    ]
    frame = table_frame(2, "Таблиця 1", 914400, 1300000, cols, rows, 'firstRow="1" bandRow="1"', STYLE_ID)
    return SLIDE_HEAD + title(3, "Таблиця зі стилем PowerPoint") + frame + SLIDE_TAIL


def slide_table_custom():
    cols = [2400000, 2400000, 2400000, 2400000]
    red = '<a:solidFill><a:srgbClr val="C00000"/></a:solidFill>'
    ln = lambda tag, color, w: '<a:%s w="%d" cap="flat" cmpd="sng" algn="ctr"><a:solidFill><a:srgbClr val="%s"/></a:solidFill><a:prstDash val="solid"/></a:%s>' % (tag, w, color, tag)
    border = ln("lnL", "000000", 19050) + ln("lnR", "000000", 19050) + ln("lnT", "000000", 19050) + ln("lnB", "000000", 19050)
    def pr(fill, anchor=None, extra=""):
        a = ' anchor="%s"' % anchor if anchor else ""
        return '%s>%s%s</a:tcPr>' % (a, border + extra, fill)
    yellow = '<a:solidFill><a:srgbClr val="FFE699"/></a:solidFill>'
    green = '<a:solidFill><a:srgbClr val="C5E0B3"/></a:solidFill>'
    blue = '<a:solidFill><a:srgbClr val="9DC3E6"/></a:solidFill>'
    rows = [
        (700000, [cell("Підсумок", 2400, ' gridSpan="4"', pr(red, "ctr"), "ctr", True, "FFFFFF"), cell(None, 2400, ' hMerge="1"'), cell(None, 2400, ' hMerge="1"'), cell(None, 2400, ' hMerge="1"')]),
        (800000, [cell("Ряд A", 2000, ' rowSpan="2"', pr(yellow, "ctr"), "ctr", True), cell("1", 2000, "", pr(green, "ctr"), "ctr"), cell("2", 2000, "", pr(green, "b"), "r"), cell("3", 2000, "", pr(blue, "t"), "l")]),
        (800000, [cell(None, 2000, ' vMerge="1"'), cell("4", 2000, "", pr(blue, "ctr"), "ctr"), cell("5", 2000, "", pr(blue, "ctr"), "ctr"), cell("6", 2000, "", pr(green, "ctr"), "ctr")]),
        (800000, [cell("Ряд B", 2000, "", pr(yellow, "ctr"), "ctr", True), cell("Курсив", 1800, "", pr("<a:noFill/>", "ctr"), "ctr"), cell("Текст довший, ніж клітинка", 1400, "", pr(green), "l"), cell("%", 2000, "", pr(blue, "ctr"), "ctr", False, "7030A0")]),
    ]
    frame = table_frame(2, "Таблиця 2", 1600000, 1400000, cols, rows, 'firstRow="1"')
    return SLIDE_HEAD + title(3, "Таблиця без стилю: заливки, межі, об'єднання") + frame + SLIDE_TAIL


# ---------- діаграми ----------

def chart_frame(ident, name, x, y, cx, cy, rid):
    return ('<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="%d" name="%s"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>'
            '<p:xfrm><a:off x="%d" y="%d"/><a:ext cx="%d" cy="%d"/></p:xfrm><a:graphic><a:graphicData uri="%s">'
            '<c:chart r:id="%s"/></a:graphicData></a:graphic></p:graphicFrame>' % (ident, name, x, y, cx, cy, NS_C, rid))


def str_cache(ref, items):
    pts = "".join('<c:pt idx="%d"><c:v>%s</c:v></c:pt>' % (i, esc(t)) for i, t in enumerate(items))
    return '<c:strRef><c:f>%s</c:f><c:strCache><c:ptCount val="%d"/>%s</c:strCache></c:strRef>' % (ref, len(items), pts)


def num_cache(ref, items, fmt="General"):
    pts = "".join('<c:pt idx="%d"><c:v>%s</c:v></c:pt>' % (i, repr(v)) for i, v in enumerate(items) if v is not None)
    return ('<c:numRef><c:f>%s</c:f><c:numCache><c:formatCode>%s</c:formatCode><c:ptCount val="%d"/>%s</c:numCache></c:numRef>'
            % (ref, fmt, len(items), pts))


def solid(color):
    if len(color) == 6 and all(ch in "0123456789ABCDEFabcdef" for ch in color):
        return '<a:solidFill><a:srgbClr val="%s"/></a:solidFill>' % color
    return '<a:solidFill><a:schemeClr val="%s"/></a:solidFill>' % color


def txpr(sz, color="595959", bold=False, rot=None):
    r = ' rot="%d" vert="horz"' % rot if rot is not None else ""
    return ('<c:txPr><a:bodyPr%s/><a:lstStyle/><a:p><a:pPr><a:defRPr sz="%d" b="%d">%s<a:latin typeface="+mn-lt"/></a:defRPr></a:pPr>'
            '<a:endParaRPr lang="uk-UA"/></a:p></c:txPr>' % (r, sz, 1 if bold else 0, solid(color)))


def ser_xml(idx, name, cats, vals, fill=None, line=None, extra="", marker=None, labels=None, dpt="", fmt="General", smooth=None):
    col = chr(ord("B") + idx)
    sp = ""
    if fill or line:
        sp = "<c:spPr>%s%s</c:spPr>" % (solid(fill) if fill else "<a:noFill/>",
                                       ('<a:ln w="%d" cap="rnd">%s<a:round/></a:ln>' % (line[1], solid(line[0]))) if line else "")
    mk = ""
    if marker is not None:
        if marker == "none":
            mk = '<c:marker><c:symbol val="none"/></c:marker>'
        else:
            mcol = fill or (line[0] if line else "4472C4")
            mk = '<c:marker><c:symbol val="%s"/><c:size val="8"/><c:spPr>%s<a:ln w="9525">%s</a:ln></c:spPr></c:marker>' % (marker, solid(mcol), solid(mcol))
    return ('<c:ser><c:idx val="%d"/><c:order val="%d"/><c:tx>%s</c:tx>%s%s%s%s%s<c:cat>%s</c:cat><c:val>%s</c:val>%s</c:ser>'
            % (idx, idx, str_cache("Лист1!$%s$1" % col, [name]), sp, extra, mk, dpt, labels or "",
               str_cache("Лист1!$A$2:$A$%d" % (len(cats) + 1), cats), num_cache("Лист1!$%s$2:$%s$%d" % (col, col, len(vals) + 1), vals, fmt),
               ('<c:smooth val="%d"/>' % smooth) if smooth is not None else ""))


def d_lbls(show_val=1, show_pct=0, pos=None, sz=1200, color="404040", fmt=None):
    f = '<c:numFmt formatCode="%s" sourceLinked="0"/>' % fmt if fmt else ""
    p = '<c:dLblPos val="%s"/>' % pos if pos else ""
    return ('<c:dLbls>%s<c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr>%s%s<c:showLegendKey val="0"/><c:showVal val="%d"/>'
            '<c:showCatName val="0"/><c:showSerName val="0"/><c:showPercent val="%d"/><c:showBubbleSize val="0"/></c:dLbls>'
            % (f, txpr(sz, color), p, show_val, show_pct))


def axes(cat_pos="b", val_pos="l", grid=True, val_fmt="General", sz=1200, val_title=None, cat_id=111, val_id=222, cross_between="between", max_=None, min_=None):
    scaling = '<c:scaling><c:orientation val="minMax"/>%s%s</c:scaling>' % (('<c:max val="%s"/>' % max_) if max_ is not None else "", ('<c:min val="%s"/>' % min_) if min_ is not None else "")
    grid_xml = '<c:majorGridlines><c:spPr><a:ln w="9525" cap="flat" cmpd="sng" algn="ctr"><a:solidFill><a:srgbClr val="D9D9D9"/></a:solidFill><a:round/></a:ln></c:spPr></c:majorGridlines>' if grid else ""
    vt = ""
    if val_title:
        vt = ('<c:title><c:tx><c:rich><a:bodyPr rot="-5400000" vert="horz"/><a:lstStyle/><a:p><a:pPr><a:defRPr sz="%d" b="0"/></a:pPr>'
              '<a:r><a:rPr lang="uk-UA" sz="%d" b="0"/><a:t>%s</a:t></a:r></a:p></c:rich></c:tx><c:overlay val="0"/></c:title>' % (sz, sz, esc(val_title)))
    cat = ('<c:catAx><c:axId val="%d"/><c:scaling><c:orientation val="minMax"/></c:scaling><c:delete val="0"/><c:axPos val="%s"/>'
           '<c:numFmt formatCode="General" sourceLinked="1"/><c:majorTickMark val="none"/><c:minorTickMark val="none"/><c:tickLblPos val="nextTo"/>'
           '<c:spPr><a:ln w="9525" cap="flat" cmpd="sng" algn="ctr"><a:solidFill><a:srgbClr val="D9D9D9"/></a:solidFill><a:round/></a:ln></c:spPr>%s'
           '<c:crossAx val="%d"/><c:crosses val="autoZero"/><c:auto val="1"/><c:lblAlgn val="ctr"/><c:lblOffset val="100"/><c:noMultiLvlLbl val="0"/></c:catAx>'
           % (cat_id, cat_pos, txpr(sz), val_id))
    val = ('<c:valAx><c:axId val="%d"/>%s<c:delete val="0"/><c:axPos val="%s"/>%s%s'
           '<c:numFmt formatCode="%s" sourceLinked="0"/><c:majorTickMark val="none"/><c:minorTickMark val="none"/><c:tickLblPos val="nextTo"/>'
           '<c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr>%s<c:crossAx val="%d"/><c:crosses val="autoZero"/><c:crossBetween val="%s"/></c:valAx>'
           % (val_id, scaling, val_pos, grid_xml, vt, val_fmt, txpr(sz), cat_id, cross_between))
    return cat + val


def chart_space(plot, title_text=None, legend=None, legend_sz=1200, sz=1200, auto_title_deleted=True, title_sz=1800, bare=False):
    t = ""
    if title_text:
        t = ('<c:title><c:tx><c:rich><a:bodyPr rot="0" spcFirstLastPara="1" vertOverflow="ellipsis" vert="horz" wrap="square" anchor="ctr" anchorCtr="1"/><a:lstStyle/>'
             '<a:p><a:pPr><a:defRPr sz="%d" b="0"/></a:pPr><a:r><a:rPr lang="uk-UA" sz="%d" b="0">%s</a:rPr><a:t>%s</a:t></a:r></a:p></c:rich></c:tx><c:overlay val="0"/></c:title>'
             % (title_sz, title_sz, solid("595959"), esc(title_text)))
    leg = ""
    if legend:
        leg = '<c:legend><c:legendPos val="%s"/><c:overlay val="0"/>%s</c:legend>' % (legend, txpr(legend_sz))
    atd = '<c:autoTitleDeleted val="%d"/>' % (1 if auto_title_deleted and not title_text else 0)
    tail = "" if bare else '<c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr>' + txpr(sz)
    return (XML + '<c:chartSpace xmlns:c="%s" xmlns:a="%s" xmlns:r="%s"><c:roundedCorners val="0"/><c:chart>%s%s<c:plotArea><c:layout/>%s'
            '<c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr></c:plotArea>%s<c:plotVisOnly val="1"/><c:dispBlanksAs val="gap"/></c:chart>%s</c:chartSpace>'
            % (NS_C, NS_A, REL, t, atd, plot, leg, tail))


CATS = ["Січень", "Лютий", "Березень", "Квітень"]


def chart_bar():
    plot = ('<c:barChart><c:barDir val="col"/><c:grouping val="clustered"/><c:varyColors val="0"/>'
            + ser_xml(0, "Присутні", CATS, [120, 135, 150, 165], "4472C4", extra='<c:invertIfNegative val="0"/>', labels=d_lbls(pos="outEnd"))
            + ser_xml(1, "Нові", CATS, [8, 12, 5, 15], "ED7D31", extra='<c:invertIfNegative val="0"/>', labels=d_lbls(pos="outEnd"))
            + ser_xml(2, "Діти", CATS, [40, 45, 55, 50], "A5A5A5", extra='<c:invertIfNegative val="0"/>', labels=d_lbls(pos="outEnd"))
            + '<c:gapWidth val="219"/><c:overlap val="-27"/><c:axId val="111"/><c:axId val="222"/></c:barChart>'
            + axes())
    return chart_space(plot, "Відвідуваність за місяцями", "b")


def chart_line():
    plot = ('<c:lineChart><c:grouping val="standard"/><c:varyColors val="0"/>'
            + ser_xml(0, "Пожертви, тис.", CATS, [10.5, 12.0, 9.5, 14.25], None, ("4472C4", 28575), marker="circle", smooth=0)
            + ser_xml(1, "Витрати, тис.", CATS, [8.0, 9.5, 11.0, 10.0], None, ("ED7D31", 28575), marker="diamond", smooth=0)
            + '<c:marker val="1"/><c:axId val="111"/><c:axId val="222"/></c:lineChart>'
            + axes(val_fmt="0.0", val_title="тис. грн"))
    return chart_space(plot, None, "r")


def chart_stacked():
    # ряди без spPr: PowerPoint бере кольори теми (accent1, accent2, accent3)
    plot = ('<c:barChart><c:barDir val="col"/><c:grouping val="stacked"/><c:varyColors val="0"/>'
            + ser_xml(0, "Ряд 1", ["А", "Б", "В"], [4.3, 2.5, 3.5])
            + ser_xml(1, "Ряд 2", ["А", "Б", "В"], [2.4, 4.4, 1.8])
            + ser_xml(2, "Ряд 3", ["А", "Б", "В"], [2.0, 2.0, 3.0])
            + '<c:gapWidth val="150"/><c:overlap val="100"/><c:axId val="111"/><c:axId val="222"/></c:barChart>'
            + axes(grid=False, sz=1000))
    return chart_space(plot, None, "t", sz=1000, legend_sz=1000)


def chart_pie():
    colors = ["4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5"]
    dpt = "".join('<c:dPt><c:idx val="%d"/><c:bubble3D val="0"/><c:spPr>%s<a:ln w="19050">%s</a:ln></c:spPr></c:dPt>' % (i, solid(c), solid("FFFFFF")) for i, c in enumerate(colors))
    cats = ["Десятина", "Пожертви", "Місії", "Діти", "Інше"]
    plot = ('<c:pieChart><c:varyColors val="1"/>'
            + ser_xml(0, "Надходження", cats, [45, 25, 15, 10, 5], dpt=dpt, labels=d_lbls(0, 1, "inEnd", 1400, "FFFFFF"))
            + '<c:firstSliceAng val="0"/></c:pieChart>')
    return chart_space(plot, "Структура надходжень", "r")


def chart_bar_horizontal():
    plot = ('<c:barChart><c:barDir val="bar"/><c:grouping val="clustered"/><c:varyColors val="0"/>'
            + ser_xml(0, "Годин", ["Спів", "Проповідь", "Молитва"], [35, 50, 25], "70AD47", extra='<c:invertIfNegative val="0"/>', labels=d_lbls(pos="outEnd", sz=1000))
            + '<c:gapWidth val="100"/><c:axId val="111"/><c:axId val="222"/></c:barChart>'
            + axes(cat_pos="l", val_pos="b", sz=1000))
    return chart_space(plot, None, None, sz=1000)


def slide_chart(ident_title, text, rid, x=609600, y=1000000, cx=10972800, cy=5600000):
    return SLIDE_HEAD + title(3, text) + chart_frame(2, ident_title, x, y, cx, cy, rid) + SLIDE_TAIL


def slide_charts_two():
    return (SLIDE_HEAD + title(3, "Лінія з маркерами і складена гістограма")
            + chart_frame(2, "Діаграма 1", 400000, 1100000, 6000000, 5300000, "rId2")
            + chart_frame(4, "Діаграма 2", 6600000, 1100000, 5200000, 5300000, "rId3") + SLIDE_TAIL)


# ---------- SmartArt ----------

def dsp_sp(ident, x, y, cx, cy, prst, fill, text, rot=0, txx=None, line="FFFFFF", sz=2400, fontclr="lt1", adj=""):
    tx = ""
    if text is not None:
        tx = ('<dsp:txBody><a:bodyPr spcFirstLastPara="0" vert="horz" wrap="square" lIns="76200" tIns="76200" rIns="76200" bIns="76200" numCol="1" spcCol="1270" anchor="ctr" anchorCtr="0"><a:noAutofit/></a:bodyPr><a:lstStyle/>'
              '<a:p><a:pPr marL="0" lvl="0" indent="0" algn="ctr" defTabSz="%d"><a:lnSpc><a:spcPct val="90000"/></a:lnSpc><a:spcBef><a:spcPct val="0"/></a:spcBef><a:spcAft><a:spcPct val="35000"/></a:spcAft><a:buNone/></a:pPr>'
              '<a:r><a:rPr lang="uk-UA" sz="%d" kern="1200"/><a:t>%s</a:t></a:r></a:p></dsp:txBody>' % (sz * 4, sz, esc(text)))
        if txx:
            tx += '<dsp:txXfrm><a:off x="%d" y="%d"/><a:ext cx="%d" cy="%d"/></dsp:txXfrm>' % txx
        else:
            tx += '<dsp:txXfrm><a:off x="%d" y="%d"/><a:ext cx="%d" cy="%d"/></dsp:txXfrm>' % (x, y, cx, cy)
    rot_attr = ' rot="%d"' % rot if rot else ""
    ln = '<a:ln w="12700" cap="flat" cmpd="sng" algn="ctr"><a:solidFill><a:schemeClr val="%s"><a:hueOff val="0"/><a:satOff val="0"/><a:lumOff val="0"/><a:alphaOff val="0"/></a:schemeClr></a:solidFill><a:prstDash val="solid"/><a:miter lim="800000"/></a:ln>' % "lt1"
    return ('<dsp:sp modelId="{0000000%d-0000-0000-0000-000000000000}"><dsp:nvSpPr><dsp:cNvPr id="0" name=""/><dsp:cNvSpPr/></dsp:nvSpPr>'
            '<dsp:spPr><a:xfrm%s><a:off x="%d" y="%d"/><a:ext cx="%d" cy="%d"/></a:xfrm><a:prstGeom prst="%s"><a:avLst>%s</a:avLst></a:prstGeom>'
            '<a:solidFill><a:schemeClr val="%s"><a:hueOff val="0"/><a:satOff val="0"/><a:lumOff val="0"/><a:alphaOff val="0"/></a:schemeClr></a:solidFill>%s</dsp:spPr>'
            '<dsp:style><a:lnRef idx="2"><a:scrgbClr r="0" g="0" b="0"/></a:lnRef><a:fillRef idx="1"><a:scrgbClr r="0" g="0" b="0"/></a:fillRef>'
            '<a:effectRef idx="0"><a:scrgbClr r="0" g="0" b="0"/></a:effectRef><a:fontRef idx="minor"><a:schemeClr val="%s"/></a:fontRef></dsp:style>%s</dsp:sp>'
            % (ident, rot_attr, x, y, cx, cy, prst, adj, fill, ln if line else "", fontclr, tx))


def diagram_drawing():
    # три заокруглені блоки й дві стрілки між ними; поле малюнка 10972800 × 3200000 (від рамки кадру)
    bw, bh, gap = 2800000, 1800000, 1186400
    y = 700000
    parts = []
    for i, (name, fill) in enumerate([("Слухати", "accent1"), ("Вірити", "accent2"), ("Жити", "accent6")]):
        x = i * (bw + gap)
        parts.append(dsp_sp(i * 2 + 1, x, y, bw, bh, "roundRect", fill, name, adj='<a:gd name="adj" fmla="val 10000"/>'))
        if i < 2:
            parts.append(dsp_sp(i * 2 + 2, x + bw + 190000, y + 560000, gap - 380000, 680000, "rightArrow", "accent3", None, adj='<a:gd name="adj1" fmla="val 60000"/><a:gd name="adj2" fmla="val 50000"/>'))
    return (XML + '<dsp:drawing xmlns:dgm="%s" xmlns:dsp="%s" xmlns:a="%s"><dsp:spTree><dsp:nvGrpSpPr><dsp:cNvPr id="0" name=""/><dsp:cNvGrpSpPr/></dsp:nvGrpSpPr><dsp:grpSpPr/>%s</dsp:spTree></dsp:drawing>'
            % (NS_DGM, NS_DSP, NS_A, "".join(parts)))


def diagram_data(drawing_rid=None, items=("Слухати", "Вірити", "Жити")):
    pts = ['<dgm:pt modelId="{00000000-0000-0000-0000-000000000000}" type="doc"><dgm:prSet loTypeId="urn:microsoft.com/office/officeart/2005/8/layout/process1" loCatId="process" qsTypeId="urn:microsoft.com/office/officeart/2005/8/quickstyle/simple1" qsCatId="simple" csTypeId="urn:microsoft.com/office/officeart/2005/8/colors/accent1_2" csCatId="accent1" phldr="0"/><dgm:spPr/><dgm:t><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang="uk-UA"/></a:p></dgm:t></dgm:pt>']
    for i, t in enumerate(items, 1):
        pts.append('<dgm:pt modelId="{1000000%d-0000-0000-0000-000000000000}"><dgm:prSet phldrT="[Text]"/><dgm:spPr/><dgm:t><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang="uk-UA" dirty="0"/><a:t>%s</a:t></a:r></a:p></dgm:t></dgm:pt>' % (i, esc(t)))
    ext = ""
    if drawing_rid:
        ext = '<dgm:extLst><a:ext uri="http://schemas.microsoft.com/office/drawing/2008/diagram"><dsp:dataModelExt xmlns:dsp="%s" relId="%s" minVer="http://schemas.openxmlformats.org/drawingml/2006/diagram"/></a:ext></dgm:extLst>' % (NS_DSP, drawing_rid)
    cxns = "".join('<dgm:cxn modelId="{2000000%d-0000-0000-0000-000000000000}" srcId="{00000000-0000-0000-0000-000000000000}" destId="{1000000%d-0000-0000-0000-000000000000}" srcOrd="%d" destOrd="0"/>' % (i, i, i - 1) for i in range(1, len(items) + 1))
    return (XML + '<dgm:dataModel xmlns:dgm="%s" xmlns:a="%s"><dgm:ptLst>%s</dgm:ptLst><dgm:cxnLst>%s</dgm:cxnLst><dgm:bg/><dgm:whole/>%s</dgm:dataModel>'
            % (NS_DGM, NS_A, "".join(pts), cxns, ext))


def diagram_frame(ident, name, x, y, cx, cy, ids):
    return ('<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="%d" name="%s"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>'
            '<p:xfrm><a:off x="%d" y="%d"/><a:ext cx="%d" cy="%d"/></p:xfrm><a:graphic><a:graphicData uri="%s">'
            '<dgm:relIds r:dm="%s" r:lo="%s" r:qs="%s" r:cs="%s"/></a:graphicData></a:graphic></p:graphicFrame>' % ((ident, name, x, y, cx, cy, NS_DGM) + tuple(ids)))


LAYOUT_DEF = XML + '<dgm:layoutDef xmlns:dgm="%s" xmlns:a="%s" uniqueId="urn:microsoft.com/office/officeart/2005/8/layout/process1"><dgm:title val=""/><dgm:desc val=""/><dgm:catLst><dgm:cat type="process" pri="1000"/></dgm:catLst><dgm:layoutNode name="Name0"/></dgm:layoutDef>' % (NS_DGM, NS_A)
QS_DEF = XML + '<dgm:styleDef xmlns:dgm="%s" xmlns:a="%s" uniqueId="urn:microsoft.com/office/officeart/2005/8/quickstyle/simple1"><dgm:title val=""/><dgm:desc val=""/><dgm:catLst><dgm:cat type="simple" pri="10100"/></dgm:catLst></dgm:styleDef>' % (NS_DGM, NS_A)
CS_DEF = XML + '<dgm:colorsDef xmlns:dgm="%s" xmlns:a="%s" uniqueId="urn:microsoft.com/office/officeart/2005/8/colors/accent1_2"><dgm:title val=""/><dgm:desc val=""/><dgm:catLst><dgm:cat type="accent1" pri="11200"/></dgm:catLst></dgm:colorsDef>' % (NS_DGM, NS_A)


def slide_smartart():
    return SLIDE_HEAD + title(3, "SmartArt «Процес» (зі знімком)") + diagram_frame(2, "Схема 1", 609600, 1500000, 10972800, 3200000, ["rId2", "rId3", "rId4", "rId5"]) + SLIDE_TAIL


def slide_smartart_bare():
    return SLIDE_HEAD + title(3, "SmartArt без знімка") + diagram_frame(2, "Схема 2", 609600, 1500000, 10972800, 3200000, ["rId2", "rId3", "rId4", "rId5"]) + SLIDE_TAIL


def slide_group():
    cols = [1500000, 1500000]
    rows = [(500000, [cell("Ліво", 1600), cell("Право", 1600)]), (500000, [cell("1", 1600), cell("2", 1600)]), (500000, [cell("3", 1600), cell("4", 1600)])]
    tbl = table_frame(5, "Таблиця в групі", 500000, 500000, cols, rows, 'firstRow="1" bandRow="1"', STYLE_ID)
    ch = chart_frame(6, "Діаграма в групі", 3700000, 400000, 4200000, 3000000, "rId2")
    # група: свої координати 0…8400000 × 0…3600000 → на слайді 3000000,1400000 розміром 8400000 × 3600000, але стиснута на 70 %
    grp = ('<p:grpSp><p:nvGrpSpPr><p:cNvPr id="4" name="Група"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x="609600" y="1400000"/><a:ext cx="7400000" cy="3200000"/>'
           '<a:chOff x="0" y="0"/><a:chExt cx="8400000" cy="3600000"/></a:xfrm></p:grpSpPr>%s%s</p:grpSp>' % (tbl, ch))
    horizontal = chart_frame(7, "Смуги", 8200000, 1400000, 3500000, 3200000, "rId3")
    return SLIDE_HEAD + title(3, "Група з таблицею й діаграмою (масштаб 88 %)") + grp + horizontal + SLIDE_TAIL


def rels(items):
    return XML + '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">%s</Relationships>' % "".join(
        '<Relationship Id="%s" Type="%s" Target="%s"/>' % (i, t, target) for i, t, target in items)


def build(out):
    slides = [
        (slide_table_styled(), []),
        (slide_table_custom(), []),
        (slide_chart("Діаграма", "Стовпчаста діаграма", "rId2"), [("rId2", "chart", "../charts/chart1.xml")]),
        (slide_charts_two(), [("rId2", "chart", "../charts/chart2.xml"), ("rId3", "chart", "../charts/chart3.xml")]),
        (slide_chart("Діаграма", "Кругова діаграма", "rId2", 2400000, 1000000, 7400000, 5600000), [("rId2", "chart", "../charts/chart4.xml")]),
        (slide_smartart(), [("rId2", "diagramData", "../diagrams/data1.xml"), ("rId3", "diagramLayout", "../diagrams/layout1.xml"),
                            ("rId4", "diagramQuickStyle", "../diagrams/quickStyle1.xml"), ("rId5", "diagramColors", "../diagrams/colors1.xml"),
                            ("rId6", "http://schemas.microsoft.com/office/2007/relationships/diagramDrawing", "../diagrams/drawing1.xml")]),
        (slide_smartart_bare(), [("rId2", "diagramData", "../diagrams/data2.xml"), ("rId3", "diagramLayout", "../diagrams/layout1.xml"),
                                 ("rId4", "diagramQuickStyle", "../diagrams/quickStyle1.xml"), ("rId5", "diagramColors", "../diagrams/colors1.xml")]),
        (slide_group(), [("rId2", "chart", "../charts/chart5.xml"), ("rId3", "chart", "../charts/chart6.xml")]),
    ]
    charts = {1: chart_bar(), 2: chart_line(), 3: chart_stacked(), 4: chart_pie(), 5: chart_bar(), 6: chart_bar_horizontal()}
    rel_types = {"chart": REL + "/chart", "diagramData": REL + "/diagramData", "diagramLayout": REL + "/diagramLayout",
                 "diagramQuickStyle": REL + "/diagramQuickStyle", "diagramColors": REL + "/diagramColors"}
    ct = CONTENT_TYPES_HEAD + ('<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/>'
          '<Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/>'
          '<Override PartName="/ppt/slideMasters/slideMaster1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml"/>'
          '<Override PartName="/ppt/slideLayouts/slideLayout1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml"/>'
          '<Override PartName="/ppt/theme/theme1.xml" ContentType="application/vnd.openxmlformats-officedocument.theme+xml"/>'
          '<Override PartName="/ppt/tableStyles.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.tableStyles+xml"/>')
    for n in range(1, len(slides) + 1):
        ct += '<Override PartName="/ppt/slides/slide%d.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/>' % n
    for n in charts:
        ct += '<Override PartName="/ppt/charts/chart%d.xml" ContentType="application/vnd.openxmlformats-officedocument.drawingml.chart+xml"/>' % n
    ct += "</Types>"
    sld_ids = "".join('<p:sldId id="%d" r:id="rId%d"/>' % (255 + n, n + 1) for n in range(1, len(slides) + 1))
    presentation = (XML + '<p:presentation xmlns:a="%s" xmlns:r="%s" xmlns:p="%s"><p:sldMasterIdLst><p:sldMasterId id="2147483648" r:id="rId1"/></p:sldMasterIdLst>'
                    '<p:sldIdLst>%s</p:sldIdLst><p:sldSz cx="%d" cy="%d"/><p:notesSz cx="6858000" cy="9144000"/></p:presentation>' % (NS_A, REL, NS_P, sld_ids, W, H))
    pres_rels = rels([("rId1", REL + "/slideMaster", "slideMasters/slideMaster1.xml")]
                     + [("rId%d" % (n + 1), REL + "/slide", "slides/slide%d.xml" % n) for n in range(1, len(slides) + 1)]
                     + [("rId%d" % (len(slides) + 2), REL + "/theme", "theme/theme1.xml"), ("rId%d" % (len(slides) + 3), REL + "/tableStyles", "tableStyles.xml")])
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("[Content_Types].xml", ct)
        z.writestr("_rels/.rels", rels([("rId1", REL + "/officeDocument", "ppt/presentation.xml")]))
        z.writestr("ppt/presentation.xml", presentation)
        z.writestr("ppt/_rels/presentation.xml.rels", pres_rels)
        z.writestr("ppt/theme/theme1.xml", THEME)
        z.writestr("ppt/tableStyles.xml", TABLE_STYLES)
        z.writestr("ppt/slideMasters/slideMaster1.xml", MASTER)
        z.writestr("ppt/slideMasters/_rels/slideMaster1.xml.rels", rels([("rId1", REL + "/slideLayout", "../slideLayouts/slideLayout1.xml"), ("rId2", REL + "/theme", "../theme/theme1.xml")]))
        z.writestr("ppt/slideLayouts/slideLayout1.xml", LAYOUT)
        z.writestr("ppt/slideLayouts/_rels/slideLayout1.xml.rels", rels([("rId1", REL + "/slideMaster", "../slideMasters/slideMaster1.xml")]))
        for n, (xml, rl) in enumerate(slides, 1):
            z.writestr("ppt/slides/slide%d.xml" % n, xml)
            items = [("rId1", REL + "/slideLayout", "../slideLayouts/slideLayout1.xml")]
            for rid, kind, target in rl:
                items.append((rid, rel_types.get(kind, kind), target))
            z.writestr("ppt/slides/_rels/slide%d.xml.rels" % n, rels(items))
        for n, xml in charts.items():
            z.writestr("ppt/charts/chart%d.xml" % n, xml)
        z.writestr("ppt/diagrams/data1.xml", diagram_data("rId6"))
        z.writestr("ppt/diagrams/data2.xml", diagram_data(None, ("Один", "Два", "Три", "Чотири")))
        z.writestr("ppt/diagrams/layout1.xml", LAYOUT_DEF)
        z.writestr("ppt/diagrams/quickStyle1.xml", QS_DEF)
        z.writestr("ppt/diagrams/colors1.xml", CS_DEF)
        z.writestr("ppt/diagrams/drawing1.xml", diagram_drawing())


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    build(sys.argv[1])
    print("готово: %s (%d байт)" % (sys.argv[1], os.path.getsize(sys.argv[1])))
