using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

// Backups, restores and seeds. Loading a backup's database or a seed into a fresh database and
// stopping and starting instances are mechanisms, done here; adoption, the checks and the open are
// the host's (Semantics.cs, "Restore and seed steps in phase 0").
public sealed partial class SimulatedWorld
{
    private async Task<BackupRef> TakeBackup(TakeBackup take)
    {
        var instance = Get(take.Site);
        var snapshot = await _databases.Snapshot(instance.Database);
        BackupRef taken;
        lock (_gate)
        {
            taken = new BackupRef(instance.Ref, _backups.Count + 1);
            _backups.Add(new Backup(taken, snapshot));
        }

        return taken;
    }

    /// <summary>
    /// Puts the database of the instance the backup was taken of back to the backup's copy, in place:
    /// the instance is stopped if it runs, the provider overwrites its database, and its service is
    /// started again within the same boot. Its machine's clocks, links and build are not touched, and
    /// the host is not told: it starts as after any stop.
    /// </summary>
    private async Task<Done> PutBack(PutBack putBack)
    {
        ArgumentNullException.ThrowIfNull(putBack.Backup);
        var backup = GetBackup(putBack.Backup);
        var instance = Get(putBack.Backup.Site);
        using (await Lifecycle(instance))
        {
            await StopHeld(instance);
            await _databases.PutBack(instance.Database, backup.Snapshot);
            Record($"put {instance} back to {backup.Ref}");
            await StartHeld(instance);
        }

        return default;
    }

    /// <summary>
    /// With <see cref="Simulation.RestoreBackup.ReplaceInstance"/> the replaced instance is the most
    /// recent instance of the backed-up site: it is stopped first, and the new one takes its links,
    /// its machine's wall clock (unless an offset is given) and its build. Without it, the new one
    /// takes the links and build of the instance the backup was taken from, and world time.
    /// </summary>
    private async Task<RestoreReport> RestoreBackup(RestoreBackup restore)
    {
        ArgumentNullException.ThrowIfNull(restore.Backup);
        var backup = GetBackup(restore.Backup);
        var source = Get(restore.Backup.Site);
        var replaced = restore.ReplaceInstance ? LatestOf(source.Ref.Name) : null;
        if (replaced is not null)
        {
            await StopHost(replaced);
        }

        var model = replaced ?? source;
        var wall = restore.WallClockOffset is { } offset ? WorldTime + offset : replaced?.Clock.Wall ?? WorldTime;
        var instance = await CreateInstance(source.Ref.Name, wall, model.Build, await _databases.Restore(backup.Snapshot), model);
        var report = await Bring(instance, nameof(ISiteHost.RestoreBackup), h => h.RestoreBackup(restore, ChannelToPeer(instance)));
        Record($"restore {instance}: {Describe(report)}");
        return await Replay(instance, report, restore.StopBeforeReplay);
    }

    private async Task<RestoreReport> EnableReplication(EnableReplication enable)
    {
        var instance = RequireRunning(enable.Site, nameof(EnableReplication));
        var report = await instance.RequireHost.EnableReplication(enable, ChannelToPeer(instance));
        Record($"enable replication {instance}: {Describe(report)}");
        return await Replay(instance, report, enable.StopBeforeReplay);
    }

    private async Task<RestoreReport> CompleteRestore(CompleteRestore complete) =>
        await RequireRunning(complete.Site, nameof(CompleteRestore)).RequireHost.CompleteRestore();

    private async Task<SeedRef> ExportSeed(ExportSeed export)
    {
        var instance = RequireRunning(export.Exporter, nameof(ExportSeed));
        var file = await instance.RequireHost.ExportSeed();
        return Hold(instance.Ref, file);
    }

    /// <summary>The product, which knows its own seed's form, makes the copy; the world holds it as another seed of the same exporter.</summary>
    private async Task<SeedRef> ForgeSeed(ForgeSeed forge)
    {
        ArgumentNullException.ThrowIfNull(forge.Chunks);
        var held = GetSeed(forge.Seed);
        return Hold(held.Ref.Exporter, await _product.ForgeSeed(held.File, forge.Generation, forge.Chunks, forge.RecordedHash));
    }

    private SeedRef Hold(SiteRef exporter, SeedFile file)
    {
        lock (_gate)
        {
            var taken = new SeedRef(exporter, _seeds.Count + 1);
            _seeds.Add(new HeldSeed(taken, file));
            return taken;
        }
    }

    /// <summary>
    /// The rebuilt instance is stopped; the new one takes its links, its machine's wall clock (unless
    /// an offset is given) and its build, starts on an empty database and loads the seed.
    /// </summary>
    private async Task<RestoreReport> SeedSite(SeedSite seed)
    {
        ArgumentNullException.ThrowIfNull(seed.Seed);
        var held = GetSeed(seed.Seed);
        var rebuilt = Get(seed.Rebuild);
        if (held.Ref.Exporter.Name == rebuilt.Ref.Name)
        {
            throw new InvalidOperationException($"A seed taken at {held.Ref.Exporter} cannot rebuild {rebuilt}: a seed is taken at the other site.");
        }

        await StopHost(rebuilt);
        var wall = seed.WallClockOffset is { } offset ? WorldTime + offset : rebuilt.Clock.Wall;
        var instance = await CreateInstance(rebuilt.Ref.Name, wall, rebuilt.Build, await _databases.Create(), rebuilt);
        var report = await Bring(instance, nameof(ISiteHost.LoadSeed), h => h.LoadSeed(held.File, ChannelToPeer(instance)));
        Record($"seed {instance}: {Describe(report)}");
        return await Replay(instance, report, seed.StopBeforeReplay);
    }

    /// <summary>
    /// Steps 4 and 5 when the action does not stop before the replay: one pull of everything from the
    /// peer, then the open check. The same as a test's own pull followed by CompleteRestore, but that
    /// the report goes on naming what the load of a seed found at fault. A report with a refusal is left as it is: an enabling that is
    /// refused at a restore which has adopted and waits names that step too, and nothing is to follow it (K-2, decision 164).
    /// </summary>
    private async Task<RestoreReport> Replay(Instance instance, RestoreReport report, bool stopBeforeReplay)
    {
        if (report.Step != RestoreStep.Adopted || report.Refusal is not null || stopBeforeReplay)
        {
            return report;
        }

        var peer = PeerOf(instance);
        var replay = await Exchange(instance, peer, EverythingFrom(instance, peer));
        Record($"replay {instance}<-{peer}: {replay.Result}, {replay.Delivered.Count} delivered");
        return await instance.RequireHost.CompleteRestore() with { ChunkSetsAtFault = report.ChunkSetsAtFault };
    }

    private Instance LatestOf(string site) => OrderedInstances().Last(i => i.Ref.Name == site);
}
