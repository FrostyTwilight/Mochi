using System.ClientModel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mochi.Backend;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Data;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Backend.Services.Tools;
using Mochi.Backend.Services.Tools.Builtins.Web;
using Mochi.Protocol.Backend;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();

builder.Logging.AddConsole(c =>
{
    c.LogToStandardErrorThreshold = LogLevel.Trace;
});
builder.Logging.AddDebug();

var apiKey = Environment.GetEnvironmentVariable(
    BackendProtocol.ApiKeyEnvironmentVariable);
if (string.IsNullOrWhiteSpace(apiKey))
{
    throw new InvalidOperationException(
        $"Environment variable '{BackendProtocol.ApiKeyEnvironmentVariable}' is not set.");
}

var configPath = Environment.GetEnvironmentVariable(
    BackendProtocol.ConfigEnvironmentVariable);
if (string.IsNullOrEmpty(configPath))
{
    configPath = "mochi.backend.conf.json";
}
configPath = Path.GetFullPath(configPath);
builder.Configuration.AddJsonFile(
    new PhysicalFileProvider(Path.GetDirectoryName(configPath)!),
    Path.GetFileName(configPath), false, false);

builder.Services.AddOptions<BackendConfig>()
    .BindConfiguration("app")
    .ValidateOnStart();

builder.Services.AddSingleton(new ApiKeyCredential(apiKey));
builder.Services.AddSingleton<WebToolClient>();
builder.Services.AddSingleton<AppGlobalContext>();
builder.Services.AddSingleton<BackendOutputService>();
builder.Services.AddSingleton<BackendStateService>();
builder.Services.AddSingleton<CommandExecutorService>();
builder.Services.AddSingleton<GlobalEventService>();
builder.Services.AddSingleton<SessionCatalogService>();
builder.Services.AddSingleton<SessionManagerService>();
builder.Services.AddSingleton<BackendChannelService>();
builder.Services.AddSingleton<TemporaryChatService>();

builder.Services.AddTools();
builder.Services.AddSingleton<IFileSystem, PhysicalFileSystem>();
builder.Services.AddSingleton<ToolActivation>();
builder.Services.AddSingleton<ToolCatalog>();
builder.Services.AddScoped<SessionFileService>();
builder.Services.AddScoped<SessionMetadataService>();
builder.Services.AddScoped<SessionMessageManagerService>();
builder.Services.AddScoped<ChatHistoryService>();
builder.Services.AddScoped<ChatFrameReceiver>();
builder.Services.AddScoped<ConversationActivityService>();
builder.Services.AddScoped<ChatFrameService>();
builder.Services.AddScoped<ToolRegistry>();
builder.Services.AddScoped<ToolExecutor>();
builder.Services.AddScoped<ToolcallService>();
builder.Services.AddScoped<AgentLoopService>();
builder.Services.AddScoped<AgentCompactService>();

builder.Services.AddCommands();

builder.Services.AddHostedService<MochiWorker>();

var host = builder.Build();
await host.RunAsync();
