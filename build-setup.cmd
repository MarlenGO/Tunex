@echo off
rem Installer: dist\Tunex-Setup.msi - standard Windows Installer with a fresh bin\Tunex.exe
rem Needs WiX 5: dotnet tool install -g wix --version 5.0.2  and  wix extension add -g WixToolset.UI.wixext/5.0.2
setlocal
cd /d "%~dp0"
call "%~dp0build.cmd" || exit /b 1
for /f "tokens=2 delims==" %%v in ('findstr /c:"string Version =" src\Core.cs') do set VER=%%v
set VER=%VER: =%
set VER=%VER:"=%
set VER=%VER:;=%
set PATH=%PATH%;%USERPROFILE%\.dotnet\tools
if not exist "%~dp0dist" mkdir "%~dp0dist"
wix build "%~dp0installer\Tunex.wxs" -ext WixToolset.UI.wixext -culture ru-RU -d Version=%VER% -d Root="%~dp0." -o "%~dp0dist\Tunex-Setup.msi"
if errorlevel 1 (echo. & echo Setup build failed & exit /b 1)
if exist "%~dp0dist\Tunex-Setup.wixpdb" del "%~dp0dist\Tunex-Setup.wixpdb"
echo Done: dist\Tunex-Setup.msi (version %VER%)
