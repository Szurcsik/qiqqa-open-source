# Installs the preview installer silently, checks the installed files, exercises the bundled MuPDF tool
# the way Qiqqa calls it, starts Qiqqa briefly, and uninstalls again.
param(
    [Parameter(Mandatory)] [string]$Installer,
    [Parameter(Mandatory)] [string]$TestPdf,
    [int]$StartupSeconds = 45
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$logs = Join-Path $root 'artifacts/smoke-test'
New-Item -ItemType Directory -Force $logs | Out-Null
$installer = (Resolve-Path $Installer).Path
$pdf = (Resolve-Path $TestPdf).Path
$installDir = Join-Path ([IO.Path]::GetTempPath()) 'QiqqaResearchPreviewSmoke'

# 1. Silent install
$p = Start-Process -FilePath $installer -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=$installDir", "/LOG=$logs\install.log") -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Installer exited with code $($p.ExitCode); see install.log" }
foreach ($file in @('Qiqqa.exe', 'QiqqaOCR.exe', 'QiqqaVersionMigrator.exe', 'MuPDF/mutool.exe', 'LICENSE.txt')) {
    if (-not (Test-Path (Join-Path $installDir $file))) { throw "Installed package is missing $file" }
}
Write-Host 'Install: OK'

# 2. MuPDF commands exactly as used by Utilities/PDF/MuPDF/MuPDFRenderer.cs
$mutool = Join-Path $installDir 'MuPDF/mutool.exe'
$script = Join-Path $installDir 'MuPDF/qiqqa-metadump.js'
if (Test-Path $script) {
    $json = & $mutool run $script $pdf 2> "$logs\metadump.stderr.txt" | Out-String
} else {
    $json = & $mutool metadump -m 1 -o - $pdf 2> "$logs\metadump.stderr.txt" | Out-String
}
Set-Content "$logs\metadump.json" $json -Encoding utf8
try { $null = $json | ConvertFrom-Json -ErrorAction Stop } catch { throw "mutool metadump did not produce valid JSON: $($_.Exception.Message)" }
$info = ($json | ConvertFrom-Json)[0]
if ($info.FailureMessage -or -not ($info.GlobalInfo.Pages -gt 0)) { throw 'metadump output has no page count' }
Write-Host 'mutool metadump: OK'

$png = Join-Path $logs 'page1.png'
& $mutool draw -T0 -stmf -w 400 -h 400 -F png -o $png $pdf 1 2> "$logs\draw.stderr.txt"
if (-not (Test-Path $png) -or (Get-Item $png).Length -lt 100) { throw 'mutool draw did not render page 1 to PNG' }
Write-Host 'mutool draw: OK'

# 3. Start Qiqqa and make sure it does not crash immediately
$qiqqa = Start-Process -FilePath (Join-Path $installDir 'Qiqqa.exe') -WorkingDirectory $installDir -PassThru
Start-Sleep -Seconds $StartupSeconds
if ($qiqqa.HasExited) {
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-5) } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -in '.NET Runtime', 'Application Error' } |
        Select-Object -First 5 | Format-List TimeCreated, ProviderName, Message | Out-String | Tee-Object "$logs\qiqqa-crash.txt"
    throw "Qiqqa.exe exited within $StartupSeconds s (exit code $($qiqqa.ExitCode))"
}
Write-Host "Qiqqa.exe still running after $StartupSeconds s: OK"
Get-Process -Name Qiqqa, QiqqaOCR, mutool -ErrorAction SilentlyContinue | Stop-Process -Force

# 4. Silent uninstall
$uninstaller = Get-ChildItem $installDir -Filter 'unins*.exe' | Select-Object -First 1
if (-not $uninstaller) { throw 'Uninstaller not found' }
$u = Start-Process -FilePath $uninstaller.FullName -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Wait -PassThru
if ($u.ExitCode -ne 0) { throw "Uninstaller exited with code $($u.ExitCode)" }
Write-Host 'Uninstall: OK'
