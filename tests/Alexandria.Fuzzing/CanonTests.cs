using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// The canonical form and the pairing (R2 and R4 of the review): a list whose order the contract fixes is
/// compared in order, two different unpaired identifiers never render alike, and a pairing that meets an
/// identifier already paired otherwise counts a conflict.
/// </summary>
public sealed class CanonTests
{
    private static readonly SiteId Site = new(Guid.Parse("00000000-0000-0000-0000-000000000001"));
    private static readonly IncarnationId Incarnation = new(Guid.Parse("019b76da-0000-7000-8000-000000000001"));

    private static ChangeRef Change(Guid id, long sequence) =>
        new(new ChangeId(id), new Coordinates(Site, Incarnation, new Sequence(sequence)), new Hlc(1000 + sequence, 0, Site, Incarnation));

    private static (List<string> OnlyLeft, List<string> OnlyRight) Diff(object left, object right, Pairing pairing) =>
        Canon.Diff(Canon.Lines(left, pairing.Product, "outcome"), Canon.Lines(right, pairing.Model, "outcome"), int.MaxValue);

    private static Pairing Paired(params Guid[] ids)
    {
        var pairing = new Pairing();
        pairing.Pair(Site.Value, Site.Value, "siteA");
        pairing.Pair(Incarnation.Value, Incarnation.Value, "#inc");
        foreach (var id in ids)
        {
            pairing.Pair(id, id);
        }

        return pairing;
    }

    [Fact]
    public void A_write_whose_changes_are_swapped_differs()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var forward = new WriteOutcome<Done>(default, null, new ValueList<ChangeRef>([Change(a, 5), Change(b, 6)]));
        var swapped = new WriteOutcome<Done>(default, null, new ValueList<ChangeRef>([Change(b, 6), Change(a, 5)]));
        var (left, right) = Diff(forward, swapped, Paired(a, b));
        Assert.NotEmpty(left);
        Assert.NotEmpty(right);
        Assert.Empty(Diff(forward, forward, Paired(a, b)).OnlyLeft);
    }

    [Fact]
    public void An_expunge_is_compared_by_the_order_of_its_kinds_and_not_of_its_identifiers()
    {
        var (p1, p2, project) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var pairing = Paired(p1, p2, project);
        foreach (var names in new[] { pairing.Product, pairing.Model })
        {
            names.OrderKinds[p1] = "Page";
            names.OrderKinds[p2] = "Page";
            names.OrderKinds[project] = "Project";
        }

        EntityRef Page(Guid id) => new(EntityKind.Page, new EntityId(id));
        var projectRef = new EntityRef(EntityKind.Project, new EntityId(project));
        var one = new ExpungeResult(new ValueList<EntityRef>([Page(p1), Page(p2), projectRef]));
        var other = new ExpungeResult(new ValueList<EntityRef>([Page(p2), Page(p1), projectRef]));
        var wrong = new ExpungeResult(new ValueList<EntityRef>([Page(p1), projectRef, Page(p2)]));
        Assert.Empty(Diff(one, other, pairing).OnlyLeft);
        Assert.NotEmpty(Diff(one, wrong, pairing).OnlyLeft);
    }

    [Fact]
    public void Two_different_unpaired_identifiers_never_render_alike()
    {
        var pairing = new Pairing();
        EntityRef Page(Guid id) => new(EntityKind.Page, new EntityId(id));
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        List<string> Rendered(Names names, object value)
        {
            names.MarkUnpaired = true;
            try
            {
                return Canon.Ordinals(Canon.Lines(value, names, "x"));
            }
            finally
            {
                names.MarkUnpaired = false;
            }
        }

        // One world: the same unpaired identifier twice against two different ones.
        var same = Rendered(pairing.Product, new { First = Page(a), Second = Page(a) });
        var different = Rendered(pairing.Model, new { First = Page(b), Second = Page(c) });
        Assert.NotEqual(same, different);

        // The same shape in both worlds renders alike, whichever identifiers each minted.
        Assert.Equal(Rendered(pairing.Product, new { First = Page(a), Second = Page(b) }), Rendered(pairing.Model, new { First = Page(c), Second = Page(Guid.NewGuid()) }));
        Assert.DoesNotContain(same, l => l.Contains(Names.UnpairedOpen, StringComparison.Ordinal));
    }

    [Fact]
    public void Ordinals_of_unpaired_identifiers_in_an_unordered_list_do_not_hang_on_its_order()
    {
        var pairing = new Pairing();
        EntityRef Chunk(Guid id) => new(EntityKind.Page, new EntityId(id));

        List<string> Rendered(Names names, object value)
        {
            names.MarkUnpaired = true;
            try
            {
                return Canon.Ordinals(Canon.Lines(value, names, "x"));
            }
            finally
            {
                names.MarkUnpaired = false;
            }
        }

        // n 38's shape: one identifier removed twice among others, each world listing them in its own order, as lines
        // of their own and as a list inside one line.
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (d, e, f) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var one = new List<EntityRef> { Chunk(a), Chunk(b), Chunk(a), Chunk(c) };
        var other = new List<EntityRef> { Chunk(d), Chunk(e), Chunk(f), Chunk(e) };
        Assert.Empty(Canon.Diff(Rendered(pairing.Product, one), Rendered(pairing.Model, other), int.MaxValue).OnlyLeft);

        ValueMap<string, ValueList<EntityRef>> Map(List<EntityRef> items) => new([new("removed", new ValueList<EntityRef>(items))]);
        Assert.Equal(Rendered(pairing.Product, Map(one)), Rendered(pairing.Model, Map(other)));

        // Every order of the same items renders alike.
        var reversed = Enumerable.Reverse(one).ToList();
        Assert.Equal(Rendered(pairing.Product, Map(one)), Rendered(pairing.Product, Map(reversed)));
        Assert.Empty(Canon.Diff(Rendered(pairing.Product, one), Rendered(pairing.Product, reversed), int.MaxValue).OnlyLeft);

        // A different multiplicity still differs.
        var three = new List<EntityRef> { Chunk(d), Chunk(e), Chunk(e), Chunk(e) };
        Assert.NotEmpty(Canon.Diff(Rendered(pairing.Product, one), Rendered(pairing.Model, three), int.MaxValue).OnlyLeft);
    }

    [Fact]
    public void A_pairing_that_meets_an_identifier_paired_otherwise_counts_a_conflict()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var pairing = new Pairing();
        pairing.Pair(a, b);
        pairing.Pair(a, b);
        Assert.Equal(0, pairing.ConflictCount);
        pairing.Context = "a test";
        pairing.Pair(a, c);
        Assert.Equal(1, pairing.ConflictCount);
        Assert.Contains("a test", pairing.Conflicts[0], StringComparison.Ordinal);
        Assert.Equal("?", pairing.Model.Of(c));
    }
}
