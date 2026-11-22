using System.Text;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// The engine's only source of chance: SplitMix64 from a seed, the same on every platform. Seeds
/// for separate purposes are derived from the world's seed and a name, never from
/// <see cref="string.GetHashCode()"/>, which differs between processes.
/// </summary>
public sealed class SeededRandom : IRandomSource
{
    private readonly Lock _gate = new();
    private ulong _state;

    public SeededRandom(ulong seed) => _state = seed;

    public ulong NextUInt64()
    {
        lock (_gate)
        {
            _state += 0x9E3779B97F4A7C15UL;
            return Mix(_state);
        }
    }

    /// <summary>A number from 0 up to, not including, <paramref name="count"/>.</summary>
    public int Next(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        return (int)(((UInt128)NextUInt64() * (ulong)count) >> 64);
    }

    public void Fill(Span<byte> destination)
    {
        for (var i = 0; i < destination.Length; i += 8)
        {
            var value = NextUInt64();
            for (var j = 0; j < 8 && i + j < destination.Length; j++)
            {
                destination[i + j] = (byte)(value >> (8 * j));
            }
        }
    }

    /// <summary>A random identifier with the version 4 bits set, never the empty one.</summary>
    public Guid NextGuid()
    {
        Span<byte> bytes = stackalloc byte[16];
        Fill(bytes);
        bytes[6] = (byte)(0x40 | (bytes[6] & 0x0F));
        bytes[8] = (byte)(0x80 | (bytes[8] & 0x3F));
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>The seed for one purpose, derived from a seed and a name and a number.</summary>
    public static ulong Derive(ulong seed, string purpose, long number = 0)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        var hash = 0xCBF29CE484222325UL;
        foreach (var b in Encoding.UTF8.GetBytes(purpose))
        {
            hash = (hash ^ b) * 0x100000001B3UL;
        }

        return Mix(Mix(seed ^ hash) ^ (ulong)number);
    }

    /// <summary>The seed of the repetition after one with this seed (Race).</summary>
    public static ulong Following(ulong seed) => Mix(seed + 0x9E3779B97F4A7C15UL);

    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
