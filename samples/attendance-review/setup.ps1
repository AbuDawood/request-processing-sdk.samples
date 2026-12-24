# Prepare the two hosts and the local browser interface.
param([switch]$NoRestore)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot
# TODO-SDK-01 Restore both hosts before building the board.
if (!$NoRestore) {
    dotnet restore AttendanceSample.slnx --source https://api.nuget.org/v3/index.json
}
$vendor = 'src/Review.Api/wwwroot/vendor'
New-Item -ItemType Directory -Path $vendor -Force | Out-Null
$integrity = @{
    react = 'D949F1C3687AEDADCEDAC85261865F29B17CD273997E7F6B2BFC53B2F9D4C4DD'
    'react-dom' = '35F4F974F4B2BCD44DA73963347F8952E341F83909E4498227D4E26B98F66F0D'
}
foreach ($name in 'react','react-dom') {
    $file = "$vendor/$name.js"
    if ((Test-Path $file) -and (Get-FileHash $file).Hash -eq $integrity[$name]) { continue }
    Invoke-WebRequest "https://cdn.jsdelivr.net/npm/$name@18.3.1/umd/$name.production.min.js" -OutFile $file
    if ((Get-FileHash $file).Hash -ne $integrity[$name]) { throw "Unexpected $name asset" }
}
dotnet build AttendanceSample.slnx -c Release --no-restore --nologo
