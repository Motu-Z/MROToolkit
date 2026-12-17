@echo off
rem ============================================================
rem 宝龙达键盘灯探针 · 自提权启动器（窗口不会一闪而过）
rem
rem 启动前检查管理员权限；权限不足时通过 UAC 重新启动本脚本。
rem 以 PowerShell 5.1 运行探针，并使用 -NoExit 与 pause 保留窗口以查看输出。
rem 用法：双击运行，或传入参数，例如 bd-kbd-probe.cmd -TestWrite。
rem ============================================================

setlocal
net session >nul 2>&1
if %errorlevel% equ 0 goto :run

echo 正在请求管理员权限...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
exit /b

:run
set "SCRIPT=%~dp0bd-kbd-probe.ps1"
if not exist "%SCRIPT%" (
    echo [X] 找不到 %SCRIPT%
    pause
    exit /b 1
)
echo 以管理员身份运行：%SCRIPT%
powershell -NoProfile -ExecutionPolicy Bypass -NoExit -File "%SCRIPT%" %*
echo.
echo （如果上面有红色错误，请把窗口内容或同目录的 bd-kbd-probe-*.log 发给我们）
pause
endlocal
