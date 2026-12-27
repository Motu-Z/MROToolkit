# MROToolkit

[![Windows CI](https://github.com/xmsjx/MROToolkit/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/xmsjx/MROToolkit/actions/workflows/ci.yml) ![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4) [![GPL-3.0-only](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

**中文** · [English](README.en.md)

**MROToolkit（MRT）** 是一款免费开源的 Windows 笔记本控制工具，面向机械革命及部分兼容机型。你可以在同一个窗口里切换性能模式、调整风扇曲线、管理充电上限，也可以在游戏时用悬浮窗查看温度、功耗和风扇转速。

[下载与版本记录](https://github.com/xmsjx/MROToolkit/releases) · [机型兼容性](#机型兼容性) · [反馈问题](https://github.com/xmsjx/MROToolkit/issues) · [从源码构建](#从源码构建)

<a href="docs/images/dashboard-wide.png"><img src="docs/images/dashboard-wide.png" alt="dashboard wide" width="620"></a>

## 安装与上手

1. 在 [Releases](https://github.com/xmsjx/MROToolkit/releases) 中展开对应版本的 **Assets**，下载名称以 `-setup.exe` 结尾的安装包。若尚无安装包，可按下文从源码构建。
2. 在 Windows 10 或 11 的 x64 系统上运行安装包。若系统提示缺少运行时，请安装 [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。
3. 启动 MRT，等左上角显示 **已就绪**。在首页选择性能模式，点击右上角的 **小窗** 或 **宽屏** 切换布局。

MRT 免费提供全部功能。你可以在软件内点击 **检查更新** 获取新版本。

## 三种方式查看和控制电脑

**宽屏** 适合把温度、功耗和转速放在一起看。需要精细调整时，从左侧导航进入自定义性能、风扇曲线、屏幕或灯光页面。

**迷你窗** 集中了常用档位和快捷开关。点击快捷开关区的 **自定义**，可以把常用操作放到手边。

<details>
<summary>查看迷你窗</summary>

<a href="docs/images/dashboard-mini.png"><img src="docs/images/dashboard-mini.png" alt="MROToolkit 迷你窗" width="260"></a>

</details>

**悬浮窗** 可以在主窗口收起后继续显示选定的传感器数据。CPU 和 GPU 分行排列，便于对照负载变化时的温度和风扇响应。

<a href="docs/images/sensor-overlay.png"><img src="docs/images/sensor-overlay.png" alt="sensor overlay" width="320"></a>

## 功能一览

### 性能与散热

在首页切换静音、平衡、狂暴或自定义模式。支持双狂暴的机型还可分别选择静音狂暴和高能狂暴。显卡模式支持核显、混合或独显直连，具体选项由设备决定。

* **自定义性能**　为不同场景保存配置，组合 Windows 电源模式、CPU 功耗与温度限制、GPU 动态加速和超频偏移。
* **风扇曲线**　选择要编辑的配置，拖动温度节点调整风扇占空比。顶部实时显示温度、功耗和转速，方便比较调整前后的变化。
* **强冷**　点击快捷开关或按默认快捷键 `Ctrl + Shift + Q` 开启或关闭强冷。

<details>
<summary>查看自定义性能和风扇曲线</summary>

<a href="docs/images/custom-performance.png"><img src="docs/images/custom-performance.png" alt="自定义性能配置" width="400"></a>

<a href="docs/images/fan-curve.png"><img src="docs/images/fan-curve.png" alt="fan curve" width="620"></a>

</details>

### 屏幕与灯光

* **屏幕参数**　选择分辨率、刷新率和 DPI 缩放。切换分辨率或刷新率后，请在 15 秒内确认，超时将恢复原设置。Windows 自定义缩放可能需要注销后生效。
* **校色与色彩增强**　导入 ICC 配置文件，选择色彩预设，调整色温、饱和度和伽马等参数。
* **灯光**　按键盘类型调整亮度、颜色和灯效。支持的机型还可控制灯带和 Logo 灯，设置空闲关灯时间或离电自动关灯。

<details>
<summary>查看屏幕和灯光设置</summary>

<a href="docs/images/display-settings.png"><img src="docs/images/display-settings.png" alt="display settings" width="620"></a>

<a href="docs/images/lighting.png"><img src="docs/images/lighting.png" alt="lighting" width="620"></a>

</details>

### 电池与快捷开关

电池卡片显示可读取的电量、供电方式和充放电信息。支持限充的机型可选择电池保护档位，部分机型还可自定义充电上限。

在 **更多开关** 中可以控制触摸板、摄像头、麦克风、Fn 键锁和 Win 键等。屏幕提示（OSD）跟随软件的深浅色主题。

<details>
<summary>查看输入设备和键盘快捷开关</summary>

<a href="docs/images/more-switches.png"><img src="docs/images/more-switches.png" alt="more switches" width="620"></a>

</details>

## 机型兼容性

MRT 已为同方（Uniwill）、宝龙达、英众（IP3）及星耀等平台的部分机型提供适配。同一系列也可能使用不同主板、键盘控制器或固件，截图中的可用功能和参数范围以实际设备为准。

|你看到的界面|适用情况|
|-|-|
|性能模式占满整行|设备未提供显卡切换功能，按可用档位排列按钮|
|狂暴按钮右上角出现 OC|独显在位且当前档位支持 GPU 超频|
|电池卡片只显示状态|设备未提供可用的电池限充控制|
|设置中可选择 GCU 或 EC|部分同方机型支持两种控制方式，切换后按提示重启 MRT|

部分同方机型可使用以下两种控制模式：

* **GCU 模式**　通过 GCU 服务控制硬件，可与官方控制台共存。MRT 复用兼容的 GCU 服务，不会停止该服务；开启界面隔离时仅关闭官方控制台界面。
* **EC 模式**　由 MRT 通过系统驱动直接接管设备支持的 EC 功能，不依赖官方控制台。为避免控制冲突，MRT 会关闭官方控制台界面并停止相关 GCU 服务，切回 GCU 模式时会将已安装的 GCU 服务设为 Windows 自动启动。

不同机型提供的模式和功能可能不同，以设置页实际显示的选项为准。

> 调整电压、频率或功耗前，请先保存稳定配置并退出其他同类调节工具。截图中的参数仅用于展示界面。

## 反馈问题与申请适配

请先在 [Issues](https://github.com/xmsjx/MROToolkit/issues) 搜索相同机型或现象。新建问题时，以下信息有助于复现问题。

* **设备**　完整型号、主板编号、CPU、GPU 和 BIOS 版本。
* **环境**　MRT 版本、Windows 版本、供电状态，以及当前控制方式（如有）。
* **复现过程**　从哪个页面开始、执行了什么操作、预期结果和实际表现。
* **诊断信息**　复现后点击 **诊断** 导出诊断包。公开上传前请检查附件中的个人信息。

## 从源码构建

使用 Windows 10 或 11 x64 和 .NET 10 SDK。在仓库根目录运行以下命令。

~~~powershell
dotnet build tools/dev/wpf-p0/WpfP0.csproj -c Release
~~~

可执行文件位于 `tools/dev/wpf-p0/bin/Release/net10.0-windows10.0.19041.0/MROToolkit.exe`。推送或提交 PR 到 `main` 或 `dev` 时，Windows CI 会检查构建和分层。

## 许可与致谢

MROToolkit 基于 [L-Mechrevo-Next](https://github.com/xmsjx/L-Mechrevo-Next) 重构版继续开发。重构版将 WPF 界面与硬件控制核心分离，提供了 EC 模式、多机型适配、灯光控制、色彩增强和屏幕校色等功能。

感谢早期项目 [L-Mechrevo](https://github.com/LiangyuLu-lly/L-Mechrevo) 的贡献者，也感谢参与机型测试、反馈问题和提交代码的社区成员。

以下项目为 MRT 提供了基础组件或技术参考。

|领域|项目|
|-|-|
|机型识别与硬件控制|[OpenRevo](https://github.com/faintonce/open-revo)、[JiaolongControl](https://github.com/GaoXanSheng/JiaolongControl)、[DOUZHANZHE-Control](https://github.com/KanzakiK/DOUZHANZHE-Control)、[coreboot](https://github.com/coreboot/coreboot)、[Linux](https://github.com/torvalds/linux)|
|EC 协议与电池限充|[14XA Uniwill EC](https://github.com/Qxingyue/-14XA-Uniwill-EC-)、[mechrevo-wujie14-ec](https://github.com/viewv/mechrevo-wujie14-ec)、[JiaoLong16Pro-Battery-threshold](https://github.com/Zcodeoooo/JiaoLong16Pro-Battery-threshold)、[uniwill-ec-charge-limit](https://github.com/losewayy/uniwill-ec-charge-limit)|
|风扇与水冷|[wujie-fan-control](https://github.com/jpy794/wujie-fan-control)、[watercooler-manager](https://github.com/tomups/watercooler-manager)|
|硬件访问与性能调节|[G-Helper](https://github.com/seerge/g-helper)、[PawnIO](https://github.com/namazso/PawnIO)、[PawnIO.Modules](https://github.com/namazso/PawnIO.Modules)、[intel-undervolt](https://github.com/kitsunyan/intel-undervolt)|
|AMD SMU|[SMUDebugTool](https://github.com/irusanov/SMUDebugTool)、[ZenStates-Core](https://github.com/irusanov/ZenStates-Core)、[ryzen\_smu](https://github.com/leogx9r/ryzen_smu)、[Universal-x86-Tuning-Utility](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility)、[RyzenAdj](https://github.com/FlyGoat/RyzenAdj)|
|键盘灯效与显示控制|[BetterRGB](https://github.com/EpicYamo/BetterRGB)、[BetterRGB-ITE8291-Adaptive](https://github.com/ZavierChen/BetterRGB-ITE8291-Adaptive)、[NullSignal](https://github.com/IYATT-yx/NullSignal)、[Mechrevo-control-center-linux](https://github.com/Here-is-Daiyu/Mechrevo-control-center-linux/)|
|传感器与设备信息|[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)、[NvAPIWrapper](https://github.com/falahati/NvAPIWrapper)、[BlackSharp](https://github.com/Blacktempel/BlackSharp)、[DiskInfoToolkit](https://github.com/Blacktempel/DiskInfoToolkit)、[RAMSPDToolkit](https://github.com/Blacktempel/RAMSPDToolkit)|
|通信与数据处理|[MQTTnet](https://github.com/dotnet/MQTTnet)、[HidSharp](https://github.com/IntergatedCircuits/HidSharp)、[Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json)|
|界面与系统集成|[WPF](https://github.com/dotnet/wpf)、[.NET Runtime](https://github.com/dotnet/runtime)、[C#/WinRT](https://github.com/microsoft/CsWinRT)、[TaskScheduler](https://github.com/dahall/TaskScheduler)、[WPF UI](https://github.com/lepoco/wpfui)、[iNKORE UI.WPF.Modern](https://github.com/iNKORE-NET/UI.WPF.Modern)、[Windows UI Library](https://github.com/microsoft/microsoft-ui-xaml)|

项目采用 [GPL-3.0-only](LICENSE) 许可证。各组件的许可与贡献说明见[第三方声明](THIRD-PARTY-NOTICES.md)。
