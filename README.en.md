# MROToolkit

[![Windows CI](https://github.com/xmsjx/MROToolkit/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/xmsjx/MROToolkit/actions/workflows/ci.yml) ![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4) [![GPL-3.0-only](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

[中文](README.md) · **English**

**MROToolkit (MRT)** is a free, open-source Windows laptop control utility for Mechrevo and select compatible models.

<a href="docs/images/dashboard-wide.png"><img src="docs/images/dashboard-wide.png" alt="MROToolkit wide dashboard" width="620"></a>

## Interface

The wide dashboard shows hardware readings and settings. The compact window puts performance modes and quick controls within reach. The desktop overlay can show temperatures, power draw, and fan speeds while the main window is hidden.

<a href="docs/images/dashboard-mini.png"><img src="docs/images/dashboard-mini.png" alt="MROToolkit compact dashboard" width="260"></a>

<a href="docs/images/sensor-overlay.png"><img src="docs/images/sensor-overlay.png" alt="Sensor overlay" width="320"></a>

## Getting started

Open MRT from the Windows notification area. Wait for the dashboard to show that the controller is ready, then choose a performance mode. Use the window layout switch to move between the wide dashboard and compact window.

## Features

- **Performance and cooling**　Switch performance and GPU modes, save custom power profiles, and edit fan curves.
- **Display and lighting**　Adjust resolution, refresh rate, and scaling. Manage ICC profiles, color enhancement, and device lighting.
- **Battery and quick controls**　View battery status and use model-dependent controls for charge limits, fan boost, and Fn Lock.

<details>
<summary>View more screenshots</summary>

<a href="docs/images/custom-performance.png"><img src="docs/images/custom-performance.png" alt="Custom performance configuration" width="400"></a>

<a href="docs/images/fan-curve.png"><img src="docs/images/fan-curve.png" alt="Wide fan curve editor" width="620"></a>

<a href="docs/images/display-settings.png"><img src="docs/images/display-settings.png" alt="Wide display settings" width="620"></a>

<a href="docs/images/lighting.png"><img src="docs/images/lighting.png" alt="Wide lighting settings" width="620"></a>

<a href="docs/images/more-switches.png"><img src="docs/images/more-switches.png" alt="Wide extra switches" width="620"></a>

</details>

### Custom profiles and fan curves

Save Windows power settings, CPU power and temperature limits, and supported GPU tuning options in separate profiles. Select a profile in the fan curve editor, drag the duty points, and apply the changes.

### Display controls and lighting

Resolution and refresh-rate changes have a 15-second confirmation window. Windows custom scaling may require signing out. Import ICC profiles or adjust color enhancement from the display page. Supported lighting devices also offer idle and battery-powered shutoff options.

## Compatibility

MRT supports select Uniwill, Baolongda, IP3, and Xingyao models. Available features and ranges depend on the device.

- **GCU mode**　On supported Uniwill models, MRT controls hardware through the GCU service and can coexist with the vendor control center.
- **EC mode**　MRT takes exclusive control of supported EC features and can run independently of the vendor control center.

## Build from source

Use Windows 10 or 11 x64 and the .NET 10 SDK. Run the following command from the repository root.

~~~powershell
dotnet build tools/dev/wpf-p0/WpfP0.csproj -c Release
~~~

The executable is at `tools/dev/wpf-p0/bin/Release/net10.0-windows10.0.19041.0/MROToolkit.exe`. Windows CI builds the project and checks layer boundaries for pushes and pull requests targeting `main` or `dev`.

## Report an issue

Include the model, motherboard identifier, MRT version, control mode, and steps to reproduce the issue. Export diagnostics from the app if available. [Open an issue](https://github.com/xmsjx/MROToolkit/issues)

## License and acknowledgements

MROToolkit builds on the L-Mechrevo-Next rewrite. Thanks to the contributors to the early L-Mechrevo project and to the community members who help with device support, testing, and feedback. [L-Mechrevo-Next](https://github.com/xmsjx/L-Mechrevo-Next) · [L-Mechrevo](https://github.com/LiangyuLu-lly/L-Mechrevo)

| Category | Projects |
| --- | --- |
| Device identification and hardware control | [OpenRevo](https://github.com/faintonce/open-revo)、[JiaolongControl](https://github.com/GaoXanSheng/JiaolongControl)、[DOUZHANZHE-Control](https://github.com/KanzakiK/DOUZHANZHE-Control)、[coreboot](https://github.com/coreboot/coreboot)、[Linux](https://github.com/torvalds/linux) |
| EC and charge limits | [14XA Uniwill EC](https://github.com/Qxingyue/-14XA-Uniwill-EC-)、[mechrevo-wujie14-ec](https://github.com/viewv/mechrevo-wujie14-ec)、[JiaoLong16Pro-Battery-threshold](https://github.com/Zcodeoooo/JiaoLong16Pro-Battery-threshold)、[uniwill-ec-charge-limit](https://github.com/losewayy/uniwill-ec-charge-limit) |
| Fan and liquid cooling | [wujie-fan-control](https://github.com/jpy794/wujie-fan-control)、[watercooler-manager](https://github.com/tomups/watercooler-manager) |
| Hardware access and performance tuning | [G-Helper](https://github.com/seerge/g-helper)、[PawnIO](https://github.com/namazso/PawnIO)、[PawnIO.Modules](https://github.com/namazso/PawnIO.Modules)、[intel-undervolt](https://github.com/kitsunyan/intel-undervolt) |
| AMD SMU | [SMUDebugTool](https://github.com/irusanov/SMUDebugTool)、[ZenStates-Core](https://github.com/irusanov/ZenStates-Core)、[ryzen_smu](https://github.com/leogx9r/ryzen_smu)、[Universal-x86-Tuning-Utility](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility)、[RyzenAdj](https://github.com/FlyGoat/RyzenAdj) |
| Keyboard lighting and display | [BetterRGB](https://github.com/EpicYamo/BetterRGB)、[BetterRGB-ITE8291-Adaptive](https://github.com/ZavierChen/BetterRGB-ITE8291-Adaptive)、[NullSignal](https://github.com/IYATT-yx/NullSignal)、[Mechrevo-control-center-linux](https://github.com/Here-is-Daiyu/Mechrevo-control-center-linux/) |
| Sensors and device information | [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)、[NvAPIWrapper](https://github.com/falahati/NvAPIWrapper)、[BlackSharp](https://github.com/Blacktempel/BlackSharp)、[DiskInfoToolkit](https://github.com/Blacktempel/DiskInfoToolkit)、[RAMSPDToolkit](https://github.com/Blacktempel/RAMSPDToolkit) |
| Communication and data processing | [MQTTnet](https://github.com/dotnet/MQTTnet)、[HidSharp](https://github.com/IntergatedCircuits/HidSharp)、[Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) |
| UI and Windows integration | [WPF](https://github.com/dotnet/wpf)、[.NET Runtime](https://github.com/dotnet/runtime)、[C#/WinRT](https://github.com/microsoft/CsWinRT)、[TaskScheduler](https://github.com/dahall/TaskScheduler)、[WPF UI](https://github.com/lepoco/wpfui)、[iNKORE UI.WPF.Modern](https://github.com/iNKORE-NET/UI.WPF.Modern)、[Windows UI Library](https://github.com/microsoft/microsoft-ui-xaml) |

MROToolkit is licensed under GPL-3.0-only. [License](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

## Disclaimer

MROToolkit is an independent project unaffiliated with Mechrevo. Adjusting power limits or overclocking carries risks.
