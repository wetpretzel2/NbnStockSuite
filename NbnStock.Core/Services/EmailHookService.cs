using System.Runtime.ExceptionServices;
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
    private readonly Func<string?, Guid, IJobCardMailbox> _openMailbox;
    private readonly Func<Guid> _newCorrelationId;
    private readonly Action<SyncDiagnostic>? _logError;
    private readonly string? _applicationDataRoot;

    public EmailHookService(EmailConfig config)
        : this((token, correlationId) => new MailKitJobCardMailbox(config, token, correlationId), Guid.NewGuid) { }

    public EmailHookService(Func<IJobCardMailbox> mailboxFactory, Action<SyncDiagnostic>? logError = null)
        : this((_, _) => mailboxFactory(), Guid.NewGuid, logError) { }

    internal EmailHookService(Func<string?, Guid, IJobCardMailbox> mailboxFactory, Func<Guid> newCorrelationId,
        Action<SyncDiagnostic>? logError = null, string? applicationDataRoot = null)
    {
        _openMailbox = mailboxFactory;
        _newCorrelationId = newCorrelationId;
        _logError = logError;
        _applicationDataRoot = applicationDataRoot;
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
        var correlationId = _newCorrelationId();
        var mailbox = _openMailbox(freshAccessToken, correlationId);
        var completed = false;
        try
        {
            var result = await ProcessMessagesAsync(mailbox, processPdfAsync, correlationId, cancellationToken);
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
                ReportError(new(SyncOperation.MailboxDisposal, correlationId), disposalError);
            }
        }
    }

    private async Task<(int Processed, int Errors)> ProcessMessagesAsync(IJobCardMailbox mailbox,
        Func<string, Task> processPdfAsync, Guid correlationId, CancellationToken cancellationToken)
    {
        var processed = 0;
        var errors = 0;
        var ids = await mailbox.GetUnreadJobCardIdsAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var messageOrdinal = 0;
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var context = new SyncDiagnostic(SyncOperation.AttachmentRetrieval, correlationId, ++messageOrdinal);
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

                    context = context with { Operation = SyncOperation.PdfProcessing, AttachmentOrdinal = count + 1 };
                    var cleanupFailure = await ProcessTemporaryPdfAsync(attachment.Content, processPdfAsync, context,
                        cancellationToken);
                    if (cleanupFailure is not null)
                    {
                        context = context with { Operation = SyncOperation.TemporaryCleanup };
                        ExceptionDispatchInfo.Throw(cleanupFailure);
                    }
                    count++;
                    context = context with { Operation = SyncOperation.AttachmentRetrieval, AttachmentOrdinal = null };
                }

                if (count == 0)
                {
                    context = context with { Operation = SyncOperation.MissingPdf };
                    throw new InvalidDataException("Completed Jobs email contains no PDF attachments.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                context = context with { Operation = SyncOperation.Acknowledgement, AttachmentOrdinal = null };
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

    private async Task<Exception?> ProcessTemporaryPdfAsync(byte[] content, Func<string, Task> processPdfAsync,
        SyncDiagnostic context, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("nbn-job-");
        var completed = false;
        Exception? cleanupFailure = null;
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
            catch (Exception cleanupError)
            {
                if (completed)
                    cleanupFailure = cleanupError;
                else
                    ReportError(context with { Operation = SyncOperation.TemporaryCleanup }, cleanupError);
            }
        }
        return cleanupFailure;
    }

    private void ReportError(SyncDiagnostic context, Exception error) =>
        SyncDiagnostics.ReportFailure(context, error, _logError, _applicationDataRoot);
}
