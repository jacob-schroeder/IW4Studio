using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using IW4.Game.Assets;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.LightDef;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.XModel;
using IW4.Game.Math;
using IW4.Game.ScriptStrings;
using MapConverter.Game.IW4.PC.Images;
using Bounds = IW4.Game.Math.Bounds;

namespace MapConverter.Game.IW4.PC.Readers;

/// <summary>IW4 PC v276. File bytes are contiguous, but packed pointers address aligned block allocations.</summary>
internal sealed partial class Iw4PcZone(byte[] data, string zoneName, Iw4PcImages images, CancellationToken token)
{
    private const int Virtual = 3;
    private const uint Following = uint.MaxValue, Insert = uint.MaxValue - 1;
    private readonly int[] cursors = new int[8];
    private readonly List<(int Logical, int Offset, int Size)>[] ranges =
        Enumerable.Range(0, 8).Select(_ => new List<(int, int, int)>()).ToArray();
    private readonly Dictionary<int, object> assets = [];
    private readonly Dictionary<int, int> inserted = [];
    private readonly List<BaseAsset> definitions = [];
    private string?[] strings = [];
    private int position = 56;

    internal static IReadOnlyList<BaseAsset> Read(string path, Iw4PcImages images, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[21];
        file.ReadExactly(header);
        if (!header[..8].SequenceEqual("IWffu100"u8) || BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != 276)
            throw new InvalidDataException($"Expected an unsigned IW4 PC v276 fastfile in '{path}'.");
        using var stream = new ZLibStream(file, CompressionMode.Decompress);
        Span<byte> prefix = stackalloc byte[40];
        stream.ReadExactly(prefix);
        int size = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (size is < 16 or > 0x3C000000)
            throw new InvalidDataException($"Invalid IW4 PC zone size {size}.");
        byte[] bytes = new byte[size + prefix.Length];
        prefix.CopyTo(bytes);
        stream.ReadExactly(bytes.AsSpan(prefix.Length));
        var zone = new Iw4PcZone(bytes, Path.GetFileNameWithoutExtension(path), images, token);
        zone.Load();
        return zone.definitions;
    }

    private void Load()
    {
        int stringCount = I32(40), rootCount = I32(48);
        if (stringCount is < 0 or > 65536 || rootCount <= 0)
            throw new InvalidDataException("Invalid IW4 PC XAssetList counts.");
        int table = ArrayAt(44, stringCount, 4);
        strings = Rows(table, stringCount, 4, String);
        int directory = ArrayAt(52, rootCount, 8);
        for (int i = 0; i < rootCount; i++)
        {
            token.ThrowIfCancellationRequested();
            int row = directory + i * 8;
            var type = (PcAssetType)I32(row);
            try { Asset(row + 4, type); }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or OverflowException)
            {
                throw new InvalidDataException($"IW4 PC asset {i} ({type}) at zone offset 0x{position:X}: {error.Message}", error);
            }
        }
        if (position != data.Length)
            throw new InvalidDataException($"Unconsumed IW4 PC zone data at 0x{position:X} of 0x{data.Length:X}.");
    }

    private ReadOnlySpan<byte> Bytes(int offset, int size)
    {
        if (offset < 0 || size < 0 || offset > data.Length - size)
            throw new InvalidDataException($"Invalid IW4 PC range 0x{offset:X}+{size}.");
        return data.AsSpan(offset, size);
    }

    private byte B(int p) => Bytes(p, 1)[0];
    private short I16(int p) => BinaryPrimitives.ReadInt16LittleEndian(Bytes(p, 2));
    private ushort U16(int p) => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(p, 2));
    private int I32(int p) => BinaryPrimitives.ReadInt32LittleEndian(Bytes(p, 4));
    private uint U32(int p) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(p, 4));
    private float F32(int p) => BinaryPrimitives.ReadSingleLittleEndian(Bytes(p, 4));
    private Vec3 Vec(int p) => new() { X = F32(p), Y = F32(p + 4), Z = F32(p + 8) };
    private Bounds BoundsAt(int p) => new() { MidPoint = Vec(p), HalfSize = Vec(p + 12) };
    private string? ScriptString(ushort index) => index < strings.Length ? strings[index] :
        throw new InvalidDataException($"Invalid IW4 PC script string {index}.");
    private ScriptStringReference ScriptName(int p) => new(U16(p), ScriptString(U16(p)), default, default);

    private T[] Rows<T>(int p, int count, int stride, Func<int, T> read)
    {
        if (p == 0) return [];
        Bytes(p, checked(count * stride));
        var result = new T[count];
        for (int i = 0; i < count; i++) result[i] = read(p + i * stride);
        return result;
    }

    private int Reserve(int block, int alignment, int size)
    {
        int address = checked((cursors[block] + alignment - 1) & -alignment);
        if (size < 0 || checked(address + size) > I32(8 + 4 * block))
            throw new InvalidDataException($"IW4 PC block {block} overflow at 0x{address:X} + {size}.");
        cursors[block] = address + size;
        return address;
    }

    private int Take(int size, int alignment = 4, int block = Virtual)
    {
        int offset = position;
        Bytes(offset, size);
        position += size;
        if (block != 0 && size != 0)
            ranges[block].Add((Reserve(block, alignment, size), offset, size));
        return offset;
    }

    private int Resolve(uint raw, bool alias = false)
    {
        uint address = raw - 1;
        int block = (int)(address >> 28), logical = (int)(address & 0x0FFFFFFF);
        if (block >= ranges.Length) throw new InvalidDataException($"Invalid IW4 PC pointer 0x{raw:X8}.");
        if (alias && block == Virtual && inserted.TryGetValue(logical, out int target)) return target;
        var spans = ranges[block];
        int low = 0, high = spans.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (spans[mid].Logical <= logical) low = mid + 1;
            else high = mid;
        }
        if (low != 0)
        {
            var span = spans[low - 1];
            int delta = logical - span.Logical;
            if (delta < span.Size) return span.Offset + delta;
        }
        throw new InvalidDataException($"Unresolved IW4 PC pointer 0x{raw:X8}.");
    }

    private int ArrayAt(int fieldOffset, int count, int stride, int alignment = 4, int block = Virtual)
    {
        uint raw = U32(fieldOffset);
        if (raw == 0) return 0;
        int size = checked(count * stride);
        if (raw == Following) return Take(size, alignment, block);
        int p = Resolve(raw);
        Bytes(p, size);
        return p;
    }

    private void Runtime(int fieldOffset, int size, int alignment = 4)
    {
        if (U32(fieldOffset) != 0) Reserve(2, alignment, size);
    }

    private string? String(int fieldOffset)
    {
        uint raw = U32(fieldOffset);
        if (raw == 0) return null;
        int p = raw == Following ? position : Resolve(raw);
        int length = data.AsSpan(p).IndexOf((byte)0);
        if (length < 0) throw new InvalidDataException($"Unterminated IW4 PC string at 0x{p:X}.");
        if (raw == Following) Take(length + 1, 1);
        return Encoding.Latin1.GetString(data, p, length);
    }

    private enum PcAssetType
    {
        PhysPreset = 0, PhysCollmap = 1, XAnim = 2, XModelSurfs = 3, XModel = 4, Material = 5,
        PixelShader = 6, VertexShader = 7, VertexDecl = 8, TechniqueSet = 9, Image = 10,
        ClipMap = 15, ComWorld = 16, GameWorldMp = 18, MapEnts = 19, FxWorld = 20, GfxWorld = 21,
        LightDef = 22, Fx = 30, RawFile = 36
    }

    private object? Asset(int field, PcAssetType type)
    {
        if (assets.TryGetValue(field, out object? cached)) return cached;
        uint raw = U32(field);
        if (raw == 0) return null;
        if (raw is not (Following or Insert))
        {
            int cell = Resolve(raw, alias: true);
            if (!assets.TryGetValue(cell, out object? target))
                throw new InvalidDataException($"Unresolved {type} alias 0x{raw:X8} at 0x{field:X}.");
            return assets[field] = target;
        }
        if (raw == Insert) inserted.Add(Reserve(Virtual, 4, 4), field);
        object value = type switch
        {
            PcAssetType.PhysPreset => ReadPreset(Take(44, block: 0)),
            PcAssetType.PhysCollmap => ReadPhysCollmap(Take(72, block: 0)),
            PcAssetType.XAnim => ReadAnimation(Take(88, block: 0)),
            PcAssetType.XModelSurfs => ReadSurfs(Take(36, block: 0)),
            PcAssetType.XModel => ReadModel(Take(304, block: 0)),
            PcAssetType.Material => ReadMaterial(Take(96, block: 0)),
            PcAssetType.PixelShader or PcAssetType.VertexShader => ReadShader(Take(16, block: 0)),
            PcAssetType.VertexDecl => String(Take(100, block: 0)) ?? string.Empty,
            PcAssetType.TechniqueSet => ReadTechniqueSet(Take(204, block: 0)),
            PcAssetType.Image => ReadImage(Take(32, block: 0)),
            PcAssetType.ClipMap => ReadClipMap(Take(256, block: 0)),
            PcAssetType.ComWorld => ReadComWorld(Take(16, block: 0)),
            PcAssetType.GameWorldMp => ReadGameWorldMp(Take(8, block: 0)),
            PcAssetType.MapEnts => ReadMapEnts(Take(44, block: 0)),
            PcAssetType.FxWorld => ReadFxWorld(Take(116, block: 0)),
            PcAssetType.GfxWorld => ReadGfxWorld(Take(PcGfxWorldSize, block: 0)),
            PcAssetType.LightDef => ReadLight(Take(16, block: 0)),
            PcAssetType.Fx => ReadEffect(Take(32, block: 0)),
            PcAssetType.RawFile => ReadRawFile(Take(16, block: 0)),
            _ => throw new NotSupportedException($"Unsupported IW4 PC asset type {type}.")
        };
        if (value is BaseAsset definition) definitions.Add(definition);
        return assets[field] = value;
    }

    private GfxImageAsset? Image(int field) => (GfxImageAsset?)Asset(field, PcAssetType.Image);
    private MaterialAsset? Material(int field) => (MaterialAsset?)Asset(field, PcAssetType.Material);
    private XModelAsset? Model(int field) => (XModelAsset?)Asset(field, PcAssetType.XModel);
    private PhysPresetAsset? PhysPreset(int field) => (PhysPresetAsset?)Asset(field, PcAssetType.PhysPreset);
    private FxEffectDefAsset? Effect(int field) => (FxEffectDefAsset?)Asset(field, PcAssetType.Fx);
    private MapEntsAsset? MapEnts(int field) => (MapEntsAsset?)Asset(field, PcAssetType.MapEnts);

    private LightDefAsset ReadLight(int p) => new()
    {
        Name = String(p), Image = Image(p + 4), SamplerState = (MaterialSamplerState)B(p + 8),
        LmapLookupStart = U32(p + 12)
    };

    private RawFileAsset ReadRawFile(int p)
    {
        string? name = String(p);
        int compressed = I32(p + 4), len = I32(p + 8);
        int count = compressed == 0 ? checked(len + 1) : compressed;
        int buffer = ArrayAt(p + 12, count, 1, 1);
        return new RawFileAsset { Name = name, CompressedLen = compressed, Len = len,
            Buffer = buffer == 0 ? null : Bytes(buffer, count).ToArray() };
    }
}
