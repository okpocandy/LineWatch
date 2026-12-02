param([switch]$Smoke, [switch]$ShowPlayer)
$ErrorActionPreference = 'Stop'
if (-not $ShowPlayer) { throw 'Use -ShowPlayer for GPU measurement; a hidden Player can skip rendering.' }
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$taskExe = Join-Path $taskRoot 'Builds/Performance-1Cell/LineWatch.exe'
$taskServerDll = Join-Path $taskRoot 'Builds/Performance-Server/LineWatch.Server.dll'
if (-not (Test-Path -LiteralPath $taskExe) -or -not (Test-Path -LiteralPath $taskServerDll)) { throw 'Build the performance Player and server first.' }
$taskRunId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$taskLogs = Join-Path $taskRoot "Logs/Performance/$taskRunId"
New-Item -ItemType Directory -Path $taskLogs -Force | Out-Null
$taskReport = Join-Path $taskLogs 'one-cell.json'
$taskWarmup = if ($Smoke) { 2 } else { 10 }
$taskSeconds = if ($Smoke) { 25 } else { 180 }
$taskServer = $null; $taskPlayer = $null
try {
    # Reserve no existing service: fail if the dedicated benchmark port is already occupied.
    $taskProbe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 5089)
    try { $taskProbe.Start() } finally { $taskProbe.Stop() }
    $taskServer = Start-Process -FilePath (Get-Command dotnet).Source -WorkingDirectory $taskRoot -WindowStyle Hidden -PassThru `
        -ArgumentList @(('"' + $taskServerDll + '"'), '--urls', 'http://127.0.0.1:5089', '--EventFile', ('"' + (Join-Path $taskLogs 'events.jsonl') + '"')) `
        -RedirectStandardOutput (Join-Path $taskLogs 'server.log') -RedirectStandardError (Join-Path $taskLogs 'server-error.log')
    $taskDeadline = [DateTime]::UtcNow.AddSeconds(15); $taskReady = $false
    while (-not $taskReady -and [DateTime]::UtcNow -lt $taskDeadline) {
        if ($taskServer.HasExited) { throw 'Benchmark server exited during startup.' }
        try { $taskHealth = Invoke-RestMethod 'http://127.0.0.1:5089/health' -TimeoutSec 1; $taskReady = $taskHealth.status -eq 'ok' } catch { Start-Sleep -Milliseconds 100 }
    }
    if (-not $taskReady) { throw 'Benchmark server did not become ready.' }
    $taskPlayer = Start-Process -FilePath $taskExe -WorkingDirectory $taskRoot -WindowStyle Normal -PassThru -ArgumentList @(
        '--lw-benchmark', '--lw-quit', '--lw-warmup', $taskWarmup, '--lw-seconds', $taskSeconds, '--lw-report', ('"' + $taskReport + '"'),
        '-screen-width', '1920', '-screen-height', '1080', '-screen-fullscreen', '0', '-force-d3d11', '-logFile', ('"' + (Join-Path $taskLogs 'player.log') + '"'))
    $taskDeadline = [DateTime]::UtcNow.AddSeconds($taskWarmup + $taskSeconds + 45)
    while (-not $taskPlayer.HasExited -and [DateTime]::UtcNow -lt $taskDeadline) { Start-Sleep -Milliseconds 250 }
    if (-not $taskPlayer.HasExited) { throw 'Benchmark Player timed out.' }
    $taskPlayer.WaitForExit()
    if (-not (Test-Path -LiteralPath $taskReport)) { throw "Player produced no report. See $taskLogs" }
    $taskResult = Get-Content -LiteralPath $taskReport -Raw | ConvertFrom-Json
    if ($taskPlayer.ExitCode -ne 0 -or -not $taskResult.succeeded) { throw "Player failed: $($taskResult.failureReason). See $taskReport" }
    if ($taskResult.successfulPosts -lt 1 -or $taskResult.metrics.CompletedProductsAfter -lt 1) { throw 'No real network/dispatch evidence was recorded.' }
    if ($taskResult.metrics.CpuTotalMs.Samples -lt 1 -or $taskResult.metrics.GpuMs.Samples -lt 1) { throw 'CPU/GPU timing unsupported; preserve the report but do not claim a baseline.' }
    if ($Smoke -and $taskResult.frameBaselineReady) { throw 'A short smoke run was mislabelled as the three-minute baseline.' }
    if (-not $Smoke -and -not $taskResult.frameBaselineReady) { throw 'Three-minute frame baseline conditions were not met; preserve the report.' }
    $taskSpeeds = $taskResult.metrics.Environment
    if (@($taskSpeeds.ScaraRotaryDegreesPerSecond | Where-Object { [Math]::Abs($_ - 180) -gt .00001 }).Count -gt 0 -or
        [Math]::Abs($taskSpeeds.ScaraSlideMetresPerSecond - .3) -gt .00001 -or
        @($taskSpeeds.FanucDegreesPerSecond | Where-Object { [Math]::Abs($_ - 120) -gt .00001 }).Count -gt 0) { throw 'The requested 6x robot speed profile was not recorded.' }
    [PSCustomObject]@{ passed = $true; smoke = [bool]$Smoke; frameBaselineReady = $taskResult.frameBaselineReady;
        measuredSeconds = $taskResult.metrics.ActualSeconds; samples = $taskResult.metrics.FrameIntervalMs.Samples;
        cpuSamples = $taskResult.metrics.CpuTotalMs.Samples; gpuSamples = $taskResult.metrics.GpuMs.Samples;
        completed = $taskResult.metrics.CompletedProductsAfter; successfulPosts = $taskResult.successfulPosts;
        replenishedProducts = $taskResult.replenishedProducts; playerExitCode = $taskPlayer.ExitCode; report = $taskReport } | ConvertTo-Json -Compress
}
finally {
    # Only processes created above belong to this run.
    if ($null -ne $taskPlayer -and -not $taskPlayer.HasExited) { Stop-Process -Id $taskPlayer.Id }
    if ($null -ne $taskServer -and -not $taskServer.HasExited) { Stop-Process -Id $taskServer.Id }
}
