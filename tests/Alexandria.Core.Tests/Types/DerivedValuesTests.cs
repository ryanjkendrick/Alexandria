using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Alexandria.Core;

namespace Alexandria.Core.Tests.Types;

public class DerivedValuesTests
{
    [Fact]
    public void A_derived_identifier_is_a_version_8_uuid_of_the_first_122_bits_of_the_hash()
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("label:operations"));
        var id = DerivedIdentifier.FromSha256(hash);
        var hashBits = BinaryPrimitives.ReadUInt128BigEndian(hash.AsSpan(0, 16));
        Span<byte> bytes = stackalloc byte[16];
        id.Value.TryWriteBytes(bytes, bigEndian: true, out _);
        var uuid = BinaryPrimitives.ReadUInt128BigEndian(bytes);

        Assert.Equal(8, id.Value.Version);
        Assert.Equal((UInt128)0x8, (uuid >> 76) & 0xF);
        Assert.Equal((UInt128)0x2, (uuid >> 62) & 0x3);
        Assert.Equal(hashBits >> 80, uuid >> 80);                              // hash bits 0-47
        Assert.Equal((hashBits >> 68) & 0xFFF, (uuid >> 64) & 0xFFF);         // hash bits 48-59
        Assert.Equal((hashBits >> 6) & ((UInt128.One << 62) - 1), uuid & ((UInt128.One << 62) - 1));
    }

    [Fact]
    public void A_derived_identifier_depends_only_on_its_inputs()
    {
        var inputs = Encoding.UTF8.GetBytes("project:1|principal:2");

        Assert.Equal(DerivedIdentifier.Of(inputs), DerivedIdentifier.Of(inputs.ToArray()));
        Assert.Equal(DerivedIdentifier.Of(inputs), DerivedIdentifier.FromSha256(SHA256.HashData(inputs)));
        Assert.NotEqual(DerivedIdentifier.Of(inputs), DerivedIdentifier.Of(Encoding.UTF8.GetBytes("project:1|principal:3")));
        Assert.Throws<ArgumentException>(() => DerivedIdentifier.FromSha256(new byte[31]));
    }

    [Fact]
    public void A_derived_identifier_ignores_the_last_134_bits_of_the_hash()
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("x"));
        var altered = hash.ToArray();
        altered[15] ^= 0x3F;
        altered[31] ^= 0xFF;

        Assert.Equal(DerivedIdentifier.FromSha256(hash), DerivedIdentifier.FromSha256(altered));
        altered[15] ^= 0x40;
        Assert.NotEqual(DerivedIdentifier.FromSha256(hash), DerivedIdentifier.FromSha256(altered));
    }

    [Fact]
    public void The_empty_output_hash_is_the_hash_of_nothing_and_means_no_chunks()
    {
        // This pins the output-hash encoding: an empty chunk list hashes as zero bytes (ruling Q12).
        // If P0-15's encoding frames an empty list in any way, this constant and that encoding disagree.
        Assert.Equal(ContentHash.FromBytes(SHA256.HashData([])), GenerationOutput.EmptyOutputHash);
        Assert.False(GenerationOutput.HasChunks(GenerationOutput.EmptyOutputHash));
        Assert.True(GenerationOutput.HasChunks(ContentHash.FromBytes(SHA256.HashData([1]))));
    }

    [Fact]
    public void A_discarded_set_names_a_discarding_step_of_D4_and_a_rejection_its_reason()
    {
        Assert.Equal(5, ChangeDisposition.Discarded(5).DiscardStep);
        Assert.Throws<ArgumentOutOfRangeException>(() => ChangeDisposition.Discarded(6));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChangeDisposition.Discarded(1));
        Assert.Throws<ArgumentException>(() => new ChangeDisposition(DispositionKind.Discarded));
        Assert.Throws<ArgumentException>(() => new ChangeDisposition(DispositionKind.Applied, discardStep: 3));
        Assert.Throws<ArgumentException>(() => new ChangeDisposition(DispositionKind.Rejected));
        Assert.Throws<ArgumentException>(() =>
            new ChangeDisposition(DispositionKind.NoOpStub, rejection: RejectionReason.Fault));
        Assert.Equal(RejectionReason.CoordinatesReused, ChangeDisposition.Rejected(RejectionReason.CoordinatesReused).Rejection);
        Assert.Throws<ArgumentException>(() => new ChangeDisposition(DispositionKind.Replayed, discardStep: 5));
        Assert.Equal(DispositionKind.Replayed, ChangeDisposition.Replayed.Kind);
    }
}
