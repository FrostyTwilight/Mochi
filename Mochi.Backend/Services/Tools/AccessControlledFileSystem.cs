using Microsoft.Extensions.FileSystemGlobbing;
using Mochi.Backend.Abstractions;
using Mochi.Protocol.Backend;

namespace Mochi.Backend.Services.Tools
{
    internal sealed class AccessControlledFileSystem : IFileSystem
    {
        private readonly IFileSystem _inner;
        private readonly string _workspace;
        private readonly AccessRule _read;
        private readonly AccessRule _write;

        public AccessControlledFileSystem(IFileSystem inner,
            FileSystemConfig? config, string workspace)
        {
            _inner = inner;
            _workspace = workspace;
            if (config is null)
            {
                throw new InvalidOperationException(
                    "The filesystem configuration must not be null.");
            }
            _read = new(config.Read);
            _write = new(config.Write);
        }

        public bool FileExists(string path)
        {
            var resolved = Resolve(path);
            if (!_inner.FileExists(resolved.FullPath))
            {
                return false;
            }
            EnsureAllowed(_read, resolved.RelativePath, resolved.FullPath,
                isDirectory: false);
            return true;
        }

        public bool DirectoryExists(string path)
        {
            var resolved = Resolve(path);
            EnsureAllowed(_read, resolved.RelativePath, resolved.FullPath,
                isDirectory: true);
            return _inner.DirectoryExists(resolved.FullPath);
        }

        public Stream OpenRead(string path)
        {
            var resolved = Resolve(path);
            EnsureAllowed(_read, resolved.RelativePath, resolved.FullPath,
                isDirectory: false);
            return _inner.OpenRead(resolved.FullPath);
        }

        public Stream OpenWrite(string path)
        {
            var resolved = Resolve(path);
            EnsureAllowed(_write, resolved.RelativePath, resolved.FullPath,
                isDirectory: false);
            return _inner.OpenWrite(resolved.FullPath);
        }

        public string ResolvePath(string path)
        {
            return Resolve(path).FullPath;
        }

        public IReadOnlyList<FileSystemEntry> ListDirectory(string path)
        {
            var resolved = Resolve(path);
            EnsureAllowed(_read, resolved.RelativePath, resolved.FullPath,
                isDirectory: true);
            return [.. _inner.ListDirectory(resolved.FullPath)
                .Where(entry => IsAllowedRead(resolved.Root,
                    Path.Combine(resolved.FullPath, entry.Name),
                    entry.IsDirectory))];
        }

        public IEnumerable<string> EnumerateFiles(string path)
        {
            var resolved = Resolve(path);
            EnsureAllowed(_read, resolved.RelativePath, resolved.FullPath,
                isDirectory: true);

            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in _inner.EnumerateFiles(resolved.FullPath))
            {
                var target = _inner.ResolvePath(file);
                var relativePath = GetRelativePathOrNull(
                    resolved.Root, target);
                if (relativePath is null ||
                    !_read.IsAllowed(relativePath, isDirectory: false) ||
                    !seen.Add(target))
                {
                    continue;
                }
                files.Add(target);
            }
            return files;
        }

        private bool IsAllowedRead(string root, string path, bool isDirectory)
        {
            var target = _inner.ResolvePath(path);
            var relativePath = GetRelativePathOrNull(root, target);
            return relativePath is not null &&
                   _read.IsAllowed(relativePath, isDirectory);
        }

        private (string FullPath, string RelativePath, string Root) Resolve(
            string path)
        {
            if (string.IsNullOrWhiteSpace(_workspace) ||
                !Path.IsPathFullyQualified(_workspace))
            {
                throw new InvalidOperationException(
                    "The session workspace must be an absolute path before " +
                    "accessing the filesystem.");
            }

            var root = _inner.ResolvePath(_workspace);
            var fullPath = _inner.ResolvePath(path);
            var relativePath = GetRelativePathOrNull(root, fullPath)
                ?? throw new UnauthorizedAccessException(
                    $"Path '{path}' is outside the session workspace.");
            return (fullPath, relativePath, root);
        }

        private static string? GetRelativePathOrNull(
            string root, string fullPath)
        {
            var relativePath = Path.GetRelativePath(root, fullPath);
            if (relativePath == ".." ||
                relativePath.StartsWith(
                    ".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(relativePath))
            {
                return null;
            }
            return relativePath.Replace('\\', '/');
        }

        private static void EnsureAllowed(AccessRule rule, string relativePath,
            string fullPath, bool isDirectory)
        {
            if (!rule.IsAllowed(relativePath, isDirectory))
            {
                throw new UnauthorizedAccessException(
                    $"Filesystem access to '{fullPath}' is not allowed.");
            }
        }

        private sealed class AccessRule
        {
            private readonly Matcher? _whitelist;
            private readonly Matcher? _blacklist;

            public AccessRule(FileSystemAccessConfig? config)
            {
                if (config is null)
                {
                    throw new InvalidOperationException(
                        "The filesystem access configuration must not be null.");
                }
                _whitelist = CreateMatcher(config.Whitelist);
                _blacklist = CreateMatcher(config.Blacklist);
            }

            public bool IsAllowed(string relativePath, bool isDirectory)
            {
                if (_blacklist is not null &&
                    Matches(_blacklist, relativePath, isDirectory))
                {
                    return false;
                }
                if (isDirectory || _whitelist is null)
                {
                    return true;
                }
                return Matches(_whitelist, relativePath, isDirectory);
            }

            private static Matcher? CreateMatcher(List<string> patterns)
            {
                if (patterns is null)
                {
                    throw new InvalidOperationException(
                        "A filesystem pattern list must not be null.");
                }
                if (patterns.Count == 0)
                {
                    return null;
                }
                var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
                foreach (var pattern in patterns)
                {
                    matcher.AddInclude(pattern);
                }
                return matcher;
            }

            private static bool Matches(Matcher matcher, string relativePath,
                bool isDirectory)
            {
                if (matcher.Match(relativePath).HasMatches)
                {
                    return true;
                }
                return isDirectory && relativePath != "." &&
                       matcher.Match(relativePath.TrimEnd('/') + "/").HasMatches;
            }
        }
    }
}
