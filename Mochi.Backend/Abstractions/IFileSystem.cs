namespace Mochi.Backend.Abstractions
{
    public interface IFileSystem
    {
        bool FileExists(string path);

        bool DirectoryExists(string path);

        Stream OpenRead(string path);

        Stream OpenWrite(string path);

        string ResolvePath(string path);

        string ResolvePath(string path, FileSystemAccess access);

        bool IsPathAllowed(string path, FileSystemAccess access);

        bool TryResolvePath(
            string path, FileSystemAccess access, out string fullPath);

        IReadOnlyList<FileSystemEntry> ListDirectory(string path);

        IEnumerable<string> EnumerateFiles(string path);
    }

    public sealed record FileSystemEntry(string Name, bool IsDirectory);
}
