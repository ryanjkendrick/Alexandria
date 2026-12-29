using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// N-2, N-3, D-7: one row created by two incarnations of one site, where the site that receives the other creation holds the row without the change that made it: from a seed, from
// a backup of a seeded instance, or because it has pruned the change. "Between two creations from one site, the one with the lowest HLC wins", and the coordinates a row records
// are part of the row, so what the row was made from makes no difference. A creates the row (the first creation), is restored from a backup that lacks it, and creates it again
// (the second). These run on the model alone, whichever implementation the run selects.
public sealed class SecondCreationModelTests
{
    private static readonly string[] s_kinds =
    [
        "Label", "DirectoryPrincipal", "ChunkingConfiguration", "EmbeddingSpace", "DerivationGeneration", "ProjectMembership", "LocalGroupMembership", "LabelAssignment",
        "RoleAssignment", "ProjectModelPolicyEntry", "ModelProfileAccessEntry", "ProjectModelPolicy", "Setting", "ModelProfileAccess", "LocalCredential",
    ];

    /// <summary>Each kind of row, with each creation held first, and with each the lower.</summary>
    public static TheoryData<string, string, string> Rows()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in s_kinds)
        {
            foreach (var held in new[] { "first", "second" })
            {
                data.Add(kind, held, "first");
                data.Add(kind, held, "second");
            }
        }

        return data;
    }

    // The history of the survey's seed: B is seeded from an export of A that holds one of the two creations, and the catch-up brings the other.
    [RuleTheory("N-2", "N-3", "D-7")]
    [MemberData(nameof(Rows))]
    public async Task N2_a_row_a_seed_delivered_contests_the_other_creation_by_the_hlc_of_its_own(string kind, string held, string lower)
    {
        await using var w = await ModelWorld();
        var h = await History.Create(w, kind, lower);

        var seeded = await w.Act(new SeedSite(held == "first" ? h.SeedOfFirst : h.SeedOfSecond, w.B) { WallClockOffset = h.Offset });
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded instance to open");

        await h.AssertContest(seeded.Instance, arriving: held == "first" ? h.Second : h.First);
        await w.Settle();
        await w.AssertRegistersEqual(h.Restored, seeded.Instance);
    }

    // The same with a restore of B in the place of the seed. The backup is of a seeded instance, before anything came to it: it holds the row and no change that made it.
    [RuleTheory("N-2", "N-3", "D-7")]
    [MemberData(nameof(Rows))]
    public async Task N2_a_row_a_backup_of_a_seeded_instance_holds_contests_the_other_creation_by_the_hlc_of_its_own(string kind, string held, string lower)
    {
        await using var w = await ModelWorld();
        var h = await History.Create(w, kind, lower);
        await w.Cut(h.Restored, w.B);
        var seeded = await w.Act(new SeedSite(held == "first" ? h.SeedOfFirst : h.SeedOfSecond, w.B) { WallClockOffset = h.Offset });
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded instance to open, its exporter out of reach");
        var backup = await w.TakeBackup(seeded.Instance);
        await w.Heal(h.Restored, seeded.Instance);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "the restored instance to open");

        await h.AssertContest(restored.Instance, arriving: held == "first" ? h.Second : h.First);
        await w.Settle();
        await w.AssertRegistersEqual(h.Restored, restored.Instance);
    }

    // The same where the site has pruned the change that made the row it holds (K-1): it deregistered its peer, which releases the change, and registers it again.
    [RuleTheory("N-2", "N-3", "N-4", "D-7", "K-1")]
    [MemberData(nameof(Rows))]
    public async Task N2_a_row_whose_creation_was_pruned_contests_the_other_creation_by_the_hlc_of_its_own(string kind, string held, string lower)
    {
        await using var w = await ModelWorld();
        var h = await History.Create(w, kind, lower, exchange: false);
        var (holder, other) = held == "first" ? (w.B, h.Restored) : (h.Restored, w.B);
        await w.ActAssertCommitted(new ConfigurePeer(holder, w.Admin, other, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromDays(91));
        var pruned = await w.RunJob(holder, SiteJob.ChangeLogPruning);
        AssertSetup(pruned.ChangesPruned.Contains(held == "first" ? h.First : h.Second), "the creation held to be pruned");

        // K-4: B lacks an acknowledgement of its deregistration alone; the restored A of the two changes of its adoption, the creation, the audit event that some kinds write with it, and the
        // deregistration.
        var asked = held == "first" ? 1 : kind is "ProjectMembership" or "ProjectModelPolicy" or "ProjectModelPolicyEntry" or "ModelProfileAccess" or "ModelProfileAccessEntry" or "RoleAssignment" or "LocalGroupMembership" ? 5 : 4;
        await w.ActAssertCommitted(new ConfigurePeer(holder, w.Admin, other, PeerAction.Register) { AcknowledgedPrunedChanges = asked });
        await w.Heal(w.B, h.Restored);

        await w.Pull(holder, other);

        await h.AssertContest(holder, arriving: held == "first" ? h.Second : h.First);
    }

    // N-2: "every field that is not a register follows the creation" that wins. The model's probe vectors are the same for every incarnation of a site, so the creation that arrives
    // is given B's probe vectors in the log that serves it. The row then has the vectors of the creation whose coordinates it records, in each order. B has the higher
    // identifier, so its own creation, which those vectors are taken from, wins nothing.
    [RuleTheory("N-2", "N-3")]
    [InlineData("first", "first")]
    [InlineData("first", "second")]
    [InlineData("second", "first")]
    [InlineData("second", "second")]
    public async Task N2_the_probe_vectors_of_a_space_a_seed_delivered_follow_the_creation_with_the_lower_hlc(string held, string lower)
    {
        await using var w = await ModelWorld(lowerSite: "A");
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromSeconds(30));
        var created = await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, SpaceSpec));
        var first = Assert.Single(created.Changes);
        var ofB = Assert.Single((await w.ActAssertCommitted(new CreateEmbeddingSpace(w.B, w.Admin, SpaceSpec))).Changes);
        var others = (await w.Registers(w.B)).EmbeddingSpaces[created.Value.Id].ProbeVectors;
        var seedOfFirst = await w.ExportSeed(w.A);
        await w.Heal(w.A, w.B);
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromMinutes(1));
        var offset = lower == "second" ? TimeSpan.FromHours(-1) : TimeSpan.Zero;
        var a2 = (await w.Restore(new RestoreBackup(backup) { WallClockOffset = offset })).Instance;
        var second = Assert.Single((await w.ActAssertCommitted(new CreateEmbeddingSpace(a2, w.Admin, SpaceSpec))).Changes);
        AssertSetup((lower == "first") == (first.Hlc < second.Hlc), "the order of the two HLCs");
        var ofA = (await w.Registers(a2)).EmbeddingSpaces[created.Value.Id].ProbeVectors;
        AssertSetup(ofA != others, "probe vectors of each site's own");
        var seedOfSecond = await w.ExportSeed(a2);
        await w.Heal(a2, w.B);
        AssertSetup((await w.Act(new EnableReplication(a2))).Step == RestoreStep.Open, "replication to be enabled");
        await w.Settle();
        await w.Sim.Act(new ForgeInLog(a2, held == "first" ? second : first, ofB, new Forgery.OtherCoordinates()));

        var seeded = (await w.Act(new SeedSite(held == "first" ? seedOfFirst : seedOfSecond, w.B) { WallClockOffset = offset })).Instance;

        var space = (await w.Registers(seeded)).EmbeddingSpaces[created.Value.Id];
        Assert.Equal((lower == "first" ? first : second).Coordinates, space.Origin);
        Assert.Equal(lower == held ? ofA : others, space.ProbeVectors);
    }

    // N-2, D-7: where the two creations are of two sites, the lowest site id decides and the HLC has no say, in a row from a seed as in any other. B's creation is the later or the
    // earlier, and reaches A after A was seeded from an export that holds A's own.
    [RuleTheory("N-2", "N-3", "D-7")]
    [InlineData("A", "A")]
    [InlineData("A", "B")]
    [InlineData("B", "A")]
    [InlineData("B", "B")]
    public async Task N2_a_row_a_seed_delivered_contests_the_creation_of_the_other_site_by_the_lowest_site_id(string lowerSite, string earlier)
    {
        await using var w = await ModelWorld(lowerSite);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var changes = new Dictionary<string, ChangeRef>();
        foreach (var site in earlier == "A" ? new[] { w.A, w.B } : [w.B, w.A])
        {
            changes[site.Name] = Assert.Single((await w.ActAssertCommitted(new CreateLabel(site, w.Admin, "x"))).Changes);
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        var seed = await w.ExportSeed(w.A); // holds A's creation alone.
        await w.Heal(w.A, w.B);
        await w.Settle();
        var seeded = (await w.SeedFrom(seed, w.B)).Instance;
        await w.Settle();

        Assert.Equal(lowerSite == "B" ? DispositionKind.Applied : DispositionKind.Superseded, (await w.Disposition(seeded, changes["B"]))?.Kind);
        foreach (var site in new[] { w.A, seeded })
        {
            Assert.Equal(changes[lowerSite].Coordinates, Assert.Single((await w.Registers(site)).Labels.Values).Origin);
        }
    }

    /// <summary>How a site comes to hold the vectors of one of the two sets.</summary>
    public enum Come
    {
        InTheLog,
        FromASeed,
        FromABackupOfASeededInstance,
        WithTheChangePruned,
    }

    /// <summary>Each way to hold one set, with each set held first, and with each the lower.</summary>
    public static TheoryData<Come, string, string> Sets()
    {
        var data = new TheoryData<Come, string, string>();
        foreach (var come in Enum.GetValues<Come>())
        {
            foreach (var held in new[] { "first", "second" })
            {
                data.Add(come, held, "first");
                data.Add(come, held, "second");
            }
        }

        return data;
    }

    // G-4, N-3 (decision 143): "between two sets of one site the one with the lowest HLC (N-2), whichever arrived first", and the HLC of a set is part of the vectors' rows, which a
    // seed and a backup carry and pruning leaves. A embeds a generation, is restored from a backup that lacks the set, and embeds it again. Where the holder holds the second
    // set as the change itself or pruned, it is the restored A, and B brings it the first; otherwise it is B.
    [RuleTheory("G-4", "N-2", "N-3", "K-1")]
    [MemberData(nameof(Sets))]
    public async Task G4_of_two_sets_of_one_site_the_vectors_of_the_one_with_the_lower_hlc_are_kept(Come come, string held, string lower)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var generation = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromSeconds(30));
        var first = Assert.Single((await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, generation.Generation, d.Space, vectorSeed: 1)).Changes);
        var ofFirst = await VectorsOf(w, w.A, d.Space, generation.OutputHash);
        var seedOfFirst = await w.ExportSeed(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromMinutes(1));
        var offset = lower == "second" ? TimeSpan.FromHours(-1) : TimeSpan.Zero; // as in the history of the rows.
        var a2 = (await w.Restore(new RestoreBackup(backup) { WallClockOffset = offset, Rejoin = true, OpenDegradedIfUnreachable = true })).Instance;
        var second = Assert.Single((await EmbedAssertCommitted(w, a2, d.Revision, d.Page, generation.Generation, d.Space, vectorSeed: 2)).Changes);
        var ofSecond = await VectorsOf(w, a2, d.Space, generation.OutputHash);
        AssertSetup((lower == "first") == (first.Hlc < second.Hlc), "the order of the two HLCs");
        AssertSetup(ofFirst.Count == 2 && ofSecond.Count == 2 && ofFirst.All(v => ofSecond.All(o => o.Vector != v.Vector)), "two sets of two vectors, none in both");
        await w.Elapse(TimeSpan.FromHours(2));
        var last = Assert.Single((await w.ActAssertCommitted(new CreateLabel(a2, w.Admin, "last"))).Changes);
        AssertSetup(last.Hlc > first.Hlc && last.Hlc > second.Hlc, "the exporter to hold an HLC above those of both sets");
        var seedOfSecond = await w.ExportSeed(a2);
        var (holder, other) = held == "first" ? (w.B, a2) : (a2, w.B);
        switch (come)
        {
            case Come.WithTheChangePruned:
                await w.ActAssertCommitted(new ConfigurePeer(holder, w.Admin, other, PeerAction.Deregister));
                await w.Elapse(TimeSpan.FromDays(91));
                AssertSetup((await w.RunJob(holder, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(held == "first" ? first : second), "the set held to be pruned");

                // K-4: B's deregistration; or the two changes of the restored A's adoption, the set, the label and the deregistration.
                await w.ActAssertCommitted(new ConfigurePeer(holder, w.Admin, other, PeerAction.Register) { AcknowledgedPrunedChanges = held == "first" ? 1 : 5 });
                break;
            case Come.FromASeed or Come.FromABackupOfASeededInstance:
                await w.Heal(a2, w.B);
                await w.Settle(); // so that the restored A holds both changes, and sends the one that the seed lacks.
                await w.Cut(a2, w.B);
                var seeded = await w.Act(new SeedSite(held == "first" ? seedOfFirst : seedOfSecond, w.B) { WallClockOffset = offset });
                AssertSetup(seeded.Step == RestoreStep.Open, $"the seeded instance to open, its exporter out of reach ({seeded.Step})");
                await w.ActAssertCommitted(new SetEmbeddingRole(seeded.Instance, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
                (holder, other) = (seeded.Instance, a2);
                if (come == Come.FromABackupOfASeededInstance)
                {
                    var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(holder)) { Rejoin = true, OpenDegradedIfUnreachable = true });
                    AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restored instance to open ({restored.Step})");
                    holder = restored.Instance;
                }

                break;
        }

        Assert.Equal(held == "first" ? ofFirst : ofSecond, await VectorsOf(w, holder, d.Space, generation.OutputHash));
        await w.Heal(holder, other);

        await w.Pull(holder, other);

        Assert.Equal(held == lower ? DispositionKind.Superseded : DispositionKind.Applied, (await w.Disposition(holder, held == "first" ? second : first))?.Kind);
        Assert.Equal(lower == "first" ? ofFirst : ofSecond, await VectorsOf(w, holder, d.Space, generation.OutputHash));
    }

    // The same where the vectors of the first set took the place of B's own, which were written after both: it is the HLC of the set held that decides, and not that of one it replaced.
    [RuleFact("G-4", "N-2", "N-3")]
    public async Task G4_the_vectors_that_replaced_another_sites_are_judged_by_the_hlc_of_their_own_set()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var generation = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, generation.Generation, d.Space, vectorSeed: 1);
        var ofFirst = await VectorsOf(w, w.A, d.Space, generation.OutputHash);
        await w.Elapse(TimeSpan.FromMinutes(1));
        var a2 = (await w.Restore(new RestoreBackup(backup) { ReplaceInstance = false })).Instance;
        var second = Assert.Single((await EmbedAssertCommitted(w, a2, d.Revision, d.Page, generation.Generation, d.Space, vectorSeed: 2)).Changes);
        await w.Elapse(TimeSpan.FromMinutes(1));
        var ofB = Assert.Single((await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, generation.Generation, d.Space, vectorSeed: 3)).Changes);
        AssertSetup(ofB.Hlc > second.Hlc, "B's own set to be the latest");
        await w.Heal(w.A, w.B);
        await w.Pull(w.B, w.A);
        Assert.Equal(ofFirst, await VectorsOf(w, w.B, d.Space, generation.OutputHash));
        await w.StopInstance(w.A);
        await w.Heal(a2, w.B);
        AssertSetup((await w.Act(new EnableReplication(a2))).Step == RestoreStep.Open, "replication to be enabled");

        await w.Pull(w.B, a2);

        Assert.Equal(DispositionKind.Superseded, (await w.Disposition(w.B, second))?.Kind);
        Assert.Equal(ofFirst, await VectorsOf(w, w.B, d.Space, generation.OutputHash));
    }

    // D-7: "A replay. The row is present with the same origin coordinates: skipped. Only the coordinates are compared. A seed taken while an earlier change in a stream was
    // buffered holds rows that catch-up then replays, and a seeded site has no log to recognise them by." A creates a relation row and then writes its register again; B holds an
    // earlier label of A's in its buffer. A is seeded from B, and the catch-up brings the creation again, of which the row's register holds nothing any more.
    [RuleTheory("D-7", "N-3")]
    [InlineData("ProjectMembership")]
    [InlineData("LocalGroupMembership")]
    [InlineData("LabelAssignment")]
    [InlineData("RoleAssignment")]
    [InlineData("ProjectModelPolicyEntry")]
    [InlineData("ModelProfileAccessEntry")]
    public async Task D7_a_seeded_site_skips_as_a_replay_the_creation_of_a_relation_row_whose_register_was_written_since(string kind)
    {
        await using var w = await ModelWorld();
        var row = await DerivedRow.Create(w, kind);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        var label = await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "waits"));
        var creation = await row.Write(w.A, first: true);
        var update = await row.Write(w.A, first: false);
        AssertSetup(creation.Id == update.Id && creation.Change.Hlc < update.Change.Hlc, "a creation and then an update of the row");
        await w.Settle();
        (await w.Replication(w.B)).AssertBufferHolds(label.Changes[0], BufferReason.UnknownOperation);
        var seed = await w.ExportSeed(w.B);
        var before = (await w.Registers(w.B)).Relations[creation.Id];

        var a2 = (await w.SeedFrom(seed, w.A)).Instance;
        await w.Pull(a2, w.B);

        Assert.Equal(DispositionKind.Replayed, (await w.Disposition(a2, creation.Change))?.Kind);
        Assert.Equal(DispositionKind.Replayed, (await w.Disposition(a2, update.Change))?.Kind);
        Assert.Equal(before, (await w.Registers(a2)).Relations[creation.Id]);
    }

    // N-2, the data model: a membership row is of a local group, and a directory's group is known by what its principal's row records, which a seed carries as it carries the row. A
    // site that holds the group from a seed, or from a backup of a seeded instance, refuses the membership as the site that created the group does.
    [RuleTheory("N-2", "R-3")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task N2_a_seeded_site_knows_a_group_of_the_directory_from_a_local_one(bool throughABackup)
    {
        await using var w = await ModelWorld();
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("user")))).Value;
        var local = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalGroup("local")))).Value;
        var directory = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.DirectoryGroup("ad", "example", "g-1", "of the directory")))).Value;
        await w.Settle();
        var site = (await w.SeedFrom(w.A, w.B)).Instance;
        if (throughABackup)
        {
            site = (await w.Restore(new RestoreBackup(await w.TakeBackup(site)) { Rejoin = true })).Instance;
        }

        foreach (var at in new[] { w.A, site })
        {
            (await w.Act(new SetMember(at, w.Admin, new Relation.LocalGroupMembership(directory, user, true)))).AssertRefused(RefusalKind.Invalid);
        }

        await w.ActAssertCommitted(new SetMember(site, w.Admin, new Relation.LocalGroupMembership(local, user, true)));
    }

    /// <summary>
    /// A creates a row; it reaches B. A is restored from a backup taken before, out of reach, and creates the row again. Then, unless asked not to, the two exchange, so that each
    /// holds both creations. A seed was taken of A after each creation, when A held that one alone.
    /// </summary>
    private sealed record History(SpecWorld World, string Kind, string Lower, SiteRef Restored, SeedRef SeedOfFirst, SeedRef SeedOfSecond, ChangeRef First, ChangeRef Second, TimeSpan Offset)
    {
        public static async Task<History> Create(SpecWorld w, string kind, string lower, bool exchange = true)
        {
            var row = await DerivedRow.Create(w, kind);
            var backup = await w.TakeBackup(w.A);
            await w.Elapse(TimeSpan.FromSeconds(30));
            var first = await row.Write(w.A, first: true);
            var seedOfFirst = await w.ExportSeed(w.A);
            var outputOfFirst = (await w.Registers(w.A)).Generations.Values.SingleOrDefault()?.OutputHash;
            await w.Settle();
            await w.Cut(w.A, w.B);
            await w.Elapse(TimeSpan.FromMinutes(1));
            var offset = lower == "second" ? TimeSpan.FromHours(-1) : TimeSpan.Zero; // on a machine an hour behind, the restored instance stamps on from the backup's last HLC.
            var restored = await w.Restore(new RestoreBackup(backup) { WallClockOffset = offset, Rejoin = !exchange, OpenDegradedIfUnreachable = !exchange });
            var second = await row.Write(restored.Instance, first: false);
            AssertSetup(first.Id == second.Id && first.Change.Coordinates.Origin == second.Change.Coordinates.Origin, "two creations of one row, from one site");
            AssertSetup((lower == "first") == (first.Change.Hlc < second.Change.Hlc), "the order of the two HLCs");
            var seedOfSecond = await w.ExportSeed(restored.Instance);
            var outputOfSecond = (await w.Registers(restored.Instance)).Generations.Values.SingleOrDefault()?.OutputHash;
            if (exchange)
            {
                await w.Heal(restored.Instance, w.B);
                AssertSetup((await w.Act(new EnableReplication(restored.Instance))).Step == RestoreStep.Open, "replication to be enabled");
                await w.Settle();
            }

            return new History(w, kind, lower, restored.Instance, seedOfFirst, seedOfSecond, first.Change, second.Change, offset)
            {
                Row = first.Id,
                OutputOfFirst = outputOfFirst,
                OutputOfSecond = outputOfSecond,
            };
        }

        public EntityId Row { get; private init; }

        public ContentHash? OutputOfFirst { get; private init; }

        public ContentHash? OutputOfSecond { get; private init; }

        /// <summary>
        /// The creation that arrived where the other was held: applied where it is the lower, since it then moves the recorded coordinates, or where its later HLC wins a register;
        /// superseded otherwise. Where the contract's view shows the coordinates, they are those of the lower.
        /// </summary>
        public async Task AssertContest(SiteRef site, ChangeRef arriving)
        {
            var winner = Lower == "first" ? First : Second;
            var hasRegister = Kind is not ("Label" or "ChunkingConfiguration" or "EmbeddingSpace" or "DerivationGeneration");
            Assert.Equal(arriving == winner || hasRegister ? DispositionKind.Applied : DispositionKind.Superseded, (await World.Disposition(site, arriving))?.Kind);
            var rows = await World.Registers(site);
            Coordinates? origin = Kind switch
            {
                "Label" => rows.Labels[Row].Origin,
                "DirectoryPrincipal" => rows.Principals[Row].Origin,
                "ChunkingConfiguration" => rows.ChunkingConfigurations[Row].Origin,
                "EmbeddingSpace" => rows.EmbeddingSpaces[Row].Origin,
                "DerivationGeneration" => rows.Generations[Row].Origin,
                "ProjectModelPolicy" => rows.ProjectModelPolicies[Row].Origin,
                "Setting" or "ModelProfileAccess" or "LocalCredential" => null, // the view shows none; the disposition does.
                _ => rows.Relations[Row].Origin,
            };
            if (origin is { } recorded)
            {
                Assert.Equal(winner.Coordinates, recorded);
            }

            if (Kind == "DirectoryPrincipal")
            {
                Assert.Equal(Lower == "first" ? PrincipalKind.User : PrincipalKind.Group, rows.Principals[Row].Kind); // N-2: a field that is no register follows the creation that wins.
            }

            if (Kind == "DerivationGeneration")
            {
                // G-3: the row records the output of the publication whose coordinates it has, and the chunks held are of that output.
                Assert.Equal(Lower == "first" ? OutputOfFirst : OutputOfSecond, rows.Generations[Row].OutputHash);
                await AssertChunksOnlyUnderRecordedHash(World, site);
            }
        }
    }

    /// <summary>A row of one kind that has a derived identifier, or is keyed by what it belongs to, with what it needs, which both sites hold.</summary>
    private sealed record DerivedRow(
        SpecWorld World, string Kind, EntityRef User, EntityRef Group, EntityRef Profile, EntityRef Project, EntityRef Page, EntityRef Revision, EntityRef Label, EntityRef Configuration)
    {
        public static async Task<DerivedRow> Create(SpecWorld w, string kind)
        {
            var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("user")))).Value;
            var group = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalGroup("group")))).Value;
            var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
            var (project, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
            var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "held"))).Value;
            var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
            await w.Settle();
            return new DerivedRow(w, kind, user, group, profile, project, page, revision, label, configuration);
        }

        /// <summary>Creates the row at <paramref name="site"/>, or writes its register again where the site holds it: its identifier and the change of it.</summary>
        public async Task<(EntityId Id, ChangeRef Change)> Write(SiteRef site, bool first)
        {
            var changes = Kind switch
            {
                "Label" => await Of(new CreateLabel(site, World.Admin, "x")),
                "DirectoryPrincipal" => await Of(new CreatePrincipal(site, World.Admin, first ? new PrincipalSpec.DirectoryUser("ad", "example", "x-1", "one name") : new PrincipalSpec.DirectoryGroup("ad", "example", "x-1", "another"))),
                "ChunkingConfiguration" => await Of(new CreateChunkingConfiguration(site, World.Admin, new ChunkingSettings("words", 300, 500, 30))),
                "EmbeddingSpace" => await Of(new CreateEmbeddingSpace(site, World.Admin, SpaceSpec)),
                "DerivationGeneration" => await Of(new PublishGeneration(site, World.Jobs, Revision, Page, 1, 1, Configuration, first ? Chunks("one", "two") : Chunks("three"))),
                "ProjectMembership" => await Of(Member(new Relation.ProjectMembership(Project, User, first ? ProjectRole.Viewer : ProjectRole.Editor))),
                "LocalGroupMembership" => await Of(Member(new Relation.LocalGroupMembership(Group, User, first))),
                "LabelAssignment" => await Of(Member(new Relation.LabelAssignment(Label, Page, first))),
                "RoleAssignment" => await Of(Member(new Relation.RoleAssignment(User, SystemRole.ProjectCreator, !first))),
                "ProjectModelPolicyEntry" => await Of(Member(new Relation.ProjectModelPolicyEntry(Project, Profile, first))),
                "ModelProfileAccessEntry" => await Of(Member(new Relation.ModelProfileAccessEntry(Profile, User, first))),
                "ProjectModelPolicy" => await Of(new SetPolicy(site, World.Admin, new Policy.ProjectModelPolicy(Project) { IsRestricted = true })),
                "Setting" => await Of(new SetGlobalSetting(site, World.Admin, SettingKeys.ActiveChunkingConfigurationId, Configuration.Id.ToString())),
                "ModelProfileAccess" => await Of(new SetPolicy(site, World.Admin, new Policy.ModelProfileAccess(Profile, true))),
                "LocalCredential" => await Of(new SetCredential(site, World.Admin, User) { Password = "a-test-value" }),
                _ => throw new InvalidOperationException(Kind),
            };
            var type = Kind == "DirectoryPrincipal" ? "Principal" : Kind;
            var envelope = (await World.Log(site)).Changes.Single(c => c.Envelope.EntityType.Name == type && changes.Any(o => o.Id == c.Envelope.Id)).Envelope;
            return (envelope.EntityId, new ChangeRef(envelope.Id, envelope.Coordinates, envelope.Hlc));

            async Task<ValueList<ChangeRef>> Of<T>(SiteWrite<T> write) => (await World.ActAssertCommitted(write)).Changes;
            SetMember Member(Relation relation) => new(site, World.Admin, relation);
        }
    }

    private static async Task<SpecWorld> ModelWorld(string? lowerSite = null)
    {
        var spec = WorldSpec.TwoSites;
        if (lowerSite is not null)
        {
            spec = spec with
            {
                Sites = new ValueList<SiteSpec>([.. spec.Sites.Select(s => s with { Id = s.Name == lowerSite ? SpecWorld.LowSiteId : SpecWorld.HighSiteId })]),
            };
        }

        return SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec, TestContext.Current.CancellationToken));
    }
}
