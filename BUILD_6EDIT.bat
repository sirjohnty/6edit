@echo off
setlocal
set "buildScript=%~dp0scripts\build-to-folder.ps1"
if not exist "%buildScript%" set "buildScript=C:\Users\mjohn\Desktop\GTA6\6edit\6edit-source\scripts\build-to-folder.ps1"
if not exist "%buildScript%" goto missingSource
if /i "%~1"=="--check" (
    echo Build script found at "%buildScript%"
    exit /b 0
)
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%buildScript%"
set "buildResult=%ERRORLEVEL%"
echo.
if not "%buildResult%"=="0" echo Build failed. See the error above.
pause
exit /b %buildResult%

:missingSource
echo Could not find the 6edit source build script.
echo Expected C:\Users\mjohn\Desktop\GTA6\6edit\6edit-source\scripts\build-to-folder.ps1
pause
exit /b 1
