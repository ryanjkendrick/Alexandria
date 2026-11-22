using Alexandria.Core;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Types;

public class PurgeAndChangeTests
{
    private static readonly EntityRef Page = Ref(EntityKind.Page, 1);
    private static readonly EntityRef Revision = Ref(EntityKind.PageRevision, 2);
    private static readonly EntityRef Conversation = Ref(EntityKind.Conversation, 3);
    private static readonly EntityRef Document = Ref(EntityKind.Document, 4);
    private static readonly EntityRef Attachment = Ref(EntityKind.Attachment, 5);
    private static readonly EntityRef Project = Ref(EntityKind.Project, 6);
    private static readonly EntityId Admin = Id(9);
    private static readonly EntityId OtherAdmin = Id(10);

    [Fact]
    public void A_purge_scope_holds_only_purgeable_kinds_and_ignores_order()
    {
        Assert.Throws<ArgumentException>(() => new PurgeScope([Ref(EntityKind.Label, 1)]));
        Assert.Equal(new PurgeScope([Revision, Page]), new PurgeScope([Page, Revision, Page]));
        Assert.True(PurgeScope.Empty.IsEmpty);
    }

    [Fact]
    public void A_value_set_refuses_elements_that_compare_equal_but_are_not_equal()
    {
        Assert.Throws<ArgumentException>(() => new ValueSet<ByFirst>([new ByFirst(1, "a"), new ByFirst(1, "b")]));
        Assert.Single(new ValueSet<ByFirst>([new ByFirst(1, "a"), new ByFirst(1, "a")]));
    }

    [Fact]
    public void Value_collections_compare_by_value()
    {
        Assert.Equal(new ValueSet<int>([3, 1, 2, 1]), new ValueSet<int>([1, 2, 3]));
        Assert.NotEqual(new ValueList<int>([1, 2]), new ValueList<int>([2, 1]));
        Assert.Equal(
            new ValueMap<int, string>([new(2, "b"), new(1, "a")]),
            new ValueMap<int, string>([new(1, "a"), new(2, "b")]));
        Assert.Throws<ArgumentException>(() => new ValueMap<int, string>([new(1, "a"), new(1, "b")]));
        Assert.True(new ValueSet<int>([5, 7]).Contains(7));
        Assert.False(new ValueMap<int, string>([new(1, "a")]).ContainsKey(2));
    }

    [Fact]
    public void An_owners_delete_is_of_a_conversation_and_records_no_actor()
    {
        Assert.False(new PurgeRecord(Conversation, PurgeReason.OwnerDelete, Hlc(10), null, Coordinates(4)).Expunged);
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Conversation, PurgeReason.OwnerDelete, Hlc(10), Admin, Coordinates(4)));
        Assert.Throws<ArgumentException>(() => new PurgeRecord(Page, PurgeReason.OwnerDelete, Hlc(10), null, Coordinates(4)));
    }

    [Theory]
    [InlineData("Project", true)]
    [InlineData("Page", true)]
    [InlineData("Document", true)]
    [InlineData("Attachment", false)]
    [InlineData("Conversation", false)]
    public void Retention_purges_whole_pages_documents_and_projects_only(string kind, bool allowed)
    {
        var entity = Ref(new EntityKind(kind), 1);
        var record = () => new PurgeRecord(entity, PurgeReason.Retention, Hlc(1), Admin, Coordinates(1));

        if (allowed)
        {
            Assert.Equal(PurgeReason.Retention, record().Reason);
        }
        else
        {
            Assert.Throws<ArgumentException>(record);
        }
    }

    [Fact]
    public void A_purged_revision_carries_its_own_stub_and_only_a_revision_does()
    {
        var expunge = new ExpungeDetails("pasted a key", Admin, Hlc(20));
        var record = new PurgeRecord(Revision, PurgeReason.Expunge, Hlc(20), Admin, Coordinates(1), Stub(), expunge);
        var otherStub = new RevisionStub(Ref(EntityKind.PageRevision, 77), Graph(), Hlc(3), Coordinates(2));

        Assert.Equal(Revision, record.Stub!.Revision);
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Revision, PurgeReason.Expunge, Hlc(20), Admin, Coordinates(1), null, expunge));
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Revision, PurgeReason.Expunge, Hlc(20), Admin, Coordinates(1), otherStub, expunge));
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.Expunge, Hlc(20), Admin, Coordinates(1), Stub(), expunge));
    }

    [Fact]
    public void Expunged_holds_the_lowest_expunge_never_below_the_lowest_purge()
    {
        var retention = Hlc(10);

        Assert.True(new PurgeRecord(Page, PurgeReason.Retention, retention, Admin, Coordinates(1),
            expunge: new ExpungeDetails("r", OtherAdmin, Hlc(30))).Expunged);
        Assert.Throws<ArgumentException>(() => new PurgeRecord(Page, PurgeReason.Retention, retention, Admin,
            Coordinates(1), expunge: new ExpungeDetails("r", Admin, Hlc(5))));
        Assert.Throws<ArgumentException>(() => new PurgeRecord(Page, PurgeReason.Expunge, retention, Admin,
            Coordinates(1), expunge: new ExpungeDetails("r", Admin, Hlc(30))));
        Assert.Throws<ArgumentException>(() => new PurgeRecord(Page, PurgeReason.Expunge, retention, Admin, Coordinates(1)));
    }

    [Fact]
    public void When_the_lowest_purge_is_an_expunge_its_actor_is_the_expunges()
    {
        var expunge = new ExpungeDetails("r", Admin, Hlc(10));

        Assert.Equal(Admin, new PurgeRecord(Page, PurgeReason.Expunge, Hlc(10), Admin, Coordinates(1), expunge: expunge).ActorId);
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.Expunge, Hlc(10), OtherAdmin, Coordinates(1), expunge: expunge));
    }

    [Fact]
    public void A_purge_records_the_coordinates_of_the_purge_that_stamped_its_hlc()
    {
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.Retention, Hlc(1, site: SiteHigh), Admin, Coordinates(1)));
    }

    [Fact]
    public void A_stub_belongs_to_the_owner_kind_of_its_revision()
    {
        Assert.Throws<ArgumentException>(() => new RevisionStub(
            Ref(EntityKind.DocumentVersion, 2), new RevisionGraphFields(Page, null, ValueSet<EntityId>.Empty), Hlc(1), Coordinates(1)));
        Assert.Throws<ArgumentException>(() => new RevisionGraphFields(Conversation, null, ValueSet<EntityId>.Empty));
        Assert.Throws<ArgumentException>(() => new RevisionStub(Revision, Graph(), Hlc(1, site: SiteHigh), Coordinates(1)));
    }

    [Fact]
    public void Graph_fields_put_no_constraint_on_the_edges_among_themselves()
    {
        var graph = new RevisionGraphFields(Page, Id(5), new ValueSet<EntityId>([Id(5)]));

        Assert.Equal(Id(5), graph.Parent);
    }

    [Fact]
    public void A_stub_keeps_no_payload_blob_actor_or_dependency_and_a_revision_stub_keeps_its_graph()
    {
        var stub = Revise(isStub: true, actor: null, dependencies: ValueSet<EntityRef>.Empty);

        Assert.True(stub.IsStub);
        Assert.NotNull(stub.RevisionGraph);
        Assert.Throws<ArgumentException>(() => Revise(isStub: true, payload: "{}", actor: null, dependencies: ValueSet<EntityRef>.Empty));
        Assert.Throws<ArgumentException>(() => Revise(isStub: true, blobs: new ValueSet<ContentHash>([Hash(1)]), actor: null,
            dependencies: ValueSet<EntityRef>.Empty));
        Assert.Throws<ArgumentException>(() => Revise(isStub: true, actor: Admin, dependencies: ValueSet<EntityRef>.Empty));
        Assert.Throws<ArgumentException>(() => Revise(isStub: true, actor: null));
        Assert.Throws<ArgumentException>(() => Revise(isStub: true, actor: null, dependencies: ValueSet<EntityRef>.Empty,
            defaultGraph: false));
    }

    [Theory]
    [InlineData("AddRevision")]
    [InlineData("Create")]
    [InlineData("Update")]
    public void Every_change_about_a_revision_carries_graph_fields_of_the_right_owner(string operation)
    {
        var op = new OperationKind(operation);

        Assert.NotNull(Revise(operation: op).RevisionGraph);
        Assert.Throws<ArgumentException>(() => Revise(operation: op, defaultGraph: false));
        Assert.Throws<ArgumentException>(() =>
            Revise(operation: op, graph: new RevisionGraphFields(Document, null, ValueSet<EntityId>.Empty)));
    }

    [Fact]
    public void Only_a_change_about_a_revision_has_graph_fields()
    {
        Assert.Throws<ArgumentException>(() => new ChangeEnvelope(
            ChangeId(1), Coordinates(1), Hlc(1), DateTimeOffset.UnixEpoch, EntityKind.Page, Page.Id,
            new PurgeScope([Page]), OperationKind.Update, "{}", ValueSet<EntityRef>.Empty, Admin,
            ValueSet<ContentHash>.Empty, false, revisionGraph: Graph()));
    }

    [Fact]
    public void A_purge_is_never_a_stub_has_an_empty_scope_and_carries_its_removal_version()
    {
        Assert.Equal(new RemovalVersion(1), Purge(Page, Page).RemovalVersion);
        Assert.Throws<ArgumentException>(() => Purge(Page, Page, scope: new PurgeScope([Page])));
        Assert.Throws<ArgumentException>(() => Purge(Page, Page, isStub: true));
        Assert.Throws<ArgumentException>(() => Purge(Page, Page, omitRemovalVersion: true));
        Assert.Throws<ArgumentException>(() => Purge(Page, null));
    }

    [Fact]
    public void A_purges_entity_type_is_the_purged_kind_never_a_purge_kind()
    {
        Assert.Throws<ArgumentException>(() => Purge(Ref(new EntityKind("PurgedEntity"), 1), Page));
        Assert.Throws<ArgumentException>(() => Purge(Ref(EntityKind.Label, 1), Page));
    }

    [Fact]
    public void A_purges_root_is_the_entity_the_page_of_an_attachment_or_the_owner_of_a_revision()
    {
        Assert.NotNull(Purge(Project, Project));
        Assert.NotNull(Purge(Conversation, Conversation));
        Assert.NotNull(Purge(Attachment, Ref(EntityKind.Page, 50)));
        Assert.NotNull(Purge(Revision, Page, stub: Stub()));
        Assert.Throws<ArgumentException>(() => Purge(Page, Ref(EntityKind.Page, 50)));
        Assert.Throws<ArgumentException>(() => Purge(Attachment, Document));
        Assert.Throws<ArgumentException>(() => Purge(Revision, Conversation, stub: Stub()));
        Assert.Throws<ArgumentException>(() => Purge(Revision, Ref(EntityKind.Page, 50), stub: Stub()));
    }

    [Fact]
    public void A_revision_purge_carries_the_revisions_own_stub_with_its_hlc_and_coordinates()
    {
        var purge = Purge(Revision, Page, stub: Stub());

        Assert.Equal(Hlc(3), purge.PurgedRevision!.Hlc);
        Assert.Equal(Coordinates(2), purge.PurgedRevision.Origin);
        Assert.Throws<ArgumentException>(() => Purge(Revision, Page));
        Assert.Throws<ArgumentException>(() => Purge(Page, Page, stub: Stub()));
        Assert.Throws<ArgumentException>(() =>
            Purge(Revision, Page, stub: new RevisionStub(Ref(EntityKind.PageRevision, 77), Graph(), Hlc(3), Coordinates(2))));
    }

    [Fact]
    public void Only_a_purge_carries_a_removal_version_a_root_or_a_purged_stub()
    {
        Assert.Throws<ArgumentException>(() => new ChangeEnvelope(
            ChangeId(1), Coordinates(1), Hlc(1), DateTimeOffset.UnixEpoch, EntityKind.Page, Page.Id,
            new PurgeScope([Page]), OperationKind.Update, "{}", ValueSet<EntityRef>.Empty, Admin,
            ValueSet<ContentHash>.Empty, false, removalVersion: new RemovalVersion(1)));
        Assert.Throws<ArgumentException>(() => new ChangeEnvelope(
            ChangeId(1), Coordinates(1), Hlc(1), DateTimeOffset.UnixEpoch, EntityKind.Page, Page.Id,
            new PurgeScope([Page]), OperationKind.Update, "{}", ValueSet<EntityRef>.Empty, Admin,
            ValueSet<ContentHash>.Empty, false, purgeRoot: Page));
    }

    [Fact]
    public void A_change_is_stamped_by_its_origin_incarnation()
    {
        Assert.Throws<ArgumentException>(() => new ChangeEnvelope(
            ChangeId(1), Coordinates(1), Hlc(1, incarnation: IncarnationHigh), DateTimeOffset.UnixEpoch,
            EntityKind.Page, Page.Id, new PurgeScope([Page]), OperationKind.Update, "{}",
            ValueSet<EntityRef>.Empty, Admin, ValueSet<ContentHash>.Empty, false));
    }

    [Fact]
    public void An_unknown_change_type_can_be_held_whole()
    {
        var change = new ChangeEnvelope(
            ChangeId(1), Coordinates(1), Hlc(1), DateTimeOffset.UnixEpoch, new EntityKind("Future"), Id(4),
            PurgeScope.Empty, new OperationKind("Reticulate"), "{}", ValueSet<EntityRef>.Empty, Admin,
            ValueSet<ContentHash>.Empty, false);

        Assert.False(change.Type.Entity.IsKnown);
        Assert.False(change.Type.Operation.IsKnown);
    }

    [Fact]
    public void Rule_versions_and_removal_versions_start_at_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleVersion(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemovalVersion(0));
        Assert.Throws<ArgumentException>(() => new RuleVersions(RuleVersion.One, new RuleVersion(2)));
        Assert.Equal(RuleVersion.One, new RuleVersions(new RuleVersion(2), RuleVersion.One).MinimumCompatible);
    }

    private static RevisionGraphFields Graph() => new(Page, Id(7), new ValueSet<EntityId>([Id(8)]));

    private static RevisionStub Stub() => new(Revision, Graph(), Hlc(3), Coordinates(2));

    private static ChangeEnvelope Revise(
        bool isStub = false,
        string? payload = null,
        ValueSet<ContentHash>? blobs = null,
        EntityId? actor = default,
        ValueSet<EntityRef>? dependencies = null,
        OperationKind? operation = null,
        RevisionGraphFields? graph = null,
        bool defaultGraph = true) =>
        new(ChangeId(1), Coordinates(1), Hlc(1), DateTimeOffset.UnixEpoch, EntityKind.PageRevision, Revision.Id,
            new PurgeScope([Revision, Page]), operation ?? OperationKind.AddRevision, payload,
            dependencies ?? new ValueSet<EntityRef>([Page]), actor, blobs ?? ValueSet<ContentHash>.Empty, isStub,
            graph ?? (defaultGraph ? Graph() : null));

    private static ChangeEnvelope Purge(
        EntityRef entity,
        EntityRef? root,
        PurgeScope? scope = null,
        bool isStub = false,
        bool omitRemovalVersion = false,
        RevisionStub? stub = null) =>
        new(ChangeId(2), Coordinates(2), Hlc(2), DateTimeOffset.UnixEpoch, entity.Kind, entity.Id,
            scope ?? PurgeScope.Empty, OperationKind.Purge, "{}", ValueSet<EntityRef>.Empty, Admin,
            ValueSet<ContentHash>.Empty, isStub, null, omitRemovalVersion ? null : new RemovalVersion(1), root, stub);

    private sealed record ByFirst(int Key, string Label) : IComparable<ByFirst>
    {
        public int CompareTo(ByFirst? other) => other is null ? 1 : Key.CompareTo(other.Key);
    }
}
