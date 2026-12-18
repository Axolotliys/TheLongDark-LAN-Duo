@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
if "%~1"=="" (pushd "%~dp0") else (pushd "%~1")
echo === LAN Duo / Проверка запущенной игры ===
if not exist "tld.exe" (
  echo Помести этот файл рядом с tld.exe. Открой игру через Steam и запусти проверку из этой папки.
  goto finish
)
if not exist "winhttp.dll" (
  echo [!] В этой папке отсутствует winhttp.dll. Проверь установку MelonLoader.
  goto finish
)
powershell.exe -NoProfile -Command ^
 "$ErrorActionPreference='Stop'; $dir=(Get-Location).Path; $dll=Get-Item -LiteralPath '.\winhttp.dll';" ^
 "$games=@(Get-Process -Name tld -ErrorAction SilentlyContinue); if (!$games.Count) { Write-Host '[!] Игра закрыта. Запусти её через Steam и повтори проверку в главном меню.'; exit 0 };" ^
 "$game=$games | Where-Object { $_.Path -eq (Join-Path $dir 'tld.exe') } | Select-Object -First 1;" ^
 "if (!$game) { if ($games[0].Path) { Write-Host '[!] Запущена игра из другой папки. Открой в Steam папку установленной игры.' } else { Write-Host '[?] Windows не дала проверить путь к игре.' }; exit 0 };" ^
 "Write-Host '[OK] Запущена игра из этой папки.'; Write-Host 'Запуск игры    ' $game.StartTime; Write-Host 'Установка DLL  ' $dll.CreationTime;" ^
 "if ($game.StartTime -lt $dll.CreationTime) { Write-Host '[!] Игра запущена до установки. Полностью выйди на рабочий стол и запусти игру заново.' };" ^
 "try { $mods=@($game.Modules); if ($mods.FileName -contains $dll.FullName) { Write-Host '[OK] Игра загрузила winhttp.dll из папки игры.' } elseif ($mods.ModuleName -contains 'winhttp.dll') { Write-Host '[!] Используется другая winhttp.dll. Загрузчик из этой папки не виден в процессе.' } else { Write-Host '[?] Загрузка winhttp.dll не подтверждена.' } } catch { Write-Host '[?] Windows не дала проверить загруженные DLL.' };" ^
 "try { $proc=Get-CimInstance Win32_Process -Filter ('ProcessId=' + $game.Id); if ($proc.CommandLine -match '--no-mods\b') { Write-Host '[!] Убери --no-mods в параметрах запуска Steam и перезапусти игру.' } } catch { Write-Host '[?] Не удалось проверить параметры запуска.' };" ^
 "function CheckOption($file,$section,$key,$value,$hint) { if (!(Test-Path -LiteralPath $file)) { return }; $active=$false; foreach ($line in Get-Content -LiteralPath $file) { if ($line -match '^\s*\[([^\]]+)\]') { $active=$Matches[1] -eq $section }; if ($active -and $line -match ('^\s*'+$key+'\s*=\s*'+$value+'\b')) { Write-Host '[!]' $hint } } };" ^
 "CheckOption 'UserData\Loader.cfg' 'loader' 'disable' 'true' 'В UserData\Loader.cfg загрузчик отключён. При закрытой игре укажи disable = false.';" ^
 "CheckOption 'UserData\MelonPreferences.cfg' 'TLDMultiplayer_Network' 'MenuItems' 'false' 'В UserData\MelonPreferences.cfg меню скрыто. При закрытой игре укажи MenuItems = true.';" ^
 "$log=Get-Item -LiteralPath 'MelonLoader\Latest.log' -ErrorAction SilentlyContinue; if (!$log -or $log.LastWriteTime -lt $game.StartTime) { $log=Get-ChildItem -LiteralPath 'MelonLoader\Logs' -File -Filter '*.log' -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $game.StartTime } | Sort-Object LastWriteTime -Descending | Select-Object -First 1 };" ^
 "if (!$log) { Write-Host '[!] Журнал текущего запуска не найден.'; exit 0 }; Write-Host '[OK] Найден журнал текущего запуска.';" ^
 "foreach ($text in @('13bit Multiplayer loaded','LAN Duo active','cannot build the multiplayer screen','Network: survival screen')) { if (Select-String -LiteralPath $log.FullName -SimpleMatch -Pattern $text -Quiet) { Write-Host '[Лог]' $text } };"
:finish
popd
pause
