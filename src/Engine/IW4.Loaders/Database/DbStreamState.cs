using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;
using IW4.Game.IO;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using IW4.Runtime.Database;

namespace IW4.Loaders.Database;

internal readonly record struct StreamBlockFrame(XFileBlockType PreviousBlock, int PushedBlockPosition, long PreviousTempEpoch);
internal readonly record struct CStringMaterializationHandle(long Occurrence);

public sealed class DbStreamState : IXZoneRuntimeMemory
{
    // A TEMP pop rewinds Position but leaves every byte up to Length addressable.
    sealed class Block(XZoneMemoryBlock memory)
    {
        public XZoneMemoryBlock Memory { get; } = memory;
        public int Position, Length, Pending;

        public Span<byte> Reserve(int offset, int size) => Memory.Sparse is { } sparse
            ? sparse.Reserve(offset, size) : Memory.Data.AsSpan(offset, size);

        public ReadOnlySpan<byte> View(int offset, int size) => Memory.Sparse is { } sparse
            ? sparse.View(offset, size, Length) : Memory.Data.AsSpan(offset, Length - offset);

        public int TakeAlignment(int minimum = 0)
        {
            int result = Math.Max(minimum, Pending);
            Pending = 0;
            return result;
        }
    }

    Block[] blocks = [];
    int[] sizes = [];
    readonly Stack<StreamBlockFrame> saved = new();
    Block Current => blocks[(int)CurrentBlock];

    internal ZoneObjectCaptureBridge? CaptureBridge { get; set; }
    internal bool ShareBlockPayloads { get; set; }
    internal DependencyPayloadSource? Dependency { get; set; }
    public XZoneMemory? ZoneMemory { get; private set; }
    public bool IsReleased => ZoneMemory is { IsReleased: true };
    public XFileBlockType CurrentBlock { get; private set; } = XFileBlockType.TEMP;
    public IReadOnlyList<int> BlockSizes => sizes;
    public XBlockAddress CurrentAddress => GetAddress(CurrentBlock);

    // Bind each canonical XFile block to the allocation owned by this zone.
    public void DB_InitStreams(XZoneMemory zoneMemory)
    {
        ArgumentNullException.ThrowIfNull(zoneMemory);
        var memory = zoneMemory.Blocks;
        if (memory.Count != XZoneMemory.BlockCount)
            throw new InvalidDataException($"XZoneMemory has {memory.Count} block(s); PS3 DB streams require {XZoneMemory.BlockCount}.");

        ZoneMemory = zoneMemory;
        blocks = new Block[memory.Count];
        sizes = new int[memory.Count];
        for (int i = 0; i < memory.Count; ++i)
        {
            var part = memory[i];
            if (part.Type != (XFileBlockType)i)
                throw new InvalidDataException($"XZoneMemory block {i} is {part.Type}; DB streams require canonical XFile block order.");
            sizes[i] = checked((int)part.Size);
            blocks[i] = new(part);
        }
        saved.Clear();
        CurrentBlock = XFileBlockType.TEMP;
    }

    // Callers must retire providers and runtime side records before releasing their stream views.
    public void ReleaseZoneMemory(XZoneMemory zoneMemory)
    {
        ArgumentNullException.ThrowIfNull(zoneMemory);
        if (!ReferenceEquals(zoneMemory, ZoneMemory))
            throw new InvalidOperationException("DB stream state is not bound to the supplied XZoneMemory.");
        if (!zoneMemory.IsReleased)
        {
            saved.Clear();
            sizes = [];
            blocks = [];
            zoneMemory.Release();
        }
    }

    Block Lookup(XFileBlockType block) =>
        unchecked((uint)block) < (uint)blocks.Length ? blocks[(int)block]
            : throw new ArgumentOutOfRangeException(nameof(block), block, "Invalid XFile block.");

    public void Push(XFileBlockType block)
    {
        saved.Push(new(CurrentBlock, GetPosition(block), CaptureBridge?.CurrentTempEpoch ?? 1));
        CaptureBridge?.Push(block);
        CurrentBlock = block;
    }

    public void Pop()
    {
        if (!saved.TryPop(out var prior))
            throw new InvalidOperationException("DB stream block stack underflow.");
        if (CurrentBlock == XFileBlockType.TEMP)
        {
            Current.Position = prior.PushedBlockPosition;
            CaptureBridge?.Pop(CurrentBlock, prior.PreviousTempEpoch);
        }
        CurrentBlock = prior.PreviousBlock;
    }

    public XBlockAddress GetAddress(XFileBlockType block) => new(block, GetPosition(block));
    public int GetPosition(XFileBlockType block) => Lookup(block).Position;
    public int GetMaterializedLength(XFileBlockType block) => Lookup(block).Length;
    public byte[] GetBytes(XFileBlockType block)
    {
        var part = Lookup(block);
        return part.Memory.Data.AsSpan(0, part.Length).ToArray();
    }

    void CheckLimit(XFileBlockType block, int length)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        int limit = sizes[(int)block];
        if (length > limit)
            throw new InvalidOperationException($"Block stream {block} exceeded declared XFile block size: requested length 0x{length:X}, declared length 0x{limit:X}.");
    }

    void Move(XFileBlockType type, Block part, int position)
    {
        part.Position = position;
        CheckLimit(type, position);
        part.Length = Math.Max(position, part.Length);
    }

    public void Advance(int byteCount)
    {
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        Move(CurrentBlock, Current, checked(Current.Position + byteCount));
    }

    static int RoundUp(int offset, int unit) => checked((offset + unit - 1) / unit * unit);

    public void AlignCurrent(int alignment)
    {
        if (alignment < 1) throw new ArgumentOutOfRangeException(nameof(alignment));
        int aligned = RoundUp(Current.Position, alignment);
        Current.Pending = Math.Max(alignment, Current.Pending);
        Move(CurrentBlock, Current, aligned);
    }

    public XBlockAddress AllocateCurrent(int alignment)
    {
        AlignCurrent(alignment);
        return CurrentAddress;
    }

    // Ordinary payloads allocate their insert cell here. XAsset provider cells belong to
    // BeginProviderRegistration.
    public XBlockAddress AllocateInsertPointerCell()
    {
        const XFileBlockType large = XFileBlockType.LARGE;
        var part = Lookup(large);
        int at = RoundUp(part.Position, 4);
        Move(large, part, at);
        XBlockAddress cell = new(large, at);
        WriteInt32(cell, 0);
        Move(large, part, checked(at + 4));
        CaptureBridge?.RecordDestination(4, cell, part.TakeAlignment(4), ZoneMaterializationKind.InsertCell);
        CaptureBridge?.RecordInsertPointerCell(cell);
        return cell;
    }

    public byte[] Load(FastFileCursor cursor, int byteCount)
    {
        Transfer(cursor, byteCount, true, out _, out var array);
        return array!;
    }

    public byte[] Load(FastFileCursor cursor, int byteCount, out XBlockAddress address)
    {
        address = CurrentAddress;
        return Load(cursor, byteCount);
    }

    public ReadOnlyMemory<byte> LoadMemory(FastFileCursor cursor, int byteCount, out XBlockAddress address) =>
        Transfer(cursor, byteCount, false, out address, out _);

    // Consume these bytes before advancing the source. The writable block copy
    // can be patched independently of the serialized fields being decoded.
    internal ReadOnlyMemory<byte> LoadBorrowed(FastFileCursor cursor, int byteCount, out XBlockAddress address) =>
        Transfer(cursor, byteCount, false, out address, out _, borrow: true);

    // Only for leaf data that is never patched. TEMP is reused and RUNTIME can change
    // after registration. Captured zones already retain the original serialized bytes.
    internal ReadOnlyMemory<byte> LoadPayload(FastFileCursor cursor, int byteCount, bool retain = true)
    {
        // A range descriptor costs more than a small inline field. Keep those in the
        // header buffer and index bulk data only, without advancing a second cursor.
        int start = cursor.Offset;
        if (byteCount >= 1024 && cursor.DecodedTapeOffsetAt(start) is int offset)
        {
            if (Current.Memory.Sparse is { } sparse)
            {
                var destination = CurrentAddress;
                // A target already owns the decoded tape. A dependency keeps a file range.
                ReadOnlyMemory<byte> payload;
                if (Dependency is { } sourceFile)
                {
                    payload = sourceFile.Payload(offset, byteCount);
                    cursor.Skip(byteCount);
                }
                else
                {
                    payload = cursor.ReadMemory(byteCount);
                }
                Advance(byteCount);
                sparse.Defer(destination.Offset, payload);
                CaptureBridge?.RecordLoad(cursor, start, byteCount, destination, Current.TakeAlignment(),
                    ZoneMaterializationKind.StreamCopy);
                return payload;
            }
            if (CurrentBlock == XFileBlockType.TEMP && Dependency is { } dependency)
            {
                // Shader programs also occupy a temporary staging range until the next pop.
                LoadBorrowed(cursor, byteCount, out _);
                return dependency.Payload(offset, byteCount);
            }
        }
        var source = LoadMemory(cursor, byteCount, out var address);
        return retain ? RetainPayload(source, address) : source;
    }

    private ReadOnlyMemory<byte> RetainPayload(ReadOnlyMemory<byte> source, XBlockAddress address)
    {
        if (source.IsEmpty) return ReadOnlyMemory<byte>.Empty;
        // Streaming cursors already detach small reads from their reusable frame.
        if (Dependency != null || CaptureBridge != null || address.BlockType is XFileBlockType.RUNTIME or XFileBlockType.VIRTUAL)
            return source;
        if (ShareBlockPayloads && address.BlockType is XFileBlockType.LARGE or XFileBlockType.PHYSICAL)
            return Lookup(address.BlockType).Memory.Data.AsMemory(address.Offset, source.Length);
        return source.ToArray();
    }

    internal static IReadOnlyList<byte> ReadOnlyBytes(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.IsEmpty) return [];
        if (DependencyPayload.From(bytes) is { } payload) return payload;
        return MemoryMarshal.TryGetArray(bytes, out var segment)
            ? new ReadOnlyCollection<byte>(segment)
            : Array.AsReadOnly(bytes.ToArray());
    }

    ReadOnlyMemory<byte> Transfer(FastFileCursor cursor, int byteCount, bool copy,
        out XBlockAddress address, out byte[]? array, bool borrow = false)
    {
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        address = CurrentAddress;
        if (CurrentBlock is XFileBlockType.VIRTUAL or XFileBlockType.RUNTIME)
        {
            array = new byte[byteCount];
            Write(array);
            var kind = CurrentBlock == XFileBlockType.VIRTUAL
                ? ZoneMaterializationKind.VirtualReservation : ZoneMaterializationKind.RuntimeZeroFill;
            CaptureBridge?.RecordDestination(byteCount, address, Current.TakeAlignment(), kind);
            return array;
        }

        int start = cursor.Offset;
        array = copy ? cursor.ReadBytes(byteCount) : null;
        ReadOnlyMemory<byte> payload = array is not null ? array :
            borrow ? cursor.ReadBorrowedMemory(byteCount) : cursor.ReadMemory(byteCount);
        Write(payload.Span);
        CaptureBridge?.RecordLoad(cursor, start, byteCount, address, Current.TakeAlignment(), ZoneMaterializationKind.StreamCopy);
        return payload;
    }

    public string LoadCString(FastFileCursor cursor) => MaterializeString(cursor, cursor.Offset, CurrentAddress, out _);
    public string LoadCString(FastFileCursor cursor, out XBlockAddress address) =>
        LoadCString(cursor, out address, out _);

    internal string LoadCString(FastFileCursor cursor, out XBlockAddress address,
        out CStringMaterializationHandle? captureHandle)
    {
        address = CurrentAddress;
        return MaterializeString(cursor, cursor.Offset, address, out captureHandle);
    }

    string MaterializeString(FastFileCursor cursor, int start, XBlockAddress address, out CStringMaterializationHandle? captureHandle)
    {
        var result = cursor.ReadBorrowedCString(out ReadOnlyMemory<byte> encoded);
        Write(encoded.Span);
        var id = CaptureBridge?.RecordLoad(cursor, start, encoded.Length, address, Current.TakeAlignment(1), ZoneMaterializationKind.CString);
        captureHandle = id.HasValue ? new CStringMaterializationHandle(id.Value) : null;
        return result;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        Block part = Current;
        int next = checked(part.Position + bytes.Length);
        CheckLimit(CurrentBlock, next);
        bytes.CopyTo(part.Reserve(part.Position, bytes.Length));
        part.Position = next;
        part.Length = Math.Max(next, part.Length);
    }

    Span<byte> Reserve(XBlockAddress address, int size)
    {
        var part = Lookup(address.BlockType);
        int next = checked(address.Offset + size);
        CheckLimit(address.BlockType, next);
        ArgumentOutOfRangeException.ThrowIfNegative(address.Offset, "value");
        var result = part.Reserve(address.Offset, size);
        part.Length = Math.Max(next, part.Length);
        return result;
    }

    public void WriteInt32(XBlockAddress address, int value)
    {
        BinaryPrimitives.WriteInt32BigEndian(Reserve(address, 4), value);
        CaptureBridge?.ObservePointerCellWrite(address, value, Current.Pending);
    }

    public void WriteUInt16(XBlockAddress address, ushort value) =>
        BinaryPrimitives.WriteUInt16BigEndian(Reserve(address, 2), value);
    public void WriteUInt64(XBlockAddress address, ulong value) =>
        BinaryPrimitives.WriteUInt64BigEndian(Reserve(address, 8), value);
    public void WriteBytes(XBlockAddress address, ReadOnlySpan<byte> bytes) =>
        bytes.CopyTo(Reserve(address, bytes.Length));

    ReadOnlySpan<byte> View(XBlockAddress address, int size, string? kind = null)
    {
        var part = Lookup(address.BlockType);
        if (address.Offset < 0 || address.Offset > part.Length - size)
            throw new InvalidDataException($"Cannot read {kind ?? $"0x{size:X} byte(s)"} at {address}; block {address.BlockType} has 0x{part.Length:X} materialized byte(s).");
        return part.View(address.Offset, size);
    }

    public int ReadInt32(XBlockAddress address) => BinaryPrimitives.ReadInt32BigEndian(View(address, 4, "int32"));
    public ushort ReadUInt16(XBlockAddress address) => BinaryPrimitives.ReadUInt16BigEndian(View(address, 2, "UInt16"));
    public byte ReadByte(XBlockAddress address) => View(address, 1, "byte")[0];

    public byte[] ReadBytes(XBlockAddress address, int byteCount) => ReadSpan(address, byteCount).ToArray();

    internal ReadOnlySpan<byte> ReadSpan(XBlockAddress address, int byteCount)
    {
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        return View(address, byteCount)[..byteCount];
    }

    public string ReadCString(XBlockAddress address)
    {
        var tail = CStringTail(address);
        int end = tail.IndexOf((byte)0);
        return end >= 0 ? Encoding.Latin1.GetString(tail[..end])
            : throw new InvalidDataException($"Cannot read CString at {address}; no null terminator exists before materialized block data ends at 0x{address.Offset + tail.Length:X}.");
    }

    ReadOnlySpan<byte> CStringTail(XBlockAddress address)
    {
        var tail = View(address, 1, "CString");
        var part = Lookup(address.BlockType);
        int available = part.Length - address.Offset;
        return tail.Length < available && !tail.Contains((byte)0)
            ? part.View(address.Offset, available) : tail;
    }

    public void ValidateMaterializedRange(XBlockAddress address, int byteCount, string targetName, int rawPointer)
    {
        if (byteCount < 1) throw new ArgumentOutOfRangeException(nameof(byteCount));
        CheckPointer(address, targetName, rawPointer, byteCount);
    }

    internal int ReadAliasCell(XBlockAddress address, int raw, string? targetName = null)
    {
        var part = CheckPointer(address, targetName ?? "alias pointer cell", raw, sizeof(int), alias: targetName != null);
        return BinaryPrimitives.ReadInt32BigEndian(part.View(address.Offset, sizeof(int)));
    }

    public void ValidateMaterializedCString(XBlockAddress address, string targetName, int rawPointer) =>
        ValidateCString(address, targetName, rawPointer);

    internal string ReadValidatedCString(XBlockAddress address, string targetName, int rawPointer) =>
        Encoding.Latin1.GetString(ValidateCString(address, targetName, rawPointer));

    ReadOnlySpan<byte> ValidateCString(XBlockAddress address, string name, int raw)
    {
        var part = Lookup(address.BlockType);
        int start = address.Offset, limit = part.Length;
        if (start < 0 || start >= limit)
            throw new InvalidDataException($"Offset pointer 0x{raw:X8} to {name} targets {address}, but block {address.BlockType} only has 0x{limit:X} materialized byte(s).");
        var tail = CStringTail(address);
        int end = tail.IndexOf((byte)0);
        if (end < 0)
            throw new InvalidDataException($"Offset pointer 0x{raw:X8} to {name} targets {address}, but no null terminator exists before the end of materialized block {address.BlockType} data at 0x{limit:X}.");
        return tail[..end];
    }

    Block CheckPointer(XBlockAddress address, string name, int raw, int count, bool alias = false)
    {
        var part = Lookup(address.BlockType);
        int start = address.Offset, limit = part.Length;
        if (start < 0 || start > limit - count)
        {
            if (alias) name += " alias cell";
            throw new InvalidDataException($"Offset pointer 0x{raw:X8} to {name} targets {address}, but block {address.BlockType} only has 0x{limit:X} materialized byte(s); required range is 0x{start:X}..0x{(long)start + count:X}.");
        }
        return part;
    }
}
