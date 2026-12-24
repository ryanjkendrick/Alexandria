using System.Security.Cryptography;
using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Tests of the excuses of P1A-1 (<see cref="KnownDisagreements.All"/>): over one short history each excuses something, and a
/// value planted in a field it covers, other than the one it was made for, is still found. They go with the excuses, when
/// P1A-1's product lands.
/// </summary>
public sealed class KnownDisagreementTests(ITestOutputHelper output)
{
    private static readonly ContentHash Wrong = ContentHash.Parse(new string('a', 64));

    private static readonly ContentHash Bytes = ContentHash.FromBytes(SHA256.HashData("bytes 5"u8));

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

    private async Task<RunReport> Run(IReadOnlyList<KnownDisagreement>? excuses = null, Func<Implementation, ISimulation, ISimulation>? plant = null)
    {
        var report = await Oracle.Run(Slice(), new OracleOptions
        {
            Comparisons = Comparisons.ProductAgainstModel,
            StopAtFirst = true,
            Excuses = excuses ?? KnownDisagreements.All,
            Plant = plant,
        });
        output.WriteLine(report.Summary());
        return report;
    }

    [Fact]
    public async Task Each_excuse_of_P1A_1_excuses_something_and_the_history_runs_clean()
    {
        var report = await Run();
        Assert.False(report.Failed, report.Summary());
        Assert.Null(report.CrossStopped);
        Assert.All(KnownDisagreements.All, known => Assert.True(report.Excused.GetValueOrDefault(known.Name) > 0, $"{known.Name} excused nothing"));
    }

    public static TheoryData<string> Names => [.. KnownDisagreements.All.Select(k => k.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task Without_one_of_the_excuses_the_history_fails(string name) =>
        Assert.True((await Run([.. KnownDisagreements.All.Where(k => k.Name != name)])).Failed, $"nothing was found without {name}");

    /// <summary>What a side is made to show instead: the side, and what becomes of its registers or of its change rows.</summary>
    private static readonly Dictionary<string, (Implementation Side, Func<RegisterState, RegisterState>? State, Func<ChangeEnvelope, ValueSet<ContentHash>>? Blobs)> Planted = new()
    {
        ["the product shows a sign-in name"] = (Implementation.Product, s => Credentials(s, c => c with { SignInName = new("sam", c.IsEnabled.Hlc) }), null),
        ["the model shows a sign-in name"] = (Implementation.Model, s => Credentials(s, c => c with { SignInName = new("sam", c.IsEnabled.Hlc) }), null),
        ["the product shows the hash of a version alone"] = (Implementation.Product, s => Versions(s, v => v with { BlobHash = Bytes }), null),
        ["the product shows a version's file with another size"] = (Implementation.Product,
            s => Versions(s, v => v with { BlobHash = Bytes, SizeBytes = 8, MediaType = "application/octet-stream" }), null),
        ["the model shows a file of a page revision"] = (Implementation.Model,
            s => Revisions(s, EntityKind.PageRevision, v => v with { BlobHash = Wrong, SizeBytes = 8, MediaType = "application/octet-stream" }), null),
        ["the model shows no file of a version, and the product one"] = (Implementation.Product, s => Versions(s, v => v with { BlobHash = Wrong }), null),
        ["the product shows an attachment's file with another hash"] = (Implementation.Product,
            s => Attachments(s, a => a with { BlobHash = Wrong, SizeBytes = 6, MediaType = "application/octet-stream" }), null),
        ["the model shows another media type of an attachment"] = (Implementation.Model, s => Attachments(s, a => a with { MediaType = "text/plain" }), null),
        ["the product shows an output hash of neither form"] = (Implementation.Product, s => Generations(s, g => g with { OutputHash = Wrong }), null),
        ["the model shows an output hash of neither form"] = (Implementation.Model, s => Generations(s, g => g with { OutputHash = Wrong }), null),
        ["a change of the product names another file"] = (Implementation.Product, null, e => BringsAFile(e) ? new([Wrong]) : e.BlobHashes),
        ["a page's change of the model names a file"] = (Implementation.Model, null, e => e.EntityType == EntityKind.Page ? new([Wrong]) : e.BlobHashes),
    };

    public static TheoryData<string> Plants => [.. Planted.Keys];

    [Theory]
    [MemberData(nameof(Plants))]
    public async Task A_value_the_excuses_were_not_made_for_is_found(string what)
    {
        var (side, state, blobs) = Planted[what];
        var report = await Run(plant: (implementation, inner) => implementation != side ? inner : new PlantedWorld(inner)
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
