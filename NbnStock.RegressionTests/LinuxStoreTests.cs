using System.Diagnostics;
using NbnStock.Core.Services;
using NbnStock.Platform;
using static SecurityTests;

internal static class LinuxStoreTests
{
    private static readonly SecretKey Key = new(EmailProvider.GoogleWorkspace, "Fixture", "client", "refresh", "test");

    internal static async Task RunAsync(string directory)
    {
        var absent = new LinuxSecretStore(() => new ProcessStartInfo(Path.Combine(directory, "absent-helper")),
            TimeSpan.FromSeconds(2));
        await ExpectFailure(() => absent.GetAsync(Key), SecretStoreFailure.Unavailable);
        Console.WriteLine("PASS Missing helper fails without fallback");

        foreach (var mode in new[] { "empty", "malformed", "large-out", "large-err", "race", "multiple",
                     "denied", "unexpected", "unknown", "missing", "locked", "cancel", "timeout" })
        {
            string marker = Path.Combine(directory, mode);
            var store = new LinuxSecretStore(() =>
            {
                var start = Child("--pipe-helper");
                start.ArgumentList.Add(mode);
                start.Environment["NBN_TEST_PID"] = marker;
                return start;
            }, TimeSpan.FromSeconds(mode == "timeout" ? 2 : 8));
            using var source = new CancellationTokenSource();
            var watch = Stopwatch.StartNew();
            var task = store.GetAsync(Key, source.Token);
            if (mode == "cancel")
            {
                while (!File.Exists(marker) && !task.IsCompleted) await Task.Delay(10);
                source.Cancel();
            }
            try
            {
                var value = await task;
                Check(mode == "missing" && value == null, mode);
            }
            catch (OperationCanceledException ex) when (mode == "cancel" && ex.CancellationToken == source.Token) { }
            catch (SecretStoreException ex)
            {
                var expected = mode switch
                {
                    "race" or "multiple" or "unknown" or "empty" => SecretStoreFailure.Indeterminate,
                    "locked" => SecretStoreFailure.Locked,
                    _ => SecretStoreFailure.Unavailable
                };
                Check(mode is not ("cancel" or "missing") && ex.Reason == expected &&
                      !ex.ToString().Contains("synthetic-output"), mode);
            }
            if (mode is "cancel" or "timeout")
            {
                var pid = int.Parse(await File.ReadAllTextAsync(marker));
                Check(!Directory.Exists("/proc/" + pid), "child still running");
                if (mode == "timeout") Check(watch.Elapsed < TimeSpan.FromSeconds(3), "shared deadline");
            }
            Console.WriteLine($"PASS Controlled secret-tool {mode}");
        }
    }

    internal static async Task HelperAsync(string[] args)
    {
        var mode = args[1];
        var search = args[2] == "search";
        if (mode == "cancel" || mode == "timeout" && search)
        {
            var marker = Environment.GetEnvironmentVariable("NBN_TEST_PID")!;
            File.WriteAllText(marker + ".tmp", Environment.ProcessId.ToString());
            File.Move(marker + ".tmp", marker);
            await Task.Delay(TimeSpan.FromSeconds(20));
            return;
        }
        if (!search)
        {
            switch (mode)
            {
                case "timeout": await Task.Delay(1200); break;
                case "empty": return;
                case "large-out": Console.Write(new string('x', 100000)); return;
                case "large-err": Console.Error.Write(new string('x', 100000)); return;
                case "malformed": Console.OpenStandardOutput().WriteByte(0xff); return;
                case "denied": Console.Error.WriteLine("synthetic-output dismissed"); break;
                case "unexpected": Environment.ExitCode = 3; return;
                case "multiple": Console.Write("synthetic-output"); return;
            }
            Environment.ExitCode = 1;
            return;
        }
        if (mode == "missing") return;
        if (mode == "unknown") { Console.Write("synthetic-output"); return; }
        for (var i = 0; i < (mode == "multiple" ? 2 : 1); i++)
        {
            Console.WriteLine("[/1]");
            if (mode == "locked") Console.Error.WriteLine("secret-tool: Cannot get secret of a locked object");
            else Console.WriteLine("secret = synthetic-output");
            Console.Error.WriteLine("attribute.application = NbnStockSuite");
            Console.Error.WriteLine("attribute.credential = " + args[^1]);
        }
    }

    internal static async Task IntegrationAsync()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var bus = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        Check(OperatingSystem.IsLinux() && home?.StartsWith("/tmp/nbn-keyring-", StringComparison.Ordinal) == true &&
              runtime == home + "/run" && bus == "unix:path=" + runtime + "/private-bus" &&
              File.Exists(runtime + "/private-bus") && File.Exists(home + "/data/keyrings/login.keyring") &&
              Environment.GetEnvironmentVariable("GNOME_KEYRING_CONTROL") == runtime + "/keyring",
              "Refusing to use a desktop keyring. Run the isolated test script.");
        var store = PlatformSecretStore.Create();
        await CredentialTests.CheckStoreAsync(store);
        var other = new SecretKey(Key.Provider, "fixture", Key.ClientId, Key.Purpose, Key.EnvironmentId);
        Check(await store.GetAsync(Key) == null, "missing");
        await store.RemoveAsync(Key);
        foreach (var value in new[] { " synthetic ", "ü\n", "synthetic\r\n", "\uFEFFsynthetic",
                     new string('é', SecretContent.MaxBytes / 2) })
        {
            await store.SetAsync(Key, value);
            Check(await store.GetAsync(Key) == value && await store.GetAsync(other) == null, "keyring round trip");
        }
        Console.WriteLine("PASS Exact UTF-8 boundary, BOM, spaces, LF, CRLF, Unicode and case isolation");
        using var process = System.Diagnostics.Process.Start(new ProcessStartInfo("/usr/bin/secret-tool", "lock") { UseShellExecute = false })!;
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, "private keyring lock");
        await ExpectFailure(() => store.GetAsync(Key), SecretStoreFailure.Locked);
        await ExpectFailure(() => store.RemoveAsync(Key), SecretStoreFailure.Locked);
        Check(await store.GetAsync(other) == null, "absent entry");
        Console.WriteLine("PASS Locked lookup and removal, missing entry");
        Environment.SetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS", "unix:path=" + runtime + "/absent");
        await ExpectFailure(() => store.GetAsync(Key), SecretStoreFailure.Unavailable);
        Console.WriteLine("PASS Unavailable private bus");
    }

    private static async Task ExpectFailure(Func<Task> action, SecretStoreFailure reason)
    {
        try { await action(); }
        catch (SecretStoreException ex) when (ex.Reason == reason) { return; }
        throw new Exception("Expected " + reason);
    }
}
