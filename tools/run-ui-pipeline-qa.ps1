[CmdletBinding()]
param(
    [string]$RepoRoot = (Split-Path $PSScriptRoot -Parent),
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$app = Join-Path $repo 'src\ReleaseDeck.App\bin\Release\net8.0-windows10.0.19041.0\ReleaseDeck.exe'
$fakeGh = Join-Path $repo 'tools\FakeGh\bin\Release\net8.0\FakeGh.exe'
$qa = Join-Path $repo ('qa\ui-pipeline-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force -Path $qa | Out-Null

function Write-Utf8([string]$Path, [string]$Text) {
    $parent = Split-Path -Parent $Path
    if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    [System.IO.File]::WriteAllText($Path, $Text, [System.Text.UTF8Encoding]::new($false))
}

function Read-Text([string]$Path) {
    return [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
}

function Read-Json([string]$Path) {
    return (Read-Text $Path | ConvertFrom-Json)
}

function Invoke-Git([string]$Directory, [string[]]$Arguments) {
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & git -C $Directory @Arguments 2>&1
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorAction
    }
    if ($code -ne 0) { throw "git $($Arguments -join ' ') failed: $($output -join [Environment]::NewLine)" }
    return ($output -join [Environment]::NewLine)
}

function Assert([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "QA assertion failed: $Message" }
}

function New-FixtureProject {
    param(
        [string]$ScanRoot,
        [string]$Name,
        [string]$Version,
        [bool]$ChangelogHasCurrent,
        [string]$RemoteRepo,
        [switch]$StrayArtifact
    )
    $dir = Join-Path $ScanRoot $Name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net8.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <AssemblyName>$Name</AssemblyName>
    <Version>$Version</Version>
    <InformationalVersion>$Version</InformationalVersion>
  </PropertyGroup>
</Project>
"@
    Write-Utf8 (Join-Path $dir "src\$Name\$Name.csproj") $csproj
    Write-Utf8 (Join-Path $dir 'README.md') "# $Name`n`n当前版本：**$Version**`n"
    $changelog = if ($ChangelogHasCurrent) {
        "# Changelog`n`n## $Version · 2026-12-26`n`n- current release entry`n`n## 0.9.0 · 2026-01-01`n`n- older entry`n"
    } else {
        "# Changelog`n`n## 0.9.0 · 2026-01-01`n`n- older entry`n"
    }
    Write-Utf8 (Join-Path $dir 'CHANGELOG.md') $changelog
    Write-Utf8 (Join-Path $dir '.gitignore') "releases/`n"
    Write-Utf8 (Join-Path $dir "releases\$Version\portable\$Name.exe") 'packaged-portable-binary'
    Write-Utf8 (Join-Path $dir "releases\$Version\$Name-$Version-windows-installer.msi") 'installer-bytes'
    Write-Utf8 (Join-Path $dir "releases\$Version\$Name-$Version-source.zip") 'source-archive'
    Invoke-Git $dir @('init', '-q', '-b', 'main') | Out-Null
    Invoke-Git $dir @('config', 'user.name', 'ReleaseDeck QA') | Out-Null
    Invoke-Git $dir @('config', 'user.email', 'releasedeck-qa@example.invalid') | Out-Null
    Invoke-Git $dir @('config', 'core.autocrlf', 'false') | Out-Null
    Invoke-Git $dir @('remote', 'add', 'origin', "https://github.com/$RemoteRepo.git") | Out-Null
    Invoke-Git $dir @('add', '-A') | Out-Null
    Invoke-Git $dir @('commit', '-q', '-m', 'fixture baseline') | Out-Null
    if ($StrayArtifact) {
        Write-Utf8 (Join-Path $dir 'stray-build.tmp') 'stray-build-artifact'
    }
    return $dir
}

function Write-QaConfig {
    param([string]$DataDir, [string]$ScanRoot, [string]$ProjectDir, [string]$RemoteRepo)
    $policy = [ordered]@{
        repository      = $RemoteRepo
        releaseFolder   = 'releases'
        localKeep       = @('portable/**')
        changelogPath   = 'CHANGELOG.md'
        tagTemplate     = 'v{version}'
        changelogHeadingTemplate = '## {version} · {date}'
    }
    $projects = [ordered]@{}
    $projects[$ProjectDir] = $policy
    $config = [ordered]@{
        schemaVersion    = 1
        scanRoots        = @($ScanRoot)
        extraProjectPaths = @()
        ignoredPaths     = @()
        removedPaths     = @()
        projects         = $projects
        appearance       = [ordered]@{ glassEnabled = $false; glassStyle = 'Natural' }
        notifications    = [ordered]@{ windowsToastEnabled = $false; winIslandEnabled = $false; winIslandPort = 9840; winIslandTokenEnvironmentVariable = 'RELEASEDECK_WINISLANDS_TOKEN' }
    }
    New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
    Write-Utf8 (Join-Path $DataDir 'config.json') ($config | ConvertTo-Json -Depth 20)
}

function Write-FakeState {
    param([string]$Path, [string]$Repo, [string[]]$Tags, [string]$InjectExtra = '', [string]$InjectMissing = '')
    $state = [ordered]@{
        repo = $Repo
        tags = @($Tags)
        releases = @()
        nextId = 101
        injectMissingAsset = if ($InjectMissing) { $InjectMissing } else { $null }
        injectExtraAsset = if ($InjectExtra) { $InjectExtra } else { $null }
    }
    Write-Utf8 $Path ($state | ConvertTo-Json -Depth 20)
}

function Invoke-UiPipeline {
    param(
        [string]$ScanRoot,
        [string]$ProjectDir,
        [string]$ProjectName,
        [string]$RemoteRepo,
        [string]$Label,
        [string]$FakeStatePath = '',
        [string]$CleanTestUntracked = ''
    )
    $dataDir = Join-Path $qa "$Label-data"
    $resultPath = Join-Path $qa "$Label-result.json"
    Write-QaConfig -DataDir $dataDir -ScanRoot $ScanRoot -ProjectDir $ProjectDir -RemoteRepo $RemoteRepo
    if ($FakeStatePath) { $env:FAKE_GH_STATE = $FakeStatePath } else { Remove-Item Env:FAKE_GH_STATE -ErrorAction SilentlyContinue }
    Remove-Item Env:FAKE_GH_FAIL_CREATE -ErrorAction SilentlyContinue
    $args = @('--ui-pipeline-test', $resultPath, '--ui-pipeline-project', $ProjectName, '--root', $ScanRoot, '--data-dir', $dataDir, '--no-glass', '--gh-exe', $fakeGh)
    if ($CleanTestUntracked) { $args += @('--ui-clean-test-untracked', $CleanTestUntracked) }
    $p = Start-Process -FilePath $app -ArgumentList $args -PassThru -Wait
    Assert ($p.ExitCode -eq 0) "app process for $Label exited with $($p.ExitCode)"
    Assert (Test-Path -LiteralPath $resultPath) "result file for $Label exists"
    return Read-Json $resultPath
}

try {
    if (-not $SkipBuild) {
        & dotnet build (Join-Path $repo 'src\ReleaseDeck.App\ReleaseDeck.App.csproj') -c Release --nologo -v:minimal | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'app build failed' }
        & dotnet build (Join-Path $repo 'tools\FakeGh\FakeGh.csproj') -c Release --nologo -v:minimal | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'fake gh build failed' }
    }
    Assert (Test-Path -LiteralPath $app) "app exe not found: $app"
    Assert (Test-Path -LiteralPath $fakeGh) "fake gh exe not found: $fakeGh"

    $summary = [ordered]@{ startedAt = (Get-Date).ToString('o'); qaDirectory = $qa; scenarios = [ordered]@{} }

    # 1) Beta: uses existing artifacts, previewed CHANGELOG write, no remote; no local file is ever deleted.
    $scan1 = Join-Path $qa 'beta-root'
    $betaDir = New-FixtureProject -ScanRoot $scan1 -Name 'BetaApp' -Version '1.0.0beta1' -ChangelogHasCurrent $false -RemoteRepo 'example/BetaApp'
    $beta = Invoke-UiPipeline -ScanRoot $scan1 -ProjectDir $betaDir -ProjectName 'BetaApp' -RemoteRepo 'example/BetaApp' -Label 'beta'
    $bSteps = @{}; foreach ($s in $beta.steps) { $bSteps[$s.kind] = $s.status }
    Assert ($beta.outcome -eq 'Succeeded') "beta outcome should be Succeeded, got $($beta.outcome): $($beta.summary) $($beta.error)"
    Assert ($beta.steps.Count -eq 5 -and @($beta.steps | Where-Object { $_.kind -eq 'Cleanup' }).Count -eq 0) "beta has five steps and no cleanup step"
    Assert ($bSteps['Preflight'] -eq 'Done' -and $bSteps['PrepareArtifacts'] -eq 'Done' -and $bSteps['Changelog'] -eq 'Done') "beta local steps should be Done without build/package commands"
    Assert ($bSteps['GitHubRelease'] -eq 'Skipped' -and $bSteps['VerifyRemote'] -eq 'Skipped') "beta remote steps must be skipped"
    Assert ((Read-Text (Join-Path $betaDir 'CHANGELOG.md')).Contains('## 1.0.0beta1')) "beta CHANGELOG was written after preview"
    $betaKeep = Join-Path $betaDir 'releases\1.0.0beta1\portable\BetaApp.exe'
    Assert (Test-Path -LiteralPath $betaKeep) "beta minimal portable artifact remains"
    Assert (Test-Path -LiteralPath (Join-Path $betaDir 'releases\1.0.0beta1\BetaApp-1.0.0beta1-windows-installer.msi')) "beta pre-existing MSI was not auto-deleted"
    Assert (Test-Path -LiteralPath (Join-Path $betaDir 'releases\1.0.0beta1\BetaApp-1.0.0beta1-source.zip')) "beta pre-existing ZIP was not auto-deleted"
    Assert ($beta.releaseFiles.Count -eq 3) "beta keeps all pre-existing artifacts; no remote copy exists to justify deletion"
    Assert (Test-Path -LiteralPath $beta.logFile) "beta log file exists"
    $summary.scenarios.beta = [ordered]@{ outcome = $beta.outcome; runId = $beta.runId; releaseFiles = $beta.releaseFiles; steps = $beta.steps }

    # 2) Formal with clean tree + existing CHANGELOG: draft upload, readback, second confirm, publish, readback; local files stay untouched.
    $scan2 = Join-Path $qa 'formal-root'
    $formalDir = New-FixtureProject -ScanRoot $scan2 -Name 'ReleaseApp' -Version '2.0.0' -ChangelogHasCurrent $true -RemoteRepo 'example/ReleaseApp'
    $formalChangelogBefore = Read-Text (Join-Path $formalDir 'CHANGELOG.md')
    $formalState = Join-Path $qa 'formal-gh-state.json'
    Write-FakeState -Path $formalState -Repo 'example/ReleaseApp' -Tags @('v2.0.0')
    $formal = Invoke-UiPipeline -ScanRoot $scan2 -ProjectDir $formalDir -ProjectName 'ReleaseApp' -RemoteRepo 'example/ReleaseApp' -Label 'formal' -FakeStatePath $formalState
    $fSteps = @{}; foreach ($s in $formal.steps) { $fSteps[$s.kind] = $s.status }
    Assert ($formal.outcome -eq 'Succeeded') "formal outcome should be Succeeded, got $($formal.outcome): $($formal.summary) $($formal.error)"
    Assert ($formal.steps.Count -eq 5 -and @($formal.steps | Where-Object { $_.status -ne 'Done' }).Count -eq 0) "all five formal steps should be Done"
    Assert ($formal.tag -eq 'v2.0.0' -and $formal.repo -eq 'example/ReleaseApp') "formal run records repo + tag"
    Assert ($formal.releaseFiles.Count -eq 3) "formal run leaves all local pre-existing artifacts untouched"
    Assert (Test-Path -LiteralPath (Join-Path $formalDir 'releases\2.0.0\ReleaseApp-2.0.0-windows-installer.msi')) "formal MSI is not deleted after remote verification"
    $formalStateAfter = Read-Json $formalState
    Assert ($formalStateAfter.releases.Count -eq 1) "fake remote has exactly one release"
    $fr = $formalStateAfter.releases[0]
    Assert ($fr.tagName -eq 'v2.0.0' -and $fr.draft -eq $false) "release is published after second confirmation"
    Assert ($fr.assets.Count -eq 3 -and (@($fr.assets | Where-Object { $_.name -notin @('ReleaseApp.exe', 'ReleaseApp-2.0.0-windows-installer.msi', 'ReleaseApp-2.0.0-source.zip') }).Count -eq 0)) "remote asset manifest contains the intended three full assets"
    Assert ((Read-Text (Join-Path $formalDir 'CHANGELOG.md')) -eq $formalChangelogBefore) "existing CHANGELOG section was not written again"
    Assert ($formal.releaseUrl -like 'https://github.com/example/ReleaseApp/releases/tag/v2.0.0') "run carries verified release URL"
    Assert (Test-Path -LiteralPath $formal.logFile) "formal log file exists"
    $summary.scenarios.formal = [ordered]@{ outcome = $formal.outcome; runId = $formal.runId; releaseUrl = $formal.releaseUrl; releaseFiles = $formal.releaseFiles; remoteAssets = @($fr.assets | ForEach-Object { $_.name }); steps = $formal.steps }

    # 3) Mismatch: fake remote injects an extra asset; verify must fail closed (still draft; local files untouched).
    $scan3 = Join-Path $qa 'mismatch-root'
    $mismatchDir = New-FixtureProject -ScanRoot $scan3 -Name 'ReleaseApp' -Version '2.0.0' -ChangelogHasCurrent $true -RemoteRepo 'example/ReleaseApp'
    $mismatchState = Join-Path $qa 'mismatch-gh-state.json'
    Write-FakeState -Path $mismatchState -Repo 'example/ReleaseApp' -Tags @('v2.0.0') -InjectExtra 'unexpected-extra.bin'
    $mismatch = Invoke-UiPipeline -ScanRoot $scan3 -ProjectDir $mismatchDir -ProjectName 'ReleaseApp' -RemoteRepo 'example/ReleaseApp' -Label 'mismatch' -FakeStatePath $mismatchState
    $mSteps = @{}; foreach ($s in $mismatch.steps) { $mSteps[$s.kind] = $s.status }
    Assert ($mismatch.outcome -eq 'Failed') "mismatch outcome should be Failed, got $($mismatch.outcome)"
    Assert ($mSteps['GitHubRelease'] -eq 'Done' -and $mSteps['VerifyRemote'] -eq 'Failed') "mismatch fails at remote verification"
    Assert ($mismatch.steps.Count -eq 5 -and @($mismatch.steps | Where-Object { $_.kind -eq 'Cleanup' }).Count -eq 0) "mismatch has no cleanup step"
    $mState = Read-Json $mismatchState
    Assert ($mState.releases.Count -eq 1 -and $mState.releases[0].draft -eq $true) "mismatch leaves Release as draft, never publishes"
    Assert (Test-Path -LiteralPath (Join-Path $mismatchDir 'releases\2.0.0\ReleaseApp-2.0.0-windows-installer.msi')) "mismatch leaves local installer untouched"
    Assert ($null -eq $mismatch.pendingReleaseId) "failed verification clears pending publish state"
    $summary.scenarios.mismatch = [ordered]@{ outcome = $mismatch.outcome; summary = $mismatch.summary; steps = $mismatch.steps; draft = $mState.releases[0].draft }

    # 4) CHANGELOG write makes tree dirty: pipeline pauses before any remote write instead of auto-committing.
    $scan4 = Join-Path $qa 'pause-root'
    $pauseDir = New-FixtureProject -ScanRoot $scan4 -Name 'PauseApp' -Version '2.0.1' -ChangelogHasCurrent $false -RemoteRepo 'example/PauseApp'
    $pauseState = Join-Path $qa 'pause-gh-state.json'
    Write-FakeState -Path $pauseState -Repo 'example/PauseApp' -Tags @('v2.0.1')
    $pause = Invoke-UiPipeline -ScanRoot $scan4 -ProjectDir $pauseDir -ProjectName 'PauseApp' -RemoteRepo 'example/PauseApp' -Label 'pause' -FakeStatePath $pauseState
    $pSteps = @{}; foreach ($s in $pause.steps) { $pSteps[$s.kind] = $s.status }
    Assert ($pause.outcome -eq 'InProgress' -and $pause.awaitingCleanGit -eq $true) "dirty-after-CHANGELOG pauses with awaitingCleanGit=true"
    Assert ($pSteps['Changelog'] -eq 'Done' -and $pSteps['GitHubRelease'] -eq 'Blocked') "pause occurs before the remote step"
    $pState = Read-Json $pauseState
    Assert ($pState.releases.Count -eq 0) "pause writes nothing to remote"
    Assert ((Read-Text (Join-Path $pauseDir 'CHANGELOG.md')).Contains('## 2.0.1')) "pause follows a real CHANGELOG write"
    Assert (Test-Path -LiteralPath (Join-Path $pauseDir 'releases\2.0.1\PauseApp-2.0.1-windows-installer.msi')) "pause leaves local artifacts untouched"
    Assert (@(Invoke-Git $pauseDir @('status', '--porcelain')).Trim().Length -gt 0) "fixture proves dirty tree after CHANGELOG write"
    $summary.scenarios.pause = [ordered]@{ outcome = $pause.outcome; awaitingCleanGit = $pause.awaitingCleanGit; steps = $pause.steps; remoteReleases = $pState.releases.Count }

    # 5) Pause because of a fixture-created untracked artifact; the harness removes that artifact
    #    (simulating the user cleaning the tree) and resumes without creating a new run/upload.
    $scan5 = Join-Path $qa 'resume-root'
    $resumeDir = New-FixtureProject -ScanRoot $scan5 -Name 'ResumeApp' -Version '2.1.0' -ChangelogHasCurrent $true -RemoteRepo 'example/ResumeApp' -StrayArtifact
    $resumeState = Join-Path $qa 'resume-gh-state.json'
    Write-FakeState -Path $resumeState -Repo 'example/ResumeApp' -Tags @('v2.1.0')
    $resume = Invoke-UiPipeline -ScanRoot $scan5 -ProjectDir $resumeDir -ProjectName 'ResumeApp' -RemoteRepo 'example/ResumeApp' -Label 'resume' -FakeStatePath $resumeState -CleanTestUntracked (Join-Path $resumeDir 'stray-build.tmp')
    $rrSteps = @{}; foreach ($s in $resume.steps) { $rrSteps[$s.kind] = $s.status }
    Assert ($resume.outcome -eq 'Succeeded' -and $resume.awaitingCleanGit -eq $false) "resume after cleaning an untracked artifact completes without a new run"
    Assert ($resume.steps.Count -eq 5 -and @($resume.steps | Where-Object { $_.status -ne 'Done' }).Count -eq 0) "resume completes all five steps"
    Assert (-not (Test-Path -LiteralPath (Join-Path $resumeDir 'stray-build.tmp'))) "fixture-created untracked artifact was removed before resume"
    $rState = Read-Json $resumeState
    Assert ($rState.releases.Count -eq 1 -and $rState.releases[0].draft -eq $false -and $rState.releases[0].tagName -eq 'v2.1.0') "resume publishes the same release after the clean-Git pause"
    Assert ($resume.releaseFiles.Count -eq 3) "resume flow completes verification and leaves local files untouched"
    $summary.scenarios.resume = [ordered]@{ outcome = $resume.outcome; runId = $resume.runId; releaseUrl = $resume.releaseUrl; awaitingCleanGit = $resume.awaitingCleanGit; steps = $resume.steps }

    $summary.finishedAt = (Get-Date).ToString('o')
    $summary.passed = $true
    Write-Utf8 (Join-Path $qa 'summary.json') ($summary | ConvertTo-Json -Depth 20)
    Write-Output ("UI PIPELINE QA PASSED · " + $qa)
    exit 0
}
catch {
    $failure = [ordered]@{ passed = $false; error = $_.Exception.Message; qaDirectory = $qa; finishedAt = (Get-Date).ToString('o') }
    Write-Utf8 (Join-Path $qa 'summary.json') ($failure | ConvertTo-Json -Depth 10)
    Write-Error $_.Exception.Message
    exit 1
}
finally {
    Remove-Item Env:FAKE_GH_STATE -ErrorAction SilentlyContinue
    Remove-Item Env:FAKE_GH_FAIL_CREATE -ErrorAction SilentlyContinue
}
