# Local files only. The VS Code task builds Keil first. No target tools are invoked.
param([switch]$BuildDebug, [switch]$KeilOnly)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot

function Test-Stm32Image([string]$binary, [string]$hex) {
    # Compare ELF32 PT_LOAD data by physical address. RAM initializers live in Flash.
    $elf = [IO.File]::ReadAllBytes((Join-Path $project $binary))
    if ([BitConverter]::ToUInt32($elf,0) -ne 0x464C457F -or $elf[4] -ne 1 -or
        $elf[5] -ne 1 -or [BitConverter]::ToUInt16($elf,18) -ne 40) {throw "Not an ARM ELF32: $binary"}
    $header = [BitConverter]::ToUInt32($elf,28)
    $stride = [BitConverter]::ToUInt16($elf,42)
    $count = [BitConverter]::ToUInt16($elf,44)
    $flash = 0x08000000
    $length = 65536
    $image = [byte[]]::new($length)
    $pending = [bool[]]::new($length)
    $total = 0
    $span = 0
    for ($i=0; $i -lt $count; $i++) {
        $at = $header + $i*$stride
        if ([BitConverter]::ToUInt32($elf,$at) -ne 1) {continue}
        $start = [BitConverter]::ToUInt32($elf,$at+4)
        $off = [long][BitConverter]::ToUInt32($elf,$at+12) - $flash
        $size = [BitConverter]::ToUInt32($elf,$at+16)
        if (!$size) {continue}
        if ($off -lt 0 -or $off+$size -gt $length) {throw "Outside STM32F103C8 Flash: $binary"}
        [Array]::Copy($elf,[int]$start,$image,[int]$off,[int]$size)
        for ($j=0; $j -lt $size; $j++) { $pending[$off+$j]=$true }
        $total += $size
        if ($off+$size -gt $span) { $span = [int]($off+$size) }
    }
    if (!$pending[0] -or !$pending[7]) {throw "Missing vector table: $binary"}

    if ($KeilOnly) { $used = $pending.Clone() }
    $base = 0
    $checked = 0
    $ended = $false
    foreach ($line in [IO.File]::ReadLines((Join-Path $project $hex))) {
        if ($ended -or $line -notmatch '^:([0-9A-Fa-f]{2}){5,}$') {throw "Invalid record: $hex"}
        $n = [Convert]::ToInt32($line.Substring(1,2),16)
        if ($line.Length -ne 11+2*$n) {throw "Bad record size: $hex"}
        $sum = 0
        for ($j=1; $j -lt $line.Length; $j+=2) { $sum += [Convert]::ToByte($line.Substring($j,2),16) }
        if ($sum % 256) {throw "Bad HEX checksum: $hex"}
        $address = [Convert]::ToInt32($line.Substring(3,4),16)
        switch ($line.Substring(7,2)) {
            '00' {
                $off = $base + $address - $flash
                for ($j=0; $j -lt $n; $j++) {
                    $p=$off+$j
                    if ($p -lt 0 -or $p -ge $length -or !$pending[$p] -or
                        $image[$p] -ne [Convert]::ToByte($line.Substring(9+2*$j,2),16)) {
                        throw ('{0} mismatch at 0x{1:X8} vs {2}' -f $hex,($flash+$p),$binary)
                    }
                    $pending[$p]=$false
                    $checked++
                }
            }
            '01' { $ended = $true }
            '04' { $base=[Convert]::ToInt32($line.Substring(9,4),16)*65536 }
            '05' { }  # Start address metadata, not part of the Flash bytes
            default { throw "Unsupported HEX record: $hex" }
        }
    }
    if (!$ended -or $checked -ne $total) {throw "Incomplete image: $hex"}
    if ($KeilOnly) {
        return [pscustomobject]@{Used=$used; Data=$image; CountBytes=$checked; Span=$span}
    }
    Write-Host "MATCH $hex <-> $binary ($checked bytes)"
}

Push-Location -LiteralPath $project
try {
    if ($BuildDebug) {
        $config = Get-Content -Raw -Encoding UTF8 -LiteralPath "$PSScriptRoot\settings.json" | ConvertFrom-Json
        $env:Path = $config.'cmake.environment'.PATH.Replace('${userHome}',$env:USERPROFILE).Replace('${env:PATH}',$env:Path)
        $cmake = $config.'cmake.cmakePath'.Replace('${userHome}',$env:USERPROFILE)
        $env:TMPDIR = $env:TMP = $env:TEMP = $project
        & $cmake --preset Debug
        if ($LASTEXITCODE -ne 0) { throw 'CMake configure failed' }
        & $cmake --build --preset Debug --parallel 4
        if ($LASTEXITCODE -ne 0) { throw 'CMake build failed' }
    }
    Test-Stm32Image 'build\keil\PID-research.axf' 'build\keil\PID-research.hex'
    if ($KeilOnly) { return }
    Test-Stm32Image 'build\Debug\PID-research.elf' 'build\Debug\PID-research.hex'
    Write-Host 'Local files verified. Board not contacted.'
}
finally { Pop-Location }
