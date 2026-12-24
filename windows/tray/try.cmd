@echo off
rem Runs the tray app with the fake server. Its log and password stay in this
rem folder, apart from those of a real Jetlink.
set LOCALAPPDATA=%~dp0data
start "" "%~dp0JetlinkTray.exe"
