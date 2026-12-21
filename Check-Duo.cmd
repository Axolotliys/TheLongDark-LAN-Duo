@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
pushd "%~dp0"
if not exist "tld.exe" (
  echo Помести Check-Duo.cmd рядом с tld.exe и запусти ещё раз.
  echo Steam - The Long Dark - Управление - Просмотреть локальные файлы.
  goto finish
)
echo === The Long Dark / LAN Duo 1.8.1-preview ===
if exist "tld_Data\StreamingAssets\version.txt" type "tld_Data\StreamingAssets\version.txt"
echo.
findstr /b /l /c:"2.61 191146" "tld_Data\StreamingAssets\version.txt" >nul 2>&1
if errorlevel 1 echo [!] Эта сборка рассчитана на The Long Dark 2.61 191146.
set "missing="
for %%F in ("winhttp.dll" "MelonLoader\net6\MelonLoader.dll" "Mods\TLDMultiplayer.dll" "Mods\LanDuo.dll" "Mods\ModSettings.dll") do (
  if exist "%%~F" (
    echo [OK] %%~F
  ) else (
    echo [НЕТ] %%~F
    set "missing=1"
  )
)
if defined missing echo [!] Закрой игру и запусти Install.cmd из распакованного архива LAN Duo.
if exist "UserData\MelonPreferences.cfg" (
  powershell.exe -NoProfile -Command "$section=$false; foreach($row in [IO.File]::ReadLines('UserData\MelonPreferences.cfg')){ if($row -match '^\s*\['){$section=$row -match '^\s*\[TLDMultiplayer_Network\]'}; if($section -and $row -match '^\s*MenuItems\s*=\s*false\b'){exit 2} }; exit 0"
  if errorlevel 2 echo [!] В UserData\MelonPreferences.cfg включи MenuItems = true в разделе [TLDMultiplayer_Network] при закрытой игре.
)
if not exist "MelonLoader\Latest.log" (
  echo [!] Нет журнала MelonLoader. Проверь папку игры и убери --no-mods из параметров Steam.
  echo Запусти игру через Steam, дождись главного меню и повтори проверку.
  goto finish
)
echo === Последний запуск ===
findstr /i /l /c:"13bit Multiplayer loaded" "MelonLoader\Latest.log" >nul
if errorlevel 1 (
  echo [!] В журнале нет подтверждения запуска 13bit. Проверь MelonLoader\Latest.log.
) else (
  echo [OK] 13bit Multiplayer загрузился.
)
findstr /i /l /c:"LAN Duo active" "MelonLoader\Latest.log" >nul
if errorlevel 1 (
  echo [!] В журнале нет подтверждения запуска LAN Duo.
) else (
  echo [OK] LAN Duo загрузился.
  findstr /i /l /c:"LAN Duo v1.8.1-preview" "MelonLoader\Latest.log" >nul || echo [!] В журнале нет LAN Duo v1.8.1-preview. Сверьте версии на обоих ПК.
)
findstr /i /l /c:"cannot build the multiplayer screen" "MelonLoader\Latest.log" >nul
if not errorlevel 1 echo [!] Ошибка построения меню. Нужен фрагмент Latest.log с текстом cannot build the multiplayer screen.
findstr /i /l /c:"Duo wildlife active" "MelonLoader\Latest.log" >nul || echo [!] Не найден запуск синхронизации животных.
findstr /i /l /c:"Duo exchange active" "MelonLoader\Latest.log" >nul || echo [!] Не найден запуск обмена F6.
findstr /i /l /c:"Duo proximity voice active" "MelonLoader\Latest.log" >nul || echo [!] Не найден запуск голосового чата.
findstr /i /l /c:"Duo pickup active" "MelonLoader\Latest.log" >nul || echo [!] Не найден запуск ускоренного подбора.
findstr /i /l /c:"Duo shared reading active" "MelonLoader\Latest.log" >nul || echo [!] Не найден запуск совместного чтения.
findstr /i /l /c:"Duo shared sleep active" "MelonLoader\Latest.log" >nul || echo [!] Не найден запуск совместного сна.
findstr /i /l /c:"Duo recovery active" "MelonLoader\Latest.log" >nul || echo [!] Не найден модуль синхронизации.
findstr /i /l /c:"Duo tracks active" "MelonLoader\Latest.log" >nul || echo [!] Нет передачи следов.
findstr /i /l /c:"Duo reconnect active" "MelonLoader\Latest.log" >nul || echo [!] Нет переподключения.
findstr /i /l /c:"Duo work active" "MelonLoader\Latest.log" >nul || echo [!] Не найден модуль совместной работы F9.
echo В главном меню выбери «Выживание», затем «Мультиплеер».
:finish
popd
pause
