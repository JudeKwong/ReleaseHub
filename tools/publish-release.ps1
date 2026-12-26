[CmdletBinding()]
param(
    [string]$RepoRoot = (Split-Path $PSScriptRoot -Parent),
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$project = Join-Path $repo 'src\ReleaseDeck.App\ReleaseDeck.App.csproj'
if (-not (Test-Path -LiteralPath $project)) { throw "Project file not found: $project" }

[xml]$projectXml = Get-Content -LiteralPath $project -Raw -Encoding UTF8
$version = @($projectXml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
if (-not $version) { throw 'Version not found in ReleaseDeck.App.csproj' }
$artifactName = "ReleaseDeck-$version-windows-x64-portable"
$artifactExe = "$artifactName.exe"
$releaseRoot = Join-Path (Join-Path $repo 'releases') $version
$bundleDir = Join-Path $releaseRoot $artifactName
$stagingRoot = Join-Path $repo 'artifacts\release-staging'
$staging = Join-Path $stagingRoot $artifactName
$publishDir = Join-Path $staging 'publish'
$bundleStage = Join-Path $staging 'bundle'
$smokeData = Join-Path $stagingRoot 'smoke-data'

function Assert-Under([string]$Path, [string]$Parent, [string]$Label) {
    $full = [System.IO.Path]::GetFullPath($Path)
    $parentFull = [System.IO.Path]::GetFullPath($Parent).TrimEnd('\') + '\'
    if (-not $full.StartsWith($parentFull, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "$Label is outside the expected directory: $full"
    }
    return $full
}

function Remove-OwnedDirectory([string]$Path, [string]$Parent, [string]$Label) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $full = Assert-Under -Path $Path -Parent $Parent -Label $Label
    Write-Host "Cleaning $Label : $full"
    Remove-Item -LiteralPath $full -Recurse -Force
}

try {
    # Only remove directories this script owns inside artifacts\release-staging.
    if (Test-Path -LiteralPath $stagingRoot) {
        $resolvedStagingRoot = Assert-Under -Path $stagingRoot -Parent (Join-Path $repo 'artifacts') -Label 'staging root'
        if (Test-Path -LiteralPath $resolvedStagingRoot) {
            Write-Host "Cleaning previous staging: $resolvedStagingRoot"
            Remove-Item -LiteralPath $resolvedStagingRoot -Recurse -Force
        }
    }
    New-Item -ItemType Directory -Force -Path $publishDir, $bundleStage | Out-Null

    Write-Host "Publishing ReleaseDeck $version as a self-contained single-file Windows x64 portable..."
    $publishArgs = @(
        'publish', $project,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-p:PublishReadyToRun=false',
        '--nologo',
        '-v:minimal',
        '-o', $publishDir
    )
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & dotnet @publishArgs
        $publishExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorAction
    }
    if ($publishExit -ne 0) { throw "dotnet publish failed with exit code $publishExit" }
    $publishedExe = Join-Path $publishDir 'ReleaseDeck.exe'
    if (-not (Test-Path -LiteralPath $publishedExe)) { throw "Published executable missing: $publishedExe" }

    # Build the portable bundle in staging first.
    Copy-Item -Path (Join-Path $publishDir '*') -Destination $bundleStage -Recurse -Force
    Rename-Item -LiteralPath (Join-Path $bundleStage 'ReleaseDeck.exe') -NewName $artifactExe

    foreach ($doc in @('README.md', 'CHANGELOG.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md')) {
        $source = Join-Path $repo $doc
        if (-not (Test-Path -LiteralPath $source)) { throw "Required document missing: $source" }
        Copy-Item -LiteralPath $source -Destination (Join-Path $bundleStage $doc) -Force
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $bundleStage 'docs') | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'docs\ARCHITECTURE.md'), (Join-Path $repo 'docs\QA-REPORT.md') -Destination (Join-Path $bundleStage 'docs') -Force -ErrorAction Stop
    New-Item -ItemType Directory -Force -Path (Join-Path $bundleStage 'docs\qa') | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $repo 'docs\qa') -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $bundleStage ('docs\qa\' + $_.Name)) -Force
    }
    $licenseDir = Join-Path $bundleStage 'licenses\LiquidGlass'
    New-Item -ItemType Directory -Force -Path $licenseDir | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'third_party\LiquidGlass\LICENSE-MIT.txt') -Destination (Join-Path $licenseDir 'LICENSE-MIT.txt') -Force
    Copy-Item -LiteralPath (Join-Path $repo 'third_party\LiquidGlass\NOTICE.md') -Destination (Join-Path $licenseDir 'NOTICE.md') -Force

    # SHA-256 manifest for every file in the bundle (relative paths, stable order).
    $bundleFiles = Get-ChildItem -LiteralPath $bundleStage -Recurse -File | Sort-Object FullName
    $shaLines = foreach ($file in $bundleFiles) {
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $relative = $file.FullName.Substring($bundleStage.Length + 1).Replace('\', '/')
        "$hash  $relative"
    }
    [System.IO.File]::WriteAllText((Join-Path $bundleStage 'SHA256SUMS.txt'), (($shaLines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))

    # Re-check file naming before publishing into releases\<version>\<artifact>\.
    if ($artifactExe -notmatch '^ReleaseDeck-[0-9]+\.[0-9]+\.[0-9]+(?:beta|rc)[0-9]+-windows-x64-portable\.exe$' -and
        $artifactExe -notmatch '^ReleaseDeck-[0-9]+\.[0-9]+\.[0-9]+-windows-x64-portable\.exe$') {
        throw "Artifact naming does not match the project release convention: $artifactExe"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $bundleStage $artifactExe))) { throw 'Named portable executable missing from staging bundle' }
    if (Get-ChildItem -LiteralPath $releaseRoot -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin @($artifactName) }) {
        Write-Warning "releases\$version already contains other entries. This script replaces only its own portable bundle directory."
    }
    if (Test-Path -LiteralPath $bundleDir) {
        Remove-OwnedDirectory -Path $bundleDir -Parent $releaseRoot -Label 'previous ReleaseDeck portable bundle'
    }
    New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null
    New-Item -ItemType Directory -Force -Path $bundleDir | Out-Null
    Copy-Item -Path (Join-Path $bundleStage '*') -Destination $bundleDir -Recurse -Force

    $targetExe = Join-Path $bundleDir $artifactExe
    if (-not (Test-Path -LiteralPath $targetExe)) { throw "Release artifact missing after publish: $targetExe" }
    $versionEntries = @(Get-ChildItem -LiteralPath $releaseRoot -Force)
    if ($versionEntries.Count -ne 1 -or $versionEntries[0].Name -ne $artifactName) {
        Write-Warning "releases\$version contains entries other than the ReleaseDeck portable bundle."
    }

    if ($Verify) {
        Write-Host 'Running packaged executable smoke probe (real window; glass may be active)...'
        $probeRoot = if (Test-Path -LiteralPath 'E:\MyFiles\Program') { 'E:\MyFiles\Program' } else { $publishDir }
        $probeArgs = @('--auto-exit', '3', '--data-dir', $smokeData, '--root', $probeRoot)
        $smoke = Start-Process -FilePath $targetExe -ArgumentList $probeArgs -PassThru -Wait
        if ($smoke.ExitCode -ne 0) { throw "Packaged smoke probe failed with exit code $($smoke.ExitCode)" }
        $probeFile = Join-Path $smokeData 'logs\live-probe.txt'
        if (-not (Test-Path -LiteralPath $probeFile)) { throw 'Packaged smoke probe did not write live-probe.txt' }
        Get-Content -LiteralPath $probeFile | Select-String -Pattern 'glass|projects=' | ForEach-Object { Write-Host ('  ' + $_.Line) }
        $appLog = Join-Path $smokeData 'logs\app.log'
        if ((Test-Path -LiteralPath $appLog) -and ((Get-Item -LiteralPath $appLog).Length -gt 0)) { throw 'Packaged smoke probe wrote an application error log' }
    }

    $artifactInfo = Get-Item -LiteralPath $targetExe
    Write-Host ''
    Write-Host 'Publish complete:'
    Write-Host "  Version : $version"
    Write-Host "  Artifact: releases\$version\$artifactName\$artifactExe"
    Write-Host "  Size    : $([math]::Round($artifactInfo.Length / 1MB, 2)) MB"
    Write-Host "  Entries : $((Get-ChildItem -LiteralPath $bundleDir -Force | Measure-Object).Count) top-level item(s) in portable folder"
    exit 0
}
catch {
    Write-Error ("Publish failed: " + $_.Exception.Message)
    exit 1
}
finally {
    # Staging is disposable; never touch releases\ or source files here.
    if (Test-Path -LiteralPath $stagingRoot) {
        try {
            $resolved = [System.IO.Path]::GetFullPath($stagingRoot)
            $expected = [System.IO.Path]::GetFullPath((Join-Path $repo 'artifacts')).TrimEnd('\') + '\release-staging'
            if ($resolved.Equals($expected, [System.StringComparison]::OrdinalIgnoreCase)) {
                Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
        catch { }
    }
}
