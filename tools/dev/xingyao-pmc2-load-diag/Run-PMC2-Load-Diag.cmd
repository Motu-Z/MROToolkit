@echo off
setlocal
chcp 65001 >nul
set "DOTNET=%ProgramW6432%\dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not exist "%DOTNET%" (
    echo x64 .NET 10 runtime is required.
    pause
    exit /b 2
)
"%DOTNET%" "%~dp0XingyaoPmc2LoadDiag.dll" %*
set "RESULT=%ERRORLEVEL%"
echo.
echo Exit code %RESULT%
pause
exit /b %RESULT%
