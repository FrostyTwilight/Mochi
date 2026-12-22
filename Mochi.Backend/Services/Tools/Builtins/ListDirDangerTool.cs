namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class ListDirDangerTool : ListDirTool
    {
        public ListDirDangerTool()
            : base("listdir_danger",
                "Lists the immediate entries of a directory at any path.",
                "A directory path. Absolute paths and paths outside the session workspace are allowed.",
                allowOutsideWorkspace: true)
        {
        }
    }
}
