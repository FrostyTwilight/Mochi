# Client Session 运行时

`Mochi.Client.Sessions` 管理一个 Client 拥有的 Backend 进程池，执行
[架构文档](architecture.md)中的 Session 与 Backend 绑定规则。它为每个 Session
提供一个独占的 `SessionDriver`，由该 driver 发送会话命令并读取路由后的全局事件。
也可以通过 `OpenColdBackend` 租用一个不绑定 Session 的 driver，获取 disallow-hot
Backend。

## 注册与解析

在 `IServiceCollection` 上调用 `AddMochiClientSessions`：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Mochi.Client.Sessions;
using Mochi.Protocol.Backend;

services.AddMochiClientSessions(options =>
{
    options.DefaultProfile = new BackendProfile
    {
        BackendExecutablePath = @"D:\apps\Mochi.Backend.exe",
        WorkingDirectory = @"D:\work",
        SnapshotPath = @"D:\work\mochi.backend.conf.json",
        ApiKey = "sk-...",
        Config = new BackendConfig
        {
            DataRoot = @"D:\work\data",
            DeepSeekEndpointBaseURL = "http://127.0.0.1:8080",
            DeepSeekModel = "deepseek-flash"
        }
    };
});
```

然后从容器解析 `ISessionRuntime`：

```csharp
var runtime = provider.GetRequiredService<ISessionRuntime>();
await using var driver = await runtime.CreateSessionAsync(cancellationToken);

await driver.SendAsync<object?>("UserAsk", ["hello"], cancellationToken);
await foreach (var ev in driver.Events.ReadAllAsync(cancellationToken))
{
    // 这里只包含当前 Session 的事件。
}
```

`BackendConfig` 是 Backend 启动时读取的完整配置。运行时在每次启动 Backend 前用
`BackendSnapshotService` 将它写入 `SnapshotPath`。`IBackendFactory` 是创建
`BackendController` 的扩展点，可以在注册后替换默认实现。

## 分配规则

- `OpenSessionAsync` 优先使用该 Session 已绑定的 Backend，即使它已经是 hot。
  如果请求的有效配置档（显式 `BackendProfile`，否则默认配置档）与绑定不同，运行时
  会停止原 Backend，再使用请求的配置档启动或选择一个 Backend 重新打开该 Session。
  必须停止旧 Backend 才能释放它持有的 Session 文件锁。
- 同一个 Session 已有 driver 时，`OpenSessionAsync` 和 `StopSessionAsync` 会等待该
  driver 释放后再继续，不会抢走正在使用的 Session；等待期间不阻塞其它 Session 的
  分配。driver 使用完应立即 `DisposeAsync`。
- `TryOpenSessionAsync` 在 Session 已有 driver 时立即返回 null；`TryStopSessionAsync`
  在 Session 已有 driver 时立即返回 false。两者的 `timeout` 是可选参数，默认为
  `TimeSpan.Zero`；传入正数时在争用时最多等待指定时间，超时返回 null 或 false。
  等待使用运行时的 `TimeProvider`。其它错误和调用方取消仍直接抛出。
- 没有绑定时，运行时选择同一配置档中 cold、没有 driver 的 Backend；Backend 即使
  是 cold，只要还有 driver 就不能被复用。如果它仍绑定
  在另一个 Session 上，先解除旧绑定，再通过 `OpenSession` 打开目标 Session。
  打开失败时目标 Session 不绑定，Backend 保持空闲、cold，可以继续分配。可复用时
  优先选择仍可为 hot 的 cold Backend；没有这类 Backend 时才使用标记为不可为 hot
  的 cold Backend。
- 找不到可复用的 Backend 时启动新的 Backend，再打开或创建 Session。
- Backend 有三种同级状态：仍可为 hot 的 cold Backend、disallow-hot Backend 和
  hot Backend。前两种都尚未进行对话；仍可为 hot 的 cold Backend 可以看作 hot
  Backend 的预热实例，disallow-hot Backend 则在当前进程内始终保持在不可为 hot
  的状态。
- 使用 `OpenColdBackend([profile,] cancellationToken)` 获取不绑定 Session 的
  disallow-hot Backend。省略 `profile` 时使用默认配置档，优先复用同一配置档中已有的空闲 disallow-hot
  Backend；没有时启动新 Backend，并在分配前由运行时执行 `ProhibitHot`。返回的
  `SessionDriver` 的 `SessionId` 为 null，释放后该 Backend 回到同一个池，仍可被后续
  `OpenColdBackend` 或 Session 分配复用。`SessionDriver.SendAsync` 不接受
  `ProhibitHot` 命令，直接调用会抛出 `InvalidOperationException`。
- 每个配置档的空闲 Backend 分别保留：allow-hot 的 cold Backend 1 个，
  disallow-hot Backend 1 个。同一配置档同一类超过上限时，在 driver 释放后或定时
  清理时关闭最不活跃的那个空闲 Backend，不等待 `BackendInactivityTimeout`。
  有 driver 的 Backend 不在这项清理范围内。
- hot Backend 不会分配给另一个 Session。`CreateSessionAsync` 也不能复用 hot
  Backend；配置档相同时，原 Session 再次 `OpenSessionAsync` 会直接复用它的 hot
  Backend。
- 整个 Client 的 hot Backend 数量受 `SessionRuntimeOptions.MaxHotBackends` 限制，
  默认 8，所有配置档合计。每次分配到一个 Session 且目标已经绑定 driver 后检查
  一次：超过额度时关闭最久未活跃且没有 driver 的 hot Backend，不等待
  `BackendInactivityTimeout`。当前请求绑定到的 Backend 有 driver，因此不会成为
  被淘汰者。多余 hot Backend 都还有 driver 时暂时保留，后续分配再检查。
- 配置档按后端程序路径、工作目录、完整的 `BackendConfig` 内容以及 API Key 区分。
  设置了 `BackendProfile.ApiKey` 时使用该值，否则使用当前进程的
  `MOCHI_BACKEND_API_KEY`。配置档不同就不能互相复用。
- 每个 Backend 进程对应新的 `BackendController`。Backend 退出或通信中断后，其
  Session 绑定被移除；下一次打开这个 Session 会启动新的 Backend 并从持久化数据
  恢复。
- `DeleteSessionAsync(sessionId, [profile,] cancellationToken)` 先等待并停止该
  Session 当前的 driver/Backend（如有），再用 disallow-hot 的 Backend 执行
  `DeleteSession`。`profile` 省略时使用默认配置档；删除使用非默认配置档创建的
  Session 时需要传入对应配置档。存在 driver 时该调用会等待 driver 释放，因此
  调用方应先结束并释放该 Session 的 driver。可用 Session ID 在删除后不再存在于
  Session 表和磁盘。

## Driver 与生命周期

`SessionDriver` 是 Session 的唯一驱动者。存在 driver 时，同一 Session 的
`OpenSessionAsync` 和 `StopSessionAsync` 会等待该 driver 释放；`TryOpenSessionAsync`
和 `TryStopSessionAsync` 传入 `timeout` 时最多等待指定时间，省略时（默认为
`TimeSpan.Zero`）立即返回 null 和 false。driver 使用完应立即释放。
driver 的 `SendAsync` 与 `BackendController.SendAsync` 参数一致；它的
`Events` 只交付 `SessionId` 等于该 Session 的事件。由 `OpenColdBackend` 租用的
driver 没有绑定 Session，`SessionId` 为 null，也不接收 Session 事件；并发的
`OpenSessionAsync` 或 `CreateSessionAsync` 不会使用仍被它占用的 Backend。
driver 还提供 `PauseAgentAsync` 和 `StopFrameAsync` 两个类型化方法，分别用于
让 Agent 在当前模型帧结束后暂停，以及停止当前对话帧；二者都等待 Backend 完成
相应命令，不停止 Backend 进程。

disallow-hot Backend 即使收到对话类命令也保持 cold，可以按普通 cold 规则被其它
Session 复用。`ProhibitHot` 是运行时内部在启动这类 Backend 时使用的命令，driver
的 `SendAsync` 会拒绝调用方手动发送。

释放 driver 只放弃驱动权，不停止 Backend：Backend 仍绑定原 Session，cold 时可由
运行时复用，hot 时只能继续服务原 Session。要停止 Backend 并解除绑定，请在 driver
释放后调用 `StopSessionAsync`。driver 仍有驱动权时也可以调用
`SessionDriver.StopBackendAsync`，它只会停止该 driver 对应的 Backend，不会影响
同一 Session 或其它 Session 后来获得的 driver。释放 `ISessionRuntime` 会停止所有
Backend。

`ISessionRuntime.ForceStopSessionAsync` 是不等待正常收尾的强制停止方式：即使
Session 仍有 driver、driver 还有命令在途，也会立即终止对应 Backend 的进程树，
使 driver 失效并结束其事件流，然后移除绑定。正在等待响应的 `SendAsync` 会失败，
不会继续等待 Backend 正常退出；之后的 `OpenSessionAsync` 会启动新的 Backend。
没有绑定的 Session 调用它不会有副作用。这个方法只用于取消或故障回收；
`StopSessionAsync` 和 `SessionDriver.ForceStopBackendAsync` 的普通/强制关系仍按
上述生命周期规则处理。

Backend 退出会使 driver 失效、结束它的事件流并移除绑定，之后不能再用该 driver
发送命令。driver 正在执行的发送完成并被等待后，释放才会真正归还驱动权；因此
Backend 不会在仍有命令在途时被复用。`SendAsync` 的取消令牌沿用
`BackendController` 的语义：取消会停止该 Backend。停止一次对话帧应发送
`StopFrame`，不要取消 driver 的命令。

事件由运行时从每个 Backend 的 `GlobalEvents` 唯一读取并按事件自己的 `SessionId`
路由。复用 cold Backend 后，队列里属于旧 Session 或不属于当前绑定的事件会被丢弃，
不会交给新 driver。

## Backend 空闲清理

`SessionDriver` 本身没有空闲超时释放；对应的 Backend 由 `SessionRuntime` 按
`SessionRuntimeOptions` 的配置定时回收：

```csharp
services.AddMochiClientSessions(options =>
{
    options.DefaultProfile = backendProfile;
    options.MaxHotBackends = 8;
    options.BackendInactivityTimeout = TimeSpan.FromMinutes(10);
    options.BackendCleanupInterval = TimeSpan.FromSeconds(30);
});
```

默认 `BackendInactivityTimeout` 为 3 分钟，`BackendCleanupInterval` 为 1 分钟，
`MaxHotBackends` 为 8，三者必须为正数。每个池中的 Backend 有自己的
`LastActivityAt`：Backend 启动、收到事件、driver 执行命令（包括由 driver 发送的
`GetBackendStatus`）都会刷新它；运行时内部为分配和配额检查发送的状态查询不刷新
活动时间。定时清理在以下条件同时满足时停止 Backend 并移除 Session 绑定：

- 距离上次活动已经超过 `BackendInactivityTimeout`；
- Backend 没有 driver，或 driver 处于空闲状态（没有在途 `SendAsync`、没有正在进行的
  Agent 运行）。正在进行 Agent 运行或执行 `SendAsync` 时不会回收 Backend。

被回收时如果还有空闲 driver，该 driver 会失效并结束事件流。Backend 进程会被停止，
原 Session 绑定消失；之后 `OpenSessionAsync` 会启动新的 Backend。也可以直接调用
`ISessionRuntime.CleanupInactiveBackendsAsync` 手动执行超时清理并回收多余的空闲
cold Backend，返回释放的 Backend 数量；该方法不代替分配时的 hot 配额检查。
`LastActivityAt` 和清理都使用注入的 `TimeProvider`，默认是 `TimeProvider.System`。
