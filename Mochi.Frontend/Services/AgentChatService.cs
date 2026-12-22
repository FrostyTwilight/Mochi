using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Mochi.Client.Agents;
using Mochi.Client.Sessions;
using Mochi.Frontend.Core;
using Mochi.Protocol.Messages;
using Mochi.Protocol.Sessions;

namespace Mochi.Frontend.Services;

public interface IAgentChatService
{
    Task<AgentRunResult> RunAsync(string? backendSessionId, string prompt,
        WorkbenchSettings settings, IAgentObserver observer, AgentChunkHandler onChunk,
        CancellationToken cancellationToken);

    Task DeleteBackendSessionAsync(string? backendSessionId, WorkbenchSettings settings);

    Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string backendSessionId,
        WorkbenchSettings settings, CancellationToken cancellationToken);
}

/// <summary>
/// Runs chat turns through the real Mochi Agent loop. The provider lives for the
/// lifetime of the frontend so its session runtime keeps hot backends between turns;
/// it is disposed when the app shuts down.
/// </summary>
public sealed class AgentChatService : IAgentChatService, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private ServiceProvider? _provider;
    private ISessionRuntime? _runtime;
    private IAgentRunner? _runner;

    public async Task<AgentRunResult> RunAsync(string? backendSessionId, string prompt,
        WorkbenchSettings settings, IAgentObserver observer, AgentChunkHandler onChunk,
        CancellationToken cancellationToken)
    {
        var profile = BackendRuntime.CreateProfile(settings);
        var workspace = Path.GetFullPath(WorkbenchWorkspace.Resolve(settings));
        var allowedTools = WorkbenchTools.Resolve(settings);
        var instructions = BuildInstructions(workspace, allowedTools);
        EnsureInitialized();
        var runtime = _runtime!;
        var runner = _runner!;

        var isNewSession = backendSessionId is null;
        var driver = isNewSession
            ? await runtime.CreateSessionAsync(profile, cancellationToken)
            : await runtime.OpenSessionAsync(backendSessionId!, profile, cancellationToken);
        await using (driver)
        {
            var metadata = await driver.SendAsync<SessionMetadata>("GetMetadata", cancellationToken);
            if (string.IsNullOrWhiteSpace(metadata.Workspace) ||
                !string.Equals(metadata.Workspace, workspace, StringComparison.OrdinalIgnoreCase))
            {
                metadata.Workspace = workspace;
                await driver.SendAsync<SessionMetadata>("SetMetadata",
                    [JsonSerializer.Serialize(metadata)], cancellationToken);
            }

            if (isNewSession)
            {
                await driver.SendAsync<long>("AddSystemText", [instructions], cancellationToken);
            }

            return await runner.RunAsync(new AgentRunRequest
            {
                SessionId = driver.SessionId,
                Prompt = prompt,
                Profile = new AgentProfile
                {
                    Instructions = instructions,
                    AllowedTools = allowedTools,
                    Thinking = WorkbenchTools.ThinkingValue(settings.Thinking),
                    MaxSteps = settings.AgentMaxSteps
                },
                ToolPolicy = DenyUnlistedToolPolicy.Instance,
                Observer = observer,
                OnChunk = onChunk
            }, driver, cancellationToken);
        }
    }

    public async Task DeleteBackendSessionAsync(string? backendSessionId, WorkbenchSettings settings)
    {
        if (string.IsNullOrWhiteSpace(backendSessionId))
        {
            return;
        }

        var profile = BackendRuntime.CreateProfile(settings);
        EnsureInitialized();
        await _runtime!.DeleteSessionAsync(backendSessionId, profile, CancellationToken.None);
    }

    public async Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string backendSessionId,
        WorkbenchSettings settings, CancellationToken cancellationToken)
    {
        var profile = BackendRuntime.CreateProfile(settings);
        EnsureInitialized();
        var driver = await _runtime!.OpenSessionAsync(backendSessionId, profile, cancellationToken);
        await using (driver)
        {
            var messages = new List<Message>();
            const int pageSize = 200;
            for (var skip = 0; ; skip += pageSize)
            {
                var page = await driver.SendAsync<Message[]>("GetMessages",
                    [skip.ToString(CultureInfo.InvariantCulture), pageSize.ToString(CultureInfo.InvariantCulture)],
                    cancellationToken);
                messages.InsertRange(0, page);
                if (page.Length < pageSize)
                {
                    break;
                }
            }

            return MapMessages(messages);
        }
    }

    public async ValueTask DisposeAsync()
    {
        ServiceProvider? provider;
        lock (_gate)
        {
            provider = _provider;
            _provider = null;
            _runtime = null;
            _runner = null;
        }

        if (provider is not null)
        {
            await provider.DisposeAsync();
        }
    }

    private void EnsureInitialized()
    {
        lock (_gate)
        {
            if (_provider is not null)
            {
                return;
            }

            var services = new ServiceCollection();
            services.AddMochiClientSessions(options =>
            {
                options.MaxHotBackends = 2;
                options.BackendInactivityTimeout = TimeSpan.FromMinutes(2);
                options.BackendCleanupInterval = TimeSpan.FromMinutes(1);
            });
            services.AddMochiClientAgents();
            _provider = services.BuildServiceProvider();
            _runtime = _provider.GetRequiredService<ISessionRuntime>();
            _runner = _provider.GetRequiredService<IAgentRunner>();
        }
    }

    private static string BuildInstructions(string workspace, IReadOnlyList<string> allowedTools)
    {
        var tools = allowedTools.Count == 0
            ? "本次没有启用工具。"
            : $"本次启用的工具：{string.Join("、", allowedTools)}。";
        return "你是 Mochi 工作台里的中文助手。回答简洁、直接、可执行。" +
               $"当前工作区是“{workspace}”；工具的相对路径以该目录为根。" + tools +
               "不要声称执行了没有执行的操作。";
    }

    private static IReadOnlyList<ChatMessage> MapMessages(IReadOnlyList<Message> messages)
    {
        var result = new List<ChatMessage>();
        ChatMessage? currentAssistant = null;
        foreach (var message in messages)
        {
            if (message.IsBroken)
            {
                continue;
            }

            var createdAt = FromBackendTime(message.CreateAt);
            switch (message.Kind)
            {
                case Message.MessageKind.User when message.ContentKind == Message.MessageContentKind.Text:
                    result.Add(new ChatMessage
                    {
                        Role = "user",
                        Content = message.Content ?? "",
                        Origin = "local",
                        CreatedAt = createdAt
                    });
                    currentAssistant = null;
                    break;
                case Message.MessageKind.Assistant:
                    if (currentAssistant is null)
                    {
                        currentAssistant = new ChatMessage
                        {
                            Role = "assistant",
                            Content = message.Content ?? "",
                            Origin = "deepseek",
                            Reasoning = message.ReasoningContent ?? "",
                            CreatedAt = createdAt
                        };
                        result.Add(currentAssistant);
                    }
                    else
                    {
                        currentAssistant.Content = JoinParagraph(currentAssistant.Content, message.Content);
                        currentAssistant.Reasoning =
                            JoinParagraph(currentAssistant.Reasoning, message.ReasoningContent);
                    }

                    break;
                case Message.MessageKind.System:
                case Message.MessageKind.Compact:
                    currentAssistant = null;
                    break;
                case Message.MessageKind.Toolcall when currentAssistant is not null:
                    currentAssistant.ToolCalls.Add(new ChatToolCall
                    {
                        Id = message.ToolCallId ?? "",
                        Name = message.ToolCallFuncName ?? "",
                        Arguments = message.ToolCallFuncArgs ?? "",
                        Status = "incomplete"
                    });
                    break;
                case Message.MessageKind.ToolcallResult:
                    var toolCall = currentAssistant?.ToolCalls.LastOrDefault(call => call.Id == message.ToolCallId) ??
                        result.SelectMany(item => item.ToolCalls).LastOrDefault(call => call.Id == message.ToolCallId);
                    if (toolCall is not null)
                    {
                        toolCall.Result = message.Content ?? "";
                        toolCall.Status = "completed";
                    }
                    break;
            }
        }

        return result.Where(message =>
                message.Role == "user"
                    ? !string.IsNullOrWhiteSpace(message.Content)
                    : !string.IsNullOrWhiteSpace(message.Content) ||
                      !string.IsNullOrWhiteSpace(message.Reasoning) ||
                      message.ToolCalls.Count > 0)
            .ToArray();
    }

    private static DateTimeOffset FromBackendTime(long value)
    {
        try
        {
            return new DateTimeOffset(DateTime.FromBinary(value));
        }
        catch (ArgumentException)
        {
            return DateTimeOffset.Now;
        }
    }

    private static string JoinParagraph(string existing, string? next)
    {
        next = next?.Trim() ?? "";
        if (next.Length == 0)
        {
            return existing;
        }

        return string.IsNullOrWhiteSpace(existing) ? next : existing.TrimEnd() + "\n\n" + next;
    }
}
