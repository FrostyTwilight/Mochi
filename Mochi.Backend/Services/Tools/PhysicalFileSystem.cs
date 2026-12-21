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

        public IReadOnlyList<FileSystemEntry> ListDirectory(string path)
        {
            return [.. new DirectoryInfo(path).EnumerateFileSystemInfos()
                .Select(entry => new FileSystemEntry(
                    entry.Name, entry is DirectoryInfo))];
        }

        public IEnumerable<string> EnumerateFiles(string path)
        {
            return Directory.EnumerateFiles(
                path, "*", SearchOption.AllDirectories);
        }
    }
}
