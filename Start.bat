@echo off
title NexusFolio - Real-Time Portfolio Tracker
cd /d "%~dp0"

set "PROJ=NexusFolio\NexusFolio.csproj"
set "EXE=NexusFolio\bin\Debug\net9.0-windows\NexusFolio.exe"

echo.
echo   ============================================
echo      NexusFolio - Real-Time Portfolio Tracker
echo   ============================================
echo.

rem Is the .NET SDK available?
where dotnet >nul 2>&1
if errorlevel 1 goto nodotnet

echo   Building the current version, please wait...
dotnet build "%PROJ%" -v quiet --nologo >nul 2>&1
if errorlevel 1 goto buildfailed

echo   Build complete. Starting the app...
goto launch

:nodotnet
if exist "%EXE%" (
    echo   [!] .NET SDK not found - starting the last build instead.
    goto launch
)
echo   [X] .NET 9 SDK is not installed, so the app cannot be built.
echo.
echo       Download it from:
echo       https://dotnet.microsoft.com/download/dotnet/9.0
echo.
pause
exit /b 1

:buildfailed
if exist "%EXE%" (
    echo   [!] Build failed - starting the last working build instead.
    goto launch
)
echo   [X] Build failed and there is no executable to fall back on.
echo.
echo       Run this to see the error:
echo       dotnet build "%PROJ%"
echo.
pause
exit /b 1

:launch
start "" "%EXE%"
exit /b 0
