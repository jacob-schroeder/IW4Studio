using System.Buffers.Binary;
using System.IO.Compression;
using IW4.Game.Database;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using IW4.Loaders.IO;
using IW4.Runtime.Diagnostics;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class FastFileBoundaryTests
{
    private const int PageSize = 65536;

    [Theory]
    [InlineData(true, 17)]
    [InlineData(false, 0)]
    public void Target_input_preserves_header_and_decoded_bytes_across_short_reads(bool seekable, int prefix)
    {
        var payload = new byte[3 * PageSize + 37];
        BinaryPrimitives.WriteUInt32BigEndian(payload, (uint)(payload.Length - XFile.SerializedSize));
        new Random(836).NextBytes(payload.AsSpan(PageSize, 2 * PageSize));
        byte[] file = Package(payload);
        var stream = new ChunkedFastFileStream([.. new byte[prefix], .. file], seekable);
        using var handle = new SysFileSystem().Sys_OpenFile(stream, prefix);
        var context = new DbLoadContext();
        var state = new DbZoneLoader().DB_InitLoadXFile(new DbFile(handle.File, "target"), handle, context);

        Assert.Equal(file.Length, state.Header.SourceFileLength);
        Assert.Equal(file[..state.Header.PackedStreamOffset], state.Header.SerializedHeaderBytes.ToArray());
        Assert.Equal(payload, state.ZoneBytes.GetValueOrDefault().ToArray());
        Assert.Equal(XFile.SerializedSize, state.XFileDataOffset);
        Assert.Empty(context.Diagnostics.Warnings);
        if (seekable) Assert.InRange(stream.LargestRequest, 1, PageSize);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5551)]
    [InlineData(5552)]
    [InlineData(5553)]
    [InlineData(PageSize - 1)]
    [InlineData(PageSize)]
    [InlineData(PageSize + 1)]
    [InlineData(4 * PageSize + 37)]
    public void Packed_pages_preserve_bytes_at_checksum_and_frame_boundaries(int length)
    {
        var payload = new byte[length];
        for (int index = 0; index < length; index++)
            payload[index] = (byte)(index % 251 + index / PageSize);

        byte[] file = Package(payload);
        var cursor = new FastFileCursor(file);
        DbHeader header = new DbHeaderReader().Read(cursor, new DbLoadContext());
        Assert.Equal((uint)(file.Length - 2), header.FileSize);
        Assert.Equal(new byte[] { 0, 1, 0, 1 }, file[^4..]);

        var diagnostics = new LoadDiagnostics();
        Assert.Equal(payload, new DbPackedStreamReader().ReadZone(cursor, header.FileSize, diagnostics));
        Assert.Empty(diagnostics.Warnings);
        Assert.Equal(0, cursor.Remaining);
    }

    [Fact]
    public void Incompressible_page_uses_raw_zero_length_word_then_resumes_compression()
    {
        var payload = new byte[PageSize + 128];
        new Random(8241).NextBytes(payload.AsSpan(0, PageSize));
        byte[] file = Package(payload, doubleTerminator: false);
        var cursor = new FastFileCursor(file);
        DbHeader header = new DbHeaderReader().Read(cursor, new DbLoadContext());

        Assert.Equal((uint)file.Length, header.FileSize);
        Assert.Equal(0, cursor.PeekUInt16());
        Assert.True(file.AsSpan(cursor.Offset + 2, PageSize).SequenceEqual(payload.AsSpan(0, PageSize)));
        int next = cursor.Offset + 2 + PageSize;
        Assert.InRange((int)BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(next)), 5, 127);
        var diagnostics = new LoadDiagnostics();
        Assert.Equal(payload, new DbPackedStreamReader().ReadZone(cursor, header.FileSize, diagnostics));
        Assert.Empty(diagnostics.Warnings);
        Assert.Equal(0, cursor.Remaining);
    }

    [Fact]
    public void Bad_adler_trailer_warns_but_preserves_decoded_data()
    {
        byte[] payload = [1, 2, 3, 4, 5];
        byte[] file = Package(payload);
        var cursor = new FastFileCursor(file);
        DbHeader header = new DbHeaderReader().Read(cursor, new DbLoadContext());
        int trailerEnd = cursor.Offset + 2 + cursor.PeekUInt16();
        file[trailerEnd - 1] ^= 1;
        var diagnostics = new LoadDiagnostics();
        Assert.Equal(payload, new DbPackedStreamReader().ReadZone(cursor, header.FileSize, diagnostics));
        Assert.Contains("Adler-32", Assert.Single(diagnostics.Warnings));
    }

    [Fact]
    public void Reader_rejects_one_extra_byte_of_inflated_data_in_a_single_frame()
    {
        // Use the framework encoder directly so the production packager cannot split this into two pages.
        using var output = new MemoryStream();
        using (var writer = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
            writer.Write(new byte[PageSize + 1]);
        byte[] frame = output.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(frame, checked((ushort)(frame.Length - 2)));
        var error = Assert.Throws<InvalidDataException>(() =>
            new DbPackedStreamReader().ReadZone(new FastFileCursor(frame), (uint)frame.Length, new LoadDiagnostics()));
        Assert.Contains("0x10000", error.Message);
    }

    [Theory]
    [InlineData("00")]
    [InlineData("00000001")]
    [InlineData("0009010203")]
    [InlineData("0004010203040001")]
    public void Truncated_frames_are_rejected(string hex)
    {
        var bytes = Convert.FromHexString(hex);
        Assert.Throws<InvalidDataException>(() =>
            new DbPackedStreamReader().ReadZone(new FastFileCursor(bytes), (uint)bytes.Length, new LoadDiagnostics()));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    [InlineData(3, 3)]
    [InlineData(0x8000, 0x8000)]
    public void Greenfield_header_requires_one_selected_supported_language_in_the_mask(int mask, int selected)
    {
        var result = new FastFilePackager().PackageGreenfield(ReadOnlyMemory<byte>.Empty, (uint)mask, (uint)selected);
        Assert.False(result.Succeeded);
        Assert.True(result.Bytes.GetValueOrDefault().IsEmpty);
        Assert.Equal("package.greenfieldHeader", Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void Cursor_preserves_wire_bytes_and_positions_on_failed_reads()
    {
        byte[] bytes = [0x12, 0x34, 0xE9, 0, 0xFE, 0xDC];
        var start = new XBlockAddress(XFileBlockType.LARGE, 24);
        var cursor = new FastFileCursor(bytes, start, 100);
        Assert.Equal(0x1234, cursor.PeekUInt16());
        Assert.Equal(0, cursor.Offset);
        Assert.Equal(0x1234, cursor.ReadUInt16());
        Assert.Equal("\u00E9", cursor.ReadCString(out var wire));
        Assert.Equal(new byte[] { 0xE9, 0 }, wire.ToArray());
        Assert.Equal(start.Add(4), cursor.AddressAt(cursor.Offset));
        Assert.Equal(104, cursor.DecodedTapeOffsetAt(cursor.Offset));
        Assert.Throws<EndOfStreamException>(() => cursor.ReadUInt32());
        Assert.Throws<EndOfStreamException>(() => cursor.ReadCString());
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.CopyBytes(1, int.MaxValue));
        Assert.Equal(4, cursor.Offset);
        Assert.Equal(0xFEDC, cursor.ReadUInt16());
    }

    [Fact]
    public void Packed_addresses_retain_block_and_offset_without_colliding_with_sentinels()
    {
        foreach (int block in Enumerable.Range(0, XFile.BlockCount))
        foreach (int offset in new[] { 0, 1, 65535, 65536, 0x0FFFFFFE })
        {
            var address = new XBlockAddress((XFileBlockType)block, offset);
            int encoded = XPointerCodec.Encode(address);
            Assert.Equal((block << 28) | (offset + 1), encoded);
            Assert.Equal(address, XPointerCodec.Decode(encoded));
            var pointer = XPointerReference.FromRaw(encoded, XPointerResolutionMode.AliasCell, address);
            Assert.False(pointer.ConsumesSource);
            Assert.Equal(address, pointer.PackedAddress);
            Assert.Equal(pointer, pointer.AsPointer<byte>().Untyped);
        }
    }

    [Theory]
    [InlineData(0, PointerType.Null, false)]
    [InlineData(-1, PointerType.Inline, true)]
    [InlineData(-2, PointerType.Insert, true)]
    [InlineData(0x70000001, PointerType.Offset, false)]
    public void Pointer_sentinels_and_out_of_range_blocks_have_no_packed_address(
        int raw, PointerType kind, bool consumesSource)
    {
        var pointer = XPointerReference.FromRaw(raw);
        Assert.Equal(kind, pointer.Type);
        Assert.Equal(consumesSource, pointer.ConsumesSource);
        Assert.Null(pointer.PackedAddress);
        Assert.Throws<InvalidDataException>(() => XPointerCodec.Decode(raw));
    }

    private static byte[] Package(byte[] decoded, bool doubleTerminator = true)
    {
        var result = new FastFilePackager().PackageGreenfield(decoded, 1, 1,
            policy: new FastFilePackagingPolicy(EmitDoubleTerminator: doubleTerminator));
        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Errors));
        return result.Bytes!.Value.ToArray();
    }
}
