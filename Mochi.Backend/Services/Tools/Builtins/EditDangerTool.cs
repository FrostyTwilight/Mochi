namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class EditDangerTool : EditTool
    {
        public EditDangerTool()
            : base("edit_danger",
                "Replaces the single occurrence of exact text in a UTF-8 file at any path.",
                "A path to a file. Absolute paths and paths outside the session workspace are allowed.",
                allowOutsideWorkspace: true)
        {
        }
    }
}
