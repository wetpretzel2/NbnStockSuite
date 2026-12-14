using System.Text.Json.Serialization;
using NbnStock.Core.Models;

namespace NbnStock.Core.Services;

public enum EmailProvider
{
    CustomImap, // For legacy Basic Auth (App Passwords, cPanel, generic IMAP)
    Microsoft365, // For Modern Auth (Requires OAuth Token)
    GoogleWorkspace // For Modern Auth (Requires OAuth Token)
}

public class EmailConfig
{
    // Connection Details
    public EmailProvider ProviderType { get; set; } = EmailProvider.CustomImap;
    public string ImapServer { get; set; } = "";
    public int Port { get; set; }
    public bool UseSsl { get; set; }
    public string Username { get; set; } = "";
    public string? AccountId { get; set; }

    [JsonIgnore] public string Password { get; set; } = "";
    [JsonIgnore] public string AccessToken { get; set; } = "";
    [JsonIgnore] public string RefreshToken { get; set; } = "";
}

public class EmailHookService
{
    private readonly Func<string?, IJobCardMailbox> _openMailbox;
    private readonly Action<string, Exception>? _logError;

    public EmailHookService(EmailConfig config)
    {
        _openMailbox = token => new MailKitJobCardMailbox(config, token);
    }

    public EmailHookService(Func<IJobCardMailbox> mailboxFactory, Action<string, Exception>? logError = null)
    {
        _openMailbox = _ => mailboxFactory();
        _logError = logError;
    }

    /// <summary>
    /// Cancellation before acknowledgement skips it. Provider cancellation propagates.
    /// A successful final acknowledgement completes the sync even if cancellation races it.
    /// If the server outcome is unknown, replay is guarded by the Work Order ledger.
    /// </summary>
    public async Task<(int Processed, int Errors)> ProcessUnreadJobCardsAsync(
        Func<string, Task> processPdfAsync, string? freshAccessToken = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mailbox = _openMailbox(freshAccessToken);
        var completed = false;
        try
        {
            var result = await ProcessMessagesAsync(mailbox, processPdfAsync, cancellationToken);
            completed = true;
            return result;
        }
        finally
        {
            try
            {
                await mailbox.DisposeAsync();
            }
            catch (Exception disposalError) when (!completed)
            {
                // Leave the original exception (including cancellation) in flight.
                ReportError("Mailbox disposal", disposalError);
            }
        }
    }

    private async Task<(int Processed, int Errors)> ProcessMessagesAsync(IJobCardMailbox mailbox,
        Func<string, Task> processPdfAsync, CancellationToken cancellationToken)
    {
        var processed = 0;
        var errors = 0;
        var ids = await mailbox.GetUnreadJobCardIdsAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var messageContext = $"Message ID: {id}";
            var context = messageContext;
            try
            {
                var attachments = await mailbox.GetAttachmentsAsync(id, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var count = 0;
                foreach (var attachment in attachments)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!JobCardAttachment.IsPdf(attachment.FileName, attachment.MediaType))
                        continue;

                    context = $"{messageContext}, PDF attachment #{count + 1}";
                    await ProcessTemporaryPdfAsync(attachment.Content, processPdfAsync, context, cancellationToken);
                    count++;
                    context = messageContext;
                }

                if (count == 0)
                    throw new InvalidDataException("Completed Jobs email contains no PDF attachments.");

                cancellationToken.ThrowIfCancellationRequested();
                await mailbox.MarkAsReadAsync(id, cancellationToken);
                processed += count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                errors++;
                ReportError(context, ex);
            }
        }

        return (processed, errors);
    }

    private async Task ProcessTemporaryPdfAsync(byte[] content, Func<string, Task> processPdfAsync,
        string context, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("nbn-job-");
        var completed = false;
        try
        {
            var path = Path.Combine(directory.FullName, "card.pdf");
            await File.WriteAllBytesAsync(path, content, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await processPdfAsync(path);
            completed = true;
        }
        finally
        {
            try
            {
                directory.Delete(recursive: true);
            }
            catch (Exception cleanupError) when (!completed)
            {
                ReportError($"{context}, temporary directory cleanup", cleanupError);
            }
        }
    }

    private void ReportError(string context, Exception error) => SyncDiagnostics.Report(context, error, _logError);
}

internal static class SyncDiagnostics
{
    internal static void Report(string context, Exception error, Action<string, Exception>? logger = null)
    {
        try
        {
            (logger ?? LogSyncError)(context, error);
        }
        catch (Exception loggingError)
        {
            // Keep both failures observable even when the log directory is unavailable.
            try { System.Diagnostics.Trace.TraceError("{0}: {1}\nLogging failed: {2}", context, error, loggingError); }
            catch (Exception) { /* A failing trace listener must not interrupt sync. */ }
            try { Console.Error.WriteLine($"{context}: {error}\nLogging failed: {loggingError}"); }
            catch (Exception) { /* Standard error may also be unavailable. */ }
        }
    }

    private static void LogSyncError(string context, Exception exception)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NbnStockSuite", "JobCardErrors");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "sync-errors.txt"),
            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}{Environment.NewLine}" +
            $"{exception}{Environment.NewLine}{Environment.NewLine}");
    }
}
