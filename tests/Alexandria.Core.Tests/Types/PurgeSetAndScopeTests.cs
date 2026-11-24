using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Types;

// X-1, the merge of the purge set, and X-9, the purge scope each row of the table gives a change.
public class PurgeSetAndScopeTests
{
    private static readonly EntityRef Page = Ref(EntityKind.Page, 1);
    private static readonly EntityRef Revision = Ref(EntityKind.PageRevision, 2);
    private static readonly EntityRef Document = Ref(EntityKind.Document, 4);
    private static readonly EntityRef Version = Ref(EntityKind.DocumentVersion, 5);
    private static readonly EntityRef Attachment = Ref(EntityKind.Attachment, 6);
    private static readonly EntityRef Project = Ref(EntityKind.Project, 7);
    private static readonly EntityRef Conversation = Ref(EntityKind.Conversation, 8);
    private static readonly EntityRef Message = Ref(EntityKind.Message, 9);
    private static readonly EntityId Admin = Id(20);
    private static readonly EntityId OtherAdmin = Id(21);

    // Four purges of one page: two retention purges and two expunges, by different actors, from
    // both sites. In every order of arrival the merged row is the same: the lowest purge's reason,
    // actor and coordinates, and the lowest expunge's details.
    [Fact]
    public void The_purges_of_one_entity_merge_to_one_row_in_every_order_holding_the_lowest_purge_and_the_lowest_expunge()
    {
        var lowRetention = new PurgeRecord(Page, PurgeReason.Retention, Hlc(10), Admin, Coordinates(3));
        var highExpunge = Expunge(Page, Hlc(30, site: SiteHigh), OtherAdmin, Coordinates(4, site: SiteHigh), "second");
        var lowExpunge = Expunge(Page, Hlc(20), Admin, Coordinates(5), "first");
        var highRetention = new PurgeRecord(Page, PurgeReason.Retention, Hlc(40, site: SiteHigh), OtherAdmin, Coordinates(6, site: SiteHigh));
        PurgeRecord[] purges = [lowRetention, highExpunge, lowExpunge, highRetention];

        var expected = new PurgeRecord(Page, PurgeReason.Retention, Hlc(10), Admin, Coordinates(3), expunge: new ExpungeDetails("first", Admin, Hlc(20)));
        foreach (var order in Permutations(purges))
        {
            Assert.Equal(expected, order.Skip(1).Aggregate(order[0], PurgeRecord.Merge));
        }
    }

    [Fact]
    public void A_merge_is_idempotent_and_an_expunge_once_merged_stays()
    {
        var expunge = Expunge(Page, Hlc(20), Admin, Coordinates(5), "first");
        var retention = new PurgeRecord(Page, PurgeReason.Retention, Hlc(30), Admin, Coordinates(6));
        Assert.Equal(expunge, PurgeRecord.Merge(expunge, expunge));
        var merged = PurgeRecord.Merge(expunge, retention);
        Assert.Equal(expunge, merged);
        Assert.True(PurgeRecord.Merge(retention, expunge).Expunged);
        Assert.Throws<ArgumentException>(() => PurgeRecord.Merge(expunge, new PurgeRecord(Project, PurgeReason.Retention, Hlc(1), Admin, Coordinates(1))));
    }

    [Fact]
    public void The_merged_row_of_a_revision_keeps_the_stub_of_its_lowest_purge()
    {
        var stub = new RevisionStub(Revision, new RevisionGraphFields(Page, Id(30), ValueSet<EntityId>.Empty), Hlc(2), Coordinates(2));
        var first = new PurgeRecord(Revision, PurgeReason.Expunge, Hlc(10), Admin, Coordinates(7), stub, new ExpungeDetails("a", Admin, Hlc(10)));
        var second = new PurgeRecord(Revision, PurgeReason.Expunge, Hlc(11, site: SiteHigh), OtherAdmin, Coordinates(8, site: SiteHigh), stub, new ExpungeDetails("b", OtherAdmin, Hlc(11, site: SiteHigh)));
        Assert.Equal(first, PurgeRecord.Merge(second, first));
        Assert.Equal(stub, PurgeRecord.Merge(first, second).Stub);
    }

    public static TheoryData<ScopeRow, string, string[], string[]> Rows() => new()
    {
        { ScopeRow.Project, "Project", [], ["Project"] },
        { ScopeRow.ProjectMembershipOrPolicy, "ProjectMembership", ["Project"], ["Project"] },
        { ScopeRow.ProjectMembershipOrPolicy, "ProjectModelPolicy", ["Project"], ["Project"] },
        { ScopeRow.PageOrDocument, "Page", [], ["Page"] },
        { ScopeRow.PageOrDocument, "Document", [], ["Document"] },
        { ScopeRow.RevisionOrVersion, "PageRevision", ["Page"], ["PageRevision", "Page"] },
        { ScopeRow.RevisionOrVersion, "DocumentVersion", ["Document"], ["DocumentVersion", "Document"] },
        { ScopeRow.Attachment, "Attachment", ["Page"], ["Attachment", "Page"] },
        { ScopeRow.DerivedData, "DerivationGeneration", ["PageRevision", "Page"], ["PageRevision", "Page"] },
        { ScopeRow.DerivedData, "EmbeddingSet", ["Attachment", "Page"], ["Attachment", "Page"] },
        { ScopeRow.LabelAssignment, "LabelAssignment", ["Document"], ["Document"] },
        { ScopeRow.ConversationOrMessage, "Conversation", [], ["Conversation"] },
        { ScopeRow.ConversationOrMessage, "Message", ["Conversation"], ["Conversation"] },
        { ScopeRow.Purge, "Page", [], [] },
        { ScopeRow.Empty, "AuditEvent", [], [] },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Each_row_of_the_table_of_x9_gives_its_scope(ScopeRow row, string kind, string[] belongsTo, string[] expected)
    {
        var entity = Of(kind);
        var scope = PurgeScopes.Of(row, entity, [.. belongsTo.Select(Of)]);
        Assert.Equal(new PurgeScope(expected.Select(Of)), scope);
    }

    [Theory]
    [InlineData(ScopeRow.Project, "Page", new string[0])]
    [InlineData(ScopeRow.PageOrDocument, "Page", new[] { "Project" })]
    [InlineData(ScopeRow.RevisionOrVersion, "PageRevision", new[] { "Document" })]
    [InlineData(ScopeRow.RevisionOrVersion, "PageRevision", new string[0])]
    [InlineData(ScopeRow.Attachment, "Attachment", new[] { "Document" })]
    [InlineData(ScopeRow.DerivedData, "DerivationGeneration", new[] { "Page", "PageRevision" })]
    [InlineData(ScopeRow.LabelAssignment, "LabelAssignment", new[] { "Project" })]
    [InlineData(ScopeRow.ConversationOrMessage, "Message", new string[0])]
    [InlineData(ScopeRow.Empty, "AuditEvent", new[] { "Page" })]
    public void A_change_whose_scope_its_row_cannot_form_is_a_defect_of_its_writer(ScopeRow row, string kind, string[] belongsTo)
    {
        Assert.Throws<ArgumentException>(() => PurgeScopes.Of(row, Of(kind), [.. belongsTo.Select(Of)]));
    }

    private static EntityRef Of(string kind) => kind switch
    {
        "Page" => Page,
        "PageRevision" => Revision,
        "Document" => Document,
        "DocumentVersion" => Version,
        "Attachment" => Attachment,
        "Project" => Project,
        "Conversation" => Conversation,
        "Message" => Message,
        _ => Ref(new EntityKind(kind), 50),
    };

    private static PurgeRecord Expunge(EntityRef entity, Hlc hlc, EntityId actor, Coordinates origin, string reason) =>
        new(entity, PurgeReason.Expunge, hlc, actor, origin, expunge: new ExpungeDetails(reason, actor, hlc));

    private static IEnumerable<PurgeRecord[]> Permutations(PurgeRecord[] items) =>
        items.Length <= 1
            ? [items]
            : items.SelectMany((item, i) => Permutations([.. items.Take(i), .. items.Skip(i + 1)]).Select(rest => (PurgeRecord[])[item, .. rest]));
}
