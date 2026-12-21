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
            if (string.IsNullOrWhiteSpace(request.Sha))
            {
                throw new ArgumentException("The tool assembly SHA-256 is required.");
            }
            if (string.IsNullOrWhiteSpace(request.FullName))
            {
                throw new ArgumentException("The tool full name is required.");
            }
            if (request.State is null)
            {
                throw new ArgumentException("The tool state must not be null.");
            }

            return new ToolConfig
            {
                Assembly = Path.GetFullPath(request.Assembly),
                Sha = request.Sha,
                FullName = request.FullName,
                State = request.State
            };
        }
    }
}
