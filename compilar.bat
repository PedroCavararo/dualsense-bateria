@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Compilador do .NET Framework 4 nao encontrado.
  pause
  exit /b 1
)
if not exist "DualSenseBateria.cs" (
  echo Coloque o arquivo DualSenseBateria.cs na mesma pasta deste .bat.
  pause
  exit /b 1
)
set "ICONE="
if exist "icone.ico" (
  set "ICONE=/win32icon:icone.ico"
) else (
  echo Aviso: icone.ico nao encontrado. O programa ficara com o icone padrao.
)
set "DESTINO=%LOCALAPPDATA%\DualSenseBateria"
if not exist "%DESTINO%" mkdir "%DESTINO%"
taskkill /f /im DualSenseBateria.exe >nul 2>&1 && ping -n 2 127.0.0.1 >nul
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ %ICONE% /out:"%DESTINO%\DualSenseBateria.exe" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll DualSenseBateria.cs
if errorlevel 1 (
  echo Falha ao compilar. Copie as mensagens acima.
  pause
  exit /b 1
)
rem Pede ao Windows que atualize os icones guardados em cache.
ie4uinit.exe -show >nul 2>&1
start "" "%DESTINO%\DualSenseBateria.exe"
echo Pronto. O programa esta na bandeja, ao lado do relogio.
echo Instalado em: %DESTINO%
pause
