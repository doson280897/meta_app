@echo off
rem Checks the logic of the app in a few seconds. "test.bat bin" also checks deleting to the Recycle Bin.
cd /d "%~dp0"
dotnet run --project tests\MetaApp.Tests.csproj -c Debug -- %*
exit /b %errorlevel%
