using System.Security.Cryptography;
using System.Text;
using NbnStock.Core.Services;

namespace NbnStock.Platform;

public static class PlatformSecretStore
{
    // Only called when persistent sign-in is requested. No fallback or startup keyring access.
    public static ISecretStore Create()
    {
        if (OperatingSystem.IsWindows()) return new WindowsSecretStore();
        if (OperatingSystem.IsLinux()) return new LinuxSecretStore();
        throw new SecretStoreException(SecretStoreFailure.Unsupported);
    }

    // A fixed-length lookup identifier keeps account data out of paths and process arguments.
    internal static string Identifier(SecretKey key)
    {
        // Version 2. All fields forbid NUL, so delimiters cannot be confused with field data.
        var fields = new[] { "v2", key.Provider.ToString(), key.AccountId, key.ClientId, key.Purpose, key.EnvironmentId };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(char.MinValue, fields))));
    }
}
