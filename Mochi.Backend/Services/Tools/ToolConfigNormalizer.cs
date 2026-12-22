using Mochi.Protocol.Backend;

namespace Mochi.Backend.Services.Tools
{
    internal static class ToolConfigNormalizer
    {
        public static ToolConfig Normalize(ToolConfig request)
        {
            if (string.IsNullOrWhiteSpace(request.Assembly) ||
                !Path.IsPathFullyQualified(request.Assembly))
            {
                throw new ArgumentException(
                    "The tool assembly must be an absolute path.");
            }
            if (request.State is null)
            {
                throw new ArgumentException("The tool state must not be null.");
            }

            return new ToolConfig
            {
                Assembly = Path.GetFullPath(request.Assembly),
                State = request.State
            };
        }
    }
}
