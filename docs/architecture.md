# Mochi 项目架构

本文说明 Client、Backend、Session 的运行时关系，并规定 Client 可以怎样复用 Backend。这里的“复用”指把同一个 Backend 进程继续用于另一个 Session，不是复用 `BackendController` 对象。

## 关系模型

- **Session** 是持久化的会话，拥有自己的消息、元数据和会话 ID。Session 关闭后仍然存在，之后可以重新打开。
- **Backend** 是 Client 启动的一个独立进程，通过一条通道接收命令、返回结果并推送事件。它负责访问会话数据、调用模型和执行工具调用。
- **Client** 是前端的后端管理方：启动和停止 Backend，决定哪个 Session 使用哪个 Backend，并把命令和事件交给对应的会话界面。

运行时基数如下：

```text
Client ── 拥有 N 个 ──> Backend
Backend ── 至多绑定 1 个 ──> Session
Session ── 至多绑定 1 个 ──> Backend
```

即 **Backend:Client = N:1，Backend:Session = 1:1**。每个 Backend 只属于一个 Client；一个 Client 可以拥有任意多个 Backend。处于绑定关系的 Backend 只服务一个 Session，一个 Session 也只由一个 Backend 服务。Backend 刚启动、会话已关闭或 Backend 已退出时，其中一侧可以没有绑定。

这里的 1:1 是**任一时刻的独占关系**，不是进程一生只能对应一个 Session。没有进行过对话的 Backend 可以先释放原绑定，再绑定另一个 Session；同一个 Session 也可以在旧 Backend 退出后，由新启动的 Backend 重新打开。不能在旧绑定仍然有效时建立第二个绑定。文件锁保证两个 Backend 进程不会同时打开同一个 Session。

Client 负责分配和记录绑定；Backend 只认自己当前打开的那个 Session，不知道其他 Backend 的存在。Backend 不能由多个 Client 共用。

## Cold Backend 与 Hot Backend

Backend 启动时是 **cold**，它是可以改作他用的干净工作进程。只要它运行过进行对话的操作，就成为 **hot**。冷热是 Backend 自己维护的进程状态：`CommandExecutorService` 在分发带 `Hot = true` 的命令属性时、执行命令之前把状态标为 hot；判定与命令是否成功无关，只与是否已经下发过这样的命令有关。`GetBackendStatus` 的 `IsHot` 暴露这个状态。`ProhibitHot` 可以在 Backend 尚未 hot 时禁止以后把它标为 hot；该禁令只保存在当前 Backend 进程内。

Hot 的判定范围包括启动、继续或控制对话，以及处理对话中工具调用的命令。当前命令表中的分类是：

| 类别 | 命令 | 结果 |
| --- | --- | --- |
| 发起或继续模型对话 | `QueueRunFrame`、`UserAsk` | 变为 hot |
| 推进 agent loop | `StepAgent`、`RunAgentStep` | 变为 hot |
| 暂停 agent loop | `PauseAgent`、`StopAgent` | 变为 hot |
| 压缩当前对话 | `CompactAgent`、`AgentCompact` | 变为 hot |
| 回退当前对话历史 | `DeleteMessagesFrom` | 变为 hot |
| 执行、拒绝或取消工具调用、追加工具结果 | `RunToolcall`、`DenyToolcall`、`CancelToolcalls`、`AddToolcallResultMessage` | 变为 hot |
| 设置 agent 的默认工具处理列表 | `SetAgentToolDefaults`、`SetAgentTools`、`SetAgentAllowedTools`、`SetAgentDeniedTools` | 变为 hot |
| 启用或禁用工具 | `EnableTool`、`DisableTool` | 变为 hot |
| 控制对话帧 | `StopFrame` | 变为 hot |
| 临时模型对话 | `TemporaryChat` | 变为 hot |
| 打开、创建或切换会话、分叉、删除未打开的会话、读写消息和元数据、查询、事件和进程控制 | `OpenSession`、`CreateSession`、`ForkSession`、`DeleteSession`、`AddUserText`、`AddCompactText`、`GetMessages`、`SetMetadata`、`QuerySessions`、`GetTools`、`GetFrameStatus`、`GetAgentToolDefaults`、`ProhibitHot` 等 | 保持原有冷热状态 |

`AddUserText`、`AddSystemText`、`AddAssistantText`、`AddUserImage`、`AddUserFile`、`AddCompactText` 只写入持久化消息，不发起对话，所以不会让 cold Backend 变热。下一次 `QueueRunFrame` 会从会话数据中读出这些消息。`AddToolcallResultMessage` 虽然也只追加消息，但属于处理工具调用结果，会让 Backend 变热。以后新增的命令如果会发起模型请求、继续或控制对话帧、处理工具调用结果，或使用对话期间的进程内状态，就属于对话操作。不能根据命令是否很快返回、是否执行成功来判断。

Backend 命令类型按目录和命名空间分层：`Mochi.Backend.Commands` 放置
`CommandBase`、`CommandAttribute` 和参数解析器等命令基础设施；`.Host` 放置
`Exit`、`GetCommands`、`GetBackendStatus`、`TemporaryChat` 等 Backend 进程级
命令；`.Tools` 放置 `EnableTool`、`DisableTool`、`GetTools`；`.Sessions` 放置
其余依赖 Session 作用域的命令（包括会话、消息、对话帧和 Agent 命令）。命令通过
程序集内带 `CommandAttribute` 的类型发现，不依赖命名空间。

几个判定细节：

- Backend 收到对话命令就立即把自己标为 hot（已经用 `ProhibitHot` 禁止时除外），不等待命令解析、结果或流结束。`QueueRunFrame` 会在后台继续接收流，但上一帧尚未结束时直接失败；`RunToolcall` 会在后台执行工具并立即返回对应请求 ID，命令返回时对话或工具调用还没有结束。`StepAgent` 和 `CompactAgent` 也把模型工作交给后台并立即返回请求 ID，完成或失败通过带有同一请求 ID 的全局事件返回。
- 命令失败、被取消、被 `StopFrame` 中止，或者执行时没有打开会话，Backend 仍然保持 hot。对话帧正常结束也不会使它变冷。
- `TemporaryChat` 不绑定 Session，也不修改会话数据，但它确实进行了模型对话，所以执行它的 Backend 仍然是 hot。这个 Backend 即使没有绑定任何 Session，也不能再拿去打开一个新会话。命令只将请求交给后台执行并立即返回一个请求 ID，多个请求可以并行，助手文本或错误通过带有同一请求 ID 的全局事件返回。
- `StopFrame` 单独调用可能没有帧可停。只要下发了这个命令，仍按 hot 处理，不给控制类命令留特例。
- `EnableTool`、`DisableTool` 只改变当前 Backend 进程内的工具可用性，不修改配置快照。这个状态会随 Backend 复用被带到另一个 Session，所以下发后同样按 hot 处理。
- Hot 是 Backend 进程的属性，不会随着会话关闭、命令队列清空或错误恢复而消除。只有进程退出后，这个 Backend 才不复存在；重新启动的 Backend 从 cold 开始。`ProhibitHot` 设置的禁令也不随会话切换或错误恢复而消除；已经 hot 的 Backend 调用它返回 false，仍保持 hot。
- `OpenSession` 首先检查目标 Session 是否就是当前 Session。相同时是成功的空操作，不重新加载作用域、不改变冷热状态，也不发布 `SessionLoaded`；因此 hot Backend 对当前 Session 的 `OpenSession` 也会成功。目标 Session 不同时，hot Backend 仍会直接拒绝并抛出 `InvalidOperationException`，不会释放当前会话；`CreateSession` 同样被拒绝。Cold Backend 仍可通过 `OpenSession` 换绑会话。

Cold 和 hot 与“是否正忙”不是一回事。Cold Backend 可以正在写入消息；hot Backend 也可以没有任何命令在途，甚至已经推送了 `ChatFrameFinished`。同理，是否绑定了 Session 也不决定冷热：cold Backend 可以已经打开一个尚未对话的会话，hot Backend 也可以没有会话绑定。

## 复用规则

**Cold Backend 可以复用，hot Backend 不能复用。** 复用只改变 Backend 服务的 Session，不改变 Session 的身份或其持久化数据。

Client 需要为 Session S 准备 Backend 时，按以下顺序处理：

1. S 已经绑定了一个 Backend，且请求的有效配置档与绑定相同，就直接使用它。已经 hot 的也一样，因为这是继续使用原绑定，不是复用。配置档不同时，先停止旧 Backend 释放 Session 锁，再按下面步骤用目标配置档打开同一个 Session。
2. 否则，从 Client 自己拥有的 Backend 中选一个 cold、配置兼容且没有 driver 的 Backend。先取得它的独占使用权；如果它原来绑定了另一个 Session，就解除原绑定，再用 `OpenSession` 打开 S。成功后才把 S 的绑定记为这个 Backend。
3. 没有可复用的 cold Backend 时，启动新的 Backend，再打开 S。

Client 对每配置档的空闲 cold 槽位和全局 hot Backend 数量的限制、回收规则见
[Client Session 运行时](client.md)。

不能从另一个 Session 手里取走 hot Backend，也不能为了“节省一个进程”让一个 hot Backend 改绑。Hot Backend 只继续接受原 Session 的命令。不再需要它时，停止其进程；以后再次打开这个 Session，使用另一个新启动的 Backend。对 hot Backend 再次执行同 ID 的 `OpenSession` 只做目标检查，不会重新装载会话。

换绑 cold Backend 时，旧绑定先结束，新绑定后建立。Backend 的 `OpenSession` 会先释放原会话作用域，再尝试锁定新会话；新会话若已被其他 Backend 占用，结果为 `SessionLoadFailed`，Backend 此时没有绑定且仍为 cold，可以留给下一次分配。Client 不能因为换绑失败就假定旧会话仍然打开。

“一个 Session 只由一个 Backend 服务”必须由 Client 的分配逻辑保证。一个会话已经绑定了 Backend 时，必须先停止旧 Backend、解除旧绑定，才能为它启动新的 Backend；不能与旧进程同时服务该 Session，也不能依靠文件锁报错后再重试。文件锁负责的是跨进程、跨 Client 的互斥，例如另一个 Client 已打开同一会话时，本次 `OpenSession` 会失败。同一 Session 已有活动 SessionDriver 时，Client 的打开或停止操作等待该 driver 释放；Try 系列接口不等待。

## Backend 内部状态与复用边界

Backend 打开会话时会为该会话建立独立的作用域。对话服务属于这个作用域，其中保存了按消息 ID 增量建立的模型上下文、当前流式对话帧、停止令牌和消息数据库连接。流式回复由后台任务完成，其事件和落盘结果都归这个会话。

流式回复的分块只在会话作用域内按到达顺序保存在内存中；刷新时才合并到父消息并写入消息数据库。未刷新的分块不跨 Backend 进程保留。

换绑时会释放旧会话作用域，这会停止旧流并释放数据库和会话锁。对 cold Backend，作用域里没有进行过对话才有的上下文，丢掉它不会丢掉任何对话进度；下次使用该会话时可以从持久化数据重新建立。Hot Backend 已经和原会话的对话过程绑在一起，把同一进程改作他用的规则因此被禁止，不能以“新作用域会清空内存”为理由复用。

这还意味着 `QueueRunFrame` 返回、界面没有在等待回复，并不表示 Backend 可以换绑。判断依据始终是冷热标记，不是当前有没有请求在途。

Backend 的配置在启动时固定。可复用的 Backend 还必须属于同一个配置档：相同的后端程序、数据目录、模型和接口配置，以及运行环境中的凭据。需要改配置时只能启动新 Backend；不能把按旧配置启动的 cold Backend 分配给采用新配置的会话。

## 持久化、事件与失败

会话数据与会话 ID 不归某个 Backend 进程所有。消息、元数据、会话表，以及独占会话用的文件锁都在磁盘上。Backend 换绑或退出后，新 Backend 通过同一个会话 ID 重新读取这些数据。Client 不应直接读写会话文件，否则会绕过会话锁。

每个 Backend 有自己的一条全局事件流。事件携带产生它的 `SessionId`，复用不会改写这个字段。Cold Backend 从 Session A 换绑到 Session B 后，队列中仍可能有 A 的旧事件；Client 必须按事件自己的 `SessionId` 路由或丢弃，不能按 Backend 当前绑定的会话给事件归类。

Backend 退出、崩溃或通信中断后，旧进程不能恢复使用，绑定也随之结束。操作系统会释放它持有的会话锁；Client 删除这个 Backend 的记录，需要时启动新进程，从持久化数据继续原会话。被中断的对话帧由 Backend 按失败或取消处理并记录结束原因；这不影响新进程是 cold 这一事实。Client 发起的取消和 Backend 自身的工作失败要分别交给对应命令和事件处理，不能通过“重置为 cold”来清理。

`BackendController` 的身份是“一次 Backend 进程运行”。它只能启动一次，停止或退出后必须创建新的控制器。Cold Backend 的复用是在控制器仍然运行时继续向其发送 `OpenSession`；进程退出后的重新打开则是新的控制器和新的 cold Backend，两者不是同一回事。

`BackendController` 的取消语义是停止 Backend：已经开始的操作（启动或发送命令）取消
时，控制器会停止 Backend 进程并重新抛出取消异常，控制器之后不能继续使用。Backend
本身不会因为客户端取消而恢复使用同一个进程。

## 输入超限与 Session 失效

模型接口以输入超过上限为由拒绝一次对话请求时，对应的 Session 判定为失效。失效是 Session 自身的状态，不是某次命令的临时失败，也不随 Backend 的冷热或进程更替而改变。

判定失效不会让本次已经形成的超限请求在本地被拦截。它仍会尝试发送给模型，但不保证请求成功：模型可能接受，也可能返回错误。无论请求成功还是失败，失效判定都不会仅因这次请求的结果而撤销。

失效期间，`QueueRunFrame` 和 `UserAsk` 在本地失败，不再把请求发送给模型。这里不把压缩当作输入超限后的自动恢复流程：不自动生成压缩消息，也不裁剪或丢弃上下文后重试。失效 Session 可以通过 `AddCompactText` 恢复：它追加一条 `Compact` 消息，并清除 Session 的失效标记；此后不再把该 Session 当作失效会话，后续对话可以继续。`CompactAgent` 生成摘要成功后同样会追加 `Compact` 消息并清除失效标记，`DeleteMessagesFrom` 回退历史后也会清除失效标记。已经保存的历史仍然保留并可供读取。

这一判定只作用于该 Session。与它绑定的 Backend 仍然是 hot Backend，按原规则不能复用；其他 Session 和它们的 Backend 不受影响。Client 应明确告知用户该 Session 已因输入超限而失效。

## 当前实现边界

Backend 目前已经保证同一时刻至多加载一个会话：`OpenSession` 释放旧会话作用域后再打开新会话，会话目录由操作系统文件锁独占。会话作用域、增量模型上下文和流式对话任务都是按会话建立的，事件也带有会话 ID。

`BackendController` 目前只管理单个 Backend 进程，不能重新启动；CLI 使用 Session 运行时管理 Backend 生命周期。Client 侧的 Session 运行时实现了上面的 Backend 池、会话绑定、冷热选择和事件路由，并通过 session driver 保证同一 Session 只有一个命令发送者。运行时通过 `AddMochiClientSessions` 注册，详见 [Client Session 运行时](client.md)。

Agent loop 的步进状态位于 Backend 的 Session 作用域，通过 `StepAgent` 命令推进一次运行（处理待处理工具调用，必要时执行一个模型帧），并自动处理工具调用。`Mochi.Client.Agents` 的 `AgentRunner` 是薄封装：把 `IToolPolicy` 返回的 Allow/Deny 名单交给 Backend、反复调用 `StepAgent`，并把无法自动处理的调用交给可选的 `IToolPolicy`，再通过 `RunToolcall` / `DenyToolcall` / `AddToolcallResultMessage` 执行，然后转发 Client 侧事件。每个 Session 同时只允许一个运行，运行关联只在 Client 内使用 `RunId`，不进入协议；取消会硬停 Backend。详见 [Agent loop](agent-loop.md)。
