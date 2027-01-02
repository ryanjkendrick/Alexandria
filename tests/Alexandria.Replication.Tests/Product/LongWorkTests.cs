using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.Product;

// P0-19, part 3, the long work that holds a site's write lock (rulings, section 2), on the run's provider:
// re-projection stores only what changed (a); a seed load inserts its receipts with no read before each
// (b; its limits are shown on PostgreSQL, in OnPostgreSql/SeedLoadLimitTests); pruning in transactions of
// a bounded number of rows (c); activity audit retention reads only what may be old enough (d); a seed
// export builds its document after its read (e); and a batch reads the buffer by stream, reason and
// identifier (f). Each shows what the statements are, which the earlier code sent otherwise.
public sealed partial class LongWorkTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // (a) P-9 (pins that re-projection writes only the projections that changed, and finds no row by a
    // read of its own when nothing changed): a build that raises the rule version runs the re-projection
    // step. The projections it computes are the ones stored, so it reads no page, document or project by
    // its key, and updates none.
    [Fact]
    public async Task A_reprojection_that_changes_nothing_reads_no_row_by_its_key_and_writes_none()
    {
        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(observer: log);
        await using var siteA = a;
        await using var siteB = b;
        await Content(a, admin);

        log.Recording = true;
        await a.Site.Upgrade(new BuildProfile(new RuleVersions(new RuleVersion(2), RuleVersion.One)), Cancel);
        log.Recording = false;

        Assert.Equal(2, (await a.Read(r => r.State(default)))!.ProjectionRuleVersion);
        var projectedRows = new Regex("""FROM "(Page|Document|Project)" AS "?\w+"?\s+WHERE "?\w+"?\."Id" = @""");
        Assert.DoesNotContain(log.Statements, s => projectedRows.IsMatch(s));
        Assert.DoesNotContain(log.Statements, s => Regex.IsMatch(s, """UPDATE "(Page|Document|Project)" """));
        Assert.Equal(await a.Site.RecomputeProjections(Cancel), await a.Site.ObserveProjections(Cancel));
    }

    // (a) P-9 (pins that a projection stored wrong is still put right, and, since the review's finding 8,
    // that the rows to write are read by their keys together, not each by a statement of its own): a
    // page's stored placement and a project's key are made wrong by a write of the test's own; the
    // re-projection stores the computed ones, and the stored projections are the recomputed ones again.
    [Fact]
    public async Task A_reprojection_stores_the_projections_that_differ()
    {
        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(observer: log);
        await using var siteA = a;
        await using var siteB = b;
        var (project, page) = await Content(a, admin);
        var expected = await a.Site.RecomputeProjections(Cancel);
        await a.Store.Transactions.Run(
            new Rewrite(async w =>
            {
                await w.Store(page.Id, new PageProjected(null, true, false, false), default);
                await w.Store(project.Id, new ProjectProjected("WRONG", false, true), default);
                await w.Flush(default);
            }),
            Cancel);
        AssertSetup(!Equals(expected, await a.Site.ObserveProjections(Cancel)), "the stored projections to differ from the computed ones");

        log.Recording = true;
        await a.Site.Upgrade(new BuildProfile(new RuleVersions(new RuleVersion(2), RuleVersion.One)), Cancel);
        log.Recording = false;

        Assert.Equal(expected, await a.Site.ObserveProjections(Cancel));
        // A read of one row by its key ends in a limit of one; the read of a chunk of keys does not, though
        // with one key in the chunk SQLite names it by an equality as well.
        Assert.DoesNotContain(log.Statements, s => Regex.IsMatch(s, """FROM "(Page|Document|Project)" AS "?\w+"?\s+WHERE "?\w+"?\."Id" = @\w+\s+LIMIT 1"""));
        Assert.Contains(log.Statements, s => Regex.IsMatch(s, """UPDATE "Page" """));
    }

    // (b) K-2 (pins that a seed load inserts the receipts it records with no read of each before it):
    // A holds a deleted page and audit events, so its seed calls for receipts. A new instance of B loads
    // it; the load reads no receipt by its key, and holds one receipt for each the seed calls for.
    [Fact]
    public async Task A_seed_load_reads_no_receipt_before_inserting_it()
    {
        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(observer: log);
        await using var siteA = a;
        await using var siteB = b;
        var (_, page) = await Content(a, admin);
        (await a.Site.Delete(admin, page, Cancel)).AssertCommitted();
        (await a.Site.WriteAuditEvent(admin, AuditClass.Activity, "viewed", null, Cancel)).AssertCommitted();
        var seed = (await a.Site.ExportSeed(Cancel)).Seed!;
        await using var fresh = await b.NewInstance();

        log.Recording = true;
        await fresh.Site.LoadSeed(seed, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        log.Recording = false;

        var load = Assert.Single(log.Transactions, t => t.Any(s => s.Contains("INSERT INTO \"SiteState\"", StringComparison.Ordinal)));
        Assert.DoesNotContain(load, s => Regex.IsMatch(s, """FROM "Receipt" AS "?\w+"?\s+WHERE """));
        var rows = SeedDocument.FromBytes(seed).Rows.All().ToList();
        var called = rows.OfType<AuditEventRow>().Select(e => (ReceiptKind.AuditEvent, ReceiptKeys.Audit(e.Id)))
            .Concat(rows.OfType<PageRow>().SelectMany(p => p.Deletes.Select(d => (ReceiptKind.DeleteRecord, ReceiptKeys.Delete(p.Entity, d.Origin)))))
            .ToList();
        AssertSetup(called.Any(c => c.Item1 == ReceiptKind.DeleteRecord), "the seed to carry a delete record");
        foreach (var (kind, key) in called)
        {
            Assert.NotNull(await fresh.Read(r => r.Receipt(kind, key, default)));
        }
    }

    // (c) K-1 (pins that a stream's prefix is pruned by transactions of at most the bound, one after
    // another, and that what they prune is what one transaction would): two pairs alike but for the
    // bound, three rows in one and no bound to speak of in the other, prune at B the same changes; with
    // the bound, each stream takes a transaction for every three rows or part of three.
    [Fact]
    public async Task Pruning_takes_a_transaction_for_each_bounded_part_of_a_stream_and_prunes_what_one_would()
    {
        const int Bound = 3;
        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { PruneTransactionRows = Bound }, observer: log);
        await using var siteA = a;
        await using var siteB = b;
        var (wa, wb, wadmin) = await DirectSite.CreatePair();
        await using var wholeA = wa;
        await using var wholeB = wb;
        foreach (var (x, y, z) in new[] { (a, b, admin), (wa, wb, wadmin) })
        {
            await Content(x, z);
            await Content(x, z);
            await Settle(x, y);
            Advance(PastTheAge, x, y);
            await Settle(x, y);
        }

        log.Recording = true;
        var bounded = (await b.Site.PruneChangeLog(Cancel)).Pruned;
        log.Recording = false;
        var whole = (await wb.Site.PruneChangeLog(Cancel)).Pruned;

        Assert.Equal(whole.Select(c => c.Coordinates), bounded.Select(c => c.Coordinates));
        var deletes = log.Statements.Count(s => s.StartsWith("DELETE FROM \"Change\"", StringComparison.Ordinal));
        var expected = bounded.GroupBy(c => c.Coordinates.Stream).Sum(s => (s.Count() + Bound - 1) / Bound);
        AssertSetup(bounded.GroupBy(c => c.Coordinates.Stream).Any(s => s.Count() > Bound), "a stream with more rows to prune than the bound");
        Assert.Equal(expected, deletes);
    }

    // (c) K-1 (pins that a pass stopped at the bound by a row it may not prune ends there): the bound is
    // the number of prunable rows of A's stream at B exactly, so the transaction that reaches it reads the
    // next row, may not prune it, and no further transaction runs for the stream.
    [Fact]
    public async Task A_part_that_ends_at_the_bound_before_a_row_kept_ends_the_streams_pruning()
    {
        var (wa, wb, wadmin) = await DirectSite.CreatePair();
        await using var wholeA = wa;
        await using var wholeB = wb;
        await AgedAndSettledWithOneKept(wa, wb, wadmin);
        var whole = (await wb.Site.PruneChangeLog(Cancel)).Pruned;
        var ofA = whole.Count(c => c.Coordinates.Stream.Site == DirectSite.SiteA);
        AssertSetup(ofA > 0, "rows of A's stream to prune at B");

        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { PruneTransactionRows = ofA }, observer: log);
        await using var siteA = a;
        await using var siteB = b;
        await AgedAndSettledWithOneKept(a, b, admin);
        log.Recording = true;
        var bounded = (await b.Site.PruneChangeLog(Cancel)).Pruned;
        log.Recording = false;

        Assert.Equal(whole.Select(c => c.Coordinates), bounded.Select(c => c.Coordinates));
        Assert.Equal(
            whole.Select(c => c.Coordinates.Stream).Distinct().Count(),
            log.Statements.Count(s => s.StartsWith("DELETE FROM \"Change\"", StringComparison.Ordinal)));
    }

    // (c) K-1 (the review's finding 2: a bound of int.MaxValue, the natural way to say "no bound", once
    // overflowed the size of the read and made every pass throw): with it, B prunes as with the default.
    [Fact]
    public async Task A_bound_of_int_MaxValue_prunes_what_the_default_does()
    {
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { PruneTransactionRows = int.MaxValue });
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "pmax", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        Advance(PastTheAge, a, b);
        await Settle(a, b);

        var pruned = (await b.Site.PruneChangeLog(Cancel)).Pruned;

        Assert.NotEmpty(pruned);
    }

    // (d) K-3 (pins that activity audit retention reads no receipt for each event, nor any event its
    // period cannot have passed for on the wall clock): with a period of ten days, the statements of a
    // pass with two activity events written a day ago are the statements of one with seven.
    [Fact]
    public async Task Activity_audit_retention_sends_as_many_statements_for_seven_recent_events_as_for_two()
    {
        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { ActivityAuditPeriod = TimeSpan.FromDays(10) }, observer: log);
        await using var siteA = a;
        await using var siteB = b;

        async Task<int> PassWith(int events)
        {
            for (var i = 0; i < events; i++)
            {
                (await a.Site.WriteAuditEvent(admin, AuditClass.Activity, "viewed", null, Cancel)).AssertCommitted();
            }

            await Settle(a, b);
            Advance(TimeSpan.FromDays(1), a, b);
            log.Clear();
            log.Recording = true;
            Assert.Equal(0, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
            log.Recording = false;
            return log.Statements.Count;
        }

        var withTwo = await PassWith(2);
        var withSeven = await PassWith(5);
        Assert.Equal(withTwo, withSeven);
        Assert.DoesNotContain(log.Statements, s => Regex.IsMatch(s, """FROM "AuditEvent" AS "?\w+"?\s+WHERE "?\w+"?\."Class" = @\w+$"""));
    }

    // (d) K-3 and K-2 (pins the edge of the narrowed read): with a period of ten days, an activity event
    // acknowledged by B is kept a tick before its period has passed on both clocks, and removed as it
    // has.
    [Fact]
    public async Task An_activity_audit_event_is_removed_as_its_period_passes_and_not_a_tick_before()
    {
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { ActivityAuditPeriod = TimeSpan.FromDays(10) });
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var activity = (await a.Site.WriteAuditEvent(admin, AuditClass.Activity, "viewed", null, Cancel)).AssertCommitted();
        var written = (await a.Read(r => r.Find<AuditEventRow>(activity.Id, default)))!;
        var receipt = (await a.Read(r => r.Receipt(ReceiptKind.AuditEvent, ReceiptKeys.Audit(activity.Id), default)))!;
        await Settle(a, b);
        var latest = new[] { written.CreatedAt, receipt.StoredAt, DateTimeOffset.FromUnixTimeMilliseconds(written.Hlc.PhysicalMilliseconds) }.Max();
        var tick = TimeSpan.FromTicks(1);
        var untilPassed = latest + TimeSpan.FromDays(10) - a.Clock.GetUtcNow();
        AssertSetup(untilPassed > TimeSpan.Zero, "the period not to have passed yet");
        Advance(untilPassed - tick, a);

        Assert.Equal(0, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
        Advance(tick + tick, a);
        Assert.Equal(1, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
        Assert.Null(await a.Read(r => r.Find<AuditEventRow>(activity.Id, default)));
    }

    // (d) K-3 (the review's finding 1: the pass that removes events): 600 activity events past a period
    // of ten days and acknowledged by B are removed by one pass at A, each with its receipt; the receipts
    // are forgotten by a statement for each 500 of them, not one for each event.
    [Fact]
    public async Task A_pass_that_removes_600_activity_events_forgets_their_receipts_in_two_statements()
    {
        const int Events = 600;
        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { ActivityAuditPeriod = TimeSpan.FromDays(10) }, observer: log);
        await using var siteA = a;
        await using var siteB = b;
        var ids = await ActivityEvents(a, admin, Events);
        await Settle(a, b);
        Advance(TimeSpan.FromDays(11), a, b);
        await Settle(a, b);

        log.Recording = true;
        Assert.Equal(Events, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
        log.Recording = false;

        Assert.Equal(2, log.Statements.Count(s => s.StartsWith("DELETE FROM \"Receipt\"", StringComparison.Ordinal)));
        foreach (var id in ids)
        {
            Assert.Null(await a.Read(r => r.Find<AuditEventRow>(id, default)));
            Assert.Null(await a.Read(r => r.Receipt(ReceiptKind.AuditEvent, ReceiptKeys.Audit(id), default)));
        }
    }

    // (d) K-3 (the review's finding 1: the events one transaction removes are bounded): with a bound of
    // 250, the 600 events due and acknowledged are removed by three transactions, of 250, 250 and 100,
    // each forgetting its receipts by one statement; every event and every receipt is gone, as with no
    // bound.
    [Fact]
    public async Task Activity_audit_retention_removes_the_events_due_by_transactions_of_at_most_the_bound()
    {
        const int Events = 600;
        const int Bound = 250;
        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(
            e => e with { ActivityAuditPeriod = TimeSpan.FromDays(10), ActivityAuditTransactionEvents = Bound }, observer: log);
        await using var siteA = a;
        await using var siteB = b;
        var ids = await ActivityEvents(a, admin, Events);
        await Settle(a, b);
        Advance(TimeSpan.FromDays(11), a, b);
        await Settle(a, b);

        log.Recording = true;
        Assert.Equal(Events, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
        log.Recording = false;

        Assert.Equal(3, log.Statements.Count(s => s.StartsWith("DELETE FROM \"Receipt\"", StringComparison.Ordinal)));
        foreach (var id in ids)
        {
            Assert.Null(await a.Read(r => r.Find<AuditEventRow>(id, default)));
            Assert.Null(await a.Read(r => r.Receipt(ReceiptKind.AuditEvent, ReceiptKeys.Audit(id), default)));
        }

        Assert.Equal(0, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
    }

    // (d) K-3 and K-2 (the review's finding 3: the tick itself): the period counts the age itself
    // (RemovalAge.HasPassed), so an event whose latest wall reading is exactly now less the period is
    // removed; a narrowed read that left that tick out would keep it.
    [Fact]
    public async Task An_activity_audit_event_is_removed_at_the_exact_tick_its_period_passes()
    {
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { ActivityAuditPeriod = TimeSpan.FromDays(10) });
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var activity = (await a.Site.WriteAuditEvent(admin, AuditClass.Activity, "viewed", null, Cancel)).AssertCommitted();
        var written = (await a.Read(r => r.Find<AuditEventRow>(activity.Id, default)))!;
        var receipt = (await a.Read(r => r.Receipt(ReceiptKind.AuditEvent, ReceiptKeys.Audit(activity.Id), default)))!;
        await Settle(a, b);
        var latest = new[] { written.CreatedAt, receipt.StoredAt, DateTimeOffset.FromUnixTimeMilliseconds(written.Hlc.PhysicalMilliseconds) }.Max();
        var untilPassed = latest + TimeSpan.FromDays(10) - a.Clock.GetUtcNow();
        AssertSetup(untilPassed > TimeSpan.Zero, "the period not to have passed yet");
        Advance(untilPassed, a);

        Assert.Equal(1, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
    }

    // (e) The seed export (pins that the document is built once the read has ended): the read the export
    // makes in its one read transaction returns what it read, not a document.
    [Fact]
    public async Task A_seed_export_builds_its_document_after_its_read()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Content(a, admin);
        var store = new ReadsNoted(a.Store);
        var exporter = new SiteService(a.Site.Environment, store);

        var export = await exporter.ExportSeed(Cancel);

        Assert.NotNull(export.Seed);
        var read = Assert.Single(store.Consistent);
        Assert.False(typeof(SeedDocument).IsAssignableFrom(read), $"the export's read returned a {read.Name}");
        Assert.Equal(
            SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!).Rows.All().Count(),
            SeedDocument.FromBytes(export.Seed).Rows.All().Count());
    }

    // (f) D-5 and decision 59 (pins that a batch reads the buffer by stream, reason and identifier, not
    // whole): a page of A's waits at B for its project, given to B out of stream. The batch that brings
    // the project releases the page, and reads the whole buffer nowhere.
    [Fact]
    public async Task A_batch_releases_a_waiting_change_without_reading_the_whole_buffer()
    {
        var log = new StatementLog();
        var (a, b, admin) = await DirectSite.CreatePair(observer: log);
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var held = (await a.Read(r => r.Changes(default))).Select(c => c.Id).ToHashSet();
        var (_, page) = await Content(a, admin);
        var created = (await a.Read(r => r.Changes(default))).Where(c => !held.Contains(c.Id)).ToList();
        var ofPage = created.First(c => c.EntityId == page.Id);
        var waiting = Assert.Single((await b.Site.ReceiveOutOfStream(ofPage.ToEnvelope(), Cancel)).Received);
        AssertSetup(waiting.Buffered == BufferReason.MissingDependencies, $"the page to wait at B ({waiting.Disposition})");

        var link = new DirectLink(a.Site, DirectSite.SiteB);
        var handshake = await b.Site.OpenPull(DirectSite.SiteA, link, Cancel);
        var released = new List<ReceivedChange>();
        log.Recording = true;
        foreach (var span in handshake.Streams)
        {
            released.AddRange((await b.Site.PullChanges(DirectSite.SiteA, link, span.Stream, span.Through, null, null, null, Cancel)).FromBuffer);
        }

        log.Recording = false;

        Assert.Contains(released, r => r.Id == ofPage.Id && r.Disposition == ChangeDisposition.Applied);
        Assert.Empty(await b.Read(r => r.Buffer(default)));
        Assert.DoesNotContain(log.Statements, s => Regex.IsMatch(s, """FROM "BufferedChange" AS "?\w+"?$"""));
    }

    // ---- helpers -------------------------------------------------------------------------------

    /// <summary>A project at the site with a page and a document in it, and a child page.</summary>
    private static async Task<(EntityRef Project, EntityRef Page)> Content(DirectSite site, EntityRef admin)
    {
        var key = $"p{Guid.NewGuid():N}"[..8];
        var project = (await site.Site.CreateProject(admin, key, "Project", Cancel)).AssertCommitted();
        var (page, _) = (await site.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        (await site.Site.CreatePage(admin, project.Id, "Child", "Text", page.Id, null, Cancel)).AssertCommitted();
        return (project, page);
    }

    /// <summary>
    /// <paramref name="count"/> activity events at the site: one written by the site, and copies of it
    /// with identifiers of their own and their receipts, added by a write of the test's own (the review's
    /// way of making many quickly).
    /// </summary>
    private static async Task<IReadOnlyList<EntityId>> ActivityEvents(DirectSite site, EntityRef admin, int count)
    {
        var first = (await site.Site.WriteAuditEvent(admin, AuditClass.Activity, "viewed", null, Cancel)).AssertCommitted();
        var row = (await site.Read(r => r.Find<AuditEventRow>(first.Id, default)))!;
        var receipt = (await site.Read(r => r.Receipt(ReceiptKind.AuditEvent, ReceiptKeys.Audit(first.Id), default)))!;
        var clones = Enumerable.Range(1, count - 1).Select(_ => row with { Id = new EntityId(Guid.CreateVersion7()) }).ToList();
        await site.Store.Transactions.Run(
            new Rewrite(async w =>
            {
                foreach (var clone in clones)
                {
                    w.Add(clone);
                }

                w.AddReceipts(clones.Select(c => receipt with { Key = ReceiptKeys.Audit(c.Id) }));
                await w.Flush(default);
            }),
            Cancel);
        return [first.Id, .. clones.Select(c => c.Id)];
    }

    /// <summary>Content at A, settled and aged past K-2's minimum on both clocks, then one more change of A's that B holds but has not aged.</summary>
    private static async Task AgedAndSettledWithOneKept(DirectSite a, DirectSite b, EntityRef admin)
    {
        await Content(a, admin);
        await Settle(a, b);
        Advance(PastTheAge, a, b);
        await Settle(a, b);
        await Content(a, admin);
        await Settle(a, b);
    }

    /// <summary>Exchanges until each side has received and acknowledged what the other holds.</summary>
    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void Advance(TimeSpan duration, params DirectSite[] sites)
    {
        foreach (var site in sites)
        {
            site.Clock.Advance(duration);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>A write of the test's own, committed under the exclusion.</summary>
    private sealed class Rewrite(Func<ISiteWriter, Task> write) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await write(writer);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>A store that notes the type each consistent read returns, and does what the store it wraps does.</summary>
    private sealed class ReadsNoted(ISiteStore inner) : ISiteStore
    {
        public ConcurrentQueue<Type> Consistent { get; } = new();

        public ISequenceAllocator Transactions => inner.Transactions;

        public Task CreateSchema(CancellationToken cancellationToken) => inner.CreateSchema(cancellationToken);

        public Task<LogTruncation> TruncateLog(CancellationToken cancellationToken) => inner.TruncateLog(cancellationToken);

        public Task<T> Read<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken) => inner.Read(read, cancellationToken);

        public Task<T> ReadConsistent<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken)
        {
            Consistent.Enqueue(typeof(T));
            return inner.ReadConsistent(read, cancellationToken);
        }
    }

    /// <summary>
    /// Records the text of every statement a store sends while recording is on, with the transaction it
    /// was sent in: numbered as each begins on its connection, since a client may reuse its transaction
    /// objects.
    /// </summary>
    private sealed class StatementLog : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private readonly ConcurrentQueue<(int Transaction, string Text)> _statements = new();
        private readonly ConditionalWeakTable<DbConnection, StrongBox<int>> _open = new();
        private int _begun;

        public bool Recording { get; set; }

        public IReadOnlyList<string> Statements => [.. _statements.Select(s => s.Text)];

        /// <summary>The statements sent inside a transaction, by transaction, in the order each began.</summary>
        public IReadOnlyList<IReadOnlyList<string>> Transactions =>
            [.. _statements.Where(s => s.Transaction > 0).GroupBy(s => s.Transaction).OrderBy(g => g.Key).Select(g => (IReadOnlyList<string>)[.. g.Select(s => s.Text)])];

        public void Clear() => _statements.Clear();

        public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        {
            Begin(connection);
            return result;
        }

        public ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            Begin(connection);
            return ValueTask.FromResult(result);
        }

        public DbTransaction TransactionUsed(DbConnection connection, TransactionEventData eventData, DbTransaction result)
        {
            Begin(connection);
            return result;
        }

        public ValueTask<DbTransaction> TransactionUsedAsync(
            DbConnection connection, TransactionEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            Begin(connection);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Note(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Note(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Note(command);
            return ValueTask.FromResult(result);
        }

        private void Begin(DbConnection connection) => _open.AddOrUpdate(connection, new StrongBox<int>(Interlocked.Increment(ref _begun)));

        private void Note(DbCommand command)
        {
            if (Recording)
            {
                var transaction = command.Transaction is not null && command.Connection is { } connection && _open.TryGetValue(connection, out var number)
                    ? number.Value
                    : 0;
                _statements.Enqueue((transaction, command.CommandText.Trim()));
            }
        }
    }
}
