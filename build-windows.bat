@echo off
rem Builds the X1X Portal Client (requires the .NET 8 SDK).
dotnet publish X1XPortalClient.csproj -c Release -r win-x64 --self-contained false -o publish
if errorlevel 1 (
  echo.
  echo Build failed.
) else (
  echo.
  echo Output: publish\X1XPortalClient.exe
  echo Run it on any Windows 10/11 machine with the .NET 8 Desktop Runtime.
)
pause
