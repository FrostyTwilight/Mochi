using Mochi.Protocol.Backend;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mochi.Client.Sessions
{
    internal static class SessionIdentity
    {
        public static string NormalizeSessionId(string sessionId)
        {
            return Guid.Parse(sessionId).ToString("N");
        }

        public static string GetProfileKey(BackendProfile profile)
        {
            var identity = JsonSerializer.Serialize(new
            {
                BackendExecutablePath = Path.GetFullPath(profile.BackendExecutablePath),
                WorkingDirectory = Path.GetFullPath(profile.WorkingDirectory),
                profile.Config,
                ApiKey = profile.ApiKey ?? Environment.GetEnvironmentVariable(
                    BackendProtocol.ApiKeyEnvironmentVariable) ?? ""
            });
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        }
    }
}
