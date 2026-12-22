namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class ReadDangerTool : ReadTool
    {
        public ReadDangerTool()
            : base("read_danger",
                "Reads a UTF-8 text file at any path, including paths outside the session workspace.",
                "A path to a file. Absolute paths and paths outside the session workspace are allowed.",
                allowOutsideWorkspace: true)
        {
        }
    }
}
