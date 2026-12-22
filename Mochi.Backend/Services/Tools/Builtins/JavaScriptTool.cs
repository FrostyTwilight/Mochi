using Jint;
using Jint.Native;
using Jint.Runtime;
using Mochi.Backend.Abstractions;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal class JavaScriptTool : ToolBase<JavaScriptTool.Arguments>
    {
        public sealed record Arguments(string Script);

        private const string ConsoleSetup = """
            (function () {
              const logs = [];
              const stringify = (value) => {
                if (typeof value === "string") return value;
                if (typeof value === "undefined") return "undefined";
                try {
                  const text = JSON.stringify(value);
                  if (text !== undefined) return text;
                } catch {
                }
                return String(value);
              };
              const write = (...args) => {
                logs.push(args.map(stringify).join(" "));
              };
              globalThis.console = Object.freeze({
                log: write, info: write, warn: write, error: write, debug: write
              });
              globalThis["__MOCHI_LOGS__"] = logs;
            })();
            """;

        public override ToolDefinition Definition { get; } = new(
            "js",
            "Runs a JavaScript script in a restricted sandbox. " +
            "The script has no filesystem, network, process, or .NET access.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "script": {
                      "type": "string",
                      "description": "The JavaScript source to execute."
                    }
                  },
                  "required": ["script"],
                  "additionalProperties": false
                }
                """)!.AsObject());

        public override Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var engine = new Engine(options =>
            {
                options.MaxStatements(1_000_000);
                options.TimeoutInterval(TimeSpan.FromSeconds(5));
                options.LimitMemory(32_000_000);
                options.LimitRecursion(128);
                options.DisableStringCompilation(true);
                options.CancellationToken(cancellationToken);
                options.Constraints.MaxArraySize = 100_000;
                options.Constraints.RegexTimeout = TimeSpan.FromSeconds(1);
            });

            var logsName = "__mochi_logs_" + Guid.NewGuid().ToString("N");
            JsValue result;
            string logs;
            try
            {
                engine.Execute(ConsoleSetup.Replace("__MOCHI_LOGS__", logsName));
                result = engine.Evaluate(arguments.Script);
                logs = engine.Evaluate(
                    $"globalThis[\"{logsName}\"].join(\"\\n\")").AsString();
            }
            catch (ExecutionCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            var output = new List<string>();
            if (logs.Length > 0)
            {
                output.Add(logs.ReplaceLineEndings());
            }
            if (!result.IsUndefined())
            {
                output.Add(result.ToString());
            }
            return Task.FromResult(string.Join(Environment.NewLine, output));
        }
    }
}
