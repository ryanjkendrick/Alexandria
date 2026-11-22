using Alexandria.Core;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Types;

public class PurgeAndChangeTests
{
    private static readonly EntityRef Page = Ref(EntityKind.Page, 1);
    private static readonly EntityRef Revision = Ref(EntityKind.PageRevision, 2);
    private static readonly EntityRef Conversation = Ref(EntityKind.Conversation, 3);
    private static readonly EntityId Admin = Id(9);

    [Fact]
    public void A_purge_scope_holds_only_purgeable_kinds()
    {
        Assert.Throws<ArgumentException>(() => new PurgeScope([Ref(EntityKind.Label, 1)]));
        Assert.True(new PurgeScope([Revision, Page]).Contains(Page));
        Assert.True(PurgeScope.Empty.IsEmpty);
    }

    [Fact]
    public void Two_purge_scopes_with_the_same_members_are_equal_whatever_their_order()
    {
        Assert.Equal(new PurgeScope([Revision, Page]), new PurgeScope([Page, Revision, Page]));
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
    }

    [Fact]
    public void A_register_is_a_value_with_the_hlc_that_set_it_and_a_removal_is_a_value()
    {
        var removed = new Register<Removable<string>>(Removable<string>.Removed, Hlc(5));
        var present = new Register<Removable<string>>(Removable<string>.Of("Editor"), Hlc(4));

        Assert.True(removed.Value.IsRemoved);
        Assert.False(present.Value.IsRemoved);
        Assert.Equal("Editor", present.Value.Value);
        Assert.NotEqual(removed, present);
        Assert.Equal(new Register<bool>(false, Hlc(1)), new Register<bool>(false, Hlc(1)));
    }

    [Fact]
    public void An_owners_delete_is_of_a_conversation_and_records_no_actor()
    {
        var hlc = Hlc(10);
        var ok = new PurgeRecord(Conversation, PurgeReason.OwnerDelete, hlc, null, Coordinates(4));

        Assert.False(ok.Expunged);
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Conversation, PurgeReason.OwnerDelete, hlc, Admin, Coordinates(4)));
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.OwnerDelete, hlc, null, Coordinates(4)));
    }

    [Fact]
    public void Retention_purges_no_conversation_and_no_single_revision()
    {
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Conversation, PurgeReason.Retention, Hlc(1), Admin, Coordinates(1)));
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Revision, PurgeReason.Retention, Hlc(1), Admin, Coordinates(1), Stub()));
    }

    [Fact]
    public void A_purged_revision_carries_its_stub_and_only_a_revision_does()
    {
        var expunge = new ExpungeDetails("pasted a key", Admin, Hlc(20));

        var record = new PurgeRecord(Revision, PurgeReason.Expunge, Hlc(20), Admin, Coordinates(1), Stub(), expunge);

        Assert.Equal(Revision, record.Stub!.Revision);
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Revision, PurgeReason.Expunge, Hlc(20), Admin, Coordinates(1), null, expunge));
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.Retention, Hlc(20), Admin, Coordinates(1), Stub()));
    }

    [Fact]
    public void Expunged_stays_with_the_lowest_expunge_which_is_never_below_the_lowest_purge()
    {
        var retention = Hlc(10);
        var laterExpunge = new ExpungeDetails("reason", Admin, Hlc(30));
        var earlierExpunge = new ExpungeDetails("reason", Admin, Hlc(5));

        var merged = new PurgeRecord(Page, PurgeReason.Retention, retention, Admin, Coordinates(1), expunge: laterExpunge);

        Assert.True(merged.Expunged);
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.Retention, retention, Admin, Coordinates(1), expunge: earlierExpunge));
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.Expunge, retention, Admin, Coordinates(1), expunge: laterExpunge));
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.Expunge, retention, Admin, Coordinates(1)));
    }

    [Fact]
    public void A_purge_records_the_coordinates_of_the_purge_that_stamped_its_hlc()
    {
        Assert.Throws<ArgumentException>(() =>
            new PurgeRecord(Page, PurgeReason.Retention, Hlc(1, site: SiteHigh), Admin, Coordinates(1)));
    }

    [Fact]
    public void Two_records_from_the_same_merge_are_equal()
    {
        var a = new PurgeRecord(Page, PurgeReason.Retention, Hlc(1), Admin, Coordinates(1));
        var b = new PurgeRecord(Page, PurgeReason.Retention, Hlc(1), Admin, Coordinates(1));

        Assert.Equal(a, b);
    }

    [Fact]
    public void A_stub_belongs_to_the_owner_kind_of_its_revision()
    {
        Assert.Throws<ArgumentException>(() => new RevisionStub(
            Ref(EntityKind.DocumentVersion, 2),
            new RevisionGraphFields(Page, null, ValueSet<EntityId>.Empty),
            Hlc(1),
            Coordinates(1)));
        Assert.Throws<ArgumentException>(() => new RevisionGraphFields(Page, Id(5), new ValueSet<EntityId>([Id(5)])));
        Assert.Throws<ArgumentException>(() => new RevisionGraphFields(Conversation, null, ValueSet<EntityId>.Empty));
    }

    [Fact]
    public void A_stub_change_has_no_payload_and_names_no_blob()
    {
        Assert.Throws<ArgumentException>(() => Change(isStub: true, payload: "{}"));
        Assert.Throws<ArgumentException>(() => Change(isStub: true, blobs: new ValueSet<ContentHash>([Hash(1)])));
        var stub = Change(isStub: true);

        Assert.True(stub.IsStub);
        Assert.NotNull(stub.RevisionGraph);
    }

    [Fact]
    public void A_purge_is_never_a_stub_has_an_empty_scope_and_carries_its_removal_version_and_root()
    {
        var purge = Purge(scope: PurgeScope.Empty);

        Assert.Equal(new RemovalVersion(1), purge.RemovalVersion);
        Assert.Throws<ArgumentException>(() => Purge(scope: new PurgeScope([Page])));
        Assert.Throws<ArgumentException>(() => Purge(isStub: true));
        Assert.Throws<ArgumentException>(() => Purge(omitRemovalVersion: true));
    }

    [Fact]
    public void Only_a_purge_carries_a_removal_version_and_only_a_revision_has_graph_fields()
    {
        Assert.Throws<ArgumentException>(() => new ChangeEnvelope(
            ChangeId(1), Coordinates(1), Hlc(1), DateTimeOffset.UnixEpoch, EntityKind.Page, Page.Id,
            new PurgeScope([Page]), OperationKind.Update, "{}", ValueSet<EntityRef>.Empty, Admin,
            ValueSet<ContentHash>.Empty, false, removalVersion: new RemovalVersion(1)));
        Assert.Throws<ArgumentException>(() => new ChangeEnvelope(
            ChangeId(1), Coordinates(1), Hlc(1), DateTimeOffset.UnixEpoch, EntityKind.Page, Page.Id,
            new PurgeScope([Page]), OperationKind.Update, "{}", ValueSet<EntityRef>.Empty, Admin,
            ValueSet<ContentHash>.Empty, false, revisionGraph: Graph()));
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

    private static ChangeEnvelope Change(bool isStub, string? payload = null, ValueSet<ContentHash>? blobs = null) =>
        new(ChangeId(1), Coordinates(1), Hlc(1), DateTimeOffset.UnixEpoch, EntityKind.PageRevision, Revision.Id,
            new PurgeScope([Revision, Page]), OperationKind.AddRevision, payload, new ValueSet<EntityRef>([Page]),
            Admin, blobs ?? ValueSet<ContentHash>.Empty, isStub, Graph());

    private static ChangeEnvelope Purge(
        PurgeScope? scope = null,
        bool isStub = false,
        bool omitRemovalVersion = false) =>
        new(ChangeId(2), Coordinates(2), Hlc(2), DateTimeOffset.UnixEpoch, EntityKind.Page, Page.Id,
            scope ?? PurgeScope.Empty, OperationKind.Purge, "{}", ValueSet<EntityRef>.Empty, Admin,
            ValueSet<ContentHash>.Empty, isStub, null,
            omitRemovalVersion ? null : new RemovalVersion(1), Page);
}
