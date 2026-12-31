using System.Buffers;
using System.Text;
using IW4.Game.Zone;
using static System.Buffers.Binary.BinaryPrimitives;

namespace IW4.Game.IO;

public sealed class FastFileCursor(ReadOnlyMemory<byte> memory, XBlockAddress? baseAddress = null,
    int? decodedTapeBaseOffset = null)
{
    public int Offset { get; private set; }
    public int Length { get; } = memory.Length;
    public int Remaining => Length - Offset;
    public XBlockAddress? BaseAddress { get; } = baseAddress;
    public int? DecodedTapeBaseOffset { get; } = decodedTapeBaseOffset;

    // The window starts at the requested offset and lasts until the next request.
    // Owned reads (for example a parent array of pointers) must survive advancing.
    private readonly Func<int, int, ReadOnlyMemory<byte>>? readWindow;

    internal FastFileCursor(int length, Func<int, int, ReadOnlyMemory<byte>> readWindow,
        int? decodedTapeBaseOffset = null) : this(default, decodedTapeBaseOffset: decodedTapeBaseOffset)
    {
        Length = length;
        this.readWindow = readWindow;
    }

    private void Require(int byteCount)
    {
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        if (byteCount > Remaining)
            throw new EndOfStreamException($"Tried to read 0x{byteCount:X} byte(s) at 0x{Offset:X}, beyond buffer length 0x{Length:X}.");
    }

    public ReadOnlyMemory<byte> ReadMemory(int length)
    {
        var bytes = ReadBorrowedMemory(length);
        return readWindow == null ? bytes : bytes.ToArray();
    }

    // A streaming window can be reused by the next read, including a skip.
    internal ReadOnlyMemory<byte> ReadBorrowedMemory(int length)
    {
        Require(length);
        var chunk = readWindow == null ? memory.Slice(Offset, length) : Borrow(Offset, length);
        Offset += length;
        return chunk;
    }

    private ReadOnlySpan<byte> Take(int count, bool advance = true)
    {
        Require(count);
        var part = readWindow == null ? memory.Span.Slice(Offset, count) : Borrow(Offset, count).Span;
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

    internal ReadOnlySpan<byte> ReadSpan(int length) => Take(length);
    public byte[] ReadBytes(int length) => Take(length).ToArray();
    public string ReadFixedString(int length)
    {
        var text = Encoding.Latin1.GetString(Take(length, false));
        Offset += length;
        return text;
    }
    public string ReadCString() => ReadBorrowedCString(out _);

    public string ReadCString(out ReadOnlyMemory<byte> serializedBytes)
    {
        var text = ReadBorrowedCString(out serializedBytes);
        if (readWindow != null) serializedBytes = serializedBytes.ToArray();
        return text;
    }

    internal string ReadBorrowedCString(out ReadOnlyMemory<byte> serializedBytes)
    {
        serializedBytes = CStringBytes();
        var text = Encoding.Latin1.GetString(serializedBytes.Span[..^1]);
        Offset = checked(Offset + serializedBytes.Length);
        return text;
    }

    private ReadOnlyMemory<byte> CStringBytes()
    {
        ArrayBufferWriter<byte>? parts = null;
        for (int start = Offset; start < Length;)
        {
            var tail = readWindow == null ? memory[start..] : readWindow(start, 1);
            if (tail.Length > Length - start) tail = tail[..(Length - start)];
            int end = tail.Span.IndexOf((byte)0);
            if (end >= 0)
            {
                var bytes = tail[..(end + 1)];
                if (parts == null) return bytes;
                parts.Write(bytes.Span);
                return parts.WrittenMemory;
            }
            if (readWindow == null || tail.IsEmpty) break;
            parts ??= new();
            parts.Write(tail.Span);
            start += tail.Length;
        }
        throw new EndOfStreamException($"CString at 0x{Offset:X} has no terminator before buffer length 0x{Length:X}.");
    }

    public void Skip(int length)
    {
        Require(length);
        // Index skipped frames too, including the last leaf in the zone.
        if (length > 0) readWindow?.Invoke(Offset + length - 1, 1);
        Offset += length;
    }

    public void Align(int alignment)
    {
        if (alignment < 1) throw new ArgumentOutOfRangeException(nameof(alignment));
        int units = (Offset + alignment - 1) / alignment;
        Skip(units * alignment - Offset);
    }

    private ReadOnlyMemory<byte> Borrow(int offset, int length)
    {
        if (length < 0 || (uint)offset > (uint)Length || length > Length - offset)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (readWindow == null) return memory.Slice(offset, length);
        return length == 0 ? default : readWindow(offset, length)[..length];
    }

    private ReadOnlyMemory<byte> Window(int offset, int length) =>
        readWindow == null ? memory.Slice(offset, length) : CopyBytes(offset, length);

    public byte[] CopyBytes(int offset, int length) => Borrow(offset, length).ToArray();

    // Slices start at zero while tape and block addresses advance.
    internal FastFileCursor Slice(int offset, int length) =>
        new(Window(offset, length), BaseAddress?.Add(offset), checked(DecodedTapeBaseOffset + offset));

    public XBlockAddress? AddressAt(int offset)
    {
        Borrow(offset, 0);
        return BaseAddress?.Add(offset);
    }

    public int? DecodedTapeOffsetAt(int offset)
    {
        Borrow(offset, 0);
        return checked(DecodedTapeBaseOffset + offset);
    }
}
