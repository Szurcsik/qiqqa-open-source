param(
    [string]$NativeBinDir,
    [switch]$SkipInstaller
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
    if (-not (Get-Command msbuild.exe -ErrorAction SilentlyContinue)) {
        throw 'Run this script from Visual Studio Developer PowerShell with MSBuild and .NET Framework 4.8 developer tools installed.'
    }
    if (-not (Get-Command dotnet.exe -ErrorAction SilentlyContinue)) { throw '.NET 8 SDK is required for offline rule tests.' }
    & dotnet run --project ResearchAutomation.Tests/ResearchAutomation.Tests.csproj --configuration Release
    if ($LASTEXITCODE -ne 0) { throw 'Offline regression tests failed.' }
    $expectedNative = Join-Path $root 'MuPDF/platform/win32/bin/Release-Unicode-32bit-x86'
    if ($NativeBinDir) {
        $resolvedNative = (Resolve-Path $NativeBinDir).Path
        if (-not (Test-Path (Join-Path $resolvedNative 'mutool.exe'))) { throw 'NativeBinDir must contain the compatible fork build of mutool.exe.' }
        if ($resolvedNative -ne $expectedNative) {
            New-Item -ItemType Directory -Force $expectedNative | Out-Null
            Copy-Item (Join-Path $resolvedNative '*') $expectedNative -Recurse -Force
        }
    }
    if (-not (Test-Path (Join-Path $expectedNative 'mutool.exe'))) {
        throw "Compatible x86 MuPDF mutool.exe is required at $expectedNative. Build the pinned MuPDF submodule first; the stock MuPDF binary may not implement Qiqqa extensions."
    }
    $solutionDir = $root + '/'
    foreach ($project in @('Qiqqa/Qiqqa.csproj','QiqqaOCR/QiqqaOCR.csproj','QiqqaVersionMigrator/QiqqaVersionMigrator.csproj')) {
        & msbuild.exe $project /restore /m /p:RestorePackagesConfig=true /p:Configuration=Release /p:Platform=AnyCPU "/p:SolutionDir=$solutionDir" /p:SignManifests=false
        if ($LASTEXITCODE -ne 0) { throw "MSBuild failed for $project" }
    }
    $stage = Join-Path $root 'artifacts/research-preview/app'
    $output = Join-Path $root 'artifacts/research-preview'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory -Force $stage | Out-Null
    Copy-Item 'Qiqqa/bin/Release/*' $stage -Recurse -Force
    foreach ($program in @('QiqqaOCR','QiqqaVersionMigrator')) {
        $bin = Join-Path $root "$program/bin/Release"
        if (-not (Test-Path (Join-Path $bin "$program.exe"))) { throw "Missing $program.exe after build" }
        foreach ($file in Get-ChildItem $bin -File) {
            $destination = Join-Path $stage $file.Name
            if ($file.Name -like "$program.*" -or -not (Test-Path $destination)) {
                Copy-Item $file.FullName $destination -Force
            }
        }
    }
    New-Item -ItemType Directory -Force (Join-Path $stage 'MuPDF') | Out-Null
    Get-ChildItem $expectedNative -File | Where-Object Extension -in '.dll','.exe' | Copy-Item -Destination (Join-Path $stage 'MuPDF') -Force
    foreach ($required in @('Qiqqa.exe','QiqqaOCR.exe','MuPDF/mutool.exe','QiqqaVersionMigrator.exe')) {
        if (-not (Test-Path (Join-Path $stage $required))) { throw "Incomplete package: $required" }
    }
    Copy-Item LICENSE (Join-Path $stage 'LICENSE.txt') -Force
    if (-not $SkipInstaller) {
        $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
        if (-not $iscc) {
            $iscc = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Inno Setup 6/ISCC.exe'
        }
        if (-not (Test-Path $iscc)) { throw 'Install Inno Setup 6 or add ISCC.exe to PATH.' }
        & $iscc "/DAppSource=$stage" "/DOutputDir=$output" 'Qiqqa.Build/Packaging/research-preview.iss'
        if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compiler failed.' }
        $installer = Join-Path $output 'QiqqaResearchIntelligence-preview.exe'
        if (-not (Test-Path $installer)) { throw 'Installer not generated.' }
        Get-FileHash $installer -Algorithm SHA256 | Format-List
        (Get-FileHash $installer -Algorithm SHA256).Hash | Set-Content "$installer.sha256"
    }
} finally { Pop-Location }
