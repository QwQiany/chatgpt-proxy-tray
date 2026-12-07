$ErrorActionPreference = 'Stop'
$toolFolder = Split-Path -Parent $PSScriptRoot
$compilerPath = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compilerPath /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$toolFolder\ChatGPTProxyTray.exe" "/win32icon:$toolFolder\ChatGPT.ico" "/win32manifest:$PSScriptRoot\app.manifest" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:Microsoft.CSharp.dll "$PSScriptRoot\ChatGPTProxyTray.cs"
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
