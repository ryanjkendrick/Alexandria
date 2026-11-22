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

    [Fact]
    public void Got_returns_the_arrival_of_a_change_that_was_also_released_from_the_buffer_in_the_same_exchange()
    {
        var change = Change(1);
        var arrival = new DeliveredChange(change, Type) { Buffered = BufferReason.MissingDependencies };
        var release = new DeliveredChange(change, Type) { Disposition = ChangeDisposition.Applied };
        var report = Report([arrival], [release]);

        Assert.Same(arrival, report.Got(change));
        Assert.Same(release, report.FromBufferOf(change));
    }

    [Fact]
    public void Got_falls_back_to_the_buffer_exit_only_for_a_change_not_delivered_in_the_exchange()
    {
        var change = Change(2);
        var release = new DeliveredChange(change, Type) { Disposition = ChangeDisposition.Discarded(3) };
        var report = Report([], [release]);

        Assert.Same(release, report.Got(change));
        Assert.Null(report.Got(Change(3)));
    }

    [Fact]
    public void Got_after_a_double_delivery_returns_the_second_delivery()
    {
        var change = Change(4);
        var first = new DeliveredChange(change, Type) { Disposition = ChangeDisposition.Applied };
        var second = new DeliveredChange(change, Type) { Disposition = ChangeDisposition.Replayed };

        Assert.Same(second, Report([first, second], []).Got(change));
    }

    [Fact]
    public async Task A_convergence_assertion_refuses_to_compare_an_instance_with_itself()
    {
        var w = SpecWorld.ForSupportTests(new NotImplementedSimulation());

        var converged = await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => w.AssertConverged(w.A, w.A));
        var freshOk = await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => w.AssertFreshOk(w.B, w.B, w.B));

        Assert.Contains("at least two instances", converged.Message, StringComparison.Ordinal);
        Assert.Contains("at least two instances", freshOk.Message, StringComparison.Ordinal);
    }

    private static readonly ChangeType Type = new(EntityKind.Page, OperationKind.Update);

    private static ChangeRef Change(int n)
    {
        var site = new SiteId(new Guid(9, 0, 0, new byte[8]));
        var incarnation = new IncarnationId(new Guid(8, 0, 0, new byte[8]));
        return new ChangeRef(
            new ChangeId(new Guid(n, 0, 0, new byte[8])),
            new Coordinates(site, incarnation, new Sequence(n)),
            new Hlc(n, 0, site, incarnation));
    }

    private static DeliveryReport Report(DeliveredChange[] delivered, DeliveredChange[] fromBuffer) =>
        new(new SiteRef("B"), new SiteRef("A"), ExchangeResult.Completed, new ValueList<DeliveredChange>(delivered))
        {
            FromBuffer = new ValueList<DeliveredChange>(fromBuffer),
        };
}
