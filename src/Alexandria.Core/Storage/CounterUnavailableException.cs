namespace Alexandria.Core.Storage;

/// <summary>
/// A write could not take the counter, the exclusion under which every write at a site takes its
/// sequences and its HLC, within the time the database allows: another holder kept it for longer
/// than the lock timeout (on PostgreSQL, <c>lock_timeout</c>, 5 seconds by default), or the committer
/// that runs the writes could not take it for its batch. This is the one error a caller can treat as
/// retryable: the write kept nothing and took no sequence, and trying it again later is safe. A migration
/// that could not have the database in time ends in it too. It is
/// raised in place of the provider's own exception, which a caller never sees. Nothing here retries;
/// who retries, and how often, is for the callers of the write.
/// </summary>
public sealed class CounterUnavailableException : Exception
{
    public CounterUnavailableException()
        : this("The counter could not be taken in time; the write kept nothing and may be tried again.")
    {
    }

    public CounterUnavailableException(string message)
        : base(message)
    {
    }

    public CounterUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
