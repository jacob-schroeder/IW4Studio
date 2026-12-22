using IW4.Game.Pointers;
using IW4.Game.Zone;

namespace IW4.Game.Assets.StringTable;

public sealed class StringTableCell
{
    public const int SerializedSize = 8;
    public XString StringPointer { get; init; }
    public string? String { get; init; }
    public int Hash { get; init; }

    public static int CalculateHash(string? value)
    {
        int result = 0;
        foreach (var character in value.AsSpan())
            result = unchecked(31 * result + ((uint)(character - 'A') < 26 ? character | 32 : character));
        return result;
    }
}

public sealed class StringTableAsset : BaseAsset
{
    public const int SerializedSize = 16;
    public override XAssetType SerializedAssetType => XAssetType.StringTable;
    public XString NamePointer { get; init; }
    public string? Name { get; init; }
    public override string? SerializedAssetName => Name;
    public int ColumnCount { get; init; }
    public int RowCount { get; init; }
    public XPointer<StringTableCell[]> CellsPointer { get; init; }
    public IReadOnlyList<StringTableCell> Cells { get; init; } = Array.Empty<StringTableCell>();
    public int CellCount => checked(RowCount * ColumnCount);
}
