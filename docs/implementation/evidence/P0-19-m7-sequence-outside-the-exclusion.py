"""P0-19 part 2, proof M7: a write's sequence taken outside the exclusion, as a database sequence would take it.

Run over a scratch copy of the tree, never the repository, with ALEXANDRIA_TEST_MUTATION=script:
    python P0-19-m7-sequence-outside-the-exclusion.py <scratch-tree>

It edits src/Alexandria.Infrastructure/Persistence/RowLockSequenceAllocator.cs so that a project's creation
reserves its one sequence in a short transaction of its own, committed at once, and then does its work holding
no lock: a second creation reserves the next sequence and may commit before the first. Every other transaction is
unchanged, so that no other write leaves a gap in the stream. The companion test of D-5
(NamedRaceTests.D5_a_pull_meeting_two_writers_never_leaves_the_received_cursor_past_a_change_not_stored) must fail.
"""
import sys
import pathlib

path = pathlib.Path(sys.argv[1]) / "src" / "Alexandria.Infrastructure" / "Persistence" / "RowLockSequenceAllocator.cs"
text = path.read_bytes().decode("utf-8")

old_begin = """        ArgumentNullException.ThrowIfNull(transaction);
        await using var context = contexts();
"""
new_begin = """        ArgumentNullException.ThrowIfNull(transaction);

        // MUTATION M7: a project's creation takes its sequence outside the exclusion, before its own transaction
        // (and its connection) begins.
        var reserved = Inner(transaction).GetType().Name.Contains("CreateProjectWrite", StringComparison.Ordinal);
        SiteCounter? reservedCounter = null;
        if (reserved)
        {
            await using var reserving = contexts();
            await using var reservation = await reserving.Database.BeginTransactionAsync(SiteDatabaseProviders.WriterIsolation, cancellationToken);
            var reader = new SiteDataAccess(reserving);
            reservedCounter = await CounterExclusion.Take(reserving, reader, provider, cancellationToken);
            reader.PutCounter(reservedCounter! with { NextSequence = new Alexandria.Core.Sequence(reservedCounter!.NextSequence.Value + 1) }, exists: true);
            await reserving.SaveChangesAsync(cancellationToken);
            await reservation.CommitAsync(cancellationToken);
        }

        await using var context = contexts();
"""
old = """        // The exclusion: a write to the counter row, held until the transaction ends.
        var counter = await CounterExclusion.Take(context, data, provider, cancellationToken);
"""
new = """        // The exclusion: a write to the counter row, held until the transaction ends; none for a reserved write.
        var counter = reserved ? reservedCounter : await CounterExclusion.Take(context, data, provider, cancellationToken);
"""
old_store = """        if (end.Counter is { } stored && !stored.Equals(counter))"""
new_store = """        if (!reserved && end.Counter is { } stored && !stored.Equals(counter))"""
old_end = """        return end.Result;
    }
}"""
new_end = """        return end.Result;
    }

    private static object Inner(object transaction)
    {
        foreach (var field in transaction.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic))
        {
            if (field.GetValue(transaction) is { } value && value.GetType().GetInterfaces().Any(i => i.IsGenericType && i.Name.StartsWith("ISiteTransaction", StringComparison.Ordinal)))
            {
                return Inner(value);
            }
        }

        return transaction;
    }
}"""
for o, n in [(old_begin, new_begin), (old, new), (old_store, new_store), (old_end, new_end)]:
    if text.count(o) != 1:
        sys.exit("the text to change was not found once: " + o[:60])
    text = text.replace(o, n)
path.write_bytes(text.encode("utf-8"))
print("M7 applied to", path)
