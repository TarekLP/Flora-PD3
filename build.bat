@echo off
setlocal

rem Build Flora and launch it.
rem Usage: build.bat [Debug|Release]
rem Debug is the default so the edit/build/run loop stays fast.

cd /d "%~dp0"

set "CONFIG=%~1"
if "%CONFIG%"=="" set "CONFIG=Debug"

rem The agent panel's dist is already built in this checkout. Skipping the npm
rem step keeps normal builds quick; delete FModel\AgentUI\dist to force a rebuild.
set "SKIP_AGENT="
if exist "FModel\AgentUI\dist\index.html" set "SKIP_AGENT=-p:SkipAgentUi=true"

echo Building Flora (%CONFIG%)...
dotnet build "FModel\FModel.csproj" -c "%CONFIG%" --nologo -v minimal %SKIP_AGENT%
if errorlevel 1 (
    echo.
    echo Build failed.
    pause
    exit /b 1
)

set "EXE=FModel\bin\%CONFIG%\net8.0-windows\win-x64\Flora.exe"
if not exist "%EXE%" (
    echo.
    echo Build succeeded, but "%EXE%" was not found.
    pause
    exit /b 1
)

echo Starting Flora...
start "" "%EXE%"
exit /b 0
