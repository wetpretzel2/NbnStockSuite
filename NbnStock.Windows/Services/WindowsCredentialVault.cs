using System.Security.Cryptography;
using System.Text;
using NbnStock.Core.Services;

namespace NbnStock.Windows.Services;

public class WindowsCredentialVault : ICredentialVault
{
    public string Encrypt(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return plainText;
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        try
        {
            return Convert.ToBase64String(ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser));
        }
        finally { CryptographicOperations.ZeroMemory(plainBytes); }
    }

    public string Decrypt(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return cipherText;
        var encryptedBytes = Convert.FromBase64String(cipherText);
        var plainBytes = ProtectedData.Unprotect(encryptedBytes, null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(plainBytes); }
        finally { CryptographicOperations.ZeroMemory(plainBytes); }
    }
}
