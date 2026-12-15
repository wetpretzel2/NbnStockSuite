using NbnStock.Core.Models;
using NbnStock.Core.Services;

internal sealed class FakeMailbox : IJobCardMailbox
{
    public Dictionary<string, JobCardAttachment[]> Messages { get; } = new();
    public List<string> Acknowledged { get; } = new();
    public bool FailAcknowledgement { get; init; }
    public Exception? SearchFailure { get; init; }
    public Exception? DisposalFailure { get; init; }
    public Action<CancellationToken>? OnFetch { get; init; }
    public Action<CancellationToken>? OnAcknowledge { get; init; }
    public Func<ValueTask>? OnDispose { get; init; }
    public CancellationToken? FetchToken { get; private set; }
    public bool Disposed => DisposalCount > 0;
    public int DisposalCount { get; private set; }
    public int Attempts { get; private set; }

    public Task<IReadOnlyList<string>> GetUnreadJobCardIdsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        if (SearchFailure is not null)
            throw SearchFailure;
        return Task.FromResult<IReadOnlyList<string>>(Messages.Keys.ToArray());
    }

    public Task<IReadOnlyList<JobCardAttachment>> GetAttachmentsAsync(string messageId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        FetchToken = cancellationToken;
        OnFetch?.Invoke(cancellationToken);
        return Task.FromResult<IReadOnlyList<JobCardAttachment>>(Messages[messageId]);
    }

    public Task MarkAsReadAsync(string messageId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Attempts++;
        OnAcknowledge?.Invoke(cancellationToken);
        if (FailAcknowledgement)
            throw new IOException("Mailbox unavailable");

        Acknowledged.Add(messageId);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        DisposalCount++;
        if (DisposalFailure is not null)
            return ValueTask.FromException(DisposalFailure);
        return OnDispose?.Invoke() ?? ValueTask.CompletedTask;
    }
}
