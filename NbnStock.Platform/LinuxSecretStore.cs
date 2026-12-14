using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using NbnStock.Core.Services;

namespace NbnStock.Platform;

// Production never resolves a helper via PATH. Tests supply a synthetic subprocess with the same pipe protocol.
internal sealed class LinuxSecretStore : ISecretStore
{
    private readonly Func<ProcessStartInfo> _start;
    private readonly TimeSpan _timeout;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal LinuxSecretStore() : this(() => new ProcessStartInfo("/usr/bin/secret-tool"), TimeSpan.FromSeconds(60)) { }

    internal LinuxSecretStore(Func<ProcessStartInfo> start, TimeSpan timeout)
    {
        _start = start;
        _timeout = timeout;
    }

    public SecretPersistence Persistence => SecretPersistence.Persistent;
    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken = default) =>
        ExecuteAsync("lookup", key, null, cancellationToken);

    public Task SetAsync(SecretKey key, string secret, CancellationToken cancellationToken = default)
    {
        SecretContent.Validate(secret);
        return ExecuteAsync("store", key, secret, cancellationToken);
    }

    public Task RemoveAsync(SecretKey key, CancellationToken cancellationToken = default) =>
        ExecuteAsync("clear", key, null, cancellationToken);

    private async Task<string?> ExecuteAsync(string operation, SecretKey key, string? input, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_timeout);
        var id = PlatformSecretStore.Identifier(key);
        try
        {
            // Avoid changing multiple matching entries. Never request an unlock in the metadata check.
            if (operation != "lookup") await HasSingleMatchAsync(id, deadline.Token);
            var result = await RunAsync(operation, id, input, deadline.Token);
            if (result.Error.Length != 0)
                throw new SecretStoreException(SecretStoreFailure.Unavailable);

            if (operation == "store")
            {
                if (result.Exit != 0 || result.Output.Length != 0)
                    throw new SecretStoreException(SecretStoreFailure.Unavailable);
                return null;
            }

            if (result.Exit is not (0 or 1) || (result.Exit == 1 && result.Output.Length != 0))
                throw new SecretStoreException(SecretStoreFailure.Unavailable);

            // A failed lookup can mean missing, denied unlock or a concurrent change.
            var present = await HasSingleMatchAsync(id, deadline.Token);
            if (operation == "clear" || result.Exit == 1)
            {
                if (present || result.Output.Length != 0) throw Ambiguous();
                return null;
            }
            if (!present || result.Output.Length == 0 || result.Output.Contains('\0')) throw Ambiguous();
            return result.Output;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or OperationCanceledException
                                   or DecoderFallbackException or SecretStoreException)
        {
            token.ThrowIfCancellationRequested();
            if (ex is SecretStoreException) throw;
            throw new SecretStoreException(SecretStoreFailure.Unavailable);
        }
    }

    private static SecretStoreException Ambiguous() => new(SecretStoreFailure.Indeterminate);

    private async Task<bool> HasSingleMatchAsync(string id, CancellationToken token)
    {
        var result = await RunAsync("search", id, null, token);
        if (result.Exit != 0) throw new SecretStoreException(SecretStoreFailure.Unavailable);
        if (result.Output.Length == 0 && result.Error.Length == 0) return false;

        // libsecret 0.21.8 prints attributes on stderr, including for locked items.
        // Only trust an exact single match with a recognised item header and diagnostic set.
        var lines = result.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (!result.Output.StartsWith("[/", StringComparison.Ordinal) ||
            !lines.Contains("attribute.application = NbnStockSuite") ||
            !lines.Contains("attribute.credential = " + id))
            throw Ambiguous();
        bool hasSecret = result.Output.Contains("\nsecret = ", StringComparison.Ordinal);
        if (lines.Length == 3 && !hasSecret && lines.Contains("secret-tool: Cannot get secret of a locked object"))
            throw new SecretStoreException(SecretStoreFailure.Locked);
        if (lines.Length != 2 || !hasSecret) throw Ambiguous();
        return true;
    }

    private async Task<(int Exit, string Output, string Error)> RunAsync(
        string operation, string id, string? input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = _start();
        start.UseShellExecute = false;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.Environment["LC_ALL"] = "C.UTF-8";
        start.ArgumentList.Add(operation);
        if (operation == "store") start.ArgumentList.Add("--label=NbnStockSuite");
        if (operation == "search") start.ArgumentList.Add("--all");
        start.ArgumentList.Add("application");
        start.ArgumentList.Add("NbnStockSuite");
        start.ArgumentList.Add("credential");
        start.ArgumentList.Add(id);

        using var process = new Process { StartInfo = start };
        process.Start();
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var registration = abort.Token.Register(() =>
        {
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        });

        // Abort the other pipes on any I/O failure, including a helper that exceeds the output cap.
        async Task<string> ReadAsync(Stream stream, int limit)
        {
            try
            {
                var bytes = new byte[limit + 1];
                var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, abort.Token);
                if (length > limit) throw new IOException();
                return Utf8.GetString(bytes, 0, length); // Raw pipes preserve leading U+FEFF and final newlines.
            }
            catch { abort.Cancel(); throw; }
        }

        async Task SendAsync()
        {
            try
            {
                using var stream = process.StandardInput.BaseStream;
                if (input != null) await stream.WriteAsync(Utf8.GetBytes(input), abort.Token);
            }
            catch { abort.Cancel(); throw; }
        }

        try
        {
            var output = ReadAsync(process.StandardOutput.BaseStream, operation == "search" ? 32768 : SecretContent.MaxBytes);
            var error = ReadAsync(process.StandardError.BaseStream, 4096);
            await Task.WhenAll(output, error, SendAsync(), process.WaitForExitAsync(abort.Token));
            token.ThrowIfCancellationRequested();
            return (process.ExitCode, await output, await error);
        }
        catch
        {
            abort.Cancel();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception) { /* Keep the primary error or cancellation. Never log helper output. */ }
            throw;
        }
    }
}
