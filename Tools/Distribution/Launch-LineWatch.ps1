param([switch]$Check)
$ErrorActionPreference = 'Stop'
$taskRoot = $PSScriptRoot
$taskPlayerExe = Join-Path $taskRoot 'LineWatch.exe'
$taskServerExe = Join-Path $taskRoot 'Server/LineWatch.Server.exe'
foreach ($taskFile in @($taskPlayerExe, $taskServerExe)) {
    if (-not (Test-Path -LiteralPath $taskFile)) { throw "Package file missing: $taskFile. Extract the whole package first." }
}
# Refuse occupied ports. Never reuse or terminate an unrelated server.
$taskProbe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 5080)
try { $taskProbe.Start() } catch { throw 'Port 5080 is already in use. Close your existing service before starting this package.' } finally { $taskProbe.Stop() }
$taskRunId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$taskLogs = Join-Path $taskRoot "Logs/$taskRunId"
New-Item -ItemType Directory -Path $taskLogs -Force | Out-Null
$taskServer = $null; $taskPlayer = $null
$taskLastState = $null; $taskFreshness = $null; $taskSawRunning = $false
$taskRevisions = [Collections.Generic.HashSet[long]]::new()
try {
    Write-Host 'Starting the local LineWatch server...'
    $taskServer = Start-Process -FilePath $taskServerExe -WorkingDirectory (Split-Path $taskServerExe) -WindowStyle Hidden -PassThru -ArgumentList @(
        '--urls', 'http://127.0.0.1:5080', '--EventFile', ('"' + (Join-Path $taskLogs 'events.jsonl') + '"')) `
        -RedirectStandardOutput (Join-Path $taskLogs 'server.log') -RedirectStandardError (Join-Path $taskLogs 'server-error.log')
    $taskDeadline = [DateTime]::UtcNow.AddSeconds(15); $taskHealth = $null
    while ($null -eq $taskHealth -and [DateTime]::UtcNow -lt $taskDeadline) {
        if ($taskServer.HasExited) { throw "The server exited during startup. See $taskLogs/server-error.log" }
        try {
            $taskResponse = Invoke-RestMethod 'http://127.0.0.1:5080/health' -TimeoutSec 1
            if ($taskResponse.status -eq 'ok' -and $taskResponse.serverInstanceId) { $taskHealth = $taskResponse }
        } catch { Start-Sleep -Milliseconds 100 }
    }
    if ($null -eq $taskHealth -or $taskServer.HasExited) { throw 'The local server did not become ready.' }
    $taskPlayerArgs = @('-screen-width', '1280', '-screen-height', '720', '-screen-fullscreen', '0', '-force-d3d11',
        '-logFile', ('"' + (Join-Path $taskLogs 'player.log') + '"'))
    if ($Check) { $taskPlayerArgs += @('--lw-player-check', ('"' + (Join-Path $taskLogs 'player-check.json') + '"')) }
    Write-Host 'Server ready. Opening LineWatch. Close the Player to finish this session.'
    $taskPlayer = Start-Process -FilePath $taskPlayerExe -WorkingDirectory $taskRoot -WindowStyle Normal -PassThru -ArgumentList $taskPlayerArgs
    $taskDeadline = [DateTime]::UtcNow.AddSeconds(65); $taskNextRead = [DateTime]::MinValue; $taskServerExitReported = $false
    while (-not $taskPlayer.HasExited) {
        if ($taskServer.HasExited -and -not $taskServerExitReported) {
            Write-Warning 'The server stopped. The Player keeps its current work in local mode.'
            $taskServerExitReported = $true
        }
        if ($Check) {
            if ([DateTime]::UtcNow -gt $taskDeadline) { throw 'The packaged Player check timed out.' }
            if (-not $taskServer.HasExited -and [DateTime]::UtcNow -ge $taskNextRead) {
                $taskNextRead = [DateTime]::UtcNow.AddMilliseconds(500)
                try {
                    $taskState = Invoke-RestMethod 'http://127.0.0.1:5080/api/cells/LineWatchFactory/state' -TimeoutSec 1
                    $taskStatus = Invoke-RestMethod 'http://127.0.0.1:5080/api/cells/LineWatchFactory/state/freshness' -TimeoutSec 1
                    $taskLastState = $taskState; $taskFreshness = $taskStatus
                    $taskSawRunning = $taskSawRunning -or $taskState.snapshot.state -eq 'Running'
                    $taskRevisions.Add([long]$taskState.revision) | Out-Null
                } catch { } # A 404 before the first Unity state is expected.
            }
        }
        Start-Sleep -Milliseconds 100
    }
    $taskPlayer.WaitForExit()
    if ($Check) {
        $taskPlayerReport = Join-Path $taskLogs 'player-check.json'
        if (-not (Test-Path -LiteralPath $taskPlayerReport)) { throw 'Player report missing.' }
        $taskResult = Get-Content -LiteralPath $taskPlayerReport -Raw | ConvertFrom-Json
        $taskSnapshot = $taskLastState.snapshot
        $taskConnected = $null -ne $taskLastState -and $taskLastState.serverInstanceId -eq $taskHealth.serverInstanceId -and `
            $taskFreshness.isStale -eq $false -and $taskRevisions.Count -gt 1 -and $taskSawRunning -and `
            $taskSnapshot.robots.Count -eq 5 -and $taskSnapshot.products.records.Count -eq 18 -and `
            $taskSnapshot.factory.branches.Count -eq 3 -and $taskSnapshot.factory.continuousOperation -eq $true -and `
            $taskSnapshot.factory.uncertainIds.Count -eq 0
        $taskTimeouts = @(Select-String -LiteralPath (Join-Path $taskLogs 'player.log') -Pattern '^Curl error 28:').Count
        $taskCheck = [pscustomobject]@{ passed = ($taskPlayer.ExitCode -eq 0 -and $taskResult.passed -and $taskConnected -and $taskTimeouts -eq 0);
            connected = $taskConnected; serverInstanceId = $taskHealth.serverInstanceId; revisionsObserved = $taskRevisions.Count;
            lastRevision = $taskLastState.revision; robots = $taskSnapshot.robots.Count; registered = $taskSnapshot.products.records.Count;
            branches = $taskSnapshot.factory.branches.Count; uncertain = $taskSnapshot.factory.uncertainIds.Count;
            managedErrors = $taskResult.errors; nativeTransportTimeouts = $taskTimeouts; uiReady = $taskResult.uiReady;
            logs = $taskLogs; uiInputInjected = $false; remoteCommandsSent = 0 }
        $taskLastState | ConvertTo-Json -Depth 32 | Set-Content -LiteralPath (Join-Path $taskLogs 'server-last-state.json') -Encoding UTF8
        $taskCheck | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $taskLogs 'package-check.json') -Encoding UTF8
        $taskCheck | ConvertTo-Json -Depth 6
        if (-not $taskCheck.passed) { throw "Packaged server/Player check failed. See $taskLogs" }
    }
} finally {
    # Handles refer only to processes created by this invocation; never search/kill by process name.
    if ($Check -and $null -ne $taskPlayer -and -not $taskPlayer.HasExited) { $taskPlayer.Kill(); $taskPlayer.WaitForExit(5000) | Out-Null }
    if ($null -ne $taskServer -and -not $taskServer.HasExited) { $taskServer.Kill(); $taskServer.WaitForExit(5000) | Out-Null }
    Write-Host "Session finished. Logs: $taskLogs"
}
