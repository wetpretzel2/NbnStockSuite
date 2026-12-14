using System.Text.Json;
using NbnStock.Core.Services;
using NbnStock.Platform;

internal static class CredentialTests
{
    private static readonly SecretKey Google = new(EmailProvider.GoogleWorkspace, "fixture-subject-1", "client", "refresh", "test");
    private static readonly SecretKey Other = new(EmailProvider.GoogleWorkspace, "fixture-subject-2", "client", "refresh", "test");
    private static readonly SecretKey Microsoft = new(EmailProvider.Microsoft365, "fixture-subject-1", "client", "refresh", "test");

    public static async Task RunAsync()
    {
        SettingsCase("Runtime credentials excluded from direct serialization", (path, vault) =>
        {
            var json = JsonSerializer.Serialize(Config());
            Check(!json.Contains("Password"));
            CheckSanitized(json);
        });

        SettingsCase("Microsoft settings exclude access and refresh tokens", (path, vault) =>
        {
            var config = Config();
            ConfigManager.SaveEmailConfig(config, vault, path);
            CheckSanitized(File.ReadAllText(path));
            var loaded = ConfigManager.LoadEmailConfig(vault, path)!;
            Check(loaded.ProviderType == EmailProvider.Microsoft365 && loaded.Password == "");
            Check(loaded.AccessToken == "" && loaded.RefreshToken == "" && vault.Calls == 0);
        });

        SettingsCase("Legacy plaintext tokens removed on first read without vault import", (path, vault) =>
        {
            File.WriteAllText(path, """
                {"ProviderType":1,"ImapServer":"imap.invalid","Username":"fixture@example.invalid",
                 "Port":993,"UseSsl":true,"Password":"old-placeholder",
                 "AccessToken":"synthetic-access","refresh_token":"synthetic-refresh"}
                """);
            Check(File.ReadAllText(path).Contains("synthetic-access"));
            var loaded = ConfigManager.LoadEmailConfig(vault, path)!;
            Check(loaded.Username == "fixture@example.invalid" && loaded.ImapServer == "imap.invalid" &&
                  loaded.Port == 993 && loaded.UseSsl && loaded.AccessToken == "" && loaded.RefreshToken == "");
            var migrated = File.ReadAllText(path);
            CheckSanitized(migrated);
            Check(!migrated.Contains("old-placeholder") && vault.Calls == 0);
            ConfigManager.LoadEmailConfig(vault, path);
            Check(File.ReadAllText(path) == migrated);
        });

        SettingsCase("Legacy custom IMAP ciphertext survives token removal", (path, vault) =>
        {
            File.WriteAllText(path, """
                {"ProviderType":0,"ImapServer":"imap.invalid","Port":993,"UseSsl":true,
                 "Username":"imap-user","Password":"vault-fixture","AccessToken":null}
                """);
            var loaded = ConfigManager.LoadEmailConfig(vault, path)!;
            Check(loaded.Password == "synthetic-password" && loaded.Username == "imap-user");
            Check(File.ReadAllText(path).Contains("vault-fixture"));
            CheckSanitized(File.ReadAllText(path));
        });

        SettingsCase("Custom IMAP protects the exact password", (path, vault) =>
        {
            var config = Config();
            config.ProviderType = EmailProvider.CustomImap;
            ConfigManager.SaveEmailConfig(config, vault, path);
            CheckSanitized(File.ReadAllText(path));
            Check(ConfigManager.LoadEmailConfig(vault, path)!.Password == config.Password);
        });

        SettingsCase("Stable account identity survives address change", (path, vault) =>
        {
            var config = Config();
            config.ProviderType = Google.Provider;
            config.AccountId = Google.AccountId;
            config.Username = "renamed@example.invalid";
            ConfigManager.SaveEmailConfig(config, vault, path);
            var loaded = ConfigManager.LoadEmailConfig(vault, path)!;
            Check(new SecretKey(loaded.ProviderType, loaded.AccountId!, "client", "refresh", "test") == Google);
            Check(loaded.Username == config.Username && vault.Calls == 0);
            CheckSanitized(File.ReadAllText(path));
        });

        SettingsCase("Failed atomic replacement preserves original settings and removes temporary file", (path, vault) =>
        {
            ConfigManager.SaveEmailConfig(Config(), vault, path);
            var before = File.ReadAllText(path);
            var changed = Config();
            changed.Username = "changed@example.invalid";
            try
            {
                ConfigManager.SaveEmailConfig(changed, vault, path, (temporary, _) =>
                {
                    CheckSanitized(File.ReadAllText(temporary));
                    throw new IOException("Synthetic replace failure");
                });
                throw new Exception("Expected replacement failure");
            }
            catch (IOException ex) when (ex.Message == "Synthetic replace failure") { }
            Check(File.ReadAllText(path) == before && Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Length == 0);
        });

        SettingsCase("Vault failure cannot overwrite valid settings with plaintext", (path, vault) =>
        {
            ConfigManager.SaveEmailConfig(Config(), vault, path);
            var before = File.ReadAllText(path);
            var config = Config();
            config.ProviderType = EmailProvider.CustomImap;
            vault.Fail = true;
            try
            {
                ConfigManager.SaveEmailConfig(config, vault, path);
                throw new Exception("Expected vault failure");
            }
            catch (SecretStoreException) { }
            Check(File.ReadAllText(path) == before);
            CheckSanitized(before);
        });

        SettingsCase("Direct legacy deserialization cannot restore runtime credentials", (_, _) =>
        {
            var loaded = JsonSerializer.Deserialize<EmailConfig>("""
                {"AccessToken":"synthetic-access","RefreshToken":"synthetic-refresh","Password":"synthetic-password"}
                """)!;
            Check(loaded.Password == "" && loaded.RefreshToken == "" && loaded.AccessToken == "");
        });

        foreach (var failure in new[] { SecretStoreFailure.Locked, SecretStoreFailure.Unavailable })
        {
            ISecretStore persistent = new FailedStore(failure);
            Check(persistent.Persistence == SecretPersistence.Persistent);
            var directory = Directory.CreateTempSubdirectory("nbn-store-");
            try
            {
                var path = Path.Combine(directory.FullName, "emailsettings.json");
                var config = Config();
                config.ProviderType = Google.Provider;
                config.AccountId = Google.AccountId;
                ConfigManager.SaveEmailConfig(config, new FakeVault(), path);
                var before = File.ReadAllText(path);
                try
                {
                    await persistent.SetAsync(Google, config.RefreshToken);
                    throw new Exception("Expected explicit store failure");
                }
                catch (SecretStoreException ex) when (ex.Reason == failure)
                {
                    Check(!ex.ToString().Contains(config.RefreshToken));
                }
                Check(File.ReadAllText(path) == before && directory.GetFiles().All(f => f.FullName == path || f.FullName == path + ".lock"));
                CheckSanitized(before);
            }
            finally { directory.Delete(true); }
            using var session = new SessionSecretStore();
            Check(session.Persistence == SecretPersistence.SessionOnly && await session.GetAsync(Google) == null);
            await session.SetAsync(Google, "synthetic-refresh");
            Check(await session.GetAsync(Google) == "synthetic-refresh");
            Console.WriteLine($"PASS {failure} fake store requires explicit session selection");
        }

        using var memory = new SessionSecretStore();
        await CheckStoreAsync(memory);
        memory.Dispose();
        try
        {
            await memory.GetAsync(Google);
            throw new Exception("Disposed session was usable");
        }
        catch (ObjectDisposedException) { }
        using var next = new SessionSecretStore();
        Check(await next.GetAsync(Google) == null);
        Console.WriteLine("PASS Session credentials unavailable after disposal");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await next.SetAsync(Google, "synthetic-refresh", cancelled.Token);
            throw new Exception("Ignored cancellation");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled.Token) { }
        Check(await next.GetAsync(Google) == null);
        Console.WriteLine("PASS Cancelled store write has no effect");

        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            Check(PlatformSecretStore.Create().Persistence == SecretPersistence.Persistent);
            Console.WriteLine("PASS Platform selection never silently downgrades to memory");
        }
    }

    internal static async Task CheckStoreAsync(ISecretStore store)
    {
        await store.SetAsync(Google, "synthetic-refresh");
        await store.SetAsync(Microsoft, "synthetic-other-provider");
        Check(await store.GetAsync(Google) == "synthetic-refresh");
        Console.WriteLine("PASS Credential provider isolation");
        await store.SetAsync(Other, "synthetic-other-account");
        Check(await store.GetAsync(Google) == "synthetic-refresh");
        Console.WriteLine("PASS Credential account isolation");
        await store.SetAsync(Google, "synthetic-replacement");
        Check(await store.GetAsync(Google) == "synthetic-replacement");
        Console.WriteLine("PASS Credential replacement");
        await store.RemoveAsync(Other);
        Check(await store.GetAsync(Other) == null && await store.GetAsync(Microsoft) == "synthetic-other-provider");
        Console.WriteLine("PASS Credential removal");
    }

    private static EmailConfig Config() => new()
    {
        ProviderType = EmailProvider.Microsoft365,
        Username = "fixture@example.invalid", ImapServer = "imap.invalid", Port = 993, UseSsl = true,
        Password = "synthetic-password", AccessToken = "synthetic-access", RefreshToken = "synthetic-refresh"
    };

    private static void CheckSanitized(string json)
    {
        Check(!json.Contains("synthetic-") && !json.Contains("token", StringComparison.OrdinalIgnoreCase));
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new Exception("Credential contract failed");
    }

    private static void SettingsCase(string name, Action<string, FakeVault> test)
    {
        var directory = Directory.CreateTempSubdirectory("nbn-settings-");
        try
        {
            test(Path.Combine(directory.FullName, "emailsettings.json"), new FakeVault());
            Console.WriteLine("PASS " + name);
        }
        finally { directory.Delete(true); }
    }

    private sealed class FakeVault : ICredentialVault
    {
        public int Calls { get; private set; }
        public bool Fail { get; set; }

        public string Encrypt(string plainText)
        {
            Calls++;
            if (Fail) throw new SecretStoreException(SecretStoreFailure.Unavailable);
            Check(plainText == "synthetic-password");
            return "vault-fixture";
        }

        public string Decrypt(string cipherText)
        {
            Calls++;
            Check(cipherText == "vault-fixture");
            return "synthetic-password";
        }
    }

    private sealed class FailedStore(SecretStoreFailure reason) : ISecretStore
    {
        public SecretPersistence Persistence => SecretPersistence.Persistent;
        public Task<string?> GetAsync(SecretKey key, CancellationToken token = default) =>
            throw new SecretStoreException(reason);
        public Task SetAsync(SecretKey key, string secret, CancellationToken token = default) =>
            throw new SecretStoreException(reason);
        public Task RemoveAsync(SecretKey key, CancellationToken token = default) =>
            throw new SecretStoreException(reason);
    }
}
