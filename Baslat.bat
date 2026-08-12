@echo off
title NexusFolio - Borsa Takip Sistemi
cd /d "%~dp0"

set "PROJ=BorsaTakipUI\BorsaTakipUI.csproj"
set "EXE=BorsaTakipUI\bin\Debug\net9.0-windows\BorsaTakipUI.exe"

echo.
echo   ============================================
echo      NexusFolio - Borsa Takip Sistemi
echo   ============================================
echo.

rem .NET SDK var mi?
where dotnet >nul 2>&1
if errorlevel 1 goto nodotnet

echo   Guncel surum derleniyor, lutfen bekleyin...
dotnet build "%PROJ%" -v quiet --nologo >nul 2>&1
if errorlevel 1 goto buildfailed

echo   Derleme tamam. Uygulama aciliyor...
goto launch

:nodotnet
if exist "%EXE%" (
    echo   [!] .NET SDK bulunamadi - en son derlenen surum aciliyor.
    goto launch
)
echo   [X] .NET 9 SDK kurulu degil, uygulama derlenemiyor.
echo.
echo       Indirme adresi:
echo       https://dotnet.microsoft.com/download/dotnet/9.0
echo.
pause
exit /b 1

:buildfailed
if exist "%EXE%" (
    echo   [!] Derleme basarisiz - en son calisan surum aciliyor.
    goto launch
)
echo   [X] Derleme basarisiz ve calistirilabilir dosya yok.
echo.
echo       Hatayi gormek icin su komutu calistirin:
echo       dotnet build "%PROJ%"
echo.
pause
exit /b 1

:launch
start "" "%EXE%"
exit /b 0
