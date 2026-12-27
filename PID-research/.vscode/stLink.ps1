# 默认只读。只有手动选择烧录任务并确认，才会调用写入命令。
param([switch]$Flash)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$programmer = 'D:\gpt\STM32Tools\Programmer-2.24.0\bin\STM32_Programmer_CLI.exe'
if (!(Test-Path -LiteralPath $programmer)) {
    $localCli = Get-Item 'D:\CubeIDE\*\STM32CubeIDE\plugins\com.st.stm32cube.ide.mcu.externaltools.cubeprogrammer.*\tools\bin\STM32_Programmer_CLI.exe' -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
    if ($localCli) { $programmer = $localCli.FullName }
}
$hex = Join-Path $root 'build\keil\PID-research.hex'
if (!(Test-Path -LiteralPath $programmer -PathType Leaf)) { throw "Missing STM32CubeProgrammer: $programmer" }

function Get-FirmwareHash {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($hex))).Replace('-', '') }
    finally { $sha.Dispose() }
}

# 校验本次 Keil 的 AXF、HEX 和校验和，保留应写入的 Flash 地址和内容。
$hash = (Get-FirmwareHash)
$image = & "$PSScriptRoot\checkFirmware.ps1" -KeilOnly
if (!$image.CountBytes) { throw 'No Keil image' }
Write-Host "HEX $hex  SHA256 $hash"
if ($Flash) {
    Write-Host '即将用 ST-Link 覆盖主控固件。复位或运行后可能自动输出 PWM。' -ForegroundColor Yellow
    $answer = Read-Host '请先断开驱动板 12V，保留主控供电。确认烧录请输入 Y 并回车，其他输入取消'
    if ($answer -ne 'Y') { throw 'CANCELLED - 未烧录。如 VS Code 询问是否仍要调试，请选取消。' }
    if ((Get-FirmwareHash) -ne $hash) {throw 'HEX changed. Build again.'}
    Write-Host '正在写入并校验，完成前请勿断开 ST-Link。'
    $failed = $false
    & $programmer -c port=SWD mode=NORMAL reset=SWrst -w $hex -v | ForEach-Object {
        if ($_ -match '^\s*Error\s*:') { $failed = $true }
        if ($_ -notmatch 'ST-LINK SN') { Write-Host $_ }
    }
    if ($LASTEXITCODE -ne 0 -or $failed) { throw "WRITE FAILED - 烧录失败，请看上方错误。退出码 $LASTEXITCODE" }
}

# 热连接只读 Flash。按地址接收每个 32 位小端字，禁止把缺失的字节算作相同。
$length = ($image.Span + 3) -band (-4)
$readSize = '0x{0:X}' -f $length
Write-Host "正在读回主控 Flash，对比 $($image.CountBytes) 字节。"
$actual = [byte[]]::new($length)
$next = 0
$readError = $false
& $programmer -c port=SWD mode=HOTPLUG -r32 0x08000000 $readSize | ForEach-Object {
    if ($_ -match '^\s*0x([0-9A-Fa-f]{8})\s*:\s*(.+)$') {
        $offset = [Convert]::ToInt32($Matches[1],16) - 0x08000000
        $words = $Matches[2].Trim() -split '\s+'
        if ($offset -ne $next) { $readError = $true }
        foreach ($word in $words) {
            if ($word -notmatch '^[0-9a-fA-F]{8}$' -or $next + 4 -gt $length) { $readError = $true; break }
            $bytes = [BitConverter]::GetBytes([Convert]::ToUInt32($word,16))
            $bytes.CopyTo($actual, $next)
            $next += 4
        }
    } elseif ($_ -match 'Error|Warning|Voltage|Connect mode|Device name|failed|No ST-LINK') {
        Write-Host $_
        if ($_ -match 'Error|failed|No ST-LINK') { $readError = $true }
    }
}
if ($LASTEXITCODE -ne 0 -or $readError -or $next -ne $length) {
    throw "INCOMPLETE - 读回失败或不完整 ($next / $length)，无法确认烧录结果。"
}
$differences = 0
for ($i=0; $i -lt $image.Span; $i++) {
    if ($image.Used[$i] -and $image.Data[$i] -ne $actual[$i]) {
        if (!$differences) { Write-Host ('0x{0:X8}  HEX={1:X2}  Flash={2:X2}' -f (0x08000000+$i),$image.Data[$i],$actual[$i]) }
        $differences++
    }
}
if ($differences) { throw "MISMATCH - 主控与 Keil 固件有 $differences 个字节不同。" }
if ((Get-FirmwareHash) -ne $hash) { throw 'HEX changed during verification.' }
if ($Flash) {
    Write-Host 'FLASH VERIFIED - 烧录成功，已逐字节读回确认。' -ForegroundColor Green
} else {
    Write-Host 'READBACK OK - 板上固件与本地 Keil HEX 完全一致。未写入，未复位。' -ForegroundColor Green
}
