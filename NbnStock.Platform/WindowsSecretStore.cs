using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using NbnStock.Core.Services;

namespace NbnStock.Platform;

[SupportedOSPlatform("windows")]
internal sealed class WindowsSecretStore : ISecretStore
{
    public SecretPersistence Persistence => SecretPersistence.Persistent;

    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken = default) =>
        ExecuteAsync(key, null, false, cancellationToken);

    public Task SetAsync(SecretKey key, string secret, CancellationToken cancellationToken = default)
    {
        SecretContent.Validate(secret);
        return ExecuteAsync(key, secret, false, cancellationToken);
    }

    public Task RemoveAsync(SecretKey key, CancellationToken cancellationToken = default) =>
        ExecuteAsync(key, null, true, cancellationToken);

    private static void CheckParent(DirectoryInfo parent, SecurityIdentifier user)
    {
        if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new UnauthorizedAccessException();
        var acl = parent.GetAccessControl();
        if (!user.Equals(acl.GetOwner(typeof(SecurityIdentifier)))) throw new UnauthorizedAccessException();
        const FileSystemRights changes = FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
            FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || (rule.FileSystemRights & changes) == 0 ||
                rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (!user.Equals(sid) && !sid.IsWellKnown(WellKnownSidType.LocalSystemSid) &&
                !sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
                throw new UnauthorizedAccessException();
        }
    }

    private static void RequirePrivate(FileSystemInfo item, SecurityIdentifier user)
    {
        if (File.GetAttributes(item.FullName).HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException();
        FileSystemSecurity acl = item is DirectoryInfo directory
            ? directory.GetAccessControl() : ((FileInfo)item).GetAccessControl();
        if (!user.Equals(acl.GetOwner(typeof(SecurityIdentifier))) ||
            (item is DirectoryInfo && !acl.AreAccessRulesProtected))
            throw new UnauthorizedAccessException();

        var allowed = false;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || !user.Equals(rule.IdentityReference))
                throw new UnauthorizedAccessException();
            if (!rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) &&
                (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                allowed = true;
        }
        if (!allowed) throw new UnauthorizedAccessException();
    }

    private static bool CheckDestination(string path, SecurityIdentifier user)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.Directory)) throw new UnauthorizedAccessException();
            RequirePrivate(new FileInfo(path), user);
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    private static async Task<string?> ExecuteAsync(SecretKey key, string? secret, bool remove, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root)) throw new SecretStoreException(SecretStoreFailure.Unavailable);
            var directory = new DirectoryInfo(Path.Combine(root, "NbnStockSuite", "Credentials"));
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new UnauthorizedAccessException();
            var acl = new DirectorySecurity();
            acl.SetOwner(user);
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
            var parent = Directory.CreateDirectory(directory.Parent!.FullName);
            CheckParent(parent, user);
            directory.Create(acl);
            RequirePrivate(directory, user); // Do not take over an existing insecure directory.

            var id = PlatformSecretStore.Identifier(key);
            var path = Path.Combine(directory.FullName, id + ".bin");
            var entropy = Encoding.ASCII.GetBytes(id);
            token.ThrowIfCancellationRequested();
            if (!CheckDestination(path, user) && secret is null) return null;
            if (remove)
            {
                File.Delete(path);
                return null;
            }

            if (secret is null)
            {
                byte[] ciphertext;
                try { ciphertext = await File.ReadAllBytesAsync(path, token); }
                catch (FileNotFoundException) { return null; }
                var bytes = ProtectedData.Unprotect(ciphertext, entropy, DataProtectionScope.CurrentUser);
                try
                {
                    var value = new UTF8Encoding(false, true).GetString(bytes);
                    SecretContent.Validate(value);
                    return value;
                }
                catch (ArgumentException) { throw new SecretStoreException(SecretStoreFailure.Indeterminate); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }

            var plaintext = Encoding.UTF8.GetBytes(secret);
            byte[] encrypted;
            try { encrypted = ProtectedData.Protect(plaintext, entropy, DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }

            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                try
                {
                    await stream.WriteAsync(encrypted, token);
                    stream.Flush(true);
                }
                catch
                {
                    try { await stream.DisposeAsync(); }
                    catch (Exception) { /* Keep the write failure or cancellation. */ }
                    throw;
                }
                await stream.DisposeAsync();
                RequirePrivate(new FileInfo(temp), user);
                CheckDestination(path, user);
                token.ThrowIfCancellationRequested();
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                try { File.Delete(temp); }
                catch (Exception) { /* Preserve the original failure. The temporary file contains only ciphertext. */ }
                throw;
            }
            return null;
        }
        catch (UnauthorizedAccessException) { throw new SecretStoreException(SecretStoreFailure.Locked); }
        catch (Exception ex) when (ex is IOException or CryptographicException or System.Security.SecurityException)
        {
            throw new SecretStoreException(SecretStoreFailure.Unavailable);
        }
    }
}
