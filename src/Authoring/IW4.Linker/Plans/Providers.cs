using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.Font;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.GameMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.ImpactFx;
using IW4.Game.Assets.Leaderboard;
using IW4.Game.Assets.LightDef;
using IW4.Game.Assets.Localize;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Menu;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.StringTable;
using IW4.Game.Assets.StructuredData;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.Tracer;
using IW4.Game.Assets.Vehicle;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XAnim;
using IW4.Game.Assets.XModel;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using Kind = IW4.Game.Zone.XAssetType;
using Symbol = IW4.Linker.Plans.LinkStorageSymbol;
using static System.Buffers.Binary.BinaryPrimitives;

namespace IW4.Linker.Plans;

// Stock comma-reference bodies begin as zeroed TEMP roots. The schema-proven
// name cell is the only inline XString, apart from Vehicle script-string cells.
internal sealed class ExternalAssetLinkPlan : AssetLinkPlan
{
    static int Size(Kind type) => type switch
    {
        Kind.AddonMapEnts => AddonMapEntsAsset.SerializedSize,
        Kind.ColMapMp or Kind.ColMapSp => ClipMapAsset.SerializedSize,
        Kind.ComMap => ComWorldAsset.SerializedSize,
        Kind.Font => FontAsset.SerializedSize,
        Kind.Fx => FxEffectDefAsset.SerializedSize,
        Kind.FxMap => IW4.Game.Assets.FxMap.FxWorldAsset.SerializedSize,
        Kind.GameMapMp => GameWorldMpAsset.SerializedSize,
        Kind.GameMapSp => GameWorldSpAsset.SerializedSize,
        Kind.GfxMap => IW4.Game.Assets.GfxMap.GfxWorldAsset.SerializedSize,
        Kind.Image => GfxImageAsset.SerializedSize,
        Kind.ImpactFx => FxImpactTableAsset.SerializedSize,
        Kind.LeaderboardDef => LeaderboardDefAsset.SerializedSize,
        Kind.LightDef => LightDefAsset.SerializedSize,
        Kind.LoadedSound => LoadedSound.SerializedSize,
        Kind.Localize => LocalizeAsset.SerializedSize,
        Kind.MapEnts => MapEntsAsset.SerializedSize,
        Kind.Material => MaterialAsset.SerializedSize,
        Kind.Menu => MenuDefAsset.SerializedSize,
        Kind.MenuFile => MenuFileAsset.SerializedSize,
        Kind.PhysCollmap => IW4.Game.Assets.Physics.PhysCollmapAsset.SerializedSize,
        Kind.PhysPreset => PhysPresetAsset.SerializedSize,
        Kind.PixelShader => MaterialShaderAsset.PixelShaderSerializedSize,
        Kind.RawFile => RawFileAsset.SerializedSize,
        Kind.SndCurve => SndCurve.SerializedSize,
        Kind.Sound => SoundAliasListAsset.SerializedSize,
        Kind.StringTable => StringTableAsset.SerializedSize,
        Kind.StructuredDataDef => StructuredDataDefSetAsset.SerializedSize,
        Kind.Techset => MaterialTechniqueSetAsset.SerializedSize,
        Kind.Tracer => TracerDefAsset.SerializedSize,
        Kind.Vehicle => VehicleDefAsset.SerializedSize,
        Kind.VertexShader => MaterialShaderAsset.VertexShaderSerializedSize,
        Kind.Weapon => WeaponAsset.SerializedSize,
        Kind.XAnim => XAnimPartsAsset.SerializedSize,
        Kind.XModel => XModelAsset.SerializedSize,
        Kind.XModelSurfs => XModelSurfsAsset.SerializedSize,
        _ => -1
    };

    internal static bool Supports(Kind serializedType) => Size(serializedType) >= 0;

    public static ExternalAssetLinkPlan Create(AssetKey key, Kind serializedType,
        string originalSerializedName, LinkAssetFreezeScope freeze,
        IReadOnlyList<ScriptStringReference>? vehicleTags = null)
    {
        ArgumentNullException.ThrowIfNull(freeze);
        return Make(key, serializedType, originalSerializedName, freeze, vehicleTags);
    }

    public static ExternalAssetLinkPlan CreateSynthetic(AssetKey key, Kind serializedType,
        string originalSerializedName) => Make(key, serializedType, originalSerializedName, null, null);

    static ExternalAssetLinkPlan Make(AssetKey key, Kind type, string name, LinkAssetFreezeScope? scope,
        IReadOnlyList<ScriptStringReference>? tags)
    {
        int length = Size(type);
        if (length < 0)
            throw new InvalidDataException($"{type} has no provider-backed stock external-reference shape.");
        int nameOffset = type switch { Kind.Image => 0x4c, Kind.Localize => 4, _ => 0 };
        Symbol storage = scope is { } capture ? capture.FreezeProviderName(name, nameOffset, "Asset.Name")
            : Symbol.CString(name, "Asset.Name");
        return new(key, name, storage, nameOffset, length, type == Kind.Vehicle, tags);
    }

    internal override Symbol Root { get; }

    ExternalAssetLinkPlan(AssetKey key, string name, Symbol storage, int nameOffset, int length,
        bool vehicle, IReadOnlyList<ScriptStringReference>? tags) : base(key, name, storage, true)
    {
        if (length < nameOffset + 4)
            throw new InvalidDataException("External XAsset reference shape has an invalid name cell.");
        int count = vehicle ? VehicleDefAsset.ScriptStringCount : 0;
        Root = Symbol.SourceBytes(XFileBlockType.TEMP, new byte[length], 4, owner =>
        {
            var fields = new LinkOperation[count + 1];
            fields[0] = NameOperation(owner, nameOffset);
            for (int i = 0; i < count; ++i)
                fields[i + 1] = VehicleLinkPlan.TrophyTagOperation(owner, i,
                    tags?.Count > 0 ? tags[i] : null);
            return fields;
        });
    }
}

// Follow the native field order. Localize stores its value at offset 0 and its name at +4,
// so the value must be emitted first. The other plans here start with the name.
internal abstract class NamedPlan : AssetLinkPlan
{
    internal override Symbol Root { get; }

    protected NamedPlan(AssetKey key, string name, LinkAssetFreezeScope scope, byte[] data,
        Action<Symbol, List<LinkOperation>>? populate = null, int nameOffset = 0)
        : base(key, name, scope.FreezeProviderName(name, nameOffset, "Asset.Name"))
    {
        Root = Symbol.SourceBytes(XFileBlockType.TEMP, data, 4, owner =>
        {
            var links = new List<LinkOperation>();
            if (nameOffset == 0) links.Add(NameOperation(owner, nameOffset));
            populate?.Invoke(owner, links);
            if (nameOffset != 0) links.Add(NameOperation(owner, nameOffset));
            return links;
        });
    }

    protected static InvalidDataException ReferenceError(Kind type, string requirement = "a zeroed reference body") =>
        new($"A comma-prefixed {type} provider must have {requirement}.");

    protected static void Floats(byte[] data, int offset, params ReadOnlySpan<float> values)
    {
        foreach (float value in values)
        {
            WriteSingleBigEndian(data.AsSpan(offset), value);
            offset += 4;
        }
    }
}

internal sealed class LocalizeLinkPlan(
    AssetKey assetKey, string serializedName, LinkAssetFreezeScope freezeScope,
    Symbol? value)
    : NamedPlan(assetKey, serializedName, freezeScope, new byte[LocalizeAsset.SerializedSize], (owner, links) =>
    {
        if (value != null) links.Add(XStringOperation(owner, 0, value, "Localize.Value"));
    }, nameOffset: 4)
{
    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        LocalizeAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!originalSerializedName.StartsWith(','))
            return new LocalizeLinkPlan(key, originalSerializedName, freeze, freeze.FreezeOptionalXString(
                definition.Value, definition.ValuePointer.Untyped, "Localize.Value"));
        if (definition.Value != null) throw ReferenceError(Kind.Localize, "a null value");
        return ExternalAssetLinkPlan.Create(key, Kind.Localize, originalSerializedName, freeze);
    }
}

internal sealed class PhysPresetLinkPlan(
    AssetKey assetKey, string serializedName, LinkAssetFreezeScope freezeScope,
    byte[] data, Symbol? prefix)
    : NamedPlan(assetKey, serializedName, freezeScope, data, (owner, links) =>
    {
        if (prefix != null) links.Add(XStringOperation(owner, 28, prefix, "PhysPreset.SndAliasPrefix"));
    })
{
    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        PhysPresetAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        byte[] body = new byte[PhysPresetAsset.SerializedSize];
        WriteInt32BigEndian(body.AsSpan(4), definition.SoundClassIndex);
        Floats(body, 8, definition.Mass, definition.Bounce, definition.Friction, definition.BulletForceScale, definition.ExplosiveForceScale);
        Floats(body, 32, definition.PiecesSpreadFraction, definition.PiecesUpwardVelocity);
        body[40] = definition.TempDefaultToCylinder;
        body[41] = definition.PerSurfaceSndAlias;
        WriteUInt16BigEndian(body.AsSpan(42), definition.Pad2A);
        if (originalSerializedName.StartsWith(','))
        {
            if (definition.SndAliasPrefix != null || body.AsSpan().ContainsAnyExcept((byte)0))
                throw ReferenceError(Kind.PhysPreset);
            return ExternalAssetLinkPlan.Create(key, Kind.PhysPreset, originalSerializedName, freeze);
        }
        return new PhysPresetLinkPlan(key, originalSerializedName, freeze, body, freeze.FreezeOptionalXString(
            definition.SndAliasPrefix, definition.SndAliasPrefixPointer.Untyped, "PhysPreset.SndAliasPrefix"));
    }
}

internal sealed class SndCurveLinkPlan(
    AssetKey assetKey, string serializedName, LinkAssetFreezeScope freezeScope,
    byte[] data)
    : NamedPlan(assetKey, serializedName, freezeScope, data)
{
    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        SndCurve definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        int size = SndCurve.MaxKnotCount;
        int used = definition.KnotCount;
        if (used > size)
            throw new InvalidDataException($"SndCurve knot count {used} exceeds the fixed capacity of {size}.");
        IReadOnlyList<SndCurveKnot> knots = definition.Knots ??
            throw new InvalidDataException("SndCurve knots cannot be null.");
        bool external = originalSerializedName.StartsWith(',');
        if (external && (used != 0 || definition.Padding != 0))
            throw ReferenceError(Kind.SndCurve, "zero count and padding");
        if (knots.Count != size && !(external && knots.Count == 0))
            throw external ? ReferenceError(Kind.SndCurve, "zero or sixteen knot slots")
                : new InvalidDataException($"SndCurve requires all {size} serialized knot slots, including unused slots.");

        byte[] body = new byte[SndCurve.SerializedSize];
        WriteUInt16BigEndian(body.AsSpan(4), definition.KnotCount);
        WriteUInt16BigEndian(body.AsSpan(6), definition.Padding);
        for (int i = 0; i < knots.Count; i++)
            Floats(body, 8 + i * 8, knots[i].X, knots[i].Y);
        if (!external) return new SndCurveLinkPlan(key, originalSerializedName, freeze, body);
        if (body.AsSpan().ContainsAnyExcept((byte)0)) throw ReferenceError(Kind.SndCurve, "zeroed knot slots");
        return ExternalAssetLinkPlan.Create(key, Kind.SndCurve, originalSerializedName, freeze);
    }
}

internal sealed class TracerLinkPlan(
    AssetKey assetKey, string serializedName, LinkAssetFreezeScope freezeScope,
    byte[] data, AssetDependency? material)
    : NamedPlan(assetKey, serializedName, freezeScope, data, (owner, links) =>
    {
        if (material is { } dependency) links.Add(ProviderOperation(owner, 4, dependency));
    })
{
    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        TracerDefAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        IReadOnlyList<TracerColor> rows = definition.Colors ?? throw new InvalidDataException("Tracer colors cannot be null.");
        bool external = originalSerializedName.StartsWith(',');
        if (external && (definition.Material != null || definition.MaterialPointer.Raw != 0 || definition.DrawInterval != 0))
            throw ReferenceError(Kind.Tracer, "a null Material and zero draw interval");
        if (rows.Count != TracerDefAsset.ColorCount && !(external && rows.Count == 0))
            throw external ? ReferenceError(Kind.Tracer, "zero or five color rows")
                : new InvalidDataException($"Tracer requires exactly {TracerDefAsset.ColorCount} serialized color rows.");

        AssetDependency? dependency = external ? null : FreezeProviderDependency(definition.MaterialPointer.Untyped,
            definition.Material, Kind.Material, "Tracer.Material",
            allowExternalReference: freeze.IsAuthoredDetached && definition.Material?.SerializedAssetName?.StartsWith(',') == true);
        byte[] body = new byte[TracerDefAsset.SerializedSize];
        WriteUInt32BigEndian(body.AsSpan(8), definition.DrawInterval);
        Floats(body, 12, definition.Speed, definition.BeamLength, definition.BeamWidth, definition.ScrewRadius, definition.ScrewDistance);
        for (int i = 0; i < rows.Count; i++)
        {
            var color = rows[i];
            Floats(body, 32 + 16 * i, color.Red, color.Green, color.Blue, color.Alpha);
        }
        if (!external) return new TracerLinkPlan(key, originalSerializedName, freeze, body, dependency);
        if (body.AsSpan().ContainsAnyExcept((byte)0))
            throw ReferenceError(Kind.Tracer, "zeroed scalar and color fields");
        return ExternalAssetLinkPlan.Create(key, Kind.Tracer, originalSerializedName, freeze);
    }
}

internal sealed class LoadedSoundLinkPlan(
    AssetKey assetKey, string serializedName, LinkAssetFreezeScope freezeScope,
    byte[] data, LinkStorageTarget? table, LinkStorageTarget? samples)
    : NamedPlan(assetKey, serializedName, freezeScope, data, (owner, links) =>
    {
        if (table is { } seekTable) links.Add(DirectOperation(owner, 20, seekTable, "LoadedSound.SeekTable"));
        if (samples is { } sampleData) links.Add(DirectOperation(owner, 24, sampleData, "LoadedSound.PhysicalData"));
    })
{
    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        LoadedSound definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(freeze);
        var tableBytes = definition.SeekTableMemory;
        var sampleBytes = definition.PhysicalDataMemory;
        int length = definition.PhysicalDataByteCount;
        if (length < 0) throw new InvalidDataException("LoadedSound physical-data byte count cannot be negative.");
        Check(sampleBytes, length, definition.PhysicalDataPointer.Type, false);
        Check(tableBytes, definition.SeekTableCount, definition.SeekTablePointer.Type, true);

        byte[] body = new byte[LoadedSound.SerializedSize];
        WriteInt32BigEndian(body.AsSpan(4), length);
        ReadOnlySpan<ushort> header = [definition.DurationMilliseconds, definition.ChannelCount, definition.SampleRate,
            definition.InitialSkipSamples, definition.EndTrimSamples, definition.SeekTableCount];
        for (int i = 0; i < header.Length; i++)
            WriteUInt16BigEndian(body.AsSpan(8 + i * 2), header[i]);

        if (originalSerializedName.StartsWith(','))
        {
            if (sampleBytes != null || tableBytes != null || definition.SeekTablePointer.Raw != 0 ||
                definition.PhysicalDataPointer.Raw != 0 || body.AsSpan().ContainsAnyExcept((byte)0))
                throw ReferenceError(Kind.LoadedSound);
            return ExternalAssetLinkPlan.Create(key, Kind.LoadedSound, originalSerializedName, freeze);
        }

        LinkStorageTarget? seek = tableBytes is { } table ? freeze.FreezeStorage(
            definition.SeekTablePointer.Untyped, table.Span, XFileBlockType.LARGE, 4, operations: null, "LoadedSound.SeekTable") : null;
        LinkStorageTarget? audio = sampleBytes is { } samples ? freeze.FreezeStorage(
            definition.PhysicalDataPointer.Untyped, samples.Span, XFileBlockType.PHYSICAL, 64, operations: null, "LoadedSound.PhysicalData") : null;
        return new LoadedSoundLinkPlan(key, originalSerializedName, freeze, body, seek, audio);
    }

    static void Check(ReadOnlyMemory<byte>? bytes, int declared, PointerType type, bool seek)
    {
        string name = seek ? "seek table" : "physical payload";
        if (bytes is not { } payload)
        {
            if (type != PointerType.Null)
                throw new NotSupportedException($"LoadedSound retains a non-null {(seek ? "seek-table" : name)} pointer without semantic bytes.");
            if (declared != 0)
                throw new InvalidDataException($"A null LoadedSound {name} requires a zero {(seek ? "entry" : "byte")} count.");
        }
        else
        {
            if (seek && payload.Length % 4 != 0)
                throw new InvalidDataException("LoadedSound seek-table bytes must contain whole uint32 entries.");
            int actual = seek ? payload.Length / 4 : payload.Length;
            if (actual != declared)
                throw new InvalidDataException($"LoadedSound {name} contains {actual} {(seek ? "entries" : "byte(s)")}, but its root declares {declared}.");
        }
    }
}

internal sealed class StringTableLinkPlan(
    AssetKey assetKey, string serializedName, LinkAssetFreezeScope freezeScope,
    byte[] data, Symbol? rows)
    : NamedPlan(assetKey, serializedName, freezeScope, data, (owner, links) =>
    {
        if (rows != null) links.Add(PresenceOperation(owner, 12, rows, "StringTable.Cells"));
    })
{
    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        StringTableAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        IReadOnlyList<StringTableCell> cells = definition.Cells ??
            throw new InvalidDataException("StringTable cells cannot be null.");
        int width = definition.ColumnCount, height = definition.RowCount;
        if (originalSerializedName.StartsWith(','))
        {
            if (width != 0 || height != 0 || cells.Count != 0)
                throw ReferenceError(Kind.StringTable, "zero dimensions and cells");
            return ExternalAssetLinkPlan.Create(key, Kind.StringTable, originalSerializedName, freeze);
        }

        if (width < 0 || height < 0)
            throw new InvalidDataException("StringTable row and column counts cannot be negative.");
        long total = (long)width * height;
        if (total > 1048576)
            throw new InvalidDataException($"StringTable dimensions require {total} cells; the loader supports at most 1048576.");
        if (total != cells.Count)
            throw new InvalidDataException($"StringTable contains {cells.Count} cell(s); its {height}x{width} dimensions require {total}.");

        byte[] body = new byte[StringTableAsset.SerializedSize];
        WriteInt32BigEndian(body.AsSpan(4), width);
        WriteInt32BigEndian(body.AsSpan(8), height);
        Symbol? array = null;
        if (total > 0 || definition.CellsPointer.Type != PointerType.Null)
        {
            int stride = StringTableCell.SerializedSize;
            byte[] data = new byte[checked(cells.Count * stride)];
            var values = new Symbol?[cells.Count];
            for (int i = 0; i < values.Length; i++)
            {
                var cell = cells[i] ?? throw new InvalidDataException($"StringTable.Cells[{i}] cannot be null.");
                WriteInt32BigEndian(data.AsSpan(i * stride + 4), cell.Hash);
                values[i] = freeze.FreezeOptionalXString(cell.String, cell.StringPointer.Untyped, Path(i));
            }
            array = Symbol.SourceBytes(XFileBlockType.LARGE, data, 4, References);

            IEnumerable<LinkOperation> References(Symbol storage)
            {
                for (int i = 0; i < values.Length; i++)
                    if (values[i] is { } text) yield return XStringOperation(storage, i * stride, text, Path(i));
            }
            static string Path(int i) => $"StringTable.Cells[{i}].String";
        }
        return new StringTableLinkPlan(key, originalSerializedName, freeze, body, array);
    }
}
