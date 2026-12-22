# Mochi

NJUPT SAST 2026 C#/C++ WoC

Mochi 是一个面向 Windows 11 x64 的 AI 对话 Agent。任一时刻每个 Session 独占一个
Backend 进程；Backend 负责会话持久化、模型请求和工具执行，`Mochi.Client.Agents`
在其上驱动 Agent loop。

## 开始使用

需要 Windows 11 x64 和 .NET SDK 11。在仓库根目录执行：

```powershell
dotnet build Mochi.slnx
dotnet test Mochi.Backend.Tests/Mochi.Backend.Tests.csproj
dotnet test Mochi.Frontend.Tests/Mochi.Frontend.Tests.csproj
```

运行 CLI 前设置 `MOCHI_BACKEND_API_KEY`。配置快照默认读取
`Mochi.Backend/mochi.backend.conf.json`：

```powershell
$env:MOCHI_BACKEND_API_KEY = "sk-..."
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend --tools read,listdir,grep "Summarize this directory"
```

通过 `Mochi.Client` 托管 Backend 的宿主也可以在 `BackendProfile.ApiKey` 或
`BackendControllerOptions.ApiKey` 中显式传入密钥，不必设置进程环境变量。

配置项、协议和全部 CLI 选项见 [Backend 行为与使用](docs/backend.md)。

桌面工作台使用 Avalonia 12 和 .NET 11 运行，界面采用 Fluent UI 风格；设置里可以配置 API Key、切换深浅主题与强调色、工作区、Agent 工具策略、思考强度和最大步数，对话会展示模型思考过程与工具调用。对话通过 Mochi Agent loop 调用 DeepSeek，消息只保存在 Backend Session，工作台 JSON 只保存会话元数据；
API Key 可以在启动后的设置窗口填写并加密保存，也可以设置 `MOCHI_BACKEND_API_KEY`。运行方式、快捷操作和本地数据位置见
[桌面工作台](docs/frontend.md)。

## 项目结构

| 目录 | 内容 |
| --- | --- |
| `Mochi.Backend` | Backend 进程：Session、消息、对话帧、工具和 Agent loop。 |
| `Mochi.Client` | `BackendController` 与 Session 运行时（Backend 池、`SessionDriver`）。 |
| `Mochi.Client.Agents` | `AgentRunner`、工具策略和 Client 侧 Agent 事件。 |
| `Mochi.Cli` | 基于 Agent loop 的命令行客户端。 |
| `Mochi.Protocol` | Client 与 Backend 共用的协议、消息和事件类型。 |
| `Mochi.Backend.Tests` | Backend、Client 运行时和 CLI 的测试；`Mochi.Backend.Tests.FixtureTools` 是测试用外部工具程序集。 |
| `Mochi.Frontend` | Avalonia 桌面工作台：XAML 界面、页面模型、弹窗、速记悬窗和 Agent 对话。 |
| `Mochi.Frontend.Core` | 不依赖 UI 框架的前端核心：工作台数据模型、JSON 持久化与检索。 |
| `Mochi.Frontend.Tests` | 前端核心测试与 Avalonia Headless UI 测试。 |
| `docs` | 设计文档。 |

## 文档

- [项目架构](docs/architecture.md)：Client、Backend 与 Session 的关系和复用规则。
- [Backend 行为与使用](docs/backend.md)：会话数据、命令协议、对话、工具调用、CLI 和配置。
- [工具扩展](docs/tools.md)：新增工具的方法、注册和执行流程。
- [Client Session 运行时](docs/client.md)：Backend 池、冷热分配、事件分发和单驱动者约束。
- [Agent loop](docs/agent-loop.md)：Backend 步进、默认工具名单、进程内事件和客户端驱动。
- [桌面工作台](docs/frontend.md)：Avalonia 界面、真实 Agent loop 对话、本地存储、单实例与 Windows 发布。

参与开发前请先读 [AGENTS.md](AGENTS.md)。

## 许可证

本项目采用 [MIT 许可证](LICENSE)。
