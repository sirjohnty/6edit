@echo off
setlocal
set "buildScript=%~dp0scripts\build-to-folder.ps1"
if not exist "%buildScript%" set "buildScript=%~dp06edit-source\scripts\build-to-folder.ps1"
if not exist "%buildScript%" set "buildScript=%~dp06edit\6edit-source\scripts\build-to-folder.ps1"
if not exist "%buildScript%" goto missingSource
if /i "%~1"=="--check" (
    echo Build script found at "%buildScript%"
    exit /b 0
)
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%buildScript%" %*
set "buildResult=%ERRORLEVEL%"
echo.
if not "%buildResult%"=="0" echo Build failed. See the error above.
pause
exit /b %buildResult%

:missingSource
echo Could not find the 6edit source build script.
echo Place this batch in the source folder, or beside 6edit-source or 6edit\6edit-source.
pause
exit /b 1
