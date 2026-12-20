using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands
{
    [AttributeUsage(AttributeTargets.Class)]
    internal class CommandAttribute(string name) : Attribute
    {
        public string Name => name;
    }
    internal abstract class CommandBase
    {
        public abstract Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err);
    }
}
