param([ValidateSet('State', 'Commands', 'Events')][string]$Mode = 'State')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$taskProject = Join-Path $taskRoot 'Server/LineWatch.Server'
$taskDll = Join-Path $taskProject 'bin/Debug/net11.0/LineWatch.Server.dll'
if (-not (Test-Path -LiteralPath $taskDll)) { throw 'Build Server/LineWatch.Server first.' }
$taskLogs = Join-Path $taskRoot 'Logs/LW16'
New-Item -ItemType Directory -Path $taskLogs -Force | Out-Null
$taskOut = Join-Path $taskLogs 'server-stdout.log'
$taskErr = Join-Path $taskLogs 'server-stderr.log'
$taskEventFile = Join-Path $taskLogs "events-$([Guid]::NewGuid().ToString('N')).jsonl"
$taskProcess = $null
$taskClient = [Net.Http.HttpClient]::new()
$taskClient.Timeout = [TimeSpan]::FromSeconds(5)
function Assert-Result([bool]$valid, [string]$message) { if (-not $valid) { throw $message } }
function New-CellSnapshot {
    return @{ state = 'Stopped'; sessionId = [Guid]::NewGuid().ToString('D'); robots = @(
        @{ id = 'SCARA-01'; kind = 'SCARA'; state = 'Idle'; step = '대기'; heldProductId = $null },
        @{ id = 'FANUC-01'; kind = 'FANUC'; state = 'Idle'; step = '대기'; heldProductId = $null }
    ); handoffProductId = $null; faultReason = $null }
}
function Send-Request([string]$method, [string]$path, [string]$json = '') {
    if ($method -eq 'POST' -and $path.EndsWith('/state')) {
        $taskStatePayload = $null
        try { $taskStatePayload = $json | ConvertFrom-Json } catch { } # Preserve the deliberate malformed-JSON case.
        if ($null -ne $taskStatePayload -and -not $taskStatePayload.PSObject.Properties['expectedRevision']) {
            $taskWriteContext = (Send-Request 'GET' $path).body | ConvertFrom-Json
            $taskStatePayload | Add-Member -NotePropertyName expectedServerInstanceId -NotePropertyValue $taskWriteContext.serverInstanceId
            $taskStatePayload | Add-Member -NotePropertyName expectedRevision -NotePropertyValue $taskWriteContext.revision
            $json = $taskStatePayload | ConvertTo-Json -Depth 12 -Compress
        }
    }
    # Bind fixture requests to this server/cell session; retry bodies keep the same fixture session.
    if ($method -eq 'POST' -and ($path.EndsWith('/commands') -or $path.EndsWith('/result'))) {
        $taskPayload = $json | ConvertFrom-Json
        if (-not $taskPayload.PSObject.Properties['serverInstanceId']) {
            $taskPayload | Add-Member -NotePropertyName serverInstanceId -NotePropertyValue $taskServerId
        }
        if ($path.EndsWith('/commands') -and -not $taskPayload.PSObject.Properties['sessionId']) {
            $taskContext = Send-Request 'GET' ($path.Substring(0, $path.Length - '/commands'.Length) + '/state')
            $taskSessionId = if ($taskContext.status -eq 200) { ($taskContext.body | ConvertFrom-Json).snapshot.sessionId } else { [Guid]::NewGuid().ToString('D') }
            $taskPayload | Add-Member -NotePropertyName sessionId -NotePropertyValue $taskSessionId
        }
        $json = $taskPayload | ConvertTo-Json -Depth 8 -Compress
    }
    $taskRequest = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($method), "$taskBase$path")
    if ($method -eq 'POST') { $taskRequest.Content = [Net.Http.StringContent]::new($json, [Text.Encoding]::UTF8, 'application/json') }
    $taskResponse = $null
    try {
        $taskResponse = $taskClient.SendAsync($taskRequest).GetAwaiter().GetResult()
        return @{ status = [int]$taskResponse.StatusCode; body = $taskResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult(); location = $taskResponse.Headers.Location }
    }
    finally { if ($null -ne $taskResponse) { $taskResponse.Dispose() }; $taskRequest.Dispose() }
}
try {
    $taskProcess = Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @($taskDll, '--urls', 'http://127.0.0.1:0', '--EventFile', $taskEventFile) `
        -WorkingDirectory $taskProject -WindowStyle Hidden -RedirectStandardOutput $taskOut -RedirectStandardError $taskErr -PassThru
    $taskWatch = [Diagnostics.Stopwatch]::StartNew()
    $taskBase = $null
    while ($null -eq $taskBase) {
        if ($taskProcess.HasExited) { throw "Server exited: $(Get-Content -LiteralPath $taskErr -Raw)" }
        if (Test-Path -LiteralPath $taskOut) {
            $taskLogText = Get-Content -LiteralPath $taskOut -Raw
            if (-not [string]::IsNullOrEmpty($taskLogText)) {
                $taskMatch = [regex]::Match($taskLogText, 'Now listening on:\s+(http://127\.0\.0\.1:\d+)')
                if ($taskMatch.Success) { $taskBase = $taskMatch.Groups[1].Value }
            }
        }
        Assert-Result ($taskWatch.Elapsed.TotalSeconds -lt 15) 'Server startup timeout.'
        if ($null -eq $taskBase) { Start-Sleep -Milliseconds 50 }
    }
    $taskHealth = Send-Request 'GET' '/health'
    $taskServerId = ($taskHealth.body | ConvertFrom-Json).serverInstanceId
    Assert-Result ($taskHealth.status -eq 200 -and ($taskHealth.body | ConvertFrom-Json).status -eq 'ok') 'Health check failed.'
    $taskSnapshot = New-CellSnapshot
    if ($Mode -eq 'State') {
        $taskMissing = Send-Request 'GET' '/api/cells/LineWatchCell/state'
        Assert-Result ($taskMissing.status -eq 404) 'Unknown state was represented as an empty/healthy state.'
        $taskPosted = Send-Request 'POST' '/api/cells/LineWatchCell/state' ($taskSnapshot | ConvertTo-Json -Depth 6 -Compress)
        Assert-Result ($taskPosted.status -eq 200) 'Initial state was not accepted.'
        $taskGet = Send-Request 'GET' '/api/cells/LineWatchCell/state'
        $taskRead = $taskGet.body | ConvertFrom-Json
        Assert-Result ($taskGet.status -eq 200 -and $taskRead.cellId -eq 'LineWatchCell' -and $taskRead.snapshot.state -eq 'Stopped' -and
            $taskRead.snapshot.robots.Count -eq 2 -and $taskRead.receivedAtUtc) 'Stored state/receipt mismatch.'
        $taskSnapshot.state = 'Running'; $taskSnapshot.robots[0].state = 'Running'; $taskSnapshot.robots[0].step = '투입 접근'
        $taskUpdated = Send-Request 'POST' '/api/cells/LineWatchCell/state' ($taskSnapshot | ConvertTo-Json -Depth 6 -Compress)
        $taskLatest = Send-Request 'GET' '/api/cells/LineWatchCell/state'
        $taskRead = $taskLatest.body | ConvertFrom-Json
        Assert-Result ($taskUpdated.status -eq 200 -and $taskRead.snapshot.state -eq 'Running' -and $taskRead.snapshot.robots[0].step -eq '투입 접근' -and
            $taskRead.snapshot.robots[1].state -eq 'Idle') 'Latest complete snapshot did not replace prior state.'
        $taskSnapshot.state = 'INVALID'
        $taskInvalid = Send-Request 'POST' '/api/cells/LineWatchCell/state' ($taskSnapshot | ConvertTo-Json -Depth 6 -Compress)
        $taskMalformed = Send-Request 'POST' '/api/cells/LineWatchCell/state' '{invalid-json'
        $taskAfter = Send-Request 'GET' '/api/cells/LineWatchCell/state'
        Assert-Result ($taskInvalid.status -eq 400 -and $taskMalformed.status -eq 400 -and $taskAfter.body -eq $taskLatest.body) 'Rejected request changed prior state.'
        $taskReport = [ordered]@{ passed = $true; health = 200; missingState = 404; acceptedSnapshots = 2; latestState = 'Running';
            invalidState = 400; malformedJson = 400; rejectedRequestsPreserveSnapshot = $true; unityConnected = $false }
    }
    elseif ($Mode -eq 'Events') {
        $taskPath = '/api/cells/LineWatchCell'
        $taskEmpty = Send-Request 'GET' "$taskPath/events"
        Assert-Result ($taskEmpty.status -eq 200 -and $taskEmpty.body -eq '[]') 'Missing event file did not return an empty history.'
        $taskSetup = Send-Request 'POST' "$taskPath/state" ($taskSnapshot | ConvertTo-Json -Depth 6 -Compress)
        Assert-Result ($taskSetup.status -eq 200) 'Event fixture failed.'
        $taskId = [Guid]::NewGuid().ToString('D')
        $taskCommandJson = @{ commandId = $taskId; action = 'Start' } | ConvertTo-Json -Compress
        $taskCreated = Send-Request 'POST' "$taskPath/commands" $taskCommandJson
        $taskDuplicate = Send-Request 'POST' "$taskPath/commands" $taskCommandJson
        Assert-Result ($taskCreated.status -eq 202 -and $taskDuplicate.body -eq $taskCreated.body) 'Receipt retry failed.'
        $taskResultJson = @{ succeeded = $false; reason = '시험 실행 측 거부' } | ConvertTo-Json -Compress
        # Temporarily obstruct only this run's journal file; no permission or user file changes.
        Move-Item -LiteralPath $taskEventFile -Destination "$taskEventFile.saved"
        New-Item -ItemType Directory -Path $taskEventFile | Out-Null
        try {
            $taskFailedId = [Guid]::NewGuid().ToString('D')
            $taskFailedJson = @{ commandId = $taskFailedId; action = 'Stop' } | ConvertTo-Json -Compress
            $taskFailedSubmit = Send-Request 'POST' "$taskPath/commands" $taskFailedJson
            $taskMissing = Send-Request 'GET' "$taskPath/commands/$taskFailedId"
            $taskFailedResult = Send-Request 'POST' "$taskPath/commands/$taskId/result" $taskResultJson
            $taskPending = Send-Request 'GET' "$taskPath/commands/$taskId"
            $taskFailedRead = Send-Request 'GET' "$taskPath/events"
            Assert-Result ($taskFailedSubmit.status -eq 503 -and $taskMissing.status -eq 404 -and $taskFailedResult.status -eq 503 -and
                ($taskPending.body | ConvertFrom-Json).status -eq 'Pending' -and $taskFailedRead.status -eq 503) 'Journal failure mutated a command or claimed success.'
        }
        finally {
            [IO.Directory]::Delete($taskEventFile) # Empty directory created above, no recursive deletion.
            Move-Item -LiteralPath "$taskEventFile.saved" -Destination $taskEventFile
        }
        $taskResult = Send-Request 'POST' "$taskPath/commands/$taskId/result" $taskResultJson
        $taskResultRetry = Send-Request 'POST' "$taskPath/commands/$taskId/result" $taskResultJson
        $taskRetrySubmit = Send-Request 'POST' "$taskPath/commands" $taskFailedJson
        Assert-Result ($taskResult.status -eq 200 -and $taskResultRetry.body -eq $taskResult.body -and $taskRetrySubmit.status -eq 202) 'Journal recovery retry failed.'
        $taskOtherSetup = Send-Request 'POST' '/api/cells/OtherCell/state' ($taskSnapshot | ConvertTo-Json -Depth 6 -Compress)
        $taskOther = Send-Request 'POST' '/api/cells/OtherCell/commands' (@{ commandId = [Guid]::NewGuid().ToString('D'); action = 'Pause' } | ConvertTo-Json -Compress)
        Assert-Result ($taskOtherSetup.status -eq 200 -and $taskOther.status -eq 202) 'Other cell fixture failed.'
        $taskEvents = Send-Request 'GET' "$taskPath/events"
        $taskRecent = Send-Request 'GET' "$taskPath/events?limit=1"
        $taskBadLimit = Send-Request 'GET' "$taskPath/events?limit=101"
        $taskItems = @($taskEvents.body | ConvertFrom-Json)
        $taskRecentItems = @($taskRecent.body | ConvertFrom-Json)
        $taskLines = @(Get-Content -LiteralPath $taskEventFile | ForEach-Object { $_ | ConvertFrom-Json })
        Assert-Result ($taskEvents.status -eq 200 -and $taskItems.Count -eq 3 -and $taskLines.Count -eq 4 -and
            $taskItems[0].command.commandId -eq $taskFailedId -and $taskItems[1].type -eq 'CommandResultReported' -and
            $taskItems[1].command.status -eq 'Rejected' -and $taskItems[2].type -eq 'CommandAccepted' -and
            $taskItems[2].command.commandId -eq $taskId -and $taskItems[2].recordedAtUtc -and
            $taskRecent.status -eq 200 -and $taskRecentItems.Count -eq 1 -and $taskRecentItems[0].command.commandId -eq $taskFailedId -and
            $taskBadLimit.status -eq 400) 'Event file, duplicates, cell filtering, order or query bounds failed.'
        $taskReport = [ordered]@{ passed = $true; fileRecords = 4; cellRecords = 3; latestFirst = $true; limitValidation = 400;
            retriesDoNotDuplicate = $true; journalFailure = 503; failedSubmitNotStored = $true; failedResultStaysPending = $true;
            retryAfterRepair = $true; eventFile = $taskEventFile; unityConnected = $false }
    }
    else {
        $taskId = [Guid]::NewGuid().ToString('D')
        $taskStartJson = @{ commandId = $taskId; action = 'Start' } | ConvertTo-Json -Compress
        $taskUnknownCell = Send-Request 'POST' '/api/cells/UnknownCell/commands' $taskStartJson
        Assert-Result ($taskUnknownCell.status -eq 404) 'Command accepted for a cell without a snapshot.'
        $taskSetup = Send-Request 'POST' '/api/cells/LineWatchCell/state' ($taskSnapshot | ConvertTo-Json -Depth 6 -Compress)
        Assert-Result ($taskSetup.status -eq 200) 'Command fixture state was not accepted.'
        $taskStateBefore = Send-Request 'GET' '/api/cells/LineWatchCell/state'
        $taskCreated = Send-Request 'POST' '/api/cells/LineWatchCell/commands' $taskStartJson
        $taskReceipt = $taskCreated.body | ConvertFrom-Json
        Assert-Result ($taskCreated.status -eq 202 -and $taskReceipt.status -eq 'Pending' -and
            [string]$taskCreated.location -eq "/api/cells/LineWatchCell/commands/$taskId") 'Command receipt claimed execution or omitted lookup.'
        $taskLookup = Send-Request 'GET' "/api/cells/LineWatchCell/commands/$taskId"
        Assert-Result ($taskLookup.status -eq 200 -and $taskLookup.body -eq $taskCreated.body) 'Command lookup did not match the receipt.'
        $taskDuplicate = Send-Request 'POST' '/api/cells/LineWatchCell/commands' $taskStartJson
        $taskConflict = Send-Request 'POST' '/api/cells/LineWatchCell/commands' (@{ commandId = $taskId; action = 'Stop' } | ConvertTo-Json -Compress)
        $taskPoll1 = Send-Request 'GET' '/api/cells/LineWatchCell/commands/pending'
        $taskPoll2 = Send-Request 'GET' '/api/cells/LineWatchCell/commands/pending'
        $taskPending = @($taskPoll1.body | ConvertFrom-Json)
        $taskPendingAgain = @($taskPoll2.body | ConvertFrom-Json)
        Assert-Result ($taskDuplicate.status -eq 200 -and $taskDuplicate.body -eq $taskCreated.body -and $taskConflict.status -eq 409 -and
            $taskPending.Count -eq 1 -and $taskPendingAgain.Count -eq 1 -and $taskPendingAgain[0].commandId -eq $taskId -and
            $taskPendingAgain[0].sequence -eq $taskPending[0].sequence -and $taskPendingAgain[0].status -eq 'Pending' -and
            $taskPendingAgain[0].remainingSeconds -le $taskPending[0].remainingSeconds -and $taskPending[0].commandId -eq $taskId) 'Duplicate/conflict/poll altered delivery.'
        $taskMissing = Send-Request 'GET' "/api/cells/LineWatchCell/commands/$([Guid]::NewGuid())"
        Assert-Result ($taskMissing.status -eq 404) 'Unknown command lookup did not return 404.'
        # Fixture result reports are not a Unity execution test.
        $taskSuccessJson = @{ succeeded = $true; reason = '예시 실행 측 성공 보고' } | ConvertTo-Json -Compress
        $taskResult = Send-Request 'POST' "/api/cells/LineWatchCell/commands/$taskId/result" $taskSuccessJson
        $taskResultDuplicate = Send-Request 'POST' "/api/cells/LineWatchCell/commands/$taskId/result" $taskSuccessJson
        $taskResultConflict = Send-Request 'POST' "/api/cells/LineWatchCell/commands/$taskId/result" (@{ succeeded = $false; reason = '다른 결과' } | ConvertTo-Json -Compress)
        $taskReplay = Send-Request 'POST' '/api/cells/LineWatchCell/commands' $taskStartJson
        $taskEmpty = Send-Request 'GET' '/api/cells/LineWatchCell/commands/pending'
        Assert-Result ($taskResult.status -eq 200 -and ($taskResult.body | ConvertFrom-Json).status -eq 'Succeeded' -and
            $taskResultDuplicate.body -eq $taskResult.body -and $taskResultConflict.status -eq 409 -and
            $taskReplay.body -eq $taskResult.body -and @($taskEmpty.body | ConvertFrom-Json).Count -eq 0) 'Result idempotency or completed-command replay failed.'
        $taskQueuedCommands = @()
        foreach ($taskAction in @('Pause', 'Stop')) {
            $taskNextId = [Guid]::NewGuid().ToString('D')
            $taskNext = Send-Request 'POST' '/api/cells/LineWatchCell/commands' (@{ commandId = $taskNextId; action = $taskAction } | ConvertTo-Json -Compress)
            Assert-Result ($taskNext.status -eq 202 -and ($taskNext.body | ConvertFrom-Json).status -eq 'Pending') "$taskAction did not queue."
            $taskQueuedCommands += @{ id = $taskNextId; action = $taskAction }
        }
        $taskOrdered = Send-Request 'GET' '/api/cells/LineWatchCell/commands/pending'
        $taskOrderedBody = @($taskOrdered.body | ConvertFrom-Json)
        Assert-Result ($taskOrderedBody.Count -eq 2 -and $taskOrderedBody[0].action -eq 'Pause' -and $taskOrderedBody[1].action -eq 'Stop' -and
            $taskOrderedBody[0].sequence -lt $taskOrderedBody[1].sequence) 'Pending delivery order mismatch.'
        foreach ($taskQueued in $taskQueuedCommands) {
            $taskAction = $taskQueued.action; $taskNextId = $taskQueued.id
            if ($taskAction -eq 'Pause') {
                $taskNoReason = Send-Request 'POST' "/api/cells/LineWatchCell/commands/$taskNextId/result" '{"succeeded":false}'
                Assert-Result ($taskNoReason.status -eq 400) 'Rejected command result omitted its reason.'
                $taskFinalJson = @{ succeeded = $false; reason = '예시: Stopped 셀에서는 일시정지할 수 없습니다.' } | ConvertTo-Json -Compress
            }
            else { $taskFinalJson = @{ succeeded = $true; reason = '예시 Stop 결과' } | ConvertTo-Json -Compress }
            $taskFinal = Send-Request 'POST' "/api/cells/LineWatchCell/commands/$taskNextId/result" $taskFinalJson
            $taskFinalBody = $taskFinal.body | ConvertFrom-Json
            $taskExpected = if ($taskAction -eq 'Pause') { 'Rejected' } else { 'Succeeded' }
            Assert-Result ($taskFinal.status -eq 200 -and $taskFinalBody.status -eq $taskExpected -and $taskFinalBody.resultReason) 'Reported result was not retained.'
        }
        $taskBadAction = Send-Request 'POST' '/api/cells/LineWatchCell/commands' (@{ commandId = [Guid]::NewGuid(); action = 'Resume' } | ConvertTo-Json -Compress)
        $taskBadId = Send-Request 'POST' '/api/cells/LineWatchCell/commands' '{"commandId":"00000000-0000-0000-0000-000000000000","action":"Start"}'
        $taskStateAfter = Send-Request 'GET' '/api/cells/LineWatchCell/state'
        $taskFinalPending = Send-Request 'GET' '/api/cells/LineWatchCell/commands/pending'
        Assert-Result ($taskBadAction.status -eq 400 -and $taskBadId.status -eq 400 -and $taskStateAfter.body -eq $taskStateBefore.body -and
            @($taskFinalPending.body | ConvertFrom-Json).Count -eq 0) 'Invalid command changed queue or command reports changed cell state.'
        $taskReport = [ordered]@{ passed = $true; acceptedCommands = 3; initialStatus = 'Pending'; duplicateSubmitReturnsSameReceipt = $true;
            conflictingId = 409; pollIsNonDestructive = $true; pendingOrdered = $true; resultRetryIsIdempotent = $true; resultConflict = 409;
            completedIdDoesNotQueueAgain = $true; rejectionReasonRequired = $true; invalidCommands = 400;
            missingCellOrCommand = 404; cellSnapshotUnchanged = $true; unityConnected = $false }
    }
}
finally {
    $taskClient.Dispose()
    if ($null -ne $taskProcess -and -not $taskProcess.HasExited) {
        Stop-Process -Id $taskProcess.Id
        $taskProcess.WaitForExit(3000) | Out-Null
    }
}
$taskReport.serverStopped = $taskProcess.HasExited
Assert-Result $taskReport.serverStopped 'Verification server did not stop.'
$taskReportFile = switch ($Mode) { 'State' { 'state-api.json' }; 'Commands' { 'commands-api.json' }; 'Events' { 'events-api.json' } }
$taskReport | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $taskLogs $taskReportFile) -Encoding UTF8
$taskReport | ConvertTo-Json -Compress
