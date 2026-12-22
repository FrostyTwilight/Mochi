using Microsoft.Extensions.Options;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Services.Tools
{
    internal sealed class ToolExecutor(
        ToolRegistry _registry,
        SessionMetadataService _metadata,
        IFileSystem _fileSystem,
        IOptions<BackendConfig> _options,
        GlobalEventService _events)
    {
        public async Task<string> ExecuteAsync(Message toolcall,
            CancellationToken cancellationToken = default)
        {
            if (toolcall.Kind != Message.MessageKind.Toolcall)
            {
                throw new InvalidOperationException(
                    "Only Toolcall messages can be executed as tools.");
            }
            if (!string.IsNullOrEmpty(toolcall.ToolCallType) &&
                toolcall.ToolCallType != "function")
            {
                throw new InvalidOperationException(
                    $"Toolcall type '{toolcall.ToolCallType}' is not supported.");
            }
            var name = toolcall.ToolCallFuncName;
            if (string.IsNullOrEmpty(name))
            {
                throw new InvalidOperationException(
                    "The Toolcall message does not specify a function name.");
            }

            var invocation = _registry.Get(name);
            var arguments = string.IsNullOrWhiteSpace(toolcall.ToolCallFuncArgs)
                ? "{}"
                : toolcall.ToolCallFuncArgs;
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(
                    $"Arguments for tool '{name}' must be a JSON object.");
            }

            var metadata = await _metadata.GetAsync(cancellationToken);
            var fileSystem = new AccessControlledFileSystem(
                _fileSystem, _options.Value.FileSystem);
            var customEvents = new CustomEventEmitter(
                _events, metadata.SessionId);
            return await invocation.Tool.ExecuteAsync(document.RootElement,
                new(metadata.SessionId, metadata.Workspace, invocation.State,
                    fileSystem, customEvents, toolcall.ToolCallId ?? ""),
                cancellationToken);
        }
    }
}
