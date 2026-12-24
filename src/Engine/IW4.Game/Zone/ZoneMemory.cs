using IW4.Game.Database;

namespace IW4.Game.Zone;

public readonly record struct XZoneInfo(string? Name, XZoneFlags AllocFlags, XZoneFlags FreeFlags)
{
    public const int Ps3NativeSize = 12;
}

// PS3 XZone has a 0x8C stride. The word at +0x48 precedes flags, allocator type and memory at +0x54.
public sealed class XZone(DbFile file, uint unknown48, XZoneFlags flags, int allocType, XZoneMemory memory)
{
    public const int Ps3NativeSize = 140, MemoryOffset = 84;
    public DbFile File { get; } = file ?? throw new ArgumentNullException(nameof(file));
    public string Name => File.Name;
    public uint Unknown48 { get; } = unknown48;
    public XZoneFlags Flags { get; } = flags;
    public int AllocType { get; } = allocType;
    public XZoneMemory Memory { get; } = memory ?? throw new ArgumentNullException(nameof(memory));
}

// The decoded PS3 header is 0x24 bytes. Two size words precede the seven block sizes in stream order.
public sealed class XFile(uint size, uint externalSize, IEnumerable<uint> blockSizes)
{
    public const int SerializedSize = 36, BlockCount = (int)XFileBlockType.COUNT;
    public uint Size { get; } = size;
    public uint ExternalSize { get; } = externalSize;
    public IReadOnlyList<uint> BlockSizes { get; } = Capture(blockSizes, nameof(blockSizes), "XFile", "block sizes");
    public uint this[XFileBlockType blockType] => BlockSizes[Index(blockType)];

    internal static int Index(XFileBlockType blockType) => (uint)blockType < BlockCount
        ? (int)blockType : throw new ArgumentOutOfRangeException(nameof(blockType));

    internal static IReadOnlyList<T> Capture<T>(IEnumerable<T> values, string parameter, string owner, string unit)
    {
        ArgumentNullException.ThrowIfNull(values, parameter);
        var copy = values.ToArray();
        if (copy.Length == BlockCount) return Array.AsReadOnly(copy);
        throw new ArgumentException($"PS3 {owner} requires exactly {BlockCount} {unit}; got {copy.Length}.", parameter);
    }
}

public sealed class XZoneMemory
{
    public const int BlockCount = XFile.BlockCount, Ps3NativeSize = XZoneMemoryBlock.Ps3NativeSize * BlockCount;
    public IReadOnlyList<XZoneMemoryBlock> Blocks { get; }
    public bool IsReleased { get; private set; }
    public XZoneMemoryBlock this[XFileBlockType blockType] => Blocks[XFile.Index(blockType)];

    public XZoneMemory(IEnumerable<XZoneMemoryBlock> blocks)
    {
        Blocks = XFile.Capture(blocks, nameof(blocks), "XZoneMemory", "blocks");
        for (int i = 0; i < BlockCount; ++i)
        {
            var expected = (XFileBlockType)i;
            if (Blocks[i] is not { } row)
                throw new ArgumentException($"XZoneMemory block {i} is null.", nameof(blocks));
            if (row.Type != expected)
                throw new ArgumentException($"XZoneMemory block {i} must be {expected}, got {row.Type}.", nameof(blocks));
        }
    }

    // Retire registry entries, runtime state and script-string owners before releasing the backing blocks.
    public void Release()
    {
        if (!IsReleased)
        {
            for (int i = 0; i < BlockCount; ++i) Blocks[i].Release();
            IsReleased = true;
        }
    }
}

public sealed class XZoneMemoryBlock(XFileBlockType type, byte[] data, XZoneMemoryBlockRsxPlacement? rsxPlacement = null)
{
    public const int Ps3NativeSize = 8;
    public XFileBlockType Type { get; } = type >= XFileBlockType.TEMP && type < XFileBlockType.COUNT
        ? type : throw new ArgumentOutOfRangeException(nameof(type));
    private byte[] allocation = data ?? throw new ArgumentNullException(nameof(data));
    private volatile SparseZoneBlock? sparse;
    internal SparseZoneBlock? Sparse => sparse;
    public byte[] Data
    {
        get
        {
            if (sparse is not { } storage) return allocation;
            lock (storage)
            {
                if (sparse != null)
                {
                    allocation = storage.Materialize();
                    sparse = null;
                }
                return allocation;
            }
        }
    }
    public uint Size => IsReleased ? 0 : DeclaredSize;
    public uint DeclaredSize { get; } = checked((uint)data.Length);
    public XZoneMemoryBlockRsxPlacement? RsxPlacement { get; } = rsxPlacement;
    public bool IsReleased { get; private set; }
    internal XZoneMemoryBlock(XFileBlockType type, int size, XZoneMemoryBlockRsxPlacement? rsxPlacement)
        : this(type, [], rsxPlacement)
    {
        DeclaredSize = checked((uint)size);
        sparse = new(this);
    }

    internal void Release()
    {
        if (!IsReleased) (allocation, sparse, IsReleased) = (Array.Empty<byte>(), null, true);
    }
}
