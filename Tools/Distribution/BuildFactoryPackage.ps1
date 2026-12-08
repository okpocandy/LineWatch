param([switch]$Verify)
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$taskPackage = Join-Path $taskRoot 'Builds/LineWatch-Windows'
$taskZip = Join-Path $taskRoot 'Builds/LineWatch-Windows.zip'
if (-not (Test-Path -LiteralPath (Join-Path $taskPackage 'LineWatch.exe'))) { throw 'Build the current Unity Windows Player first.' }
$taskServer = Join-Path $taskPackage 'Server'
& dotnet publish (Join-Path $taskRoot 'Server/LineWatch.Server/LineWatch.Server.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:PublishTrimmed=false -o $taskServer --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Self-contained server publish failed.' }
foreach ($taskName in @('LineWatch.Server.exe', 'coreclr.dll', 'Microsoft.AspNetCore.Server.Kestrel.Core.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $taskServer $taskName))) { throw "Server runtime file missing: $taskName" }
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Start-LineWatch.cmd') -Destination $taskPackage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Launch-LineWatch.ps1') -Destination $taskPackage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.ko.md') -Destination (Join-Path $taskPackage 'README.md')
if ($Verify) {
    # Use the Windows-included PowerShell host, which is also used by Start-LineWatch.cmd.
    & "$env:SystemRoot/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $taskPackage 'Launch-LineWatch.ps1') -Check
    if ($LASTEXITCODE -ne 0) { throw 'Packaged server/Player check failed; archive not created.' }
}
# Omit session records and Unity's explicitly non-distributable debug output.
$taskItems = Get-ChildItem -LiteralPath $taskPackage | Where-Object { $_.Name -ne 'Logs' -and $_.Name -notmatch 'DoNotShip|DontShip' }
Compress-Archive -LiteralPath $taskItems.FullName -DestinationPath $taskZip -CompressionLevel Optimal -Force
$taskArchive = Get-Item -LiteralPath $taskZip
[pscustomobject]@{ package = $taskPackage; archive = $taskArchive.FullName; bytes = $taskArchive.Length; verified = [bool]$Verify } | ConvertTo-Json -Compress
