@echo off
rem Publishes the version in MetaApp.csproj on GitHub, where the Update button of the app finds it.
rem Before: raise <Version> in MetaApp.csproj, commit and push. Needs GitHub CLI: gh auth login
setlocal
cd /d "%~dp0"
for /f %%v in ('dotnet msbuild MetaApp.csproj -getProperty:Version') do set version=%%v
if "%version%"=="" exit /b 1
for /f %%c in ('git status --porcelain') do echo Commit your changes first.& exit /b 1
git fetch -q origin main || exit /b 1
for /f %%c in ('git rev-list origin/main..HEAD') do echo Push your changes first.& exit /b 1
if exist test.bat (call "%~dp0test.bat" || exit /b 1)
call "%~dp0build.bat" || exit /b 1
gh release create v%version% dist\MetaApp.exe --target main --title "Meta App %version%" --generate-notes
exit /b %errorlevel%
