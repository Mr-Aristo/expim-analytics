@echo off
rem Tests, build, run, open browser
cd /d "%~dp0"
where dotnet >nul 2>nul || (echo .NET 10 SDK is required: https://dotnet.microsoft.com/download & pause & exit /b 1)
dotnet test -c Release || (echo. & echo TESTS OR BUILD FAILED & pause & exit /b 1)
set ASPNETCORE_URLS=http://localhost:5080
start "" /min powershell -NoProfile -Command "for($i=0;$i -lt 60;$i++){try{Invoke-WebRequest http://localhost:5080/health -UseBasicParsing|Out-Null;Start-Process http://localhost:5080;break}catch{Start-Sleep 1}}"
echo Opening http://localhost:5080  Press Ctrl+C to stop.
dotnet run -c Release --no-launch-profile --project src/Expim.Web
pause
