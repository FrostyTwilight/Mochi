# 工具扩展

工具契约位于 `Mochi.Backend/Abstractions`，命名空间为 `Mochi.Backend.Abstractions`；
工具实现、注册表和执行器位于 `Mochi.Backend/Services/Tools`。工具实例、
`ToolRegistry` 和 `ToolExecutor` 都是 Session 作用域的；`ChatFrameService` 会把注册
的工具定义随聊天补全请求发送给模型。`TemporaryChat` 不发送工具定义。

## 定义工具

实现 `ITool` 即可定义工具：

- `Definition` 提供工具名称、说明和参数 JSON Schema。名称不能为空，且在同一个
  Backend 中必须唯一；重复或为空会在创建工具注册表时失败。
- `ExecuteAsync` 接收参数 `JsonElement`、`ToolContext` 和取消令牌，返回的字符串
  会成为对应 `ToolcallResult` 的 `Content`。
- `ToolContext` 包含当前 Session 的 `SessionId` 和 `Workspace`。`Workspace` 来自
  Session 元数据，可能为空。

通常继承 `ToolBase<TArguments>` 更直接。它使用 `System.Text.Json` 的 Web 命名规则
把参数对象反序列化为 `TArguments`，构造参数缺失或类型不匹配时抛出 `JsonException`，
再由上层把异常转成失败的 `ToolcallResult`。参数本身必须是 JSON 对象。该基类不会
按 `Definition` 中的 JSON Schema 做完整校验，工具定义需要与参数类型保持一致。

```csharp
internal sealed class EchoTool : ToolBase<EchoTool.Arguments>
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

## 注册与执行

`Program.cs` 调用 `AddTools`，它会发现 Backend 程序集中所有非抽象的 `ITool` 实现，
并把它们注册为 Session 作用域的 `ITool`。工具因此可以依赖其他 Session 作用域服务。
`EchoTool` 是目前的示例实现。

`RunToolcall` 按 `ToolCallFuncName` 从 `ToolRegistry` 查找工具，将
`ToolCallFuncArgs` 解析为 JSON 对象，再交给 `ToolExecutor`。工具名不存在、调用类型
不是 `function`，或参数解析失败，都按工具执行失败处理。`ToolExecutor` 自身继续抛出
这些异常；`ToolcallService` 把非取消异常转成内容以 `Tool execution failed: ` 开头
的 `ToolcallResult`，并继续处理同批次的其他调用。执行阶段的取消会继续向外传播，
并且不追加本批次结果。
