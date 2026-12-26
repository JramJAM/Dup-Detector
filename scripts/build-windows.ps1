#requires -Version 7.0
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Run the Windows build on Windows.' }

$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'dist/windows/JAM Dup Detector'
$app = Join-Path $output 'app'

dotnet publish "$root/src/Desktop/Desktop.csproj" -c Release -r win-x64 --self-contained true `
    --artifacts-path "$root/build/windows" -o $app -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }

# Keep the SDK-generated GUI host, icon and manifest. Its embedded UTF-8 DLL
# path is relative to the host, so the runtime can live beside the DLL in app/.
# Change only the expected, zero-padded path slot before any code signing.
$hostBytes = [IO.File]::ReadAllBytes("$app/DupDetector.exe")
$dll = 'DupDetector.dll'
$pathBytes = [Text.Encoding]::UTF8.GetBytes("app\$dll" + [char]0)
$slot = $dll.PadRight($pathBytes.Length, [char]0)
$binary = [Text.Encoding]::GetEncoding(28591).GetString($hostBytes)
$offset = $binary.IndexOf($slot, [StringComparison]::Ordinal)
if ($offset -lt 0 -or $offset -ne $binary.LastIndexOf($slot, [StringComparison]::Ordinal)) {
    throw 'The SDK apphost does not have a unique expected DLL path slot.'
}
$pathBytes.CopyTo($hostBytes, $offset)
[IO.File]::WriteAllBytes("$output/JAM Dup Detector.exe", $hostBytes)

Copy-Item -LiteralPath "$root/THIRD-PARTY-NOTICES.txt" -Destination $output -Force
Copy-Item -LiteralPath "$root/LICENSE" -Destination $output -Force
Copy-Item -LiteralPath "$root/README.md" -Destination $output -Force
if (Test-Path -LiteralPath "$root/docs/screenshots" -PathType Container) {
    New-Item -ItemType Directory -Path "$output/docs" -Force | Out-Null
    Copy-Item -LiteralPath "$root/docs/screenshots" -Destination "$output/docs" -Recurse -Force
}
Write-Output "dist/windows/JAM Dup Detector/JAM Dup Detector.exe"
