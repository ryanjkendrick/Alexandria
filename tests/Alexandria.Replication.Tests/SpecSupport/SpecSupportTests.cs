using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.SpecSupport;

// Tests of the specification-test support's own logic: the parts that do not call the contract.
// They are not specification tests and test no rule.
public sealed class SpecSupportTests
{
    [Fact]
    public void Interleavings_keep_each_streams_order_and_cover_every_order_once()
    {
        var orders = Orders.Interleavings<string>(["c1", "c3"], ["c2"]);

        Assert.Equal(
            ["c1,c2,c3", "c1,c3,c2", "c2,c1,c3"],
            orders.Select(o => string.Join(",", o)).Order(StringComparer.Ordinal));
        Assert.All(orders, o => Assert.True(Array.IndexOf([.. o], "c1") < Array.IndexOf([.. o], "c3")));
    }

    [Fact]
    public void Permutations_of_three_are_six_and_distinct()
    {
        var permutations = Orders.Permutations(1, 2, 3);

        Assert.Equal(6, permutations.Count);
        Assert.Equal(6, permutations.Select(p => string.Join(",", p)).Distinct().Count());
    }

    [Fact]
    public void A_marker_is_the_same_string_every_time_and_differs_by_label()
    {
        Assert.Equal(Marker.Of("M1"), Marker.Of("M1"));
        Assert.NotEqual(Marker.Of("M1"), Marker.Of("M2"));
        Assert.Throws<ArgumentException>(() => Marker.Of(" "));
    }

    [Fact]
    public void The_snapshot_difference_names_the_map_entry_and_member_that_differ()
    {
        var page = new EntityId(new Guid(1, 0, 0, new byte[8]));
        var left = new ProjectionState
        {
            Tree = new ValueMap<EntityId, TreeProjection>([new(page, new TreeProjection(null, false))]),
        };
        var right = new ProjectionState
        {
            Tree = new ValueMap<EntityId, TreeProjection>([new(page, new TreeProjection(null, true))]),
        };

        var differences = SnapshotDiff.Differences(left, right);

        Assert.Single(differences);
        Assert.StartsWith($"Tree[{page}].IsDisplaced: False against True", differences[0], StringComparison.Ordinal);
        Assert.Empty(SnapshotDiff.Differences(left, left));
    }

    [Fact]
    public void The_snapshot_difference_reports_an_entry_present_on_one_side_only()
    {
        var page = new EntityId(new Guid(2, 0, 0, new byte[8]));
        var left = new ProjectionState();
        var right = new ProjectionState
        {
            AttachmentIsDeleted = new ValueMap<EntityId, bool>([new(page, true)]),
        };

        var differences = SnapshotDiff.Differences(left, right);

        Assert.Equal([$"AttachmentIsDeleted[{page}]: present on the right only, True"], differences);
    }

    [Fact]
    public void Builds_name_one_unknown_type_one_removal_version_or_one_rule_version()
    {
        Assert.Equal(
            new ValueSet<ChangeType>([new ChangeType(EntityKind.Attachment, OperationKind.Create)]),
            Builds.Unknown(EntityKind.Attachment, OperationKind.Create).UnknownChangeTypes);
        Assert.Equal(new RemovalVersion(2), Builds.Removal(EntityKind.Conversation, 2).RemovalVersions[EntityKind.Conversation]);
        Assert.Equal(new RuleVersion(2), Builds.Rules(2, 1).Rules.Current);
        Assert.Equal(RuleVersion.One, Builds.Rules(2, 1).Rules.MinimumCompatible);
    }
}
