using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using NbnStock.Core.Models;

namespace NbnStock.Core.Services;

public sealed class MailKitJobCardMailbox : IJobCardMailbox
{
    private readonly ImapClient _client = new();
    private readonly EmailConfig _config;
    private readonly string? _freshAccessToken;
    private readonly Guid _correlationId;
    private IMailFolder Inbox => _client.Inbox ?? throw new InvalidOperationException("IMAP inbox unavailable.");

    public MailKitJobCardMailbox(EmailConfig config, string? freshAccessToken = null)
        : this(config, freshAccessToken, Guid.NewGuid()) { }

    internal MailKitJobCardMailbox(EmailConfig config, string? freshAccessToken, Guid correlationId)
    {
        _config = config;
        _freshAccessToken = freshAccessToken;
        _correlationId = correlationId;
    }

    public async Task<IReadOnlyList<string>> GetUnreadJobCardIdsAsync(CancellationToken cancellationToken = default)
    {
        var security = _config.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await _client.ConnectAsync(_config.ImapServer, _config.Port, security, cancellationToken);
        if (_config.ProviderType is EmailProvider.Microsoft365 or EmailProvider.GoogleWorkspace)
        {
            var token = string.IsNullOrEmpty(_freshAccessToken) ? _config.AccessToken : _freshAccessToken;
            if (string.IsNullOrEmpty(token))
                throw new InvalidOperationException("OAuth Access Token is missing or expired. Please sign in via Settings.");

            await _client.AuthenticateAsync(new SaslMechanismOAuth2(_config.Username, token), cancellationToken);
        }
        else
        {
            await _client.AuthenticateAsync(_config.Username, _config.Password, cancellationToken);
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

    public ValueTask DisposeAsync() =>
        DisposeClientAsync(() => _client.IsConnected ? _client.DisconnectAsync(true) : Task.CompletedTask, _client.Dispose);

    internal async ValueTask DisposeClientAsync(Func<Task> disconnect, Action dispose, Action<SyncDiagnostic>? logger = null)
    {
        var disconnected = false;
        try
        {
            await disconnect();
            disconnected = true;
        }
        finally
        {
            try
            {
                dispose();
            }
            catch (Exception disposalError) when (!disconnected)
            {
                SyncDiagnostics.ReportFailure(new(SyncOperation.ImapClientDisposal, _correlationId), disposalError, logger);
            }
        }
    }
}
