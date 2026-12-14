using System.Text;

namespace NbnStock.Core.Services;

// For Google, AccountId is the stable subject from the validated identity, never the display email.
public sealed record SecretKey
{
    public EmailProvider Provider { get; }
    public string AccountId { get; }

    public string ClientId { get; }
    public string Purpose { get; }
    public string EnvironmentId { get; }

    public SecretKey(EmailProvider provider, string accountId, string clientId, string purpose, string environmentId)
    {
        if (!Enum.IsDefined(provider)) throw new ArgumentOutOfRangeException(nameof(provider));
        Provider = provider;
        AccountId = Identifier(accountId);
        ClientId = Identifier(clientId);
        Purpose = Identifier(purpose);
        EnvironmentId = Identifier(environmentId);
    }

    private static string Identifier(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        SecretContent.Validate(value);
        return value;
    }

    public override string ToString() => Provider.ToString();
}

public static class SecretContent
{
    public const int MaxBytes = 4 * 1024;
    private static readonly UTF8Encoding Strict = new(false, true);

    public static void Validate(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        try
        {
            if (!value.Contains('\0') && Strict.GetByteCount(value) <= MaxBytes) return;
        }
        catch (EncoderFallbackException) { /* Do not include input in the exception. */ }
        throw new ArgumentException("Credentials must be valid Unicode without NUL and at most 4 KiB in UTF-8.");
    }
}

public enum SecretPersistence { SessionOnly, Persistent }
public enum SecretStoreFailure { Unavailable, Locked, Unsupported, Indeterminate }

public sealed class SecretStoreException(SecretStoreFailure reason)
    : Exception($"Credential store is {reason}. Check the system keyring or explicitly choose session-only access.")
{
    public SecretStoreFailure Reason { get; } = reason;
}

public interface ISecretStore
{
    SecretPersistence Persistence { get; }
    // Null means no entry. An inaccessible store must throw SecretStoreException.
    Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken = default);
    Task SetAsync(SecretKey key, string secret, CancellationToken cancellationToken = default);
    Task RemoveAsync(SecretKey key, CancellationToken cancellationToken = default);
}
