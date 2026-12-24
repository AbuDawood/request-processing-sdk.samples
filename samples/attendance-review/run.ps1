param(
    [ValidateSet("Attendance","Review")][string]$HostName,
    [ValidatePattern('^[a-zA-Z0-9_-]{1,40}$')][string]$Run = "demo-serviceid",
    [ValidateRange(1024,65532)][int]$Port = 5180,
    [int]$Reminder = 30, [int]$Deadline = 120,
    [Guid]$Redeliver,
    [switch]$Setup
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot
if ($Redeliver) {
    if ($Setup -or $HostName -ne 'Attendance') { throw 'Select only the stopped Attendance owner for redelivery.' }
    dotnet "src/Attendance.Api/bin/Release-Remote/net10.0/Attendance.Api.dll" --run $Run --port $Port --redeliver $Redeliver
    return
}
if (!$Setup -and !$HostName) { throw 'Select Attendance or Review' }
# TODO-SDK-03 Initialize both stores with the same run name and port block.
$hosts = if ($Setup) { 'Attendance','Review' } else { $HostName }
foreach ($api in $hosts) {
    dotnet "src/$api.Api/bin/Release-Remote/net10.0/$api.Api.dll" --run $Run --port $Port --setup $Setup.IsPresent --reminder $Reminder --deadline $Deadline
}
