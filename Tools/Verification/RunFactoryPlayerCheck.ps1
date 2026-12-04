param([switch]$ShowPlayer)
$ErrorActionPreference = 'Stop'
if (-not $ShowPlayer) { throw 'Use -ShowPlayer to observe a rendered interactive Player, not a hidden frame-time sample.' }
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$taskExe = Join-Path $taskRoot 'Builds/LineWatch-Windows/LineWatch.exe'
if (-not (Test-Path -LiteralPath $taskExe)) { throw 'Build the Windows Player first.' }
$taskRunId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$taskLogs = Join-Path $taskRoot "Logs/SingleProcess/Player/$taskRunId"
New-Item -ItemType Directory -Path $taskLogs -Force | Out-Null
$taskReport = Join-Path $taskLogs 'player-check.json'
$taskPlayer = $null
try {
    $taskPlayer = Start-Process -FilePath $taskExe -WorkingDirectory $taskRoot -WindowStyle Normal -PassThru -ArgumentList @(
        '--lw-player-check', ('"' + $taskReport + '"'), '-screen-width', '1280', '-screen-height', '720', '-screen-fullscreen', '0',
        '-force-d3d11', '-logFile', ('"' + (Join-Path $taskLogs 'player.log') + '"'))
    if (-not $taskPlayer.WaitForExit(60000)) { throw 'Player startup/check exceeded 60 seconds.' }
    if (-not (Test-Path -LiteralPath $taskReport)) { throw "Player report missing; inspect $taskLogs/player.log" }
    $taskResult = Get-Content -LiteralPath $taskReport -Raw | ConvertFrom-Json
    if ($taskPlayer.ExitCode -ne 0 -or -not $taskResult.passed) { throw "Player check failed; inspect $taskReport" }
    if (-not (Test-Path -LiteralPath ([IO.Path]::ChangeExtension($taskReport, 'png')))) { throw 'Rendered screenshot missing.' }
    $taskResult.frames | Add-Member -NotePropertyName sampleLimitReached -NotePropertyValue ($taskResult.frames.samples -ge 12000) -Force
    $taskResult.frames | Add-Member -NotePropertyName sampledFrameSeconds -NotePropertyValue ([Math]::Round($taskResult.frames.samples * $taskResult.frames.meanMilliseconds / 1000, 3)) -Force
    $taskResult | Add-Member -NotePropertyName nativeTransportTimeouts -NotePropertyValue (@(Select-String -LiteralPath (Join-Path $taskLogs 'player.log') -Pattern '^Curl error 28:').Count) -Force
    $taskResult | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $taskReport -Encoding utf8
    [pscustomobject]@{ passed = $taskResult.passed; report = $taskReport; screenshot = [IO.Path]::ChangeExtension($taskReport, 'png');
        seconds = $taskResult.seconds; registered = $taskResult.registered; completed = $taskResult.completed; uncertain = $taskResult.uncertain;
        peakJobs = $taskResult.peakJobs; managedErrors = $taskResult.errors; nativeTransportTimeouts = $taskResult.nativeTransportTimeouts;
        uiReady = $taskResult.uiReady; frames = $taskResult.frames } | ConvertTo-Json -Depth 6
} finally {
    if ($null -ne $taskPlayer -and -not $taskPlayer.HasExited) { $taskPlayer.Kill(); $taskPlayer.WaitForExit(5000) | Out-Null }
}
