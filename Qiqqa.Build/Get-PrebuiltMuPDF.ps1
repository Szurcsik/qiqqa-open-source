# Fetches the Qiqqa-specific MuPDF fork binaries (mutool.exe + DLLs) from an official Qiqqa release installer.
# The stock MuPDF mutool lacks `metadump`, which Qiqqa uses for page counts and PDF metadata.
param(
    [Parameter(Mandatory)] [string]$Repository,
    [Parameter(Mandatory)] [string]$Tag,
    [Parameter(Mandatory)] [string]$Destination,
    [string]$ExpectedSha256
)
$ErrorActionPreference = 'Stop'

$work = Join-Path ([IO.Path]::GetTempPath()) ('qiqqa-release-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $work | Out-Null

$headers = @{ 'Accept' = 'application/vnd.github+json'; 'User-Agent' = 'qiqqa-research-preview-ci' }
if ($env:GH_TOKEN) { $headers['Authorization'] = "Bearer $env:GH_TOKEN" }
$release = Invoke-RestMethod -Headers $headers -Uri "https://api.github.com/repos/$Repository/releases/tags/$Tag"
Write-Host ('Release assets: ' + (($release.assets | ForEach-Object { "$($_.name) ($($_.size) bytes)" }) -join ', '))
$asset = @($release.assets | Where-Object { $_.name -match '\.exe$' } | Sort-Object size -Descending) | Select-Object -First 1
if (-not $asset) { throw "No installer (.exe) asset found in $Repository release $Tag" }

$installer = Join-Path $work $asset.name
Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $installer -UseBasicParsing
$hash = (Get-FileHash $installer -Algorithm SHA256).Hash
Write-Host "Downloaded $($asset.name), SHA256 $hash"
if ($ExpectedSha256 -and ($hash -ne $ExpectedSha256.ToUpperInvariant())) {
    throw "SHA256 mismatch for $($asset.name): expected $ExpectedSha256, got $hash"
}

# Prefer static extraction; fall back to a silent install into a scratch folder if innoextract cannot read it.
$extract = Join-Path $work 'extract'
$mutool = $null
if (Get-Command innoextract.exe -ErrorAction SilentlyContinue) {
    & innoextract.exe --list $installer 2>&1 | Where-Object { $_ -match '\.(exe|dll)\b' } | Select-Object -First 80 | ForEach-Object { Write-Host "  [list] $_" }
    & innoextract.exe --extract --output-dir $extract $installer 2>&1 | Select-Object -Last 5 | ForEach-Object { Write-Host "  [innoextract] $_" }
    if ($LASTEXITCODE -eq 0) {
        $mutool = Get-ChildItem $extract -Recurse -Filter mutool.exe -File -ErrorAction SilentlyContinue | Select-Object -First 1
    } else {
        Write-Warning "innoextract failed with exit code $LASTEXITCODE; falling back to silent install."
    }
}
if (-not $mutool) {
    $installDir = Join-Path $work 'install'
    $p = Start-Process -FilePath $installer -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', "/DIR=$installDir", "/LOG=$work\install.log") -Wait -PassThru
    if ($p.ExitCode -ne 0) { Get-Content "$work\install.log" -ErrorAction SilentlyContinue | Select-Object -Last 40; throw "Silent install of $($asset.name) failed with exit code $($p.ExitCode)" }
    $mutool = Get-ChildItem $installDir -Recurse -Filter mutool.exe -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $mutool) {
        Get-Content "$work\install.log" -ErrorAction SilentlyContinue | Select-String -Pattern 'Dest filename|Error|Exit' | Select-Object -First 60 | ForEach-Object { Write-Host "  [install.log] $_" }
    }
}
if (-not $mutool) {
    foreach ($dir in @($extract, (Join-Path $work 'install'))) {
        if (Test-Path $dir) { Get-ChildItem $dir -Recurse -File -Include *.exe, *.dll | Select-Object -First 80 | ForEach-Object { Write-Host "  [file] $($_.FullName.Substring($dir.Length)) $($_.Length)" } }
    }
    throw "mutool.exe not found inside $($asset.name)"
}

New-Item -ItemType Directory -Force $Destination | Out-Null
Get-ChildItem $mutool.DirectoryName -File | Where-Object Extension -in '.exe', '.dll' | Copy-Item -Destination $Destination -Force
Write-Host ('MuPDF binaries: ' + ((Get-ChildItem $Destination -File).Name -join ', '))

# The command list printed by mutool must contain the Qiqqa-specific `metadump` command.
$usage = (& (Join-Path $Destination 'mutool.exe') 2>&1 | Out-String)
if ($usage -notmatch 'metadump') {
    Write-Host $usage
    throw 'The extracted mutool.exe does not provide the metadump command required by Qiqqa.'
}
Write-Host 'mutool.exe provides metadump.'
