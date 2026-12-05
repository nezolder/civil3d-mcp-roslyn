@echo off
rem Updates the installed Civil 3D MCP (server and Civil 3D plugin) from the newest
rem release package on GitHub. Double-click it, or make a desktop shortcut to it.
rem It only uses this checkout for its installer: nothing is built here.
setlocal
cd /d "%~dp0"
title Civil 3D MCP update
echo Civil 3D MCP update from the newest release package
echo.
echo Close Claude, Codex and every Civil 3D before you go on.
echo.
pause

where node >nul 2>nul || (echo Node.js was not found. Install Node.js 20 or newer. & goto :failed)
where git >nul 2>nul || (echo git was not found. & goto :failed)
tasklist /FI "IMAGENAME eq acad.exe" 2>nul | find /I "acad.exe" >nul && (echo A Civil 3D is still running. Close it, then run this again. & goto :failed)

echo.
echo [1/2] Newest installer: git pull
git pull --ff-only || (echo The checkout could not be updated. & goto :failed)

echo.
echo [2/2] Download, check and install the newest release package
node scripts\install.mjs --server --plugin --release latest || goto :failed

echo.
echo Done. Start Claude, Codex and Civil 3D again. Civil 3D asks once whether to load the new plugin: choose "Load once".
echo.
pause
exit /b 0

:failed
echo.
echo The update stopped here; see the message above. A part installed before this point stays installed.
echo.
pause
exit /b 1
