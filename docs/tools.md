# 工具扩展

工具契约位于 `Mochi.Backend/Abstractions`，命名空间为 `Mochi.Backend.Abstractions`。
内置工具实现集中在 `Mochi.Backend/Services/Tools/Builtins`，联网工具实现位于
`Builtins/Web`；注册表、执行器、工具目录和启用状态等工具管理代码位于
`Mochi.Backend/Services/Tools`。内置工具实例、`ToolRegistry` 和 `ToolExecutor`
都是 Session 作用域的；外部工具实例由单例 `ToolCatalog` 缓存。
`ChatFrameService` 会把工具定义随聊天补全请求发送给模型。`TemporaryChat`
不发送工具定义。内置工具来自 Backend 程序集，外部工具来自配置快照。

## 定义工具

实现 `ITool` 即可定义工具：

- `Definition` 提供工具名称、说明和参数 JSON Schema。名称不能为空，且在同一个
  Backend 中必须唯一；重复或为空会在使用工具注册表时失败。
- `Definition` 还包含 `Read`、`Write`、`Danger`、`Shell` 四个布尔属性，默认均为
  `false`，用于描述工具的能力和风险；它们不会自动限制工具权限。内置 `read`、
  `listdir`、`grep` 的 `Read` 为 `true`，`edit` 的 `Read` 和 `Write` 都为 `true`，
  `write` 的 `Write` 为 `true`；对应的 `*_danger` 文件工具还将 `Danger` 设为
  `true`，其余能力标记与普通版本相同。
- `ExecuteAsync` 接收参数 `JsonElement`、`ToolContext` 和取消令牌，返回的字符串
  会成为对应 `ToolcallResult` 的 `Content`。
- `ToolContext` 包含当前 Session 的 `SessionId`、`Workspace` 和配置项中的
  `State`，以及 `IFileSystem FileSystem` 和
  `ICustomEventEmitter CustomEventEmitter`；`ToolCallId` 是当前工具调用的存储 ID，
  由 `ToolExecutor` 从 `Toolcall` 消息填入。`Workspace` 来自 Session 元数据，可能
  为空；内置工具的 `State` 为空字符串。
- 工具可以调用 `context.CustomEventEmitter.Emit(customType, customId,
  customPayload)` 发布自定义全局事件。事件到达时 `Kind` 为 `Custom`，`SessionId`
  为工具所在 Session，三个字符串分别位于 `CustomType`、`CustomId` 和
  `CustomPayload`，并遵守全局事件队列和输出模式。

通常继承 `ToolBase<TArguments>` 更直接。它使用 `System.Text.Json` 的 Web 命名规则
把参数对象反序列化为 `TArguments`，构造参数缺失或类型不匹配时抛出 `JsonException`，
再由上层把异常转成失败的 `ToolcallResult`。参数本身必须是 JSON 对象。该基类不会
按 `Definition` 中的 JSON Schema 做完整校验，工具定义需要与参数类型保持一致。

```csharp
public sealed class EchoTool : ToolBase<EchoTool.Arguments>
{
    public sealed record Arguments(string Text);

    public override ToolDefinition Definition { get; } = new(
        "echo",
        "Returns the provided text unchanged.",
        JsonNode.Parse(
            """
            {
              "type": "object",
              "properties": { "text": { "type": "string" } },
              "required": ["text"],
              "additionalProperties": false
            }
            """)!.AsObject());

    public override Task<string> ExecuteAsync(Arguments arguments,
        ToolContext context, CancellationToken cancellationToken)
    {
        return Task.FromResult(arguments.Text);
    }
}
```

## 配置快照中的工具集

外部工具集是 `BackendConfig.Tools` 的子项，对应快照中的 `app.tools`：

```json
{
  "app": {
    "tools": [
      {
        "assembly": "D:\\tools\\MyTools.dll",
        "sha": "64-character SHA-256 hex string",
        "state": "any custom string"
      }
    ]
  }
}
```

- `assembly` 是程序集的绝对路径。
- `sha` 是文件字节的 SHA-256 十六进制字符串，比较时不区分大小写。
- 每个配置项加载该程序集中的全部非抽象 `ITool` 类型，这些工具共用这个配置项的
  `state`。程序集中没有 `ITool` 类型时，首次加载会失败。
- `state` 是任意字符串，通过 `ToolContext.State` 原样传给工具，不解释含义。
- 工具类型必须实现公开的 `ITool`，并具有公共无参数构造函数。

`IFileSystem` 定义在 `Mochi.Backend.Abstractions`，由 `ToolExecutor` 放进
`ToolContext` 后传给工具。默认实例是 `PhysicalFileSystem`，通过 DI 注册。文件工具
不直接调用 `System.IO.File` 或 `Directory`，而是使用 `context.FileSystem` 的
`FileExists`、`DirectoryExists`、`OpenRead`、`ListDirectory`、递归枚举文件的
`EnumerateFiles`，以及解析最终物理路径的 `ResolvePath`。写入使用 `OpenWrite`。

工具还可以用 `IsPathAllowed(path, FileSystemAccess.Read/Write)` 判断读写规则是否
允许该路径。它只管访问规则，不检查路径是否存在；路径无法解析时按解析错误抛出。
或者用 Try 风格的 `TryResolvePath(path, access, out fullPath)` 同时检查权限并取得
解析后的完整目标路径：在允许时返回 `true`；权限拒绝或路径无效时返回 `false`，并把
`fullPath` 设为空字符串。非 Try 风格的 `ResolvePath(path, access)` 在传入 `access`
时检查权限，允许时直接返回解析后的完整目标路径，权限拒绝时抛出
`UnauthorizedAccessException`；省略 `access` 时只解析最终物理路径，不检查访问规则。
`AccessControlledFileSystem` 的读写和访问检查都依据同一套最终目标路径与 glob 规则；
`FileSystemAccess` 只接受 `Read` 和 `Write`。

Backend 启动时只读取并复制这份配置，不加载程序集。第一次需要工具定义或执行工具时，
`ToolCatalog` 才按配置检查文件 SHA-256、加载程序集、找到全部工具类型并创建工具实例。
配置和工具集成员只读；修改快照后需要重启 Backend。当前没有在运行时注册或修改
工具集成员的命令。

## 文件系统访问控制

`BackendConfig.FileSystem` 对应快照中的 `app.filesystem`，包含 `read` 和 `write`
两组规则，每组都有 `whitelist` 和 `blacklist`：

```json
{
  "filesystem": {
    "read": {
      "whitelist": ["C:/work/src/**"],
      "blacklist": ["**/.env", "**/secrets/**"]
    },
    "write": {
      "whitelist": ["C:/work/out/**"],
      "blacklist": ["**/locked.txt"]
    }
  }
}
```

规则使用 `Microsoft.Extensions.FileSystemGlobbing` 的 glob，按解析后的实际路径
匹配，不区分大小写，模式中的分隔符使用 `/`。绝对模式从文件系统根锚定，例如
`C:/work/src/**`；相对模式在任意深度匹配，例如 `src/**` 等价于 `**/src/**`。
路径过滤不拼接或剥离 `Workspace`，也不把 `Workspace` 当作隐含的允许或拒绝条件。

白名单为空表示不限制；非空时只有匹配白名单的路径才允许读取或写入。黑名单优先于
白名单。两组规则同时约束文件和目录，因此白名单需要匹配目标目录本身才能列出目录
内容。`Workspace` 只用于把工具的相对 `path` 参数解析成实际路径。

`ToolExecutor` 用这份配置包装物理文件系统，再把 `AccessControlledFileSystem` 放进
`ToolContext.FileSystem` 传给工具。`read` 相关操作受 `read` 规则约束，
`IFileSystem.OpenWrite` 受 `write` 规则约束。`edit` 先读取原文件再写回，因此目标
文件必须同时被 `read` 和 `write` 规则允许；`write` 只写文件，只需要 `write` 规则
允许。

glob 规则按符号链接（包括目录 junction）解析后的最终目标路径判断。链接本身不参与
匹配，链接目标是否允许由目标路径决定。`listdir` 按链接目标过滤条目，`grep` 的
递归搜索不进入目录链接，并会过滤掉按最终目标路径无权读取的链接文件。

## 启用与禁用

所有工具默认禁用。`EnableTool` 和 `DisableTool` 接受一个或多个工具名，校验全部
名称后才改变当前 Backend 进程的启用状态。`ToolRegistry` 使用单例 `ToolActivation`
保存已启用的工具名；禁用工具不会进入聊天请求的工具定义，`RunToolcall` 调用它时
会得到失败的 `ToolcallResult`。

启用状态不会写回快照，也不会改变配置项的自定义 `state`；重启 Backend 后所有工具
重新变为禁用。`GetTools` 无参数，返回所有内置和配置工具的 `Name`、`Description`、
`IsEnabled` 和自定义 `State`，可用于查看当前启用状态。

## 内置工具与执行

`Program.cs` 调用 `AddTools`，它会发现 Backend 程序集中所有非抽象的 `ITool` 实现，
并把它们注册为 Session 作用域的 `ITool`。工具因此可以依赖其他 Session 作用域服务。
配置快照中的外部工具由单例 `ToolCatalog` 懒加载，再与内置工具合并到
`ToolRegistry`。

内置工具如下，全部默认禁用：

| 名称 | 参数 | 返回值 |
| --- | --- | --- |
| `echo` | `{"text": string}` | 原样返回 `text` |
| `edit` | `{"path": string, "oldText": string, "newText": string}` | 替换文件中恰好出现一次的精确文本，返回 `Edited '<path>'.` |
| `edit_danger` | 同 `edit` | 同 `edit`，但路径不限于 Session `Workspace` |
| `read` | `{"path": string}` | 文件的 UTF-8 文本 |
| `read_danger` | 同 `read` | 同 `read`，但路径不限于 Session `Workspace` |
| `listdir` | `{"path": string}` | 目录的直接子项，每行一个并按名称排序；目录名以 `/` 结尾 |
| `listdir_danger` | 同 `listdir` | 同 `listdir`，但路径不限于 Session `Workspace` |
| `grep` | `{"pattern": string, "path": string}` | 用 .NET 正则逐行匹配；每个匹配为 `<相对路径>:<行号>: <行文本>` |
| `grep_danger` | 同 `grep` | 同 `grep`，但路径不限于 Session `Workspace`；输出使用绝对路径 |
| `js` | `{"script": string}` | 在 Jint 沙箱中执行 JavaScript，返回 `console` 输出和最后一个表达式的结果 |
| `shell` | `{"command": string, "stdin"?: string}` | 用 PowerShell 7 在 Session `Workspace` 中执行命令；成功时返回标准输出，标准错误、标准输入和事件见下文 |
| `deepseek_read_url` | 无 | 不产生本地结果；由 DeepSeek 服务端阅读最后一条用户消息中的链接 |
| `deepseek_read_url_local` | `{"url": string}` | 调用 DeepSeek Fetch API，返回网页的 Markdown 正文 |
| `deepseek_web_search` | 无 | 不产生本地结果；由 DeepSeek 服务端执行联网搜索 |
| `deepseek_web_search_local` | `{"query": string}` | 调用 DeepSeek Search API，返回标题、链接、摘要和日期 |
| `webfetch` | `{"url": string}` | 在本地直接发起 HTTP GET，返回原始响应体 |
| `write` | `{"path": string, "content": string}` | 创建或覆盖文件并写入完整内容，返回 `Wrote '<path>'.` |
| `write_danger` | 同 `write` | 同 `write`，但路径不限于 Session `Workspace` |

`deepseek_web_search` 和 `deepseek_read_url` 是 DeepSeek 的服务端工具，不是本地
function。它们没有本地参数 schema，也不由 `ToolExecutor` 执行。启用后，
`ChatFrameService` 在聊天补全请求的 `tools` 中分别加入
`{"type":"deepseek_web_search"}` 和 `{"type":"deepseek_read_url"}`。是否搜索或
阅读链接由模型决定，搜索、深度思考搜索和网页抓取都在服务端完成。返回的
`server_tool_calls` 和 `annotations` 随助手消息保存到历史，并在后续请求原样回传。
这两个名称不能通过 `RunToolcall` 本地执行；插件式 function 工具与服务端工具不能
重名。

服务端工具与普通工具共用启用状态，可以使用 `EnableTool`、`DisableTool`、Agent
默认工具名单和 `IToolPolicy` 选择。它们没有 `allowed_domains` 等配置项，也不能
通过 `tool_choice` 强制调用。服务端工具使用 Backend 配置中的 API Key 和 Base URL，
模型需支持 DeepSeek 的服务端联网工具（`deepseek-flash` 支持）。

`deepseek_read_url_local`、`deepseek_web_search_local` 和 `webfetch` 是本地
function 工具，启用后随模型请求发送普通 `function` 定义，可以通过 `RunToolcall`
执行。前两个工具使用 Backend 配置中的 API Key 和 Base URL：

- `deepseek_read_url_local` 请求 `POST <base_url>/v1/tools/fetch`，请求体为
  `{"url":"..."}`，返回响应中的 `content`。
- `deepseek_web_search_local` 请求 `POST <base_url>/v1/tools/search`，请求体为
  `{"query":"..."}`。每个结果输出为一行
  `- [<标题或链接>](<链接>) — <summary 或 snippet> (<date>)`，摘要和日期缺失时
  省略对应部分；没有结果时返回 `No results found.`。
- `webfetch` 不经过 DeepSeek，也不发送 API Key。它按传入的绝对 HTTP/HTTPS URL
  直接发出 GET 请求并返回响应体，不限制目标地址，也不会把 HTML 转成 Markdown。

DeepSeek API 或 `webfetch` 的目标站点返回非成功状态码时，本地工具会抛出请求异常，
DeepSeek API 的异常还带有响应体；`ToolcallService` 会将其记录为失败的工具结果。
Search 和 Fetch API 按成功请求单独计费，不计入服务端联网工具的计费方式。

`read`、`edit`、`write`、`listdir`、`grep` 的路径相对于当前 Session 的
`Workspace`，不能是绝对路径或指向工作区外。`Workspace` 必须是已存在的绝对路径。
`listdir` 要求目标是目录。`grep` 的 `path` 可以是文件或目录；搜索目录时递归处理
所有文本文件并跳过含 NUL 的二进制文件，输出路径使用 `/` 分隔并相对于工作区。

`edit` 要求目标文件已存在。`oldText` 不能为空，必须与文件内容按 UTF-16 代码单元
精确匹配且只出现一次；找不到或出现多次时直接失败，不修改文件。`newText` 可以为
空字符串，表示删除匹配文本。替换后其余内容保持不变。文件内容按文本读取并写回为
不带 BOM 的 UTF-8。

`write` 用 `content` 覆盖整个文件，文件不存在时创建，父目录必须已存在。内容以
不带 BOM 的 UTF-8 写入，写入后不添加换行。

`read_danger`、`write_danger`、`edit_danger`、`listdir_danger` 和 `grep_danger`
分别提供与 `read`、`write`、`edit`、`listdir`、`grep` 相同的操作，但不再要求路径
位于 Session `Workspace` 内。它们的 `Definition.Danger` 为 `true`，其余
`Read`、`Write` 能力标记与对应普通工具相同。绝对路径直接使用；相对路径在
`Workspace` 为绝对路径时相对于 `Workspace`，否则相对于 Backend 进程的当前目录。
使用这些工具不要求 Session 设置了 `Workspace`，也不要求该目录存在。

危险文件工具不会绕过 `FileSystem` 的读写访问规则。通过 `ToolExecutor` 调用时，
`context.FileSystem` 仍是按 `filesystem` 配置包装的访问控制文件系统，白名单、
黑名单、符号链接解析和目录过滤规则保持不变。`grep_danger` 的每个匹配使用绝对
路径显示，其余输出格式与 `grep` 相同。`write_danger` 仍要求父目录已存在。

`shell` 只通过 PowerShell 7 的 `pwsh.exe` 执行，不会回退到 Windows PowerShell
或 `cmd.exe`；从 `PATH` 查找可执行文件，找不到时再检查默认安装目录
`%ProgramFiles%\PowerShell\7`。命令要求 Session `Workspace` 是已存在的绝对路径，
进程工作目录设为该路径。命令以 `-NoLogo -NoProfile -NonInteractive -Command`
运行。可选的 `stdin` 字符串会在进程启动后写入标准输入，随后标准输入被关闭；
省略时标准输入立即关闭，不能进行交互式输入。退出码为 0 时返回标准
输出，标准错误非空时在输出后追加 `[stderr]` 段；退出码非零时工具抛出异常，
异常信息包含退出码以及标准输出和标准错误，由 `ToolcallService` 记录为失败结果。
取消工具调用会终止整个 `pwsh` 进程树。

`shell` 通过 `CustomEventEmitter` 实时发布事件，所有事件的 `CustomId` 都是当前
工具调用的存储 `ToolCallId`（直接调用工具且该值为空时使用一次性的 GUID）：

- `shell_started`：进程已启动，`CustomPayload` 是
  `{"command":"...","pid":123}` JSON 文本。
- `shell_stdout`、`shell_stderr`：进程的标准输出和标准错误分块，
  `CustomPayload` 是该块的原文；块边界不是行边界，依次拼接得到完整输出。
- `shell_stopped`：进程结束或取消后发布，`CustomPayload` 是
  `{"exitCode": 0, "cancelled": false}` JSON 文本；`exitCode` 在进程未退出时为
  null。非零退出码和被取消的执行也会发布该事件。

`shell` 直接启动操作系统进程，不经过 `ToolContext.FileSystem`，因此不受
`filesystem` 的读写规则约束，可以访问操作系统账户允许的任意资源。它的
`Read`、`Write`、`Danger`、`Shell` 属性都为 `true`，前端应只在用户明确授权时
启用或自动允许该工具。

`js` 使用进程内的 Jint JavaScript 解释器执行脚本，每次调用都创建全新的
`Engine`，不保留上一次调用的全局状态。它没有向脚本暴露 .NET 对象，也没有
文件系统、网络、进程、模块加载或 `require` 等宿主 API；`eval` 和 `Function`
字符串编译被禁用。脚本可以调用 `console.log`、`console.info`、`console.warn`、
`console.error` 和 `console.debug`，这些调用都会被收集为输出行。返回值由
`console` 输出行（按换行拼接）和脚本最后一个表达式的 JS 字符串值组成；最后
表达式为 `undefined` 时省略该值。如需输出对象的结构，请在脚本中使用
`JSON.stringify`。

`js` 的调用固定受以下资源限制约束：每次最多运行 5 秒、执行 1,000,000 条语句，
内存分配上限为 32,000,000 字节，递归深度上限为 128，数组长度上限为 100,000，
正则匹配超时为 1 秒。超出限制、语法错误或运行时异常都会抛出，由
`ToolcallService` 记录为失败的工具结果；取消令牌会中止执行并继续传播取消。
该实现是同进程解释器沙箱，不构成操作系统级安全边界；强隔离要求的不可信脚本
仍应放在单独的受限进程中运行。`js` 的 `Read`、`Write`、`Danger`、`Shell`
属性均为 `false`。

`RunToolcall` 校验工具调用后把批次交给后台执行，并返回与工具调用 ID 一一对应的
请求 ID 数组；结果通过带有对应 `RequestId` 的 `MessageAppended` 事件追加。后台按
`ToolCallFuncName` 从 `ToolRegistry` 查找工具，将 `ToolCallFuncArgs` 解析为 JSON
对象，再交给 `ToolExecutor`。工具名不存在、调用类型不是 `function`，或参数解析
失败，都按工具执行失败处理。`ToolExecutor` 自身继续抛出这些异常；`ToolcallService`
把非取消异常转成内容以 `Tool execution failed: ` 开头的 `ToolcallResult`，每完成
一个调用就立即追加它并继续处理同批次的其他调用。`CancelToolcalls` 或 Backend 停止
会取消执行阶段的令牌；取消会继续向外传播。`CancelToolcalls` 会为仍未处理的调用
追加取消结果，Backend 停止时已完成调用的结果已保留，当前和之后的调用不追加结果。
后台批次自身在追加结果之外失败时发布 `ToolcallRunFailed` 事件，详见
[Backend 行为与使用](backend.md)。
