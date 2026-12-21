namespace Mochi.Backend.Abstractions
{
    public interface IFileSystem
    {
        bool FileExists(string path);

        bool DirectoryExists(string path);

        Stream OpenRead(string path);

        IReadOnlyList<FileSystemEntry> ListDirectory(string path);

        IEnumerable<string> EnumerateFiles(string path);
    }

    public sealed record FileSystemEntry(string Name, bool IsDirectory);
}
