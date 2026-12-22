# 桌面工作台

`mochi/` 是 Mochi 的 Godot 4.8（.NET）桌面客户端：一个承接零散记录、管理历史
对话并在本地持久化的工作台。对话页接入现有的 `Mochi.Client.Agents` Agent loop，
由 `AgentRunner` / `SessionDriver` 驱动 DeepSeek，而不是本地假回复。

## 运行

需要 Windows 11 x64、.NET SDK 11 和 Godot 4.8 .NET 版：

```powershell
dotnet build Mochi.slnx
$env:MOCHI_BACKEND_API_KEY = "sk-..."

$godot = "$env:LOCALAPPDATA\godot-hub\installs\4.8-stable-mono\Godot_v4.8-stable_mono_win64_console.exe"
& $godot --path mochi
```

基础工作台、记录、速记悬窗和会话管理不依赖网络；发送对话需要 DeepSeek API Key
以及 `Mochi.Backend.exe`。

- `MOCHI_BACKEND_EXE` 可指向 `Mochi.Backend.exe`；未设置时会在仓库布局下的
  `Mochi.Backend/bin/{Debug,Release}/net11.0/` 里查找。
- `MOCHI_DEEPSEEK_BASE_URL`、`MOCHI_DEEPSEEK_MODEL` 可覆盖默认端点与模型；
  否则读取后端目录的 `mochi.backend.conf.json`，再退回
  `https://api.deepseek.com` 和 `deepseek-flash`。会话运行时的配置快照写到
  `user://backend/agent-session.conf.json`，后端数据在 `user://agent-data/`。
- **同一时间只允许一个前端实例**：进程启动时先获取
  `Local\Mochi.Frontend.SingleInstance` 命名互斥量，拿不到就尝试把已有窗口调到
  前台，然后立即退出。速记悬窗是同一个前端进程里的子窗口，不绕过这个限制。

## 结构

界面由场景资源搭出，C# 只负责绑定数据、响应事件和调用业务逻辑：

- `mochi/scene/main.tscn`：主壳层，包含侧边栏、顶栏、内容区、输入框、Toast、
  弹窗层和速记悬窗实例。
- `mochi/scene/views/`：工作台、记录库、对话三个页面。
- `mochi/scene/dialogs/`：确认、文本输入、记录编辑、分类管理四个弹窗。
- `mochi/scene/components/`：记录卡片、会话行、消息气泡、分类项、空状态等列表模板；
  代码只实例化模板并绑定数据。
- `mochi/scene/quick_capture_window.tscn`：置顶的速记悬窗。
- `mochi/theme/workbench.tres`：统一的 Godot Editor 风格深色主题变体。
- `mochi/scripts/Main.cs`：薄壳层，只负责单实例、侧边栏、顶栏、Toast、导入和
  页面导航协调。
- `mochi/scripts/UI/*Page.cs`：每个页面一个脚本，自己管理控件和数据绑定。
- `mochi/scripts/UI/ComposerBar.cs`：共享输入框的文本、快捷键、分类和忙碌状态。
- `mochi/scripts/UI/WorkbenchBus.cs`、`DialogCoordinator.cs`：页面间事件总线与
  共享弹窗协调。
- `mochi/scripts/Services/AgentChatService.cs`、`BackendRuntime.cs`：注册
  `ISessionRuntime` / `IAgentRunner`，通过现有 Agent loop 调用 DeepSeek。

主窗口分为三块：左侧是导航、会话搜索与会话列表；中间是当前页面的内容；底部是
“雷霆输入框”——在工作台和记录库里负责收下速记并自动保存，在对话里负责给 Agent 发消息。

### 自适应与主题

项目关闭了 canvas 拉伸（`window/stretch/mode="disabled"`），不会把固定画布整体
放大或缩小。侧边栏、顶栏、内容区、输入框都放在容器、锚点和滚动区中，文字换行和
列表滚动随窗口尺寸变化。默认窗口 1440×900，最小窗口 1120×720。

主题 `workbench.tres` 接近 Godot Editor：深色蓝灰面板、细边框、较小的圆角、
蓝色强调色；按钮、卡片、弹窗、输入框和气泡都通过主题变体声明样式。

### 输入框

- 支持多行输入。默认 `Enter` 发送/记下，`Ctrl+Enter` 换行；点击左下角“发送方式”
  可切换成 `Ctrl+Enter` 发送、`Enter` 换行，立即生效并保存设置。
- 记录模式可通过“归入”选择分类；保存后立刻出现在工作台和记录库中。
- 对话模式发送后，顶栏下方显示 Agent 状态（连接、第几步、工具活动），消息气泡
  实时显示流式文本；点击“停止”会取消 `AgentRunner` 的运行并强制停止对应的
  Backend，随后保留一条“已停止这次回复”的说明。

### 速记悬窗

- 点击侧边栏“速记悬窗”或按 `Ctrl+Shift+Space` 打开，窗口置顶但属于同一前端进程。
- 支持选择分类和 `Ctrl+Enter` 收下；保存后来源记为“速记悬窗”，工作台和记录库
  立即刷新。关闭窗口不会丢失已有记录。

### 记录库

- 支持按内容、分类或来源的关键词搜索，以及按分类筛选。
- 每条记录可以编辑内容与分类，也可以删除；删除前会二次确认。
- “管理分类”可以新增、重命名和删除分类。重命名同步修改已有记录；删除分类会把
  记录移入固定的“未分类”，不会删掉记录。
- 支持导入文本文件（`.txt`、`.md`、`.json`、`.csv`，上限 2 MB）为一条记录。

### 对话与 Agent

- 左侧“新对话”创建或复用一个空会话；会话支持标题/正文搜索、继续、置顶、重命名和删除。
- 每个会话保存 `BackendSessionId`。第一次发送时 `AgentRunner` 创建 Backend Session，
  后续继续使用同一个 Session；销毁会话时同时删除对应的 Backend Session。
- 新 Session 的 Agent 指令说明它是 Mochi 的中文助手；自动允许的只读工具为
  `read`、`listdir`、`grep`，只能访问用户“文档”目录（排除 `.env` 与 `secrets`），
  没有写入工具。Agent 事件中的步骤和工具活动会显示在状态标签上。
- 对话内容由 Backend Session 持久化，同时把用户/助手消息镜像到工作台 JSON，
  使会话列表、搜索和离线浏览不依赖后端进程。
- 运行失败或缺少 API Key 时显示错误 Toast，不生成假的助手回复。被停止或失败的
  轮次不会写入伪造的模型回复。

## 本地数据

前端不直接读写 Backend 的 Session 数据，也不绕过 Backend 的会话锁。工作台自己的数据
放在 `user://workbench.json`，即：

```text
%APPDATA%\Godot\app_userdata\Mochi\workbench.json
```

`WorkbenchStore` 每次修改都会写同目录临时文件再原子替换目标文件。文件里保存：

- `records`：速记、速记悬窗、导入文本及其分类、来源、创建/更新时间；
- `conversations`：会话标题、置顶、`BackendSessionId`、消息与更新时间；
- `categories`：分类列表，`未分类` 为固定兜底分类；
- `settings`：发送快捷键等设置。

首次运行且文件不存在时会放入一组示范记录和一个示范会话，便于直接查看页面；之后
即使清空内容也不会再次自动填充。

## 测试

核心逻辑测试不依赖 Godot 引擎：

```powershell
dotnet test Mochi.Frontend.Tests/Mochi.Frontend.Tests.csproj
```

Debug 构建内置 UI 冒烟入口，覆盖新增/编辑记录、搜索、分类新增/重命名、速记悬窗、
Agent 对话（走真实 `AgentRunner` 与流式接口）、停止、会话重命名/置顶/删除和快捷键切换，
截图写到 `MOCHI_SMOKE_DIR`。对话步骤需要真实 DeepSeek Key，或一个兼容
`/chat/completions` 的流式 mock：

```powershell
$env:MOCHI_SMOKE_TEST = "1"
$env:MOCHI_SMOKE_SIZE = "1120x720"   # 建议分别跑 1120x720、1440x900、1760x1000
$env:MOCHI_DATA_PATH = "$env:TEMP\mochi-smoke\workbench.json"
$env:MOCHI_SMOKE_DIR = "$env:TEMP\mochi-smoke"
$env:MOCHI_BACKEND_API_KEY = "test-key"
$env:MOCHI_DEEPSEEK_BASE_URL = "http://127.0.0.1:59124"
$env:MOCHI_BACKEND_EXE = "$PWD\Mochi.Backend\bin\Debug\net11.0\Mochi.Backend.exe"
& $godot --path mochi
```

`MOCHI_DATA_PATH` 只用于指向隔离的数据文件。成功时日志以 `MOCHI_SMOKE_OK` 结尾并
自动退出。

## 导出 Windows 程序

`mochi/Mochi.csproj` 正常引用 `Mochi.Backend`，并通过 `CopyBackendToOutput` 把
Backend 的完整输出（exe、dll、deps/runtimeconfig、配置和运行时依赖）复制到
`$(OutDir)`。`dotnet publish` 和 Godot 导出会把它们自动放进
`data_Mochi_windows_x86_64`，与前端程序集同级；不需要手工搬运 Backend 文件。
运行时依次从 Godot exe 所在目录、`AppContext.BaseDirectory` 及相邻的 `data_*`
目录查找 `Mochi.Backend.exe`，也可用 `MOCHI_BACKEND_EXE` 显式覆盖。

`mochi/export_presets.cfg` 提供 `Windows Desktop` 预设。先创建目标目录，再导出：

```powershell
New-Item -ItemType Directory -Force dist\Mochi-Windows-x64 | Out-Null
& $godot --path mochi --export-release "Windows Desktop" "dist\Mochi-Windows-x64\Mochi.Frontend.exe"
```

这台机器上的 Godot 4.8 在 `--headless` 下打开 C# 编辑器会崩溃，所以导出时不要加
`--headless`。导出目录需要预先存在，否则 Godot 会直接报“导出路径不存在”。
交付时把整个 `Mochi-Windows-x64` 目录打包，`Mochi.Frontend.exe` 和
`data_Mochi_windows_x86_64` 必须放在一起。

## 当前边界

- 对话依赖 DeepSeek 与 Mochi Backend；未配置 Key 时会明确失败。
- Agent 工具目前只有文档目录下的只读工具；写文件、Shell、网页等工具尚未接入审批 UI。
- 不包含记录整合/总结或产物编辑、导出功能。
- 所有界面都来自 `.tscn` 场景和 `workbench.tres`，运行时代码不拼布局；只有系统文件
  选择对话框由代码打开。
