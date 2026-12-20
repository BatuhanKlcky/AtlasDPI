@echo off
setlocal
set "VER=1.0.0"
title AtlasDPI v%VER% - Gelismis Yerel DPI/SNI Atlatma
cd /d "%~dp0"

set "ARG="
if /i "%~1"=="konsol" set "ARG=konsol"

if not defined ARG (
    if exist "%~dp0AtlasDPI.exe" (
        start "" "%~dp0AtlasDPI.exe"
        exit /b
    )
)

:: Yonetici izni kontrolu (konsol menusu veya eski GUI icin)
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Yonetici izni isteniyor...
    if defined ARG (
        powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -ArgumentList 'konsol' -Verb RunAs"
    ) else (
        powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    )
    exit /b
)

if not defined ARG (
    start "" conhost.exe --headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0src\AtlasGui.ps1"
    exit /b
)

set "PS=powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0src\AtlasManager.ps1""

:menu
cls
echo ======================================================
echo       AtlasDPI v%VER% - Discord / Roblox / Ozel
echo   Asenkron SNI Proxy + Dogrudan DoH + QUIC/IPv6 Koruma
echo ======================================================
echo.
%PS% -Action status
echo.
echo   [1] Kur / Onar             (Hosts + NRPT + Gorev + Baslat)
echo   [2] Tamamen kaldir
echo   [3] Proxy'yi baslat
echo   [4] Proxy'yi durdur
echo   [5] Proxy'yi yeniden baslat
echo   [6] Baglanti ve yontem testi (15 yontem paralel)
echo   [7] Canli log son 40 satir
echo   [8] Cakisma ve port 443 kontrolu
echo   [9] Yontem sec
echo   [10] Ozel alan adi ekle / sil
echo   [0] Cikis
echo.
set "secim="
set /p "secim=Seciminiz: "

if "%secim%"=="1"  ( %PS% -Action install   & pause & goto menu )
if "%secim%"=="2"  ( %PS% -Action uninstall & pause & goto menu )
if "%secim%"=="3"  ( %PS% -Action start     & pause & goto menu )
if "%secim%"=="4"  ( %PS% -Action stop      & pause & goto menu )
if "%secim%"=="5"  ( %PS% -Action restart   & pause & goto menu )
if "%secim%"=="6"  ( %PS% -Action test      & pause & goto menu )
if "%secim%"=="7"  ( %PS% -Action log       & pause & goto menu )
if "%secim%"=="8"  ( %PS% -Action conflicts & pause & goto menu )
if "%secim%"=="9"  goto yontem
if "%secim%"=="10" goto domain
if "%secim%"=="0"  exit /b
goto menu

:yontem
echo.
echo   [1] auto (onerilen)     [6] fake5        [11] tlsrec
echo   [2] oob2                [7] fake3        [12] tlsrec_mid
echo   [3] oob                 [8] fake8        [13] recfrag
echo   [4] oob_tlsrec          [9] fake12       [14] multi
echo   [5] disorder / _sni     [10] mix         [15] frag
echo   [0] Geri
echo.
set "ym="
set /p "ym=Yontem adi (ornek auto, oob2, fake5): "
if "%ym%"=="0" goto menu
if "%ym%"=="" goto menu
%PS% -Action set-mode -Mode "%ym%"
pause
goto menu

:domain
echo.
echo   [1] Ozel alan adi ekle
echo   [2] Ozel alan adi sil
echo   [0] Geri
echo.
set "ds="
set /p "ds=Seciminiz: "
if "%ds%"=="1" (
    set "dm="
    set /p "dm=Alan adi (ornek example.org): "
    %PS% -Action add-domain -Domain "%dm%"
    pause
    goto menu
)
if "%ds%"=="2" (
    set "dm="
    set /p "dm=Silinecek alan adi: "
    %PS% -Action remove-domain -Domain "%dm%"
    pause
    goto menu
)
goto menu
