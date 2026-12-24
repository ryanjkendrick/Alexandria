namespace Alexandria.Core.Storage;

/// <summary>
/// A database was not migrated, and a person must look at why: the message says what they do. Either an earlier
/// migration, or another program, was stopped and left something in the file that nothing takes away by itself;
/// or another process is migrating the database now, for longer than this one waits, which looks the same from
/// here and ends by itself. It is a type of its own, and no <see cref="CounterUnavailableException"/>, because a
/// caller may repeat what ends in that one without a word: a host that did so with this might never start, and
/// would hide the message that says why. To try again helps only where another process was migrating, once it has
/// ended.
/// </summary>
public sealed class MigrationNeedsOperatorException : Exception
{
    public MigrationNeedsOperatorException()
        : this("The database was not migrated: a person must see whether another process is migrating it, or one that was stopped left something behind.")
    {
    }

    public MigrationNeedsOperatorException(string message)
        : base(message)
    {
    }

    public MigrationNeedsOperatorException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
