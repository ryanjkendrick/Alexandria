using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Product;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

/// <summary>
/// A site of a pair with a project, a page, a deleted page and an account, and a fault that can be put in the
/// way of its next write: for the tests of one handler at a time.
/// </summary>
internal sealed class SliceWorld(DirectSite direct, DirectSite peer, FaultInterceptor fault) : IAsyncDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public DirectSite Direct => direct;

    public DirectSite Peer => peer;

    public SiteService Site => direct.Site;

    public FaultInterceptor Fault => fault;

    public required EntityRef Administrator { get; init; }

    public required EntityRef User { get; init; }

    public required EntityId Project { get; init; }

    public required EntityId OtherProject { get; init; }

    public required EntityRef Page { get; init; }

    public required EntityId Revision { get; init; }

    public required EntityRef DeletedPage { get; init; }

    public required EntityId Configuration { get; init; }

    public required EntityRef Group { get; init; }

    /// <summary>What <see cref="CreateWithFiles"/> makes besides.</summary>
    public SliceFiles? Files { get; private init; }

    public static Task<SliceWorld> Create() => Create(null);

    /// <summary>The same with a document, a deleted document and an attachment, made by the handlers that take a file.</summary>
    public static Task<SliceWorld> CreateWithFiles(UploadedFile file) => Create(file);

    private static async Task<SliceWorld> Create(UploadedFile? file)
    {
        var fault = new FaultInterceptor();
        var (a, b, administrator) = await DirectSite.CreatePair(observer: fault);
        var project = (await a.Site.CreateProject(administrator, "first", "First", Cancel)).AssertCommitted();
        var other = (await a.Site.CreateProject(administrator, "other", "Other", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (deleted, _) = (await a.Site.CreatePage(administrator, project.Id, "Deleted", "Text", null, null, Cancel)).AssertCommitted();
        (await a.Site.Delete(administrator, deleted, Cancel)).AssertCommitted();
        SliceFiles? files = null;
        if (file is not null)
        {
            var (document, version) = (await ProductSlice.CreateDocument(a.Site, administrator, project.Id, "Document", file, null, Cancel)).AssertCommitted();
            var (gone, _) = (await ProductSlice.CreateDocument(a.Site, administrator, project.Id, "Gone", file, null, Cancel)).AssertCommitted();
            (await a.Site.Delete(administrator, gone, Cancel)).AssertCommitted();
            files = new SliceFiles(document, version, gone, (await ProductSlice.AddAttachment(a.Site, administrator, page.Id, file, Cancel)).AssertCommitted());
        }

        return new SliceWorld(a, b, fault)
        {
            Files = files,
            Group = (await a.Site.CreatePrincipal(administrator, new PrincipalRequest(PrincipalKind.Group, "Group"), Cancel)).AssertCommitted(),
            Administrator = administrator,
            User = (await a.Site.CreatePrincipal(administrator, new PrincipalRequest(PrincipalKind.User, "User"), Cancel)).AssertCommitted(),
            Project = project.Id,
            OtherProject = other.Id,
            Page = page,
            Revision = revision.Id,
            DeletedPage = deleted,
            Configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted().Id,
        };
    }

    /// <summary>The rows a handler wrote are those of the changes it logged, each way (goal 4).</summary>
    public async Task AssertRowsAndChangesTogether(Func<SliceWorld, Task<bool>> handler)
    {
        var before = await State.Of(this);

        Assert.True(await handler(this), "The write was refused.");

        var after = await State.Of(this);
        var logged = after.Changes.Where(c => !before.Changes.Select(b => b.Id).Contains(c.Id)).ToList();
        Assert.NotEmpty(logged);

        // Every row that is new carries the coordinates of a change just logged (N-3).
        var held = before.Rows.Select(r => r.Entity).ToHashSet();
        var created = after.Rows.Where(r => !held.Contains(r.Entity)).ToList();
        Assert.All(created, r => Assert.Contains(r.Origin, logged.Select(c => c.Coordinates)));

        // Every row that was there and is another now is the subject of one, and every change has its row.
        var changed = after.Rows.Where(r => held.Contains(r.Entity) && !before.Rows.Contains(r)).Select(r => r.Entity).ToList();
        Assert.Empty(changed.Except(logged.Select(Subject)));
        Assert.Empty(logged.Select(Subject).Except(created.Select(r => r.Entity).Concat(changed)));
    }

    /// <summary>The handler, made to fail as its change is inserted and then as its transaction commits, leaves nothing; made again it commits.</summary>
    public async Task AssertNeitherAfterAFault(Func<SliceWorld, Task<bool>> handler)
    {
        var before = await State.Of(this);
        foreach (var point in new[] { FaultPoint.Change, FaultPoint.Commit })
        {
            Fault.Armed = point;
            await Assert.ThrowsAnyAsync<Exception>(() => handler(this));
            Assert.True(Fault.Armed is null, $"The write never reached the fault at {point}.");

            var after = await State.Of(this);
            Assert.Equal(before.Changes.Select(c => c.Id).Order(), after.Changes.Select(c => c.Id).Order());
            Assert.True(before.Rows.ToHashSet().SetEquals(after.Rows), $"Rows were left by a write that failed at {point}.");
            Assert.Equal(before.Next, after.Next);
        }

        // What failed took no sequence and is not in the way of the write made again.
        Assert.True(await handler(this), "The write was refused.");
    }

    public async ValueTask DisposeAsync()
    {
        await direct.DisposeAsync();
        await peer.DisposeAsync();
    }

    private static EntityRef Subject(ChangeRow change) => new(change.EntityType, change.EntityId);

    private sealed record State(IReadOnlyList<ReplicatedRow> Rows, IReadOnlyList<ChangeRow> Changes, Sequence Next)
    {
        public static async Task<State> Of(SliceWorld w) => new(
            await w.Direct.Read(r => r.ReplicatedRows(Cancel)), await w.Direct.Read(r => r.Changes(Cancel)), (await w.Direct.Read(r => r.Counter(Cancel)))!.NextSequence);
    }
}

internal sealed record SliceFiles(EntityRef Document, EntityRef Version, EntityRef DeletedDocument, EntityRef Attachment);

internal enum FaultPoint
{
    /// <summary>As the row of the change log is inserted.</summary>
    Change,

    /// <summary>As the transaction that inserted one commits.</summary>
    Commit,
}

/// <summary>Fails one write transaction at a point, once.</summary>
internal sealed class FaultInterceptor : DbCommandInterceptor, IDbTransactionInterceptor
{
    private bool _logged;

    public FaultPoint? Armed { get; set; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Inserting(command);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Inserting(command);
        return ValueTask.FromResult(result);
    }

    public ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (Armed == FaultPoint.Commit && _logged)
        {
            Fail();
        }

        return ValueTask.FromResult(result);
    }

    private void Inserting(DbCommand command)
    {
        if (Armed is null || !command.CommandText.Contains("INSERT INTO \"Change\"", StringComparison.Ordinal))
        {
            return;
        }

        _logged = true;
        if (Armed == FaultPoint.Change)
        {
            Fail();
        }
    }

    private void Fail()
    {
        Armed = null;
        _logged = false;
        throw new InvalidOperationException("A fault the test injects.");
    }
}
