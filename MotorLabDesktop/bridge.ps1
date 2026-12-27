$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$s='..\MotorLab\source'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /nowarn:0649 /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /out:src-tauri\bridge.exe Bridge.cs "$s\Analysis.cs" "$s\Simulation.cs" "$s\Probe.cs" "$s\ProbeLink.cs" "$s\Encoder.cs"
if ($LASTEXITCODE) {throw "Bridge build failed"}

