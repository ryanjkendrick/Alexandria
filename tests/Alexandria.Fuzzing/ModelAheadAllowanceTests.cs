using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Decision 122, part B, step 1: what is excused while the model is ahead of the product is no wider than it says. The whole class goes with the allowances.
/// Taken out by: decision 122, part B, step 2.
/// </summary>
public sealed class ModelAheadAllowanceTests(ITestOutputHelper output)
{
    private const string OlderReport = "s100091-two-restores-beside-an-older-peer-instance";

    private const string LoweredMark = "s105038-the-newest-fenced-beside-a-restore-left-to-f8";

    private const string Parted = "d146-a-peer-registered-in-the-exchange-that-lifts-the-fence";

    private const string View = "Replication.Peers[] = PeerView{AcknowledgedWatermarks={siteA/#1=>7}, IsCurrent=false, LastSuccessAt=2026-01-01T00:00:00.0000000, Peer=siteB, ReportedHeads={siteA/#1=>7}, "
        + "ReportedRules=RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}, Status=Enabled}";

    private const string Heads = "LastSuccessAt=2026-01-01T00:00:00.0000000, Peer=siteB, ReportedHeads={siteA/#1=>7}";

    private const string NoHeads = "LastSuccessAt=null, Peer=siteB, ReportedHeads={}";

    private const string Rules = "RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}";

    private async Task<RunReport> Run(string name, IReadOnlyList<KnownDisagreement> excuses, Parting? parting, Implementation side = Implementation.Model,
        Func<SiteRef, ReplicationState, ReplicationState>? replication = null)
    {
        var run = await Oracle.Run(FixedSeedRuns.Histories.Single(h => h.Name == name).History, new OracleOptions
        {
            MaxFindings = 50,
            Excuses = excuses,
            Parting = parting,
            Comparisons = Comparisons.ProductAgainstModel,
            Plant = replication is null ? null : (implementation, inner) => implementation != side ? inner : new PlantedWorld(inner) { Replication = replication },
        });
        output.WriteLine(run.Summary());
        return run;
    }

    private static ReplicationState Peers(ReplicationState state, Func<PeerView, PeerView> altered) => state with { Peers = new ValueList<PeerView>(state.Peers.Select(altered)) };

    /// <summary>With its allowances each history runs clean to its end; without them it shows, at its last step and at A#2 alone, the members they cover and nothing else.</summary>
    [Theory]
    [InlineData(OlderReport, 75, "Replication.Peers[]")]
    [InlineData(LoweredMark, 17, "Replication.HighWaterMark[siteB/#22]", "Replication.Peers[]")]
    public async Task The_allowances_cover_all_there_is_to_excuse(string name, int step, params string[] members)
    {
        var with = await Run(name, FixedSeedRuns.ExcusesOf(name), null);
        Assert.False(with.Failed, with.Summary());
        Assert.Null(with.CrossStopped);
        var finding = Assert.Single((await Run(name, KnownDisagreements.All, null)).Findings);
        Assert.Equal(step, finding.Step);
        Assert.StartsWith("at A#2:", finding.Detail, StringComparison.Ordinal);
        Assert.Equal(members, finding.Product.Select(l => l.Split(" = ")[0]));
        Assert.Equal(members, finding.Model.Select(l => l.Split(" = ")[0]));
    }

    /// <summary>A neighbouring member of the same observation, wrong on either side, is found beside what is excused.</summary>
    [Theory]
    [InlineData(OlderReport, Implementation.Model)]
    [InlineData(OlderReport, Implementation.Product)]
    [InlineData(LoweredMark, Implementation.Model)]
    [InlineData(LoweredMark, Implementation.Product)]
    public async Task A_neighbouring_member_is_not_excused(string name, Implementation side)
    {
        foreach (var altered in new Func<ReplicationState, ReplicationState>[]
        {
            s => Peers(s, p => p with { IsCurrent = !p.IsCurrent }),
            s => Peers(s, p => p with { Status = PeerStatus.Disabled }),
            s => Peers(s, p => p with { AcknowledgedWatermarks = new ValueMap<OriginStream, Sequence>(p.AcknowledgedWatermarks.ToDictionary(a => a.Key, a => new Sequence(a.Value.Value + 1))) }),
            s => s with { Cursors = new ValueMap<OriginStream, StreamCursor>(s.Cursors.ToDictionary(c => c.Key, c => c.Value with { Applied = new Sequence(c.Value.Applied.Value + 1) })) },
        })
        {
            var run = await Run(name, FixedSeedRuns.ExcusesOf(name), null, side, (site, state) => site == new SiteRef("A", 2) ? altered(state) : state);
            Assert.Contains(run.Findings, f => f.Signature.StartsWith("Replication differs at Replication.", StringComparison.Ordinal));
        }
    }

    /// <summary>A report that the product shows and the model never had is excused, whichever part of it; one that the model shows too, or that the product dropped, is not.</summary>
    [Fact]
    public void Only_a_report_that_the_model_dropped_is_excused()
    {
        var pair = KnownDisagreements.ReportOfAnOlderInstanceKept.Pair!;
        var noAcknowledgement = View.Replace("{siteA/#1=>7}, IsCurrent", "{}, IsCurrent", StringComparison.Ordinal);
        var noSuccess = View.Replace(Heads, NoHeads, StringComparison.Ordinal);
        var noRules = View.Replace(Rules, "null", StringComparison.Ordinal);
        foreach (var dropped in new[] { noAcknowledgement, noSuccess, noRules, noSuccess.Replace(Rules, "null", StringComparison.Ordinal) })
        {
            Assert.NotEqual(View, dropped);
            Assert.True(pair(View, dropped), dropped);
            Assert.False(pair(dropped, View), "the product dropped it: " + dropped);
        }

        // A success dropped at a peer that both call current would be another difference; the acknowledgement alone may go there (the row of RegisteredAgainTests).
        static string Current(string view) => view.Replace("IsCurrent=false", "IsCurrent=true", StringComparison.Ordinal);
        Assert.True(pair(Current(View), Current(noAcknowledgement)));
        Assert.False(pair(Current(View), Current(noSuccess)));
        Assert.False(pair(View, View));
        foreach (var (from, to) in new[]
        {
            ("{siteA/#1=>7}, IsCurrent", "{siteA/#1=>6}, IsCurrent"), ("ReportedHeads={siteA/#1=>7}", "ReportedHeads={siteA/#1=>6}"), ("ReportedHeads={siteA/#1=>7}", "ReportedHeads={}"),
            ("LastSuccessAt=2026-01-01T00:00:00.0000000", "LastSuccessAt=null"), ("Current=RuleVersion{Value=1}", "Current=RuleVersion{Value=2}"),
            ("IsCurrent=false", "IsCurrent=true"), ("Peer=siteB", "Peer=siteA"), ("Status=Enabled", "Status=Disabled"),
        })
        {
            var other = View.Replace(from, to, StringComparison.Ordinal);
            Assert.NotEqual(View, other);
            Assert.False(pair(View, other), other);
        }
    }

    /// <summary>A mark is excused only where both sides show one of the same stream and the product's is the lower.</summary>
    [Theory]
    [InlineData("Replication.HighWaterMark[siteB/#22] = 0", "Replication.HighWaterMark[siteB/#22] = 2", true)]
    [InlineData("Replication.HighWaterMark[siteB/#22] = 2", "Replication.HighWaterMark[siteB/#22] = 0", false)]
    [InlineData("Replication.HighWaterMark[siteB/#22] = 0", "Replication.HighWaterMark[siteB/#3] = 2", false)]
    [InlineData("Replication.HighWaterMark = {}", "Replication.HighWaterMark[siteB/#22] = 2", false)]
    public void Only_a_mark_lower_in_the_product_is_excused(string product, string model, bool excused) =>
        Assert.Equal(excused, KnownDisagreements.MarkLoweredWithoutTheRow.Pair!(product, model));

    /// <summary>
    /// The parting is excused as it stands, at its step: not where it is not given, nor where the product registers no peer as it lifts the fence (seeded fault K22), nor where the model lifts
    /// the fence too, nor where another member differs beside it.
    /// </summary>
    [Fact]
    public async Task The_parting_is_excused_only_as_it_stands()
    {
        var parting = FixedSeedRuns.PartingOf(Parted)!;
        var with = await Run(Parted, KnownDisagreements.All, parting);
        Assert.False(with.Failed, with.Summary());
        Assert.Equal($"step 9 ({parting.Name})", with.CrossStopped);

        var second = new SiteRef("A", 2);
        foreach (var run in new[]
        {
            await Run(Parted, KnownDisagreements.All, null),
            await Run(Parted, KnownDisagreements.All, parting, Implementation.Product, (site, s) => site == second && s.ReadOnly is null ? s with { Peers = ValueList<PeerView>.Empty } : s),
            await Run(Parted, KnownDisagreements.All, parting, Implementation.Model, (site, s) => site == second && s.Peers.Count == 0 && s.ReadOnly is not null ? s with { ReadOnly = null } : s),
            await Run(Parted, KnownDisagreements.All, parting, Implementation.Product, (site, s) => site == second && s.ReadOnly is null ? s with { Buffer = s.Buffer, RestoreStep = null } : s),
        })
        {
            Assert.Contains(run.Findings, f => f.Comparison == "product-model");
        }
    }
}
