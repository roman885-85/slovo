# =============================================================================
#  graphics-check.ps1 — презентації у Windows 11 на тому самому Слово.exe:
#  таблиці, діаграми, SmartArt (ядро, 10 пунктів), ефекти (ядро, 27 пунктів)
#  і ефекти в залі (--effects-check, 17 пунктів).
# =============================================================================
#  cat Windows/vm/graphics-check.ps1 | cloude_work/tools/nas-migrator-win/vm/exec.sh
#  Тестова тека — %LOCALAPPDATA%\slovo-test (дані через --data), після прогону
#  стирається; справжня %APPDATA%\Slovo не чіпається — час її зміни звіряється.
#  Звіти — у Исходники/Windows/Службові/vm (*.txt). Вивід .NET у файл — у кодовій
#  сторінці Windows, тож підсумок шукаємо за числами «N з M».
# =============================================================================
$ErrorActionPreference = 'Continue'
$back = '\\Mac\Home\Documents\Слово\Исходники\Windows\Службові\vm'
$root = Join-Path $env:LOCALAPPDATA 'slovo-test'; $exe = Join-Path $root 'Slovo.exe'
$data = Join-Path $root 'data'; $shots = Join-Path $root 'shots'
New-Item -ItemType Directory -Force -Path $root, $data, $shots, $back | Out-Null
$appdata = Join-Path $env:APPDATA 'Slovo'
$before = if (Test-Path $appdata) { (Get-Item $appdata).LastWriteTime.ToString('o') } else { 'немає' }
Copy-Item '\\Mac\Home\Documents\Слово\Слово.exe' $exe -Force
"sha256 у Windows: $((Get-FileHash $exe -Algorithm SHA256).Hash.ToLower())"

function Run($name, $arguments) {
    $out = Join-Path $root "$name.txt"
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru -NoNewWindow `
        -RedirectStandardOutput $out -RedirectStandardError (Join-Path $root "$name-err.txt")
    $null = $p.Handle   # без цього PowerShell 5.1 не віддає ExitCode процесу, запущеного без -Wait
    # 30 хв: --effects-check проганяє ефекти й правила показу при кожному з 21 вікна (з 29.11 — 23 пункти, ~1,5 хв на вікно).
    if (-not $p.WaitForExit(1800000)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; "ЗАВИСЛО: $name — за 30 хв не скінчилось" }
    "${name}: код $($p.ExitCode)"
    Get-Content $out -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -Last 2
    Copy-Item $out (Join-Path $back "graphics-check-$name.txt") -Force -ErrorAction SilentlyContinue
}

Run 'presentation-graphics' @('--core-check', $data, '--section', 'presentation-graphics')
Run 'presentation-effects' @('--core-check', $data, '--section', 'presentation-effects')
Run 'effects-check' @('--snapshot', $shots, '--data', $data, '--quiet-start', '--effects-check')

Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
$after = if (Test-Path $appdata) { (Get-Item $appdata).LastWriteTime.ToString('o') } else { 'немає' }
"тестову теку прибрано: $(-not (Test-Path $root)); %APPDATA%\Slovo до $before, після $after; Windows: $((Get-CimInstance Win32_OperatingSystem).Caption) $([Environment]::OSVersion.Version)"
