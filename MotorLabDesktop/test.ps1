$ErrorActionPreference="Stop"
Set-Location $PSScriptRoot
$cases=@(
    @{id=1;op="demo";first=12;step=1;dir=1;sign=-1}
    @{id=2;op="demo";first=12;step=1;dir=-1;sign=-1}
    @{id=3;op="analyze";text=(Get-Content ../MotorLab/source/samples/forward.csv -Raw);sign=-1}
    @{id=4;op="analyze";text="invalid";sign=-1}
    @{id=5;op="hand";port="SWD";isolated=$false}
)
$result=@($cases | ForEach-Object {ConvertTo-Json $_ -Compress} | & ./src-tauri/bridge.exe | ForEach-Object {ConvertFrom-Json $_})
if($result.Count -ne 5 -or $result[0].min -ne 8 -or $result[1].min -ne 9 -or $result[2].min -ne 8 -or !$result[3].error -or !$result[4].error){throw 'bridge regression'}
'PASS: forward, reverse, CSV import, invalid input, isolation gate'

