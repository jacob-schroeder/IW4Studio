using System.Buffers.Binary;
using System.Security.Cryptography;
using IW4.Game.Assets.RawFile;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using IW4.Studio.Documents;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class StreamedSaveTests
{
    private const int Page = 65536;

    private static ZoneLinkResult Link(byte[] payload)
    {
        var raw = new RawFileAsset { Name = "payload.bin", Len = payload.Length - 1, Buffer = payload };
        var pool = new LinkAssetPool([new LinkAssetProviderSource(raw)]);
        var root = new LinkRoot("row", raw.SerializedAssetType, LinkRootIntent.Owned,
            AssetKey.FromDefinition(raw), raw.Name, null);
        var link = new ZoneLinker().Link(new ZoneLinkRequest(pool, [root], 1, 1, []));
        Assert.True(link.Succeeded, string.Join(Environment.NewLine, link.Errors));
        return link;
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("edited")]
    [InlineData("replaced")]
    [InlineData("truncated")]
    [InlineData("missing")]
    public void Streamed_pages_reuse_only_matching_original_frames(string scenario)
    {
        byte[] payload = new byte[4 * Page + 29];
        var packager = new FastFilePackager();
        var decoded = Link(payload).DecodedBytes!.Value;
        byte[] packed = packager.PackageGreenfield(decoded, 1, 1).Bytes!.Value.ToArray();
        using var canonicalSession = new DbLoadSession();
        var initial = canonicalSession.DB_LoadXZone(packed, packed.Length, "initial.ff", XZoneFlags.DB_ZONE_GAME);
        int start = initial.Header.PackedStreamOffset;
        int second = start + 2 + BinaryPrimitives.ReadUInt16BigEndian(packed.AsSpan(start));
        int third = second + 2 + BinaryPrimitives.ReadUInt16BigEndian(packed.AsSpan(second));
        // A raw frame for an all-zero page has a distinct representation from
        // the encoder's compressed output. Exact equality proves reuse.
        byte[] original = [.. packed[..second], 0, 0, .. decoded.Span.Slice(Page, Page), .. packed[third..]];
        BinaryPrimitives.WriteUInt32BigEndian(original.AsSpan(start - 8), (uint)original.Length - 2);
        BinaryPrimitives.WriteUInt32BigEndian(original.AsSpan(start - 4), (uint)original.Length - 2);
        using var session = new DbLoadSession();
        var zone = session.DB_LoadXZone(original, original.Length, "source.ff", XZoneFlags.DB_ZONE_GAME);
        var metadata = DbHeaderAuthoringMetadata.FromHeader(zone.Header);
        if (scenario == "edited") payload[Page + 31] = 42;
        if (scenario == "replaced") original[second + 2] ^= 255;
        using var source = scenario == "missing" ? null :
            new MemoryStream(original, 0, scenario == "truncated" ? second + 10 : original.Length);
        var linked = Link(payload);
        using var output = new MemoryStream();
        packager.WriteLinkedZone(output, linked, metadata, zone, source);
        byte[] expected = scenario == "unchanged" ? original :
            packager.PackageGreenfield(linked.DecodedBytes!.Value, 1, 1, headerMetadata: metadata).Bytes!.Value.ToArray();
        Assert.Equal(expected, output.ToArray());
        using var verify = new DbLoadSession();
        var reopened = verify.DB_LoadXZone(output.ToArray(), (int)output.Length, "saved.ff", XZoneFlags.DB_ZONE_GAME);
        Assert.True(linked.DecodedBytes!.Value.Span.SequenceEqual(reopened.ZoneBytes));
    }

    [Fact]
    public void Streamed_save_reencodes_a_frame_with_a_bad_checksum_even_if_its_bytes_are_unchanged()
    {
        var packager = new FastFilePackager();
        var link = Link(new byte[3 * Page]);
        byte[] valid = packager.PackageGreenfield(link.DecodedBytes!.Value, 1, 1).Bytes!.Value.ToArray();
        byte[] damaged = valid.ToArray();
        damaged[^5] ^= 1; // Final checksum byte before the two terminator words.
        using var session = new DbLoadSession();
        var zone = session.DB_LoadXZone(damaged, damaged.Length, "damaged.ff", XZoneFlags.DB_ZONE_GAME);
        Assert.Contains(zone.Warnings, message => message.Contains("Adler-32 mismatch"));
        using var source = new MemoryStream(damaged);
        using var output = new MemoryStream();
        packager.WriteLinkedZone(output, link, DbHeaderAuthoringMetadata.FromHeader(zone.Header), zone, source);
        Assert.Equal(valid, output.ToArray());
    }

    [Fact]
    public void Staging_removes_partial_writes_and_hashes_the_final_header()
    {
        var storage = new TransactionalSaveFileSystem();
        var directory = storage.CreateTemporarySiblingDirectory(Path.Combine(Path.GetTempPath(), "staged.ff"));
        try
        {
            Assert.Throws<OperationCanceledException>(() => storage.WriteTemporaryFile(directory, "staged.ff", stream =>
            {
                stream.Write([0, 1]);
                throw new OperationCanceledException();
            }));
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
            var link = Link(new byte[2 * Page]);
            using var file = storage.WriteTemporaryFile(directory, "staged.ff", stream =>
                new FastFilePackager().WriteLinkedZone(stream, link, DbHeaderAuthoringMetadata.Canonical, null, null));
            byte[] staged = File.ReadAllBytes(file.Path);
            Assert.Equal(staged.Length, file.Length);
            Assert.Equal(SHA256.HashData(staged), file.ContentSha256.ToArray());
            storage.RollbackFile(file);
        }
        finally
        {
            storage.DeleteTemporaryDirectory(directory);
        }
    }
}
