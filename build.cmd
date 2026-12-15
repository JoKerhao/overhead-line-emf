@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Microsoft .NET Framework 4.x C# compiler not found.
  exit /b 1
)
if not exist bin mkdir bin
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Numerics.dll /reference:System.Web.Extensions.dll /out:bin\OverheadField.exe src\OverheadField.cs src\ContourForm.cs src\Contours.cs src\ContourVerify.cs
if errorlevel 1 exit /b 1
echo Built bin\OverheadField.exe
