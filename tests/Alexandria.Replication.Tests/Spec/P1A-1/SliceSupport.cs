using System.Data.Common;
using System.Globalization;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Simulation.Hosting;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

/// <summary>
/// The subjects of this package (decision 118). One the engineer has to build something for is listed in
/// pending-cases.txt; the subjects whose names end in "held" hold what phase 0 has already and are not.
/// </summary>
internal static class Subjects
{
    public const string DataModel = "P1A-1/data-model";
    public const string DataModelHeld = "P1A-1/data-model-held";
    public const string Migrations = "P1A-1/migrations";
    public const string SqliteFile = "P1A-1/sqlite-file";
    public const string DurableCommits = "P1A-1/durable-commits";
    public const string WriterQueue = "P1A-1/writer-queue";
    public const string WriterQueueHeld = "P1A-1/writer-queue-held";
    public const string Checkpoint = "P1A-1/checkpoint";
    public const string ChangeBesideRowHeld = "P1A-1/change-beside-row-held";
    public const string FilesByHash = "P1A-1/files-by-hash";
    public const string NamedWritersHeld = "P1A-1/named-writers-held";
    public const string RunningTime = "P1A-1/running-time";
    public const string RunningTimeHeld = "P1A-1/running-time-held";
    public const string OutputHash = "P1A-1/output-hash";
    public const string OutputHashHeld = "P1A-1/output-hash-held";
    public const string SignInName = "P1A-1/sign-in-name";
    public const string CredentialHeld = "P1A-1/credential-held";
    public const string AuditClassOfReceipt = "P1A-1/receipt-audit-class";
    public const string IndexFeed = "P1A-1/index-feed";

    /// <summary>Of the follow-up (decision 134), which no case says.</summary>
    public const string BlankMediaType = "P1A-1/blank-media-type";

    /// <summary>
    /// Of the follow-up (decision 137): whose versions a message refused for its rule version records, which no case
    /// says.
    /// </summary>
    public const string RefusedVersions = "P1A-1/refused-versions";

    /// <summary>As <see cref="RefusedVersions"/> (decision 140): what K-4 says of such a message, which the product did already.</summary>
    public const string RefusedVersionsHeld = "P1A-1/refused-versions-held";

    /// <summary>
    /// Of the follow-up (decision 140): the reason recorded where more than one ground of D-7 holds, and what is not
    /// rejected because the build cannot read it, which no case says.
    /// </summary>
    public const string RejectionReasons = "P1A-1/rejection-reasons";

    /// <summary>
    /// Of the follow-up (decision 140): which publications and embedding sets a site refuses to write itself, which no case
    /// says and the product did already.
    /// </summary>
    public const string OwnPublicationsHeld = "P1A-1/own-publications-held";

    /// <summary>Of the follow-up (decision 140): what of a directory's entry is compared and written, where C-173 does not say.</summary>
    public const string DirectoryEntry = "P1A-1/directory-entry";

    /// <summary>
    /// Of the follow-up (decisions 140 and 141): what is judged after the last round at the end of a transaction, and what
    /// never is there, which no case says.
    /// </summary>
    public const string JudgingOrder = "P1A-1/judging-order";

    /// <summary>Of the follow-up (decision 140): what a restore that has stopped does when it is completed, which no case says.</summary>
    public const string StoppedRestore = "P1A-1/stopped-restore";

    /// <summary>As <see cref="StoppedRestore"/>: what the product did already when the tests were written.</summary>
    public const string StoppedRestoreHeld = "P1A-1/stopped-restore-held";

    /// <summary>
    /// Of the follow-up (decision 144): a chunk set that is served when the site holds the chunks by then, which no case says,
    /// since only a race shows it.
    /// </summary>
    public const string ServedSetNotNeeded = "P1A-1/served-set-not-needed";

    /// <summary>
    /// What C-190 says of the pruning of a second creation that comes redacted (decision 145), which the product has to build;
    /// the rest of the case it did already.
    /// </summary>
    public const string RedactedSecondCreation = "P1A-1/redacted-second-creation";

    /// <summary>
    /// Of the follow-up (decision 145): what an answer to the read-only incarnation call says of the peer's incarnations, as a
    /// completion and an enabling take it in, where C-192 does not say.
    /// </summary>
    public const string PeersIncarnationsOfAnAnswer = "P1A-1/peers-incarnations-of-an-answer";

    /// <summary>
    /// As <see cref="PeersIncarnationsOfAnAnswer"/>: what the product did already, the site's own incarnations above all, which
    /// an enabling and a completion that adopt nothing leave to the next exchange. No case says it of an enabling.
    /// </summary>
    public const string IncarnationsOfAnAnswerHeld = "P1A-1/incarnations-of-an-answer-held";

    /// <summary>
    /// Of the follow-up (decision 146): the mark of a restore that an instance answers which the site knows, or learns by that
    /// answer, to be an older one of its peer, where C-193 does not say.
    /// </summary>
    public const string MarkOfAnOlderInstance = "P1A-1/mark-of-an-older-instance";

    /// <summary>
    /// As <see cref="MarkOfAnOlderInstance"/>: an enabling that such an instance alone answers. Tests of C-138 and C-183 that
    /// decision 146 changed are here, since the rest of those cases passes.
    /// </summary>
    public const string EnablingByAnOlderInstance = "P1A-1/enabling-by-an-older-instance";

    /// <summary>As <see cref="MarkOfAnOlderInstance"/>: what such an instance has pruned, at a restore.</summary>
    public const string PrunedByAnOlderInstance = "P1A-1/pruned-by-an-older-instance";

    /// <summary>As <see cref="MarkOfAnOlderInstance"/>: what decision 146 leaves as it was, and both sides did already.</summary>
    public const string OlderInstanceHeld = "P1A-1/older-instance-held";

    /// <summary>
    /// Of the follow-up (decision 148): the operator's acknowledgement given with a load that does not rejoin counts for nothing,
    /// also at a later enabling. The last clause of C-193 is here, since the rest of the case is of decision 146.
    /// </summary>
    public const string AcknowledgementOfALoad = "P1A-1/acknowledgement-of-a-load";

    /// <summary>As <see cref="AcknowledgementOfALoad"/>: that a restore waits for an incarnation that has reported, acknowledged or not.</summary>
    public const string AcknowledgementOfALoadHeld = "P1A-1/acknowledgement-of-a-load-held";

    /// <summary>
    /// Of the follow-up (decision 146): a restore that has stopped at pruned history judges nothing more. The test of C-176
    /// that the decision changed is here, since the rest of the case passes.
    /// </summary>
    public const string StoppedAtPrunedHistory = "P1A-1/stopped-at-pruned-history";

    /// <summary>
    /// Of the follow-up (decision 149): a pull whose handshake is refused answers with that refusal, whatever stops its
    /// instance afterwards. No case says it.
    /// </summary>
    public const string RefusedHandshake = "P1A-1/refused-handshake";

    /// <summary>As <see cref="RefusedHandshake"/>: a pull whose handshake was completed answers as its instance stands at its end.</summary>
    public const string PullBesideAnotherHeld = "P1A-1/pull-beside-another-held";

    /// <summary>As <see cref="RefusedHandshake"/>: a site whose peer is lost for good after it gave the mark, which both sides did already.</summary>
    public const string LostPeerHeld = "P1A-1/lost-peer-held";

    /// <summary>As <see cref="RefusedHandshake"/>: of two attempts that adopt a seed beside each other, neither checks it for pruned history.</summary>
    public const string CheckedAtItsHandshakes = "P1A-1/checked-at-its-handshakes";

    /// <summary>As <see cref="CheckedAtItsHandshakes"/>: a seed whose load alone was told, which both sides did already.</summary>
    public const string CheckedAtItsHandshakesHeld = "P1A-1/checked-at-its-handshakes-held";

    /// <summary>What C-135 says of the exchange that lifts the fence of a refusal as deregistered (decision 146); the rest of the case passes.</summary>
    public const string RegisteredWhereTheFenceIsLifted = "P1A-1/registered-where-the-fence-is-lifted";

    /// <summary>
    /// Of decision 161 (5), which has no case: what ends the alert of a refusal as not registered at a site that holds no row of its
    /// peer's site. Both sides did it already, and what decision 122 has them build for such a site could undo it.
    /// </summary>
    public const string EndedWithoutTheRowHeld = "P1A-1/ended-without-the-row-held";

    /// <summary>
    /// The new moment of C-075 (decision 163): a start on a build of another rule version leaves no pull that counts for retention.
    /// It is no test of the case until both sides have it, since a pending line for the case would skip what the case holds already.
    /// </summary>
    public const string PullUnderAnotherRuleVersion = "P1A-1/pull-under-another-rule-version";

    /// <summary>As <see cref="PullUnderAnotherRuleVersion"/>, for what such a start leaves, and for a start on the same rule version, which takes nothing back.</summary>
    public const string RuleVersionOfAPullHeld = "P1A-1/rule-version-of-a-pull-held";

    /// <summary>As <see cref="PullUnderAnotherRuleVersion"/>, for a backup or a seed loaded onto a build of another rule version (P-9).</summary>
    public const string LoadedUnderAnotherRuleVersion = "P1A-1/loaded-under-another-rule-version";

    /// <summary>Of decision 162 (5), which has no case: what goes and what stays of a report kept from an instance that the row shows to be an older one.</summary>
    public const string KeptOfAnOlderInstance = "P1A-1/kept-of-an-older-instance";

    /// <summary>As <see cref="KeptOfAnOlderInstance"/>, for the pull and the rule versions that stay.</summary>
    public const string KeptOfAnOlderInstanceHeld = "P1A-1/kept-of-an-older-instance-held";

    /// <summary>Of decision 162 (3), which has no case: the alert for what an instance lacks of a retired stream, where the instance stops as gone back.</summary>
    public const string LackedAtAStop = "P1A-1/lacked-at-a-stop";

    /// <summary>Of decision 154 (2), which no case says of a seed: a stream reported without its incarnation gives no mark (I-10, I-7).</summary>
    public const string ReportedWithoutItsIncarnationHeld = "P1A-1/reported-without-its-incarnation-held";

    /// <summary>
    /// Of decision 157, where C-200 does not say it: a purge that waits for a missing dependency accounts for nothing, at a site that
    /// runs on and at a seed's opening (D-10, I-7).
    /// </summary>
    public const string WaitingPurgeHeld = "P1A-1/waiting-purge-held";

    /// <summary>
    /// Of decision 164 (1), which has no case: a site judges its buffer when it pulls and is answered, and neither when it is asked
    /// nor where its pull is refused (T-4).
    /// </summary>
    public const string JudgedAtTheSitesOwnPullHeld = "P1A-1/judged-at-the-sites-own-pull-held";

    /// <summary>Of decision 164 (2), which has no case: an enabling at an instance that is not open isolated (K-2).</summary>
    public const string EnablingElsewhereHeld = "P1A-1/enabling-elsewhere-held";

    /// <summary>
    /// Of decision 165 (1), which has no case: what an enabling reports where the restore or the seed load has stopped at pruned
    /// history and is not open isolated (K-2).
    /// </summary>
    public const string EnablingWhereStopped = "P1A-1/enabling-where-stopped";

    /// <summary>Of decision 165 (1), which has no case: the refusal in a report of an instance that has gone back (I-10).</summary>
    public const string RefusalOfOneGoneBackHeld = "P1A-1/refusal-of-one-gone-back-held";

    /// <summary>
    /// The last sentence of C-163 (decision 165 (2)): a registration again at a site without the row of its peer's site. It is not
    /// under the case, whose other tests pass and would be skipped with it.
    /// </summary>
    public const string RegisteredAgainWithoutTheRow = "P1A-1/registered-again-without-the-row";

    /// <summary>As <see cref="RegisteredAgainWithoutTheRow"/>, for what goes of the report.</summary>
    public const string RegisteredAgainWithoutTheRowHeld = "P1A-1/registered-again-without-the-row-held";

    /// <summary>Of decision 165 (3), which has no case: gone back, then pruned history, then the clock and the counter (I-10, T-5).</summary>
    public const string OrderOfAnAdoptionHeld = "P1A-1/order-of-an-adoption-held";

    /// <summary>
    /// Of decision 166, which has no case and is no part of decision 122: a delete record that is no part of its stream, and two
    /// with one HLC, at the retention run (X-3).
    /// </summary>
    public const string ForgedDeleteRecords = "P1A-1/forged-delete-records";

    /// <summary>As <see cref="ForgedDeleteRecords"/>, for what such a record does not keep from being purged.</summary>
    public const string ForgedDeleteRecordsHeld = "P1A-1/forged-delete-records-held";

    /// <summary>
    /// Of I-7, where C-147 does not say it: whose word on what waits lets a seed open, where its first adoption was refused and an
    /// older instance of the exporter answers the second attempt.
    /// </summary>
    public const string SeedAnsweredByAnOlderInstance = "P1A-1/seed-answered-by-an-older-instance-held";

    /// <summary>
    /// The sentences that decision 168 (2) adds to C-163: the word on pruning of an instance that the site learns later to be an older
    /// one of its peer, where that outlasts the report it was given in (K-1, K-4). Apart from the case for the reason that
    /// <see cref="RegisteredAgainWithoutTheRow"/> has.
    /// </summary>
    public const string LearnedLaterToBeOlder = "P1A-1/learned-later-to-be-older";

    /// <summary>As <see cref="LearnedLaterToBeOlder"/>, for what of it the product has.</summary>
    public const string LearnedLaterToBeOlderHeld = "P1A-1/learned-later-to-be-older-held";

    /// <summary>
    /// Of decisions 167 and 168 (2), at a site that has never registered the peer: the last answer is replaced by the next, an older
    /// instance's word on its own stream is kept beside it, and a first registration moves both with the name of who gave them (K-1,
    /// K-4). C-162 and C-163 have the neighbouring histories.
    /// </summary>
    public const string PeerNeverRegistered = "P1A-1/peer-never-registered";

    /// <summary>Of decision 168 (1), which has no case: what a site keeps of an earlier report stops no restore (I-7).</summary>
    public const string KeptWordStopsNoRestoreHeld = "P1A-1/kept-word-stops-no-restore-held";

    /// <summary>Of decision 168 (3), which has no case: an enabling that the pruned-history check refuses (K-2, I-10).</summary>
    public const string EnablingRefusedForPrunedHistoryHeld = "P1A-1/enabling-refused-for-pruned-history-held";

    /// <summary>Of decision 168 (5), which has no case: the backup of a restore that has stopped at pruned history (I-7).</summary>
    public const string BackupOfAStoppedRestoreHeld = "P1A-1/backup-of-a-stopped-restore-held";

    /// <summary>
    /// What cases C-168 and C-170 say of a text that rule R-9 refuses, until the package that builds R-9 has them: see
    /// <see cref="DamagedReplayTests"/> and <see cref="SeedChunkSetTests"/>.
    /// </summary>
    public const string RefusedText = "P1A-1/refused-text";

    /// <summary>Of P1A-9, the package that writes the rows: see <see cref="IngestionStateTests"/>.</summary>
    public const string IngestionState = "P1A-9/ingestion-state";
}

/// <summary>A write transaction given as a function, for what no handler does.</summary>
internal sealed class Work<T>(
    Func<ISiteWriter, SiteCounter, CancellationToken, Task<TransactionEnd<T>>> underExclusion,
    Func<CancellationToken, Task>? prepare = null) : ISiteTransaction<T>
{
    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => prepare?.Invoke(cancellationToken) ?? Task.CompletedTask;

    public Task<TransactionEnd<T>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
        underExclusion(writer, counter ?? throw new InvalidOperationException("The database has no counter: initialise the site first."), cancellationToken);
}

/// <summary>Reads of a database that go round the store: raw columns and the catalogue, on either provider.</summary>
internal static class RawDatabase
{
    public static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static async Task<IReadOnlyList<string>> Query(string connectionString, bool postgreSql, string sql)
    {
        await using DbConnection connection = postgreSql ? new NpgsqlConnection(connectionString) : new SqliteConnection(connectionString);
        await connection.OpenAsync(Cancel);
        return await Query(connection, sql);
    }

    /// <summary>The rows of a query, each as its values joined by a bar; a null is written so.</summary>
    public static async Task<IReadOnlyList<string>> Query(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        var rows = new List<string>();
        while (await reader.ReadAsync(Cancel))
        {
            rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount)
                .Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        }

        return rows;
    }

    /// <summary>Every column and index of a database, in a form two databases of one provider can be compared in, without the migrator's own table.</summary>
    public static async Task<IReadOnlyList<string>> Catalogue(string connectionString, bool postgreSql) => postgreSql
        ?
        [
            .. await Query(connectionString, true, """
                SELECT 'column', table_name, column_name, data_type, udt_name, is_nullable, coalesce(column_default, ''), is_identity
                FROM information_schema.columns WHERE table_schema = current_schema() AND table_name <> '__EFMigrationsHistory' ORDER BY table_name, column_name
                """),
            .. await Query(connectionString, true, """
                SELECT 'index', tablename, indexname, indexdef FROM pg_indexes
                WHERE schemaname = current_schema() AND tablename <> '__EFMigrationsHistory' ORDER BY tablename, indexname
                """),
        ]
        :
        [
            .. await Query(connectionString, false, """
                SELECT 'column', m.name, c.name, c.type, c."notnull", c.dflt_value, c.pk FROM sqlite_master m, pragma_table_info(m.name) c
                WHERE m.type = 'table' AND m.name NOT LIKE 'sqlite_%' AND m.name NOT LIKE '__EFMigrations%' ORDER BY m.name, c.name
                """),
            .. await Query(connectionString, false, """
                SELECT 'index', m.name, i.name, i."unique", i.origin, x.seqno, x.name FROM sqlite_master m, pragma_index_list(m.name) i, pragma_index_info(i.name) x
                WHERE m.type = 'table' AND m.name NOT LIKE 'sqlite_%' AND m.name NOT LIKE '__EFMigrations%' ORDER BY m.name, i.name, x.seqno
                """),
        ];
}
