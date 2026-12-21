using Microsoft.Extensions.FileSystemGlobbing;
using Mochi.Backend.Abstractions;
using Mochi.Protocol.Backend;

namespace Mochi.Backend.Services.Tools
{
    internal sealed class AccessControlledFileSystem : IFileSystem
    {
        private readonly IFileSystem _inner;
        private readonly AccessRule _read;
        private readonly AccessRule _write;

        public AccessControlledFileSystem(IFileSystem inner,
            FileSystemConfig? config)
        {
            _inner = inner;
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
            return _inner.FileExists(_inner.ResolvePath(path));
        }

        public bool DirectoryExists(string path)
        {
            return _inner.DirectoryExists(_inner.ResolvePath(path));
        }

        public Stream OpenRead(string path)
        {
            var target = _inner.ResolvePath(path);
            EnsureAllowed(_read, target, isDirectory: false);
            return _inner.OpenRead(target);
        }

        public Stream OpenWrite(string path)
        {
            var target = _inner.ResolvePath(path);
            EnsureAllowed(_write, target, isDirectory: false);
            return _inner.OpenWrite(target);
        }

        public string ResolvePath(string path)
        {
            return _inner.ResolvePath(path);
        }

        public string ResolvePath(string path, FileSystemAccess access)
        {
            var target = _inner.ResolvePath(path);
            EnsureAllowed(GetRule(access), target,
                _inner.DirectoryExists(target));
            return target;
        }

        public bool IsPathAllowed(string path, FileSystemAccess access)
        {
            var target = _inner.ResolvePath(path);
            return GetRule(access).IsAllowed(
                target, _inner.DirectoryExists(target));
        }

        public bool TryResolvePath(
            string path, FileSystemAccess access, out string fullPath)
        {
            var rule = GetRule(access);
            if (!_inner.TryResolvePath(path, access, out fullPath))
            {
                fullPath = "";
                return false;
            }
            if (!rule.IsAllowed(fullPath, _inner.DirectoryExists(fullPath)))
            {
                fullPath = "";
                return false;
            }
            return true;
        }

        private AccessRule GetRule(FileSystemAccess access)
        {
            return access switch
            {
                FileSystemAccess.Read => _read,
                FileSystemAccess.Write => _write,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(access), access, "Unknown filesystem access.")
            };
        }

        public IReadOnlyList<FileSystemEntry> ListDirectory(string path)
        {
            var target = _inner.ResolvePath(path);
            EnsureAllowed(_read, target, isDirectory: true);
            return [.. _inner.ListDirectory(target)
                .Where(entry => IsAllowedRead(
                    Path.Combine(target, entry.Name), entry.IsDirectory))];
        }

        public IEnumerable<string> EnumerateFiles(string path)
        {
            var target = _inner.ResolvePath(path);
            EnsureAllowed(_read, target, isDirectory: true);

            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in _inner.EnumerateFiles(target))
            {
                var resolved = _inner.ResolvePath(file);
                if (_read.IsAllowed(resolved, isDirectory: false) &&
                    seen.Add(resolved))
                {
                    files.Add(resolved);
                }
            }
            return files;
        }

        private bool IsAllowedRead(string path, bool isDirectory)
        {
            return _read.IsAllowed(
                _inner.ResolvePath(path), isDirectory);
        }

        private static void EnsureAllowed(AccessRule rule, string path,
            bool isDirectory)
        {
            if (!rule.IsAllowed(path, isDirectory))
            {
                throw new UnauthorizedAccessException(
                    $"Filesystem access to '{path}' is not allowed.");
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

            public bool IsAllowed(string path, bool isDirectory)
            {
                if (_blacklist is not null &&
                    Matches(_blacklist, path, isDirectory))
                {
                    return false;
                }
                return _whitelist is null ||
                       Matches(_whitelist, path, isDirectory);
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
                    if (string.IsNullOrWhiteSpace(pattern))
                    {
                        throw new InvalidOperationException(
                            "A filesystem glob pattern must not be empty.");
                    }
                    matcher.AddInclude(NormalizePattern(pattern));
                }
                return matcher;
            }

            private static string NormalizePattern(string pattern)
            {
                var normalized = pattern.Replace('\\', '/');
                var rooted = NormalizeRooted(normalized);
                if (rooted is not null)
                {
                    return rooted;
                }
                return normalized == "**" ||
                       normalized.StartsWith("**/", StringComparison.Ordinal)
                    ? normalized
                    : "**/" + normalized;
            }

            private static bool Matches(Matcher matcher, string path,
                bool isDirectory)
            {
                var normalized = NormalizeMatcherPath(path);
                if (matcher.Match(normalized).HasMatches)
                {
                    return true;
                }
                return isDirectory && normalized != "." &&
                       matcher.Match(normalized.TrimEnd('/') + "/").HasMatches;
            }

            private static string NormalizeMatcherPath(string path)
            {
                var normalized = path.Replace('\\', '/');
                return NormalizeRooted(normalized)
                    ?? normalized.TrimStart('/');
            }

            private static string? NormalizeRooted(string normalized)
            {
                if (normalized.StartsWith("//", StringComparison.Ordinal))
                {
                    return "_unc/" + normalized[2..].Trim('/');
                }
                if (normalized.Length >= 3 &&
                    char.IsLetter(normalized[0]) &&
                    normalized[1] == ':' &&
                    normalized[2] == '/')
                {
                    return char.ToUpperInvariant(normalized[0]) + "/" +
                           normalized[3..].Trim('/');
                }
                if (normalized.StartsWith('/'))
                {
                    return "_root/" + normalized.Trim('/');
                }
                return null;
            }
        }
    }
}
