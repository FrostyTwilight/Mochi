using Mochi.Backend.Abstractions;

namespace Mochi.Backend.Services.Tools
{
    internal sealed class PhysicalFileSystem : IFileSystem
    {
        public bool FileExists(string path)
        {
            return File.Exists(path);
        }

        public bool DirectoryExists(string path)
        {
            return Directory.Exists(path);
        }

        public Stream OpenRead(string path)
        {
            return File.OpenRead(path);
        }

        public Stream OpenWrite(string path)
        {
            return File.Open(
                path, FileMode.Create, FileAccess.Write, FileShare.None);
        }

        public string ResolvePath(string path)
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath)!;
            var current = root;
            var segments = fullPath[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                current = Path.Combine(current, segment);
                FileSystemInfo? entry = Directory.Exists(current)
                    ? new DirectoryInfo(current)
                    : File.Exists(current)
                        ? new FileInfo(current)
                        : null;
                if (entry?.LinkTarget is null)
                {
                    continue;
                }
                var target = entry.ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null)
                {
                    current = Path.GetFullPath(target.FullName);
                }
            }
            return Path.GetFullPath(current);
        }

        public string ResolvePath(string path, FileSystemAccess access)
        {
            return ResolvePath(path);
        }

        public bool IsPathAllowed(string path, FileSystemAccess access)
        {
            return true;
        }

        public bool TryResolvePath(
            string path, FileSystemAccess access, out string fullPath)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                fullPath = "";
                return false;
            }
            try
            {
                fullPath = ResolvePath(path);
                return true;
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or
                IOException or UnauthorizedAccessException)
            {
                fullPath = "";
                return false;
            }
        }

        public IReadOnlyList<FileSystemEntry> ListDirectory(string path)
        {
            return [.. new DirectoryInfo(path).EnumerateFileSystemInfos()
                .Select(entry => new FileSystemEntry(
                    entry.Name, entry is DirectoryInfo))];
        }

        public IEnumerable<string> EnumerateFiles(string path)
        {
            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.Count > 0)
            {
                var directory = new DirectoryInfo(pending.Pop());
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if (entry is DirectoryInfo)
                    {
                        if (entry.LinkTarget is null)
                        {
                            pending.Push(entry.FullName);
                        }
                    }
                    else
                    {
                        yield return entry.FullName;
                    }
                }
            }
        }
    }
}
