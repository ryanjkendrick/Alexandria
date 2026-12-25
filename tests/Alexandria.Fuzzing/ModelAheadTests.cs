using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// How narrow each difference of <see cref="ModelAhead"/> is, by faults planted in what the product's world reports: beside a difference that
/// is expected until the product follows, one of another kind in the same register, answer or view is still reported. It goes when that list goes.
/// </summary>
public sealed class ModelAheadTests(ITestOutputHelper output)
{
    /// <summary>
    /// A user, a credential with a password alone and a policy with a default profile alone, made at A; then, an hour later at B, a value for
    /// a register that each creation left out.
    /// </summary>
    private static History LeftOutThenWritten { get; } = new(130UL, true,
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new CreatePrincipalStep(2, "A", "u2", "LocalUser", "Sam", null),
        new SetCredentialStep(3, "A", "u2", "pw3", null, null, null),
        new SetProjectPolicyStep(4, "A", "p1", null, ""),
        new SettleStep(5, 20),
        new ClockChangeStep(6, null, "Elapse", 3600L, false, 0L),
        new UpdatePrincipalStep(7, "B", "u2", null, true),
        new SetCredentialStep(8, "B", "u2", null, false, null, null) { SignInName = "sam" },
        new SetProjectPolicyStep(9, "B", "p1", true, null),
        new SettleStep(10, 20),
        new ConvergeStep(11),
    ]);

    /// <summary>The creation's HLC is that of the register it did name.</summary>
    private static RegisterState EachUser(RegisterState registers, Func<PrincipalView, PrincipalView> change) =>
        registers with { Principals = new(registers.Principals.Select(p => KeyValuePair.Create(p.Key, p.Value.DisplayName.Value == "Sam" ? change(p.Value) : p.Value))) };

    private static RegisterState EachCredential(RegisterState registers, Func<CredentialView, CredentialView> change) =>
        registers with { Credentials = new(registers.Credentials.Select(p => KeyValuePair.Create(p.Key, registers.Principals[p.Key].DisplayName.Value == "Sam" ? change(p.Value) : p.Value))) };

    private static RegisterState EachPolicy(RegisterState registers, Func<ProjectModelPolicyView, ProjectModelPolicyView> change) =>
        registers with { ProjectModelPolicies = new(registers.ProjectModelPolicies.Select(p => KeyValuePair.Create(p.Key, change(p.Value)))) };

    private async Task<RunReport> Run(History history, Func<ISimulation, PlantedWorld>? product = null, Func<ISimulation, PlantedWorld>? model = null)
    {
        var report = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.ProductAgainstModel,
            MaxFindings = 50,
            Plant = (implementation, inner) => (implementation == Implementation.Product ? product : model)?.Invoke(inner) ?? inner,
        });
        output.WriteLine(report.Summary());
        return report;
    }

    private async Task AssertReported(History history, string signature, int step, Func<ISimulation, PlantedWorld>? product = null, Func<ISimulation, PlantedWorld>? model = null)
    {
        var report = await Run(history, product, model);
        Assert.Contains(report.Findings, f => f.Comparison == "product-model" && f.Step == step && f.Signature.StartsWith(signature, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Registers_a_creation_left_out_are_expected_to_differ_and_compared_again_once_written()
    {
        var report = await Run(LeftOutThenWritten);
        Assert.False(report.Failed, report.Summary());
        // The principal's IsDisabled; the credential's name, IsEnabled, IsBreakGlass and MustChangePassword; the policy's IsRestricted. The
        // administrator, whose creation and credential the build makes so, has the first five too.
        Assert.Equal(11, report.Coverage[ModelAhead.StampedDefault.Key]);
        Assert.Equal(0, report.Coverage[ModelAhead.StampedDefaultWon.Key]);
    }

    /// <summary>The registers of the history as the product would show them with one fault, from the write at B on: which fault, the register's family, the step it is met at.</summary>
    public static TheoryData<string, string, int> Faults => new()
    {
        { "the write lost: the creation's default stands", "Principals", 7 },
        { "the write lost: the creation's default stands", "Credentials", 8 },
        { "the write lost: the creation's default stands", "ProjectModelPolicies", 9 },
        { "the value written, under the creation's HLC", "Principals", 7 },
        { "the value written, under the creation's HLC", "Credentials", 8 },
        { "the value written, under the creation's HLC", "ProjectModelPolicies", 9 },
        { "the default, under the HLC of the write", "Principals", 7 },
        { "the default, under the HLC of the write", "Credentials", 8 },
        { "the default, under the HLC of the write", "ProjectModelPolicies", 9 },
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public Task A_wrong_value_or_HLC_after_a_write_is_reported(string fault, string family, int step)
    {
        Register<bool> Wrong(Register<bool> written, bool whenUnwritten, Hlc creation) => written.Value == whenUnwritten ? written : new(
            fault.StartsWith("the value", StringComparison.Ordinal) ? written.Value : whenUnwritten,
            fault.StartsWith("the default", StringComparison.Ordinal) ? written.Hlc : creation);
        return AssertReported(LeftOutThenWritten, "State differs at State.Registers." + family, step, inner => new PlantedWorld(inner)
        {
            State = (_, state) => state with
            {
                Registers = family switch
                {
                    "Principals" => EachUser(state.Registers, p => p with { IsDisabled = Wrong(p.IsDisabled, false, p.DisplayName.Hlc) }),
                    "Credentials" => EachCredential(state.Registers, c => c with { IsEnabled = Wrong(c.IsEnabled, true, c.PasswordHash.Hlc) }),
                    _ => EachPolicy(state.Registers, p => p with { IsRestricted = Wrong(p.IsRestricted, false, p.DefaultProfile.Hlc) }),
                },
            },
        });
    }

    /// <summary>Before any write: another value than the default, and the default under an HLC no change of the row has.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_register_left_out_that_is_not_the_creations_default_is_reported(bool value) =>
        AssertReported(LeftOutThenWritten, "State differs at State.Registers.Principals", 2, inner => new PlantedWorld(inner)
        {
            State = (_, state) => state with
            {
                Registers = EachUser(state.Registers, p => p with
                {
                    IsDisabled = new(value, value ? p.IsDisabled.Hlc : new Hlc(p.IsDisabled.Hlc.PhysicalMilliseconds - 1, 0, p.IsDisabled.Hlc.Site, p.IsDisabled.Hlc.Incarnation)),
                }),
            },
        });

    /// <summary>The default written in so many words is a write: the model shown to have lost it, the product's register is no stamp of a creation.</summary>
    [Fact]
    public Task A_default_that_was_written_is_not_taken_for_one_that_was_left_out() =>
        AssertReported(LeftOutThenWritten with { Steps = [.. LeftOutThenWritten.Steps.Select(s => s is UpdatePrincipalStep u ? u with { Disabled = false } : s)] },
            "State differs at State.Registers.Principals", 7, model: inner => new PlantedWorld(inner)
            {
                State = (_, state) => state with
                {
                    Registers = EachUser(state.Registers, p => p with { IsDisabled = new(false, default), Unwritten = new([UnwrittenRegisters.IsDisabled]) }),
                },
            });

    /// <summary>A register the model names as unwritten and shows with another value than the default, or with an HLC, is compared as it is shown.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_register_the_model_names_as_unwritten_and_shows_as_written_is_reported(bool value) =>
        AssertReported(LeftOutThenWritten, "State differs at State.Registers.Principals", 2, model: inner => new PlantedWorld(inner)
        {
            State = (_, state) => state with { Registers = EachUser(state.Registers, p => p with { IsDisabled = new(value, value ? default : p.DisplayName.Hlc) }) },
        });

    /// <summary>
    /// The credential of one user made at both sites unseen: A gives that it is not enabled, B, later, a password alone. The product's default
    /// of B beats what A was given; the model keeps it. A later write of the same register is compared again.
    /// </summary>
    private static History MadeAtBothSites { get; } = new(131UL, true,
    [
        new CreatePrincipalStep(1, "A", "u1", "LocalUser", "Sam", null),
        new SettleStep(2, 20),
        new SetCredentialStep(3, "A", "u1", "pw3", false, null, null),
        new ClockChangeStep(4, null, "Elapse", 60L, false, 0L),
        new SetCredentialStep(5, "B", "u1", "pw5", null, null, null),
        new SettleStep(6, 20),
        new ClockChangeStep(7, null, "Elapse", 60L, false, 0L),
        new SetCredentialStep(8, "A", "u1", null, false, null, null),
        new ConvergeStep(9),
    ]);

    [Fact]
    public async Task A_stamped_default_that_beat_a_value_is_expected_to_differ()
    {
        var report = await Run(MadeAtBothSites);
        Assert.False(report.Failed, report.Summary());
        Assert.Equal(1, report.Coverage[ModelAhead.StampedDefaultWon.Key]);
    }

    /// <summary>The same with the later write shown lost: B's default stands over a value written after it.</summary>
    [Fact]
    public Task A_stamped_default_over_a_later_value_is_reported() =>
        AssertReported(MadeAtBothSites, "State differs at State.Registers.Credentials", 8, inner => new PlantedWorld(inner)
        {
            State = (_, state) => state with
            {
                Registers = EachCredential(state.Registers, c => c.IsEnabled.Value || c.IsEnabled.Hlc <= c.PasswordHash.Hlc ? c : c with { IsEnabled = new(true, c.PasswordHash.Hlc) }),
            },
        });

    /// <summary>A creation that gives no value is performed in neither world; an update that gives none is, as before.</summary>
    [Fact]
    public async Task Only_a_creation_that_gives_no_value_is_left_out()
    {
        var report = await Run(new History(132UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePrincipalStep(2, "A", "u2", "LocalUser", "Sam", null),
            new SetCredentialStep(3, "A", "u2", null, null, null, null),
            new SetCredentialStep(4, "A", "u2", null, null, null, null) { SignInName = "" },
            new SetProjectPolicyStep(5, "A", "p1", null, null),
            new SetCredentialStep(6, "A", "u2", "pw6", null, null, null),
            new SetProjectPolicyStep(7, "A", "p1", true, null),
            new SetCredentialStep(8, "A", "u2", null, null, null, null),
            new SetProjectPolicyStep(9, "A", "p1", null, null),
            new ConvergeStep(10),
        ]));
        Assert.False(report.Failed, report.Summary());
        Assert.Equal(3, report.Coverage[ModelAhead.NothingGiven.Key]);
        Assert.Equal(3, report.StepsSkipped);
    }

    /// <summary>A label at B, two hours ahead, held for skew at A and accepted there.</summary>
    private static History Accepted { get; } = new(139UL, true,
    [
        new ClockChangeStep(1, "B", "Reboot", 0L, true, 7200L),
        new CreateLabelStep(2, "B", "l2", "ahead"),
        new PullStep(3, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new AcceptSkewStep(4, "A", "B"),
    ]);

    [Theory]
    [InlineData(null, false)]
    [InlineData(0L, false)]
    [InlineData(1L, true)]
    public async Task Only_an_override_that_says_nothing_is_taken_for_one_that_says_none(long? said, bool reported)
    {
        var report = await Run(Accepted, inner => new PlantedWorld(inner)
        {
            Outcome = (action, result) => action is AcceptSkew && result is WriteOutcome<Done> done ? done with { StillDeferred = said } : result,
        });
        Assert.Equal(reported, report.Failed);
        Assert.Equal(said is null ? 1 : 0, report.Coverage[ModelAhead.StillDeferredNotSaid.Key]);
    }

    /// <summary>The flag of a released change is left out only in the product's direction, for the same entry, in an outcome in which a purge left the buffer.</summary>
    [Fact]
    public void Only_the_flag_of_a_change_released_beside_a_released_purge_is_left_out()
    {
        const string Purge = "released DeliveredChange{Buffered=null, Change=ch(#2 b), Disposition=ChangeDisposition{Kind=Applied}, MovedClock=true, Type=Page.Purge}";
        static string Entry(bool moved, string kind = "Applied", string of = "released") =>
            $"{of} DeliveredChange{{Buffered=null, Change=ch(#1 a), Disposition=ChangeDisposition{{Kind={kind}}}, MovedClock={(moved ? "true" : "false")}, Type=Page.Create}}";
        static int Left(string product, string model, params string[] outcome)
        {
            var (p, m, _) = KnownDisagreement.Apply(ModelAhead.Applying(KnownDisagreements.All, outcome), [product], [model]);
            return p.Count + m.Count;
        }

        Assert.Equal(0, Left(Entry(true), Entry(false), Purge));
        Assert.Equal(2, Left(Entry(true), Entry(false), Entry(false)));
        Assert.Equal(2, Left(Entry(false), Entry(true), Purge));
        Assert.Equal(2, Left(Entry(true), Entry(false, "Superseded"), Purge));
        Assert.Equal(2, Left(Entry(true, of: "delivered"), Entry(false, of: "delivered"), Purge));
    }

    private static History Published { get; } = new(129UL, true,
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new CreateChunkingConfigurationStep(2, "A", "k2", 0),
        new SetActiveConfigurationStep(3, "A", "k2"),
        new CreatePageStep(4, "A", "g4", "r4", "p1", null, "text"),
        new PublishGenerationStep(5, "A", "n5", "r4", "g4", 1, 1, "k2", ["chunk one", "chunk two"]),
        new ConvergeStep(6),
    ]);

    [Theory]
    [InlineData("nothing", false)]
    [InlineData("another hash", true)]
    [InlineData("no chunks held", true)]
    [InlineData("not indexed", true)]
    public async Task Only_the_chunks_themselves_are_left_out_of_the_view_of_a_generation(string planted, bool reported)
    {
        var report = await Run(Published, inner => new PlantedWorld(inner)
        {
            Derived = (_, derived) => derived with
            {
                Generations = new(derived.Generations.Select(g => KeyValuePair.Create(g.Key, planted switch
                {
                    "another hash" => g.Value with { ChunksHash = ContentHash.FromBytes(new byte[32]) },
                    "no chunks held" => g.Value with { ChunksPresent = false },
                    "not indexed" => g.Value with { FullTextIndexed = !g.Value.FullTextIndexed },
                    _ => g.Value,
                }))),
            },
        });
        Assert.Equal(reported, report.Failed);
        Assert.True(reported || report.Coverage[ModelAhead.ChunksNotShown.Key] > 0, "the view was not met");
    }

    /// <summary>A is updated to a build whose minimum is above B's version, and asks B an hour later.</summary>
    private static History BelowTheMinimum { get; } = new(140UL, true,
    [
        new CreateLabelStep(1, "A", "l1", "one"),
        new SettleStep(2, 20),
        new SetBuildStep(3, "A", "Rules:2:2"),
        new ClockChangeStep(4, null, "Elapse", 3600L, false, 0L),
        new PullStep(5, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new CreateLabelStep(6, "A", "l6", "six"),
    ]);

    /// <summary>What A acknowledges in the refused request: that it had applied B's first label and not yet, in another exchange, the second.</summary>
    [Theory]
    [InlineData(0L, false)]
    [InlineData(-1L, true)]
    [InlineData(1L, true)]
    public async Task Only_what_the_refused_caller_had_applied_is_expected_to_be_missing(long off, bool reported)
    {
        var report = await Run(new History(141UL, true,
        [
            new CreateLabelStep(1, "B", "l1", "one"),
            new PullStep(2, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new SetBuildStep(3, "A", "Rules:2:2"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CreateLabelStep(5, "B", "l5", "five"),
        ]), model: inner => new PlantedWorld(inner)
        {
            Replication = (site, state) => site.Name != "B" ? state : state with
            {
                Peers = new(state.Peers.Select(p => p with
                {
                    AcknowledgedWatermarks = new(p.AcknowledgedWatermarks.Select(a => KeyValuePair.Create(a.Key, new Sequence(a.Value.Value > 3 ? a.Value.Value + off : a.Value.Value)))),
                })),
            },
        });
        Assert.Equal(reported, report.Failed);
        Assert.True(reported || report.Coverage[ModelAhead.BelowTheCallersMinimum.Key] > 0, "the exchange was not met");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, true)]
    [InlineData(1, true)]
    public async Task Only_a_corroboration_of_the_refused_exchange_is_expected_to_be_missing(int secondsOff, bool reported)
    {
        var report = await Run(BelowTheMinimum, model: inner => new PlantedWorld(inner)
        {
            Replication = (site, state) => site.Name == "B" && state.Clocks.LastCorroboratedWallClock is { } at && at == state.Clocks.WallClock && at.Hour == 1
                ? state with { Clocks = state.Clocks with { LastCorroboratedWallClock = at.AddSeconds(secondsOff) } } : state,
        });
        Assert.Equal(reported, report.Failed);
        Assert.True(reported || report.Coverage[ModelAhead.BelowTheCallersMinimum.Key] > 0, "the exchange was not met");
    }
}
