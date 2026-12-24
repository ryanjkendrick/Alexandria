namespace Alexandria.Core.Storage;

/// <summary>
/// A database was not migrated, and will not be until a person has done what the message says: an earlier
/// migration, or another program, was stopped and left something in the file that nothing takes away by itself.
/// It is a type of its own, and no <see cref="CounterUnavailableException"/>, because a caller may repeat what
/// ends in that one: a host that repeated this would never start, and would hide the message that says why.
/// </summary>
public sealed class MigrationNeedsOperatorException : Exception
{
    public MigrationNeedsOperatorException()
        : this("The database was not migrated, and trying again does not help.")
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
