# 使用本机 Keil ARM Compiler 5 编译当前工程。只生成固件，不连接或烧录开发板。
# 若更换电脑，仅需按实际安装位置修改下列两个路径。
param(
    [string] $compilerBin = 'D:\keil5\ARM\ARMCC\bin',
    [string] $startupFile = 'D:\New Folder\STM32Cube_FW_F1_V1.8.7\Drivers\CMSIS\Device\ST\STM32F1xx\Source\Templates\arm\startup_stm32f103xb.s'
)
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath "$compilerBin\armcc.exe") -and (Test-Path 'D:\keil\ARM\ARMCC\bin\armcc.exe') -and !$PSBoundParameters.ContainsKey('compilerBin')) {
    $compilerBin = 'D:\keil\ARM\ARMCC\bin'
}
if (!(Test-Path -LiteralPath $startupFile) -and !$PSBoundParameters.ContainsKey('startupFile')) {
    $localStartup = Get-Item "$HOME\STM32Cube\Repository\STM32Cube_FW_F1_*\Drivers\CMSIS\Device\ST\STM32F1xx\Source\Templates\arm\startup_stm32f103xb.s" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
    if ($localStartup) { $startupFile = $localStartup.FullName }
}
$project = Split-Path -Parent $PSScriptRoot
$build = 'build\keil'
$hal = 'Drivers\STM32F1xx_HAL_Driver'

function Invoke-KeilCompiler {
    param([string] $tool, [string[]] $options)
    & (Join-Path $compilerBin "$tool.exe") @options
    if ($LASTEXITCODE -ne 0) {
        throw "$tool failed with exit code $LASTEXITCODE"
    }
}

Push-Location -LiteralPath $project
try {
    if (!(Test-Path -LiteralPath $startupFile -PathType Leaf)) {
        throw "Missing STM32F103xB Keil startup file: $startupFile"
    }
    New-Item -ItemType Directory -Force -Path $build | Out-Null

    # STM32F103C8T6 的 Flash 为 64 KB，RAM 为 20 KB。超出容量时链接失败。
    @'
LR_FLASH 0x08000000 0x00010000 {
    ER_FLASH 0x08000000 0x00010000 {
        startup.o (RESET, +First)
        *(InRoot$$Sections)
        .ANY (+RO)
    }
    RW_RAM 0x20000000 0x00005000 {
        .ANY (+RW +ZI)
    }
}
'@ | Set-Content -LiteralPath "$build\memory.sct" -Encoding ASCII

    # 原项目的启动文件和系统调用属于 GCC。ARMCC 改用 ST 配套的 Keil 启动文件和 Keil 运行库。
    Invoke-KeilCompiler 'armasm' @('--cpu', 'Cortex-M3', '-g', '-o', "$build\startup.o", $startupFile)
    $objects = @("$build\startup.o")
    $flags = @(
        '--cpu', 'Cortex-M3', '--c99', '-O1', '-g', '--split_sections'
        '-DUSE_HAL_DRIVER', '-DSTM32F103xB'
        '-ICore\Inc', "-I$hal\Inc", "-I$hal\Inc\Legacy"
        '-IDrivers\CMSIS\Device\ST\STM32F1xx\Include', '-IDrivers\CMSIS\Include'
    )
    foreach ($dir in @('Core\Src', "$hal\Src")) {
        foreach ($source in (Get-ChildItem -LiteralPath $dir -Filter '*.c' -File)) {
            if ($source.Name -in @('syscalls.c', 'sysmem.c')) { continue }
            $inputFile = Join-Path $dir $source.Name
            $objectFile = Join-Path $build ($source.BaseName + '.o')
            Write-Host "Compiling $inputFile"
            Invoke-KeilCompiler 'armcc' ($flags + @('-c', $inputFile, '-o', $objectFile))
            $objects += $objectFile
        }
    }
    $output = "$build\PID-research"
    $linkFlags = @(
        '--cpu', 'Cortex-M3', '--scatter', "$build\memory.sct", '--entry', 'Reset_Handler'
        '--map', '--list', "$output.map", '--info', 'sizes,totals', '-o', "$output.axf"
    )
    Invoke-KeilCompiler 'armlink' ($linkFlags + $objects)
    Invoke-KeilCompiler 'fromelf' @('--i32combined', '--output', "$output.hex", "$output.axf")
    Write-Host "Build OK: $output.hex (compiled only, not yet flashed)"
}
finally {
    Pop-Location
}

