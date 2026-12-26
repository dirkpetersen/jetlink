@echo off
rem Puts the new tray app into the Jetlink folder beside this one and starts it.
rem The server, its models and the password are not touched.
setlocal
set "NEW=%~dp0JetlinkTray.exe"
for %%i in ("%~dp0..\Jetlink\Jetlink") do set "APP=%%~fi"
set "EXE=%APP%\bin\JetlinkTray.exe"
set "OLD=%APP%\bin\JetlinkTray.old.exe"
set "PART=%APP%\bin\JetlinkTray.new.exe"

if not exist "%NEW%" goto nonew
if not exist "%~dp0VERSION" goto nonew
if not exist "%EXE%" goto noapp
if not exist "%APP%\start.cmd" goto noapp
rem Windows refuses to write to a program that runs. This writes nothing.
(call ) >>"%EXE%" || goto inuse
fc /b "%NEW%" "%EXE%" >nul && goto same

copy /b /y "%NEW%" "%PART%" >nul || goto nocopy
fc /b "%NEW%" "%PART%" >nul || goto nocopy
move /y "%EXE%" "%OLD%" >nul || goto nocopy
move /y "%PART%" "%EXE%" >nul || goto undo
copy /y "%~dp0VERSION" "%APP%\VERSION" >nul || echo The new app is in place, but the VERSION file could not be written.
echo Done. The new Jetlink tray app is installed and starts now.
echo The old one is bin\JetlinkTray.old.exe.
goto start

:same
echo The new Jetlink tray app is already installed. It starts now.
:start
call "%APP%\start.cmd"
pause
exit /b 0

:inuse
echo.
echo NOTHING WAS CHANGED. The Jetlink tray app still runs.
echo Right-click its icon in the taskbar's corner, choose Quit, wait until the
echo icon is gone, and start update.cmd again.
goto failed
:nonew
echo NOTHING WAS CHANGED. JetlinkTray.exe or VERSION is not beside update.cmd.
goto failed
:noapp
echo NOTHING WAS CHANGED. The Jetlink folder was not found here:
echo %APP%
goto failed
:undo
move /y "%OLD%" "%EXE%" >nul || goto broken
:nocopy
echo NOTHING WAS CHANGED. The new app could not be copied, see the message above.
goto failed
:broken
echo THE APP IS NOT INSTALLED NOW. In the folder %APP%\bin
echo rename JetlinkTray.old.exe to JetlinkTray.exe.
:failed
pause
exit /b 1
