using Alexandria.Core.Storage;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Storage;

// The stored and written forms of P0-8: canonical inputs of derived identifiers, the JSON form of
// the Core values, and a change row's round trip to its envelope.
public class StorageFormTests
{
    [Fact]
    public void Canonical_inputs_are_length_prefixed_so_that_different_inputs_never_give_the_same_bytes()
    {
        var a = new CanonicalInputs(EntityKind.Principal).Add("ad").Add("corp").Identifier();
        var b = new CanonicalInputs(EntityKind.Principal).Add("adc").Add("orp").Identifier();
        var c = new CanonicalInputs(EntityKind.Label).Add("ad").Add("corp").Identifier();

        Assert.NotEqual(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(a, new CanonicalInputs(EntityKind.Principal).Add("ad").Add("corp").Identifier());
        Assert.Equal(8, a.Value.ToByteArray(bigEndian: true)[6] >> 4);
    }

    [Fact]
    public void Canonical_inputs_refuse_text_that_is_not_valid_unicode_rather_than_replace_it()
    {
        Assert.ThrowsAny<ArgumentException>(() => new CanonicalInputs(EntityKind.Label).Add("a\ud800"));
        Assert.ThrowsAny<ArgumentException>(() => new CanonicalInputs(EntityKind.Label).Add("\udc00b"));
    }

    [Fact]
    public void The_codes_derived_identifiers_are_formed_from_are_pinned()
    {
        // Changing a code, or the encoding, changes every identifier derived from it: these are fixed.
        Assert.Equal(1, (int)PrincipalKind.User);
        Assert.Equal(2, (int)PrincipalKind.Group);
        Assert.Equal(1, (int)SystemRole.SystemAdministrator);
        Assert.Equal(2, (int)SystemRole.ProjectCreator);
        var inputs = new CanonicalInputs(EntityKind.RoleAssignment).Add((int)PrincipalKind.User).Add(Id(1).Value).Add((int)SystemRole.SystemAdministrator);
        Assert.Equal(
            "0000000e526f6c6541737369676e6d656e74000000040000000100000010000000010000000000000000000000000000000400000001",
            Convert.ToHexStringLower(inputs.ToArray()));
        Assert.Equal(new EntityId(Guid.Parse("d5f18cf2-5041-8c81-8e93-33d5d5481d32")), inputs.Identifier());
    }

    [Fact]
    public void Core_values_round_trip_through_their_json_form()
    {
        var map = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(IncarnationHigh, new Sequence(4)), KeyValuePair.Create(IncarnationLow, new Sequence(9))]);
        var value = new Sample(
            Hlc(123, 4, SiteHigh), Ref(EntityKind.Project, 3), Coordinates(7), map,
            new ValueSet<EntityRef>([Ref(EntityKind.Page, 2), Ref(EntityKind.Project, 1)]),
            new RunningTime(TimeSpan.FromTicks(5)), new OriginStream(SiteLow, IncarnationHigh), null);

        var json = CoreJson.Serialize(value);

        Assert.Equal(value, CoreJson.Deserialize<Sample>(json));
        Assert.Contains("\"Project:00000003-0000-0000-0000-000000000000\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_row_gives_back_the_envelope_it_was_made_from()
    {
        var change = new ChangeEnvelope(
            ChangeId(1), Coordinates(3), Hlc(100), new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            EntityKind.PageRevision, Id(5), new PurgeScope([Ref(EntityKind.PageRevision, 5), Ref(EntityKind.Page, 4)]),
            OperationKind.AddRevision, "{\"Markdown\":\"x\"}", new ValueSet<EntityRef>([Ref(EntityKind.Page, 4)]), Id(9),
            new ValueSet<ContentHash>([Hash(1)]), isStub: false,
            revisionGraph: new RevisionGraphFields(Ref(EntityKind.Page, 4), Id(6), new ValueSet<EntityId>([Id(7)])));

        var row = ChangeRow.From(change, new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), new RunningTime(TimeSpan.FromSeconds(3)));

        Assert.Equal(change, row.ToEnvelope());
        Assert.Equal(change.Coordinates, row.Coordinates);
    }

    private sealed record Sample(
        Hlc Hlc,
        EntityRef Entity,
        Coordinates Origin,
        ValueMap<IncarnationId, Sequence> Retired,
        ValueSet<EntityRef> Scope,
        RunningTime RunTime,
        OriginStream Stream,
        Hlc? Missing);
}
