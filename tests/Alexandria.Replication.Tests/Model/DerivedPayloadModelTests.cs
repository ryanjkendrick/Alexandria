using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// What a publication and an embedding set give of themselves (decisions 129, 131, 135 and 136), what a build cannot read (D-9), and the forgeries that say other things. The
// specification tests of cases C-167 to C-175 ask most of it of any implementation; these ask the model what those leave out: the order in which its reasons are asked, what a
// local write is refused for, and what a forgery touches. They run on the model alone, whichever implementation the run selects.
public sealed class DerivedPayloadModelTests
{
    // ---- What a forgery touches (the contract on Forgery and ForgeInLog) -------------------------------------------------------------------------

    public static TheoryData<string> Undefined => ["Publication", "Publication of a set", "NullValue", "NullValue of another name", "OtherSourceRoot", "OtherIdentifier", "OtherGeneration", "OtherGeneration of a publication"];

    // A forgery that the model cannot make is a fault of the test. Delivered as the original it would be judged, and pass for a change that says what the forgery says.
    [RuleTheory("D-7", "D-9")]
    [MemberData(nameof(Undefined))]
    public async Task A_forgery_that_is_not_defined_for_the_change_is_thrown_and_nothing_is_delivered(string what)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var label = await Forging.LabelAssertCommitted(w, w.A, "tag");
        var other = new EntityRef(EntityKind.Page, new EntityId(Guid.NewGuid()));
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var chunks = Forging.ChunksOf("text");
        var publication = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, chunks);
        var set = (await EmbedAssertCommitted(w, w.A, revision, page, publication.Value.Generation, d.Space)).Changes[0];
        var before = (await w.Log(w.B)).Changes.Count;

        var (change, forgery) = what switch
        {
            "Publication" => (label, (Forgery)new Forgery.Publication(chunks, publication.Value.OutputHash)),
            "Publication of a set" => (set, new Forgery.Publication(chunks, publication.Value.OutputHash)),
            "NullValue" => (label, new Forgery.NullValue("Source")),
            "NullValue of another name" => (set, new Forgery.NullValue("Chunks")),
            "OtherSourceRoot" => (label, new Forgery.OtherSourceRoot(other)),
            "OtherIdentifier" => (label, new Forgery.OtherIdentifier(other.Id)),
            "OtherGeneration" => (label, new Forgery.OtherGeneration(publication.Value.Generation, other.Id)),
            _ => (publication.Changes[0], new Forgery.OtherGeneration(publication.Value.Generation, other.Id)),
        };
        await Assert.ThrowsAnyAsync<ArgumentException>(() => w.DeliverForged(w.B, change, forgery));

        Assert.Equal(before, (await w.Log(w.B)).Changes.Count);
    }

    // The row of the log alone says something else: the instance's rows, its clock and its counters stay, its peer receives what the row says, and a purge of an entity the
    // forged scope names makes the row a stub (X-5).
    [RuleFact("D-7", "X-5")]
    public async Task What_is_forged_in_the_log_is_shown_and_served_and_purged_and_nothing_else_at_the_instance_changes()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"));
        var change = Assert.Single(published.Changes);
        var (registers, derived, state) = (await w.Registers(w.A), await w.Derived(w.A), await w.Replication(w.A));
        var stored = (await w.StoredChange(w.A, change))!;

        await w.Act(new ForgeInLog(w.A, change, change, new Forgery.UnknownMember("Later")));

        var forged = (await w.StoredChange(w.A, change))!;
        Assert.Equal((stored.Ref, stored.Form, stored.StoredAt, stored.Envelope.CreatedAt), (forged.Ref, forged.Form, forged.StoredAt, forged.Envelope.CreatedAt));
        Assert.Contains("Later", forged.Envelope.Payload, StringComparison.Ordinal);
        Assert.Equal(registers, await w.Registers(w.A));
        Assert.Equal(derived.Generations, (await w.Derived(w.A)).Generations);
        Assert.Equal(state, await w.Replication(w.A));

        await w.Pull(w.B, w.A);
        (await w.Replication(w.B)).AssertBufferHolds(change, BufferReason.UnknownOperation);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"));
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.A, change))!.Form);
        Assert.Null((await w.StoredChange(w.A, change))!.Envelope.Payload);
    }

    [RuleTheory("D-7", "D-9")]
    [InlineData("a purge")]
    [InlineData("a stub")]
    [InlineData("a change in the buffer")]
    [InlineData("coordinates")]
    [InlineData("a counter")]
    public async Task What_is_no_whole_change_of_the_log_and_what_is_about_coordinates_alone_is_not_forged_in_a_log(string what)
    {
        await using var w = await ModelWorld();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var creation = (await w.Log(w.A)).Changes.Single(c => c.Envelope.Entity == revision).Ref;
        await w.Settle();
        var label = await Forging.LabelAssertCommitted(w, w.A, "tag");
        var purge = label;
        if (what is "a purge" or "a stub")
        {
            purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0];
        }

        var waiting = label;
        if (what == "a change in the buffer")
        {
            waiting = Assert.Single((await w.DeliverForged(w.A, label, new Forgery.UnknownMember("Later"))).Delivered).Change;
        }

        var (change, forgery) = what switch
        {
            "a purge" => (purge, (Forgery)new Forgery.UnknownMember("Later")),
            "a stub" => (creation, new Forgery.OtherCoordinates()),
            "a change in the buffer" => (waiting, new Forgery.OtherCoordinates()),
            "coordinates" => (label, new Forgery.ReusedCoordinates()),
            _ => (label, new Forgery.MaximalCounter()),
        };
        await Assert.ThrowsAnyAsync<ArgumentException>(() => w.Act(new ForgeInLog(w.A, change, label, forgery)));
    }

    // ---- D-9: what a build cannot read, whatever the change ----------------------------------------------------------------------------------------

    // D-9 (decision 136): "a change of a known type whose payload the receiver's build cannot read, or whose payload carries a member that build does not know". Not of a publication and a set
    // alone: of every type.
    [RuleTheory("D-9")]
    [InlineData("label")]
    [InlineData("page")]
    [InlineData("revision")]
    [InlineData("setting")]
    [InlineData("credential")]
    [InlineData("purge")]
    public async Task A_change_of_any_known_type_with_a_member_this_build_does_not_know_waits_as_unknown(string kind)
    {
        await using var w = await ModelWorld();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("One")))).Value;
        await w.Settle();
        var change = kind switch
        {
            "label" => await Forging.LabelAssertCommitted(w, w.A, "tag"),
            "page" => (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "Other" })).Changes[0],
            "revision" => (await w.Log(w.A)).Changes.First(c => c.Envelope.EntityType == EntityKind.PageRevision).Ref,
            "setting" => (await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, "a.setting", "value"))).Changes[0],
            "credential" => (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { SignInName = "reader" })).Changes[0],
            _ => (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0],
        };
        var before = await w.Registers(w.B);

        var delivered = Assert.Single((await w.DeliverForged(w.B, change, new Forgery.UnknownMember("Later"))).Delivered);

        Assert.Null(delivered.Disposition);
        (await w.Replication(w.B)).AssertBufferHolds(delivered.Change, BufferReason.UnknownOperation);
        Assert.Equal(before, await w.Registers(w.B));
    }

    // ---- D-7, D-4: the order of the reasons --------------------------------------------------------------------------------------------------------

    // D-7 (decisions 135 and 136): a contradiction is judged "after step 3 and before step 4", so where the source has not arrived too; another page than the source has only "after step 4".
    [RuleTheory("D-7", "D-4")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_contradiction_is_rejected_before_the_source_arrives_and_another_page_only_once_it_has(bool ofASet, bool contradicts)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, elsewhere, _) = await w.CreateProjectWithPageAssertCommitted(w.A, "elsewhere");
        await w.Settle();
        await w.Cut(w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"));
        var set = await EmbedAssertCommitted(w, w.A, revision, page, published.Value.Generation, d.Space);

        var delivered = Assert.Single((await w.DeliverForged(
            w.B,
            ofASet ? set.Changes[0] : published.Changes[0],
            contradicts ? new Forgery.OtherScope(new PurgeScope([revision])) : new Forgery.OtherSourceRoot(elsewhere))).Delivered);

        if (contradicts)
        {
            delivered.Disposition.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "D-7: it waits for nothing");
            return;
        }

        (await w.Replication(w.B)).AssertBufferHolds(delivered.Change, BufferReason.MissingDependencies);
        await w.Heal(w.A, w.B);
        await w.Settle();
        (await w.Disposition(w.B, delivered.Change)).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "decision 136, once the source is here");
    }

    // D-7 (decision 135): unknown (step 3) comes before the contradiction, and the skew check (step 2) before both.
    [RuleFact("D-7", "D-9", "T-4")]
    public async Task A_contradicting_change_that_is_beyond_the_skew_bound_is_deferred_and_rejected_once_it_has_passed()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"));
        await w.Cut(w.A, w.B);

        var forged = Assert.Single((await w.DeliverForged(w.B, published.Changes[0], new Forgery.OtherScope(new PurgeScope([revision])))).Delivered).Change;

        (await w.Replication(w.B)).AssertBufferHolds(forged, BufferReason.ClockSkew);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Heal(w.A, w.B);
        await w.Handshake(w.B, w.A);
        (await w.Disposition(w.B, forged)).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "after step 2");
    }

    // D-4 (decision 136): "One that gives another page or document than its source has is rejected after step 2 and before step 3": B does not serve the space, which discards the sound set at
    // step 3.
    [RuleFact("D-4")]
    public async Task A_set_of_another_page_is_rejected_where_the_sound_one_would_be_discarded_for_its_space()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A);
        var (_, elsewhere, _) = await w.CreateProjectWithPageAssertCommitted(w.A, "elsewhere");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"));
        var set = (await EmbedAssertCommitted(w, w.A, revision, page, published.Value.Generation, d.Space)).Changes[0];
        await w.Settle();
        (await w.Disposition(w.B, set)).AssertDisposition(ChangeDisposition.Discarded(3), "the sound set");

        var forged = Assert.Single((await w.DeliverForged(w.B, set, new Forgery.OtherSourceRoot(elsewhere))).Delivered);

        forged.Disposition.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "before step 3");
    }

    // The data model (decision 136): the set gives the versions and the configuration of its generation, "so that step 5 of D-4 can rank the set before the generation's row is
    // here". B holds the higher generation, embedded, and receives the set of the lower one without its row.
    [RuleTheory("D-4", "P-8")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_set_whose_generation_is_not_here_is_ranked_by_what_it_gives(bool lower)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        await w.Settle();
        var first = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"), extractor: lower ? 1 : 3);
        var set = (await EmbedAssertCommitted(w, w.A, revision, page, first.Value.Generation, d.Space)).Changes[0];
        await w.Cut(w.A, w.B);
        var here = await Forging.PublishAssertCommitted(w, w.B, revision, page, d.Configuration, Forging.ChunksOf("text"), extractor: 2);
        await EmbedAssertCommitted(w, w.B, revision, page, here.Value.Generation, d.Space);

        var delivered = Assert.Single((await w.DeliverForged(w.B, set, new Forgery.OtherCoordinates())).Delivered);

        if (lower)
        {
            delivered.Disposition.AssertDisposition(ChangeDisposition.Discarded(5), "a higher-ranked generation is embedded here");
        }
        else
        {
            (await w.Replication(w.B)).AssertBufferHolds(delivered.Change, BufferReason.AwaitingGeneration);
        }
    }

    // D-4: "every set buffered for a source is judged again whenever a generation of that source is published, embedded or collected at the site". B holds the sets of a lower and a
    // higher generation, and the row of neither. It publishes the higher one: that applies its set, which embeds the generation, and the set of the lower one then ends at step 5,
    // whichever of the two comes first in the order of the buffer.
    [RuleTheory("D-4", "P-8", "D-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_waiting_set_ends_at_step_5_in_the_transaction_that_applies_the_set_of_a_higher_generation(bool lowerFirst)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        await w.Settle();
        await w.Cut(w.A, w.B);
        var sets = new Dictionary<int, ChangeRef>();
        foreach (var extractor in new[] { 1, 2 })
        {
            var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"), extractor: extractor);
            sets[extractor] = (await EmbedAssertCommitted(w, w.A, revision, page, published.Value.Generation, d.Space)).Changes[0];
        }

        foreach (var extractor in lowerFirst ? new[] { 1, 2 } : [2, 1])
        {
            sets[extractor] = Assert.Single((await w.DeliverForged(w.B, sets[extractor], new Forgery.OtherCoordinates())).Delivered).Change;
            (await w.Replication(w.B)).AssertBufferHolds(sets[extractor], BufferReason.AwaitingGeneration);
        }

        AssertSetup(sets[1].Coordinates.Stream == sets[2].Coordinates.Stream && sets[1].Coordinates.Sequence < sets[2].Coordinates.Sequence == lowerFirst, "the sets to wait in the order asked for");

        await Forging.PublishAssertCommitted(w, w.B, revision, page, d.Configuration, Forging.ChunksOf("text"), extractor: 2);

        (await w.Disposition(w.B, sets[2])).AssertDisposition(ChangeDisposition.Applied, "its generation is here");
        (await w.Disposition(w.B, sets[1])).AssertDisposition(ChangeDisposition.Discarded(5), "a higher-ranked generation is embedded here");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    // P-8, D-4 (decision 136): the active configuration ranks before every version. B holds the generation under it, embedded, and the set gives another configuration and a later extractor.
    [RuleFact("D-4", "P-8")]
    public async Task A_set_of_a_configuration_that_is_not_active_ranks_below_whatever_its_versions()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var inactive = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings with { TokenCap = 500 }))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, inactive, Forging.ChunksOf("text"), extractor: 3);
        var set = (await EmbedAssertCommitted(w, w.A, revision, page, published.Value.Generation, d.Space)).Changes[0];
        var here = await Forging.PublishAssertCommitted(w, w.B, revision, page, d.Configuration, Forging.ChunksOf("text"));
        await EmbedAssertCommitted(w, w.B, revision, page, here.Value.Generation, d.Space);

        var delivered = Assert.Single((await w.DeliverForged(w.B, set, new Forgery.OtherCoordinates())).Delivered);

        delivered.Disposition.AssertDisposition(ChangeDisposition.Discarded(5), "the active configuration's generation is embedded here");
    }

    // G-1, N-2 (decision 131): the identifiers in a set are two, and either may be the one that is wrong. The set keeps its own, which is that of the generation the values beside it give, and
    // names another generation.
    [RuleFact("D-7", "G-1")]
    public async Task A_set_that_names_another_generation_under_its_right_identifier_contradicts_itself()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var other = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"));
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"), extractor: 2);
        var set = (await EmbedAssertCommitted(w, w.A, revision, page, published.Value.Generation, d.Space)).Changes[0];
        var identifier = (await w.StoredChange(w.A, set))!.Envelope.EntityId;
        await w.Settle();

        var forged = Assert.Single((await w.DeliverForged(w.B, set, new Forgery.OtherGeneration(other.Value.Generation, identifier))).Delivered);

        forged.Disposition.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "the generation is not the one its source, versions and configuration give");
    }

    // ---- What a site writes of its own (G-3, D-7) --------------------------------------------------------------------------------------------------

    // G-3: "is refused as invalid and stores nothing", for the form and for R-9, in a text, a heading and a block.
    [RuleTheory("G-3", "R-9")]
    [InlineData("page")]
    [InlineData("tokens")]
    [InlineData("text")]
    [InlineData("half a pair")]
    [InlineData("heading")]
    [InlineData("block")]
    public async Task A_local_publication_with_a_malformed_chunk_or_a_text_that_is_refused_is_invalid_and_stores_nothing(string fault)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var sound = Forging.ChunksOf("text \U0001F600");
        var first = sound[0];
        var faulty = fault switch
        {
            "page" => first with { Location = first.Location with { End = first.Location.End with { Page = 0 } } },
            "tokens" => first with { TokenCount = -1 },
            "text" => first with { Text = "a\0b" },
            "half a pair" => first with { Text = "a\uD83D" },
            "heading" => first with { Heading = new ValueList<string>(["\uDE00 a"]) },
            _ => first with { Location = first.Location with { End = first.Location.End with { Block = "\0" } } },
        };
        var (log, rows, held) = ((await w.Log(w.A)).Changes.Count, await w.Registers(w.A), (await w.Derived(w.A)).Generations);

        (await w.Act(new PublishChunks(w.A, w.Jobs, revision, page, 1, 1, d.Configuration, new ValueList<ChunkContent>([faulty, sound[1]])))).AssertRefused(RefusalKind.Invalid);

        Assert.Equal((log, rows), ((await w.Log(w.A)).Changes.Count, await w.Registers(w.A)));
        Assert.Equal(held, (await w.Derived(w.A)).Generations);
        await w.ActAssertCommitted(new PublishChunks(w.A, w.Jobs, revision, page, 1, 1, d.Configuration, sound)); // both halves of a pair, side by side, are a character.
    }

    // A set that names another page than its source has, or a generation of another source, is one every other site would reject (decision 136): it is not written.
    [RuleTheory("D-7", "D-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_local_set_that_every_other_site_would_reject_is_refused_as_invalid(bool anotherPage)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var (_, elsewhere, revisionElsewhere) = await w.CreateProjectWithPageAssertCommitted(w.A, "elsewhere");
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"));

        await Forging.PublishAssertCommitted(w, w.A, revisionElsewhere, elsewhere, d.Configuration, Forging.ChunksOf("elsewhere")); // it could be embedded itself.

        (await w.Act(anotherPage
            ? new PublishEmbeddings(w.A, w.Jobs, revision, elsewhere, published.Value.Generation, d.Space)
            : new PublishEmbeddings(w.A, w.Jobs, revisionElsewhere, elsewhere, published.Value.Generation, d.Space))).AssertRefused(RefusalKind.Invalid);

        await EmbedAssertCommitted(w, w.A, revision, page, published.Value.Generation, d.Space);
        await w.Settle();
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
    }

    // ---- R-2, P-10 (decision 130): what a directory's entry says of a row the site holds ------------------------------------------------------------

    // "Where it differs from the stored value", in one update of what differs; an entry that was not asked whether the principal is disabled says nothing of it.
    [RuleTheory("R-2", "N-2")]
    [InlineData("One", null, false, false)]
    [InlineData("One", true, false, false)]
    [InlineData("Two", null, true, false)]
    [InlineData("Two", true, true, false)]
    [InlineData("One", false, false, true)]
    [InlineData("Two", false, true, true)]
    public async Task An_entry_of_a_principal_the_site_holds_writes_the_registers_that_differ_and_no_other(string name, bool? disabled, bool writesName, bool writesDisabled)
    {
        await using var w = await ModelWorld();
        var created = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.DirectoryUser("directory", "example.test", "1", "One") { IsDisabled = true }))).Value;
        var before = (await w.Registers(w.A)).Principals[created.Id];
        await w.Elapse(TimeSpan.FromSeconds(1));
        var entry = new PrincipalSpec.DirectoryUser("directory", "example.test", "1", name);

        var again = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, disabled is { } value ? entry with { IsDisabled = value } : entry));

        var row = (await w.Registers(w.A)).Principals[created.Id];
        Assert.Equal((created, writesName || writesDisabled ? 1 : 0), (again.Value, again.Changes.Count));
        Assert.Equal(writesName ? new Register<string>(name, again.Changes[0].Hlc) : before.DisplayName, row.DisplayName);
        Assert.Equal(writesDisabled ? new Register<bool>(false, again.Changes[0].Hlc) : before.IsDisabled, row.IsDisabled);
    }

    // ---- T-6 (decision 139): the answer of the override -----------------------------------------------------------------------------------------------------------

    [RuleFact("T-6")]
    public async Task A_refused_override_and_every_other_write_say_nothing_of_what_is_still_deferred()
    {
        await using var w = await ModelWorld();
        await w.Settle();

        var refused = await w.Act(new AcceptSkew(w.B, w.Admin, w.A));

        refused.AssertRefused(RefusalKind.Invalid);
        Assert.Null(refused.StillDeferred);
        Assert.Null((await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "tag"))).StillDeferred);
    }

    // ---- G-8 (decision 129): what a seed or a peer gives with a text that is refused ----------------------------------------------------------------

    [RuleTheory("G-8", "R-9")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_chunk_set_with_a_text_that_is_refused_is_not_stored_whoever_gives_it(bool served)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var chunks = Forging.ChunksOf("text");
        var generation = (await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, chunks)).Value.Generation;
        var faulty = chunks.With(ChunkFault.RefusedText);
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), generation, faulty) { RecordedHash = GenerationOutput.OfChunks(faulty) });

        var load = await w.SeedFrom(seed, w.B);

        Assert.Equal(new ValueSet<EntityRef>([generation]), load.ChunkSetsAtFault);
        await AssertChunksNotHeld(w, load.Instance, generation, "the seed's set is refused");
        if (served)
        {
            await w.Act(new ForgeServedChunks(w.A, generation, faulty));
            await Forging.PublishAssertCommitted(w, load.Instance, revision, page, d.Configuration, Forging.ChunksOf("another derivation"));
            Assert.Empty((await w.Pull(load.Instance, w.A)).ChunkSetsObtained);
            await AssertChunksNotHeld(w, load.Instance, generation, "the served set is refused");
        }
    }

    // ---- The model's own list of members -----------------------------------------------------------------------------------------------------------

    // The names a payload has here stand for the data model's: "Root" for the page or document of the source.
    [RuleFact("D-9")]
    public async Task What_a_publication_and_a_set_hold_is_what_the_data_model_lists()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"));
        var set = await EmbedAssertCommitted(w, w.A, revision, page, published.Value.Generation, d.Space);

        Assert.Equal(["Source", "Root", "Extractor", "Chunker", "Configuration", "OutputHash", "Chunks"], await Members(published.Changes[0]));
        Assert.Equal(["Source", "Root", "Extractor", "Chunker", "Configuration", "Generation", "Space", "OutputHash", "Vectors"], await Members(set.Changes[0]));

        async Task<IEnumerable<string>> Members(ChangeRef change) => ((JsonObject)JsonNode.Parse((await w.StoredChange(w.A, change))!.Envelope.Payload!)!).Select(m => m.Key);
    }

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
