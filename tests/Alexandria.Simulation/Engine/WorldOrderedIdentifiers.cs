using System.Buffers.Binary;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// The counter that every instance of one world shares when <see cref="WorldSpec.OrderedIdentifiers"/> is on: it only
/// rises, so two identifiers of one millisecond, minted by any instances of the world, order as they were minted.
/// </summary>
public sealed class WorldIdentifierCounter
{
    private long _next;

    /// <summary>The next value: 42 bits are enough for every identifier a history mints, so it never wraps.</summary>
    public ulong Next() => (ulong)Interlocked.Increment(ref _next);
}

/// <summary>
/// A UUID version 7 source for one instance whose identifiers order across the whole world as they were minted
/// (round fifteen of the fuzzer, ruling F1): the instance's wall clock in milliseconds, as
/// <see cref="Version7IdentifierSource"/> takes it; then the world's counter in the 12 bits of <c>rand_a</c> and
/// the first 30 bits of <c>rand_b</c>; then 32 random bits from the instance's source. Still a valid version 7
/// (RFC 9562, method 2 of its section 6.2: a counter after the timestamp). Where <c>falling</c> is set (ruling V1 of
/// the fuzzer's second review, <see cref="WorldSpec.OrderedIdentifiersFall"/>) the 42 bits hold the counter's
/// complement instead, so identifiers of one millisecond order falling as they were minted: the later sorts lower,
/// as the shipped source's random bits may make it. Identifiers of different milliseconds still order by the clock.
/// </summary>
public sealed class WorldOrderedIdentifierSource : IIdentifierSource
{
    private const ulong CounterMask = (1UL << 42) - 1;

    private readonly TimeProvider _wallClock;
    private readonly IRandomSource _random;
    private readonly WorldIdentifierCounter _counter;
    private readonly bool _falling;

    public WorldOrderedIdentifierSource(TimeProvider wallClock, IRandomSource random, WorldIdentifierCounter counter, bool falling = false)
    {
        ArgumentNullException.ThrowIfNull(wallClock);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(counter);
        _wallClock = wallClock;
        _random = random;
        _counter = counter;
        _falling = falling;
    }

    public Guid NewVersion7()
    {
        var milliseconds = _wallClock.GetUtcNow().ToUnixTimeMilliseconds();
        if (milliseconds is < 0 or > Hlc.MaxPhysicalMilliseconds)
        {
            throw new InvalidOperationException("The wall clock is outside the range a UUID v7 can hold.");
        }

        var count = _counter.Next();
        if (count >= 1UL << 42)
        {
            throw new InvalidOperationException("The world's identifier counter has run out.");
        }

        if (_falling)
        {
            count = CounterMask - count;
        }

        Span<byte> bytes = stackalloc byte[16];
        _random.Fill(bytes[12..]);
        for (var i = 0; i < 6; i++)
        {
            bytes[i] = (byte)(milliseconds >> (8 * (5 - i)));
        }

        // rand_a (12 bits): the counter's top 12 of 42 bits; the version nibble above them.
        var high = (int)(count >> 30);
        bytes[6] = (byte)(0x70 | (high >> 8));
        bytes[7] = (byte)high;

        // rand_b: the variant (2 bits), then the counter's low 30 bits, then 32 random bits.
        var low = (uint)(count & 0x3FFF_FFFF);
        bytes[8] = (byte)(0x80 | (low >> 24));
        bytes[9] = (byte)(low >> 16);
        bytes[10] = (byte)(low >> 8);
        bytes[11] = (byte)low;
        return new Guid(bytes, bigEndian: true);
    }
}

/// <summary>
/// The random source an instance is given when <see cref="WorldSpec.OrderedIdentifiers"/> is on (round fifteen of the
/// fuzzer, ruling F5). A fill of exactly 16 bytes, which is how both implementations draw an incarnation identifier
/// (<c>IncarnationId.NewRandom</c>, I-1), is answered with the world's counter in its first 8 bytes, big-endian, then 8
/// bytes of the instance's own source, so such values order across the whole world as they were drawn: rising, or
/// falling where <see cref="WorldSpec.OrderedIncarnationsFall"/> is set (the counter's complement). Never all zero.
/// Fills of any other size pass through. The product also draws a password salt of 16 bytes, which takes such a value
/// too; nothing reads its order.
/// </summary>
public sealed class WorldOrderedRandomSource : IRandomSource
{
    private readonly IRandomSource _inner;
    private readonly WorldIdentifierCounter _counter;
    private readonly bool _falling;

    public WorldOrderedRandomSource(IRandomSource inner, WorldIdentifierCounter counter, bool falling)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(counter);
        _inner = inner;
        _counter = counter;
        _falling = falling;
    }

    public void Fill(Span<byte> destination)
    {
        if (destination.Length != 16)
        {
            _inner.Fill(destination);
            return;
        }

        var count = _counter.Next();
        BinaryPrimitives.WriteUInt64BigEndian(destination, _falling ? ~count : count);
        _inner.Fill(destination[8..]);
    }
}
