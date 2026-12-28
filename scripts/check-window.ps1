param([Parameter(Mandatory)][string]$Launcher)
$ErrorActionPreference = 'Stop'
$process = Start-Process -FilePath $Launcher -PassThru
try {
    for ($attempt = 0; $attempt -lt 120; $attempt++) {
        $process.Refresh()
        if ($process.HasExited) { break }
        if ($process.MainWindowTitle -eq 'JAM Dup Detector') {
            if ($process.CloseMainWindow() -and $process.WaitForExit(10000) -and $process.ExitCode -eq 0) { return }
            throw 'Packaged window did not close cleanly.'
        }
        Start-Sleep -Milliseconds 250
    }
    throw 'Packaged window did not open.'
} finally {
    if (-not $process.HasExited) { $process.Kill() }
    $process.Dispose()
}
