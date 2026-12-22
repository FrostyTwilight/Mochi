namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class WriteDangerTool : WriteTool
    {
        public WriteDangerTool()
            : base("write_danger",
                "Writes UTF-8 text to a file at any path, creating or overwriting it.",
                "A path to a file. Absolute paths and paths outside the session workspace are allowed.",
                allowOutsideWorkspace: true)
        {
        }
    }
}
