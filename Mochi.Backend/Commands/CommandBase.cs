using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    internal class CommandAttribute(string name) : Attribute
    {
        public string Name => name;
    }
    internal abstract class CommandBase
    {
        public abstract Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken);
    }
}
