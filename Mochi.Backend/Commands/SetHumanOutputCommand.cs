using Mochi.Backend.Services;

namespace Mochi.Backend.Commands
{
    [Command("SetHumanOutput")]
    [Command("SetHunmanOutput")]
    internal class SetHumanOutputCommand(
        GlobalEventService _events
        ) : CommandBase
    {
        public override Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            var b = bool.Parse(args[0]);
            _events.SetHumanReadable(b);
            return Task.FromResult<object?>(b);
        }
    }
}
