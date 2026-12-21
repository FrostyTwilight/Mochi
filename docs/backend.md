# Backend 行为与使用

本文记录 Backend 的命令、会话数据和协议行为。Client、Backend 和 Session 的对应关系，
以及 cold/hot Backend 的复用规则，见[项目架构文档](architecture.md)。

## Session 锁

Backend 每次打开或创建 Session 时，都会对
`<data>/sessions/<session-id>/.session.lock` 取得独占的操作系统文件锁。同一时刻
只有一个 Backend 进程能持有该锁；另一个 `OpenSession` 尝试会因文件锁错误失败，
发布 `SessionLoadFailed`，并让 Backend 保持空闲、可继续接受后续命令。切换
Session、关闭和进程崩溃都会释放该锁。锁文件会特意保留在磁盘上，所以它存在并不
表示该 Session 当前被锁定。

Session 数据目录只能通过 Backend 访问。直接读写 Session 文件会绕过锁。

## Session 元数据与查询

每个打开或创建的 Session 都有一个 `<data>/sessions/<session-id>/metadata.json`：

```json
{
  "SessionId": "32-character-guid",
  "Parent": "",
  "SummaryName": "Garden planning",
  "Workspace": "D:\\projects\\garden",
  "CreatedAt": 1766230000000,
  "IsInvalid": false
}
```

`Parent` 是当前 Session 的父 Session ID；没有父 Session 时为空字符串。它用于记录
sub agent Session 的归属，通过 `SetMetadata` 设置。`ForkSession` 与 sub agent 无关，
不设置也不继承 `Parent`。

`SummaryName` 初始为空。只要它为空，Backend 就会在聊天补全请求中启用 DeepSeek
的会话标题选项（`Title.Enabled`），并保存最后一个流式分块返回的标题
（`delta.title`；参见[会话标题指南](https://api-docs.deepseek.com/guides/conversation_title/)）。
一旦保存了非空标题，后续请求就不再要求生成标题。如果补全没有返回标题，
`SummaryName` 保持为空，下一次请求会再次要求生成。

`Workspace` 是分配给该 Session 的工作区。它初始为空，通过 `SetMetadata` 修改；
Backend 不会根据进程工作目录推断它。

`IsInvalid` 初始为 false。如果模型因输入超过上限而拒绝 `QueueRunFrame` 或 `UserAsk`
请求，Backend 仍会将该失败报告为 `ChatFrameFailed` 事件，并把 `IsInvalid` 设为
true。此标记为 true 时，`QueueRunFrame` 和 `UserAsk` 会在本地失败，不会调用模型。
`AddCompactText` 会追加一条 `Compact` 消息并清除 `IsInvalid`，使后续对话帧可以
继续。`SetMetadata` 不能修改 `IsInvalid`。

会话表存储在 `<data>/sessions.db`（SQLite，表名 `Sessions`），包含每个 Session 的
`SessionId`、`Parent`、`SummaryName`、`Workspace`、`CreatedAt` 和 `IsInvalid`。Session 创建、
打开或通过 Backend 修改元数据时会添加或更新条目。目录数据库不存在、schema 版本文件
不存在或版本变化时会重建目录：扫描 `<data>/sessions/` 下所有 Session 目录的
`metadata.json`，把有效的元数据写入目录后才写入当前 schema 版本。Session 目录名必须
是规范形式的小写 32 位十六进制 GUID；目录名不符合约定，或缺少 `metadata.json`、JSON
无法解析、`SessionId` 与目录名不一致、`Parent`、`SummaryName` 或 `Workspace` 为 null、
`CreatedAt` 不大于零的 Session 会被跳过，不影响其他 Session。

使用 `QuerySessions` 命令查询该表。平时它只读取数据库，不会扫描或核对磁盘上的
`metadata.json` 文件；只有上述重建时才读取全部 `metadata.json`。不带参数时按创建时间
从新到旧列出所有 Session。带名称参数时返回摘要包含该文本的 Session，匹配时忽略大小写。

```text
QuerySessions
<空行>
QuerySessions
garden
<空行>
```

使用 `GetMetadata` 读取当前打开的 Session 的元数据，使用 `SetMetadata` 写入从
`GetMetadata` 获得、修改了 `Parent`、`SummaryName` 或 `Workspace` 的元数据对象。
`SessionId` 和 `CreatedAt` 不可变，`IsInvalid` 由 Backend 控制、通过 `SetMetadata`
也不可变。两个命令都返回结果元数据。

使用带 Session ID 的 `GetSessionMetadata` 读取另一个 Session 的元数据，不会打开或
锁定它，也不会改变当前打开的 Session；没有打开 Session 时同样可用。

```text
GetMetadata
<空行>
SetMetadata
{"SessionId":"32-character-guid","Parent":"","SummaryName":"Garden planning","Workspace":"D:\\projects\\garden","CreatedAt":1766230000000,"IsInvalid":false}
<空行>
GetSessionMetadata
32-character-guid
<空行>
```

### Fork Session

`ForkSession` 从当前打开的 Session 创建一个新 Session，复制消息历史并返回新 Session
ID。没有参数时复制全部持久化消息；传入一个消息 ID 时，只复制 ID 小于等于该边界的
消息，边界消息本身也会复制。边界 ID 必须存在于来源 Session 中，否则命令失败，不创建
新 Session。

分叉不会切换或重新加载当前 Session，因此 hot Backend 也可以执行。复制包含最近一条
Compact 之前的消息，也包含 Compact 之后的消息，不会在 Compact 处截断；待刷新的分块
会先刷新并进入副本。边界只限制消息范围，不改变 Compact 在新 Session 生效的方式。
新 Session 拥有独立的消息数据库，消息 ID、时间、结束原因、broken 标记和工具调用
所有者标识都保持不变，后续修改不会影响来源 Session。

新 Session 复制来源的 `SummaryName` 和 `Workspace`，生成自己的 `SessionId` 和
`CreatedAt`，`IsInvalid` 初始为 false。`Parent` 保持为空：分叉不是 sub agent，
不会写入或复制父 Session 元数据。分叉创建的是 Session 本身，不会改变 Backend 当前
绑定，也不会发布 `SessionLoaded` 或逐条 `MessageAppended` 事件。需要继续对话时，
由另一个 Backend 通过 `OpenSession` 打开新 Session。

```text
ForkSession
<空行>
ForkSession
123
<空行>
```

## 临时对话与工具调用

`TemporaryChat` 将一个非流式聊天补全请求交给后台执行，并立即返回一个 N 格式 GUID
形式的请求 ID，不等待模型完成。多个请求可以并行执行。每个请求使用 Backend 当前的
模型和端点快照，只发送提供的提示词：不添加消息，不更新 Session 元数据，也不请求
会话标题。它可以在 Session 打开时或 Backend 空闲时运行。

```text
TemporaryChat
Summarize this idea in one sentence.
<空行>
```

请求完成后，Backend 发布 `TemporaryChatFinished` 事件，`RequestId` 与命令返回的
请求 ID 相同，助手文本位于事件的 `Result` 字段。请求失败则发布
`TemporaryChatFailed` 事件，同样带有对应的 `RequestId`，`Error` 描述失败原因。
两个事件都不绑定 Session，`SessionId` 为空。

`QueueRunFrame` 的可选参数和 `TemporaryChat` 的第二个参数用于设置 thinking 强度，
可取 `low`（省略时默认）、`high`、`max` 或 `none`，并作为 `reasoning_effort` 发送
给模型。例如 `QueueRunFrame high`、`TemporaryChat 提示词 high`。

模型返回的工具调用会保存为 `Toolcall` 消息，不会自动执行。前端查看工具调用（使用
消息或全局事件中的 `ToolCallId`），然后选择以下命令之一：

```text
RunToolcall
call_123
call_124
<空行>
DenyToolcall
call_456
call_457
<空行>
CancelToolcalls
<空行>
AddToolcallResultMessage
call_789
external result text
<空行>
```

`RunToolcall` 和 `DenyToolcall` 接受一个或多个工具调用 ID，并按参数顺序返回追加的
`ToolcallResult` 消息。`RunToolcall` 按 `ToolCallFuncName` 查找内置或配置的工具，
将 `ToolCallFuncArgs` 解析为 JSON 对象后执行；`DenyToolcall` 追加拒绝结果。
`RunToolcall` 和 `DenyToolcall` 只接受与 `CancelToolcalls` 相同的活动历史中尚未
处理的工具调用：必须在最近一条非 broken `Compact` 之后、自身非 broken 且没有非
broken `ToolcallResult`。所有 ID 都会在追加任何结果之前完成校验：工具调用不存在、
重复或不符合上述条件都会使整个命令失败，不追加任何结果。校验通过后按下发顺序逐个
执行，每个调用完成后立即追加它的 `ToolcallResult`，再执行下一个调用。单个工具执行
失败仍会追加一条 `ToolcallResult`，其 `Content` 为 `Tool execution failed: <原因>`；
同批次的其他调用继续执行，命令成功返回本批次的全部结果。已经发生的工具副作用不会
被回滚；执行阶段被取消时，已完成调用的结果已经保留，当前调用及之后的调用不追加
结果。

无参数的 `CancelToolcalls` 放弃当前有效历史中所有尚未处理的工具调用：只处理最近
一条非 broken 的 `Compact` 消息之后、自身非 broken 且还没有非 broken
`ToolcallResult` 的 `Toolcall`。它按消息顺序为每个调用追加一条 `ToolcallResult`，
`Content` 为 `Tool call was cancelled by the frontend.`，并返回这些结果；没有待处理
调用时返回空数组。该命令不会执行工具，也不会修改 compact 之前或 broken 的工具调用。

`AddToolcallResultMessage` 接受工具调用 ID 和结果内容，为当前有效历史中尚未处理的
工具调用追加一条 `ToolcallResult` 消息并返回消息 ID。它只追加结果，不执行工具；
工具调用 ID 必须符合与 `RunToolcall` 相同的活动历史条件，否则命令失败，不追加消息。

无参数的 `GetPendingToolcalls` 返回当前有效历史中所有尚未处理的工具调用，筛选规则与
`CancelToolcalls` 相同，按消息顺序排列；没有待处理调用时返回空数组。

所有工具默认禁用。使用 `EnableTool` 或 `DisableTool` 启用或禁用一个或多个工具：

```text
EnableTool
echo
fixture_state_echo
<空行>
DisableTool
echo
<空行>
```

两个命令都会先校验全部工具名，存在重复或未知名称时整个命令失败，不改变任何启用
状态；成功后返回传入的工具名。只有已启用工具的 `function` 定义会随聊天补全请求
发送给模型，禁用的工具也不能通过 `RunToolcall` 执行。启用状态只保存在当前 Backend
进程内，不修改快照或工具的自定义 `state`，重启后全部工具恢复为禁用。

无参数的 `GetTools` 返回当前所有内置和配置的工具，包括禁用工具。每一项包含
`Name`、`Description`、`IsEnabled`、配置项的自定义 `State`，以及 `Read`、`Write`、
`Danger`、`Shell` 四个工具属性；内置工具的 `State` 为空字符串。

Backend 目前内置 `echo`、`edit`、`write`、`read`、`listdir`、`grep` 工具，均默认
禁用。`echo` 的参数为 `{"text":"..."}` 并原样返回 `text`；文件工具只接受 Session
`Workspace` 内的相对路径，参数和输出格式见[工具扩展](tools.md)。

在调用模型之前，`QueueRunFrame` 要求活动聊天历史中的每个 `Toolcall` 都有且只有一个
`ToolcallResult` 与之匹配，每个结果也都必须匹配之前的调用。缺少结果、结果没有
匹配调用、结果重复，或存储的 `Toolcall` ID 为空，都会让历史同步返回不可用的历史。
此时 `QueueRunFrame` 抛出 `InvalidOperationException`，不发送请求。

同步仍会提交已经读取的消息并推进游标。未匹配的调用会保留在历史状态中，因此之后
没有新消息的同步仍保持不完整；补齐缺失结果后，下一次同步只消费这些结果并完成配对。
未匹配或重复的结果会一直视为无效，直到 compact 消息重置活动历史。最新 compact
消息之前的消息不参与配对检查。

存储的 `ToolCallId` 是形如 `guid:providerToolCallId` 的所有者标识。每条存储的
`Toolcall` 消息都会生成一个新的 N 格式 GUID。事件和命令使用这个存储标识；Backend
构建请求历史时会去掉 GUID 前缀，为助手的工具调用和工具结果恢复
`providerToolCallId`。

## Compact 消息

`AddCompactText` 追加一条 `Content` 为压缩后对话历史的 `Compact` 消息。原始消息
仍保留在 Session 中，只有为模型构建的聊天消息受影响。Compact 消息作为 system
消息发送，并清除它之前构建的所有聊天消息。

Session 作用域中的首次聊天构建从最新的 Compact 消息开始，而不是加载全部历史。
之后的构建只处理新消息；如果遇到新的 Compact 消息，会丢弃此前构建的聊天消息。
没有 Compact 消息时，首次构建从第一条消息开始。

## 流式消息分块

流式分块在打开的 Session 期间由内存跟踪，不存储在 `messages.db` 中。每个分块会
获得一个会话作用域内递增的 `Id`，并发送 `MessageChunkAppended` 事件。刷新时，
每个父消息的待处理内容、推理内容和工具调用参数会追加到对应消息行，并发送
`MessageChunkFlushed` 事件。追加另一条消息、超过 `auto_flush_chunk_time` 间隔、
调用 `FlushMessageChunk`、构建聊天历史或结束对话帧时，都会刷新待处理分块。未刷新
的分块不会在 Backend 进程退出后保留。

## 助手结束原因

助手消息通过 `FinishReason` 记录对话帧结束的原因。正常完成的流会原样保存模型
提供方的 `finish_reason` 值，例如 `stop`、`length`、`tool_calls` 或
`content_filter`。`StopFrame` 停止对话帧时 Backend 使用 `cancelled`，对话帧失败时
使用 `failed`，流结束时没有提供方结束原因则使用 `incomplete`。其他消息类型以及
保存时没有该字段的消息，`FinishReason` 为 null。失败的对话帧仍会发布
`ChatFrameFailed`，并带上完整错误详情。

对话帧创建的助手消息，以及该帧生成的工具调用、服务器工具调用和标注消息，在帧
进行期间 `IsBroken` 为 true。帧结束时如果没有失败，这些消息的 `IsBroken` 会清除为
false；帧失败则保留为 true。历史同步会跳过 `IsBroken` 为 true 的消息，因此失败帧
留下的消息不会进入后续模型请求。历史同步不会在对话帧接收流期间进行：`QueueRunFrame`
会先等待上一帧停止，再构建历史并启动新的接收任务。

## 全局事件

Backend 有一条由所有 Session 共享的事件流。Backend 会将每个事件作为单独的 JSON
消息推送到输出通道。`BackendController.GlobalEvents` 以 `ChannelReader<GlobalEvent>`
的形式暴露推送的事件；请在 `StartAsync` 返回后读取它。已经为已关闭 Session 发出
的事件仍会保留该 Session 的 ID。

每个事件都有数值型 `Kind`、`SessionId`、`CreatedAt`，以及与事件类型相关的载荷字段。
错误事件携带 `Error` 对象，其结构与命令错误相同。事件类型如下：

- `SessionLoaded`：Session 已打开，可接受会话命令。
- `SessionLoadFailed`：打开有效的 Session ID 失败；`Error` 描述失败原因。如果打开
  失败同时解除了此前加载的 Session，Backend 仍保持可用且空闲。
- `MessageAppended`：已追加 `Message`。
- `MessageChunkAppended`：已追加 `Chunk`。
- `MessageChunkFlushed`：`Message` 已接收其待处理分块。
- `ChatFrameFinished`：后台流式对话帧正常完成或被正常停止，发生在待处理分块刷新
  之后。
- `ChatFrameFailed`：后台流式对话帧在非正常停止的情况下失败；`Error` 描述失败
  原因。该事件替代该帧的 `ChatFrameFinished`，之后仍可启动新的对话帧。
- `TemporaryChatFinished`：后台的临时对话请求已完成；`RequestId` 对应命令返回的
  请求 ID，`Result` 是助手文本，`SessionId` 为空。
- `TemporaryChatFailed`：后台的临时对话请求失败；`RequestId` 对应命令返回的请求
  ID，`Error` 描述失败原因，`SessionId` 为空。
- `Custom`：工具通过 `ToolContext.CustomEventEmitter` 发布的自定义事件；
  `CustomType`、`CustomId` 和 `CustomPayload` 为工具提供的字符串。`SessionId`
  为发布工具的 Session，`CustomType` 和 `CustomId` 可用于前端路由。

## Backend 协议与控制器

Backend 命令协议为：一行命令，每个参数一行，然后一个空行。每条 JSON 消息都有
`type` 字段：命令响应为 `result`，推送事件为 `event`。结果消息有常见的 `ok`、
`result`、`error` 字段。事件消息有包含 `GlobalEvent` 的 `event` 字段。每条消息
之后跟一个空行。这种分帧可通过 stdin/stdout、匿名管道或命名管道传输。
`Mochi.Protocol.Backend.BackendProtocol` 实现协议两端，包括对包含换行或会被当作
协议行读取的参数进行 Base64 编码。

执行器会在调用命令前，按照命令声明的参数类型统一解析位置参数，支持字符串、整数、
布尔值、不区分大小写的枚举、JSON 对象以及末尾的剩余参数数组。缺少参数、参数过多
或值无效时返回命令错误；命令实现只接收解析后的结构化参数。

`Mochi.Client.BackendController` 拥有一个 Backend 进程并暴露类型化命令执行：

```csharp
using Mochi.Client;
using Mochi.Protocol.Sessions;

var options = new BackendControllerOptions
{
    BackendExecutablePath = "path/to/Mochi.Backend.exe",
    WorkingDirectory = "path/to/backend-work-directory",
    SnapshotPath = "path/to/backend-config.json"
};

await using (var controller = new BackendController(options))
{
    var status = await controller.StartAsync();
    var sessions = await controller.SendAsync<SessionMetadata[]>("QuerySessions");
}
```

`BackendExecutablePath` 指向 Backend apphost `Mochi.Backend.exe`，不是
`Mochi.Backend.dll`。默认情况下，控制器创建两个匿名管道，并通过
`MOCHI_BACKEND_INPUT_HANDLE` 和 `MOCHI_BACKEND_OUTPUT_HANDLE` 将管道客户端句柄和
端点传给 Backend。设置 `PipeName` 可以改用一条双工命名管道：控制器创建管道服务端，
并以 `MOCHI_BACKEND_PIPE` 启动 Backend；Backend 连接该管道传输所有协议流量。CLI
通过 `--pipe <name>` 暴露这一选项。双方的 `BackendChannelService` 各自负责通道
建立和协议 I/O，控制器只负责进程生命周期和快照处理。未设置任一通道环境变量而直接
启动的 Backend 仍使用 stdin/stdout。

`StartAsync` 在快照文件不存在时写入默认配置快照，启动 Backend，并返回其状态。
`SendAsync<T>` 等待并反序列化命令响应，同时将推送的事件交付给 `GlobalEvents`。
`StopAsync` 和 `DisposeAsync` 释放进程。命令会被串行化，同一时刻只有一个命令在途。

`StartAsync` 或 `SendAsync<T>` 的取消令牌被触发时（包括等待命令串行门或命令执行
期间），控制器会停止 Backend 进程后再重新抛出取消异常。控制器不能继续使用，之后
需要创建新的 `BackendController`。`StopAsync` 的取消令牌只影响等待退出的方式；
即使取消，Backend 仍会被停止。

一个 `BackendController` 代表一次 Backend 运行，不能复用：`StartAsync` 只能成功
一次；在退出、`StopAsync` 或 `DisposeAsync` 之后再次调用会抛出异常。退出或停止后
如需重启，释放旧控制器，并用相同选项创建新的 `BackendController`。CLI 会自动完成
这种替换。

如果命令抛出异常，Backend 会写入错误结果，并继续处理后续命令。响应包含
`type: "result"`、`ok: 0`，以及带异常类型、消息和堆栈跟踪的 `error` 对象。
其中 `error.Message` 是 `exception.ToString()`，包含异常类型、消息、内部异常和
堆栈跟踪；`error.Type` 和 `error.StackTrace` 仍单独提供。`BackendProtocol.ReadResultAsync`
会抛出携带该 `BackendError` 的 `BackendCommandException`；控制器和 CLI 会呈现
它的消息，CLI 还会在消息未包含堆栈时单独输出可用堆栈。

## 手动 CLI

`Mochi.Cli` 是构建在控制器之上的手动测试客户端。在仓库根目录下，以 Backend 工作
目录交互式运行：

```powershell
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend
```

每行输入一条 Backend 命令。参数使用 shell 风格引号，因此 JSON 参数可以用单引号
传入，文本参数可以在双引号内包含空格：

```text
> QuerySessions garden notes
> AddUserText "hello world"
> SetMetadata '{"SessionId":"...","Parent":"","SummaryName":"...","Workspace":"...","CreatedAt":1}'
```

命令结果会以缩进的 JSON 输出，Backend 推送的事件会自动以缩进的 `type: event`
消息输出。如果带有剩余参数，CLI 只运行一条命令然后退出；不带参数时，它会持续读取
stdin，直到 EOF 或 `:quit`。已由调用 shell 拆分的参数会原样传递；若要让 CLI 的
shell 解析器处理，请传入一个带引号的整段命令行字符串。未闭合的引号和末尾反斜杠会
像 bash 一样从下一行输入继续。使用 Backend 命令 `GetCommands` 列出所有已注册的
命令。

交互模式下，如果 Backend 退出，CLI 会自动重启它。如果 10 秒内 Backend 连续退出
3 次且期间没有用户命令，自动重启会暂停并打印提示；发送命令或输入 `:restart` 可
恢复重启。

每次替换 Backend 时（包括手动 `:restart` 和自动重启），CLI 会先向 stderr 输出
`Restarting backend...`。

Backend 返回命令错误时，CLI 只打印错误，不会因此重启 Backend。

```powershell
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend GetBackendStatus
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend "QuerySessions 'garden notes'"
```

选项包括 `--backend <apphost>`、`--workdir <dir>`、`--snapshot <file>` 和
`--pipe <name>`；使用 `--` 结束 CLI 选项。默认 Backend apphost 位于 CLI 构建输出旁
的 `Mochi.Backend/bin/<configuration>/<tfm>/Mochi.Backend.exe`，默认工作目录为当前
目录，默认快照为 `<workdir>/mochi.backend.conf.json`。内置命令为 `:restart`、
`:help` 和 `:quit`。

命令行拆分器支持单引号、双引号（含 `$`、反引号、`"`、`\` 和换行前的反斜杠转义
规则）、引号外的反斜杠转义、相邻引号片段、空引号参数，以及位于单词开头的 `#`
注释。它不展开变量、通配符或命令替换，也不实现管道或 `;` 等 shell 运算符。

## Backend 配置快照

Backend 和控制器共享 `BackendConfig` 模型。Backend 只读取一次配置，来源是
`MOCHI_BACKEND_CONFIG` 环境变量指定的 JSON 文件；未设置该变量时，读取工作目录中的
`mochi.backend.conf.json`。模型 API 密钥在 Backend 启动时从
`MOCHI_BACKEND_API_KEY` 环境变量读取：

```powershell
$env:MOCHI_BACKEND_API_KEY = "sk-..."
```

该密钥不属于配置快照。从同一 shell 启动的控制器或 CLI 会自动将变量传递给
Backend。JSON 文件结构如下：

```json
{
  "app": {
    "data": "./data",
    "base_url": "https://api.deepseek.com",
    "model": "deepseek-flash",
    "auto_flush_chunk_time": 1,
    "tools": [
      {
        "assembly": "D:\\tools\\MyTools.dll",
        "sha": "64-character SHA-256 hex string",
        "state": "any custom string"
      }
    ],
    "filesystem": {
      "read": {
        "whitelist": ["C:/work/src/**"],
        "blacklist": ["**/.env"]
      },
      "write": {
        "whitelist": ["C:/work/out/**"],
        "blacklist": ["**/locked.txt"]
      }
    }
  }
}
```

此快照是执行配置（`data`、`base_url`、`model`、`auto_flush_chunk_time` 和
`tools`、`filesystem`），不是保存的 Backend Session。`tools` 的默认值为空数组；
每一项包含程序集绝对路径、SHA-256，以及传给该程序集全部工具的 `state` 字符串，
含义见[工具扩展](tools.md)。每个配置项会加载对应程序集中的全部非抽象 `ITool` 类型。
`filesystem` 的 `read` 和 `write` 各包含匹配实际路径的 `whitelist` 和 `blacklist`
glob；白名单为空表示不限制，黑名单优先，文件与目录使用同一套规则。路径按符号链接
解析后的最终目标判断，`Workspace` 不参与路径过滤。

快照只在启动时读取，运行时的工具集也只使用启动时的那份配置，因此修改文件或期望的
配置都需要重启 Backend。工具程序集不会在启动时加载，而是在第一次需要工具定义或
执行工具时再校验并加载。`BackendSnapshotService.WriteAsync(config)` 写入快照；如需
用新快照启动 Backend，请释放当前控制器并创建新控制器。

## Backend 状态

使用 `GetBackendStatus` 查询 Backend 是否空闲、是否曾执行对话类命令（`IsHot`），
以及当前加载了哪个 Session。`IsIdle` 为 true 时，`SessionId` 为空。`IsHot` 在
Backend 收到对话类命令时立即变为 true，之后不会重置；hot Backend 的 `OpenSession`
和 `CreateSession` 会失败并保持当前 Session 不变。对话类命令的分类见
[架构说明](architecture.md)。

```text
GetBackendStatus
<空行>
```

```json
{
  "type": "result",
  "ok": 1,
  "result": {
    "IsIdle": false,
    "IsHot": false,
    "SessionId": "32-character-guid"
  }
}
```

使用不带参数的 `GetCommands` 获取所有可用的 Backend 命令名。
