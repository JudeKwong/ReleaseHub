[CmdletBinding()]
param([string]$RepoRoot = (Split-Path $PSScriptRoot -Parent))

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$app = Join-Path $repo 'src\ReleaseDeck.App\bin\Release\net8.0-windows10.0.19041.0\ReleaseDeck.exe'
$qa = Join-Path $repo ('qa\notify-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force -Path $qa | Out-Null

function Write-Utf8([string]$Path, [string]$Text) {
    $parent = Split-Path -Parent $Path
    if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    [System.IO.File]::WriteAllText($Path, $Text, [System.Text.UTF8Encoding]::new($false))
}
function Read-Text([string]$Path) { return [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8) }

$tcp = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$tcp.Start()
$port = ([System.Net.IPEndPoint]$tcp.LocalEndpoint).Port
$tcp.Stop()

$capture = Join-Path $qa 'request.txt'
$ready = Join-Path $qa 'ready.txt'
$stub = Join-Path $qa 'winisland-stub.ps1'
$stubCode = @'
param([int]$Port, [string]$Capture, [string]$Ready)
$listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
$listener.Start()
[System.IO.File]::WriteAllText($Ready, 'ready')
try {
    $client = $listener.AcceptTcpClient()
    $client.ReceiveTimeout = 5000
    $stream = $client.GetStream()
    $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8, $false, 1024, $true)
    $lines = New-Object System.Collections.Generic.List[string]
    $line = $reader.ReadLine()
    while ($null -ne $line -and $line -ne ''){ $lines.Add($line); $line = $reader.ReadLine() }
    $contentLength = 0
    foreach ($l in $lines) { if ($l -match '^Content-Length:\s*(\d+)$') { $contentLength = [int]$Matches[1] } }
    $chars = New-Object char[] $contentLength
    $read = 0
    while ($read -lt $contentLength) {
        $n = $reader.Read($chars, $read, $contentLength - $read)
        if ($n -le 0) { break }
        $read += $n
    }
    $body = ''
    if ($read -gt 0) { $body = -join $chars[0..($read - 1)] }
    [System.IO.File]::WriteAllText($Capture, (($lines -join "`n") + "`n`n" + $body), [System.Text.Encoding]::UTF8)
    $responseBody = '{"id":"notify-probe","position":1}'
    $response = "HTTP/1.1 200 OK`r`nContent-Type: application/json`r`nContent-Length: $($responseBody.Length)`r`nConnection: close`r`n`r`n$responseBody"
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($response)
    $stream.Write($bytes, 0, $bytes.Length)
    $stream.Flush()
    $client.Close()
}
finally {
    $listener.Stop()
}
'@
Write-Utf8 $stub $stubCode

$dataDir = Join-Path $qa 'data'
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$config = [ordered]@{
    schemaVersion = 1
    scanRoots = @()
    extraProjectPaths = @()
    ignoredPaths = @()
    removedPaths = @()
    projects = @{}
    appearance = [ordered]@{ glassEnabled = $false; glassStyle = 'Natural' }
    notifications = [ordered]@{ windowsToastEnabled = $true; winIslandEnabled = $true; winIslandPort = $port; winIslandTokenEnvironmentVariable = 'RELEASEDECK_WINISLANDS_TOKEN' }
}
Write-Utf8 (Join-Path $dataDir 'config.json') ($config | ConvertTo-Json -Depth 12)
$resultPath = Join-Path $qa 'notify-result.json'
$testToken = 'local-probe-token-12345'
$env:RELEASEDECK_WINISLANDS_TOKEN = $testToken
$stubProcess = $null
$appProcess = $null
try {
    $stubProcess = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File', $stub, '-Port', $port, '-Capture', $capture, '-Ready', $ready) -PassThru -WindowStyle Hidden
    $deadline = (Get-Date).AddSeconds(8)
    while (-not (Test-Path -LiteralPath $ready)) {
        if ((Get-Date) -gt $deadline) { throw 'notification stub did not become ready' }
        Start-Sleep -Milliseconds 80
    }
    $appProcess = Start-Process -FilePath $app -ArgumentList @('--notify-probe', $resultPath, '--data-dir', $dataDir, '--no-glass') -PassThru -Wait
    if ($appProcess.ExitCode -ne 0) { throw "notification probe process exited $($appProcess.ExitCode)" }
    if (-not $stubProcess.WaitForExit(5000)) { throw 'notification stub did not receive a request' }
    if (-not (Test-Path -LiteralPath $resultPath)) { throw 'notification result file missing' }
    if (-not (Test-Path -LiteralPath $capture)) { throw 'WinIslands request capture missing' }
    $result = (Read-Text $resultPath) | ConvertFrom-Json
    $request = Read-Text $capture
    $configText = Read-Text (Join-Path $dataDir 'config.json')
    if (-not ($result.windowsShown -eq $true)) { throw 'Windows notification was not dispatched' }
    if (-not ($result.islandAttempted -eq $true -and $result.islandOk -eq $true)) { throw "WinIslands push failed: $($result.islandMessage)" }
    if ($request -notmatch '(?m)^POST /v1/island/push HTTP/1\.1\r?$') { throw 'WinIslands request path/method mismatch' }
    if ($request -notmatch [regex]::Escape("X-WinIslands-Token: $testToken")) { throw 'WinIslands token header missing or wrong' }
    if ($request -notmatch [regex]::Escape('"id":"releasedeck-notify-probe"')) { throw 'WinIslands payload id missing' }
    if ($request -match '"(buttons|input|click)"\s*:') { throw 'WinIslands payload unexpectedly includes interactive actions' }
    if ($configText -match [regex]::Escape($testToken)) { throw 'test token leaked into app config!' }
    $appLog = Join-Path $dataDir 'logs\app.log'
    if ((Test-Path -LiteralPath $appLog) -and ((Read-Text $appLog) -match [regex]::Escape($testToken))) { throw 'test token leaked into app log!' }
    $summary = [ordered]@{
        passed = $true
        windowsShown = $result.windowsShown
        islandAttempted = $result.islandAttempted
        islandOk = $result.islandOk
        islandMessage = $result.islandMessage
        port = $port
        tokenInConfig = $false
        tokenInAppLog = $false
        requestPreview = ($request -replace $testToken, '***')
    }
    Write-Utf8 (Join-Path $qa 'summary.json') ($summary | ConvertTo-Json -Depth 8)
    Write-Output ("NOTIFICATION QA PASSED - " + $qa)
    exit 0
}
catch {
    Write-Error $_.Exception.Message
    exit 1
}
finally {
    Remove-Item Env:RELEASEDECK_WINISLANDS_TOKEN -ErrorAction SilentlyContinue
    if ($stubProcess -and -not $stubProcess.HasExited) { try { $stubProcess.Kill() } catch { } }
}
