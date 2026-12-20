
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mochi.Backend;
using Mochi.Backend.Data;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();

builder.Logging.AddConsole(c =>
{
    c.LogToStandardErrorThreshold = LogLevel.Trace;
});
builder.Logging.AddDebug();

builder.Configuration.AddJsonFile("mochi.backend.conf.json", false, false);

var appConfig = builder.Configuration.GetSection("app");
builder.Services.AddOptions<MochiConfig>()
    .BindConfiguration("app")
    .ValidateOnStart();

builder.Services.AddSingleton<AppGlobalContext>();
builder.Services.AddSingleton<CommandExecutorService>();
builder.Services.AddSingleton<SessionCatalogService>();
builder.Services.AddSingleton<SessionManagerService>();

builder.Services.AddScoped<SessionFileService>();
builder.Services.AddScoped<SessionMetadataService>();
builder.Services.AddScoped<SessionInstanceService>();
builder.Services.AddScoped<SessionMessageManagerService>();
builder.Services.AddScoped<AIChatService>();

builder.Services.AddCommands();

builder.Services.AddHostedService<MochiWorker>();

var host = builder.Build();
await host.RunAsync();
