using IW4.Game.Zone;
using Location = IW4.Game.Zone.XZoneMemoryBlockRsxLocation;

namespace IW4.Runtime.Database;

// Main and Local RSX offsets advance independently, with zero reserved for an empty placement.
public sealed class DbZoneMemoryAllocator
{
    readonly object gate = new();
    // Main and local offsets are independent, in bytes, with zero reserved.
    (uint main, uint local) cursor = (16, 16);

    static XZoneMemoryBlockRsxPlacement Reserve(ref uint cursor, uint size, Location domain)
    {
        var placement = new XZoneMemoryBlockRsxPlacement(domain, cursor);
        ulong limit = cursor + (ulong)size;
        if (limit > uint.MaxValue)
            throw new InvalidOperationException($"The managed {domain} RSX logical address space is exhausted.");
        if (limit + 15 > uint.MaxValue)
            throw new InvalidOperationException("The managed RSX logical address space cannot satisfy the requested alignment.");
        cursor = (uint)(limit + 15) & ~15u;
        return placement;
    }

    public XZoneMemory DB_AllocXZoneMemory(XFile xfile, string zoneName, bool sparsePayloads = false)
    {
        ArgumentNullException.ThrowIfNull(xfile);
        ArgumentException.ThrowIfNullOrWhiteSpace(zoneName);
        var sizes = xfile.BlockSizes;
        if (sizes.Count != XZoneMemory.BlockCount)
            throw new InvalidDataException($"XFile '{zoneName}' declares {sizes.Count} block(s); PS3 XZoneMemory requires {XZoneMemory.BlockCount}.");

        lock (gate)
        {
            var next = cursor;
            var memory = new XZoneMemoryBlock[sizes.Count];
            for (int block = 0; block < sizes.Count; block++)
            {
                var type = (XFileBlockType)block;
                uint size = sizes[block];
                if (size > Array.MaxLength)
                    throw new InvalidDataException($"XFile '{zoneName}' block {type} declares 0x{size:X} bytes, which exceeds the managed array limit 0x{Array.MaxLength:X}.");

                XZoneMemoryBlockRsxPlacement? address = null;
                if (size > 0 && type == XFileBlockType.LARGE)
                    address = Reserve(ref next.main, size, Location.Main);
                if (size > 0 && type == XFileBlockType.PHYSICAL)
                    address = Reserve(ref next.local, size, Location.Local);
                memory[block] = sparsePayloads && type is XFileBlockType.LARGE or XFileBlockType.PHYSICAL
                    ? new(type, (int)size, address)
                    : new(type, new byte[(int)size], address);
            }
            cursor = next;
            return new(memory);
        }
    }
}
