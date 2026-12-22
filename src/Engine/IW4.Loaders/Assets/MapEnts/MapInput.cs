using IW4.Game.IO;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Database;
using IW4.Runtime.Database;

namespace IW4.Loaders.Assets;

internal sealed class MapInput(FastFileCursor source, DbLoadExecutionContext db)
{
    internal XPointer<T> Direct<T>(FastFileCursor data) =>
        db.PointerReader.ReadPointer<T>(data, XPointerResolutionMode.Direct);

    internal XPointer<T> Presence<T>(FastFileCursor data) =>
        db.PointerReader.ReadDeferredPointer<T>(data, XPointerResolutionMode.Direct);

    internal string? Text(XPointer<string> value) => db.PointerReader.LoadXString(source, value);

    internal FastFileCursor Root(XBlockAddress expected, int length, string name)
    {
        var bytes = db.Blocks.Load(source, length, out var address);
        if (expected != address)
            throw new InvalidDataException($"{name} pointer patched to {expected}, but root loaded at {address}.");
        return new(bytes, address);
    }

    internal static void Size(string type, int actual, int expected)
    {
        if (expected != actual)
            throw new InvalidDataException($"{type} consumed 0x{actual:X} bytes instead of 0x{expected:X}.");
    }

    internal readonly struct Scope : IDisposable
    {
        readonly DbStreamState blocks;

        internal Scope(DbStreamState state, XFileBlockType type)
        {
            blocks = state;
            state.Push(type);
        }

        public void Dispose() => blocks.Pop();
    }

    internal Scope Enter(XFileBlockType type = XFileBlockType.LARGE) => new(db.Blocks, type);

    internal static Vec3 Vector(FastFileCursor data) =>
        new(data.ReadSingle(), data.ReadSingle(), data.ReadSingle());

    internal static T[] Rows<T>(int count, FastFileCursor data, Func<FastFileCursor,T> read)
    {
        var result = new T[count];
        for (int index = 0; index < count; ++index)
            result[index] = read(data);
        return result;
    }

    internal static void RequireEmpty(string member, int count)
    {
        if (count != 0)
            throw new InvalidDataException($"{member} is null with non-zero count {count}.");
    }

    internal T[] Records<T>(XPointer<T[]> pointer, string name, int count, int size,
        Func<FastFileCursor, T> read, string section = "MapEnts body")
    {
        var reference = pointer.Untyped;
        var bytes = Inline(reference, name, count, size, 4, out var address, section);
        if (reference.Type == PointerType.Null)
            return [];
        var result = new T[count];
        for (int index = 0; index < count; ++index)
            result[index] = read(new FastFileCursor(bytes, address).Slice(checked(index * size), size));
        return result;
    }

    // Inline and insert pointers both consume new bytes. A packed offset would require a shared array.
    internal byte[] Inline(XPointerReference pointer, string member, int count,
        int size, int alignment, out XBlockAddress address, string? section = "MapEnts body")
    {
        if (count < 0)
            throw new InvalidDataException(section == null ? $"{member} has negative count {count}." : $"{member} is negative: {count}.");
        int length = checked(size * count);
        switch (pointer.Type)
        {
            case PointerType.Null:
                RequireEmpty(member, count);
                address = section == null ? default : db.Blocks.CurrentAddress;
                return [];
            case PointerType.Insert:
            case PointerType.Inline:
                address = db.PointerReader.PatchInlinePointerCell(pointer, alignment);
                break;
            case PointerType.Offset when section != null:
                throw new InvalidDataException($"{member} pointer 0x{pointer.Raw:X8} is packed, but the PS3 {section} only proves null/non-null inline array loading.");
            default:
                throw new InvalidDataException($"{member} pointer 0x{pointer.Raw:X8} is not null/inline/insert.");
        }
        var data = db.Blocks.Load(source, length, out var loaded);
        if (address != loaded)
            throw new InvalidDataException($"{member} pointer patched to {address}, but data loaded at {loaded}.");
        return data;
    }
}
