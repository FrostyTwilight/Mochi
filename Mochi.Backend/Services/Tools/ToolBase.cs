using Mochi.Backend.Abstractions;
using System.Text.Json;

namespace Mochi.Backend.Services.Tools
{
    internal abstract class ToolBase<TArguments> : ITool
        where TArguments : notnull
    {
        private static readonly JsonSerializerOptions SerializerOptions =
            new(JsonSerializerDefaults.Web)
            {
                RespectRequiredConstructorParameters = true
            };

        public abstract ToolDefinition Definition { get; }

        public abstract Task<string> ExecuteAsync(TArguments arguments,
            ToolContext context, CancellationToken cancellationToken);

        async Task<string> ITool.ExecuteAsync(JsonElement arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            var value = arguments.Deserialize<TArguments>(SerializerOptions);
            if (value is null)
            {
                throw new JsonException("Tool arguments must not be null.");
            }
            return await ExecuteAsync(value, context, cancellationToken);
        }
    }
}
