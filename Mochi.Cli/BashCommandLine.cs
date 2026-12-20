using System.Text;

namespace Mochi.Cli
{
    /// <summary>
    /// Splits one command line using shell-style quoting and escaping. It does
    /// not expand variables, globs, or command substitutions.
    /// </summary>
    public static class BashCommandLine
    {
        public static string[] Parse(string commandLine)
        {
            var args = new List<string>();
            var current = new StringBuilder();
            var tokenStarted = false;
            var singleQuoted = false;
            var doubleQuoted = false;

            for (var i = 0; i < commandLine.Length; i++)
            {
                var c = commandLine[i];
                if (singleQuoted)
                {
                    if (c == '\'')
                    {
                        singleQuoted = false;
                    }
                    else
                    {
                        current.Append(c);
                    }
                    continue;
                }

                if (doubleQuoted)
                {
                    if (c == '"')
                    {
                        doubleQuoted = false;
                    }
                    else if (c == '\\' && i + 1 < commandLine.Length)
                    {
                        var next = commandLine[++i];
                        if (next == '\n')
                        {
                            continue;
                        }
                        if (next == '\r' && i + 1 < commandLine.Length &&
                            commandLine[i + 1] == '\n')
                        {
                            i++;
                            continue;
                        }
                        if (next is '$' or '`' or '"' or '\\')
                        {
                            current.Append(next);
                        }
                        else
                        {
                            current.Append(c);
                            current.Append(next);
                        }
                    }
                    else
                    {
                        current.Append(c);
                    }
                    continue;
                }

                if (char.IsWhiteSpace(c))
                {
                    Flush();
                    continue;
                }

                if (c == '#' && !tokenStarted)
                {
                    break;
                }

                switch (c)
                {
                    case '\'':
                        singleQuoted = true;
                        tokenStarted = true;
                        break;
                    case '"':
                        doubleQuoted = true;
                        tokenStarted = true;
                        break;
                    case '\\':
                        if (i + 1 == commandLine.Length)
                        {
                            throw new FormatException("Trailing backslash.");
                        }
                        var next = commandLine[++i];
                        if (next == '\n')
                        {
                            continue;
                        }
                        if (next == '\r' && i + 1 < commandLine.Length &&
                            commandLine[i + 1] == '\n')
                        {
                            i++;
                            continue;
                        }
                        current.Append(next);
                        tokenStarted = true;
                        break;
                    default:
                        current.Append(c);
                        tokenStarted = true;
                        break;
                }
            }

            if (singleQuoted)
            {
                throw new FormatException("Unclosed single quote.");
            }
            if (doubleQuoted)
            {
                throw new FormatException("Unclosed double quote.");
            }

            Flush();
            return args.ToArray();

            void Flush()
            {
                if (!tokenStarted)
                {
                    return;
                }
                args.Add(current.ToString());
                current.Clear();
                tokenStarted = false;
            }
        }
    }
}
