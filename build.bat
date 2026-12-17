@echo off
REM ===== SIROPX EDITOR - build a single-file x64 exe =====
REM Requirements: .NET 8 SDK (Windows) + ffmpeg.exe and ffprobe.exe in src\Siropx.App\ffmpeg\
setlocal
if not exist src\Siropx.App\ffmpeg\ffmpeg.exe (
  echo [!] Put ffmpeg.exe and ffprobe.exe in src\Siropx.App\ffmpeg\ first.
  pause & exit /b 1
)
dotnet publish src\Siropx.App\Siropx.App.csproj -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true -o dist
if errorlevel 1 ( echo BUILD FAILED - copy the errors and send them to me. & pause & exit /b 1 )
echo.
echo DONE ->  dist\SiropxEditor.exe   (keep the "ffmpeg" folder next to it)
pause
