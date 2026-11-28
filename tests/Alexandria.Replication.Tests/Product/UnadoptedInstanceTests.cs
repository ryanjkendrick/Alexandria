using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The fuzzer's 59 (decision 49): an exception is never an answer. Every action of the contract on an
// instance that has adopted no incarnation gives an outcome or a refusal and none throws: one loaded
// whose adoption was refused as uncorroborated, and one stopped by the pruned-history check.
public sealed class UnadoptedInstanceTests
{
    public static TheoryData<string> Kinds => new("loaded", "pruned history");

    // Each action in turn on the unadopted instance A#2: the writes, refused as not adopted; the
    // administration, the jobs, the clocks, the exchanges as puller and responder, the forgeries, the
    // observations; then the backup, seed and instance actions, the ones that replace it last.
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Every_action_on_an_instance_that_adopted_no_incarnation_gives_an_outcome_or_a_refusal(string kind)
    {
        var (w, a2, b, held) = kind == "loaded" ? await Loaded() : await StoppedForPrunedHistory();
        await using var _ = w;
        AssertSetup((await w.Replication(a2)).CurrentIncarnation == default, $"A#2 to have adopted no incarnation ({kind})");
        var admin = w.Admin;
        var steps = new List<(string Action, Func<Task<string>> Run)>
        {
            ("CreatePrincipal", () => Write(w, new CreatePrincipal(a2, admin, new PrincipalSpec.LocalUser("U")))),
            ("UpdatePrincipal", () => Write(w, new UpdatePrincipal(a2, admin, admin) { DisplayName = "Admin" })),
            ("SetCredential", () => Write(w, new SetCredential(a2, admin, admin) { Password = "a-test-value-only" })),
            ("SetMember", () => Write(w, new SetMember(a2, admin, new Relation.ProjectMembership(held.Project, admin, ProjectRole.Editor)))),
            ("CreateModelProfile", () => Write(w, new CreateModelProfile(a2, admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))),
            ("UpdateModelProfile", () => Write(w, new UpdateModelProfile(a2, admin, held.Profile) { IsRetired = true })),
            ("SetPolicy", () => Write(w, new SetPolicy(a2, admin, new Policy.ProjectModelPolicy(held.Project) { IsRestricted = true }))),
            ("WriteAuditEvent", () => Write(w, new WriteAuditEvent(a2, admin, AuditClass.Activity, "viewed") { Target = held.Page })),
            ("CreateProject", () => Write(w, new CreateProject(a2, admin, "other", "Other"))),
            ("UpdateProject", () => Write(w, new UpdateProject(a2, admin, held.Project) { Name = "Renamed" })),
            ("CreatePage", () => Write(w, new CreatePage(a2, admin, held.Project, "Another", "Text"))),
            ("UpdatePage", () => Write(w, new UpdatePage(a2, admin, held.Page) { Title = "Retitled" })),
            ("CreateDocument", () => Write(w, new CreateDocument(a2, admin, held.Project, "Doc", "doc.txt", "bytes"))),
            ("UpdateDocument", () => Write(w, new UpdateDocument(a2, admin, held.Document) { Title = "Retitled" })),
            ("Move", () => Write(w, new Move(a2, admin, held.Page, held.Project))),
            ("AddRevision", () => Write(w, new AddRevision(a2, admin, held.Page, held.Revision, "second"))),
            ("AddAttachment", () => Write(w, new AddAttachment(a2, admin, held.Page, "b.txt", "bytes"))),
            ("Delete", () => Write(w, new Delete(a2, admin, held.Page))),
            ("Restore", () => Write(w, new Restore(a2, admin, held.Page))),
            ("CreateLabel", () => Write(w, new CreateLabel(a2, admin, "Label"))),
            ("CreateChunkingConfiguration", () => Write(w, new CreateChunkingConfiguration(a2, admin, new ChunkingSettings("words", 100, 120, 10)))),
            ("CreateEmbeddingSpace", () => Write(w, new CreateEmbeddingSpace(a2, admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "other-model", "mean", 4)))),
            ("SetGlobalSetting", () => Write(w, new SetGlobalSetting(a2, admin, "Greeting", "Hello"))),
            ("SetEmbeddingRole", () => Write(w, new SetEmbeddingRole(a2, admin, held.Space, held.Profile, EmbeddingSpaceRole.Active))),
            ("PublishGeneration", () => Write(w, new PublishGeneration(a2, w.Jobs, held.Revision, held.Page, 1, 1, held.Configuration, new ValueList<string>(["text"])))),
            ("PublishEmbeddings", () => Write(w, new PublishEmbeddings(a2, w.Jobs, held.Revision, held.Page, new EntityRef(EntityKind.DerivationGeneration, held.Revision.Id), held.Space))),
            ("CreateConversation", () => Write(w, new CreateConversation(a2, admin, ConversationKind.General))),
            ("AddMessage", () => Write(w, new AddMessage(a2, admin, held.Conversation, MessageRole.User, "question"))),
            ("Expunge", () => Write(w, new Expunge(a2, admin, ExpungeTarget.Of(held.Page), "removed"))),
            ("DeleteConversation", () => Write(w, new DeleteConversation(a2, admin, held.Conversation))),
            ("DismissConversationFlag", () => Write(w, new DismissConversationFlag(a2, admin, held.Conversation, held.Page))),
            ("ConfigurePeer Disable", () => Write(w, new ConfigurePeer(a2, admin, b, PeerAction.Disable))),
            ("ConfigurePeer Deregister", () => Write(w, new ConfigurePeer(a2, admin, b, PeerAction.Deregister))),
            ("AcceptSkew", () => Write(w, new AcceptSkew(a2, admin, b))),
            ("RunJob Retention", () => Job(w, a2, SiteJob.Retention)),
            ("RunJob ChangeLogPruning", () => Job(w, a2, SiteJob.ChangeLogPruning)),
            ("RunJob ChunkCollection", () => Job(w, a2, SiteJob.ChunkCollection)),
            ("RunJob EmbeddingReconciler", () => Job(w, a2, SiteJob.EmbeddingReconciler)),
            ("SetBuild", () => Done(w.Act(new SetBuild(a2, SiteBuild.Current)))),
            ("ChangeClock Elapse", () => Done(w.Act(new ChangeClock(a2, new ClockStep.Elapse(TimeSpan.FromMinutes(1)))))),
            ("ChangeClock JumpWallClock", () => Done(w.Act(new ChangeClock(a2, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(1)))))),
            ("ChangeClock Suspend", () => Done(w.Act(new ChangeClock(a2, new ClockStep.Suspend(TimeSpan.FromMinutes(1)))))),
            ("ChangeClock SetOperatingSystemSynchronised", () => Done(w.Act(new ChangeClock(a2, new ClockStep.SetOperatingSystemSynchronised(false))))),
            ("ChangeClock RestartService", () => Done(w.Act(new ChangeClock(a2, new ClockStep.RestartService(TimeSpan.FromSeconds(5)))))),
            ("ChangeClock Reboot", () => Done(w.Act(new ChangeClock(a2, new ClockStep.Reboot(TimeSpan.FromSeconds(5), OperatingSystemSynchronised: false))))),
            ("SetLink", () => Done(w.Act(SetLink.Heal(a2, b)))),
            ("Pull A#2<-B Everything", () => Delivery(w.Act(Pull.Everything(a2, b)))),
            ("Pull A#2<-B HandshakeOnly", () => Delivery(w.Act(new Pull(a2, b, new PullSelection.HandshakeOnly())))),
            ("Pull B<-A#2", () => Delivery(w.Act(Pull.Everything(b, a2)))),
            ("Settle", async () => $"{(await w.Settle()).Count} exchanges"),
            ("DeliverForged", () => Delivery(w.Act(new DeliverForged(a2, held.Change, new Forgery.OtherCoordinates())))),
            ("Observe State", async () => $"{(await w.State(a2)).Registers.Pages.Count} pages"),
            ("Observe RecomputedProjections", async () => $"{(await w.RecomputedProjections(a2)).Projects.Count} projects"),
            ("Observe Derived", async () => $"{(await w.Derived(a2)).Spaces.Count} spaces"),
            ("Observe Replication", async () => $"{(await w.Replication(a2)).Mode}"),
            ("Observe Log", async () => $"{(await w.Log(a2)).Changes.Count} changes"),
            ("Observe Report", async () => $"{(await w.Report(a2)).Alerts.Count} alerts"),
            ("Observe Removals", async () => $"{(await w.Removals(a2)).Count} removals"),
            ("Observe FindText", async () => $"{(await w.FindText(a2, "Text")).Found.Count} found"),
            ("EnableReplication", () => Restored(w.Act(new EnableReplication(a2)))),
            ("CompleteRestore", () => Restored(w.Act(new CompleteRestore(a2)))),
            ("StopInstance", () => Done(w.Act(new StopInstance(a2)))),
            ("StartInstance", () => Done(w.Act(new StartInstance(a2)))),
            ("TakeBackup", async () => $"backup {(await w.TakeBackup(a2)).Number}"),
            ("ExportSeed", () => ExportRefused(w, a2)),
            ("RestoreBackup of its backup", async () => await Restored(w.Restore(new RestoreBackup(await w.TakeBackup(a2)) { Rejoin = true, ReplaceInstance = false }))),
            ("SeedSite rebuilding it", async () => await Restored(w.SeedFrom(await w.ExportSeed(b), a2))),
        };

        var table = new List<string>();
        var threw = new List<string>();
        var writesNotRefused = new List<string>();
        foreach (var (action, run) in steps)
        {
            try
            {
                var outcome = await run();
                table.Add($"{action}: {outcome}");
                if (outcome.StartsWith(WritePrefix, StringComparison.Ordinal) && outcome != WritePrefix + "refused NotAdopted")
                {
                    writesNotRefused.Add(action);
                }
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException)
            {
                table.Add($"{action}: THREW {e.GetType().Name}: {e.Message}");
                threw.Add(action);
            }
        }

        var described = string.Join(Environment.NewLine, table);
        TestContext.Current.TestOutputHelper?.WriteLine(described);
        Assert.True(threw.Count == 0, $"An exception is never an answer, but {string.Join(", ", threw)} threw:{Environment.NewLine}{described}");
        Assert.True(writesNotRefused.Count == 0, $"I-9: every write is refused as not adopted, but not {string.Join(", ", writesNotRefused)}:{Environment.NewLine}{described}");
    }

    private const string WritePrefix = "write ";

    /// <summary>
    /// The seed export, which the product refuses as not adopted. The contract's export has no refusal
    /// to carry, so the product's adapter raises the product's refusal as an error naming it: that, and
    /// no other exception, is the answer here.
    /// </summary>
    private static async Task<string> ExportRefused(SpecWorld w, SiteRef site)
    {
        try
        {
            return $"seed {(await w.ExportSeed(site)).Number}";
        }
        catch (InvalidOperationException e) when (e.Message.StartsWith("The product refused the seed export as not adopted", StringComparison.Ordinal))
        {
            return "refused NotAdopted by the product (the contract's ExportSeed has no refusal to carry it)";
        }
    }

    /// <summary>
    /// A#2, a restore of A whose adoption is refused as uncorroborated: two hours after its backup, on a
    /// machine whose clock the operating system does not vouch for, and cut off from B.
    /// </summary>
    private static async Task<(SpecWorld World, SiteRef Instance, SiteRef Peer, Held Held)> Loaded()
    {
        var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>([new SiteSpec("A") { OperatingSystemSynchronised = false }, new SiteSpec("B")]),
        });
        var held = await Hold(w);
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);
        var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(refused is { Step: RestoreStep.Replaying, Refusal: not null }, $"the adoption to be refused ({refused.Step})");
        return (w, refused.Instance, w.B, held);
    }

    /// <summary>A#2, a restore of A that B, seeded again since A's backup, can no longer serve: stopped at step 3.</summary>
    private static async Task<(SpecWorld World, SiteRef Instance, SiteRef Peer, Held Held)> StoppedForPrunedHistory()
    {
        var w = await SpecWorld.TwoSites();
        var held = await Hold(w);
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, held.Page) { Title = "after the backup" });
        await w.Settle();
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.PrunedHistory, $"the restore to stop for pruned history ({restored.Step})");
        return (w, restored.Instance, b2, held);
    }

    private static async Task<Held> Hold(SpecWorld w)
    {
        await w.Settle();
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Page", "Text"))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project.Value, "Doc", "doc.txt", "bytes"))).Value.Document;
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "embed-model", "mean", 4)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "embed-model") { EmbeddingSpace = space }))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 50, 60, 5)))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        return new Held(project.Value, page.Page, page.Revision, document, space, profile, configuration, conversation, project.Last());
    }

    private static async Task<string> Write<T>(SpecWorld w, SiteWrite<T> write)
    {
        var outcome = await w.Act(write);
        return WritePrefix + (outcome.Refusal is { } refusal ? $"refused {refusal.Kind}{(refusal.ReadOnlyReason is { } reason ? $" ({reason})" : string.Empty)}" : "committed");
    }

    private static async Task<string> Job(SpecWorld w, SiteRef site, SiteJob job)
    {
        var report = await w.RunJob(site, job);
        return $"ran: {report.PurgesIssued.Count} purges, {report.ChangesPruned.Count} pruned, {report.GenerationsCollected.Count} collected, {report.VectorsRemoved.Count} vectors removed";
    }

    private static async Task<string> Done(Task<Done> action)
    {
        await action;
        return "done";
    }

    private static async Task<string> Delivery(Task<DeliveryReport> exchange)
    {
        var report = await exchange;
        var delivered = report.Delivered.Select(d => d.Disposition?.ToString() ?? (d.Buffered is { } reason ? $"buffered {reason}" : "admitted"));
        return report.Delivered.Count == 0 ? $"{report.Result}" : $"{report.Result}: {string.Join(", ", delivered)}";
    }

    private static async Task<string> Restored(Task<RestoreReport> report)
    {
        var r = await report;
        return $"{r.Step}{(r.Refusal is { } refusal ? $", refused {refusal.Kind}{(refusal.ReadOnlyReason is { } reason ? $" ({reason})" : string.Empty)}" : string.Empty)}{(r.Incarnation is null ? ", no incarnation" : ", adopted")}";
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    private sealed record Held(
        EntityRef Project, EntityRef Page, EntityRef Revision, EntityRef Document, EntityRef Space, EntityRef Profile, EntityRef Configuration, EntityRef Conversation, ChangeRef Change);
}
