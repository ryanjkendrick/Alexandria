using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// What a site does with a chunk that another site should not have sent, in the model (decision 125, with 109 and 123; D-7, D-9, G-3, G-8). Here the
// answer of the responding site is altered on its way, in the model's own form of a message, which can give every fault, one that the contract's forgeries cannot name included. These run on the model alone, whichever implementation the run selects.
public sealed class ChunkFormModelTests
{
    private const int UnknownScheme = 4711;

    // ---- A received publication: the form (D-7, G-3) --------------------------------------------------------------------

    // The hash the publication carries is that of the malformed chunk, so the form alone turns it away. The form is asked of scheme 0 (no location), of scheme 1 and of one
    // that no build knows alike. "Rejected and reported (D-7), and none of its rows is stored: no generation and no chunk. The change itself is kept in the log."
    [RuleTheory("G-3", "D-7", "D-5", "T-3")]
    [MemberData(nameof(MalformedInEveryScheme))]
    public async Task A_received_publication_with_a_malformed_chunk_is_rejected_and_reported_and_stores_no_row(string malformation, int scheme)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        var change = Assert.Single(published.Changes);
        answers.Alter = Publications(body =>
        {
            foreach (var chunk in ChunksOf(body))
            {
                chunk["Scheme"] = scheme;
            }

            Malform(ChunksOf(body)[1], malformation);
            body["OutputHash"] = HashOf(ChunksOf(body));
        });

        var report = await w.Pull(w.B, w.A);

        Assert.Equal(1, answers.Altered);
        var delivered = Assert.Single(report.Delivered, c => c.Change == change);
        delivered.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.MalformedChunk), "a publication with a malformed chunk (D-7, G-3)");
        delivered.AssertMovedClock(true); // T-3: it has passed step 2 of D-7.
        await AssertRejectedAndPassed(w, change, published.Value.Generation);
        Assert.Null((await w.Projections(w.B)).Sources[d.Revision.Id].LexicallyActiveGeneration); // G-3: "the source is then not found by search at this site".
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.GenerationOutputDiffers);

        // "until its origin publishes a newer generation", which is judged by itself.
        answers.Alter = null;
        var newer = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"), chunker: 2);
        await w.Pull(w.B, w.A);
        await AssertChunksHeld(w, w.B, newer.Value.Generation, newer.Value.OutputHash);
        Assert.Equal(newer.Value.Generation, (await w.Projections(w.B)).Sources[d.Revision.Id].LexicallyActiveGeneration);
        await AssertReportedOnce(w, change, published.Value.Generation); // the alert of the rejected change stands.
    }

    // The other side of the form: what a later scheme may send is taken. "The scheme's version and the token count are 0 or more", the page "where there is one" 1 or more:
    // each at its lowest value, none, or high.
    [RuleTheory("G-3", "D-7")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(UnknownScheme)]
    public async Task A_received_publication_whose_chunks_have_the_form_is_applied_whatever_its_scheme(int scheme)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        var hash = string.Empty;
        answers.Alter = Publications(body =>
        {
            Locate(ChunksOf(body)[0], scheme, startPage: 1, startOffset: 0, endPage: null, endOffset: 0, tokens: 0);
            Locate(ChunksOf(body)[1], scheme, startPage: null, startOffset: int.MaxValue, endPage: int.MaxValue, endOffset: 7, tokens: int.MaxValue);
            hash = HashOf(ChunksOf(body));
            body["OutputHash"] = hash;
        });

        await w.Pull(w.B, w.A);

        Assert.Equal(1, answers.Altered);
        (await w.Disposition(w.B, Assert.Single(published.Changes))).AssertDisposition(ChangeDisposition.Applied);
        await AssertChunksHeld(w, w.B, published.Value.Generation, ContentHash.Parse(hash));
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        Assert.Equal(2, (await w.FindText(w.B, "Outer")).Found.Count(f => f.Row is { } row && row.Kind == EntityKind.Chunk)); // the headings are stored with the chunks.
    }

    // ---- A received publication: the hash (decisions 109 and 123) --------------------------------------------------------

    // The hash covers the ordinal, the text, the heading trail and the location, so a change of any of them leaves chunks that do not give the hash carried. The token count is
    // not covered: "the hash does not vouch for it: a site stores the count that came with the chunks it stores".
    [RuleTheory("G-3", "D-7")]
    [InlineData("order", true)]
    [InlineData("text", true)]
    [InlineData("heading", true)]
    [InlineData("scheme", true)]
    [InlineData("start page", true)]
    [InlineData("start block", true)]
    [InlineData("start offset", true)]
    [InlineData("end page", true)]
    [InlineData("end block", true)]
    [InlineData("end offset", true)]
    [InlineData("one chunk fewer", true)]
    [InlineData("the hash alone", true)]
    [InlineData("token count", false)]
    public async Task A_received_publication_whose_chunks_do_not_give_its_hash_is_rejected_and_reported(string changed, bool covered)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        var change = Assert.Single(published.Changes);
        answers.Alter = Publications(body =>
        {
            var chunk = ChunksOf(body)[1];
            switch (changed)
            {
                case "order":
                    body["Chunks"] = new JsonArray([.. Enumerable.Reverse(ChunksOf(body)).Select(c => c.DeepClone())]);
                    break;
                case "text":
                    chunk["Text"] = "Second";
                    break;
                case "heading":
                    chunk["Heading"] = new JsonArray("A heading");
                    break;
                case "scheme":
                    chunk["Scheme"] = 1;
                    break;
                case "one chunk fewer":
                    ((JsonArray)body["Chunks"]!).RemoveAt(1);
                    break;
                case "the hash alone":
                    body["OutputHash"] = new string('0', 64);
                    break;
                case "token count":
                    chunk["TokenCount"] = 12;
                    break;
                default:
                    var place = chunk[changed.StartsWith("start", StringComparison.Ordinal) ? "Start" : "End"]!;
                    if (changed.EndsWith("page", StringComparison.Ordinal))
                    {
                        place["Page"] = 1;
                    }
                    else if (changed.EndsWith("block", StringComparison.Ordinal))
                    {
                        place["Block"] = "b1";
                    }
                    else
                    {
                        place["Offset"] = 3;
                    }

                    break;
            }
        });

        await w.Pull(w.B, w.A);

        Assert.Equal(1, answers.Altered);
        if (covered)
        {
            (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.WrongOutputHash), "a publication whose chunks do not give its hash (D-7, G-3)");
            await AssertRejectedAndPassed(w, change, published.Value.Generation, RejectionReason.WrongOutputHash);
        }
        else
        {
            (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.Applied);
            await AssertChunksHeld(w, w.B, published.Value.Generation, published.Value.OutputHash);
        }
    }

    // ---- A received publication: what the build cannot read (D-9) ----------------------------------------------------------

    // "A publication with a null where a value must be is still one the build cannot read, and waits (D-9)." So does one with a member the build does not know, which is how a
    // later scheme says more (G-3). It waits as unknown, holds the watermark while the cursor passes it, and is judged again at each exchange; it is never rejected, also where
    // another chunk of it is malformed, since what is read is judged only once all of it is (D-7, step 3 before the change's own rule).
    [RuleTheory("D-9", "G-3", "D-5")]
    [InlineData("text")]
    [InlineData("heading trail")]
    [InlineData("heading")]
    [InlineData("scheme")]
    [InlineData("start")]
    [InlineData("end")]
    [InlineData("block")]
    [InlineData("offset")]
    [InlineData("token count")]
    [InlineData("chunk")]
    [InlineData("chunks")]
    [InlineData("hash")]
    [InlineData("new member of a chunk")]
    [InlineData("new member of a place")]
    [InlineData("new member of the payload")]
    public async Task A_received_publication_with_a_null_or_a_new_member_waits_as_unknown_and_is_not_rejected(string unreadable)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        var change = Assert.Single(published.Changes);
        var later = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later", "later"))).Value;
        answers.Alter = Publications(body =>
        {
            Malform(ChunksOf(body)[0], "token count of -1");
            if (unreadable == "chunks")
            {
                body["Chunks"] = null;
            }
            else if (unreadable == "hash")
            {
                body["OutputHash"] = null;
            }
            else if (unreadable == "new member of the payload")
            {
                body["New"] = 1;
            }
            else
            {
                MakeUnreadable((JsonArray)body["Chunks"]!, unreadable);
            }
        });

        var report = await w.Pull(w.B, w.A);

        Assert.Equal(1, answers.Altered);
        Assert.Single(report.Delivered, c => c.Change == change).AssertBuffered(BufferReason.UnknownOperation).AssertMovedClock(true);
        for (var exchange = 0; exchange < 2; exchange++)
        {
            var state = await w.Replication(w.B);
            state.AssertBufferHolds(change, BufferReason.UnknownOperation);
            var cursor = state.Cursors[change.Coordinates.Stream];
            Assert.Equal(change.Coordinates.Sequence.Value - 1, cursor.Applied.Value); // D-5: it holds the watermark
            Assert.True(cursor.Received > change.Coordinates.Sequence, "D-9: it does not stall the received cursor.");
            Assert.True((await w.Registers(w.B)).Projects.ContainsKey(later.Id), "what follows in the stream is applied");
            Assert.False((await w.Registers(w.B)).Generations.ContainsKey(published.Value.Generation.Id));
            await AssertChunksNotHeld(w, w.B, published.Value.Generation, "D-9: a change that waits is not applied.");
            (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
            (await w.Report(w.B)).AssertAlertActive(AlertKind.BufferedUnknown);
            await w.Pull(w.B, w.A);
        }
    }

    // ---- The place of the rejection in the order of D-7 -----------------------------------------------------------------------

    // "Only then is the change applied by its own rule. A received publication is rejected by its own rule, after step 4": while the build does not know the operation, or what the
    // change depends on is missing, it waits as any change does; once it is judged, it leaves the buffer rejected, and the watermark passes it.
    [RuleTheory("D-7", "D-9", "D-1", "G-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_malformed_publication_that_waits_is_rejected_only_when_it_leaves_the_buffer(bool asUnknown)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        var change = Assert.Single(published.Changes);
        var later = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later", "later"))).Value;
        if (asUnknown)
        {
            await w.SetBuild(w.B, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.DerivationGeneration, OperationKind.PublishGeneration)]) });
        }

        answers.Alter = Publications(
            body => Malform(ChunksOf(body)[0], "start page of 0"),
            envelope =>
            {
                if (!asUnknown)
                {
                    ((JsonArray)envelope["Deps"]!).Add("Project:" + later.Id.Value.ToString("D"));
                }
            });

        var report = await w.PullThrough(w.B, w.A, change);

        Assert.Single(report.Delivered, c => c.Change == change).AssertBuffered(asUnknown ? BufferReason.UnknownOperation : BufferReason.MissingDependencies);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        Assert.True((await w.Replication(w.B)).Cursors[change.Coordinates.Stream].Applied < change.Coordinates.Sequence);

        await w.SetBuild(w.B, SiteBuild.Current);
        report = await w.Pull(w.B, w.A);

        Assert.Single(report.FromBuffer, c => c.Change == change).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.MalformedChunk));
        await AssertRejectedAndPassed(w, change, published.Value.Generation);
    }

    // Step 1 comes first: a publication whose source is purged at the receiver is a recorded no-op whatever its chunks hold, and is not reported.
    [RuleFact("D-7", "X-2", "G-3")]
    public async Task A_malformed_publication_of_a_purged_source_is_a_no_op_and_not_a_rejection()
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(d.Page), "removed"));
        var change = Assert.Single((await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Changes);
        answers.Alter = Publications(body => Malform(ChunksOf(body)[0], "start page of 0"));

        await w.Pull(w.B, w.A);

        Assert.Equal(1, answers.Altered);
        (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.NoOpPurged);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
    }

    // ---- What a rejection leaves alone (G-3, K-1, I-7) -------------------------------------------------------------------------

    // The receiver has published the generation itself, with another text. The origin's publication would win and replace it (G-3); malformed, it is rejected, stores none of its
    // rows, and so is no second publication that could contest the row: the receiver's row and chunks stand, and no alert says that the output differs.
    [RuleTheory("G-3", "D-7")]
    [InlineData("start page of 0")]
    [InlineData("wrong hash")]
    public async Task A_rejected_publication_leaves_the_generation_the_receiver_holds_as_it_is_and_contests_nothing(string malformation)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        var own = (await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("of the receiver"))).Value;
        var row = (await w.Registers(w.B)).Generations[own.Generation.Id];
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("of the origin"));
        Assert.Equal(own.Generation, published.Value.Generation);
        answers.Alter = Publications(body => Malform(ChunksOf(body)[0], malformation));

        await w.Pull(w.B, w.A);

        var change = Assert.Single(published.Changes);
        (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.Rejected(malformation == "wrong hash" ? RejectionReason.WrongOutputHash : RejectionReason.MalformedChunk));
        await AssertReportedOnce(w, change, own.Generation);
        Assert.Equal(row, (await w.Registers(w.B)).Generations[own.Generation.Id]);
        await AssertChunksHeld(w, w.B, own.Generation, own.OutputHash);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.GenerationOutputDiffers);
    }

    // K-1, D-5: "both the cursor and the watermark pass it", so the origin hears it acknowledged and both sites prune the change once it is aged; the alert is read from what the
    // site recorded at the rejection, and stands after the row is gone (decision 55).
    [RuleFact("K-1", "D-5", "D-7", "G-3")]
    public async Task A_rejected_publication_is_acknowledged_and_pruned_as_any_change_and_its_alert_stands()
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        var change = Assert.Single(published.Changes);
        answers.Alter = Publications(body => Malform(ChunksOf(body)[0], "token count of -1"));
        await w.Pull(w.B, w.A);
        await AssertRejectedAndPassed(w, change, published.Value.Generation);
        await w.Settle();

        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Contains(change, (await w.RunJob(site, SiteJob.ChangeLogPruning)).ChangesPruned);
            Assert.Null(await w.StoredChange(site, change));
        }

        await AssertReportedOnce(w, change, published.Value.Generation);
        Assert.False((await w.Registers(w.B)).Generations.ContainsKey(published.Value.Generation.Id));
        await w.Pull(w.B, w.A);
        await AssertReportedOnce(w, change, published.Value.Generation);
    }

    // "The change itself is kept in the log", and a site serves a stream it holds without a gap (I-7, K-1): the origin, restored from a backup taken before the publication, is served
    // the change by the site that rejected it, as that site holds it, judges it by the same rule, and reaches the mark of its replay, so that it opens. The rejected change is the
    // last of the stream, and then the lowest row the serving site still holds.
    [RuleTheory("I-7", "G-3", "D-7", "K-1")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_restored_origin_is_served_the_change_its_peer_rejected_and_opens(bool lowestRow)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var d = await CreateAssertCommitted(w);
        if (lowestRow)
        {
            await w.Elapse(TimeSpan.FromDays(91));
            await w.Settle();
            await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        }

        var backup = await w.TakeBackup(w.A);
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        var change = Assert.Single(published.Changes);
        answers.Alter = Publications(body => Malform(ChunksOf(body)[0], "token count of -1"));
        await w.Pull(w.B, w.A);
        await AssertRejectedAndPassed(w, change, published.Value.Generation);
        answers.Alter = null;
        if (lowestRow)
        {
            Assert.Equal(change, Assert.Single((await w.Log(w.B)).Changes, c => c.Envelope.Coordinates.Stream == change.Coordinates.Stream).Ref);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(RestoreStep.Open, restored.Step);
        (await w.Disposition(restored.Instance, change)).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.MalformedChunk));
        Assert.Equal(change.Coordinates.Sequence, (await w.Replication(restored.Instance)).Cursors[change.Coordinates.Stream].Received);
        (await w.Report(restored.Instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // ---- A served chunk set (G-8) ------------------------------------------------------------------------------------------------

    // B holds the row A published and no chunks, and its own derivation has given another hash, so it asks A for the set. "A served set that has a null in it, or a chunk without the
    // form of G-3, is not stored and counts as one the peer has not supplied": B stores nothing, the alert names the source, B asks again at its next exchange, and a set as it
    // should be then ends the alert. A page of 0 and a token count give the recorded hash, so nothing but the form tells them.
    [RuleTheory("G-8", "G-3")]
    [InlineData("start page of 0")]
    [InlineData("end page of 0")]
    [InlineData("token count of -1")]
    [InlineData("start offset of -1")]
    [InlineData("end offset of -1")]
    [InlineData("scheme of -1")]
    [InlineData("null: text")]
    [InlineData("null: heading trail")]
    [InlineData("null: heading")]
    [InlineData("null: scheme")]
    [InlineData("null: start")]
    [InlineData("null: end")]
    [InlineData("null: block")]
    [InlineData("null: offset")]
    [InlineData("null: token count")]
    [InlineData("null: chunk")]
    [InlineData("null: chunks")]
    [InlineData("null: set")]
    public async Task A_served_set_with_a_malformed_chunk_or_a_null_counts_as_one_the_peer_has_not_supplied(string fault)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var (d, generation) = await AskingForItsChunks(w);
        answers.Alter = ChunkSets(sets =>
        {
            var set = (JsonObject)sets.Single()!;
            if (fault == "null: set")
            {
                sets[0] = null;
            }
            else if (fault == "null: chunks")
            {
                set["Chunks"] = null;
            }
            else if (fault.StartsWith("null: ", StringComparison.Ordinal))
            {
                MakeUnreadable((JsonArray)set["Chunks"]!, fault["null: ".Length..]);
            }
            else
            {
                Malform(ChunksOf(set)[1], fault);
            }
        });

        for (var exchange = 1; exchange <= 2; exchange++)
        {
            var refused = (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

            Assert.Equal(exchange, answers.Altered); // it asks at every exchange for what it was not supplied.
            Assert.Empty(refused.ChunkSetsObtained);
            await AssertChunksNotHeld(w, w.B, generation.Generation, "G-8: a set that is not as it should be is not stored.");
            var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.NoChunksWithRecordedHash));
            Assert.Equal(new ValueSet<EntityRef>([d.Revision]), alert.Subjects);
            (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected); // a set is no change.
        }

        answers.Alter = null;
        var supplied = await w.Pull(w.B, w.A);

        Assert.Equal([generation.Generation], supplied.ChunkSetsObtained);
        await AssertChunksHeld(w, w.B, generation.Generation, generation.OutputHash);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }

    // The other side: a set that has the form and gives the recorded hash is stored, whatever token count came with it ("a site stores the count that came with the chunks it
    // stores, whether from a publication or from a peer that served them"), and one that has the form and gives another hash is not.
    [RuleTheory("G-8", "G-3")]
    [InlineData("TokenCount", true)]
    [InlineData("Scheme", false)]
    public async Task A_served_set_with_the_form_is_stored_exactly_when_it_gives_the_recorded_hash(string member, bool stored)
    {
        var (w, answers) = await ModelWorld();
        await using var _ = w;
        var (_, generation) = await AskingForItsChunks(w);
        answers.Alter = ChunkSets(sets => ChunksOf((JsonObject)sets.Single()!)[1][member] = 12);

        var report = await w.Pull(w.B, w.A);

        Assert.Equal(1, answers.Altered);
        Assert.Equal(stored ? [generation.Generation] : [], report.ChunkSetsObtained);
        if (!stored)
        {
            (await w.Report(w.B)).AssertAlertActive(AlertKind.NoChunksWithRecordedHash);
        }
    }

    // ---- Setup ------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A generation of A's of which B holds the row and no chunks, and has derived another text: superseded, collected at both, made current again by an expunge (G-6, G-8), and
    /// derived again at each. A holds the recorded chunks; B asks for them at its next pull.
    /// </summary>
    private static async Task<(DerivedWorld World, GenerationPublished Generation)> AskingForItsChunks(SpecWorld w)
    {
        var d = await CreateAssertCommitted(w);
        var first = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        var next = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "Newer text"))).Value;
        await PublishAssertCommitted(w, w.A, next, d.Page, d.Configuration, Chunks("newer"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChunkCollection);
            await AssertChunksNotHeld(w, site, first.Generation, "setup: it is collected.");
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(next), "removed"));
        await w.Settle();
        AssertSetup((await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value.ChunksStored, "A to hold the recorded chunks");
        AssertSetup(!(await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("other"))).Value.ChunksStored, "B to have derived another text");
        return (d, first);
    }

    /// <summary>The change is rejected and reported at B, kept whole in its log, waits for nothing, and has left no row; the cursor and the watermark have passed it.</summary>
    private static async Task AssertRejectedAndPassed(SpecWorld w, ChangeRef change, EntityRef generation, RejectionReason reason = RejectionReason.MalformedChunk)
    {
        var stored = await w.StoredChange(w.B, change);
        Assert.NotNull(stored);
        Assert.Equal(StoredForm.Whole, stored.Form);
        stored.Disposition.AssertDisposition(ChangeDisposition.Rejected(reason));
        await AssertReportedOnce(w, change, generation);

        Assert.False((await w.Registers(w.B)).Generations.ContainsKey(generation.Id), "G-3: a rejected publication stores no generation.");
        await AssertChunksNotHeld(w, w.B, generation, "G-3: a rejected publication stores no chunk.");
        var state = await w.Replication(w.B);
        state.AssertBufferEmpty();
        var cursor = state.Cursors[change.Coordinates.Stream];
        Assert.True(cursor.Received >= change.Coordinates.Sequence, "D-5: the cursor passes it.");
        Assert.Equal(cursor.Received, cursor.Applied); // D-5: and so does the watermark.
    }

    private static async Task AssertReportedOnce(SpecWorld w, ChangeRef change, EntityRef generation)
    {
        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected));
        Assert.Equal(change.Coordinates.Origin, alert.Origin);
        Assert.Equal(new ValueSet<EntityRef>([generation]), alert.Subjects);
        Assert.Equal(new ValueSet<ChangeRef>([change]), alert.Changes);
    }

    // ---- Alterations, in the model's own form of a message -----------------------------------------------------------------------------

    private static readonly string[] s_malformations =
        ["start page of 0", "end page of 0", "start page of -1", "start offset of -1", "end offset of -1", "token count of -1"];

    public static TheoryData<string, int> MalformedInEveryScheme()
    {
        var data = new TheoryData<string, int>();
        foreach (var malformation in s_malformations)
        {
            foreach (var scheme in new[] { 0, 1, UnknownScheme })
            {
                data.Add(malformation, scheme);
            }
        }

        data.Add("scheme of -1", 0);
        return data;
    }

    private static void Malform(JsonObject chunk, string malformation)
    {
        switch (malformation)
        {
            case "start page of 0":
                chunk["Start"]!["Page"] = 0;
                break;
            case "end page of 0":
                chunk["End"]!["Page"] = 0;
                break;
            case "start page of -1":
                chunk["Start"]!["Page"] = -1;
                break;
            case "start offset of -1":
                chunk["Start"]!["Offset"] = -1;
                break;
            case "end offset of -1":
                chunk["End"]!["Offset"] = -1;
                break;
            case "token count of -1":
                chunk["TokenCount"] = -1;
                break;
            case "scheme of -1":
                chunk["Scheme"] = -1;
                break;
            case "wrong hash":
                chunk["Text"] = "a text the hash is not of";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(malformation), malformation, null);
        }
    }

    /// <summary>Puts a null, or a member no build knows, into the second chunk of a list.</summary>
    private static void MakeUnreadable(JsonArray chunks, string what)
    {
        var chunk = (JsonObject)chunks[1]!;
        switch (what)
        {
            case "chunk":
                chunks[1] = null;
                break;
            case "text":
                chunk["Text"] = null;
                break;
            case "heading trail":
                chunk["Heading"] = null;
                break;
            case "heading":
                chunk["Heading"] = new JsonArray("A heading", null);
                break;
            case "scheme":
                chunk["Scheme"] = null;
                break;
            case "start":
                chunk["Start"] = null;
                break;
            case "end":
                chunk["End"] = null;
                break;
            case "block":
                chunk["End"]!["Block"] = null;
                break;
            case "offset":
                chunk["Start"]!["Offset"] = null;
                break;
            case "token count":
                chunk["TokenCount"] = null;
                break;
            case "new member of a chunk":
                chunk["New"] = 1;
                break;
            case "new member of a place":
                chunk["End"]!["New"] = 1;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(what), what, null);
        }
    }

    private static void Locate(JsonObject chunk, int scheme, int? startPage, int startOffset, int? endPage, int endOffset, int tokens)
    {
        chunk["Heading"] = new JsonArray("Outer", "Inner");
        chunk["Scheme"] = scheme;
        chunk["Start"] = new JsonObject { ["Page"] = startPage, ["Block"] = "b1", ["Offset"] = startOffset };
        chunk["End"] = new JsonObject { ["Page"] = endPage, ["Block"] = "b2", ["Offset"] = endOffset };
        chunk["TokenCount"] = tokens;
    }

    private static List<JsonObject> ChunksOf(JsonObject holder) => [.. ((JsonArray)holder["Chunks"]!).Select(c => (JsonObject)c!)];

    /// <summary>
    /// The output hash of data-model.md at DerivationGeneration, written here a second time, so that a chunk with headings and a location is compared with bytes that are not the
    /// model's: per chunk "the ordinal; the text; the number of headings, then each heading; the location scheme version; and the page (0 where there is none), the block id and
    /// the offset, of the start and then of the end".
    /// </summary>
    private static string HashOf(IReadOnlyList<JsonObject> chunks)
    {
        var bytes = new List<byte>();
        for (var ordinal = 0; ordinal < chunks.Count; ordinal++)
        {
            var chunk = chunks[ordinal];
            var heading = (JsonArray)chunk["Heading"]!;
            bytes.AddRange(Number(ordinal));
            bytes.AddRange(Words(chunk["Text"]));
            bytes.AddRange(Number(heading.Count));
            bytes.AddRange(heading.SelectMany(Words));
            bytes.AddRange(Number((int)chunk["Scheme"]!));
            foreach (var place in new[] { chunk["Start"]!, chunk["End"]! })
            {
                bytes.AddRange(Number((int?)place["Page"] ?? 0));
                bytes.AddRange(Words(place["Block"]));
                bytes.AddRange(Number((int)place["Offset"]!));
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData([.. bytes]));

        static byte[] Number(int number)
        {
            var four = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(four, number);
            return four;
        }

        static byte[] Words(JsonNode? text) => [.. Number(Encoding.UTF8.GetByteCount((string)text!)), .. Encoding.UTF8.GetBytes((string)text!)];
    }

    /// <summary>Alters every publication of a generation that a batch serves: its payload, and its envelope where <paramref name="envelope"/> is given.</summary>
    private static Func<JsonObject, bool> Publications(Action<JsonObject> payload, Action<JsonObject>? envelope = null) => answer =>
    {
        var publications = ((answer["Changes"] as JsonArray) ?? []).Select(c => (JsonObject)c!).Where(c => (string)c["Op"]! == OperationKind.PublishGeneration.Name).ToList();
        foreach (var change in publications)
        {
            var body = (JsonObject)JsonNode.Parse((string)change["Body"]!)!;
            payload(body);
            change["Body"] = body.ToJsonString();
            envelope?.Invoke(change);
        }

        return publications.Count != 0;
    };

    /// <summary>Alters the chunk sets a responder serves, where it serves any.</summary>
    private static Func<JsonObject, bool> ChunkSets(Action<JsonArray> alter) => answer =>
    {
        if (answer["Sets"] is not JsonArray { Count: > 0 } sets)
        {
            return false;
        }

        alter(sets);
        return true;
    };

    private static async Task<(SpecWorld World, AlteredAnswers Answers)> ModelWorld()
    {
        var answers = new AlteredAnswers();
        var simulation = await new SimulationEngine(new AlteringProduct(answers), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken);
        return (SpecWorld.ForSupportTests(simulation), answers);
    }

    /// <summary>What is done to the answers of every site of a world, and how many answers it has altered.</summary>
    internal sealed class AlteredAnswers
    {
        /// <summary>Alters an answer in place and says whether it did; null lets every answer through as it is.</summary>
        public Func<JsonObject, bool>? Alter { get; set; }

        public int Altered { get; private set; }

        public ExchangeMessage Pass(ExchangeMessage answer)
        {
            if (Alter is not { } alter)
            {
                return answer;
            }

            var json = (JsonObject)JsonNode.Parse(answer.Content.Span)!;
            if (!alter(json))
            {
                return answer;
            }

            Altered++;
            return new ExchangeMessage(Encoding.UTF8.GetBytes(json.ToJsonString()));
        }
    }

    /// <summary>The model, with the answers of its sites altered on their way.</summary>
    internal sealed class AlteringProduct(AlteredAnswers answers) : ISiteProduct
    {
        private readonly ReferenceProduct _model = new();

        public ISiteHost CreateHost(SiteHostContext context)
        {
            var host = DispatchProxy.Create<ISiteHost, AlteringHost>();
            ((AlteringHost)(object)host).Of(_model.CreateHost(context), answers.Pass);
            return host;
        }

        public Task<ReplicatedModelDescription> Model() => _model.Model();

        public Task<SeedContents> DescribeSeed(SeedFile seed) => _model.DescribeSeed(seed);

        public Task<TextOccurrences> FindText(SiteDatabase database, string marker) => _model.FindText(database, marker);

        public Task<TextOccurrences> FindText(SeedFile seed, string marker) => _model.FindText(seed, marker);
    }
}

/// <summary>A host that passes every call on, and alters what the host answers to another instance.</summary>
public class AlteringHost : DispatchProxy
{
    private ISiteHost? _host;
    private Func<ExchangeMessage, ExchangeMessage>? _pass;

    internal void Of(ISiteHost host, Func<ExchangeMessage, ExchangeMessage> pass) => (_host, _pass) = (host, pass);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        var result = targetMethod.Invoke(_host, BindingFlags.DoNotWrapExceptions, null, args, null);
        return targetMethod.Name == nameof(ISiteHost.Respond) ? Altered((Task<ExchangeMessage>)result!) : result;
    }

    private async Task<ExchangeMessage> Altered(Task<ExchangeMessage> answer) => _pass!(await answer);
}
