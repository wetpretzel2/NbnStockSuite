namespace NbnStock.Core.Services;

/// <summary>Explicit opt-in only. Dispose at sign-out or session end to drop all references.</summary>
public sealed class SessionSecretStore : ISecretStore, IDisposable
{
    private readonly Dictionary<SecretKey, string> _entries = new();
    private bool _disposed;
    public SecretPersistence Persistence => SecretPersistence.SessionOnly;

    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken = default)
    {
        lock (_entries)
        {
            CheckSession(cancellationToken);
            return Task.FromResult(_entries.GetValueOrDefault(key));
        }
    }

    public Task SetAsync(SecretKey key, string secret, CancellationToken cancellationToken = default)
    {
        lock (_entries)
        {
            CheckSession(cancellationToken);
            SecretContent.Validate(secret);
            _entries[key] = secret;
            return Task.CompletedTask;
        }
    }

    public Task RemoveAsync(SecretKey key, CancellationToken cancellationToken = default)
    {
        lock (_entries)
        {
            CheckSession(cancellationToken);
            _entries.Remove(key);
            return Task.CompletedTask;
        }
    }

    private void CheckSession(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        lock (_entries)
        {
            _entries.Clear();
            _disposed = true;
        }
    }
}
