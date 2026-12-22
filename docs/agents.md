# Agent loop

`Mochi.Client.Agents` 在 Session 运行时之上实现自动的多轮模型与工具循环。它位于
独立程序集，不改变 Backend 协议。

## 已确定的语义

- **每个 Session 单运行。** 一次 `RunAsync` 在整次运行期间持有该 Session 的
`SessionDriver`，同一 Session 的第二个运行会等待前一个 driver 释放。`RunId` 只在
  Agent 内部生成并随 `AgentEvent`、`AgentRunResult` 传递，不进入协议；本轮不支持
  排队运行、steering 或协议级运行关联。对于同一个 Session，hot 的 SessionDriver
  可以在一次运行结束后继续交给下一次运行复用；同一个 driver 同时只允许一个运行。
- **取消会硬停 Backend。** 传入 `RunAsync` 的取消令牌控制整次运行。取消会停止正在
  执行的 Backend 命令，并由 driver 调用 `StopBackendAsync` 停止该 Backend。已执行的
  工具副作用不保证回滚，未处理的工具调用留在会话中；下一次运行开始时会先通过
  `CancelToolcalls` 把这些残留调用标记为取消。下次运行使用新启动的 Backend，从
  持久化数据继续原 Session。
- **工具策略可插拔。** `AgentProfile.AllowedTools` 是外层允许列表。不在列表里的
  工具调用直接拒绝，不会询问策略；列表内的调用交给 `IToolPolicy`，可返回运行、
  拒绝，或提供宿主生成的结果。没有提供策略时默认拒绝。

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
    ToolPolicy = RunAllowedToolsPolicy.Instance,
    Observer = myObserver
}, cancellationToken);
```

`SessionId` 为 null 会创建新 Session；传入已有 Session ID 会重新打开它并继续其
持久化历史。`Instructions` 只在该次运行创建新 Session 时作为 system 消息写入，
不会重复写入已有 Session。

`AgentRunRequest.BackendProfile` 可以指定运行需要打开或创建 Session 时使用的
Backend 配置档；为 null 时使用 Session 运行时的默认配置档。已有 Session 绑定的
Backend 配置档与请求不一致时，运行时会停止旧 Backend 并以请求的配置档重启，再从
持久化数据打开同一个 Session。传入已有 `SessionDriver` 的
`RunAsync` 重载不接受 `BackendProfile`，因为配置档已由该 driver 的 Session 决定。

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

## 循环

每次运行按以下顺序执行：

1. 按 `AllowedTools` 调整当前 Backend 的工具启用状态。
2. 取消会话中残留的未处理工具调用。
3. 写入新的用户消息并开始模型帧。
4. 转发该帧的后端事件，直到 `ChatFrameFinished` 或 `ChatFrameFailed`。
5. 帧失败时以 `Failed` 结束。否则读取 `GetPendingToolcalls`：
   - 没有待处理调用：以 `Completed` 结束并带回最后一条助手消息。
   - 达到 `MaxSteps`：用 `CancelToolcalls` 给待处理调用补上取消结果，以
     `MaxStepsReached` 结束。
   - 否则逐个按策略处理调用，再进入下一模型帧。

工具调用按顺序处理：策略返回 `ToolDecision.Run` 使用 `RunToolcall`，`Deny` 使用
`DenyToolcall`，`ExternalResult` 使用 `AddToolcallResultMessage` 追加宿主提供的
文本。`RunToolcall` 会立即返回该调用的请求 ID，循环等待 `RequestId` 与它匹配的
`ToolcallResult` `MessageAppended` 事件后才发出 `ToolCallCompleted` 并继续下一个
调用。工具执行失败由 Backend 转成失败的工具结果，循环继续；后台批次自身失败时
Backend 发布带有同一 `RequestId` 的 `ToolcallRunFailed`，本次运行以 `Failed` 结束。
策略抛异常或后端命令失败也会使本次运行以 `Failed` 结束。运行失败不会停止 Backend。

## 事件与结果

`AgentRunRequest.Observer` 可选。`IAgentObserver.OnEventAsync` 按顺序收到：

- `RunStarted`、`StepStarted`
- `BackendEvent`：原始 `GlobalEvent`，用于显示文本分块、消息落盘等后端细节
- `ToolCallDecided`、`ToolCallCompleted`、`ToolCallCancelled`
- `RunCompleted`、`RunFailed`、`RunCancelled`：`Result` 字段给出最终结果

除通用的 `Observer` 外，`AgentRunRequest` 还提供两个可选的局部处理回调：

- `OnChunk`：每次收到 `MessageChunkAppended` 后调用，参数是 `AgentChunk`，包含
  RunId、SessionId、Step、父消息 ID，以及内容、推理内容和工具调用参数分块。
- `OnCustomEvent`：每次收到 `Custom` 后端事件后调用，参数是
  `AgentCustomEvent`，包含 RunId、SessionId、Step、`CustomType`、`CustomId` 和
  `CustomPayload`。

顺序是先把原始后端事件作为 `BackendEvent` 发给 `Observer`，再调用对应回调。循环
等待工具结果期间，工具执行产生的 `Custom` 等事件会按到达顺序读取并分发，匹配的
结果消息用于完成调用，因此自定义事件在 `ToolCallCompleted` 之前到达。回调接收本次
运行的取消令牌；回调抛出的异常会使本次运行以 `Failed` 结束。

`AgentRunResult` 包含 `RunId`、`SessionId`、`Outcome`、模型帧数 `Steps`、最后一条
助手文本 `Text`、`FinishReason` 以及失败时的 `Error`。`Outcome` 为
`Completed`、`MaxStepsReached`、`Cancelled` 或 `Failed`。在 driver 打开前取消会
直接抛出 `OperationCanceledException`；driver 获取后的取消返回 `Cancelled` 结果。
