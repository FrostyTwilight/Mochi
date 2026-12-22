using Microsoft.Extensions.DependencyInjection;
using Mochi.Client.Agents;
using Mochi.Client.Sessions;

namespace Mochi.Frontend.Services;

public interface IAgentChatService
{
    Task<AgentRunResult> RunAsync(string? backendSessionId, string prompt,
        IAgentObserver observer, AgentChunkHandler onChunk, CancellationToken cancellationToken);

    Task DeleteBackendSessionAsync(string? backendSessionId);
}

/// <summary>
/// Runs one chat turn through the real Mochi Agent loop. A provider owns the
/// session runtime for the duration of that turn and is disposed afterwards.
/// </summary>
public sealed class AgentChatService : IAgentChatService
{
    private const string Instructions =
        "你是 Mochi 工作台里的中文助手。回答简洁、直接、可执行。需要查阅资料时，只能使用只读工具 " +
        "read、listdir、grep 访问用户“文档”目录；不要声称执行了没有执行的操作。";

    public async Task<AgentRunResult> RunAsync(string? backendSessionId, string prompt,
        IAgentObserver observer, AgentChunkHandler onChunk, CancellationToken cancellationToken)
    {
        var profile = BackendRuntime.CreateProfile();
        var services = new ServiceCollection();
        services.AddMochiClientSessions(options =>
        {
            options.DefaultProfile = profile;
            options.MaxHotBackends = 2;
            options.BackendInactivityTimeout = TimeSpan.FromMinutes(2);
            options.BackendCleanupInterval = TimeSpan.FromMinutes(1);
        });
        services.AddMochiClientAgents();
        await using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<IAgentRunner>();
        return await runner.RunAsync(new AgentRunRequest
        {
            SessionId = backendSessionId,
            Prompt = prompt,
            Profile = new AgentProfile
            {
                Instructions = Instructions,
                AllowedTools = ["read", "listdir", "grep"],
                Thinking = "low",
                MaxSteps = 16
            },
            Observer = observer,
            OnChunk = onChunk
        }, cancellationToken: cancellationToken);
    }

    public async Task DeleteBackendSessionAsync(string? backendSessionId)
    {
        if (string.IsNullOrWhiteSpace(backendSessionId))
        {
            return;
        }

        var profile = BackendRuntime.CreateProfile();
        var services = new ServiceCollection();
        services.AddMochiClientSessions(options => options.DefaultProfile = profile);
        await using var provider = services.BuildServiceProvider();
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        await runtime.DeleteSessionAsync(backendSessionId, profile, CancellationToken.None);
    }
}
