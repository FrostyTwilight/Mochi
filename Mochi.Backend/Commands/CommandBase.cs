namespace Mochi.Backend.Commands
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    internal class CommandAttribute(string name) : Attribute
    {
        public string Name => name;
        public bool Hot { get; set; }
    }

    internal abstract class CommandBase
    {
        public abstract Type ArgumentsType { get; }

        public abstract Task<object?> Execute(object arguments, TextWriter err,
            CancellationToken cancellationToken);
    }

    internal abstract class CommandBase<TArguments> : CommandBase
        where TArguments : notnull
    {
        public sealed override Type ArgumentsType => typeof(TArguments);

        public sealed override Task<object?> Execute(object arguments, TextWriter err,
            CancellationToken cancellationToken)
        {
            return Execute((TArguments)arguments, err, cancellationToken);
        }

        public abstract Task<object?> Execute(TArguments arguments, TextWriter err,
            CancellationToken cancellationToken);
    }

    internal abstract class NoArgumentCommand : CommandBase<NoArguments>
    {
        public sealed override Task<object?> Execute(NoArguments arguments, TextWriter err,
            CancellationToken cancellationToken)
        {
            return Execute(err, cancellationToken);
        }

        public abstract Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken);
    }

    internal sealed record NoArguments;
}
