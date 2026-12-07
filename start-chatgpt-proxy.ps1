param([switch]$AutoStart, [switch]$CheckOnly, [switch]$FromShortcut)
$ErrorActionPreference = 'Stop'
$trayExecutable = Join-Path $PSScriptRoot 'ChatGPTProxyTray.exe'
if ($CheckOnly) {
    $reportFile = Join-Path ([IO.Path]::GetTempPath()) ('chatgpt-proxy-' + [guid]::NewGuid().ToString('N') + '.json')
    try {
        $process = Start-Process -FilePath $trayExecutable -ArgumentList @('--diagnose', ('"' + $reportFile + '"')) -WindowStyle Hidden -Wait -PassThru
        if ($process.ExitCode -ne 0) { throw 'Diagnostic failed. See logs\tray.log.' }
        Get-Content -LiteralPath $reportFile -Encoding UTF8
    }
    finally { if (Test-Path -LiteralPath $reportFile) { Remove-Item -LiteralPath $reportFile } }
}
else {
    $mode = '--launch'
    if ($AutoStart) { $mode = '--autostart' }
    Start-Process -FilePath $trayExecutable -ArgumentList $mode -WindowStyle Hidden
}