using Alexandria.Core.Logging;

namespace Alexandria.Infrastructure;

/// <summary>What a writer's transaction was rolled back by the server for.</summary>
public enum RollbackReason
{
    Deadlock,
    SerializationFailure,
}

/// <summary>Every event the infrastructure logs; its identifiers are 2000 to 2999.</summary>
public static class InfrastructureEvents
{
    public static readonly ProductEvent WriterRolledBack = new(
        2000,
        "WriterRolledBack",
        EventSeverity.Warning,
        "The database rolled a writer's transaction back ({Reason}; {Failure}); the caller is told it may try again. Writers that take the counter first cannot deadlock with one another: look for a session that took a lock first. The database server's own log at that time holds the detail.");
}
