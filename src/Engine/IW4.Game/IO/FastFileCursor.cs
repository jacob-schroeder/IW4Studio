using System.Text;
using IW4.Game.Zone;
using static System.Buffers.Binary.BinaryPrimitives;

namespace IW4.Game.IO;

public sealed class FastFileCursor(ReadOnlyMemory<byte> memory, XBlockAddress? baseAddress = null,
    int? decodedTapeBaseOffset = null)
{
    public int Offset { get; private set; }
    public int Length => memory.Length;
    public int Remaining => Length - Offset;
    public XBlockAddress? BaseAddress { get; } = baseAddress;
    public int? DecodedTapeBaseOffset { get; } = decodedTapeBaseOffset;

    private void Require(int byteCount)
    {
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        if (Offset + byteCount > Length)
            throw new EndOfStreamException($"Tried to read 0x{byteCount:X} byte(s) at 0x{Offset:X}, beyond buffer length 0x{Length:X}.");
    }

    public ReadOnlyMemory<byte> ReadMemory(int length)
    {
        Require(length);
        var chunk = memory.Slice(Offset, length);
        Offset += length;
        return chunk;
    }

    private ReadOnlySpan<byte> Take(int count, bool advance = true)
    {
        Require(count);
        var part = memory.Span.Slice(Offset, count);
        if (advance) Offset += count;
        return part;
    }

    public byte ReadByte() => Take(1)[0];
    public ushort ReadUInt16() => ReadUInt16BigEndian(Take(2));
    public int ReadInt32() => ReadInt32BigEndian(Take(4));
    public uint ReadUInt32() => ReadUInt32BigEndian(Take(4));
    public ulong ReadUInt64() => ReadUInt64BigEndian(Take(8));
    internal float ReadSingle() => ReadSingleBigEndian(Take(4));
    public ushort PeekUInt16() => ReadUInt16BigEndian(Take(2, false));

    public byte[] ReadBytes(int length) => ReadMemory(length).ToArray();
    public string ReadFixedString(int length)
    {
        var text = Encoding.Latin1.GetString(Take(length, false));
        Offset += length;
        return text;
    }
    public string ReadCString() => ReadCString(out _);

    public string ReadCString(out ReadOnlyMemory<byte> serializedBytes)
    {
        var tail = memory.Span[Offset..];
        int count = tail.IndexOf((byte)0);
        if (count == -1)
            throw new EndOfStreamException($"CString at 0x{Offset:X} has no terminator before buffer length 0x{Length:X}.");
        serializedBytes = memory.Slice(Offset, count + 1);
        var text = Encoding.Latin1.GetString(serializedBytes.Span[..^1]);
        Offset = checked(Offset + serializedBytes.Length);
        return text;
    }

    public void Skip(int length)
    {
        Require(length);
        Offset += length;
    }

    public void Align(int alignment)
    {
        if (alignment < 1) throw new ArgumentOutOfRangeException(nameof(alignment));
        int units = (Offset + alignment - 1) / alignment;
        Skip(units * alignment - Offset);
    }

    private ReadOnlyMemory<byte> Window(int offset, int length)
    {
        if (length < 0 || (uint)offset > (uint)Length || length > Length - offset)
            throw new ArgumentOutOfRangeException(nameof(offset));
        return memory.Slice(offset, length);
    }

    public byte[] CopyBytes(int offset, int length) => Window(offset, length).ToArray();

    // Slices share the underlying bytes. Their local offset starts at zero while tape and block addresses advance.
    internal FastFileCursor Slice(int offset, int length) =>
        new(Window(offset, length), BaseAddress?.Add(offset), checked(DecodedTapeBaseOffset + offset));

    public XBlockAddress? AddressAt(int offset)
    {
        Window(offset, 0);
        return BaseAddress?.Add(offset);
    }

    public int? DecodedTapeOffsetAt(int offset)
    {
        Window(offset, 0);
        return checked(DecodedTapeBaseOffset + offset);
    }
}
