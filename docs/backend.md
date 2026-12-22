# Backend 行为与使用

本文记录 Backend 的命令、会话数据和协议行为。Client、Backend 和 Session 的对应关系，
以及 cold/hot Backend 的复用规则，见[项目架构文档](architecture.md)。

## Session 锁

Backend 每次打开或创建新的 Session 时，都会对
`<data>/sessions/<session-id>/.session.lock` 取得独占的操作系统文件锁。同一时刻
只有一个 Backend 进程能持有该锁；另一个 `OpenSession` 尝试会因文件锁错误失败，
发布 `SessionLoadFailed`，并让 Backend 保持空闲、可继续接受后续命令。切换
Session、关闭和进程崩溃都会释放该锁。锁文件会特意保留在磁盘上，所以它存在并不
表示该 Session 当前被锁定。

如果 `OpenSession` 的目标就是当前已经打开的 Session，它直接成功返回，不释放或
重新获取锁，也不重新创建会话作用域或发布 `SessionLoaded`。该规则对 hot Backend
同样成立。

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
继续；`CompactAgent` 在生成并追加压缩消息后也会清除该标记。`DeleteMessagesFrom`
回退消息也会清除该标记，因为缩短后的历史可能不再触发输入上限。`SetMetadata`
不能修改 `IsInvalid`。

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

## 删除会话与回退消息

`DeleteSession` 接收一个 Session ID，删除该 Session 在磁盘上的会话目录，并移除
Session 表中的对应条目。只有目标不是当前 Backend 打开的 Session 时才能执行；当前
Backend 正打开该 Session、另一个 Backend 持有它的锁，或目录不存在时命令失败，
不删除任何数据。命令执行期间持有目标 Session 的锁，成功后返回 true；
删除会话不改变 Backend 的冷热状态。需要删除当前 Session 时，先停止服务该 Session
的 Backend，或使用 Client 的 `DeleteSessionAsync`。

`DeleteMessagesFrom` 接收一个消息 ID，删除该 ID 及之后的所有持久化消息并返回删除
数量。它用于前端实现“编辑并重发”和“重新生成”：先回退到目标消息，再追加新的
User 消息或再次发起对话帧。对话帧、Agent 运行、压缩或后台工具批次正在进行时
命令失败，不删除消息；消息 ID 不存在时也失败。命令会先刷新待处理分块，重置当前
Session 的增量聊天历史，并清除 `IsInvalid`，使因输入超限而失效的 Session 在回退
历史后可以继续对话。该命令按对话操作处理，会使 Backend 变 hot。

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

无参数的 `GetFrameStatus` 查询当前 Session 的对话帧状态，返回包含 `IsRunning` 的
`ChatFrameStatus`。对话帧仍在后台接收流或处理结束时为 true，没有打开 Session 或
没有活动帧时为 false。查询不会改变 Backend 或帧的状态。

`QueueRunFrame` 在上一帧尚未结束（尚未发布 `ChatFrameFinished` 或
`ChatFrameFailed`）时直接抛出 `InvalidOperationException`，不会停止或等待上一帧，
也不会启动新帧。需要中断上一帧时先调用 `StopFrame` 并等待它结束；上一帧正常结束或
被停止后，下一次 `QueueRunFrame` 可以立即开始新帧。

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

`RunToolcall` 和 `DenyToolcall` 接受一个或多个工具调用 ID，只接受与
`CancelToolcalls` 相同的活动历史中尚未处理的工具调用：必须在最近一条非 broken
`Compact` 之后、自身非 broken 且没有非 broken `ToolcallResult`。所有 ID 都会在
执行任何调用之前完成校验：工具调用不存在、重复或不符合上述条件都会使整个命令失败，
不追加任何结果。`DenyToolcall` 追加拒绝结果，并按参数顺序返回本批次的
`ToolcallResult` 消息。`RunToolcall` 校验通过后把该批次交给后台执行并立即返回一个
请求 ID 数组，数组与参数中的工具调用 ID 一一对应，每个请求 ID 是 N 格式的 GUID。
命令不等待工具完成；命令返回时这些调用仍没有 `ToolcallResult`。同一批次在后台按
参数顺序逐个执行：`RunToolcall` 按 `ToolCallFuncName` 查找内置或配置的工具，将
`ToolCallFuncArgs` 解析为 JSON 对象后执行。每个调用完成后立即追加它的
`ToolcallResult` 并发布 `MessageAppended` 事件，该事件的 `RequestId` 是命令返回的
对应请求 ID，再执行下一个调用。不同批次可以并行执行。

单个工具执行失败仍会追加一条 `ToolcallResult`，其 `Content` 为
`Tool execution failed: <原因>`；同批次的其他调用继续执行。一个调用已经进入后台
批次但结果尚未追加时，再次对它使用 `RunToolcall`、`DenyToolcall` 或
`AddToolcallResultMessage` 会失败并报告该调用正在执行；`GetPendingToolcalls`
仍会返回它，因为它还没有 `ToolcallResult`。后台批次在追加结果之外自身失败时（例如
访问消息数据库失败）会为每个尚未完成的调用发布 `ToolcallRunFailed` 事件，
`RequestId` 是命令返回的对应请求 ID，`ToolCallIds` 只包含该调用的 ID，`Error`
描述失败原因；尚未完成的调用不会追加结果。

已经发生的工具副作用不会被回滚。无参数的 `CancelToolcalls` 放弃当前有效历史中所有
尚未处理的工具调用：只处理最近一条非 broken 的 `Compact` 消息之后、自身非 broken
且还没有非 broken `ToolcallResult` 的 `Toolcall`。它会先取消正在执行的后台批次并
等待它们响应取消，再按消息顺序为所有仍没有结果的调用追加一条 `ToolcallResult`，
`Content` 为 `Tool call was cancelled by the frontend.`，并返回这些结果；没有待处理
调用时返回空数组。该命令不会启动新的工具执行，也不会修改 compact 之前或 broken
的工具调用。取消一个已经通过 `RunToolcall` 启动的调用时，它追加的取消结果对应的
`MessageAppended` 事件仍带有原来的 `RequestId`。Backend 停止时后台批次也会被取消；
此时已完成调用的结果已经保留，当前调用及之后的调用不追加结果。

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

Backend 目前内置 `echo`、`edit`、`write`、`read`、`listdir`、`grep` 工具及其
`read_danger`、`write_danger`、`edit_danger`、`listdir_danger`、`grep_danger`
危险版本，`shell` PowerShell 7 命令工具，`js` Jint JavaScript 沙箱工具，
`deepseek_read_url_local`、`deepseek_web_search_local`、`webfetch`
本地 function 工具，以及 `deepseek_web_search`、`deepseek_read_url` 服务端工具，
均默认禁用。`echo` 的参数为 `{"text":"..."}` 并原样返回 `text`；普通文件工具
只接受 Session `Workspace` 内的相对路径，危险版本允许绝对路径和 `Workspace`
外的路径，但仍受 `filesystem` 访问规则约束。`shell` 用 `pwsh.exe` 在 Session
`Workspace` 中执行 PowerShell 7 命令，不受 `filesystem` 访问规则约束，也不支持
交互式输入（可选的 `stdin` 在启动后写入并关闭）；退出码非零时返回失败的工具
结果，并通过 `shell_started`、`shell_stdout`、`shell_stderr`、`shell_stopped`
自定义事件报告过程。前两个本地联网工具通过 Backend
配置的 API Key 和 Base URL 调用 DeepSeek Fetch/Search API，`webfetch` 在本地
直接请求目标 URL；服务端工具由 DeepSeek 在模型帧内执行，不能通过 `RunToolcall`
本地运行。`js` 用 Jint 在无宿主 API 的受限环境中执行 JavaScript 脚本，受时间、
语句数、内存和递归深度限制。参数和输出格式见[工具扩展](tools.md)。

在调用模型之前，`QueueRunFrame` 要求活动聊天历史中的每个 `Toolcall` 都有且只有一个
`ToolcallResult` 与之匹配，每个结果也都必须匹配之前的调用。缺少结果、结果没有
匹配调用、结果重复，或存储的 `Toolcall` ID 为空，都会让历史同步返回不可用的历史。
此时 `QueueRunFrame` 抛出 `InvalidOperationException`，不发送请求。

同步仍会提交已经读取的消息并推进游标。未匹配的调用会保留在历史状态中，因此之后
没有新消息的同步仍保持不完整；补齐缺失结果后，下一次同步只消费这些结果并完成配对。
未匹配或重复的结果会一直视为无效，直到 compact 消息重置活动历史。最新 compact
消息之前的消息不参与配对检查。

`AddUserText` 追加的 User 文本消息可以在 Agent loop 运行中、工具调用尚未全部解决
时用于插话：同步历史会记录未解决 `Toolcall` 所在的助手消息位置和调用顺序，之后遇到匹配的
`ToolcallResult` 时，把对应的 `tool` 消息插入到该助手消息之后的工具结果块中，
而不是留在中间插入的用户消息之后。存储顺序保持不变，只有发送给模型的聊天历史会
这样重排；因此用户插话不会导致工具调用配对失效，下一模型帧也能收到合法的
assistant tool-calls → tool results → user 顺序。

`AddSystemText` 和 `AddAssistantText` 分别追加一条文本 System 消息和 Assistant
消息并返回消息 ID。它们只写入持久化历史，不发起模型请求，也不会把 cold Backend
标记为 hot；下一次构建聊天历史时，这些消息会按存储顺序成为对应角色的上下文。

`AddUserImage` 接收一个图像地址并追加一条 User 图像消息。地址可以是 HTTP(S) URL
或 `data:` URI；Backend 原样保存它，并在聊天请求中作为 `image_url` 内容块发送。
`AddUserFile` 接收 `Data` 和 `Filename`：`Data` 是文件内容的 Base64 文本，
`Filename` 是显示和发送给模型的文件名；消息保存为 File 内容类型，并在聊天请求中
作为文件内容块发送。这两个命令和 `AddUserText` 一样只写入历史，不发起模型请求，
本地文件读取、Base64 编码和允许的文件格式由前端负责，Backend 不校验。

存储的 `ToolCallId` 是形如 `guid:providerToolCallId` 的所有者标识。每条存储的
`Toolcall` 消息都会生成一个新的 N 格式 GUID。事件和命令使用这个存储标识；Backend
构建请求历史时会去掉 GUID 前缀，为助手的工具调用和工具结果恢复
`providerToolCallId`。

## Compact 消息

`AddCompactText` 追加一条 `Content` 为压缩后对话历史的 `Compact` 消息。原始消息
仍保留在 Session 中，只有为模型构建的聊天消息受影响。Compact 消息作为 system
消息发送，并清除它之前构建的所有聊天消息。

`CompactAgent`（别名 `AgentCompact`）让模型压缩当前活动对话。命令通过前置校验并
把摘要请求交给后台后立即返回一个 N 格式 GUID 请求 ID，不等待模型完成。它先按
聊天构建的规则同步历史，再把同步后的聊天消息和末尾的摘要请求发送给模型；摘要
请求是 user 消息，要求模型只输出摘要而不是继续对话。请求不携带工具定义，也不
请求会话标题。可以在 `CompactAgent` 后传入 thinking 强度（`low`、`high`、`max`
或 `none`，省略时默认 `low`）。

摘要请求完成后，Backend 追加一条新的 `Compact` 消息，并发布带有对应 `RequestId`
的 `MessageAppended` 事件，事件的 `Message` 的 `Id` 就是新 Compact 消息的 ID。
请求失败时发布 `AgentCompactFailed` 事件，`RequestId` 与命令返回的请求 ID 相同，
`Error` 描述失败原因。命令成功时不会删除原始消息；新 Compact 消息清除 `IsInvalid`。
生成摘要后，Session 中所有未 broken 的 `System` 消息会按 ID 顺序放在摘要之前
（用空行分隔），一起写入新的 Compact 消息，因此 system prompt 在压缩后仍作为
system 上下文保留，多次压缩也不会重复叠加。

agent loop 还有活动运行（包括暂停、等待工具和正在执行的步进）、对话帧仍在运行、
另一个压缩请求仍在执行时，或活动历史中的工具调用与结果尚未配对时，命令在排队前
失败且不调用模型。没有可压缩的消息时同样失败。压缩请求在后台执行期间，
`StepAgent`、`QueueRunFrame`、`UserAsk` 和新的 `CompactAgent` 会直接失败；压缩
完成或失败后可以继续这些操作。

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

## 助手 Usage

`QueueRunFrame` 和 `UserAsk` 的流式补全请求会设置 `stream_options.include_usage`
为 true。流返回的最后一个 `usage` 会写入该对话帧助手消息的 `Usage` 字段；没有返回
`usage`、其他消息类型以及历史消息的 `Usage` 为 null。`Usage` 包含
`PromptTokens`、`CompletionTokens`、`TotalTokens`、`PromptCacheHitTokens`、
`PromptCacheMissTokens`、`PromptTokensDetails`、`CompletionTokensDetails` 和
`ServerToolUse`；detail 对象包含 `ReasoningTokens`、`CachedTokens`、`SafetyTokens`
和 `ThinkingTokens`。这些字段直接对应模型提供方的 usage 响应，未提供的可空字段为
null。

`Usage` 随消息持久化到 `messages.db` 的 `Usage` 列（JSON 文本）；打开旧消息数据库时
会自动添加该列。助手消息的 `MessageAppended`、`MessageChunkFlushed` 事件和
`GetMessages`/`GetMessageById` 的结果都包含 `Usage`。

对话帧创建的助手消息，以及该帧生成的工具调用、服务器工具调用和标注消息，在帧
进行期间 `IsBroken` 为 true。帧结束时如果没有失败，这些消息的 `IsBroken` 会清除为
false；帧失败则保留为 true。历史同步会跳过 `IsBroken` 为 true 的消息，因此失败帧
留下的消息不会进入后续模型请求。历史同步不会在对话帧接收流期间进行：`QueueRunFrame`
在上一帧尚未结束时直接失败，不会构建历史或启动新的接收任务。

## Agent loop 命令

Agent loop 的状态和默认工具处理列表位于 Session 作用域。每次调用 `StepAgent`
都会把一次步进交给后台执行并立即返回一个 N 格式 GUID 请求 ID，不等待工具调用、
模型帧或步进结果；`RunAgentStep` 是同一命令的别名。步进先处理待处理的工具调用，
必要时再执行一个模型帧。步进完成后 Backend 发布 `AgentStepFinished` 事件，事件的
`RequestId` 与命令返回的请求 ID 相同，`StepResult` 是 `AgentStepResult`。后台
步进自身抛出异常（不是模型帧失败）时发布 `AgentStepFailed` 事件，带有同一
`RequestId` 和 `Error`。

开始新运行时的第一次调用可以传入 `Prompt`、`Thinking` 和 `MaxSteps`，`Thinking`
和 `MaxSteps` 在运行期间固定；后续调用可以不带参数继续当前运行。
`AgentStepResult.Outcome` 为 `Continuing`、`WaitingForTools`、`Paused`、
`Completed`、`MaxStepsReached` 或 `Failed`，并包含当前 `Step`、最后助手文本
`Text`、`FinishReason`、`Error`、`PendingToolCalls` 和本步自动处理的
`ToolActions`。上一个 `StepAgent` 步进尚未完成时，再次调用 `StepAgent` 会直接
失败，不会启动重叠的步进。

无参数的 `PauseAgent`（别名 `StopAgent`）把当前运行标记为在模型帧之间停下：
如果还有尚未处理的工具调用，会继续处理所有可自动处理的调用，直到它们全部有了结果；
随后在下一次 `StepAgent` 步进中返回 `Paused`，不启动新的模型帧。命令返回是否有活动
运行可以暂停；步进在后台执行时也可以下发 `PauseAgent`。`Paused` 保留运行状态，
此时可以安全地用 `AddUserText` 追加用户消息，下一次 `StepAgent`（可以把新用户文本
放在 `Prompt` 参数中）会恢复运行并继续下一帧。没有活动运行时命令返回 false。

`CompactAgent` 可以在两次 `StepAgent` 之间压缩当前对话，下一次模型帧会
从压缩摘要开始，详见 [Compact 消息](#compact-消息)。

`AddUserText` 也可以在工具调用尚未全部解决时追加 User 消息用于插话；它不会启动
新帧，下一次 `StepAgent` 会把该消息交给模型。
历史同步会把后续到达的工具结果放到对应助手消息的 tool 结果块中，保持在用户插话
之前。

`SetAgentToolDefaults` 接收一个 JSON 对象，例如
`{"Allow":["echo","read"],"Deny":["write"]}`，同时替换默认自动运行和默认自动拒绝的
工具名单；`SetAgentTools` 是它的别名。`SetAgentAllowedTools` 和
`SetAgentDeniedTools` 分别替换对应名单，`GetAgentToolDefaults` 返回当前名单。
名单中的工具必须已注册且不能重复；同时出现在两个名单中的工具以 `Deny` 为准。

处理待处理工具调用时，Backend 先按消息顺序处理所有可以自动处理的调用：`Allow`
中的工具自动执行 `RunToolcall`，`Deny` 中的工具自动追加拒绝结果；不在任一名单中
的调用不会阻塞其他自动处理。全部自动处理完成后仍有未处理的调用时，步进结果为
`WaitingForTools`，并带有剩余的 `PendingToolCalls`。调用方可以用
`RunToolcall`、`DenyToolcall`、`AddToolcallResultMessage` 处理这些调用，或修改默认
名单，然后再次调用 `StepAgent`。设置 `Allow` 名单和开始新运行时，Backend 会启用
名单中未被拒绝的工具。`Paused` 是运行中的等待态，不会重新运行模型帧。完整流程、
运行状态和 Client 驱动方式见
[Agent loop](agent-loop.md)。

Backend 的 `GlobalEventService` 除写出协议事件外，也支持进程内订阅。订阅回调与
输出写入在同一发布过程中同步执行，Agent loop 用它等待当前帧的
`ChatFrameFinished`/`ChatFrameFailed` 和助手消息事件，无需客户端回传事件。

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
- `MetadataChanged`：Session 元数据已在磁盘和 Session 表中更新，`Metadata` 是新的
  完整元数据。设置标题、修改元数据、切换 `IsInvalid` 都会发布该事件。
- `MessageAppended`：已追加 `Message`。由 `RunToolcall` 追加的 `ToolcallResult`
  带有命令返回的对应 `RequestId`；由 `CompactAgent` 追加的 `Compact` 消息也带有
  命令返回的对应 `RequestId`。
- `MessageChunkAppended`：已追加 `Chunk`。
- `MessageChunkFlushed`：`Message` 已接收其待处理分块。
- `MessageUpdated`：已保存的消息被更新。`FinishReason`、`Usage` 和 `IsBroken` 的
  每次写入都会发布完整的 `Message`，包括帧成功结束后把 `IsBroken` 清为 false；
  前端可以用它取得帧的最终消息，而不必自行回查。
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
- `ToolcallRunFailed`：后台的 `RunToolcall` 批次自身失败，不是单个工具执行失败；
  `RequestId` 是命令返回的对应请求 ID，`ToolCallIds` 只包含该调用的 ID，`Error`
  描述失败原因。
- `AgentStepFinished`：后台的 `StepAgent` 步进已结束；`RequestId` 是命令返回的
  请求 ID，`StepResult` 是 `AgentStepResult`，其中 `Outcome` 为 `Failed` 时通过
  `Error` 描述失败原因。
- `AgentStepFailed`：后台的 `StepAgent` 步进自身抛出异常；`RequestId` 是命令返回
  的请求 ID，`Error` 描述失败原因。
- `AgentCompactFailed`：后台的 `CompactAgent` 请求失败；`RequestId` 是命令返回
  的请求 ID，`Error` 描述失败原因。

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
并以 `MOCHI_BACKEND_PIPE` 启动 Backend；Backend 连接该管道传输所有协议流量。
双方的 `BackendChannelService` 各自负责通道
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
如需重启，释放旧控制器，并用相同选项创建新的 `BackendController`。Client 的
Session 运行时会在需要时创建新的控制器。

如果命令抛出异常，Backend 会写入错误结果，并继续处理后续命令。响应包含
`type: "result"`、`ok: 0`，以及带异常类型、消息和堆栈跟踪的 `error` 对象。
其中 `error.Message` 是 `exception.ToString()`，包含异常类型、消息、内部异常和
堆栈跟踪；`error.Type` 是异常类型的完整名称，`error.TypeName` 是异常类型名称
（`Type.Name`，不含命名空间），`error.StackTrace` 仍单独提供。命令错误结果和
全局事件中的 `Error` 使用相同的 `BackendError` 结构。`BackendProtocol.ReadResultAsync`
会抛出携带该 `BackendError` 的 `BackendCommandException`；控制器和 CLI 会呈现
它的消息，CLI 还会在消息未包含堆栈时单独输出可用堆栈。

## CLI

`Mochi.Cli` 是基于 Agent loop 的对话客户端，通过 `AddMochiClientSessions` 和
`AddMochiClientAgents` 构建 Session 运行时与 Agent Runner。它读取 Backend 配置
快照，并以 `AgentRunner.RunAsync` 驱动每个输入提示。

```powershell
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend --tools read,listdir,grep "Summarize this directory"
```

带提示词时只运行一次 Agent 循环然后退出；结果为 `Completed` 时退出码为 0，其它
结果退出码为 1。不带提示词时逐行读取 stdin，每个非内置命令的行都是同一 Session 的
新提示词。新建 Session 的 ID 会打印到 stderr，可以用 `--session <id>` 继续。
助手文本流式写到 stdout，工具决策和错误写到 stderr。

选项包括：

- `--backend <apphost>`：Backend 程序路径；
- `--workdir <dir>`：Backend 工作目录，默认当前目录；
- `--snapshot <file>`：配置快照，默认 `<workdir>/mochi.backend.conf.json`；
- `--session <id>`：继续已有 Session；
- `--tools <names>`：逗号分隔的初始启用/允许工具，默认不允许工具；
- `--thinking <effort>`：`low`、`high`、`max` 或 `none`，默认 `low`；
- `--max-steps <n>`：每个提示词允许的最大模型帧数，默认 32；
- `--`：后续参数全部作为提示词。

允许的工具由 Backend 的默认工具名单自动执行。默认 Backend apphost 位于 CLI 构建
输出旁的 `Mochi.Backend/bin/<configuration>/<tfm>/Mochi.Backend.exe`。
助手内容会按分块流式写到 stdout；模型返回的推理内容会以 `[thinking]` 前缀流式写到
stderr。提示词执行期间按 Ctrl+C 会取消本次运行并停止当前 Backend。

交互模式的内置命令：

- `:new`：下一个提示词创建新 Session；
- `:session [id]`：显示或切换当前 Session；
- `:sessions [name]`：按创建时间从新到旧列出 Session，可省略参数或按摘要名称的
  不区分大小写子串筛选；每行依次显示 Session ID、创建时间、摘要名称和工作区，
  当前 Session 标注 `current`，失效 Session 标注 `invalid`；
- `:compact`：用当前 thinking 强度执行 `CompactAgent`，压缩当前 Session 的对话并
  打印新 `Compact` 消息的 ID；当前没有 Session 时提示 `No current session.`；
- `:fork [messageId]`：执行 `ForkSession` 分叉当前 Session 并切换到新 Session，
  打印新 Session ID；可选的 `messageId` 只复制 ID 小于等于该边界的消息。当前没有
  Session 时提示 `No current session.`；参数不是消息 ID 时打印用法；
- `:last-message`（别名 `:last-message-id`、`:last-id`、`:last`）：只打印当前
  Session 中最后一条消息的 ID；当前没有 Session 时提示 `No current session.`，
  Session 中还没有消息时提示 `No messages.`；
- `:restart`：停止当前 Session 的 Backend，下一个提示词会启动新的 Backend；
- `:enable <tools>`：启用后续提示词的工具，可用逗号或空格分隔多个名称；
- `:disable <tools>`：禁用后续提示词的工具；
- `:tools`：列出当前配置中可用的工具及其 CLI 启用状态；
- `:thinking [level]`：查看或设置后续提示词的 thinking 强度（`low`、`high`、`max`
  或 `none`）；
- `:system <text>`：向当前 Session 追加一条 System 文本消息；当前没有 Session 时
  先创建新 Session 并打印其 ID；
- `:assistant <text>`：向当前 Session 追加一条 Assistant 文本消息；当前没有
  Session 时先创建新 Session 并打印其 ID；
- `:help`：显示帮助；
- `:quit` / `:exit`：退出。

`:system` 和 `:assistant` 只把参数中的整行文本写入当前 Session 并打印消息 ID，
不会调用模型；之后的提示词会在发给模型的聊天历史中包含这些消息。两个命令分别
通过 Backend 的 `AddSystemText` 和 `AddAssistantText` 执行。

Backend 失败会作为 Agent 运行失败打印，不会终止交互式 CLI；下一次提示词仍通过
Session 运行时打开 Session，必要时自动启动新的 Backend。Backend 退出后的重启由
Session 运行时处理，不再有单独的自动重启策略。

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

使用 `Mochi.Client` 启动 Backend 时，可以在 `BackendControllerOptions.ApiKey` 或
`BackendProfile.ApiKey` 中显式提供密钥；控制器会把它写入 Backend 子进程的
`MOCHI_BACKEND_API_KEY` 环境变量，显式值优先于当前进程环境。两者都为空时仍继承
进程环境。显式提供的密钥只用于启动子进程，不写入配置快照。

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
Backend 收到对话类命令时立即变为 true，之后不会重置；hot Backend 打开另一个
Session 或调用 `CreateSession` 会失败并保持当前 Session 不变，但对当前 Session
再次调用 `OpenSession` 是成功的空操作。对话类命令的分类见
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

`ProhibitHot` 无参数，用于禁止以后把当前 Backend 标为 hot。成功时返回 true；如果
Backend 已经 hot，则返回 false 并保持 hot。它本身不改变当前 Session、工具状态或
`IsHot`；禁令只在当前 Backend 进程内有效，重启后恢复为允许变 hot。

```text
ProhibitHot
<空行>
```

使用不带参数的 `GetCommands` 获取所有可用的 Backend 命令名。
