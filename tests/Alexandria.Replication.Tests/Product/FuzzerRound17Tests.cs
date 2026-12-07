using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's seventeenth round of P0-17, by the numbers of the lead's
// brief: P1, a write that would change nothing at a site with no peer whose acceptance of its time
// is owed (T-5; decisions 65, 68 and 69); P2, what an update lists (D-1; decision 69).
public sealed class FuzzerRound17Tests
{
    private static readonly IReadOnlyList<string> Chunks = ["X"];
    private static readonly TimeSpan PastTheMinimumAge = TimeSpan.FromDays(91);

    /// <summary>
    /// A write that changes nothing where a site holds what it would write (decision 47), or a pass of
    /// retention that finds nothing to purge, which is not a write.
    /// </summary>
    public enum EmptyWrite
    {
        /// <summary>Creating a label the site holds.</summary>
        LabelHeld,

        /// <summary>Publishing again, with the same text, a generation the site published.</summary>
        GenerationPublished,

        /// <summary>A pass of retention with nothing to purge.</summary>
        RetentionWithNothingToPurge,
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // P1 (T-5; decisions 68 and 69): "The event of an acceptance without a peer is itself a change,
    // so a site with no peer writes it in the first write it can stamp even where that write would
    // change nothing else, and accepts the time there." A holds no row for B, seeded from it. B's
    // next stamp is made to take the largest logical counter of a millisecond fifty seconds ahead of
    // A's clock, and A pulls it. A reboots, its wall clock seventy seconds past its own last stamp and
    // its operating system's flag not set: it starts with its time awaiting and its counter
    // exhausted, so the acceptance it owes cannot be stamped. Once its clock has passed that
    // millisecond, A's first write is one that would change nothing: it commits the acceptance's
    // event as its one change, with its HLC, the time is accepted there, and the next write carries
    // no event. (A pass of retention with nothing to purge is not a write: see the guard below.)
    [Theory]
    [InlineData(EmptyWrite.LabelHeld)]
    [InlineData(EmptyWrite.GenerationPublished)]
    public async Task Finding_P1_a_write_that_changes_nothing_else_at_a_site_with_no_peer_owing_its_acceptance_writes_the_event_and_accepts(EmptyWrite write)
    {
        var (a, b, held) = await NoPeerOwingItsAcceptance();
        await using var siteA = a;
        await using var siteB = b;
        var now = a.Clock.GetUtcNow();
        var incarnation = (await a.Read(r => r.Counter(default)))!.Incarnation!.Value;

        var done = await Make(a, held, write);

        Assert.Null(done.Refusal);
        Assert.False(done.KeptNothing);
        Assert.Equal(Expected(held, write), done.Result);
        var change = Assert.Single(done.Changes);
        var accepted = Assert.Single(await AcceptedWithoutPeer(a));
        Assert.Equal((EntityKind.AuditEvent, accepted.Id), (change.EntityType, change.EntityId));
        var hlc = new Hlc(now.ToUnixTimeMilliseconds(), 0, DirectSite.SiteA, incarnation);
        Assert.Equal(hlc, change.Hlc);
        Assert.Equal(hlc, done.Hlc);
        var counter = (await a.Read(r => r.Counter(default)))!;
        Assert.Equal(now, counter.AcceptedWallClock);
        Assert.Equal(a.Clock.CurrentBoot, counter.AcceptedBoot);

        var next = await a.Site.CreateProject(held.Admin, "after", "After", Cancel);

        Assert.Equal(EntityKind.Project, Assert.Single(next.Changes).EntityType);
        Assert.Single(await AcceptedWithoutPeer(a));
    }

    // P1, the other half of the rule, kept (T-5; decisions 66 and 68): "Where the operating system
    // reports the clock synchronised at such a write, no event is owed and the write changes nothing,
    // so no time is accepted." The same writes, with the flag set, keep nothing and accept no time,
    // at the site with no peer above as at a site with a peer whose time awaits corroboration after a
    // reboot. Once the flag is cleared, the next write at the site with a peer is refused as
    // uncorroborated, and the next at the site with no peer carries the acceptance's event first.
    [Theory]
    [InlineData(EmptyWrite.LabelHeld, true)]
    [InlineData(EmptyWrite.GenerationPublished, true)]
    [InlineData(EmptyWrite.RetentionWithNothingToPurge, true)]
    [InlineData(EmptyWrite.LabelHeld, false)]
    [InlineData(EmptyWrite.GenerationPublished, false)]
    [InlineData(EmptyWrite.RetentionWithNothingToPurge, false)]
    public async Task Finding_P1_a_write_that_changes_nothing_with_the_flag_set_keeps_nothing_and_accepts_no_time(EmptyWrite write, bool withPeer)
    {
        var (a, b, held) = withPeer ? await PeerAwaitingCorroboration() : await NoPeerOwingItsAcceptance();
        await using var siteA = a;
        await using var siteB = b;
        var log = await a.Read(r => r.Changes(default));
        var before = (await a.Read(r => r.Counter(default)))!;
        a.Clock.IsSynchronised = true;

        var done = await Make(a, held, write);

        Assert.Null(done.Refusal);
        Assert.True(done.KeptNothing);
        Assert.Empty(done.Changes);
        Assert.Null(done.Hlc);
        Assert.Equal(Expected(held, write), done.Result);
        Assert.Equal(log, await a.Read(r => r.Changes(default)));
        var counter = (await a.Read(r => r.Counter(default)))!;
        Assert.Equal((before.AcceptedWallClock, before.AcceptedBoot), (counter.AcceptedWallClock, counter.AcceptedBoot));
        Assert.NotEqual(a.Clock.CurrentBoot, counter.AcceptedBoot);

        a.Clock.IsSynchronised = false;
        var next = await a.Site.CreateProject(held.Admin, "after", "After", Cancel);

        if (withPeer)
        {
            Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockUncorroborated), next.Refusal);
        }
        else
        {
            Assert.Equal(new[] { EntityKind.AuditEvent, EntityKind.Project }, next.Changes.Select(c => c.EntityType));
            Assert.Equal(Assert.Single(await AcceptedWithoutPeer(a)).Id, next.Changes[0].EntityId);
        }
    }

    // P1, the two checks, kept (T-5; decision 68): the check that opens an expunge, or a request for
    // every conversation of a principal, judges that write's refusals, the guard among them, and keeps
    // nothing, so that a write refused before its first purge keeps nothing. At the site with no peer
    // owing its acceptance, the event is written first in the write's first purge, in that purge's
    // transaction, and the write reports it among its changes; the time is accepted there.
    [Theory]
    [InlineData("expunge")]
    [InlineData("conversations")]
    public async Task Finding_P1_a_write_opened_by_a_check_at_a_site_with_no_peer_owing_its_acceptance_writes_the_event_first_in_its_first_purge(string write)
    {
        var (a, b, held) = await NoPeerOwingItsAcceptance();
        await using var siteA = a;
        await using var siteB = b;

        var done = write == "expunge"
            ? await a.Site.Expunge(held.Admin, [held.Root], "removed", Cancel)
            : await a.Site.ExpungeConversationsOf(held.Admin, new ConversationRequest(held.Admin.Id), "removed", Cancel);

        Assert.Null(done.Refusal);
        var accepted = Assert.Single(await AcceptedWithoutPeer(a));
        var (first, purge) = (done.Changes[0], done.Changes[1]);
        Assert.Equal((EntityKind.AuditEvent, accepted.Id), (first.EntityType, first.EntityId));
        Assert.Equal(OperationKind.Purge, purge.Operation);
        Assert.Equal(write == "expunge" ? held.Root : held.Conversation, new EntityRef(purge.EntityType, purge.EntityId));
        Assert.Equal(first.Hlc, purge.Hlc);
        Assert.Equal(a.Clock.CurrentBoot, (await a.Read(r => r.Counter(default)))!.AcceptedBoot);
    }

    // P1, the retention pass (T-5; decision 68, as the lead ruled it): "the first write it can stamp".
    // A pass of a job that finds nothing to do is not a write, as the check that opens an expunge is
    // not. At the site with no peer owing its acceptance, its flag not set, a pass with nothing to
    // purge logs nothing and accepts no time, and the next local write commits the acceptance's
    // event first.
    [Fact]
    public async Task Finding_P1_a_retention_pass_with_nothing_to_purge_is_not_a_write_and_the_next_write_writes_the_event_first()
    {
        var (a, b, held) = await NoPeerOwingItsAcceptance();
        await using var siteA = a;
        await using var siteB = b;
        var log = await a.Read(r => r.Changes(default));
        var before = (await a.Read(r => r.Counter(default)))!;

        var pass = await a.Site.RunRetention(Cancel);

        Assert.Null(pass.StoppedBy);
        Assert.Empty(pass.Purged);
        Assert.Empty(pass.Changes);
        Assert.Equal(log, await a.Read(r => r.Changes(default)));
        Assert.Empty(await AcceptedWithoutPeer(a));
        var counter = (await a.Read(r => r.Counter(default)))!;
        Assert.Equal((before.AcceptedWallClock, before.AcceptedBoot), (counter.AcceptedWallClock, counter.AcceptedBoot));
        Assert.NotEqual(a.Clock.CurrentBoot, counter.AcceptedBoot);

        var next = await a.Site.CreateProject(held.Admin, "after", "After", Cancel);

        Assert.Equal(new[] { EntityKind.AuditEvent, EntityKind.Project }, next.Changes.Select(c => c.EntityType));
        Assert.Equal(Assert.Single(await AcceptedWithoutPeer(a)).Id, next.Changes[0].EntityId);
        Assert.Equal(a.Clock.CurrentBoot, (await a.Read(r => r.Counter(default)))!.AcceptedBoot);
    }

    // P1, a retention pass that has something to purge (T-5; decision 68): its purge is a write, the
    // first A can stamp, and carries the acceptance's event first, in its transaction; the time is
    // accepted there. A's page, deleted and aged past the minimum age before the rest of the setup,
    // is what it purges.
    [Fact]
    public async Task Finding_P1_a_retention_pass_that_purges_at_a_site_with_no_peer_owing_its_acceptance_writes_the_event_first_in_its_purge()
    {
        var (a, b, held) = await NoPeerOwingItsAcceptance(deleteAndAgeTheRoot: true);
        await using var siteA = a;
        await using var siteB = b;

        var pass = await a.Site.RunRetention(Cancel);

        Assert.Null(pass.StoppedBy);
        Assert.Equal(new[] { held.Root }, pass.Purged);
        var accepted = Assert.Single(await AcceptedWithoutPeer(a));
        var (first, purge) = (pass.Changes[0], pass.Changes[1]);
        Assert.Equal((EntityKind.AuditEvent, accepted.Id), (first.EntityType, first.EntityId));
        Assert.Equal(OperationKind.Purge, purge.Operation);
        Assert.Equal(held.Root, new EntityRef(purge.EntityType, purge.EntityId));
        Assert.Equal(first.Hlc, purge.Hlc);
        Assert.Equal(a.Clock.CurrentBoot, (await a.Read(r => r.Counter(default)))!.AcceptedBoot);
    }

    // P2 (D-1; decision 69): "Nor does an update list again what the row's creation listed, the
    // principal of a credential, the project of a project's policy or the profile of a profile's
    // access restriction: it lists only what it newly names, a requested parent or a default
    // profile." A project's policy is created listing its project and the default profile it names,
    // or its project alone where it names none; an update lists the default profile it names and
    // nothing else, and nothing where it names none or clears the default.
    [Fact]
    public async Task Finding_P2_an_update_of_a_projects_policy_lists_only_a_default_profile_it_names()
    {
        await using var a = await DirectSite.Create(DirectSite.SiteA, "A", machine: 1);
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var project = (await a.Site.CreateProject(admin, "docs", "Documents", Cancel)).AssertCommitted();
        var bare = (await a.Site.CreateProject(admin, "bare", "Bare", Cancel)).AssertCommitted();
        var chat = await Profile(a, admin, "Chat");
        var other = await Profile(a, admin, "Other");

        var created = await a.Site.SetProjectPolicy(admin, project.Id, new FieldValue<bool>(true), new FieldValue<EntityId?>(chat.Id), Cancel);
        var createdBare = await a.Site.SetProjectPolicy(admin, bare.Id, new FieldValue<bool>(true), null, Cancel);
        var named = await a.Site.SetProjectPolicy(admin, project.Id, null, new FieldValue<EntityId?>(other.Id), Cancel);
        var restricted = await a.Site.SetProjectPolicy(admin, project.Id, new FieldValue<bool>(false), null, Cancel);
        var cleared = await a.Site.SetProjectPolicy(admin, project.Id, null, new FieldValue<EntityId?>(null), Cancel);

        AssertLogged(created, EntityKind.ProjectModelPolicy, OperationKind.Create, project, chat);
        AssertLogged(createdBare, EntityKind.ProjectModelPolicy, OperationKind.Create, bare);
        AssertLogged(named, EntityKind.ProjectModelPolicy, OperationKind.Update, other);
        AssertLogged(restricted, EntityKind.ProjectModelPolicy, OperationKind.Update);
        AssertLogged(cleared, EntityKind.ProjectModelPolicy, OperationKind.Update);
    }

    // P2, the profile's access restriction: created listing its profile, updated listing nothing.
    [Fact]
    public async Task Finding_P2_an_update_of_a_profiles_access_restriction_lists_nothing()
    {
        await using var a = await DirectSite.Create(DirectSite.SiteA, "A", machine: 1);
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var chat = await Profile(a, admin, "Chat");

        var created = await a.Site.SetProfileAccess(admin, chat.Id, true, Cancel);
        var updated = await a.Site.SetProfileAccess(admin, chat.Id, false, Cancel);

        AssertLogged(created, EntityKind.ModelProfileAccess, OperationKind.Create, chat);
        AssertLogged(updated, EntityKind.ModelProfileAccess, OperationKind.Update);
    }

    // P2, the relation rows (D-1, D-7): "a later write to a row the receiver already holds is an
    // update". The write that creates a relation row lists what it relates; a later write to its
    // register lists nothing, the pair being fixed by the row's identifier.
    [Theory]
    [InlineData("project member")]
    [InlineData("group member")]
    [InlineData("label")]
    [InlineData("role")]
    [InlineData("policy entry")]
    [InlineData("access entry")]
    public async Task Finding_P2_an_update_of_a_relation_row_lists_nothing_its_creation_listed(string relation)
    {
        await using var a = await DirectSite.Create(DirectSite.SiteA, "A", machine: 1);
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var project = (await a.Site.CreateProject(admin, "docs", "Documents", Cancel)).AssertCommitted();
        var (page, _) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var label = (await a.Site.CreateLabel(admin, "ops", Cancel)).AssertCommitted();
        var user = (await a.Site.CreatePrincipal(admin, new PrincipalRequest(PrincipalKind.User, "Reader"), Cancel)).AssertCommitted();
        var group = (await a.Site.CreatePrincipal(admin, new PrincipalRequest(PrincipalKind.Group, "Readers"), Cancel)).AssertCommitted();
        var chat = await Profile(a, admin, "Chat");
        var row = relation switch
        {
            "project member" => new Relation(
                EntityKind.ProjectMembership,
                new MemberRequest.ProjectMember(project.Id, user.Id, ProjectRole.Viewer),
                new MemberRequest.ProjectMember(project.Id, user.Id, ProjectRole.None),
                [project, user]),
            "group member" => new Relation(
                EntityKind.LocalGroupMembership,
                new MemberRequest.GroupMember(group.Id, user.Id, true),
                new MemberRequest.GroupMember(group.Id, user.Id, false),
                [group, user]),
            "label" => new Relation(
                EntityKind.LabelAssignment, new MemberRequest.LabelAssigned(label.Id, page, true), new MemberRequest.LabelAssigned(label.Id, page, false), [label, page]),
            "role" => new Relation(
                EntityKind.RoleAssignment,
                new MemberRequest.RoleHeld(user.Id, SystemRole.ProjectCreator, false),
                new MemberRequest.RoleHeld(user.Id, SystemRole.ProjectCreator, true),
                [user]),
            "policy entry" => new Relation(
                EntityKind.ProjectModelPolicyEntry,
                new MemberRequest.ProjectProfile(project.Id, chat.Id, true),
                new MemberRequest.ProjectProfile(project.Id, chat.Id, false),
                [project, chat]),
            _ => new Relation(
                EntityKind.ModelProfileAccessEntry,
                new MemberRequest.ProfilePrincipal(chat.Id, user.Id, true),
                new MemberRequest.ProfilePrincipal(chat.Id, user.Id, false),
                [chat, user]),
        };

        var created = await a.Site.SetMember(admin, row.Create, Cancel);
        var updated = await a.Site.SetMember(admin, row.Update, Cancel);

        AssertLogged(created, row.Kind, OperationKind.SetMember, [.. row.Relates]);
        AssertLogged(updated, row.Kind, OperationKind.SetMember);
        Assert.Equal(created.Result, updated.Result);
    }

    private static async Task<EntityRef> Profile(DirectSite site, EntityRef admin, string name) =>
        (await site.Site.CreateModelProfile(admin, new ProfileRequest(name, ModelRole.Chat, ModelBackend.Builtin, name.ToLowerInvariant(), null, false), Cancel)).AssertCommitted();

    /// <summary>The write committed one change of the kind, of the operation, listing the dependencies and no others.</summary>
    private static void AssertLogged<T>(LocalWriteOutcome<T> outcome, EntityKind kind, OperationKind operation, params EntityRef[] dependencies)
    {
        Assert.True(outcome.IsCommitted, $"Expected the write to commit, but it was refused: {outcome.Refusal}.");
        var change = Assert.Single(outcome.Changes, c => c.EntityType == kind);
        Assert.Equal(operation, change.Operation);
        Assert.Equal(dependencies.Order().ToArray(), change.Dependencies.Order().ToArray());
    }

    // A, initialised, holding what the writes find there; B seeded from A, so that A holds no peer row
    // and B holds A. B's next stamp takes the largest logical counter of the millisecond fifty seconds
    // ahead of A's clock, and A, thirty seconds after B was seeded, pulls it. A reboots forty seconds
    // later, seventy seconds past its own last stamp, its flag not set: its time awaits, it has no
    // peer, and its counter is exhausted, so it starts refusing writes for the counter. Eleven seconds
    // later its clock has passed that millisecond, and a write can be stamped. Where asked, A first
    // deletes the page it holds, and both clocks then run past the minimum age of retention, so that
    // A's retention has that page to purge.
    private static async Task<(DirectSite A, DirectSite B, Held Held)> NoPeerOwingItsAcceptance(bool deleteAndAgeTheRoot = false)
    {
        var a = await DirectSite.Create(DirectSite.SiteA, "A", machine: 1);
        var b = await DirectSite.Create(DirectSite.SiteB, "B", machine: 2);
        var bootstrap = await a.Site.Initialise(Cancel);
        var held = await Hold(a, bootstrap.Administrator, bootstrap.Jobs);
        if (deleteAndAgeTheRoot)
        {
            (await a.Site.Delete(held.Admin, held.Root, Cancel)).AssertCommitted();
            a.Clock.Advance(PastTheMinimumAge);
            b.Clock.Advance(PastTheMinimumAge);
        }

        await b.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        AssertSetup((await b.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "B, seeded from A, to open");
        AssertSetup((await a.Read(r => r.Peers(default))).Count == 0, "A to hold no peer row");

        a.Clock.Advance(TimeSpan.FromSeconds(30));
        b.Clock.Advance(TimeSpan.FromSeconds(30));
        var incarnationB = (await b.Read(r => r.Counter(default)))!.Incarnation!.Value;
        var ahead = a.Clock.GetUtcNow().AddSeconds(50).ToUnixTimeMilliseconds();
        await b.Store.Transactions.Run(new SetClock(new Hlc(ahead, uint.MaxValue - 1, DirectSite.SiteB, incarnationB)), Cancel);
        var full = (await b.Site.CreateProject(bootstrap.Administrator, "b2", "At B", Cancel)).AssertCommittedHlc();
        AssertSetup(full.Logical == uint.MaxValue, "B's write to take the largest logical counter");
        await a.PullFrom(b);
        AssertSetup((await a.Read(r => r.Counter(default)))!.LastHlc == full, "A's clock to stand at B's write");

        await Reboot(a, TimeSpan.FromSeconds(40), synchronised: false);
        AssertSetup(
            (await a.Site.ObserveReplication(Cancel)).ReadOnly == ReadOnlyCause.LogicalCounterExhausted,
            "A, rebooted, to refuse writes for its exhausted counter");
        a.Clock.Advance(TimeSpan.FromSeconds(11));
        AssertSetup((await a.Site.ObserveReplication(Cancel)).ReadOnly is null, "A to be able to stamp a write");
        AssertSetup((await AcceptedWithoutPeer(a)).Count == 0, "A to have accepted no time without a peer yet");
        return (a, b, held);
    }

    // A, registering B, and B seeded from it; A holds what the writes find there and reboots two
    // minutes later, its flag not set: its time awaits corroboration, and its writes are refused.
    private static async Task<(DirectSite A, DirectSite B, Held Held)> PeerAwaitingCorroboration()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        var held = await Hold(a, admin, a.Jobs!.Value);
        await Reboot(a, TimeSpan.FromMinutes(2), synchronised: false);
        AssertSetup((await a.Site.ObserveReplication(Cancel)).ReadOnly == ReadOnlyCause.ClockUncorroborated, "A, rebooted, to await corroboration");
        return (a, b, held);
    }

    // What the writes find at A: a label, a generation of a page's first revision that A published,
    // and a conversation of the administrator's. Each of the writes changes nothing there while A's
    // time is accepted.
    private static async Task<Held> Hold(DirectSite a, EntityRef admin, EntityRef jobs)
    {
        var label = (await a.Site.CreateLabel(admin, "ops", Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(admin, new ChunkingSettingsRequest("words", 200, 400, 20), Cancel)).AssertCommitted();
        var project = (await a.Site.CreateProject(admin, "docs", "Documents", Cancel)).AssertCommitted();
        var (page, first) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var generation = (await a.Site.PublishGeneration(jobs, first, page, 1, 1, configuration.Id, Chunks, Cancel)).AssertCommitted().Generation;
        var conversation = (await a.Site.CreateConversation(admin, ConversationKind.General, "Chat", null, Cancel)).AssertCommitted();
        var held = new Held(admin, jobs, label, first, page, configuration.Id, generation, conversation);
        foreach (var write in Enum.GetValues<EmptyWrite>())
        {
            var done = await Make(a, held, write);
            AssertSetup(done.Refusal is null && done.KeptNothing && Equals(done.Result, Expected(held, write)), $"{write} to change nothing at A");
        }

        return held;
    }

    private static async Task<Done> Make(DirectSite a, Held held, EmptyWrite write)
    {
        switch (write)
        {
            case EmptyWrite.LabelHeld:
                var label = await a.Site.CreateLabel(held.Admin, "ops", Cancel);
                return new Done(label.Refusal, label.Result, label.Changes, label.Hlc, label.KeptNothing);
            case EmptyWrite.GenerationPublished:
                var again = await a.Site.PublishGeneration(held.Jobs, held.Source, held.Root, 1, 1, held.Configuration, Chunks, Cancel);
                return new Done(again.Refusal, again.Result?.Generation, again.Changes, again.Hlc, again.KeptNothing);
            default:
                var pass = await a.Site.RunRetention(Cancel);
                return new Done(
                    pass.StoppedBy,
                    pass.Purged.Count == 0 ? null : pass.Purged[0],
                    pass.Changes,
                    pass.Changes.Count == 0 ? null : pass.Changes[^1].Hlc,
                    pass.StoppedBy is null && pass.Changes.Count == 0);
        }
    }

    private static EntityRef? Expected(Held held, EmptyWrite write) => write switch
    {
        EmptyWrite.LabelHeld => held.Label,
        EmptyWrite.GenerationPublished => held.Generation,
        _ => null,
    };

    private static async Task Reboot(DirectSite site, TimeSpan downtime, bool synchronised)
    {
        await site.Site.Stop(Cancel);
        site.Clock.Reboot(downtime);
        site.Clock.IsSynchronised = synchronised;
        await site.Site.Start(null, Cancel);
    }

    private static async Task<IReadOnlyList<AuditEventRow>> AcceptedWithoutPeer(DirectSite site) =>
        [.. (await site.Read(r => r.All<AuditEventRow>(default))).Where(e => e.Action == AuditActions.ClockAcceptedWithoutPeer)];

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>What the writes find at A, and who makes them.</summary>
    private sealed record Held(
        EntityRef Admin, EntityRef Jobs, EntityRef Label, EntityRef Source, EntityRef Root, EntityId Configuration, EntityRef Generation, EntityRef Conversation);

    /// <summary>A relation row: its kind, the write that creates it, a later write to its register, and what it relates.</summary>
    private sealed record Relation(EntityKind Kind, MemberRequest Create, MemberRequest Update, IReadOnlyList<EntityRef> Relates);

    /// <summary>What a write did, in the terms its caller is told: its refusal, its result, the changes it committed and their HLC, and whether it kept nothing.</summary>
    private sealed record Done(WriteRefusal? Refusal, EntityRef? Result, IReadOnlyList<ChangeEnvelope> Changes, Hlc? Hlc, bool KeptNothing);

    private sealed class SetClock(Hlc hlc) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            Task.FromResult(TransactionEnd<bool>.Committed(true, counter! with { LastHlc = hlc }));
    }
}
