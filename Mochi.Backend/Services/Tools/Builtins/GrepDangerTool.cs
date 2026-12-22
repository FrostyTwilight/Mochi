namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class GrepDangerTool : GrepTool
    {
        public GrepDangerTool()
            : base("grep_danger",
                "Searches files at any path with a .NET regular expression.",
                "A file or directory path. Absolute paths and paths outside the session workspace are allowed.",
                allowOutsideWorkspace: true)
        {
        }
    }
}
