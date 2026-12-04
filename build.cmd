@echo off
rem Builds, tests and stages the plugin into dist\KeepassTerminal\.
rem Another KeePass folder: build.cmd -p:KeePassDir="D:\Apps\KeePass"
setlocal
cd /d "%~dp0"

dotnet test tests\KeepassTerminal.Tests\KeepassTerminal.Tests.csproj -c Release %* || exit /b 1
dotnet build src\KeepassTerminal\KeepassTerminal.csproj -c Release %* || exit /b 1

if exist dist rmdir /s /q dist
xcopy /e /i /q /y src\KeepassTerminal\bin\Release\net48 dist\KeepassTerminal >nul || exit /b 1
del /q dist\KeepassTerminal\*.pdb 2>nul
copy /y INSTALL.md dist\KeepassTerminal\ >nul

echo.
echo Done: copy dist\KeepassTerminal\ into "KeePass\Plugins\" and restart KeePass.
