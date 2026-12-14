using NbnStock.Core.Models;

namespace NbnStock.Core.Services;

/// <summary>One sync session. Message IDs are opaque and valid only within this session.</summary>
public interface IJobCardMailbox : IAsyncDisposable
{
    Task<IReadOnlyList<string>> GetUnreadJobCardIdsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobCardAttachment>> GetAttachmentsAsync(string messageId,
        CancellationToken cancellationToken = default);
    Task MarkAsReadAsync(string messageId, CancellationToken cancellationToken = default);
}
