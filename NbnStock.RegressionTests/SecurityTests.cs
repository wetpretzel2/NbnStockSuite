using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NbnStock.Core.Services;
using NbnStock.Platform;

internal static class SecurityTests
{
    private const string Legacy = """
        {"ProviderType":0,"ImapServer":"imap.invalid","Port":993,"UseSsl":true,
         "Username":"old","Password":"protected","AccessToken":"synthetic-access"}
        """;

    private sealed class Vault : ICredentialVault
    {
        public Func<string, string> Read { get; init; } = _ => "  synthetic password  ";
        public bool ReturnPlaintext { get; init; }
        public string Encrypt(string plainText) => ReturnPlaintext ? plainText : "protected";
        public string Decrypt(string cipherText) => Read(cipherText);
    }

    private static EmailConfig NewConfig() => new()
    {
        ProviderType = EmailProvider.CustomImap, Username = "new", ImapServer = "imap.invalid",
        Port = 993, UseSsl = true, Password = "  synthetic password  "
    };

    internal static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("Security regression: " + name);
    }

    private static void Pass(string name) => Console.WriteLine("PASS " + name);

    private static T Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T failure) { return failure; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    public static async Task RunAsync()
    {
        var directory = Directory.CreateTempSubdirectory("nbn-security-");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            Settings(path);
            await CoordinationAsync(path);
            Check(!directory.GetFiles("*.tmp").Any(), "settings cleanup");
            KeysAndSession();
            if (OperatingSystem.IsLinux()) await LinuxStoreTests.RunAsync(directory.FullName);
        }
        finally { directory.Delete(true); }
    }

    private static void Settings(string path)
    {
        var vault = new Vault();
        foreach (var (name, json) in new (string, string)[]
        {
            ("missing provider", Legacy.Replace("\"ProviderType\":0,", "")),
            ("undefined provider", Legacy.Replace(":0,", ":99,")),
            ("missing username", Legacy.Replace("\"Username\":\"old\",", "")),
            ("invalid host", Legacy.Replace("imap.invalid", "https://imap.invalid/")),
            ("missing host", Legacy.Replace("\"ImapServer\":\"imap.invalid\",", "")),
            ("missing port", Legacy.Replace("\"Port\":993,", "")),
            ("zero port", Legacy.Replace("993", "0")),
            ("oversized port", Legacy.Replace("993", "65536")),
            ("missing TLS", Legacy.Replace("\"UseSsl\":true,", "")),
            ("ambiguous TLS", Legacy.Replace("true", "\"true\"")),
            ("duplicate provider", Legacy.Replace(":0,", ":0,\"providertype\":1,")),
            ("duplicate TLS", Legacy.Replace("true,", "true,\"USESSL\":false,")),
            ("duplicate password", Legacy.Replace("\"protected\"", "\"protected\",\"PASSWORD\":\"\"")),
            ("duplicate token", Legacy.Replace("\"synthetic-access\"", "\"synthetic-access\",\"access_token\":null")),
            ("malformed JSON", Legacy[..^1])
        })
        {
            File.WriteAllText(path, json);
            var error = Reject<EmailSettingsException>(() => ConfigManager.LoadEmailConfig(vault, path));
            Check(!error.ToString().Contains("synthetic-access") && File.ReadAllText(path) == json, name);
            Pass("Reject and preserve " + name);
        }

        File.WriteAllText(path, Legacy, new UTF8Encoding(true));
        var loaded = ConfigManager.LoadEmailConfig(vault, path)!;
        Check(loaded.Password == NewConfig().Password && !File.ReadAllText(path).Contains("synthetic-access"),
            "BOM settings");
        Pass("BOM migration preserves exact password whitespace");

        File.WriteAllText(path, Legacy.Replace("true", "false").Replace("\"protected\"", "\"\""));
        var blank = ConfigManager.LoadEmailConfig(new Vault { Read = _ => throw new Exception() }, path)!;
        Check(!blank.UseSsl && blank.Password == "", "empty password");
        Pass("Explicit STARTTLS and absent password remain distinct from vault failure");

        foreach (var (label, reason, read) in new (string, string, Func<string, string>)[]
        {
            ("Invalid ciphertext", "Invalid protected", _ => throw new FormatException("synthetic-access")),
            ("Inaccessible ciphertext", "Cannot decrypt", _ => throw new CryptographicException("synthetic-access")),
            ("Empty decryption result", "Cannot decrypt", _ => "")
        })
        {
            var broken = new Vault { Read = read };
            File.WriteAllText(path, Legacy);
            var error = Reject<EmailSettingsException>(() => ConfigManager.LoadEmailConfig(broken, path));
            Check(error.Message.Contains(reason) && !error.ToString().Contains("synthetic-access"), "sanitised failure");
            Reject<EmailSettingsException>(() => ConfigManager.SaveEmailConfig(NewConfig(), broken, path));
            Check(File.ReadAllText(path) == Legacy, "failed migration preserves credentials");
            ConfigManager.SaveEmailConfig(NewConfig(), broken, path, recover: true);
            Check(ConfigManager.LoadEmailConfig(vault, path)!.Username == "new", "explicit recovery");
            Pass(label + " prevents automatic replacement and permits explicit recovery");
        }

        File.WriteAllText(path, Legacy);
        Reject<EmailSettingsException>(() =>
            ConfigManager.SaveEmailConfig(NewConfig(), new Vault { ReturnPlaintext = true }, path));
        Check(File.ReadAllText(path) == Legacy, "plaintext guard");
        Pass("Plaintext-returning vault rejected before file replacement");

        // Replacing a name leaves an already-open reader on the old file. In-place copying does not.
        using var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        ConfigManager.SaveEmailConfig(NewConfig(), vault, path);
        using var reader = new StreamReader(original);
        Check(reader.ReadToEnd() == Legacy && ConfigManager.LoadEmailConfig(vault, path)!.Username == "new",
            "production atomic move");
        Pass("Production atomic replacement retains old file for an existing reader");
    }

    private static void KeysAndSession()
    {
        const EmailProvider google = EmailProvider.GoogleWorkspace;
        SecretKey[] keys =
        [
            new(google, "Case", "client", "refresh", "dev"),
            new(google, "case", "client", "refresh", "dev"),
            new(EmailProvider.Microsoft365, "Case", "client", "refresh", "dev"),
            new(google, "Case", "other", "refresh", "dev"),
            new(google, "Case", "client", "password", "dev"),
            new(google, "Case", "client", "refresh", "prod"),
            new(google, "a:b", "c", "refresh", "dev"),
            new(google, "a", "b:c", "refresh", "dev")
        ];
        Check(keys.Distinct().Count() == keys.Length &&
              keys.Select(PlatformSecretStore.Identifier).Distinct().Count() == keys.Length, "persistent isolation");
        Pass("Actual persistent and session key derivation isolates all identity fields");
        foreach (var bad in new[] { "\ud800", "\ud801", "a\0b" })
            Reject<ArgumentException>(() => new SecretKey(google, bad, "client", "refresh", "dev"));
        Pass("Malformed UTF-16 identifiers and ambiguous delimiters rejected");

        using var session = new SessionSecretStore();
        foreach (var value in new[] { "\ud800", "\0", "", new string('é', SecretContent.MaxBytes / 2 + 1) })
            Reject<ArgumentException>(() => session.SetAsync(keys[0], value).GetAwaiter().GetResult());
        session.SetAsync(keys[0], new string('é', SecretContent.MaxBytes / 2)).GetAwaiter().GetResult();
        Pass("Shared secret validation uses strict UTF-8 byte boundaries");
        var entries = (IDictionary)typeof(SessionSecretStore)
            .GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
        Check(entries.Count == 1, "populated memory store");
        session.Dispose();
        Check(entries.Count == 0, "dictionary references retained");
        Pass("Disposal actually clears session entries");
    }

    internal static ProcessStartInfo Child(string mode)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        // These disposable workers may be killed mid-operation. Avoid orphan CLR diagnostic pipes.
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        start.ArgumentList.Add(mode);
        return start;
    }

    private static async Task CoordinationAsync(string path)
    {
        var vault = new Vault();
        var childPath = Path.Combine(Path.GetDirectoryName(path)!, "migration.json");
        foreach (bool abandon in new[] { false, true })
        {
            File.WriteAllText(childPath, Legacy);
            var start = Child("--migration-child");
            start.RedirectStandardInput = start.RedirectStandardOutput = true;
            start.WorkingDirectory = Path.GetDirectoryName(path)!;
            using var child = System.Diagnostics.Process.Start(start)!;
            try
            {
                var signal = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Check(signal == "ready", "child ready");
                // The child has read the legacy snapshot and is blocked in Decrypt.
                if (abandon) child.Kill();
                else
                {
                    ConfigManager.SaveEmailConfig(NewConfig(), vault, path);
                    Reject<IOException>(() => ConfigManager.SaveEmailConfig(NewConfig(), vault, childPath));
                    Check(File.ReadAllText(childPath) == Legacy, "lock timeout modified settings");
                    Pass("Separate process holds migration lock through decryption without blocking other paths");
                    await child.StandardInput.WriteLineAsync("continue");
                }
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Check(abandon || child.ExitCode == 0, "child migration");
                ConfigManager.SaveEmailConfig(NewConfig(), vault, childPath);
                Check(ConfigManager.LoadEmailConfig(vault, childPath)!.Username == "new", "newer save lost");
                Pass(abandon ? "Process exit releases abandoned settings lock" :
                    "Successful cross-process retry survives legacy migration");
            }
            finally
            {
                if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
            }
        }

        File.WriteAllText(path, Legacy);
        using var reading = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var migration = Task.Run(() => ConfigManager.LoadEmailConfig(new Vault
        {
            Read = _ =>
            {
                reading.Set();
                if (!resume.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException();
                return "synthetic";
            }
        }, path));
        try
        {
            Check(reading.Wait(TimeSpan.FromSeconds(5)), "migration barrier");
            Reject<IOException>(() => ConfigManager.SaveEmailConfig(NewConfig(), vault, path));
        }
        finally { resume.Set(); }
        await migration;
        ConfigManager.SaveEmailConfig(NewConfig(), vault, path);
        Check(ConfigManager.LoadEmailConfig(vault, path)!.Username == "new", "thread retry");
        Pass("Same-process migration prevents a stale overwrite");
    }

    internal static async Task RunChildAsync(string[] args)
    {
        if (args[0] == "--migration-child")
        {
            var path = Path.GetFullPath("migration.json");
            Check(Path.GetFileName(Environment.CurrentDirectory).StartsWith("nbn-security-", StringComparison.Ordinal)
                  && File.ReadAllText(path) == Legacy, "expected a disposable migration fixture");
            ConfigManager.LoadEmailConfig(new Vault
            {
                Read = _ =>
                {
                    Console.WriteLine("ready");
                    if (Console.ReadLine() != "continue") throw new IOException();
                    return "synthetic";
                }
            }, path);
        }
        else if (args[0] == "--pipe-helper") await LinuxStoreTests.HelperAsync(args);
        else if (args[0] == "--isolated-keyring") await LinuxStoreTests.IntegrationAsync();
        else throw new ArgumentException("Unknown regression mode.");
    }
}
