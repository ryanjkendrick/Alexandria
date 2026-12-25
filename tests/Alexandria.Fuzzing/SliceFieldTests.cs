using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Tests that the comparison of product and model sees the fields package P1A-1 brought: the register of the sign-in name, the
/// file of a version and of an attachment, the output hash, and the files a change names. Over one short history, which runs clean,
/// a wrong value planted in one of them on one side is found. They began as the tests of the excuses for those fields, now out.
/// </summary>
public sealed class SliceFieldTests(ITestOutputHelper output)
{
    private static readonly ContentHash Wrong = ContentHash.Parse(new string('a', 64));

    /// <summary>One credential, one version, one attachment and one generation with chunks, all at A, and a convergence point.</summary>
    private static History Slice() => new(8001UL, true,
    [
        new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
        new CreateProjectStep(2, "A", "p2", "ops"),
        new CreatePrincipalStep(3, "A", "u3", "LocalUser", "Sam", null),
        new SetCredentialStep(4, "A", "u3", "pw4", true, null, null),
        new CreateDocumentStep(5, "A", "d5", "v5", "p2", "bytes 5"),
        new CreatePageStep(6, "A", "g6", "r6", "p2", null, "text 6"),
        new AddAttachmentStep(7, "A", "t7", "g6", "file 7"),
        new CreateChunkingConfigurationStep(8, "A", "k8", 0),
        new SetActiveConfigurationStep(9, "A", "k8"),
        new PublishGenerationStep(10, "A", "n10", "r6", "g6", 1, 1, "k8", ["chunk one", "chunk two"]),
        new ConvergeStep(11),
    ]);

    private async Task<RunReport> Run(Func<Implementation, ISimulation, ISimulation>? plant = null)
    {
        var report = await Oracle.Run(Slice(), new OracleOptions
        {
            Comparisons = Comparisons.ProductAgainstModel,
            StopAtFirst = true,
            Excuses = KnownDisagreements.All,
            Plant = plant,
        });
        output.WriteLine(report.Summary());
        return report;
    }

    [Fact]
    public async Task The_history_runs_clean_to_its_end()
    {
        var report = await Run();
        Assert.False(report.Failed, report.Summary());
        Assert.Null(report.CrossStopped);
    }

    /// <summary>What a side is made to show instead: the side, and what becomes of its registers or of its change rows.</summary>
    private static readonly Dictionary<string, (Implementation Side, Func<RegisterState, RegisterState>? State, Func<ChangeEnvelope, ValueSet<ContentHash>>? Blobs)> Planted = new()
    {
        ["the product shows a sign-in name"] = (Implementation.Product, s => Credentials(s, c => c with { SignInName = new("sam", c.IsEnabled.Hlc) }), null),
        ["the model shows a sign-in name"] = (Implementation.Model, s => Credentials(s, c => c with { SignInName = new("sam", c.IsEnabled.Hlc) }), null),
        ["the product shows no hash of a version"] = (Implementation.Product, s => Versions(s, v => v with { BlobHash = null }), null),
        ["the product shows another size of a version"] = (Implementation.Product, s => Versions(s, v => v with { SizeBytes = 8 }), null),
        ["the product guesses the media type of a version"] = (Implementation.Product, s => Versions(s, v => v with { MediaType = "text/plain" }), null),
        ["the model shows a file of a page revision"] = (Implementation.Model,
            s => Revisions(s, EntityKind.PageRevision, v => v with { BlobHash = Wrong, SizeBytes = 8, MediaType = "application/octet-stream" }), null),
        ["the product shows another hash of a version"] = (Implementation.Product, s => Versions(s, v => v with { BlobHash = Wrong }), null),
        ["the product shows another hash of an attachment"] = (Implementation.Product, s => Attachments(s, a => a with { BlobHash = Wrong }), null),
        ["the model shows another media type of an attachment"] = (Implementation.Model, s => Attachments(s, a => a with { MediaType = "text/plain" }), null),
        ["the product shows another output hash"] = (Implementation.Product, s => Generations(s, g => g with { OutputHash = Wrong }), null),
        ["the model shows another output hash"] = (Implementation.Model, s => Generations(s, g => g with { OutputHash = Wrong }), null),
        ["a change of the product names another file"] = (Implementation.Product, null, e => BringsAFile(e) ? new([Wrong]) : e.BlobHashes),
        ["a page's change of the model names a file"] = (Implementation.Model, null, e => e.EntityType == EntityKind.Page ? new([Wrong]) : e.BlobHashes),
    };

    public static TheoryData<string> Plants => [.. Planted.Keys];

    [Theory]
    [MemberData(nameof(Plants))]
    public async Task A_wrong_value_on_one_side_is_found(string what)
    {
        var (side, state, blobs) = Planted[what];
        var report = await Run((implementation, inner) => implementation != side ? inner : new PlantedWorld(inner)
        {
            State = state is null ? null : (_, shown) => shown with { Registers = state(shown.Registers) },
            Log = blobs is null ? null : (_, log) => new ChangeLogState(new ValueList<StoredChange>(log.Changes.Select(c => c with { Envelope = Naming(c.Envelope, blobs(c.Envelope)) }))),
        });
        Assert.Contains(report.Findings, f => f.Comparison == "product-model");
    }

    private static bool BringsAFile(ChangeEnvelope e) => e.EntityType == EntityKind.Attachment || e.EntityType == EntityKind.DocumentVersion;

    private static ChangeEnvelope Naming(ChangeEnvelope e, ValueSet<ContentHash> blobs) =>
        new(e.Id, e.Coordinates, e.Hlc, e.CreatedAt, e.EntityType, e.EntityId, e.PurgeScope, e.Operation, e.Payload, e.Dependencies, e.ActorId, blobs, e.IsStub,
            e.RevisionGraph, e.RemovalVersion, e.PurgeRoot, e.PurgedRevision);

    private static ValueMap<EntityId, T> Each<T>(ValueMap<EntityId, T> map, Func<T, T> change) => new(map.Select(kv => KeyValuePair.Create(kv.Key, change(kv.Value))));

    private static RegisterState Credentials(RegisterState s, Func<CredentialView, CredentialView> change) => s with { Credentials = Each(s.Credentials, change) };

    private static RegisterState Versions(RegisterState s, Func<RevisionView, RevisionView> change) => Revisions(s, EntityKind.DocumentVersion, change);

    private static RegisterState Revisions(RegisterState s, EntityKind kind, Func<RevisionView, RevisionView> change) =>
        s with { Revisions = Each(s.Revisions, v => v.Revision.Kind == kind ? change(v) : v) };

    private static RegisterState Attachments(RegisterState s, Func<AttachmentView, AttachmentView> change) => s with { Attachments = Each(s.Attachments, change) };

    private static RegisterState Generations(RegisterState s, Func<GenerationView, GenerationView> change) => s with { Generations = Each(s.Generations, change) };
}
