using System.Security.Cryptography;
using System.Text;

namespace Mochi.Frontend.Services;

/// <summary>Encrypts the saved API key for the current Windows user with DPAPI.</summary>
public static class ApiKeyProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Mochi.Frontend.DeepSeekApiKey.v1");

    public static string Protect(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return "";
        }

        var protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(apiKey.Trim()), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    public static string Unprotect(string protectedApiKey)
    {
        if (string.IsNullOrWhiteSpace(protectedApiKey))
        {
            return "";
        }

        var plainBytes = ProtectedData.Unprotect(
            Convert.FromBase64String(protectedApiKey), Entropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plainBytes);
    }
}
