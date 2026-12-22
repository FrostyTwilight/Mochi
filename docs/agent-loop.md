# Agent loop

Agent loop 的步进状态和默认工具处理名单位于 Backend 的 Session 作用域。
`StepAgent` 每次调用把一个步进交给后台并立即返回请求 ID，步进先处理待处理的工具
调用，必要时执行一个模型帧，完成后通过 `AgentStepFinished` 事件返回
`AgentStepResult`。`Mochi.Client.Agents` 提供 `AgentRunner` 薄封装：把
`IToolPolicy` 返回的工具名单配置到 Backend，反复调用 `StepAgent` 并等待对应的
`AgentStepFinished`，把 GlobalEvent 和步骤结果转发成 Client 侧的观察事件；它额外
提供一个可选的 `IToolPolicy` 回调，只接收 Backend 无法自动处理的工具调用。模型
调用、自动工具决定和运行状态都由 Backend 负责。

## 已确定的语义

- **每个 Session 单运行。** 一次 `AgentRunner.RunAsync` 在整次运行期间持有该
  Session 的 `SessionDriver`。通过运行时获取 driver 的并发运行会等待前一个
  driver 释放，把同一个 driver 同时交给两个运行则会失败。`RunId` 只在 Client 的
  Agent 层生成并随 `AgentEvent`、`AgentRunResult` 传递，不进入协议。同一个
  driver 同时只允许一个运行。
- **取消会硬停 Backend。** 传入 `RunAsync` 的取消令牌控制整次运行。取消会通过
  `SessionDriver.ForceStopBackendAsync` 立即终止 Backend 进程，不等待在途的
  `StepAgent` 后台步进正常结束。已执行的工具副作用不保证回滚，未处理的工具调用留在
  会话中。下一次运行使用新启动的 Backend，从持久化数据继续原 Session；该
  Backend 第一次 `StepAgent` 开始新运行时会自行取消这些残留调用，并把取消结果
  放进 `ToolActions`。Client 不需要另发 `CancelToolcalls`。如果用户要停止但不想
  终止 Backend，可以在运行期间通过自己持有的 driver 调用 `PauseAgentAsync`
  或 `StopFrameAsync`：前者在当前模型帧和可自动处理的工具结束后让本次运行返回
  `Paused`，后者只停止当前对话帧。直接取消 `RunAsync` 的令牌仍然是强制停止。
- **工具名单由 IToolPolicy 返回。** `IToolPolicy.GetToolDefaults` 返回 Backend 的
  默认 `Allow` 和 `Deny` 名单；接口的默认实现把 `AgentProfile.AllowedTools` 作为
  `Allow`，把不在 `AllowedTools` 或 `GetApprovalTools` 返回的审批工具中的已注册
  工具作为 `Deny`。`IToolPolicy.GetApprovalTools` 决定需要逐次确认的工具，默认
  实现返回空列表；返回的工具会启用给模型，但不在两个自动名单中，因此调用会停在
  `WaitingForTools` 并交给 `IToolPolicy.DecideAsync`。`IToolPolicy.GetEnabledTools`
  返回实际启用的工具名单，默认实现返回 `GetToolDefaults(...).Allow` 加上
  `GetApprovalTools` 的结果；`AgentRunner` 按该名单启用工具，并排除 `Deny` 中的
  工具。
  自定义策略如果改变了启用集合，需要同时覆盖 `GetEnabledTools`。Backend 自动运行
  `Allow` 中的工具并拒绝 `Deny` 中的工具，同时出现在两个名单中的工具按 `Deny`
  处理。没有 `ToolPolicy` 时所有工具被禁用，Backend 不自动处理任何调用；没有策略
  可决定时，遗留调用直接拒绝。策略返回 `Run`、`Deny` 或 `ExternalResult` 时，分别
  使用 `RunToolcall`、`DenyToolcall` 或 `AddToolcallResultMessage` 执行；
  `ExternalResult` 只追加宿主提供的文本，不执行工具。

## 使用

在已经注册 Session 的运行时的容器上再注册 Agent 服务：

```csharp
services.AddMochiClientSessions(options =>
{
    options.DefaultProfile = backendProfile;
});
services.AddMochiClientAgents();
```

运行一次：

```csharp
var runner = provider.GetRequiredService<IAgentRunner>();
var result = await runner.RunAsync(new AgentRunRequest
{
    Prompt = "Inspect the project and summarize it.",
    Profile = new AgentProfile
    {
        Instructions = "You are a code review assistant.",
        AllowedTools = ["read", "listdir", "grep"],
        Thinking = "high",
        MaxSteps = 16
    },
    Observer = myObserver
}, cancellationToken: cancellationToken);
```

`SessionId` 为 null 会创建新 Session；传入已有 Session ID 会重新打开它并继续其
持久化历史。`Instructions` 只在该次运行创建新 Session 时作为 system 消息写入，
不会重复写入已有 Session。

需要逐次确认工具调用时，在 `IToolPolicy.GetApprovalTools` 中返回这些工具名，并
实现 `DecideAsync`；`AllowedTools` 仍然是无需询问即可自动运行的名单。调用返回
`Run` 才执行工具，返回 `Deny` 会追加拒绝结果，返回 `ExternalResult` 会直接追加
宿主给出的工具结果。

编辑已有用户消息时，先对目标用户消息调用 `DeleteMessagesFrom`，再把新文本作为
下一次 `RunAsync` 的 `Prompt`；重新生成回复时，对要替换的助手消息调用
`DeleteMessagesFrom`，然后用空 `Prompt` 继续运行。处于 `Paused` 的 Backend 运行
仍算活动运行，回退消息前需要先恢复并结束该运行，或重启 Backend。

`AgentRunRequest.BackendProfile` 可以指定运行需要打开或创建 Session 时使用的
Backend 配置档；为 null 时使用 Session 运行时的默认配置档。已有 Session 绑定的
Backend 配置档与请求不一致时，运行时会停止旧 Backend 并以请求的配置档重启，再从
持久化数据打开同一个 Session。给 `RunAsync` 传入已有的 `SessionDriver` 时不接受
`BackendProfile`，因为配置档已由该 driver 的 Session 决定。

如果宿主已经持有一个 driver，可以直接把它交给运行，不需要重新获取新的 driver：

```csharp
var driver = await runtime.OpenSessionAsync(sessionId, cancellationToken);
var first = await runner.RunAsync(request1, driver, cancellationToken);
var second = await runner.RunAsync(request2, driver, cancellationToken);
```

这条路径不会在运行结束后释放 driver，也不添加 `Instructions`（已有 Session 的
历史由宿主负责）。宿主使用完 driver 后应立即释放；同一个 driver 上的第二次并发
运行会失败，正常完成或失败后可以顺序复用，取消会停止并使其失效。宿主负责最终释放
driver 或调用 `SessionDriver.StopBackendAsync`。不活跃的 Backend 会在
`SessionRuntimeOptions.BackendInactivityTimeout` 后被运行时回收；此时旧 driver
失效，之后需要重新通过 Session 运行时获取 driver。

## Backend 步进

`StepAgent` 的完整命令契约见 [Backend 行为与使用](backend.md)。开始新运行时的
第一次调用可以传入 `Prompt`、`Thinking` 和 `MaxSteps`；Backend 先取消会话中残留
的待处理调用，`Prompt` 非空时再把它追加为 User 消息。`Thinking` 和 `MaxSteps`
只在开始新运行时采用，运行期间固定。后续调用可以不带参数继续同一运行。运行结束
后它的状态被清除，下一次 `StepAgent` 会开始新运行。

一次 `StepAgent` 步进按以下顺序推进，结果通过 `AgentStepFinished` 事件返回：

1. 按消息顺序处理所有可以自动处理的待处理调用：在 `Deny` 名单中的自动追加拒绝
   结果，在 `Allow` 名单中的自动执行 `RunToolcall`。不在任一名单中的调用不会阻塞
   其他可以自动处理的调用；全部自动处理完成后，如果仍有未处理的调用就返回
   `WaitingForTools`，`PendingToolCalls` 只包含这些未处理的调用。
2. 没有待处理调用后，如果已请求暂停就返回 `Paused`；否则把 `Step` 加一，启动并
   等待一个模型帧结束。帧失败返回 `Failed`。
3. 帧结束后没有待处理调用则返回 `Completed`；`Step` 达到 `MaxSteps` 时取消全部
   待处理调用并返回 `MaxStepsReached`。
4. 否则自动处理该帧产生的工具调用：全部处理完时，如果已请求暂停就返回 `Paused`，
   否则返回 `Continuing`；需要调用方决定时返回 `WaitingForTools`。

`Continuing`、`WaitingForTools` 和 `Paused` 保留当前运行，调用方再次发送
`StepAgent` 即可继续。处于 `WaitingForTools` 时，调用方可以先用 `RunToolcall`、
`DenyToolcall` 或 `AddToolcallResultMessage` 处理待处理调用，或者修改默认名单；
下一次 `StepAgent` 会先处理仍然待处理的调用，再继续下一模型帧。`StepAgent` 命令
立即返回请求 ID，后台步进等待本次步进的模型帧和自动工具处理完成后发布
`AgentStepFinished`，期间仍会把事件写到全局事件通道，客户端也可以继续发送
`PauseAgent`、`StopFrame` 等命令。

`PauseAgent`（别名 `StopAgent`）请求当前运行在下一次 `RunFrame` 之前停下。它不会
打断已经开始的模型帧，也不会在仍有未解决工具调用时提前停下：可以自动处理的调用会
先处理完，需要调用方决定的调用仍返回 `WaitingForTools`。所有工具调用都有结果后，
下一次 `StepAgent` 步进结果为 `Paused` 且不发起新的模型帧。此时可以安全地调用
`AddUserText`，下一次 `StepAgent`（可以带新的 `Prompt`，也可以不带参数）恢复运行。
没有活动运行时 `PauseAgent` 返回 false。

`CompactAgent`（别名 `AgentCompact`）把当前活动聊天历史交给后台模型生成摘要，
命令立即返回请求 ID。摘要在后台完成后，Backend 追加一条 `Compact` 消息并发布带
对应 `RequestId` 的 `MessageAppended` 事件；失败时发布 `AgentCompactFailed`。
下一次模型帧从该摘要开始。它可以作为 `StepAgent` 之间的独立命令调用；当前运行
尚未结束（包括暂停、等待工具或步进在途）、对话帧仍在运行、另一个压缩请求正在
执行或活动工具调用尚未配对时，命令在排队前失败。压缩执行期间其他对话命令不能
开始新的步骤或对话帧。可选的 thinking 强度与 `StepAgent` 的取值相同，省略时为
`low`。契约见 [Compact 消息](backend.md#compact-消息)。

`AddUserText` 允许在运行中追加一条 User 文本，即使当前还有工具调用没有结果。
它只写入消息，不直接启动模型帧；下一次 `StepAgent` 会同步历史并把用户插话交给
下一帧。历史同步会把之后到达的工具结果插入到对应助手
消息的 tool 结果块中，因此模型请求仍按 assistant tool-calls → tool results →
user 的顺序组织。

Backend 的 `GlobalEventService` 支持进程内订阅；Agent loop 用它等待当前帧的
`ChatFrameFinished`/`ChatFrameFailed` 和助手消息事件。

默认名单由以下命令维护（下面用单行简写表示命令和参数；按线协议发送时每个参数
各占一行）：

- `SetAgentToolDefaults {"Allow":["echo"],"Deny":["write"]}` 同时替换两个名单；
  `SetAgentTools` 是别名。
- `SetAgentAllowedTools echo read` 或 `SetAgentDeniedTools write` 替换单个名单。
- `GetAgentToolDefaults` 返回当前两个名单。

名单要求工具已注册且不重复；同时出现在两个名单中的工具按 `Deny` 处理。设置
`Allow` 时会启用其中未被拒绝的工具，开始新运行时也会再次确保这些工具已启用。
名单也可以包含 `deepseek_web_search` 和 `deepseek_read_url` 服务端工具；它们启用后
随模型请求声明，由 DeepSeek 在模型帧内自动调用，不会产生待处理的 `Toolcall`。

## Client 驱动

`AgentRunner` 在开始运行后调用 `AgentRunRequest.ToolPolicy` 的 `GetToolDefaults`
获取 `Allow` / `Deny` 名单，再通过 `GetEnabledTools` 获取要启用的工具，禁用当前
已启用但不在启用名单中的工具，启用名单中尚未启用的工具，并把 `Allow` / `Deny`
交给 Backend 的 `SetAgentToolDefaults`。默认实现根据
`AgentProfile.AllowedTools`、`GetApprovalTools` 返回的审批工具和已注册工具生成
名单。运行期间它只循环调用
`StepAgent`、等待对应 `RequestId` 的 `AgentStepFinished` 事件并处理终态；Backend 已自动处理的工具结果
会通过 `ToolActions` 转成 Client 侧事件。Backend 返回 `WaitingForTools` 时，薄封装
只对这些无法自动处理的调用逐个调用 `ToolPolicy.DecideAsync`（没有策略时拒绝），
并通过前端式的 `RunToolcall` / `DenyToolcall` / `AddToolcallResultMessage` 命令
执行决定，然后继续调用 `StepAgent`。

每次 `StepAgent` 步进期间 Client 的 `SessionDriver` 读取事件并转发给
`AgentRunRequest.Observer`、`OnChunk` 和 `OnCustomEvent`。Backend 自动处理工具时，
`StepResult` 的 `ToolActions` 会被转换成 `ToolCallDecided`、
`ToolCallCompleted` 或 `ToolCallCancelled` 事件。

工具执行失败由 Backend 转成失败的工具结果，循环继续；后台批次自身失败时 Backend
发布 `ToolcallRunFailed`，本次运行以 `Failed` 结束。后端命令失败也会使本次运行以
`Failed` 结束。运行失败不会停止 Backend。

## 事件与结果

`AgentRunRequest.Observer` 可选。`IAgentObserver.OnEventAsync` 按顺序收到：

- `RunStarted`、`StepStarted`
- `BackendEvent`：原始 `GlobalEvent`，用于显示文本分块、消息落盘等后端细节
- `ToolCallDecided`、`ToolCallCompleted`、`ToolCallCancelled`
- `RunCompleted`、`RunFailed`、`RunCancelled`、`RunPaused`：`Result` 字段给出最终结果

除通用的 `Observer` 外，`AgentRunRequest` 还提供两个可选的局部处理回调：

- `OnChunk`：每次收到 `MessageChunkAppended` 后调用，参数是 `AgentChunk`，包含
  RunId、SessionId、Step、父消息 ID，以及内容、推理内容和工具调用参数分块。
- `OnCustomEvent`：每次收到 `Custom` 后端事件后调用，参数是
  `AgentCustomEvent`，包含 RunId、SessionId、Step、`CustomType`、`CustomId` 和
  `CustomPayload`。

顺序是先把原始后端事件作为 `BackendEvent` 发给 `Observer`，再调用对应回调。
工具执行产生的 `Custom` 等事件会按到达顺序读取并分发，因此自定义事件在对应
`ToolCallCompleted` 之前到达。回调接收本次运行的取消令牌；回调抛出的异常会使本次
运行以 `Failed` 结束。

`AgentRunResult` 包含 `RunId`、`SessionId`、`Outcome`、模型帧数 `Steps`、最后一条
助手文本 `Text`、`FinishReason` 以及失败时的 `Error`。`Outcome` 为
`Completed`、`MaxStepsReached`、`Cancelled`、`Failed` 或 `Paused`。在 driver 打开前取消会
直接抛出 `OperationCanceledException`；driver 获取后的取消返回 `Cancelled` 结果。
