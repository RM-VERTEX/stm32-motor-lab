# MotorLab 2.3.6 · Windows x64

运行 release 下的安装程序，或解压便携包后打开 MotorLab-2.3.6/motorlab.exe。保留同目录 WebView2Loader.dll。需要 WebView2 Runtime 和 .NET Framework 4.8。首次运行无需启动开发服务器。

## 外观

在设置中选择浅色、深色或跟随系统。两种主题共用顶部导航和页面布局，实时测速的弧形表显示主控上报的 PWM 占空比。主题切换不改变电机控制状态。

软件内嵌小米 MiSans Regular 和 Semibold 原版 WOFF2 字体，离线可用。字体来源和许可见 [小米官网](https://hyperos.mi.com/font/download)。请勿单独分发字体文件。

## 使用

- 实时测速依赖 ST-Link 驱动和 STM32CubeProgrammer CLI。关闭其他占用探针的应用，再点连接并采集。支持已登记的 Debug、PushTest 和 PushRun 固件。未通过校验的固件会被拒绝。当前 PushRun 在启动检查通过后会自动输出 10% PWM。详见[项目版本对比与固件选择](../README.md)。软件不会写入主控，断开不等于电机停机。
- 板上转速按 30/68 预换算。上位机乘以实际齿数比与 30/68 的比值，再以 198.86 mm 的默认轮周长估算线速度。调整参数影响当前整段记录。暂停只冻结波形和表格。切换模式停止采集，保留本次会话记录。退出前请导出。
- 模拟演练选择正转或反转，按静止起转逐档降低占空比。模拟不控制硬件。两个方向分别导出 CSV。
- 设备自检用于断开电机动力后的慢速双向手转。串口默认仅监听。取消监听只适用于独占直连编码器。
- 记录分析支持测速 CSV 及原项目的单方向角度 / PWM 记录。超过 12 MB 请先分段。日志为会话内最近 2000 条。

## 构建

Vue 3、Element Plus、ECharts、Vite 和 Tauri 2。使用 PowerShell 7 在本目录运行 ./build.ps1，重建前关闭运行中的便携版。需要 Node.js（建议 22 LTS）、Rust、Windows 编译工具和 .NET Framework 4.8。此机优先使用 .tools 下的项目专用 Rust GNU 工具链及本机 MinGW 资源工具。其他机器可用标准 Windows Rust MSVC 工具链。前端开发先运行 ./bridge.ps1，再运行 npm run tauri dev。

Bridge.cs 和相邻 MotorLab/source 中的通信与分析类由 bridge.ps1 编译。Rust 在构建时嵌入此组件，启动时将其释放到临时目录并以管道通信。只使用本机通信，不对外开放端口。现阶段系统接口及通信层依赖 Windows，未提供 macOS 或 Linux 构建。


