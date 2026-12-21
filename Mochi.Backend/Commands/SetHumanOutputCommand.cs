using Mochi.Backend.Services;

namespace Mochi.Backend.Commands
{
    internal sealed record SetHumanOutputArgs(bool Enabled);

    [Command("SetHumanOutput")]
    [Command("SetHunmanOutput")]
    internal class SetHumanOutputCommand(
        GlobalEventService _events
        ) : CommandBase<SetHumanOutputArgs>
    {
        public override Task<object?> Execute(SetHumanOutputArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            var b = args.Enabled;
            _events.SetHumanReadable(b);
            return Task.FromResult<object?>(b);
        }
    }
}
