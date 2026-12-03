@echo off
setlocal
set "DEMO_DIR=%SystemDrive%\Demo"
if not exist "%DEMO_DIR%" mkdir "%DEMO_DIR%"
copy /y "%~dp0FileCrisprFiles.ps1" "%DEMO_DIR%\FileCrisprFiles.ps1" >nul
if errorlevel 1 goto failed
set "STARTUP_SCRIPT=%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\FileCrisprFiles.cmd"
echo @start "" powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File "%DEMO_DIR%\FileCrisprFiles.ps1" > "%STARTUP_SCRIPT%"
if errorlevel 1 goto failed
echo Navegacao instalada nesta conta. Desligue o Windows da VM pelo menu Iniciar.
pause
exit /b 0

:failed
echo Falha ao instalar o auxiliar de navegacao na VM.
pause
exit /b 1
