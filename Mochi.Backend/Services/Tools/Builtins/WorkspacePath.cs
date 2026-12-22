using Mochi.Backend.Abstractions;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal static class WorkspacePath
    {
        public static string GetRoot(string workspace, IFileSystem fileSystem)
        {
            if (string.IsNullOrWhiteSpace(workspace))
            {
                throw new InvalidOperationException(
                    "The session workspace is not set.");
            }
            if (!Path.IsPathFullyQualified(workspace))
            {
                throw new InvalidOperationException(
                    "The session workspace must be an absolute path.");
            }

            var root = Path.GetFullPath(workspace);
            if (!fileSystem.DirectoryExists(root))
            {
                throw new DirectoryNotFoundException(
                    $"Workspace directory '{root}' does not exist.");
            }
            return root;
        }

        public static string Resolve(string workspace, string path,
            IFileSystem fileSystem)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A relative path is required.", nameof(path));
            }
            if (Path.IsPathRooted(path))
            {
                throw new InvalidOperationException(
                    "Tool paths must be relative to the session workspace.");
            }

            var root = GetRoot(workspace, fileSystem);
            var fullPath = Path.GetFullPath(Path.Combine(root, path));
            var relativePath = Path.GetRelativePath(root, fullPath);
            if (relativePath == ".." ||
                relativePath.StartsWith(
                    ".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(relativePath))
            {
                throw new InvalidOperationException(
                    $"Path '{path}' is outside the session workspace.");
            }
            return fullPath;
        }

        public static string ResolveAny(string workspace, string path,
            IFileSystem fileSystem)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A path is required.", nameof(path));
            }
            var fullPath = path;
            if (!Path.IsPathRooted(path) && Path.IsPathFullyQualified(workspace))
            {
                fullPath = Path.Combine(workspace, path);
            }
            return fileSystem.ResolvePath(fullPath);
        }
    }
}
