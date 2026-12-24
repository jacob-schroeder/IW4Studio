using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Database;

namespace IW4.Loaders.Assets.GameMap;

internal static class GameMapPresenceArray
{
    internal static (byte[] Bytes, XBlockAddress Address, bool HasPayload) Load(
        FastFileCursor cursor,
        XPointerReference pointer,
        int count,
        int stride,
        int alignment,
        DbLoadExecutionContext context,
        string memberName)
    {
        int byteCount = checked(NonNegative(count, memberName) * stride);
        if (pointer.Raw == 0)
            return ([], context.Blocks.CurrentAddress, HasPayload: false);

        if (pointer.CellAddress is not { } cellAddress)
            throw new InvalidDataException($"{memberName} has no destination cell.");

        context.Blocks.AlignCurrent(alignment);
        XBlockAddress targetAddress = context.Blocks.CurrentAddress;
        context.Blocks.WriteInt32(cellAddress, XPointerCodec.Encode(targetAddress));
        byte[] bytes = context.Blocks.Load(cursor, byteCount, out XBlockAddress loadedAddress);
        if (loadedAddress != targetAddress)
            throw new InvalidDataException($"{memberName} patched to {targetAddress}, but loaded at {loadedAddress}.");
        return (bytes, targetAddress, HasPayload: true);
    }

    internal static int NonNegative(int count, string name)
    {
        if (count < 0)
            throw new InvalidDataException($"{name} is negative: {count}.");
        return count;
    }
}
