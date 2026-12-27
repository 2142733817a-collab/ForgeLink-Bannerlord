@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
title ForgeTools - Steam 联机测试
set "FT_GAME=E:\Steam\steamapps\common\Mount & Blade II Bannerlord"
set "FT_LAB=%LOCALAPPDATA%\ForgeTools\st"
set "FT_ENTRY=%FT_LAB%\scripts\start-steam-surface-guest.ps1"
set "FT_PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
echo.
echo   ForgeTools    Steam 双机地形测试
echo   此入口需要房主配合测试。日常编辑请从 Steam 打开 Modding Kit。
echo.
echo   [1/3] 正在检查编辑器和测试文件...
if not exist "%FT_PS%" goto missing
if not exist "%FT_GAME%\bin\Win64_Shipping_wEditor\Bannerlord.exe" goto missing
if not exist "%FT_GAME%\Modules\ForgeTools\SubModule.xml" goto missing
if not exist "%FT_GAME%\Modules\ForgeTools\Server\ForgeTools.Room.exe" goto missing
if not exist "%FT_ENTRY%" goto missing
if not exist "%FT_LAB%\scripts\run-lan-surface-node.ps1" goto missing
if not exist "%FT_LAB%\src\ForgeLink.TerrainEditorTrial\bin\Release\net472\ForgeLink.TerrainEditorTrial.dll" goto missing
if /i "%~1"=="--check" exit /b 0
echo   [2/3] 正在启动独立编辑器，随后通过 Steam 加入测试房间。
echo         保持 Steam 在线，保留此窗口。无需输入房间码或手动打开游戏。
echo         测试最长等待 5 分钟，结果会写入 guest.log。
echo.
"%FT_PS%" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "%FT_ENTRY%" -GameRoot "%FT_GAME%"
if errorlevel 1 goto failed
echo.
echo   [3/3] 加入端已完成地形验证并退出。可以关闭此窗口。
timeout /t 8 /nobreak >nul
exit /b 0
:missing
echo   找不到编辑器或测试文件。请将这条提示告诉 Codex。
if /i "%~1"=="--check" exit /b 2
goto stopped
:failed
echo.
echo   启动或联机未完成。请保留上方报错，先不要反复双击。
echo   日志在 "%FT_LAB%\guest.log"
:stopped
echo.
echo   按任意键关闭窗口。
pause >nul
exit /b 1
