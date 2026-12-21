# STM32 智能车编码器与电机标定台

一个仓库包含两个可独立构建的工程。**PID-research** 在 STM32F103C8T6 上采集编码器数据并显示轮速，**MotorLab 1.1.1** 在 Windows 上演练起转过程、分析采样记录和检查编码器。固件中的电机控制为开环 PWM，当前未实现速度 PID 闭环。

> **首次使用请保持电机动力电源物理断开。** 本仓库将 [motor.h](PID-research/Core/Inc/motor.h) 的 `hardwareChecked` 和 `targetPwm` 都设为 0。原台架版本在普通复位后可能自动输出 25% PWM。电脑上的“停止”和 Esc 只能停止演练或采集，不能切断动力。

## 先用示例跑一遍

1. 在 Windows 10/11（.NET Framework 4.8）中打开 `MotorLab/MotorLab-1.1.1.exe`。模拟演练和记录分析都无需连接开发板。
2. 选择“记录分析”，将正转计数方向设为“递减”。示例中的电机平均电压上限为 9 V，驱动输入为 12 V，仅用于离线演示。
3. 分别导入 [forward.csv](MotorLab/samples/forward.csv) 和 [reverse.csv](MotorLab/samples/reverse.csv)。可对照下表检查导入结果。

| 示例方向 | 最低观察到起转的 PWM 幅值 | 下一档未确认起转 |
| --- | ---: | ---: |
| 正转 | 8% | 7% |
| 反转 | 9% | 8% |

这些结果来自标有 `DEMO` 的模拟记录，不能作为实车驱动参数。完整流程见 [MotorLab 使用说明](MotorLab/使用说明.md)。

![MotorLab 1.1.1 设备自检界面](MotorLab/设备自检预览.png)

## 两个工程如何配合

| 目录 | 用途 | 主要入口 |
| --- | --- | --- |
| [PID-research](PID-research/) | STM32 固件、CubeMX 配置、HAL 和 CMSIS | [主循环](PID-research/Core/Src/main.c) · [编码器](PID-research/Core/Inc/encoder.h) · [电机](PID-research/Core/Inc/motor.h) |
| [MotorLab](MotorLab/) | Windows 程序、WPF 源码、测试及示例 | [界面](MotorLab/source/Panel.xaml) · [数据分析](MotorLab/source/Analysis.cs) · [固件校验](MotorLab/source/Probe.cs) |

- **串口自检**可直接检查 JY-ME01 编码器。固件的 USART1 用于查询编码器，未实现向电脑自动导出 CSV。MotorLab 显示编码器轴的估算转速，固件 OLED 显示按齿比估算的车轮转速。
- **ST-Link 只读自检有版本限制。** MotorLab 1.1.1 仅识别原台架特定 Keil 固件。用本仓库默认配置重新构建的固件指纹不同，上位机会拒绝读取变量。保留此校验，避免按错误地址解释数据。模拟演练、CSV 分析和串口自检不依赖该指纹。
- **实车限制** 请先核对驱动板型号、使能极性、接线、供电、限流与散热。当前固件没有经实车验证的堵转、过流或过温保护。编码器仅用于测速显示，不会在反馈丢失时主动关停开环驱动。

## 从源码构建

以下命令从仓库根目录分别执行，只生成本地文件。固件和上位机不需要互相编译。

### STM32 固件

将 CMake 3.22 或以上、Ninja 和 Arm GNU Toolchain 的 `bin` 目录加入 PATH。

```powershell
Push-Location .\PID-research
cmake --preset Debug
cmake --build --preset Debug
Pop-Location
```

输出位于 `PID-research/build/Debug/`，包含 `PID-research.elf` 和 `PID-research.hex`。主工程配置见 [PID-research.ioc](PID-research/PID-research.ioc)。

也可使用 [Keil 构建脚本](PID-research/.vscode/keilBuild.ps1)。该脚本依赖 ARM Compiler 5 和 STM32CubeF1 的 ARM 汇编启动文件，可通过 `-compilerBin`、`-startupFile` 指定本机路径。VS Code 中的 Keil 和 ST-Link 任务沿用原开发环境配置，使用前需核对工具路径。调试启动项包含烧录步骤，单纯编译请使用上面的 CMake 命令。

### MotorLab

使用 64 位 Windows、.NET Framework 4.8 和 PowerShell 7，在仓库根目录运行以下命令即可编译并执行离线测试。

```powershell
pwsh -NoProfile -File .\MotorLab\source\build.ps1 -Test
```

去掉 `-Test` 可只编译。新程序生成在 `MotorLab/source/` 下，随仓库提供的 1.1.1 原版程序保留在上一级目录。

## 第三方组件

随工程保留 [CMSIS](PID-research/Drivers/CMSIS/LICENSE.txt)、[STM32F1 器件支持](PID-research/Drivers/CMSIS/Device/ST/STM32F1xx/LICENSE.txt) 和 [STM32F1 HAL](PID-research/Drivers/STM32F1xx_HAL_Driver/LICENSE.txt) 的许可文件。其他代码沿用各自的原有声明。
