# 桌面工作台

`Mochi.Frontend/` 是 Mochi 的 Avalonia 12（.NET 11）桌面客户端：一个承接零散记录、
管理历史对话并在本地持久化工作台数据的工作台。对话页接入现有的 `Mochi.Client.Agents` Agent
loop，由 `AgentRunner` / `SessionDriver` 驱动 DeepSeek，而不是本地假回复。

## 运行

需要 Windows 11 x64 和 .NET SDK 11。在仓库根目录执行：

```powershell
dotnet build Mochi.slnx
$env:MOCHI_BACKEND_API_KEY = "sk-..."
dotnet run --project Mochi.Frontend
```

也可以直接运行构建产物 `Mochi.Frontend\bin\Debug\net11.0\Mochi.Frontend.exe`。
基础工作台、记录、速记悬窗和会话管理不依赖网络；读取历史消息和发送对话需要
DeepSeek API Key 以及 `Mochi.Backend.exe`。

- `MOCHI_BACKEND_EXE` 可指向 `Mochi.Backend.exe`；未设置时会先在
  `Mochi.Frontend.exe` 所在目录和 `AppContext.BaseDirectory` 向上查找，再查找
  相邻的旧版 `data_*` 目录，最后在仓库的 `Mochi.Backend/bin/{Debug,Release}/net11.0/`
  中查找。
- `MOCHI_DEEPSEEK_BASE_URL`、`MOCHI_DEEPSEEK_MODEL` 可覆盖默认端点与模型；
  否则读取后端目录的 `mochi.backend.conf.json`，再退回
  `https://api.deepseek.com` 和 `deepseek-flash`。会话运行时的配置快照写到
  `%LOCALAPPDATA%\Mochi\backend\agent-session.conf.json`，后端数据在
  `%LOCALAPPDATA%\Mochi\agent-data\`。
- `MOCHI_DATA_DIR` 可覆盖 `%LOCALAPPDATA%\Mochi` 这个本机数据根目录（工作台数据、
  后端快照和 Backend Session 数据都会跟着移动）；`MOCHI_DATA_PATH` 只覆盖工作台
  JSON 的路径。
- DeepSeek API Key 可以在设置窗口里填写，用当前 Windows 用户的 DPAPI 加密后保存；
  留空时使用 `MOCHI_BACKEND_API_KEY` 环境变量。设置里的 Key 优先于环境变量。
- **同一时间只允许一个前端实例**：进程启动时先获取
  `Local\Mochi.Frontend.SingleInstance` 命名互斥量，拿不到就尝试把已有窗口调到
  前台，然后立即退出。速记悬窗是同一个前端进程里的子窗口，不绕过这个限制。

## 结构

界面由编译后的 AXAML 布局构成，ViewModel 负责数据绑定和交互状态：

- `Mochi.Frontend/Views/MainWindow.axaml`：主壳层，包含侧边栏、顶栏、内容区、输入框、
  Toast 和三个页面的宿主。
- `Mochi.Frontend/Views/HomeView.axaml`、`RecordsView.axaml`、`ChatView.axaml`：
  工作台、记录库、对话三个页面。
- `Mochi.Frontend/Views/*Dialog.axaml`：确认、文本输入、记录编辑、分类管理和设置窗口。
- `Mochi.Frontend/Views/QuickCaptureWindow.axaml`：置顶的速记悬窗。
- `Mochi.Frontend/Controls/RecordCard.axaml`、`Markdown/MarkdownBlock.cs`：可复用的记录
  卡片和轻量 Markdown 文本控件。
- `Mochi.Frontend/Styles/Theme.axaml`：Fluent UI 风格主题、按钮、卡片、弹窗、输入框和气泡
  样式。
- `Mochi.Frontend/ViewModels/MainViewModel.cs`：壳层状态，负责导航、侧边栏、顶栏、
  Toast、导入和跨页面动作；`HomeViewModel`、`RecordsViewModel`、`ChatViewModel`、
  `ComposerViewModel` 各自管理页面或共享输入框。
- `Mochi.Frontend/Services/DialogCoordinator.cs`：显示模态窗口并把结果写回本地存储；
  `AgentChatService.cs`、`BackendRuntime.cs`：持有前端生命周期内的
  `ISessionRuntime` / `IAgentRunner`，通过现有 Agent loop 调用 DeepSeek。
- `Mochi.Frontend.Core/WorkbenchTools.cs`：工具策略预设、可选工具说明和工作区解析。
- `Mochi.Frontend/Program.cs`：单实例互斥和 Avalonia 启动入口。

主窗口分为三块：左侧是导航、会话搜索与会话列表；中间是当前页面的内容；底部是
“雷霆输入框”——在工作台和记录库里负责收下速记并自动保存，在对话里负责给 Agent
发消息。

### 自适应、侧边栏与主题

默认窗口 1440×900，最小窗口 1120×720。侧边栏和主内容区放在可伸缩的 Grid 列中，
文字换行、记录列表和消息列表随窗口尺寸变化。

侧边栏与主内容区之间有一条竖向分隔条，可以直接拖动调整宽度；宽度范围是 220–480
DIP，默认 270 DIP。松开拖动后会防抖写入 `workbench.json` 的 `settings.sidebarWidth`，
下次启动继续使用这个宽度。

主题采用 Windows 11 Fluent UI：浅色/深色两套表面颜色和运行时选择的强调色，使用
Segoe UI Variable 字体，控件圆角为 4–8 px。模态窗口是无边框、居中显示的卡片，
只保留内容里居中的图标关闭按钮。类别颜色由 `ViewModels/CategoryPalette.cs` 映射为
Fluent 语义色标签，并在深浅模式下使用对应的浅底深字/深底浅字颜色。

### 输入框

- 支持多行输入。默认 `Enter` 发送/记下，`Ctrl+Enter` 换行；点击左下角“发送方式”
  可切换成 `Ctrl+Enter` 发送、`Enter` 换行，立即生效并保存设置。
- 记录模式可通过“归入”选择分类；保存后立刻出现在工作台和记录库中。
- 对话模式发送后，顶栏下方显示 Agent 状态（连接、第几步、工具活动），消息气泡
  实时显示流式文本；点击“停止”会取消 `AgentRunner` 的运行并强制停止对应的
  Backend，随后保留一条“已停止这次回复”的说明。

### 设置、工作区与工具策略

- 点击顶栏“设置”或侧边栏的“工作区”条目打开设置窗口。设置保存在本机
  `workbench.json`，修改后从下一轮对话开始使用；当前正在运行的回复不会被中途改动。
- **工作区**是 Agent 文件工具的根目录，默认为当前用户的“文档”文件夹，可以通过
  “选择文件夹…”或直接输入完整路径修改。文件访问规则会同步把工作区的
  `read` / `write` 白名单设为该目录（仍排除 `.env` 与 `secrets`），并把 Session
  元数据的 `Workspace` 设为同一路径。工作区变更后 Session 运行时会按新的配置档
  重启旧 Backend；文件工具只会看到工作区内的相对路径。
- **工具策略**提供四档：`只读`（`read`、`listdir`、`grep`）、`工作区读写`
  （只读 + `write`、`edit`）、`完整工具`（工作区读写 + `shell`、`js`、
  `deepseek_web_search`、`deepseek_read_url`、`deepseek_web_search_local`、
  `deepseek_read_url_local`、`webfetch`）和`自定义`（逐项勾选）。未选中的工具会被
  禁用；`*_danger` 类工具不提供。`shell` 可在当前用户权限下执行命令，且不受
  `filesystem` 白名单约束；联网工具可能产生 DeepSeek API 费用，请只在受信任的任务中启用。
- 前端把选中的工具名作为 `AgentProfile.AllowedTools`，并传入只拒绝审批调用的
  `IToolPolicy`。没有 `ToolPolicy` 时 `AgentRunner` 会禁用全部工具，所以这一步不能省略。
- 每轮 Agent 运行都会打开/创建一个 Session driver，通过 `GetMetadata` / `SetMetadata`
  写入 Session 工作区；新建 Session 时再由前端写入系统指令，然后把同一个 driver
  交给 `AgentRunner`。前端不直接读写 Session 文件，也不绕过 `ISessionRuntime`。
- 会话运行时由前端生命周期内的一个 `ServiceProvider` 持有，只在退出时释放：
  同一 Session 连续发消息会继续使用原来的 Backend，不会每条消息重启一次。
  只有配置档变化（工作区、文件系统规则、模型端点或 API Key）时，运行时才会按设计
  切换 Backend。会话仍通过 `SessionRuntime` 的池和回收规则管理。
- **Agent 设置**包括思考强度（`low` / `high` / `max` / `none`，默认 `low`）和
  最大步数（1–64，默认 16），作为下一轮 `AgentProfile` 的 `Thinking` / `MaxSteps`。
- **显示与输入**可以开关“显示模型的思考过程”“显示工具调用的参数和结果”以及
  `Ctrl+Enter` 发送；发送快捷键和侧边栏的“发送方式”按钮共用同一个持久化设置。
- **外观**支持浅色、深色、跟随系统三种主题模式，以及 Fluent 蓝、薄荷青、琥珀橙、
  紫藤、樱粉五种强调色；保存后立即应用并写入工作台设置。
- **模型 API**可以直接配置 DeepSeek API Key。密钥用 DPAPI 按当前 Windows 用户
  加密后写入 `protectedApiKey`，`workbench.json` 中不会出现明文；输入框默认遮蔽，
  可以临时勾选“显示”。清空后保存会删除本机保存的 Key，并回退到环境变量。
- 思考过程和工具调用直接来自 Agent 事件：思考过程来自模型接口返回的
  `reasoning_content`，工具调用卡片显示名称、参数、状态和结果。它们会随助手消息
  一起保存到工作台 JSON，重新打开会话后仍可查看；关闭显示开关只影响展示，不删除
  已经保存的内容。

### 速记悬窗

- 点击侧边栏“速记悬窗”或按 `Ctrl+Shift+Space` 打开，窗口置顶但属于同一前端进程。
- 支持选择分类和 `Ctrl+Enter` 收下；保存后来源记为“速记悬窗”，工作台和记录库
  立即刷新。关闭窗口不会丢失已有记录。

### 记录库

- 支持按内容、分类或来源的关键词搜索，以及按分类筛选。
- 每条记录可以编辑内容与分类，也可以删除；删除前会二次确认。
- “管理分类”可以新增、重命名和删除分类。重命名同步修改已有记录；删除分类会把
  记录移入固定的“未分类”，不会删掉记录。
- 支持通过系统文件选择窗口导入文本文件（`.txt`、`.md`、`.json`、`.csv`，上限
  2 MB）为一条记录。

### 对话与 Agent

- 左侧“新对话”创建或复用一个空会话；会话支持标题搜索、继续、置顶、重命名和删除。
- 每个会话保存 `BackendSessionId`。第一次发送时 `AgentRunner` 创建 Backend Session，
  后续继续使用同一个 Session；销毁会话时同时删除对应的 Backend Session。
- 新 Session 的 Agent 指令说明它是 Mochi 的中文助手；工具由设置中的工具策略决定
  （默认只读 `read`、`listdir`、`grep`）。文件工具以设置的工作区为根，受 Backend
  文件系统白名单约束（排除 `.env` 与 `secrets`）；联网和 Shell 工具由对应策略开关
  控制。Agent 事件中的步骤和工具活动会显示在消息气泡和状态标签上。
- 对话消息只由 Backend Session 持久化，前端不再把消息正文、思考过程或工具调用
  写入 `workbench.json`。`workbench.json` 里只有会话标题、置顶、`BackendSessionId`
  等元数据；打开已有会话时通过 `GetMessages` 从 Backend 读取历史并投影成界面消息，
  逐段合并同一轮的多步助手消息。前端内存中的消息列表只是当前显示缓存。
- 用户消息、助手 Markdown 正文、思考过程、工具参数和结果都使用可选择文本控件，
  可以直接选中文本来复制。
- 运行失败或缺少 API Key 时显示错误 Toast，不生成假的助手回复。停止提示只保留在
  当前界面缓存中，不写入用户数据；重新打开会话会重新以后端历史为准。

## 本地数据

前端不直接读写 Backend 的 Session 数据，也不绕过 Backend 的会话锁。工作台自己的数据
放在 `%LOCALAPPDATA%\Mochi\workbench.json`，可用 `MOCHI_DATA_PATH` 指向隔离的数据
文件（测试和冒烟场景）。

`WorkbenchStore` 每次修改都会写同目录临时文件再原子替换目标文件。文件里保存：

- `records`：速记、速记悬窗、导入文本及其分类、来源、创建/更新时间；
- `conversations`：会话标题、置顶、`BackendSessionId` 和创建/更新时间；不保存消息；
- `categories`：分类列表，`未分类` 为固定兜底分类；
- `settings`：发送快捷键、侧边栏宽度、工作区路径、工具策略、自定义工具名单、
  思考强度、最大步数、显示开关、主题、强调色以及 DPAPI 加密后的 API Key。

首次运行且文件不存在时创建空工作台，不写入任何演示记录或会话。旧版 Godot 工作台的数据位于
`%APPDATA%\Godot\app_userdata\Mochi\`，本版不会自动移动旧数据；需要保留旧内容时，
可在首次启动前手动复制 `workbench.json` 到新路径（`agent-data` 和 `backend` 如需
延续旧的后端会话也一并复制）。旧版前端曾在 `workbench.json` 的会话里镜像
`messages`；新版加载时会忽略该字段，历史消息只从 `agent-data` 的 Backend Session
读取，因此需要保留历史时应复制后端数据而不是旧的消息镜像。

## 测试

```powershell
dotnet test Mochi.Frontend.Tests/Mochi.Frontend.Tests.csproj
```

测试包含三类：

- `WorkbenchStoreTests`：不依赖 UI 框架的核心逻辑，覆盖持久化、检索、分类、会话、
  首次空工作台、仅存的会话元数据与标题搜索、侧边栏宽度、工作区与工具策略、
  Agent 选项、主题和加密 API Key。
- `AvaloniaUiTests`：使用 `Avalonia.Headless.XUnit` 在真实 Avalonia 调度器上创建
  `MainWindow`，覆盖渲染、侧边栏宽度恢复/保存、共享输入框新增记录与两种回车发送
  设置、搜索、页面导航、速记悬窗快捷键与 `Ctrl+Enter` 保存，以及借助测试替身覆盖
  流式回复、Backend Session ID 保存、停止和失败说明；还会用 Backend 历史替身校验
  消息重新加载与可选择文本，直接创建设置窗口校验工作区、工具策略、API Key 加密、
  主题/强调色及 Agent/显示设置保存，并渲染思考过程、工具调用卡片和深色主题页面。
- `AgentChatIntegrationTests`：启动真实 `Mochi.Backend.exe` 和测试用的流式模型
  服务，验证新建 Session 写入工作区元数据、工具白名单和思考强度实际下发给模型、
  `read` 工具能读到工作区文件、模型返回的思考过程和工具调用详情可由新的
  `GetMessages` 读取还原，同一 Session 连续发消息复用同一个 Backend 进程。
  测试通过环境变量把数据目录和
  Backend 路径隔离到临时目录，不读取本机工作台数据。

## 发布 Windows 程序

`Mochi.Frontend/Mochi.Frontend.csproj` 通过项目引用保证 Backend 先构建，并用
`CopyBackendToOutput` 把 Backend 的完整输出（exe、dll、deps/runtimeconfig、配置和
运行时依赖）复制到 `$(OutDir)`。发布示例：

```powershell
dotnet publish Mochi.Frontend/Mochi.Frontend.csproj -c Release -r win-x64 --self-contained true -o dist\Mochi-Windows-x64
```

发布目录中的 `Mochi.Frontend.exe` 和 `Mochi.Backend.exe` 必须放在一起（Backend
的 dll、deps、runtimeconfig 和配置也必须在旁边）；运行时也可以用
`MOCHI_BACKEND_EXE` 显式覆盖 Backend 路径。

## 当前边界

- 对话依赖 DeepSeek 与 Mochi Backend；未配置 Key 时会明确失败。
- 默认工具策略是只读；设置里可手动启用工作区写入、Shell、JavaScript 和联网工具。
  目前没有逐次工具调用审批 UI，未启用的工具直接禁用，不会被询问或执行。
- 不包含记录整合/总结或产物编辑、导出功能。
- 所有界面都由编译后的 AXAML 和样式表描述；只有系统文件选择窗口由平台存储 API
  打开。
