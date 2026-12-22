# 桌面工作台

`mochi/` 是 Mochi 的 Godot 4.8（.NET）桌面客户端。当前阶段先把主工作台、
本地持久化、记录与对话管理做完整；跨记录整合产物的编辑、导出界面暂不在这一阶段，
相关核心能力已放在 `Mochi.Frontend.Core` 中，供后续接入。

## 运行

需要 Windows 11 x64、.NET SDK 11 和 Godot 4.8 .NET 版：

```powershell
dotnet build mochi/Mochi.csproj

$godot = "$env:LOCALAPPDATA\godot-hub\installs\4.8-stable-mono\Godot_v4.8-stable_mono_win64_console.exe"
& $godot --path mochi
```

Godot 的安装路径可以换成任意 4.8 .NET 版本的路径。**同一时间只允许一个前端
实例**：进程启动时先获取 `Local\Mochi.Frontend.SingleInstance` 命名互斥量，拿不到就
尝试把已有窗口调到前台，然后立即退出。这个限制由程序自己保证，不依赖用户手动关闭。
测试或脚本启动时同样受此限制。

## 界面与交互

界面由场景资源搭出，C# 只负责绑定数据、响应事件和调用业务逻辑：

- `mochi/scene/main.tscn`：主壳层，包含侧边栏、顶栏、内容区、输入框、Toast 和弹窗层。
- `mochi/scene/views/`：工作台、记录库、对话三个页面。
- `mochi/scene/dialogs/`：确认、文本输入、记录编辑、分类管理四个弹窗。
- `mochi/scene/components/`：记录卡片、会话行、消息气泡、分类项、空状态等列表模板，
  由代码从模板实例化后绑定真实数据。
- `mochi/theme/workbench.tres`：统一的字体、颜色、圆角、按钮与面板样式变体。

主窗口分为三块：左侧是导航、会话搜索与会话列表；中间是当前页面的内容；底部是
“雷霆输入框”——在工作台和记录库里它负责收下速记并自动保存，在对话里它负责发消息。

### 自适应与主题

项目关闭了 canvas 拉伸（`window/stretch/mode="disabled"`），不会把一套固定画布整体
放大或缩小。侧边栏、顶栏、内容区、输入框都放在 `HBoxContainer`、`VBoxContainer`、
`MarginContainer`、`ScrollContainer` 和锚点中，文字换行和列表滚动随窗口尺寸变化。
默认窗口为 1440×900，最小窗口为 1120×720；窗口调大时内容区伸展，调小时列表继续
在内部滚动。不同尺寸下布局不靠缩放，而是重新排布。

主题 `workbench.tres` 采用接近 Godot Editor 的深色蓝灰界面：深色面板、细边框、
较小的圆角，以及编辑器同类的蓝色强调色；普通按钮、主按钮、卡片、弹窗、输入框、
用户/助手气泡都通过主题变体声明样式，场景里不写内联样式拼装。

### 输入框

- 支持多行输入。默认 `Enter` 发送/记下，`Ctrl+Enter` 换行；点击左下角“发送方式”
  可切换成 `Ctrl+Enter` 发送、`Enter` 换行，随后立即生效并保存设置。
- 记录模式可通过“归入”下拉框选择分类。速记保存后会立刻出现在工作台和记录库中。
- 对话模式发送后，右侧出现“停止”；点击只会中止当前回复并留下一条停止说明，
  会话和此前的消息都保留。下一次仍可继续发送。

### 记录库

- 支持按内容、分类或来源的关键词搜索，以及按分类筛选。
- 每条记录可以编辑内容与分类，也可以删除；删除前会二次确认。
- “管理分类”可以新增、重命名和删除分类。重命名会同步修改已有记录；删除分类会把
  记录移入固定的“未分类”，不会删掉记录。
- 支持导入文本文件（`.txt`、`.md`、`.json`、`.csv`，上限 2 MB）为一条记录。

### 对话与会话

- 左侧“新对话”会创建或复用一个空会话，会话列表支持按标题和消息内容搜索。
- 对话会保存在历史中，可以继续、置顶、重命名和删除；删除前会二次确认。
- 标题可在顶栏重命名。当前回复由本地规则基于已有记录生成，不调用模型接口；
  接入 DeepSeek 后可以直接把回复来源从“本地整理”切到模型。
- 对话正文在场景中由 `MessageBubble` 模板展示，使用应用内的小型 Markdown 渲染器
  处理标题、列表、粗体和引用。

## 本地数据

前端不直接读写 Backend 的 Session 数据，也不绕过 Backend 的会话锁。工作台自己的数据
单独放在 `user://workbench.json`，即：

```text
%APPDATA%\Godot\app_userdata\Mochi\workbench.json
```

`WorkbenchStore` 负责加载与写入：每次修改都会写同目录临时文件再原子替换目标文件，
避免中途退出留下半份 JSON。文件里保存：

- `records`：速记、导入文本及其分类、来源、创建/更新时间；
- `conversations`：会话标题、置顶状态、消息与更新时间；
- `artifacts`：结构化产物的预留数据（当前基础界面还不展示）；
- `categories`：分类列表，`未分类` 为固定兜底分类；
- `settings`：发送快捷键等设置。

首次运行且文件不存在时会放入一组示范记录和一个示范会话，方便直接查看各页面；
之后即使清空内容也不会再次自动填充。

## 测试

核心逻辑测试不依赖 Godot 引擎：

```powershell
dotnet test Mochi.Frontend.Tests/Mochi.Frontend.Tests.csproj
```

Debug 构建内置一个 UI 冒烟入口。它会驱动真实的场景按钮，检查新增/编辑记录、搜索、
分类新增/重命名/删除、发消息、打断回复、重命名/置顶/删除会话、快捷键切换和持久化，
并把各阶段截图写到 `MOCHI_SMOKE_DIR`：

```powershell
$env:MOCHI_SMOKE_TEST = "1"
$env:MOCHI_DATA_PATH = "$env:TEMP\mochi-smoke\workbench.json"
$env:MOCHI_SMOKE_DIR = "$env:TEMP\mochi-smoke"
$env:MOCHI_SMOKE_SIZE = "1120x720"   # 可省略；默认 1440x900，建议再跑 1760x1000
& $godot --path mochi
```

`MOCHI_DATA_PATH` 只用于指向隔离的数据文件，不影响正常运行时的默认路径。成功时日志
以 `MOCHI_SMOKE_OK` 结尾，并自动退出。已在 1120×720、1440×900、1760×1000
三种窗口尺寸下通过同一套冒烟流程。

## 当前边界

- 这一阶段不包含跨记录整合/深度总结的产物编辑、预览和出口界面；`records` 与
  `conversations` 的持久化和全部基础管理流程已经可用。
- 尚未接入 DeepSeek 模型请求；工作台里的对话是由本地规则基于已有记录生成的回复。
- 所有界面均来自 `.tscn` 场景和 `workbench.tres`，不在运行时代码中拼布局。
