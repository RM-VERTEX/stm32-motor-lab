param([switch]$Test,[string]$OutputName='MotorLab-1.1.6.exe')
$ErrorActionPreference = "Stop"
Set-Location -LiteralPath $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fx 'csc.exe'
$base = @('/nologo','/codepage:65001','/optimize+','/utf8output','Analysis.cs','Encoder.cs','Simulation.cs','Probe.cs','ProbeLink.cs')
$ui = @("/r:System.IO.Compression.dll","/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll",
        "/r:$fx\WPF\WindowsBase.dll","/r:$fx\System.Xaml.dll",'/resource:Panel.xaml,Panel.xaml',
        'Station.cs','Scope.cs','App.cs','Files.cs')
function Invoke-CheckedCommand([string]$Program, [string[]]$Arguments){
    & $Program @Arguments
    if($LASTEXITCODE -ne 0){throw "Failed with code $LASTEXITCODE at $Program"}
}
if ($Test) {
    Invoke-CheckedCommand $csc (@('/nowarn:0649','/out:tests\Checks.exe') + $base + 'tests\Checks.cs')
    Invoke-CheckedCommand '.\tests\Checks.exe' @()
    Invoke-CheckedCommand $csc (@('/define:CHECK','/out:tests\ViewChecks.exe') + $base + $ui + 'tests\ViewChecks.cs')
    Invoke-CheckedCommand '.\tests\ViewChecks.exe' @()
}
Invoke-CheckedCommand $csc (@('/target:winexe','/win32icon:MotorLab.ico',"/out:$OutputName") + $base + $ui)
Get-Item -LiteralPath $OutputName | Select-Object FullName,Length
