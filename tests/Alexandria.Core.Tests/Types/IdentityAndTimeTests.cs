using Alexandria.Core;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Types;

public class IdentityAndTimeTests
{
    [Fact]
    public void Identifiers_refuse_the_empty_value()
    {
        Assert.Throws<ArgumentException>(() => new SiteId(Guid.Empty));
        Assert.Throws<ArgumentException>(() => new IncarnationId(Guid.Empty));
        Assert.Throws<ArgumentException>(() => new EntityId(Guid.Empty));
        Assert.Throws<ArgumentException>(() => new ChangeId(Guid.Empty));
        Assert.Throws<ArgumentException>(() => new BootId(Guid.Empty));
    }

    [Fact]
    public void Identifiers_order_by_big_endian_bytes_which_is_the_order_of_their_text()
    {
        var a = new EntityId(Guid.Parse("00000001-ffff-ffff-ffff-ffffffffffff"));
        var b = new EntityId(Guid.Parse("00000002-0000-0000-0000-000000000000"));
        var c = new EntityId(Guid.Parse("00000002-0000-0000-0000-000000000001"));

        Assert.True(a < b);
        Assert.True(b < c);
        Assert.True(SiteLow < SiteHigh);
        Assert.Equal(
            string.CompareOrdinal(a.ToString(), c.ToString()) < 0,
            a.CompareTo(c) < 0);
    }

    // Decision 50 (the fuzzer's 70): identifiers are ordered as RFC 9562 byte strings, never by a
    // platform's in-memory layout. These two, the sites of a world, are ordered one way by their bytes
    // and the other way by Guid's little-endian layout; every identifier type, and the tie between
    // two HLCs equal in time and counter, follows the bytes.
    [Fact]
    public void Identifiers_order_by_their_byte_string_and_never_by_the_little_endian_layout()
    {
        var lower = Guid.Parse("2f02d3cf-87c0-493b-99bf-6fb3cb9cbe89");
        var higher = Guid.Parse("82bb10c5-52a3-4e56-bf38-5217b1c92fd6");
        Assert.True(lower.ToByteArray().AsSpan().SequenceCompareTo(higher.ToByteArray()) > 0, "Setup: the little-endian layout orders them the other way.");

        Assert.True(new SiteId(lower) < new SiteId(higher));
        Assert.True(new EntityId(lower) < new EntityId(higher));
        Assert.True(new IncarnationId(lower).CompareTo(new IncarnationId(higher)) < 0);
        Assert.True(new ChangeId(lower).CompareTo(new ChangeId(higher)) < 0);
        Assert.True(Hlc(100, 3, new SiteId(lower)) < Hlc(100, 3, new SiteId(higher)));
    }

    [Fact]
    public void An_incarnation_is_drawn_from_the_injected_random_source_and_never_empty()
    {
        var zeroThenOther = new FixedRandom(0);

        var incarnation = IncarnationId.NewRandom(zeroThenOther);

        Assert.Equal(2, zeroThenOther.Calls);
        Assert.NotEqual(Guid.Empty, incarnation.Value);
    }

    [Fact]
    public void Entity_kinds_are_names_and_an_unknown_kind_can_be_held()
    {
        var unknown = new EntityKind("SomethingNewer");

        Assert.False(unknown.IsKnown);
        Assert.False(unknown.IsPurgeable);
        Assert.Equal(EntityKind.Page, new EntityKind("Page"));
        Assert.True(EntityKind.Page.IsKnown);
        Assert.Throws<ArgumentException>(() => new EntityKind(" "));
    }

    [Fact]
    public void A_purge_is_not_a_kind_of_its_own()
    {
        Assert.DoesNotContain(EntityKind.Known, k => k.Name == "PurgedEntity");
        Assert.Equal(EntityKind.Page, EntityKind.PageRevision.OwnerKind);
        Assert.Equal(EntityKind.Document, EntityKind.DocumentVersion.OwnerKind);
        Assert.Null(EntityKind.Attachment.OwnerKind);
    }

    [Fact]
    public void The_purgeable_kinds_are_those_of_X9()
    {
        Assert.Equal(
            ["Attachment", "Conversation", "Document", "DocumentVersion", "Page", "PageRevision", "Project"],
            EntityKind.Purgeable.Select(k => k.Name).Order(StringComparer.Ordinal));
        Assert.True(EntityKind.PageRevision.IsRevisionKind);
        Assert.True(EntityKind.DocumentVersion.IsRevisionKind);
        Assert.False(EntityKind.Attachment.IsRevisionKind);
    }

    [Fact]
    public void A_sequence_is_never_negative()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Sequence(-1));
        Assert.True(new Sequence(4) < new Sequence(5));
        Assert.Equal(Sequence.Zero, new Sequence(0));
    }

    [Fact]
    public void Coordinates_name_their_stream_and_sort_by_stream_then_sequence()
    {
        var sorted = new ValueSet<Coordinates>(
        [
            Coordinates(9, SiteHigh, IncarnationLow),
            Coordinates(2, SiteLow, IncarnationHigh),
            Coordinates(5, SiteLow, IncarnationLow),
            Coordinates(1, SiteLow, IncarnationHigh),
        ]);

        Assert.Equal(new OriginStream(SiteLow, IncarnationLow), Coordinates(7).Stream);
        Assert.Equal(
            [Coordinates(5, SiteLow, IncarnationLow), Coordinates(1, SiteLow, IncarnationHigh),
             Coordinates(2, SiteLow, IncarnationHigh), Coordinates(9, SiteHigh, IncarnationLow)],
            sorted);
    }

    [Fact]
    public void An_hlc_orders_by_physical_then_logical_then_site_then_incarnation()
    {
        var baseline = Hlc(100, 5, SiteHigh, IncarnationHigh);

        Assert.True(Hlc(101, 0, SiteLow, IncarnationLow) > baseline);
        Assert.True(Hlc(100, 6, SiteLow, IncarnationLow) > baseline);
        Assert.True(Hlc(100, 5, SiteLow, IncarnationHigh) < baseline);
        Assert.True(Hlc(100, 5, SiteHigh, IncarnationLow) < baseline);
        Assert.Equal(baseline, Hlc(100, 5, SiteHigh, IncarnationHigh));
        Assert.Equal(0, baseline.CompareTo(Hlc(100, 5, SiteHigh, IncarnationHigh)));
    }

    [Fact]
    public void Two_incarnations_of_one_site_never_give_equal_hlcs()
    {
        Assert.NotEqual(Hlc(1, 1, SiteLow, IncarnationLow), Hlc(1, 1, SiteLow, IncarnationHigh));
    }

    [Fact]
    public void The_physical_component_of_an_hlc_is_48_bits()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Hlc(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Hlc(Core.Hlc.MaxPhysicalMilliseconds + 1));
        Assert.Equal(Core.Hlc.MaxPhysicalMilliseconds, Hlc(Core.Hlc.MaxPhysicalMilliseconds).PhysicalMilliseconds);
    }

    [Fact]
    public void An_exhausted_logical_counter_is_visible_so_that_writes_can_stop()
    {
        Assert.True(Hlc(1, uint.MaxValue).IsLogicalCounterExhausted);
        Assert.False(Hlc(1, uint.MaxValue - 1).IsLogicalCounterExhausted);
    }

    [Fact]
    public void Running_time_is_never_negative_and_ages_are_differences_of_readings()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RunningTime(TimeSpan.FromTicks(-1)));
        var stored = new RunningTime(TimeSpan.FromHours(1));
        var now = new RunningTime(TimeSpan.FromHours(5));

        Assert.Equal(TimeSpan.FromHours(4), now - stored);
        Assert.True(stored < now);
    }

    [Fact]
    public void A_content_hash_round_trips_through_bytes_and_text()
    {
        var hash = Hash(0x5A);

        Assert.Equal(hash, ContentHash.Parse(hash.ToString()));
        Assert.Equal(hash, ContentHash.FromBytes(hash.ToBytes()));
        Assert.Equal(string.Concat(Enumerable.Repeat("5a", 32)), hash.ToString());
        Assert.True(Hash(0x01).CompareTo(Hash(0x02)) < 0);
        Assert.Throws<ArgumentException>(() => ContentHash.FromBytes(new byte[31]));
        Assert.Throws<FormatException>(() => ContentHash.Parse("abc"));
    }

    [Fact]
    public void A_version_7_identifier_carries_the_wall_clock_milliseconds_and_the_version_bits()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(0x0123_4567_89AB);
        var source = new Version7IdentifierSource(new FixedTime(now), new FixedRandom(0xFF));

        var id = source.NewVersion7();
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);

        Assert.Equal(new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB }, bytes[..6].ToArray());
        Assert.Equal(0x70, bytes[6] & 0xF0);
        Assert.Equal(0x80, bytes[8] & 0xC0);
        Assert.Equal(7, id.Version);
    }

    [Fact]
    public void A_version_7_identifier_refuses_a_wall_clock_before_1970()
    {
        var source = new Version7IdentifierSource(
            new FixedTime(DateTimeOffset.UnixEpoch.AddMilliseconds(-1)),
            new FixedRandom(1));

        Assert.Throws<InvalidOperationException>(() => source.NewVersion7());
    }
}
