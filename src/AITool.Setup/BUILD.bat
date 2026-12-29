@echo off
:: Makes the AITool installer from the Release build (build AITool in Release first).
:: The installer is saved in src\AITool.Setup\Output.
set NETDEF=
findstr /c:"net10.0" "%~dp0..\UI\UI.csproj" >nul && set NETDEF=/DNET10
"%~dp0INNO\ISCC.exe" %NETDEF% "%~dp0Script.iss"
::pause
