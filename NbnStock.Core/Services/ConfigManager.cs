using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NbnStock.Core.Services;

public sealed class EmailSettingsException : Exception
{
    internal EmailSettingsException(string message) : base(message) { }
}

public static class ConfigManager
{
    private static string ConfigFilePath
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.Create);
            if (string.IsNullOrEmpty(root)) throw new IOException("Local application data is unavailable.");
            return Path.Combine(root, "NbnStockSuite", "emailsettings.json");
        }
    }

    // Only the protected custom IMAP password may be written. Nullable fields detect missing legacy values.
    private sealed record Settings(EmailProvider? ProviderType, string? ImapServer, int? Port, bool? UseSsl,
        string? Username, string? AccountId, string? Password);

    public static void SaveEmailConfig(EmailConfig config, ICredentialVault vault) =>
        SaveEmailConfig(config, vault, ConfigFilePath);

    // Only after an explicit user decision to discard an unreadable configuration.
    public static void ReplaceUnreadableSettings(EmailConfig config, ICredentialVault vault) =>
        SaveEmailConfig(config, vault, ConfigFilePath, recover: true);

    internal static void SaveEmailConfig(EmailConfig config, ICredentialVault vault, string path,
        Action<string, string>? replace = null, bool recover = false)
    {
        path = Path.GetFullPath(path);
        using var coordination = Acquire(path);
        try
        {
            var existing = Read(path, vault, migrate: false);
            if (recover && existing != null)
                throw new IOException("Settings have changed. Reopen email settings.");
        }
        catch (EmailSettingsException) when (recover)
        {
            // The existing file still needs recovery. Never bypass I/O or lock failures.
        }

        var settings = new Settings(config.ProviderType, config.ImapServer, config.Port, config.UseSsl,
            config.Username, config.AccountId, null);
        Validate(settings);
        if (config.ProviderType == EmailProvider.CustomImap && !string.IsNullOrEmpty(config.Password))
        {
            var encrypted = vault.Encrypt(config.Password);
            if (string.IsNullOrEmpty(encrypted) || encrypted == config.Password)
                throw new EmailSettingsException("The IMAP password could not be protected. Check the credential vault.");
            settings = settings with { Password = encrypted };
        }
        Write(path, settings, replace);
    }

    public static EmailConfig? LoadEmailConfig(ICredentialVault vault) => LoadEmailConfig(vault, ConfigFilePath);

    internal static EmailConfig? LoadEmailConfig(ICredentialVault vault, string path)
    {
        path = Path.GetFullPath(path);
        using var coordination = Acquire(path);
        return Read(path, vault, migrate: true);
    }

    // A persistent sibling avoids aliasing across processes and unlink/recreate races.
    // Closing the handle (including on process death) releases the OS lock.
    private static FileStream Acquire(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (timer.ElapsedMilliseconds >= 1500)
                    throw new IOException("Email settings are busy or inaccessible. Close other settings windows and retry.");
                Thread.Sleep(25);
            }
        }
    }

    private static EmailConfig? Read(string path, ICredentialVault vault, bool migrate)
    {
        Settings settings;
        bool legacy;
        try
        {
            var bytes = File.ReadAllBytes(path);
            int skip = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            using var document = JsonDocument.Parse(bytes.AsMemory(skip));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            legacy = false;
            foreach (var field in root.EnumerateObject())
            {
                var name = field.Name;
                var canonical = name.Replace("_", "").ToLowerInvariant();
                if (canonical is "accesstoken" or "refreshtoken")
                {
                    legacy = true;
                    name = canonical;
                }
                if (!fields.Add(name)) throw new JsonException();
            }
            settings = root.Deserialize<Settings>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new JsonException();
        }
        catch (FileNotFoundException) { return null; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new EmailSettingsException("Invalid or duplicate email settings. Restore a valid copy or re-enter the settings.");
        }

        Validate(settings);
        if (settings.ProviderType != EmailProvider.CustomImap)
            settings = settings with { Password = null };

        var password = "";
        if (!string.IsNullOrEmpty(settings.Password))
        {
            try
            {
                password = vault.Decrypt(settings.Password);
                if (string.IsNullOrEmpty(password) || password == settings.Password) throw new CryptographicException();
            }
            catch (FormatException)
            {
                throw new EmailSettingsException("Invalid protected IMAP password format. Restore settings or replace the password.");
            }
            catch (Exception ex) when (ex is CryptographicException or SecretStoreException or UnauthorizedAccessException)
            {
                throw new EmailSettingsException("Cannot decrypt the IMAP password. Use the original Windows profile or replace the password.");
            }
        }

        if (legacy && migrate) Write(path, settings);
        return new EmailConfig
        {
            ProviderType = settings.ProviderType!.Value, ImapServer = settings.ImapServer ?? "",
            Port = settings.Port ?? 0, UseSsl = settings.UseSsl ?? false, Username = settings.Username!,
            AccountId = settings.AccountId, Password = password
        };
    }

    private static void Validate(Settings settings)
    {
        if (settings.ProviderType is not { } provider || !Enum.IsDefined(provider) ||
            string.IsNullOrWhiteSpace(settings.Username) || settings.Username.Any(char.IsControl))
            throw new EmailSettingsException("Select a supported provider and enter a valid username.");

        if (provider == EmailProvider.GoogleWorkspace) return; // No IMAP connection for the future Gmail API.
        if (settings.UseSsl is null || settings.Port is null or < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(settings.ImapServer) ||
            settings.ImapServer.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            Uri.CheckHostName(settings.ImapServer) == UriHostNameType.Unknown)
            throw new EmailSettingsException("Check the IMAP host, port (1–65535) and explicit TLS setting.");
    }

    private static void Write(string path, Settings settings, Action<string, string>? replace = null)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var stream = new FileStream(temporary, options);
        try
        {
            using (stream)
            {
                JsonSerializer.Serialize(stream, settings, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            if (replace is null) File.Move(temporary, path, overwrite: true);
            else replace(temporary, path);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception)
            {
                try { Trace.TraceWarning("Could not remove temporary email settings."); }
                catch (Exception) { /* Do not replace the original failure. */ }
            }
            throw;
        }
    }
}
