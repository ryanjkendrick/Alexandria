using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// Decisions 126, 128, 132, 134 and 137 in the model. Where a site must be told what no instance says of itself, the message between two instances is altered in the model's own
// form of it. These run on the model alone, whichever implementation the run selects.
public sealed class FollowUpP1A1ModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- 126: what is served (D-5, I-7) -----------------------------------------------------------------------------------------------------------

    // D-5: "A row above the received cursor of its stream ... is no part of the stream: it is not served, and does not count as where the stream is served from", whether it was
    // rejected or not. B has pruned all it held of A's stream and holds one row far above its cursor, a copy of a label's creation (superseded) or a second write to a revision
    // (rejected). It says that it serves the stream from the sequence after its cursor.
    [RuleTheory("D-5", "I-7")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task D5_a_row_above_the_received_cursor_does_not_count_as_where_the_stream_is_served_from(bool rejected)
    {
        var (w, exchange) = await ModelWorld();
        await using var _ = w;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "tag"))).Changes[0];
        var (_, _, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var history = (await w.Log(w.A)).Changes.Single(c => c.Envelope.Entity == revision).Ref;
        await w.Settle();
        var stream = label.Coordinates.Stream;
        await w.Elapse(PastTheAge);
        await w.Settle();
        var copy = Assert.Single((await w.DeliverForged(w.B, rejected ? history : label, rejected ? new Forgery.SecondWrite() : new Forgery.OtherCoordinates())).Delivered);
        Assert.Equal(rejected ? DispositionKind.Rejected : DispositionKind.Superseded, copy.Disposition?.Kind);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup(Assert.Single((await w.Log(w.B)).Changes, c => c.Envelope.Coordinates.Stream == stream).Ref == copy.Change, "B to hold the copy and nothing else of A's stream");

        await w.Handshake(w.A, w.B);

        var cursor = (await w.Replication(w.B)).Cursors[stream].Received;
        AssertSetup(copy.Change.Coordinates.Sequence > cursor, "the copy to be above the cursor");
        var entry = Assert.Single((JsonArray)exchange.LastAnswer!["Incs"]!, e => (string?)e!["I"] == stream.Incarnation.Value.ToString("D"))!;
        Assert.Equal(cursor.Value + 1, (long)entry["Low"]!);
    }

    // ---- 136 (D-9): a null where a value must be, whatever the change ------------------------------------------------------------------------------

    // D-9 speaks of "a change of a known type whose payload the receiver's build cannot read", not of a publication alone. A name is a value that must be there; the sign-in name of a
    // credential is one that may be missing.
    [RuleTheory("D-9")]
    [InlineData("Label", "Name", true)]
    [InlineData("LocalCredential", "SignInName", false)]
    [InlineData("LocalCredential", "PasswordHash", true)]
    public async Task D9_a_null_where_a_value_must_be_waits_as_unknown_and_one_where_there_may_be_none_does_not(string kind, string member, bool waits)
    {
        var (w, exchange) = await ModelWorld();
        await using var _ = w;
        var account = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("One")))).Value;
        await w.Settle();
        var change = kind == "Label"
            ? (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "tag"))).Changes[0]
            : (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, account) { SignInName = "reader", Password = "a-test-value-only" })).Changes[0];
        exchange.AlterAnswer = answer =>
        {
            foreach (var served in ((answer["Changes"] as JsonArray) ?? []).Select(c => (JsonObject)c!).Where(c => c["Body"] is not null))
            {
                var body = (JsonObject)JsonNode.Parse((string)served["Body"]!)!;
                if (body.ContainsKey(member))
                {
                    body[member] = null;
                    served["Body"] = body.ToJsonString();
                }
            }
        };

        await w.Pull(w.B, w.A);

        if (waits)
        {
            (await w.Replication(w.B)).AssertBufferHolds(change, BufferReason.UnknownOperation);
        }
        else
        {
            (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.Applied);
            Assert.Null((await w.Registers(w.B)).Credentials[account.Id].SignInName!.Value.Value);
        }
    }

    // ---- 128: after a publication was rejected (G-3, G-8, G-6, N-3) ---------------------------------------------------------------------------------

    // C-169. B rejects A's publication for its hash and publishes the generation itself, after it or before it: "its row stands and the source is found by it. The origin's row
    // stays its own, the alert of the rejection stands and names the generation, and nothing is claimed of the two rows. Once the origin publishes a newer generation both
    // sites select it, with the same output."
    [RuleTheory("G-3", "G-8", "G-6")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C169_a_site_that_rejected_a_publication_publishes_the_generation_itself(bool rejectedFirst)
    {
        var (w, exchange) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        var fromA = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("of A"));
        var rejected = Assert.Single(fromA.Changes);
        exchange.AlterAnswer = OnPublications(body => body["OutputHash"] = new string('a', 64));
        if (rejectedFirst)
        {
            await w.Pull(w.B, w.A);
            Assert.Null((await w.Projections(w.B)).Sources[d.Revision.Id].LexicallyActiveGeneration);
        }

        var fromB = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("of B"));
        await w.Pull(w.B, w.A);
        exchange.AlterAnswer = null;
        await w.Settle();

        var generation = fromA.Value.Generation;
        Assert.Equal(generation, fromB.Value.Generation);
        Assert.Equal(DispositionKind.Rejected, (await w.Disposition(w.B, rejected))?.Kind);
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Subjects.Contains(generation) && a.Changes.Contains(rejected));
        Assert.Equal(fromB.Value.OutputHash, (await w.Registers(w.B)).Generations[generation.Id].OutputHash);
        Assert.Equal(generation, (await w.Projections(w.B)).Sources[d.Revision.Id].LexicallyActiveGeneration);
        Assert.Equal(generation, (await w.Projections(w.A)).Sources[d.Revision.Id].LexicallyActiveGeneration);

        var newer = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("newer"), chunker: 2);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(newer.Value.Generation, (await w.Projections(site)).Sources[d.Revision.Id].LexicallyActiveGeneration);
            Assert.Equal(newer.Value.OutputHash, (await w.Registers(site)).Generations[newer.Value.Generation.Id].OutputHash);
        }
    }

    // ---- 132: what an instance that has adopted no incarnation commits (K-2) ---------------------------------------------------------------------------

    // K-2: "What it does commit stores the counter as any transaction does: the load, an attempt at adoption that records why it was refused ...; and so does its service when it
    // stops", and "runs no job and makes no transaction at the interval, so neither stores anything there". The seeded instance's adoption is refused, since nothing corroborates
    // its clock (T-5); an hour later it runs a job and passes the interval, or completes its load and is refused again, or is stopped.
    [RuleTheory("K-2", "T-5", "I-9")]
    [InlineData("nothing", false)]
    [InlineData("a job", false)]
    [InlineData("the interval", false)]
    [InlineData("a completion", true)]
    [InlineData("a stop", true)]
    public async Task K2_an_instance_with_no_incarnation_stores_the_counter_with_what_it_commits_and_at_no_other_time(string what, bool stores)
    {
        await using var w = await UncorroboratedAtB();
        var export = await w.ExportSeed(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);
        var seeded = await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true });
        AssertSetup(seeded.Incarnation is null, "the adoption to be refused");
        await w.Elapse(TimeSpan.FromHours(1));

        switch (what)
        {
            case "a job":
                await w.RunJob(seeded.Instance, SiteJob.ChangeLogPruning);
                break;
            case "the interval":
                await w.Act(new StoreRunningTime(seeded.Instance));
                break;
            case "a completion":
                Assert.Null((await w.Act(new CompleteRestore(seeded.Instance))).Incarnation);
                break;
            case "a stop":
                await w.Act(new StopInstance(seeded.Instance));
                await w.Act(new StartInstance(seeded.Instance));
                break;
        }

        var backup = await w.TakeBackup(seeded.Instance);
        var restored = await w.Act(new RestoreBackup(backup) { StopBeforeReplay = true });
        Assert.Equal(stores ? TimeSpan.FromHours(1) : TimeSpan.Zero, (await w.Replication(restored.Instance)).Clocks.RunningTime.Elapsed);
    }

    // ---- 134: a media type that is empty or blank (decision 123) ----------------------------------------------------------------------------------------

    // "Where a write gives no media type, or one that is empty or only white space, the stored media type is application/octet-stream", for a document version and an attachment.
    [RuleTheory("R-5")]
    [InlineData(null, "application/octet-stream")]
    [InlineData("", "application/octet-stream")]
    [InlineData(" \t\u00A0", "application/octet-stream")]
    [InlineData("text/plain", "text/plain")]
    [InlineData(" text/plain", " text/plain")]
    public async Task A_media_type_that_is_empty_or_blank_is_not_given(string? given, string stored)
    {
        var (w, _) = await ModelWorld();
        await using var _ = w;
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);

        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "text") { MediaType = given })).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "text") { MediaType = given })).Value;

        var rows = await w.Registers(w.A);
        Assert.Equal(stored, rows.Revisions[document.Version.Id].MediaType);
        Assert.Equal(stored, rows.Attachments[attachment.Id].MediaType);
    }

    // ---- 137: whose versions a refused message records (P-9, K-2) ----------------------------------------------------------------------------------------

    // P-9: "From any other the versions are recorded, also where this site has not heard of its incarnation, since a refused message tells it of none." A is restored onto a build
    // below the minimum B now runs. Its first request is refused: B, which knew the lost instance's versions, records these, and the alert stands.
    [RuleFact("P-9", "K-2")]
    public async Task P9_a_refused_request_from_an_incarnation_never_heard_of_records_its_versions()
    {
        var (w, _) = await ModelWorld();
        await using var _ = w;
        var siteA = (await w.Replication(w.A)).Site;
        await w.SetBuild(w.A, Builds.Rules(2, 1));
        await w.Settle();
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules == Builds.Rules(2, 1).Rules, "B to hold the versions of the instance that is lost");
        await w.SetBuild(w.B, Builds.Rules(2, 2));
        var backup = await w.TakeBackup(w.A);
        await w.SetBuild(w.A, SiteBuild.Current);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true })).Instance;
        var unheardOf = (await w.CurrentStream(a2)).Incarnation;
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        AssertSetup((await w.Replication(w.B)).Incarnations.All(i => i.Incarnation != unheardOf), "B to have heard nothing of A's new incarnation");
        Assert.Equal(SiteBuild.Current.Rules, (await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion), a => a.Origin == siteA);
    }

    // The same of a refused request that names no incarnation.
    [RuleFact("P-9", "K-2")]
    public async Task P9_a_refused_request_that_names_no_incarnation_records_its_versions()
    {
        var (w, exchange) = await ModelWorld();
        await using var _ = w;
        var siteA = (await w.Replication(w.A)).Site;
        await w.SetBuild(w.A, Builds.Rules(2, 1));
        await w.Settle();
        await w.SetBuild(w.B, Builds.Rules(3, 2));
        exchange.AlterRequest = request =>
        {
            request["By"] = null;
            request["Rules"] = new JsonObject { ["Cur"] = 1, ["Min"] = 1 };
        };

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(SiteBuild.Current.Rules, (await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);
    }

    // "A refusal received from the peer names no sender, and the versions in it are not recorded; the peer's own request brings them."
    [RuleFact("P-9", "K-2")]
    public async Task P9_the_versions_in_a_refusal_received_from_the_peer_are_not_recorded()
    {
        var (w, _) = await ModelWorld();
        await using var _ = w;
        var siteB = (await w.Replication(w.B)).Site;
        await w.Settle();
        var held = (await w.Replication(w.A)).PeerOf(siteB)!.ReportedRules;
        AssertSetup(held is not null, "A to hold B's versions");
        await w.SetBuild(w.B, Builds.Rules(2, 2));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(held, (await w.Replication(w.A)).PeerOf(siteB)!.ReportedRules);
    }

    // An answer that this site refuses itself names its sender, and is judged as a request is: B's versions are recorded, unless A knows the instance that answered to be an old
    // one of B. (A responder refuses first, so the answer is altered to carry a version that A does not take.)
    [RuleTheory("P-9", "K-2")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P9_an_answer_refused_by_the_puller_records_its_versions_unless_an_old_instance_gave_it(bool old)
    {
        var (w, exchange) = await ModelWorld();
        await using var _ = w;
        var siteB = (await w.Replication(w.B)).Site;
        await w.SetBuild(w.B, Builds.Rules(2, 1));
        await w.Settle();
        if (old)
        {
            var b2 = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
            AssertSetup(b2.Step == RestoreStep.Open, "B's second instance to open");
            await w.Pull(w.A, b2.Instance);
        }

        await w.SetBuild(w.A, Builds.Rules(3, 2));
        exchange.AlterAnswer = answer =>
        {
            if (answer["Rules"] is not null)
            {
                answer["Result"] = "Ok";
                answer["Rules"] = new JsonObject { ["Cur"] = 1, ["Min"] = 1 };
            }
        };
        await w.SetBuild(w.B, Builds.Rules(3, 2));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(
            old ? Builds.Rules(2, 1).Rules : SiteBuild.Current.Rules,
            (await w.Replication(w.A)).PeerOf(siteB)!.ReportedRules);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------------

    private static async Task<SpecWorld> UncorroboratedAtB() =>
        (await ModelWorld(WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) })).World;

    private static Action<JsonObject> OnPublications(Action<JsonObject> alter) => answer =>
    {
        foreach (var change in ((answer["Changes"] as JsonArray) ?? []).Select(c => (JsonObject)c!).Where(c => (string)c["Op"]! == OperationKind.PublishGeneration.Name))
        {
            var body = (JsonObject)JsonNode.Parse((string)change["Body"]!)!;
            alter(body);
            change["Body"] = body.ToJsonString();
        }
    };

    private static async Task<(SpecWorld World, Exchanged Exchange)> ModelWorld(WorldSpec? spec = null)
    {
        var exchange = new Exchanged();
        var simulation = await new SimulationEngine(new WatchedProduct(exchange), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken);
        return (SpecWorld.ForSupportTests(simulation), exchange);
    }

    /// <summary>What passes between the instances of a world: altered where a test says so, and the last answer kept.</summary>
    internal sealed class Exchanged
    {
        public Action<JsonObject>? AlterRequest { get; set; }

        public Action<JsonObject>? AlterAnswer { get; set; }

        public JsonObject? LastAnswer { get; private set; }

        public ExchangeMessage Request(ExchangeMessage message) => Altered(message, AlterRequest);

        public ExchangeMessage Answer(ExchangeMessage message)
        {
            var answer = Altered(message, AlterAnswer);
            LastAnswer = Read(answer);
            return answer;
        }

        private static ExchangeMessage Altered(ExchangeMessage message, Action<JsonObject>? alter)
        {
            if (alter is null)
            {
                return message;
            }

            var json = Read(message);
            alter(json);
            return new ExchangeMessage(Encoding.UTF8.GetBytes(json.ToJsonString()));
        }

        private static JsonObject Read(ExchangeMessage message) => (JsonObject)JsonNode.Parse(message.Content.Span)!;
    }

    private sealed class WatchedProduct(Exchanged exchange) : ISiteProduct
    {
        private readonly ReferenceProduct _model = new();

        public ISiteHost CreateHost(SiteHostContext context)
        {
            var host = DispatchProxy.Create<ISiteHost, WatchedHost>();
            ((WatchedHost)(object)host).Of(_model.CreateHost(context), exchange);
            return host;
        }

        public Task<ReplicatedModelDescription> Model() => _model.Model();

        public Task<SeedContents> DescribeSeed(SeedFile seed) => _model.DescribeSeed(seed);

        public Task<TextOccurrences> FindText(SiteDatabase database, string marker) => _model.FindText(database, marker);

        public Task<TextOccurrences> FindText(SeedFile seed, string marker) => _model.FindText(seed, marker);
    }
}

/// <summary>A host that passes every call on, with the requests it is given and the answers it gives as the test has them.</summary>
public class WatchedHost : DispatchProxy
{
    private ISiteHost? _host;
    private FollowUpP1A1ModelTests.Exchanged? _exchange;

    internal void Of(ISiteHost host, FollowUpP1A1ModelTests.Exchanged exchange) => (_host, _exchange) = (host, exchange);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name != nameof(ISiteHost.Respond))
        {
            return targetMethod.Invoke(_host, BindingFlags.DoNotWrapExceptions, null, args, null);
        }

        return Answered(_host!.Respond((SiteId)args![0]!, _exchange!.Request((ExchangeMessage)args[1]!)));
    }

    private async Task<ExchangeMessage> Answered(Task<ExchangeMessage> answer) => _exchange!.Answer(await answer);
}
