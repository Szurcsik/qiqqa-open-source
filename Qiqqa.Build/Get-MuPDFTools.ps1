# Prepares the MuPDF tool folder Qiqqa ships as <app>\MuPDF:
#   mutool.exe from the official Artifex Windows release (installed via the checksum-verified Chocolatey package)
#   qiqqa-metadump.js, which replaces the fork-only `mutool metadump` command (see MuPDFRenderer.GetDocumentMetaInfo).
# No official Qiqqa release ships the fork's mutool.exe, and the pinned fork sources no longer build.
param(
    [Parameter(Mandatory)] [string]$Destination,
    [Parameter(Mandatory)] [string]$TestPdf,
    [string]$Version = '1.28.0'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

choco install mupdf --version $Version -y --no-progress
if ($LASTEXITCODE -notin 0, 1641, 3010) { throw "Chocolatey could not install mupdf $Version" }
$candidates = @((Join-Path $env:ChocolateyInstall 'lib\mupdf'), 'C:\tools', $env:ProgramFiles, ${env:ProgramFiles(x86)}) | Where-Object { $_ -and (Test-Path $_) }
$mutool = $null
foreach ($dir in $candidates) {
    $mutool = Get-ChildItem $dir -Recurse -Filter mutool.exe -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notlike '*\chocolatey\bin\*' } | Select-Object -First 1
    if ($mutool) { break }
}
if (-not $mutool) { throw "mutool.exe not found in the mupdf $Version package" }
Write-Host "Using $($mutool.FullName), SHA256 $((Get-FileHash $mutool.FullName -Algorithm SHA256).Hash)"

New-Item -ItemType Directory -Force $Destination | Out-Null
Get-ChildItem $mutool.DirectoryName -File | Where-Object { $_.Name -eq 'mutool.exe' -or $_.Extension -eq '.dll' } | Copy-Item -Destination $Destination -Force
Copy-Item (Join-Path $PSScriptRoot 'MuPDF\qiqqa-metadump.js') $Destination -Force
Write-Host ('MuPDF folder: ' + ((Get-ChildItem $Destination -File).Name -join ', '))

# Verify both calls Qiqqa makes before building anything on top of them.
$exe = Join-Path $Destination 'mutool.exe'
$pdf = (Resolve-Path (Join-Path $root $TestPdf)).Path
$json = & $exe run (Join-Path $Destination 'qiqqa-metadump.js') $pdf 2>$null | Out-String
Write-Host $json
$info = ($json | ConvertFrom-Json)[0]
if ($info.FailureMessage -or -not ($info.GlobalInfo.Pages -gt 0) -or $info.PageInfo.Count -lt 1) { throw 'qiqqa-metadump.js did not report pages for the test PDF' }
$png = Join-Path ([IO.Path]::GetTempPath()) 'mupdf-check.png'
cmd.exe /c "`"$exe`" draw -T0 -stmf -w 400 -h 400 -F png -o - `"$pdf`" 1 > `"$png`" 2>nul"
$sig = [IO.File]::ReadAllBytes($png)[0..3]
if (-not ($sig[0] -eq 0x89 -and $sig[1] -eq 0x50 -and $sig[2] -eq 0x4E -and $sig[3] -eq 0x47)) { throw 'mutool draw to stdout did not produce a clean PNG' }
Write-Host 'mutool metadump script and PNG rendering: OK'
