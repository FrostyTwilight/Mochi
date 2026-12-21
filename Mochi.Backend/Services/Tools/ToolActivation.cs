namespace Mochi.Backend.Services.Tools
{
    internal sealed class ToolActivation
    {
        private readonly Lock _gate = new();
        private readonly HashSet<string> _enabled = new(StringComparer.Ordinal);

        public bool IsEnabled(string name)
        {
            lock (_gate)
            {
                return _enabled.Contains(name);
            }
        }

        public void SetEnabled(string[] names, bool enabled)
        {
            lock (_gate)
            {
                foreach (var name in names)
                {
                    if (enabled)
                    {
                        _enabled.Add(name);
                    }
                    else
                    {
                        _enabled.Remove(name);
                    }
                }
            }
        }
    }
}
