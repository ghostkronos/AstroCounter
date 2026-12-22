@echo off
title AstroCounter
cd /d "%~dp0"
echo AstroCounter baslatiliyor...
dotnet run --project src/AstroCounter.UI/AstroCounter.UI.csproj -c Release
