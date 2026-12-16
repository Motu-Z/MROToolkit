# MROToolkit 开发指南

使用 Windows x64 和 .NET 10 SDK。打开根目录的 `MROToolkit.slnx` 可查看全部工程。单独构建应用时使用 `source/MROToolkit.slnx`。首次运行完整构建需要还原测试依赖。

```powershell
dotnet build MROToolkit.slnx -c Release -warnaserror
dotnet run --project source/Build/LayerGuard -c Release --no-build
dotnet test tests/MROToolkit.Welcome.Tests/MROToolkit.Tests.csproj -c Release --no-build
```

公开仓库使用 SHA-256 格式的 Git 对象 ID。当前 .NET 10 SDK 的 GitHub SourceLink 校验会拒绝 64 位十六进制提交 ID，因此公开仓库关闭 SourceLink。排查崩溃时保留对应构建的 PDB、提交 ID 和程序集。

## 项目边界

| 路径 | 职责 |
| --- | --- |
| `source/Desktop` | WPF 窗口、状态展示、输入与异步操作反馈。`Services` 负责界面适配。 |
| `source/Core` | 所有后端逻辑，包括机型识别、能力门控、协议、调度、设备读写与恢复。 |
| `source/Contracts` | 跨层传递的 CPU 调节数据与显示配置类型。保持独立于窗口和驱动。 |
| `source/Dependencies` | 编译时使用的第三方程序集。更新依赖时同步核对许可、版本和运行时输出。 |
| `source/Build` | Windows 构建辅助脚本、PawnIO 安装脚本及分层检查。 |
| `tests/MROToolkit.Welcome.Tests` | 使用模拟输入的 xUnit 回归测试（工程文件名为 `MROToolkit.Tests.csproj`）。 |

后端实现必须放在 Core。窗口和热键向同一领域入口提交意图，设备反馈由 Core 返回。审查时沿调用路径检查 `Services` 和 `BackendProbe`，这两个位置有历史例外，分层检查无法覆盖所有调用。预览开关仅在 Debug 构建中生效。

## 新机型适配

1. 从 `Core/MROToolkit.Hardware/MachineIdentity.cs` 收集设备事实，记录板号、型号、设备代际和可用接口。将型号字符串作为兜底证据。
2. 在 `BackendRouter` 检查有序规则，明确首条命中条件。GCU 仅适用于同方模具。对其他模具覆盖存在残留服务的情况。
3. 核对 `Core/Configuration/MROToolkit.model-registry.json` 和 `Architecture` 中的后端声明。通过 `FeatureGate` 返回支持状态、通道和理由。逐项确认读取、写入、恢复能力。
4. 在对应 Core 模块中实现范围校验、协议转换和回读。将设备已确认、已发送但未确认和失败分别反馈给调用方。快速切换时避免旧回读覆盖最新状态。
5. 在测试项目添加支持和不支持的代表输入。硬件验证记录机型、控制模式、原始状态、操作和回读。日常机禁止 EC 端口扫描，`0x700–0x7FF` 仅使用 `ACPIDriver` 窗口通道。

提交前核对受影响的迷你窗和宽屏入口，说明构建、自动测试以及实际设备验证的范围。部署时一并提供 `MROToolkit.Contracts.dll`、`MROToolkit.Core.dll`、主程序和对应依赖清单。
