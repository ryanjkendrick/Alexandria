"""P0-19 part 2, proof M2: a decision's read moved before the exclusion.

Run over a scratch copy of the tree, never the repository:
    python m2-read-before-exclusion.py <scratch-tree>

It edits src/Alexandria.Replication/Sites/LocalWrite.cs so that a local write's purge check (X-2) reads
the purge set in Prepare, before the transaction takes the counter, and the decision under the exclusion
uses what was read then. Everything else is unchanged.
"""
import sys
import pathlib

root = pathlib.Path(sys.argv[1])
path = root / "src" / "Alexandria.Replication" / "Sites" / "LocalWrite.cs"
text = path.read_bytes().decode("utf-8")

old_prepare = """    /// <summary>Unstamped rows no decision reads, written before the exclusion; none by default.</summary>
    public virtual Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;
"""
new_prepare = """    private EntityRef? _purgedBeforeTheExclusion;

    /// <summary>MUTATION M2: the purge check's read, before the exclusion.</summary>
    public virtual async Task Prepare(ISiteWriter writer, CancellationToken cancellationToken)
    {
        _purgedBeforeTheExclusion = null;
        foreach (var entity in await PurgeChecked(writer, cancellationToken))
        {
            if (await writer.Find<PurgedEntityRow>(entity.Id, cancellationToken) is not null)
            {
                _purgedBeforeTheExclusion = entity;
                break;
            }
        }
    }
"""
old_check = """        foreach (var entity in await PurgeChecked(writer, cancellationToken))
        {
            if (await writer.Find<PurgedEntityRow>(entity.Id, cancellationToken) is not null)
            {
                return Refuse(WriteRefusal.PurgedBecause(entity));
            }
        }
"""
new_check = """        if (_purgedBeforeTheExclusion is { } purgedEarlier)
        {
            return Refuse(WriteRefusal.PurgedBecause(purgedEarlier));
        }
"""
for old, new in [(old_prepare, new_prepare), (old_check, new_check)]:
    if text.count(old) != 1:
        sys.exit("the text to change was not found once: " + old[:60])
    text = text.replace(old, new)
path.write_bytes(text.encode("utf-8"))
print("M2 applied to", path)
