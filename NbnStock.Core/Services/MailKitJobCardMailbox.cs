using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using NbnStock.Core.Models;

namespace NbnStock.Core.Services;

public sealed class MailKitJobCardMailbox(EmailConfig config, string? freshAccessToken = null) : IJobCardMailbox
{
    private readonly ImapClient _client = new();
    private IMailFolder Inbox => _client.Inbox ?? throw new InvalidOperationException("IMAP inbox unavailable.");

    public async Task<IReadOnlyList<string>> GetUnreadJobCardIdsAsync(CancellationToken cancellationToken = default)
    {
        var security = config.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await _client.ConnectAsync(config.ImapServer, config.Port, security, cancellationToken);
        if (config.ProviderType is EmailProvider.Microsoft365 or EmailProvider.GoogleWorkspace)
        {
            var token = string.IsNullOrEmpty(freshAccessToken) ? config.AccessToken : freshAccessToken;
            if (string.IsNullOrEmpty(token))
                throw new InvalidOperationException("OAuth Access Token is missing or expired. Please sign in via Settings.");

            await _client.AuthenticateAsync(new SaslMechanismOAuth2(config.Username, token), cancellationToken);
        }
        else
        {
            await _client.AuthenticateAsync(config.Username, config.Password, cancellationToken);
        }

        var inbox = Inbox;
        await inbox.OpenAsync(FolderAccess.ReadWrite, cancellationToken);
        var query = SearchQuery.NotSeen.And(SearchQuery.SubjectContains("Completed Jobs"));
        var ids = await inbox.SearchAsync(query, cancellationToken);
        return ids.Select(id => id.ToString()).ToArray();
    }

    public async Task<IReadOnlyList<JobCardAttachment>> GetAttachmentsAsync(string messageId,
        CancellationToken cancellationToken = default)
    {
        using var message = await Inbox.GetMessageAsync(UniqueId.Parse(messageId), cancellationToken);
        var attachments = new List<JobCardAttachment>();
        foreach (var part in message.Attachments.OfType<MimePart>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!JobCardAttachment.IsPdf(part.FileName, part.ContentType.MimeType))
                continue;

            var content = part.Content ?? throw new InvalidDataException("PDF attachment has no content.");
            using var buffer = new MemoryStream();
            await content.DecodeToAsync(buffer, cancellationToken);
            attachments.Add(new JobCardAttachment(part.FileName, buffer.ToArray(), part.ContentType.MimeType));
        }

        return attachments;
    }

    public Task MarkAsReadAsync(string messageId, CancellationToken cancellationToken = default) =>
        Inbox.AddFlagsAsync(UniqueId.Parse(messageId), MessageFlags.Seen, true, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        var disconnected = false;
        try
        {
            if (_client.IsConnected)
                await _client.DisconnectAsync(true);
            disconnected = true;
        }
        finally
        {
            try
            {
                _client.Dispose();
            }
            catch (Exception disposalError) when (!disconnected)
            {
                SyncDiagnostics.Report("IMAP client disposal after disconnect failure", disposalError);
            }
        }
    }
}
