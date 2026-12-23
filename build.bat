@echo off
rem Builds dist\MetaApp.exe: one file with .NET inside, for 64-bit Windows.
rem Not compressed: a compressed file is smaller, but starts slower and uses about 60 MB more memory.
cd /d "%~dp0"
dotnet publish App\MetaApp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:PublishReadyToRun=true -p:DebugType=none -o dist
exit /b %errorlevel%
