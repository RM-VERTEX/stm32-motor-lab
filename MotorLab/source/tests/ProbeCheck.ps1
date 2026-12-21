param([string]$Program='MotorLab-1.1.1.exe')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path $PSScriptRoot)
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
& "$fx\csc.exe" /nologo /codepage:65001 /utf8output /out:tests\ProbeCheck.exe "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\System.Xaml.dll" tests\ProbeCheck.cs
if($LASTEXITCODE -ne 0){exit $LASTEXITCODE}
& .\tests\ProbeCheck.exe $Program
exit $LASTEXITCODE
