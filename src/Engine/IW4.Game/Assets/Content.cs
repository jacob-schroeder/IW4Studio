using IW4.Game.Pointers;
using IW4.Game.Zone;

namespace IW4.Game.Assets.RawFile
{
    public sealed class RawFileAsset : BaseAsset
    {
        public const int SerializedSize = 16;
        public override XAssetType SerializedAssetType => XAssetType.RawFile;
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int CompressedLen { get; init; }  public int Len { get; init; }
        private AssetByteBuffer _buffer;
        public XPointer<byte[]> BufferPointer { get; init; }
        public byte[]? Buffer { get => _buffer.GetWritableBytes(); init => _buffer = new(value); }
        internal ReadOnlyMemory<byte>? BufferMemory { get => _buffer.Memory; init => _buffer = new(value); }
        public ReadOnlyMemory<byte>? CaptureBuffer() => _buffer.Snapshot();

        public int BufferLength => CompressedLen == 0 ? Len + 1 : CompressedLen;
    }
}

namespace IW4.Game.Assets.Localize
{
    public sealed class LocalizeAsset : BaseAsset
    {
        public const int SerializedSize = 8;
        public override XAssetType SerializedAssetType => XAssetType.Localize;
        public XString ValuePointer { get; init; }  public string? Value { get; init; }
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
    }
}

namespace IW4.Game.Assets.StructuredData
{
    public sealed class StructuredDataDefSetAsset : BaseAsset
    {
        public const int SerializedSize = 12;
        public override XAssetType SerializedAssetType => XAssetType.StructuredDataDef;
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int DefCount { get; init; }
        public XPointer<StructuredDataDef[]> DefsPointer { get; init; }
        public IReadOnlyList<StructuredDataDef> Defs { get; init; } = [];
    }
}

namespace IW4.Game.Assets.Leaderboard
{
    public sealed class LeaderboardDefAsset : BaseAsset
    {
        public const int SerializedSize = 24;
        public override XAssetType SerializedAssetType => XAssetType.LeaderboardDef;
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int Id { get; init; }  public int ColumnCount { get; init; }
        public int XpColumnId { get; init; }  public int PrestigeColumnId { get; init; }
        public XPointer<LbColumnDef[]> ColumnsPointer { get; init; }  public IReadOnlyList<LbColumnDef> Columns { get; init; } = [];
    }
}

namespace IW4.Game.Assets.Sound
{
    public readonly record struct SndCurveKnot(float X, float Y);

    public sealed class SndCurve : BaseAsset
    {
        public const int SerializedSize = 136, MaxKnotCount = 16, KnotSerializedSize = 8, KnotsByteCount = KnotSerializedSize * MaxKnotCount;
        public override XAssetType SerializedAssetType => XAssetType.SndCurve;
        public XPointer<string> FilenamePointer { get; init; }  public string? Filename { get; init; }
        public override string? SerializedAssetName => Filename;
        public ushort KnotCount { get; init; }  public ushort Padding { get; init; }
        public IReadOnlyList<SndCurveKnot> Knots { get; init; } = [];
    }

    public sealed class LoadedSound : BaseAsset
    {
        public const int SerializedSize = 28;
        public override XAssetType SerializedAssetType => XAssetType.LoadedSound;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int PhysicalDataByteCount { get; init; }
        public ushort DurationMilliseconds { get; init; }  public ushort ChannelCount { get; init; }
        public ushort SampleRate { get; init; }  public ushort InitialSkipSamples { get; init; }
        public ushort EndTrimSamples { get; init; }  public ushort SeekTableCount { get; init; }
        public int SeekTableByteCount => checked(4 * SeekTableCount);
        private AssetByteBuffer _seekTable, _physicalData;
        public XPointer<byte[]> SeekTablePointer { get; init; }
        public byte[]? SeekTable { get => _seekTable.GetWritableBytes(); init => _seekTable = new(value); }
        public ReadOnlyMemory<byte>? SeekTableMemory { get => _seekTable.Memory; internal init => _seekTable = new(value); }
        public XPointer<byte[]> PhysicalDataPointer { get; init; }
        public byte[]? PhysicalData { get => _physicalData.GetWritableBytes(); init => _physicalData = new(value); }
        public ReadOnlyMemory<byte>? PhysicalDataMemory { get => _physicalData.Memory; internal init => _physicalData = new(value); }
    }

    public sealed class SoundAliasListAsset : BaseAsset
    {
        public const int SerializedSize = 12;
        public override XAssetType SerializedAssetType => XAssetType.Sound;
        public XPointer<string> AliasNamePointer { get; init; }  public string? AliasName { get; init; }
        public override string? SerializedAssetName => AliasName;
        public XPointer<SndAlias[]> AliasesPointer { get; init; }  public int Count { get; init; }
        public IReadOnlyList<SndAlias> Aliases { get; init; } = [];
    }
}
