@echo off
rem Builds the tools and makes their packages in dist\tools, with a folder for each new version.
rem "build-tools.bat tools.list" keeps the versions that are in this list, which is the one on GitHub.
cd /d "%~dp0"
if exist dist\tools rmdir /s /q dist\tools
dotnet build Tools\All.proj -m -v q --nologo || exit /b 1
dotnet run --project Pack -c Release -- make artifacts\publish dist\tools %*
exit /b %errorlevel%
