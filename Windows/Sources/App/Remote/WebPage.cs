// =============================================================================
//  WebPage.cs — пульт у браузері: сторінка, яку віддає сама програма
// =============================================================================
//  Та сама сторінка, що в «Слова» на Mac (RemoteWebPage.swift), байт у байт:
//  вкладки програми, зал з указкою й наближенням, План та Історія, кнопки залу.
//  Говорить тим самим каналом, що телефон і планшет (`/api/…`). Жодних
//  сторонніх бібліотек і звернень в інтернет.
// =============================================================================

namespace Slovo.App;

public static class WebPage
{
    public const string Html = """
<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Слово — пульт у браузері</title>
<style>
:root { --bg:#101418; --panel:#16202c; --head:#1e2a3a; --line:#26303c; --text:#f2f4f7; --dim:#9aa4b2; --accent:#4c8dff; --current:#24344a; --danger:#ff6b6b; }
* { box-sizing:border-box; }
html, body { margin:0; height:100%; background:var(--bg); color:var(--text); font:15px/1.35 -apple-system, "Segoe UI", Roboto, sans-serif; }
body { display:flex; flex-direction:column; }
button { font:inherit; color:var(--text); background:#3a4250; border:0; border-radius:6px; padding:8px 12px; cursor:pointer; }
button:hover { background:#4a5364; }
button.on { color:var(--accent); }
button.big { font-size:18px; padding:14px 8px; flex:1; margin:4px; }
input, select, textarea { font:inherit; color:var(--text); background:#0c1117; border:1px solid var(--line); border-radius:6px; padding:7px 9px; }
textarea { width:100%; resize:vertical; }
header { display:flex; align-items:center; gap:10px; background:var(--head); padding:6px 12px; }
header #status { flex:1; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
nav { display:flex; background:var(--panel); }
nav button { flex:1; background:transparent; border-radius:0; padding:10px 4px; }
nav button.chosen { color:var(--accent); }
main { flex:1; display:grid; grid-template-columns:4fr 5fr 3fr; min-height:0; }
section { display:flex; flex-direction:column; min-height:0; padding:8px; }
#center { background:#0b0e12; }
.list { flex:1; overflow:auto; margin:0; padding:0; list-style:none; }
.list li { padding:9px 10px; border-bottom:1px solid var(--line); cursor:pointer; }
.list li:hover { background:#1b2533; }
.list li.current { background:var(--current); }
.list li small { display:block; color:var(--dim); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.row { display:flex; gap:6px; align-items:center; margin-bottom:6px; flex-wrap:wrap; }
.row > .grow { flex:1; min-width:120px; }
.note { color:var(--dim); font-size:13px; margin:4px 0; }
.grid { flex:1; overflow:auto; display:grid; grid-template-columns:repeat(auto-fill, minmax(150px, 1fr)); gap:6px; align-content:start; }
.grid div { cursor:pointer; padding:3px; border-radius:6px; }
.grid div.current { background:var(--current); }
.grid img { width:100%; aspect-ratio:16/9; object-fit:contain; background:#000; display:block; }
.grid span { font-size:12px; display:block; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.chapters { flex:1; overflow:auto; display:grid; grid-template-columns:repeat(auto-fill, minmax(52px, 1fr)); gap:6px; align-content:start; }
.panel { display:none; flex:1; flex-direction:column; min-height:0; }
.panel.shown { display:flex; }
#hallBox { position:relative; flex:1; background:#000; margin-top:4px; min-height:160px; }
#hall { position:absolute; inset:0; width:100%; height:100%; touch-action:none; cursor:crosshair; }
#zoomBack { position:absolute; top:8px; right:8px; z-index:3; font-size:17px; padding:10px 14px; background:#2f6fd6; color:#fff; }
/* Підказки (власник: «в веб версии почти ничего не понятно и не удобно»). */
.hint { color:var(--dim); font-size:13px; margin:2px 0 6px; line-height:1.35; }
body.no-hints .hint, body.view-only .hint { display:none; }
#hintsButton.on { color:var(--accent); }
#planTools { display:grid; grid-template-columns:1fr 1fr; gap:4px; margin-top:6px; }
#planTools button { padding:8px 6px; }
#tip { position:fixed; z-index:30; max-width:320px; background:#1e2a3a; border:1px solid var(--accent); color:var(--text); border-radius:8px; padding:8px 12px; font-size:14px; pointer-events:none; }
#tip[hidden] { display:none; }
section { min-width:0; }
#footHint { padding:0 12px; margin:4px 0 0; }
#hallNote { position:absolute; left:0; right:0; top:45%; text-align:center; color:var(--dim); font-size:18px; pointer-events:none; }
#hallCaption { font-weight:bold; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
#liveText { padding-top:6px; max-height:5.5em; overflow:hidden; white-space:pre-line; }
#previewText { color:var(--dim); font-size:13px; max-height:2.8em; overflow:hidden; }
#hallHead { display:flex; align-items:center; gap:8px; }
#hallHead #hallCaption { flex:1; }
#viewButton { padding:3px 10px; font-size:13px; }
#viewPanel { display:flex; flex-wrap:wrap; gap:10px; align-items:center; margin-top:6px; padding:8px; border:1px solid var(--line); border-radius:8px; background:var(--head); font-size:14px; }
#viewPanel[hidden] { display:none; }
/* Мій перегляд: текстовий слайд у своєму оформленні поверх картинки залу. */
/* Посередині — автоматичними полями, а не justify-content:center: у того
   довгий текст вилазив угору за край і не прокручувався — початку куплета
   не було видно зовсім (0.87). Поля «auto» стискаються до нуля, коли тексту
   більше, ніж місця, і тоді він прокручується від першого рядка. */
#personal { position:absolute; inset:0; display:none; flex-direction:column; align-items:center; justify-content:flex-start; overflow:auto; padding:16px 24px; text-align:center; white-space:pre-line; line-height:1.3; }
#personal > :first-child { margin-top:auto; }
#personal > :last-child { margin-bottom:auto; }
#personal .ref { font-size:.6em; margin-bottom:.4em; }
footer { display:flex; padding:4px; }
#black.on { color:var(--danger); }
.verse b { color:var(--accent); margin-right:6px; }
#pinBox { position:fixed; inset:0; background:rgba(0,0,0,.6); display:none; align-items:center; justify-content:center; }
#pinBox.shown { display:flex; }
#pinBox div { background:var(--head); padding:20px; border-radius:10px; display:flex; flex-direction:column; gap:10px; min-width:280px; }
/* «Лише перегляд»: тільки зал — без вкладок, списків і кнопок. */
body.view-only #tabs, body.view-only #left, body.view-only #right, body.view-only footer,
body.view-only #zoomOff { display:none; }
body.view-only main { grid-template-columns:1fr; }
#androidBox { position:fixed; inset:0; background:rgba(0,0,0,.6); display:none; align-items:center; justify-content:center; padding:12px; }
#androidBox.shown { display:flex; }
#androidBox > div { background:var(--head); padding:20px; border-radius:10px; max-width:560px; width:100%; display:flex; flex-direction:column; gap:12px; }
.app { display:flex; gap:12px; align-items:center; }
.app > div { flex:1; }
.app a { color:var(--text); background:#3a4250; border-radius:6px; padding:10px 14px; text-decoration:none; white-space:nowrap; }
.app a.off { opacity:.45; pointer-events:none; }
@media (max-width: 900px) {
  main { grid-template-columns:1fr; grid-auto-rows:minmax(300px, auto); overflow:auto; }
  #center { order:-1; }
  /* Вкладки на вузькому екрані — у два ряди, а не під прокруткою:
     сховане за краєм власник назвав недопустимим. */
  #tabs { flex-wrap:wrap; }
  #tabs button { flex:1 0 25%; padding:10px 6px; }
  .wide { display:none; }
  /* Шапка на телефоні: стан — окремим рядком, кнопки під ним. Із кнопкою мови
     в один ряд стан стискався до однієї літери. */
  header { flex-wrap:wrap; row-gap:6px; }
  header #status { flex:1 0 100%; }
  header button { flex:1 0 auto; }
  /* Шість кнопок залу в ряд на телефоні не вміщаються — два ряди по три. */
  footer { flex-wrap:wrap; }
  footer .big { flex:1 0 30%; }
}
</style>
</head>
<body>
<header>
  <span id="status">Підключаюся…</span>
  <button id="hintsButton" title="Показати чи сховати підказки на сторінці">Підказки</button>
  <button id="androidButton" title="Встановити «Пульт Слова» чи «Планшет Слова» на телефон або планшет з Android"><span class="wide">Програми для </span>Android</button>
  <button id="pinButton" title="Увести пароль, якщо його задано в програмі (Параметри → Remote API)">Пароль</button>
  <button id="langButton" title="Мова сторінки: українська чи англійська">English</button>
</header>
<nav id="tabs"></nav>
<main>
  <section id="left">
    <!-- Біблія -->
    <div class="panel" id="p-bible">
      <div class="row"><input id="searchText" class="grow" placeholder="Пошук за словами"><button id="searchGo" title="Знайти вірші за словами">Знайти</button></div>
      <div class="hint">Клацніть вірш — він у передпоказі (з Shift — кілька підряд). Подвійне клацання — одразу в зал.</div>
      <div id="searchBox" class="panel">
        <div class="row"><span id="searchNote" class="note grow"></span><button id="searchClose">До книг</button></div>
        <ul class="list" id="searchList"></ul>
      </div>
      <div id="bibleBox" class="panel shown">
        <div class="row"><button id="bibleBack">‹</button><b id="biblePath" class="grow"></b><select id="translation"></select></div>
        <div id="bibleNote" class="note"></div>
        <ul class="list" id="bibleList"></ul>
        <div class="chapters" id="chapterGrid" style="display:none"></div>
        <div class="row" id="bibleActions" style="display:none"><button id="bibleShow" class="big">Показати в залі</button><button id="bibleClear">Скинути</button></div>
      </div>
    </div>
    <!-- Пісні -->
    <div class="panel" id="p-songs">
      <div class="row"><select id="songBook" class="grow" title="Пісенник"></select><input id="songFilter" class="grow" placeholder="Номер або слова назви"></div>
      <div class="hint">Клацніть пісню, потім частину внизу — вона одразу в залі.</div>
      <ul class="list" id="songList"></ul>
      <div class="note">Частини пісні — клацання виводить у зал</div>
      <div class="row" id="parts"></div>
    </div>
    <!-- Презентація -->
    <div class="panel" id="p-presentation">
      <div class="row"><label><button id="fileButton" title="Відкрити в програмі PDF чи PowerPoint з цього пристрою">Файл з комп'ютера…</button></label><input type="file" id="fileInput" accept=".pdf,.pptx,.ppsx,.potx,.pptm,.ppsm" hidden></div>
      <div class="hint">Клацніть слайд — він у залі. «Файл з комп'ютера…» відкриває PDF чи PowerPoint.</div>
      <div class="row" id="decks"></div>
      <div class="note" id="pageNote"></div>
      <div class="grid" id="pageGrid"></div>
    </div>
    <!-- Медіа -->
    <div class="panel" id="p-media">
      <div class="row"><button id="mBegin" title="Перемотати на початок">⏮ Спочатку</button><button id="mPlay" title="Грати або поставити на паузу">▶ Грати</button><button id="mStop" title="Зупинити">⏹ Стоп</button><span id="mTime" class="grow note"></span></div>
      <input type="range" id="mSeek" min="0" max="1000" value="0">
      <div class="row"><span>Гучність</span><input type="range" id="mVolume" min="0" max="100" class="grow"></div>
      <div class="row"><button id="mMute" title="Вимкнути чи увімкнути звук">Без звуку</button><button id="mScreen" title="Показувати відео в залі чи ні">На екран</button><button id="mRepeat" title="Повторювати файл по колу">Повтор</button></div>
      <div class="hint">Файли плеєра додають у програмі. Клацніть файл — він грає; «На екран» — показувати відео в залі.</div>
      <ul class="list" id="mediaList"></ul>
    </div>
    <!-- Зображення -->
    <div class="panel" id="p-pictures">
      <div class="row"><button id="photoButton" title="Надіслати в програму фото з цього пристрою">Фото з комп'ютера…</button><input type="file" id="photoInput" accept="image/*" multiple hidden></div>
      <div class="hint">Клацніть картинку — вона в залі. «Фото з комп'ютера…» додає нові.</div>
      <div class="note" id="picturesNote"></div>
      <div class="grid" id="pictureGrid"></div>
    </div>
    <!-- Екран -->
    <div class="panel" id="p-screen">
      <div class="row"><button id="screenReload" title="Оновити список моніторів і вікон">Оновити</button><button id="screenStop" title="Зупинити показ екрана">Зупинити показ</button></div>
      <div class="hint">Клацніть монітор чи вікно — зал покаже його наживо.</div>
      <div class="note" id="screenNote"></div>
      <ul class="list" id="screenList"></ul>
    </div>
    <!-- Текст -->
    <div class="panel" id="p-text">
      <input id="textTitle" placeholder="Заголовок (необов'язково)" style="margin-bottom:6px">
      <textarea id="textBody" rows="10" placeholder="Текст оголошення"></textarea>
      <div class="row" style="margin-top:6px"><button id="textPreview" title="Показати текст лише в передпоказі">У передпоказ</button><button id="textShow" title="Вивести текст у зал">Показати в залі</button></div>
      <div class="hint">Наберіть оголошення. «У передпоказ» — лише для вас, «Показати в залі» — на стіну.</div>
      <div class="row"><button id="textPrev">◀</button><span id="textPages" class="note"></span><button id="textNext">▶</button></div>
    </div>
  </section>

  <section id="center">
    <div id="hallHead"><div id="hallCaption">Зал</div><button id="viewButton" title="Як показувати зал на цьому екрані: картинкою чи крупним текстом">Мій перегляд</button></div>
    <div id="viewPanel" hidden>
      <label><input type="checkbox" id="viewText"> Текстом — зручно читати</label>
      <select id="viewTheme"><option value="dark">Темне</option><option value="light">Світле</option><option value="sepia">Сепія</option></select>
      <label>Розмір <input type="range" id="viewSize" min="14" max="80"></label>
      <span class="note">Картинки й презентації завжди видно такими, як на стіні</span>
    </div>
    <div id="hallBox"><canvas id="hall"></canvas><div id="hallNote"></div><div id="personal"></div><button id="zoomBack" hidden title="Прибрати наближення — зал знову цілий">↺ Вихідний вигляд</button></div>
    <div class="hint">Ведіть по залу з натиснутою кнопкою миші чи пальцем — указка на стіні. Колесо миші чи два пальці — наближення.</div>
    <div id="liveText"></div>
    <div id="previewText"></div>
  </section>

  <section id="right">
    <nav><button id="tabPlan" class="chosen" title="План служіння: клацніть пункт — він у залі">План</button><button id="tabHistory" title="Історія: усе, що вже було в залі">Історія</button></nav>
    <div id="sideNote" class="note"></div>
    <ul class="list" id="sideList"></ul>
    <div id="planTools">
      <button id="planAdd" title="Додати в План те, що зараз вибрано ліворуч">＋ Додати вибране</button><button id="sideRemove" title="Прибрати вибраний пункт">✕ Прибрати</button>
      <button id="planUp" title="Посунути вибраний пункт вище">↑ Вище</button><button id="planDown" title="Посунути вибраний пункт нижче">↓ Нижче</button>
    </div>
    <div class="hint">Клацніть пункт — він одразу в залі. Потім «↑ Вище», «↓ Нижче» чи «✕ Прибрати» — для нього.</div>
  </section>
</main>
<div class="hint" id="footHint">«Назад» / «Далі» — сусідній вірш, куплет чи слайд · «Показати» — передпоказ у зал · «Сховати» — прибрати слайд · «Чорний екран» — затемнити зал</div>
<footer>
  <button class="big" data-command="prev" title="Попередній вірш, куплет чи слайд">◀ Назад</button>
  <button class="big" data-command="next" title="Наступний вірш, куплет чи слайд">Далі ▶</button>
  <button class="big" data-command="show" title="Вивести в зал те, що в передпоказі">Показати</button>
  <button class="big" data-command="hide" title="Прибрати слайд із залу — фон лишається">Сховати</button>
  <button class="big" data-command="black" id="black" title="Затемнити зал повністю; ще раз — повернути">Чорний екран</button>
  <button class="big" data-command="blank" title="Порожній слайд: фон без тексту">Порожній</button>
</footer>
<div id="tip" hidden></div>
<div id="pinBox"><div>
  <b>Програма просить пароль</b>
  <span class="note">Той, що в Параметри → Remote API → «Пульт у браузері».</span>
  <input id="pinInput" inputmode="numeric" autocomplete="off">
  <button id="pinSave">Підключитися</button>
</div></div>

<div id="androidBox"><div>
  <b>Програми «Слова» для Android</b>
  <span class="note" id="androidNote"></span>
  <div id="androidList"></div>
  <button id="androidClose">Закрити</button>
</div></div>

<script>
"use strict";
// Пульт «Слова» у браузері: той самий канал, що в телефона й планшета,
// і та сама раскладка, що в планшета. Сторінку віддає сама програма, тож
// усі запити — на свою ж адресу.

// Мова сторінки. Власник: «переключаемый английский интерфейс»; «если
// текущая локализация не русская и не украинская, то английский». Вибір
// кнопкою браузер пам'ятає; поки не вибирали — за мовою браузера.
let lang = "";
try { lang = localStorage.getItem("slovo-lang") || ""; } catch (e) {}
if (lang !== "uk" && lang !== "en") {
  const first = ((navigator.languages && navigator.languages[0]) || navigator.language || "").toLowerCase();
  lang = first.startsWith("uk") || first.startsWith("ru") ? "uk" : "en";
}
const L = (uk, en) => lang === "en" ? en : uk;
const EN = {
  "Слово — пульт у браузері": "Slovo — browser remote",
  "Підключаюся…": "Connecting…",
  "Показати чи сховати підказки на сторінці": "Show or hide the hints on the page",
  "Підказки": "Hints",
  "Встановити «Пульт Слова» чи «Планшет Слова» на телефон або планшет з Android": "Install Slovo Remote or Slovo Tablet on an Android phone or tablet",
  "Програми для": "Apps for",
  "Увести пароль, якщо його задано в програмі (Параметри → Remote API)": "Enter the password if one is set in the program (Settings → Remote API)",
  "Пароль": "Password",
  "Пошук за словами": "Search by words",
  "Знайти вірші за словами": "Find verses by words",
  "Знайти": "Find",
  "Клацніть вірш — він у передпоказі (з Shift — кілька підряд). Подвійне клацання — одразу в зал.": "Click a verse to preview it (Shift selects several). Double-click shows it in the hall.",
  "До книг": "Back to books",
  "Показати в залі": "Show in hall",
  "Скинути": "Clear",
  "Пісенник": "Songbook",
  "Номер або слова назви": "Number or title words",
  "Клацніть пісню, потім частину внизу — вона одразу в залі.": "Click a song, then a part below — it goes straight to the hall.",
  "Частини пісні — клацання виводить у зал": "Song parts — a click shows it in the hall",
  "Відкрити в програмі PDF чи PowerPoint з цього пристрою": "Open a PDF or PowerPoint file from this device in the program",
  "Файл з комп'ютера…": "File from this device…",
  "Клацніть слайд — він у залі. «Файл з комп'ютера…» відкриває PDF чи PowerPoint.": "Click a slide to show it in the hall. “File from this device…” opens a PDF or PowerPoint.",
  "Перемотати на початок": "Rewind to the start",
  "⏮ Спочатку": "⏮ Start",
  "Грати або поставити на паузу": "Play or pause",
  "▶ Грати": "▶ Play",
  "Зупинити": "Stop",
  "⏹ Стоп": "⏹ Stop",
  "Гучність": "Volume",
  "Вимкнути чи увімкнути звук": "Mute or unmute",
  "Без звуку": "Mute",
  "Показувати відео в залі чи ні": "Show the video in the hall or not",
  "На екран": "To screen",
  "Повторювати файл по колу": "Repeat the file",
  "Повтор": "Repeat",
  "Файли плеєра додають у програмі. Клацніть файл — він грає; «На екран» — показувати відео в залі.": "Player files are added in the program. Click a file to play it; “To screen” shows the video in the hall.",
  "Надіслати в програму фото з цього пристрою": "Send photos from this device to the program",
  "Фото з комп'ютера…": "Photos from this device…",
  "Клацніть картинку — вона в залі. «Фото з комп'ютера…» додає нові.": "Click a picture to show it in the hall. “Photos from this device…” adds new ones.",
  "Оновити список моніторів і вікон": "Refresh the list of monitors and windows",
  "Оновити": "Refresh",
  "Зупинити показ екрана": "Stop showing the screen",
  "Зупинити показ": "Stop showing",
  "Клацніть монітор чи вікно — зал покаже його наживо.": "Click a monitor or window — the hall shows it live.",
  "Заголовок (необов'язково)": "Title (optional)",
  "Текст оголошення": "Announcement text",
  "Показати текст лише в передпоказі": "Show the text in the preview only",
  "У передпоказ": "To preview",
  "Вивести текст у зал": "Show the text in the hall",
  "Наберіть оголошення. «У передпоказ» — лише для вас, «Показати в залі» — на стіну.": "Type an announcement. “To preview” is for you only, “Show in hall” puts it on the wall.",
  "Зал": "Hall",
  "Як показувати зал на цьому екрані: картинкою чи крупним текстом": "How to show the hall on this screen: as a picture or as large text",
  "Мій перегляд": "My view",
  "Текстом — зручно читати": "As text — easy to read",
  "Темне": "Dark",
  "Світле": "Light",
  "Сепія": "Sepia",
  "Розмір": "Size",
  "Картинки й презентації завжди видно такими, як на стіні": "Pictures and presentations always look as they do on the wall",
  "Прибрати наближення — зал знову цілий": "Remove the zoom — the whole hall again",
  "↺ Вихідний вигляд": "↺ Reset view",
  "Ведіть по залу з натиснутою кнопкою миші чи пальцем — указка на стіні. Колесо миші чи два пальці — наближення.": "Drag over the hall with the mouse button held or a finger for a pointer on the wall. Mouse wheel or two fingers zoom.",
  "План служіння: клацніть пункт — він у залі": "Service plan: click an item to show it in the hall",
  "План": "Plan",
  "Історія: усе, що вже було в залі": "History: everything already shown in the hall",
  "Історія": "History",
  "Додати в План те, що зараз вибрано ліворуч": "Add what is selected on the left to the Plan",
  "＋ Додати вибране": "＋ Add selected",
  "Прибрати вибраний пункт": "Remove the selected item",
  "✕ Прибрати": "✕ Remove",
  "Посунути вибраний пункт вище": "Move the selected item up",
  "↑ Вище": "↑ Up",
  "Посунути вибраний пункт нижче": "Move the selected item down",
  "↓ Нижче": "↓ Down",
  "Клацніть пункт — він одразу в залі. Потім «↑ Вище», «↓ Нижче» чи «✕ Прибрати» — для нього.": "Click an item to show it in the hall. Then “↑ Up”, “↓ Down” or “✕ Remove” apply to it.",
  "«Назад» / «Далі» — сусідній вірш, куплет чи слайд · «Показати» — передпоказ у зал · «Сховати» — прибрати слайд · «Чорний екран» — затемнити зал": "“Back” / “Next” — neighbouring verse, part or slide · “Show” — preview to the hall · “Hide” — remove the slide · “Black screen” — darken the hall",
  "Попередній вірш, куплет чи слайд": "Previous verse, part or slide",
  "◀ Назад": "◀ Back",
  "Наступний вірш, куплет чи слайд": "Next verse, part or slide",
  "Далі ▶": "Next ▶",
  "Вивести в зал те, що в передпоказі": "Show what is in the preview in the hall",
  "Показати": "Show",
  "Прибрати слайд із залу — фон лишається": "Remove the slide from the hall — the background stays",
  "Сховати": "Hide",
  "Затемнити зал повністю; ще раз — повернути": "Darken the hall completely; again to restore",
  "Чорний екран": "Black screen",
  "Порожній слайд: фон без тексту": "Empty slide: background without text",
  "Порожній": "Empty",
  "Програма просить пароль": "The program asks for a password",
  "Той, що в Параметри → Remote API → «Пульт у браузері».": "The one in Settings → Remote API → “Browser remote”.",
  "Підключитися": "Connect",
  "Програми «Слова» для Android": "Slovo apps for Android",
  "Закрити": "Close",
  "Мова сторінки: українська чи англійська": "Page language: Ukrainian or English",
  "Пульт Слова": "Slovo Remote",
  "Планшет Слова": "Slovo Tablet"
  };
const T = text => lang === "en" ? (EN[text] || text) : text;

const MODES = [["bible",L("Біблія","Bible")],["songs",L("Пісні","Songs")],["presentation",L("Презентація","Presentation")],["media",L("Медіа","Media")],
               ["pictures",L("Зображення","Pictures")],["screen",L("Екран","Screen")],["text",L("Текст","Text")]];
const $ = id => document.getElementById(id);

// Незмінні написи сторінки — англійською, якщо вибрано її: текст вузлів,
// підказки (title) і заповнювачі полів.
function translatePage() {
  document.documentElement.lang = lang;
  if (lang !== "en") return;
  document.title = T(document.title);
  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  const nodes = [];
  while (walker.nextNode()) nodes.push(walker.currentNode);
  nodes.forEach(node => {
    const text = node.nodeValue.trim();
    if (text && EN[text]) node.nodeValue = node.nodeValue.replace(text, EN[text]);
  });
  document.querySelectorAll("[title], [placeholder]").forEach(element => {
    if (element.title && EN[element.title]) element.title = EN[element.title];
    if (element.placeholder && EN[element.placeholder]) element.placeholder = EN[element.placeholder];
  });
}
translatePage();
$("langButton").textContent = lang === "en" ? "Українська" : "English";
$("langButton").onclick = () => {
  try { localStorage.setItem("slovo-lang", lang === "en" ? "uk" : "en"); } catch (e) {}
  location.reload();
};
let pin = "";
try { pin = localStorage.getItem("slovo-pin") || ""; } catch (e) {}
let state = {}, seq = -1, mode = "bible", followed = "", sideHistory = false, sideSelected = -1;

function withPin(path) {
  return pin ? path + (path.includes("?") ? "&" : "?") + "pin=" + encodeURIComponent(pin) : path;
}

async function api(path, body) {
  const options = { headers: {} };
  if (pin) options.headers["X-Slovo-Pin"] = pin;
  if (body !== undefined) {
    options.method = "POST";
    options.headers["Content-Type"] = "application/json";
    options.body = JSON.stringify(body || {});
  }
  const url = path.startsWith("/") ? path : "/api/" + path;
  const response = await fetch(url, options);
  if (response.status === 401) { askPin(); throw new Error("PIN"); }
  const text = await response.text();
  let json = {};
  try { json = text ? JSON.parse(text) : {}; } catch (e) {}
  if (!response.ok) throw new Error(json.error || ("HTTP " + response.status));
  return json;
}

function send(command, body) {
  return api(command, body || {}).catch(error => { if (error.message !== "PIN") $("status").textContent = error.message; });
}

function askPin() { $("pinBox").classList.add("shown"); $("pinInput").value = pin; $("pinInput").focus(); }
$("pinButton").onclick = askPin;
$("pinSave").onclick = () => {
  pin = $("pinInput").value.trim();
  try { localStorage.setItem("slovo-pin", pin); } catch (e) {}
  $("pinBox").classList.remove("shown");
  seq = -1;
};

// ---------- Опитування стану ----------

async function poll() {
  let failures = 0;
  for (;;) {
    try {
      const fresh = await api("/api/state?since=" + seq);
      failures = 0;
      if (typeof fresh.seq === "number") seq = fresh.seq;
      apply(fresh);
    } catch (error) {
      failures++;
      if (error.message !== "PIN" && failures >= 2) $("status").textContent = L("Немає зв'язку з програмою — пробую знову…", "No connection to the program — retrying…");
      await new Promise(r => setTimeout(r, Math.min(5000, 800 * failures)));
    }
  }
}

function modeTitle(key) { const m = MODES.find(m => m[0] === key); return m ? m[1] : ""; }

function apply(fresh) {
  const before = state;
  state = fresh;
  $("status").textContent = (fresh.name || "Slovo") + L(" · на зв'язку", " · connected") + (fresh.mode ? " · " + modeTitle(fresh.mode) : "");
  $("black").classList.toggle("on", !!fresh.black);
  document.body.classList.toggle("view-only", !!fresh.viewOnly);
  if (fresh.mode && fresh.mode !== followed) {
    followed = fresh.mode;
    if (fresh.mode !== mode) chooseMode(fresh.mode, false);
  }
  markTabs();
  applyHall(fresh);
  const p = fresh.preview || {};
  const preview = p.text ? (p.reference ? p.reference + " — " + p.text : p.text) : (p.reference || "");
  $("previewText").textContent = preview ? L("Передпоказ: ", "Preview: ") + preview.replace(/\n/g, " ") : "";
  if (sideHistory) loadHistory(); else fillPlan();
  if (mode === "songs") {
    if ((fresh.songBook || "") !== songsBook || (fresh.songList || "") !== songsList) loadSongs();
    // Пісню перемкнули не звідси — підсвічення в переліку теж має переїхати.
    else if (((before.song || {}).title || "") !== ((fresh.song || {}).title || "")) { scrollToSong = true; fillSongs(); }
    fillParts();
  }
  if (mode === "presentation") fillPresentation();
  if (mode === "pictures" && fresh.show && fresh.mode === "pictures" && fresh.show.count !== picturesCount) loadPictures();
  if (mode === "bible" && before.bible && fresh.bible && !bibleLoaded) bibleOpen();
  syncBible(fresh);
}

// Підсвічення йде за програмою.
//
// Власник: «у веб-пульті при перемиканні тексту сам текст перемикається, а
// виділений текст лишається на старому місці». Сторінка малювала розділ один
// раз і більше ні про що не питала: перехід на інший вірш — з комп'ютера,
// з планшета чи гарячою клавішею — до неї не доходив. Тепер доходить, але не
// одразу після власного вибору: інакше свіже натискання тут перебивалося б
// відповіддю програми, яка ще не встигла його врахувати.
function sameNumbers(a, b) { return a.length === b.length && a.every((n, i) => n === b[i]); }

function syncBible(fresh) {
  const info = fresh && fresh.bible;
  if (!info || !bibleLoaded || mode !== "bible" || level !== "verses") return;
  if (Date.now() - bibleTouched < 1500) return;
  const wanted = String(info.verses || "").split(",").filter(t => t !== "").map(Number);
  if (info.position !== bookPos || info.chapter !== chapterNo) {
    scrollToPicked = true;
    openChapter(info.position, info.chapter, wanted);
    return;
  }
  if (!sameNumbers(wanted, picked)) { picked = wanted; scrollToPicked = true; renderBible(); }
}

// ---------- Вкладки ----------

MODES.forEach(([key, title]) => {
  const button = document.createElement("button");
  button.textContent = title;
  button.dataset.mode = key;
  button.onclick = () => chooseMode(key, true);
  $("tabs").appendChild(button);
});

function markTabs() {
  document.querySelectorAll("#tabs button").forEach(b => {
    b.classList.toggle("chosen", b.dataset.mode === mode);
    const title = modeTitle(b.dataset.mode);
    b.textContent = (b.dataset.mode === state.mode && b.dataset.mode !== mode ? "● " : "") + title;
  });
}

function chooseMode(key, fromClick) {
  mode = key;
  if (fromClick) { followed = key; send("mode", { text: key }); }
  document.querySelectorAll(".panel[id^='p-']").forEach(p => p.classList.toggle("shown", p.id === "p-" + key));
  markTabs();
  if (key === "bible") bibleOpen();
  if (key === "songs") loadSongs();
  if (key === "presentation") fillPresentation(true);
  if (key === "media") loadMedia();
  if (key === "pictures") loadPictures();
  if (key === "screen") loadScreen(0);
  if (key === "text") loadText();
}

document.querySelectorAll("footer button").forEach(b => b.onclick = () => send(b.dataset.command));

function row(list, title, subtitle, current, onClick, onLong) {
  const li = document.createElement("li");
  li.textContent = title;
  if (subtitle) { const s = document.createElement("small"); s.textContent = subtitle; li.appendChild(s); }
  if (current) li.classList.add("current");
  li.onclick = onClick;
  if (onLong) li.ondblclick = onLong;
  list.appendChild(li);
  return li;
}

// ---------- Зал ----------

const hall = $("hall");
let hallImage = null, hallSeq = -1, hallBusy = false, hallPending = false;

function applyHall(fresh) {
  const h = fresh.hall || {};
  const slide = fresh.slide || {};
  let caption = L("Зал", "Hall");
  if (h.kind === "text" && slide.reference) caption += " — " + slide.reference;
  else if ((h.kind === "still" || h.kind === "video") && h.title) caption += " — " + h.title;
  $("hallCaption").textContent = caption;
  $("liveText").textContent = h.kind === "text" ? (slide.text || "") : "";
  applyPersonal(fresh);
  // Власник: «в пульт добавить кнопку исходного состояния после зума».
  // Кнопка стоїть над залом лише тоді, коли наближення ввімкнене.
  $("zoomBack").hidden = !(fresh.zoom && fresh.zoom.on) || !!fresh.viewOnly;
  // Вікно наближення їде до нового плавно; під щипком і колесом — одразу,
  // інакше картинка відставала б від пальців.
  rideWindow(zoomWindow(), !!pinchStart || performance.now() - wheelAt < 400);
  if (h.kind === "video" || h.kind === "black") {
    hallImage = null;
    $("hallNote").textContent = h.kind === "video" ? L("У залі відео: ", "Video in the hall: ") + (h.title || "") : L("Зал затемнено", "The hall is darkened");
    drawHall();
    return;
  }
  $("hallNote").textContent = h.kind === "empty" ? L("У залі нічого не показано", "Nothing is shown in the hall") : "";
  // Картинку залу перезабираємо, лише коли вона справді інша: рух указки її
  // не міняє (пляму малюємо самі), а раніше будив нову картинку щоразу.
  const hallMark = typeof fresh.hallSeq === "number" ? fresh.hallSeq : fresh.seq;
  if (hallMark !== hallSeq) { hallSeq = hallMark; loadHall(); } else drawHall();
}

// ---------- Мій перегляд ----------
// Текстовий слайд — у своєму оформленні, а не картинкою залу: у залі стиль
// стіни (обведення, фон), а тут екран у руці. Власник: «текущий просмотр
// текста с зеленой обводкой на белом фоне, мягко говоря, не приятный».
const viewThemes = { dark: ["#101418", "#F2F4F7", "#4C8DFF"], light: ["#FFFFFF", "#1B1F24", "#2F5FC4"], sepia: ["#F4ECD8", "#3B2F20", "#8A5A2B"] };
let view = { text: true, theme: "dark", size: 30 };
try { Object.assign(view, JSON.parse(localStorage.getItem("slovo-view") || "{}")); } catch (e) {}

function applyPersonal(fresh) {
  const box = $("personal"), h = fresh.hall || {}, slide = fresh.slide || {};
  const on = !!view.text && h.kind === "text";
  box.style.display = on ? "flex" : "none";
  $("liveText").style.display = on ? "none" : "";
  if (!on) return;
  const t = viewThemes[view.theme] || viewThemes.dark;
  box.style.background = t[0]; box.style.color = t[1]; box.style.fontSize = view.size + "px";
  box.textContent = "";
  if (slide.reference) {
    const ref = document.createElement("div");
    ref.className = "ref"; ref.style.color = t[2]; ref.textContent = slide.reference;
    box.appendChild(ref);
  }
  const body = document.createElement("div");
  body.textContent = slide.text || "";
  box.appendChild(body);
}

function changeView() {
  view = { text: $("viewText").checked, theme: $("viewTheme").value, size: +$("viewSize").value };
  try { localStorage.setItem("slovo-view", JSON.stringify(view)); } catch (e) {}
  applyPersonal(state);
}
$("viewText").checked = !!view.text;
$("viewTheme").value = view.theme;
$("viewSize").value = view.size;
$("viewText").onchange = changeView;
$("viewTheme").onchange = changeView;
$("viewSize").oninput = changeView;
$("viewButton").onclick = () => { $("viewPanel").hidden = !$("viewPanel").hidden; };

function loadHall() {
  if (hallBusy) { hallPending = true; return; }
  hallBusy = true; hallPending = false;
  const image = new Image();
  const width = Math.max(480, Math.min(1920, Math.round(hall.clientWidth * (window.devicePixelRatio || 1))));
  image.onload = () => { hallBusy = false; const k = (state.hall || {}).kind; if (k !== "video" && k !== "black") { hallImage = image; drawHall(); } if (hallPending) loadHall(); };
  image.onerror = () => { hallBusy = false; if (hallPending) loadHall(); };
  image.src = withPin("/api/hall.jpg?w=" + width + "&s=" + hallSeq);
}

// Вікно наближення в частках цілого кадру — те саме правило, що в програмі.
function zoomWindow() {
  const z = state.zoom || {};
  if (!z.on || !(z.zoom > 1.001)) return { left: 0, top: 0, side: 1 };
  const side = 1 / Math.max(1, Math.min(6, z.zoom));
  return { left: Math.min(1 - side, Math.max(0, z.x - side / 2)), top: Math.min(1 - side, Math.max(0, z.y - side / 2)), side };
}

let shownRect = null, touchingHall = false;

// Показане вікно наближення: їде до цілі за 280 мс із розгоном і
// гальмуванням, а не стрибає. Власник: «переход в исходное состояние не
// резко, а плавно… подтягивание слайда — пусть это будет тоже плавно».
let shownWin = { left: 0, top: 0, side: 1 }, winRide = null, wheelAt = -10000;
function rideWindow(target, immediate) {
  if (winRide) { cancelAnimationFrame(winRide); winRide = null; }
  const gap = Math.abs(target.left - shownWin.left) + Math.abs(target.top - shownWin.top) + Math.abs(target.side - shownWin.side);
  if (gap < 1e-4) return;
  if (immediate) { shownWin = target; return; }
  const from = shownWin, start = performance.now(), duration = 280;
  const step = now => {
    const t = Math.min(1, (now - start) / duration);
    const e = t < 0.5 ? 2 * t * t : 1 - Math.pow(-2 * t + 2, 2) / 2;
    shownWin = { left: from.left + (target.left - from.left) * e,
                 top: from.top + (target.top - from.top) * e,
                 side: from.side + (target.side - from.side) * e };
    drawHall();
    winRide = t < 1 ? requestAnimationFrame(step) : null;
  };
  winRide = requestAnimationFrame(step);
}

function drawHall() {
  const ratio = window.devicePixelRatio || 1;
  const w = hall.clientWidth, h = hall.clientHeight;
  if (hall.width !== Math.round(w * ratio) || hall.height !== Math.round(h * ratio)) { hall.width = Math.round(w * ratio); hall.height = Math.round(h * ratio); }
  const g = hall.getContext("2d");
  g.setTransform(ratio, 0, 0, ratio, 0, 0);
  g.fillStyle = "#000"; g.fillRect(0, 0, w, h);
  shownRect = null;
  if (!hallImage) return;
  const win = shownWin;
  const sx = win.left * hallImage.width, sy = win.top * hallImage.height;
  const sw = win.side * hallImage.width, sh = win.side * hallImage.height;
  const scale = Math.min(w / sw, h / sh);
  const dw = sw * scale, dh = sh * scale, dx = (w - dw) / 2, dy = (h - dh) / 2;
  g.drawImage(hallImage, sx, sy, sw, sh, dx, dy, dw, dh);
  shownRect = { x: dx, y: dy, w: dw, h: dh };
  // Указка, яку веде хтось інший (миша на комп'ютері, телефон), — тут теж.
  const p = state.pointer || {};
  if (p.on && !touchingHall) {
    const radius = Math.max(3, (p.size || 0.14) * dh / 2);
    g.globalAlpha = p.opacity || 0.45;
    g.fillStyle = p.colour || "#ffd60a";
    g.beginPath(); g.arc(dx + p.x * dw, dy + p.y * dh, radius, 0, Math.PI * 2); g.fill();
    g.globalAlpha = 1;
  }
}
window.addEventListener("resize", drawHall);

function shownFraction(event) {
  if (!shownRect) return null;
  const box = hall.getBoundingClientRect();
  const x = (event.clientX - box.left - shownRect.x) / shownRect.w;
  const y = (event.clientY - box.top - shownRect.y) / shownRect.h;
  return { x: Math.max(0, Math.min(1, x)), y: Math.max(0, Math.min(1, y)) };
}

// Указка: натиснули й ведете — пляма на стіні; відпустили — згасла.
let pointerBusy = false, pendingPoint = null;
function queuePointer(point) {
  pendingPoint = point;
  if (pointerBusy) return;
  pointerBusy = true;
  (async () => {
    let sent = null;
    while (pendingPoint && pendingPoint !== sent) {
      const p = pendingPoint; sent = p;
      try { await api("pointer", { x: p.x, y: p.y }); } catch (e) { break; }
    }
    pointerBusy = false;
  })();
}

// Щипок двома пальцями (планшет у браузері) і колесо миші — наближення в
// точку під пальцями чи курсором, у частках показаного кадру.
const touches = new Map();
let pinchStart = null, zoomBusy = false, zoomNow = 1;

function queueZoom(zoom, point) {
  zoomNow = Math.max(1, Math.min(6, zoom));
  if (zoomBusy) return;
  zoomBusy = true;
  api("zoom", { zoom: zoomNow, x: point.x, y: point.y }).catch(() => {}).finally(() => { zoomBusy = false; });
}

hall.addEventListener("pointerdown", event => {
  if (state.viewOnly) return;
  touches.set(event.pointerId, event);
  hall.setPointerCapture(event.pointerId);
  if (touches.size === 2) {
    const [a, b] = [...touches.values()];
    pinchStart = { distance: Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY), zoom: (state.zoom && state.zoom.on) ? state.zoom.zoom : 1 };
    send("pointer-off"); touchingHall = false; pendingPoint = null;
    return;
  }
  const point = shownFraction(event);
  if (!point || !hallImage) return;
  touchingHall = true;
  queuePointer(point);
});
hall.addEventListener("pointermove", event => {
  if (!touches.has(event.pointerId)) return;
  touches.set(event.pointerId, event);
  if (touches.size === 2 && pinchStart) {
    const [a, b] = [...touches.values()];
    const distance = Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY);
    const middle = shownFraction({ clientX: (a.clientX + b.clientX) / 2, clientY: (a.clientY + b.clientY) / 2 });
    if (middle && pinchStart.distance > 0) queueZoom(pinchStart.zoom * distance / pinchStart.distance, middle);
    return;
  }
  if (touchingHall) { const point = shownFraction(event); if (point) queuePointer(point); }
});
function liftFinger(event) {
  touches.delete(event.pointerId);
  if (touches.size < 2) pinchStart = null;
  if (touchingHall && touches.size === 0) { touchingHall = false; pendingPoint = null; send("pointer-off"); }
}
hall.addEventListener("pointerup", liftFinger);
hall.addEventListener("pointercancel", liftFinger);
hall.addEventListener("wheel", event => {
  event.preventDefault();
  if (state.viewOnly) return;
  wheelAt = performance.now();
  const point = shownFraction(event);
  if (!point) return;
  const current = (state.zoom && state.zoom.on) ? state.zoom.zoom : 1;
  queueZoom(current * (event.deltaY < 0 ? 1.15 : 1 / 1.15), point);
}, { passive: false });
hall.addEventListener("dblclick", () => { if (!state.viewOnly) send("zoom", { zoom: 1 }); });
$("zoomBack").onclick = () => send("zoom", { zoom: 1 });

// Підказки: рядки під частинами сторінки (ховає «Підказки», браузер
// пам'ятає) і пояснення до кнопок — мишею наведенням (title), а пальцем —
// довгим дотиком: тоді кнопка не натискається, а над нею з'являється плашка.
let hintsOn = true;
try { hintsOn = localStorage.getItem("slovo-hints") !== "off"; } catch (e) {}
function applyHints() {
  document.body.classList.toggle("no-hints", !hintsOn);
  $("hintsButton").classList.toggle("on", hintsOn);
}
$("hintsButton").onclick = () => {
  hintsOn = !hintsOn;
  try { localStorage.setItem("slovo-hints", hintsOn ? "on" : "off"); } catch (e) {}
  applyHints();
};
applyHints();
let tipTimer = null, tipShown = false;
function showTip(target) {
  const tip = $("tip"), box = target.getBoundingClientRect();
  tip.textContent = target.title; tip.hidden = false;
  const w = tip.offsetWidth, h = tip.offsetHeight;
  tip.style.left = Math.max(4, Math.min(window.innerWidth - w - 4, box.left + box.width / 2 - w / 2)) + "px";
  tip.style.top = (box.top - h - 8 < 4 ? box.bottom + 8 : box.top - h - 8) + "px";
  tipShown = true;
  setTimeout(() => { tip.hidden = true; }, 3500);
}
document.addEventListener("pointerdown", event => {
  const target = event.target.closest && event.target.closest("button[title]");
  if (!target || event.pointerType === "mouse") return;
  clearTimeout(tipTimer);
  tipTimer = setTimeout(() => showTip(target), 550);
}, true);
["pointerup", "pointercancel", "pointerleave"].forEach(name =>
  document.addEventListener(name, () => {
    clearTimeout(tipTimer);
    // Глушимо лише клацання, що йде одразу за утриманням, а не наступне.
    if (tipShown) setTimeout(() => { tipShown = false; }, 400);
  }, true));
document.addEventListener("click", event => {
  if (!tipShown) return;
  tipShown = false;
  event.stopPropagation(); event.preventDefault();
}, true);
document.addEventListener("contextmenu", event => { if (event.target.closest && event.target.closest("button[title]")) event.preventDefault(); });

// ---------- Біблія ----------

let books = [], bibleLoaded = false, level = "books", bookPos = -1, chapterNo = 0, verses = [], picked = [];
// Коли вірші востаннє вибирали тут, і чи треба підвести список до підсвіченого.
let bibleTouched = 0, scrollToPicked = false, scrollToSong = false;

async function bibleOpen() {
  if (bibleLoaded) return renderBible();
  try {
    const json = await api("/api/bible/books");
    books = json.books || [];
    bibleLoaded = true;
    const select = $("translation");
    select.innerHTML = "";
    (json.translations || []).forEach(t => { const o = document.createElement("option"); o.value = t.id; o.textContent = t.name; select.appendChild(o); });
    if (json.translation) select.value = json.translation.id;
    const current = json.current || {};
    if (current.book >= 0 && current.chapter > 0) { await openChapter(current.book, current.chapter, current.verses || []); return; }
    level = "books"; renderBible();
  } catch (error) { $("bibleNote").textContent = error.message; }
}

$("translation").onchange = async () => {
  await send("bible-translation", { text: $("translation").value });
  bibleLoaded = false; bibleOpen();
};

async function openChapter(position, chapter, chosen) {
  $("bibleNote").textContent = L("Завантажую…", "Loading…");
  try {
    const json = await api("/api/bible/chapter?book=" + position + "&chapter=" + chapter);
    bookPos = position; chapterNo = json.chapter || chapter; verses = json.verses || []; picked = (chosen || []).slice();
    level = "verses"; renderBible();
  } catch (error) { $("bibleNote").textContent = error.message; }
}

function renderBible() {
  const list = $("bibleList"), grid = $("chapterGrid");
  list.innerHTML = ""; grid.innerHTML = "";
  const book = books.find(b => b.position === bookPos);
  list.style.display = level === "chapters" ? "none" : "";
  grid.style.display = level === "chapters" ? "" : "none";
  $("bibleActions").style.display = level === "verses" ? "" : "none";
  $("bibleNote").textContent = "";
  if (level === "books") {
    $("biblePath").textContent = L("Книги", "Books");
    const names = { old: L("Старий Заповіт", "Old Testament"), "new": L("Новий Заповіт", "New Testament"), other: L("Інші книги", "Other books") };
    ["old", "new", "other"].forEach(t => {
      const part = books.filter(b => b.testament === t);
      if (!part.length) return;
      const head = row(list, names[t], "", false, null); head.style.cursor = "default"; head.style.color = "var(--dim)";
      part.forEach(b => row(list, b.name, b.chapters + L(" розд.", " ch."), b.position === bookPos, () => { bookPos = b.position; level = "chapters"; renderBible(); }));
    });
  } else if (level === "chapters") {
    $("biblePath").textContent = book ? book.name : "";
    for (let n = 1; n <= (book ? book.chapters : 0); n++) {
      const b = document.createElement("button"); b.textContent = n;
      if (n === chapterNo) b.classList.add("on");
      b.onclick = () => openChapter(bookPos, n, []);
      grid.appendChild(b);
    }
  } else {
    $("biblePath").textContent = (book ? book.name : "") + L(" · розділ ", " · chapter ") + chapterNo;
    let firstPicked = null;
    verses.forEach(v => {
      const li = row(list, "", "", picked.includes(v.number), event => toggleVerse(v.number, event.shiftKey));
      li.classList.add("verse");
      const n = document.createElement("b"); n.textContent = v.number;
      li.appendChild(n); li.appendChild(document.createTextNode(v.text));
      li.ondblclick = () => { bibleTouched = Date.now(); picked = [v.number]; renderBible(); sendBible(true); };
      if (!firstPicked && picked.includes(v.number)) firstPicked = li;
    });
    // Програма перейшла на інший вірш — підводимо список до нього: інакше
    // підсвічене лишається за краєм екрана, і на вигляд «нічого не змінилося».
    if (scrollToPicked && firstPicked) firstPicked.scrollIntoView({ block: "center" });
    scrollToPicked = false;
    $("bibleShow").textContent = picked.length ? L("Показати в залі (", "Show in hall (") + picked.length + ")" : L("Показати в залі", "Show in hall");
  }
}

function toggleVerse(number, range) {
  bibleTouched = Date.now();
  if (range && picked.length) {
    const from = Math.min(picked[0], number), to = Math.max(picked[0], number);
    picked = []; for (let n = from; n <= to; n++) picked.push(n);
  } else if (picked.includes(number)) picked = picked.filter(n => n !== number);
  else picked.push(number);
  picked.sort((a, b) => a - b);
  renderBible();
  if (picked.length) sendBible(false);
}

function sendBible(live) {
  return send("bible-select", { book: bookPos, chapter: chapterNo, verses: picked, live });
}
$("bibleShow").onclick = () => sendBible(true);
$("bibleClear").onclick = () => { bibleTouched = Date.now(); picked = []; renderBible(); };
$("bibleBack").onclick = () => { level = level === "verses" ? "chapters" : "books"; renderBible(); };

// Пошук за словами.
async function runSearch() {
  const query = $("searchText").value.trim();
  if (!query) return;
  $("searchBox").classList.add("shown"); $("bibleBox").classList.remove("shown");
  $("searchList").innerHTML = ""; $("searchNote").textContent = L("Шукаю «" + query + "»…", "Searching for “" + query + "”…");
  await send("bible-search", { text: query });
  // Поки програма шукає — чекаємо (на зайнятому комп'ютері перший пошук
  // буває довшим за 20 с); «нічого не знайдено» — лише коли вона закінчила.
  for (let attempt = 0; attempt < 150; attempt++) {
    const json = await api("/api/search").catch(() => ({}));
    if (!json.searching) {
      const hits = json.hits || [];
      hits.forEach(h => row($("searchList"), h.reference, h.text, false,
        () => send("search-hit", { index: h.index, live: false }), () => send("search-hit", { index: h.index, live: true })));
      $("searchNote").textContent = hits.length ? L("«" + query + "»: " + hits.length + ". Клацання — у передпоказ, подвійне — у зал", "“" + query + "”: " + hits.length + ". Click to preview, double-click for the hall")
                                                  : L("За «" + query + "» нічого не знайдено", "Nothing found for “" + query + "”");
      return;
    }
    await new Promise(r => setTimeout(r, 400));
  }
  $("searchNote").textContent = L("Програма ще шукає «" + query + "» — спробуйте ще раз за хвилину", "The program is still searching for “" + query + "” — try again in a minute");
}
$("searchGo").onclick = runSearch;
$("searchText").onkeydown = event => { if (event.key === "Enter") runSearch(); };
$("searchClose").onclick = () => { $("searchBox").classList.remove("shown"); $("bibleBox").classList.add("shown"); bibleLoaded = false; bibleOpen(); };

// ---------- Пісні ----------

let songs = [], songsBook = "", songsList = "";
async function loadSongs() {
  try {
    const [list, bookList] = await Promise.all([api("/api/songs/list"), api("/api/songs/books")]);
    songs = list.songs || []; songsBook = list.book || ""; songsList = list.revision || "";
    const select = $("songBook"); select.innerHTML = "";
    (bookList.books || []).forEach(b => { const o = document.createElement("option"); o.value = b.id; o.textContent = b.title; select.appendChild(o); });
    select.value = songsBook;
    fillSongs(); fillParts();
  } catch (error) { $("status").textContent = error.message; }
}
$("songBook").onchange = async () => { await send("songs-book", { text: $("songBook").value }); loadSongs(); };
$("songFilter").oninput = fillSongs;

function fillSongs() {
  const list = $("songList"); list.innerHTML = "";
  let currentRow = null;
  const needle = $("songFilter").value.trim().toLowerCase();
  const byNumber = /^\d+$/.test(needle);
  const title = (state.song || {}).title || "";
  let shown = 0;
  for (const s of songs) {
    if (needle && (byNumber ? !String(s.number).startsWith(needle) : !s.title.toLowerCase().includes(needle))) continue;
    const li = row(list, s.number + ". " + s.title, s.subtitle, s.title === title, () => send("song", { index: s.index }));
    if (!currentRow && s.title === title) currentRow = li;
    if (++shown >= 500) break;
  }
  if (scrollToSong && currentRow) currentRow.scrollIntoView({ block: "center" });
  scrollToSong = false;
}

function fillParts() {
  const box = $("parts"); box.innerHTML = "";
  const song = state.song;
  if (!song) return;
  // Однакові види частин («Куплет», «Куплет») підписуємо номером — інакше
  // кнопки не відрізнити; де номер уже в назві, лишаємо як є.
  const kinds = (song.parts || []).map(p => p.kind || "");
  (song.parts || []).forEach((part, i) => {
    const b = document.createElement("button");
    const same = kinds.filter(k => k === kinds[i]).length;
    b.textContent = !kinds[i] ? String(i + 1) : same > 1 ? kinds[i] + " " + kinds.slice(0, i + 1).filter(k => k === kinds[i]).length : kinds[i];
    if (i === song.partIndex) b.classList.add("on");
    b.title = part.text || "";
    b.onclick = () => send("part", { index: i });
    box.appendChild(b);
  });
}

// ---------- Презентація й зображення ----------

function thumbGrid(grid, items, current, onClick, kind) {
  grid.innerHTML = "";
  items.forEach(item => {
    const cell = document.createElement("div");
    if (item.index === current) cell.classList.add("current");
    const img = document.createElement("img"); img.loading = "lazy";
    img.src = withPin("/api/page?" + (kind ? "kind=" + kind + "&" : "") + "index=" + item.index + "&w=320&t=" + encodeURIComponent(item.title || ""));
    const caption = document.createElement("span"); caption.textContent = item.title || "";
    cell.appendChild(img); cell.appendChild(caption);
    cell.onclick = () => onClick(item.index);
    grid.appendChild(cell);
  });
}

let presentationSignature = "";
function fillPresentation(force) {
  const p = state.presentation || {};
  const decks = $("decks"); decks.innerHTML = "";
  (p.decks || []).forEach(d => {
    const b = document.createElement("button"); b.textContent = d.name + " (" + d.count + ")";
    if (d.index === p.deck) b.classList.add("on");
    b.onclick = () => send("deck", { index: d.index });
    decks.appendChild(b);
  });
  $("pageNote").textContent = (p.index >= 0) ? L("Слайд ", "Slide ") + (p.local + 1) + L(" з ", " of ") + p.count + (p.onWall ? L(" · у залі", " · in the hall") : "") + (p.title ? " — " + p.title : "")
                                             : L("Презентацію не відкрито. «Файл з комп'ютера…» відкриє PDF або PowerPoint", "No presentation is open. “File from this device…” opens a PDF or PowerPoint");
  const signature = JSON.stringify([p.pages, p.index]);
  if (!force && signature === presentationSignature) return;
  presentationSignature = signature;
  thumbGrid($("pageGrid"), p.pages || [], p.index, index => send("page", { index }), "");
}

let picturesCount = -1;
async function loadPictures() {
  try {
    const json = await api("/api/pictures");
    picturesCount = json.count;
    thumbGrid($("pictureGrid"), json.pages || [], json.index, async index => { await send("picture", { index }); loadPictures(); }, "pictures");
    $("picturesNote").textContent = (json.pages || []).length ? "" : L("Картинок немає. «Фото з комп'ютера…» додає їх сюди", "No pictures. “Photos from this device…” adds them here");
  } catch (error) { $("picturesNote").textContent = error.message; }
}

async function upload(file, show) {
  const headers = { "Content-Type": "application/octet-stream" };
  if (pin) headers["X-Slovo-Pin"] = pin;
  const response = await fetch("/api/upload?name=" + encodeURIComponent(file.name) + (show ? "&show=1" : ""), { method: "POST", headers, body: file });
  const json = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(json.error || ("HTTP " + response.status));
  return json;
}

// Фото зменшуємо до 2560 точок, як і телефон: стіні більше не треба, а
// знімок важить мегабайти. Чого браузер не розібрав (HEIC) — шлемо як є.
function shrink(file) {
  return new Promise(resolve => {
    const url = URL.createObjectURL(file);
    const image = new Image();
    image.onload = () => {
      const scale = Math.min(1, 2560 / Math.max(image.width, image.height));
      if (scale >= 1 && file.size < 6e6) { URL.revokeObjectURL(url); resolve(file); return; }
      const canvas = document.createElement("canvas");
      canvas.width = Math.round(image.width * scale); canvas.height = Math.round(image.height * scale);
      canvas.getContext("2d").drawImage(image, 0, 0, canvas.width, canvas.height);
      URL.revokeObjectURL(url);
      canvas.toBlob(blob => resolve(blob ? new File([blob], file.name.replace(/\.[^.]*$/, "") + ".jpg", { type: "image/jpeg" }) : file), "image/jpeg", 0.9);
    };
    image.onerror = () => { URL.revokeObjectURL(url); resolve(file); };
    image.src = url;
  });
}

$("fileButton").onclick = () => $("fileInput").click();
$("fileInput").onchange = async () => {
  const file = $("fileInput").files[0]; if (!file) return;
  $("status").textContent = L("Надсилаю «" + file.name + "»…", "Sending “" + file.name + "”…");
  try { const json = await upload(file, false); $("status").textContent = L("«" + file.name + "» відкрито: сторінок ", "“" + file.name + "” opened, pages: ") + (json.pages || 0); }
  catch (error) { $("status").textContent = error.message; }
  $("fileInput").value = "";
};
$("photoButton").onclick = () => $("photoInput").click();
$("photoInput").onchange = async () => {
  const files = [...$("photoInput").files].slice(0, 20); let first = -1;
  for (let i = 0; i < files.length; i++) {
    $("status").textContent = L("Надсилаю фото ", "Sending photo ") + (i + 1) + L(" з ", " of ") + files.length + "…";
    try { const json = await upload(await shrink(files[i]), false); if (first < 0 && json.page >= 0) first = json.page; }
    catch (error) { $("status").textContent = error.message; }
  }
  if (first >= 0) await send("picture", { index: first });
  $("photoInput").value = "";
  loadPictures();
};

// ---------- Медіа ----------

let mediaDuration = 0, seeking = false, mediaTimer = null, mediaShown = "";
function clock(s) { s = Math.max(0, Math.round(s)); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, r = s % 60; return (h ? h + ":" + String(m).padStart(2, "0") : m) + ":" + String(r).padStart(2, "0"); }
async function loadMedia() {
  clearTimeout(mediaTimer);
  if (mode !== "media") return;
  try {
    const json = await api("/api/media");
    const shown = JSON.stringify(json);
    if (shown !== mediaShown) {
      mediaShown = shown;
      mediaDuration = json.duration || 0;
      $("mPlay").textContent = json.playing ? L("⏸ Пауза", "⏸ Pause") : L("▶ Грати", "▶ Play");
      if (!seeking) $("mSeek").value = mediaDuration > 0 ? Math.round(json.position / mediaDuration * 1000) : 0;
      $("mTime").textContent = (json.title || L("Нічого не відкрито", "Nothing is open")) + (mediaDuration > 0 ? "   " + clock(json.position) + " / " + clock(mediaDuration) : "");
      if (document.activeElement !== $("mVolume")) $("mVolume").value = Math.round((json.volume || 0) * 100);
      $("mMute").classList.toggle("on", !!json.muted); $("mScreen").classList.toggle("on", !!json.toScreen); $("mRepeat").classList.toggle("on", !!json.repeats);
      const list = $("mediaList"); list.innerHTML = "";
      (json.playlist || []).forEach(item => row(list, item.name, "", item.index === json.index, async () => { await send("media-open", { index: item.index }); loadMedia(); }));
      if (!(json.playlist || []).length) row(list, L("Список плеєра порожній — файли додають на комп'ютері", "The player list is empty — files are added on the computer"), "", false, null);
    }
  } catch (error) {}
  mediaTimer = setTimeout(loadMedia, 1000);
}
$("mPlay").onclick = () => send("media-toggle").then(loadMedia);
$("mStop").onclick = () => send("media-stop").then(loadMedia);
$("mBegin").onclick = () => send("media-seek", { x: 0 }).then(loadMedia);
$("mSeek").oninput = () => { seeking = true; };
$("mSeek").onchange = () => { seeking = false; if (mediaDuration > 0) send("media-seek", { x: $("mSeek").value / 1000 * mediaDuration }); };
$("mVolume").onchange = () => send("media-volume", { x: $("mVolume").value / 100 });
$("mMute").onclick = () => send("media-mute").then(loadMedia);
$("mScreen").onclick = () => send("media-screen").then(loadMedia);
$("mRepeat").onclick = () => send("media-repeat").then(loadMedia);

// ---------- Екран ----------

async function loadScreen(attempt) {
  try {
    const json = await api("/api/screen");
    const list = $("screenList"); list.innerHTML = "";
    let running = "";
    (json.sources || []).forEach(s => {
      const now = json.running && s.id === json.current; if (now) running = s.title;
      row(list, s.title, s.subtitle, now, async () => { await send("screen-start", { index: s.index }); loadScreen(0); });
    });
    if (!(json.sources || []).length) {
      $("screenNote").textContent = L("Джерел немає. Можливо, програмі потрібен дозвіл на запис екрана: Системні параметри → Приватність і безпека → Запис екрана", "No sources. The program may need screen recording permission: System Settings → Privacy & Security → Screen Recording");
      if (attempt < 3) setTimeout(() => loadScreen(attempt + 1), 1500);
    } else $("screenNote").textContent = running ? L("Показ іде: ", "Showing: ") + running : (json.note || "");
  } catch (error) { $("screenNote").textContent = error.message; }
}
$("screenReload").onclick = async () => { await send("screen-reload"); setTimeout(() => loadScreen(0), 1200); };
$("screenStop").onclick = async () => { await send("screen-stop"); loadScreen(0); };

// ---------- Текст ----------

let textPage = 0, textPages = 0;
async function loadText() {
  try {
    const json = await api("/api/text");
    if (!$("textBody").value && !$("textTitle").value) { $("textTitle").value = json.title || ""; $("textBody").value = json.body || ""; }
    textPage = json.page || 0; textPages = json.pages || 0;
    $("textPages").textContent = textPages ? L("Сторінка ", "Page ") + (textPage + 1) + L(" з ", " of ") + textPages : "";
  } catch (error) {}
}
async function sendText(live) {
  await send("text-set", { text: $("textBody").value, title: $("textTitle").value });
  if (live) await send("text-show");
  loadText();
}
$("textPreview").onclick = () => sendText(false);
$("textShow").onclick = () => sendText(true);
$("textPrev").onclick = async () => { if (textPage > 0) { await send("text-page", { index: textPage - 1 }); loadText(); } };
$("textNext").onclick = async () => { if (textPage + 1 < textPages) { await send("text-page", { index: textPage + 1 }); loadText(); } };

// ---------- План та Історія ----------

function chooseSide(history) {
  sideHistory = history; sideSelected = -1;
  $("tabPlan").classList.toggle("chosen", !history); $("tabHistory").classList.toggle("chosen", history);
  ["planAdd", "planUp", "planDown"].forEach(id => $(id).style.display = history ? "none" : "");
  if (history) loadHistory(); else fillPlan();
}
$("tabPlan").onclick = () => chooseSide(false);
$("tabHistory").onclick = () => chooseSide(true);

function fillPlan() {
  if (sideHistory) return;
  const list = $("sideList"); list.innerHTML = "";
  (state.plan || []).forEach((item, i) => row(list, item.title, item.subtitle, item.current || i === sideSelected,
    () => { sideSelected = i; send("plan", { index: i }); fillPlan(); }));
  $("sideNote").textContent = (state.plan || []).length ? "" : L("План порожній. «＋ Додати вибране» кладе сюди те, що вибрано", "The plan is empty. “＋ Add selected” puts the selection here");
}

let historyAsked = -1;
async function loadHistory() {
  if (historyAsked === state.seq) return;
  historyAsked = state.seq;
  try {
    const json = await api("/api/history");
    if (!sideHistory) return;
    const list = $("sideList"); list.innerHTML = "";
    (json.records || []).forEach(r => {
      const cut = r.caption.indexOf("- ");
      row(list, cut > 0 ? r.caption.slice(0, cut) : r.caption, cut > 0 ? r.caption.slice(cut + 2) : "", r.current || r.index === sideSelected,
          () => { sideSelected = r.index; send("history", { index: r.index }); });
    });
    $("sideNote").textContent = (json.records || []).length ? "" : L("Історія порожня — сюди потрапляє все, що показано в залі", "History is empty — everything shown in the hall lands here");
  } catch (error) {}
}

$("planAdd").onclick = () => send("plan-add");
$("planUp").onclick = () => { if (sideSelected > 0) { send("plan-move", { index: sideSelected, delta: -1 }); sideSelected--; } };
$("planDown").onclick = () => { if (sideSelected >= 0 && sideSelected + 1 < (state.plan || []).length) { send("plan-move", { index: sideSelected, delta: 1 }); sideSelected++; } };
$("sideRemove").onclick = async () => {
  if (sideSelected < 0) return;
  const index = sideSelected; sideSelected = -1;
  await send(sideHistory ? "history-remove" : "plan-remove", { index });
  if (sideHistory) { historyAsked = -1; loadHistory(); }
};

// ---------- Клавіші ----------

document.addEventListener("keydown", event => {
  const tag = (event.target.tagName || "").toLowerCase();
  if (tag === "input" || tag === "textarea" || tag === "select" || state.viewOnly) return;
  const commands = { ArrowRight: "next", PageDown: "next", " ": "next", ArrowLeft: "prev", PageUp: "prev", Enter: "show", Escape: "hide", b: "black", "и": "black" };
  const command = commands[event.key];
  if (command) { event.preventDefault(); send(command); }
});

// ---------- Програми для Android ----------
// Власник: «при веб входе скачать на текущее устройство или установить, если
// устройство совместимо с программой». Версію Android беремо з рядка браузера.

function androidVersion() {
  const m = navigator.userAgent.match(/Android\s+(\d+)(?:\.(\d+))?/);
  return m ? parseFloat(m[1] + "." + (m[2] || "0")) : null;
}
const SDK_TO_ANDROID = { 21: 5, 22: 5.1, 23: 6, 24: 7, 25: 7.1, 26: 8, 27: 8.1, 28: 9, 29: 10, 30: 11, 31: 12 };

async function showAndroid() {
  $("androidBox").classList.add("shown");
  const list = $("androidList"); list.innerHTML = "";
  const version = androidVersion();
  $("androidNote").textContent = version !== null
    ? L("Цей пристрій — Android " + version + ". Після завантаження торкніться файлу: Android спитає дозвіл встановлювати з браузера — погодьтеся.", "This device runs Android " + version + ". After downloading, tap the file: Android asks to allow installs from the browser — agree.")
    : L("Програми встановлюються на Android. Тут файл можна зберегти й перенести на телефон чи планшет.", "The apps install on Android. Here you can save the file and move it to a phone or tablet.");
  try {
    const json = await api("/api/apps");
    (json.apps || []).forEach(app => {
      const need = SDK_TO_ANDROID[app.minSdk] || 5;
      const fits = version === null ? null : version >= need;
      const row = document.createElement("div"); row.className = "app";
      const text = document.createElement("div");
      const title = document.createElement("b"); title.textContent = T(app.title) + (app.version ? " " + app.version : "");
      const note = document.createElement("small"); note.className = "note"; note.style.display = "block";
      note.textContent = "Android " + app.minAndroid + L(" і новіші · ", " or newer · ") + Math.round((app.size || 0) / 1024) + L(" КБ", " KB")
        + (fits === false ? L(" — цьому пристрою не підходить, потрібен Android ", " — not for this device, needs Android ") + app.minAndroid : "");
      text.appendChild(title); text.appendChild(note);
      const link = document.createElement("a");
      link.href = app.url; link.setAttribute("download", "");
      link.textContent = fits ? L("Встановити", "Install") : L("Зберегти файл", "Save file");
      if (fits === false) link.classList.add("off");
      row.appendChild(text); row.appendChild(link); list.appendChild(row);
    });
    if (!(json.apps || []).length) $("androidNote").textContent = L("У цій збірці програм для Android немає.", "This build has no Android apps.");
  } catch (error) { $("androidNote").textContent = error.message; }
}
$("androidButton").onclick = showAndroid;
$("androidClose").onclick = () => $("androidBox").classList.remove("shown");

chooseMode("bible", false);
chooseSide(false);
poll();
</script>
</body>
</html>

""";
}
