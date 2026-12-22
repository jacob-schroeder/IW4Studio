using IW4.Game.Assets.Localize;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.StringTable;
using IW4.Game.Zone;

namespace IW4.Studio.Documents;

public sealed record StringTableCellDraft(string? Value, int Hash);

public sealed class StringTableDraft
{
    private List<StringTableCellDraft> data;
    public string? Name { get; }
    public int RowCount { get; private set; }
    public int ColumnCount { get; private set; }
    public IReadOnlyList<StringTableCellDraft> Cells => data;
    public int NullCellCount => data.Count(c => c.Value == null);

    public StringTableDraft(StringTableAsset value)
    {
        ArgumentNullException.ThrowIfNull(value);
        (Name, RowCount, ColumnCount) = (value.Name, value.RowCount, value.ColumnCount);
        data = value.Cells.Select(x => new StringTableCellDraft(x.String, x.Hash)).ToList();
    }

    internal StringTableDraft Clone()
    {
        var result = (StringTableDraft)MemberwiseClone();
        result.data = new(data);
        return result;
    }

    internal StringTableAsset ToAsset() => new()
    {
        Name = this.Name, ColumnCount = this.ColumnCount, RowCount = this.RowCount,
        Cells = data.Select(c => new StringTableCell { Hash = c.Hash, String = c.Value }).ToArray()
    };

    public void SetCellValue(int row, int column, string? value) =>
        data[checked(ColumnCount * row + column)] = new(value, StringTableCell.CalculateHash(value));

    private bool Consistent => RowCount >= 0 && ColumnCount >= 0 &&
        checked(ColumnCount * RowCount) == data.Count;

    public void ReplaceWith(StringTableDraft source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.Consistent)
            throw new ArgumentException("The source StringTable draft dimensions do not match its cells.", nameof(source));
        (data, RowCount, ColumnCount) = (new List<StringTableCellDraft>(source.data), source.RowCount, source.ColumnCount);
    }

    public void AddColumn() => Grow(null);
    public void InsertRow(int row) => Grow(row);

    private void Grow(int? row)
    {
        if (!Consistent)
            throw new InvalidOperationException("The StringTable draft dimensions do not match its cells.");
        if (row < 0 || row > RowCount) throw new ArgumentOutOfRangeException(nameof(row));

        int height = row.HasValue ? checked(RowCount + 1) : Math.Max(1, RowCount);
        int width = row.HasValue ? Math.Max(1, ColumnCount) : checked(ColumnCount + 1);
        var next = new List<StringTableCellDraft>(checked(height * width));
        int cursor = 0;
        for (int y = 0; y < height; ++y)
        {
            int keep = y == row || RowCount == 0 ? 0 : ColumnCount;
            for (int x = 0; x < keep; ++x) next.Add(data[cursor++]);
            for (int x = keep; x < width; ++x) next.Add(new("", 0));
        }
        (data, ColumnCount, RowCount) = (next, width, height);
    }
}

public sealed class LocalizeDraft
{
    public string? Name { get; }
    public string? Value { get; private set; }

    public LocalizeDraft(LocalizeAsset value)
    {
        ArgumentNullException.ThrowIfNull(value);
        (Name, Value) = (value.Name, value.Value);
    }

    public void SetValue(string? value) => Value = value;
    internal LocalizeAsset ToAsset() => new() { Value = this.Value, Name = this.Name };
    internal LocalizeDraft Clone() => (LocalizeDraft)MemberwiseClone();
}

public sealed class StringTableReadOnlySnapshot
{
    private readonly StringTableDraft source;
    private StringTableReadOnlySnapshot(StringTableAsset table) => source = new(table);
    public string? Name => source.Name;
    public int RowCount => source.RowCount;
    public int ColumnCount => source.ColumnCount;
    public IReadOnlyList<StringTableCellDraft> Cells => source.Cells;

    public static StringTableReadOnlySnapshot CaptureResolvedProvider(AssetEditorSession editorSession)
    {
        ArgumentNullException.ThrowIfNull(editorSession);
        return new(editorSession.Definition as StringTableAsset ??
            throw new InvalidDataException("The selected provider is not a StringTable definition."));
    }
}

public sealed class LocalizeReadOnlySnapshot
{
    private LocalizeReadOnlySnapshot(LocalizeAsset asset) => (Name, Value) = (asset.Name, asset.Value);
    public string? Name { get; }
    public string? Value { get; }

    public static LocalizeReadOnlySnapshot CaptureResolvedProvider(AssetEditorSession editorSession)
    {
        ArgumentNullException.ThrowIfNull(editorSession);
        return new(editorSession.Definition as LocalizeAsset ??
            throw new InvalidDataException("The selected provider is not a Localize definition."));
    }
}

internal sealed class StringTableAdapter : AssetAuthoringAdapter<StringTableAsset, StringTableDraft>
{
    public override XAssetType AssetType => XAssetType.StringTable;
    public override StringTableAsset CreateDefinition(StringTableDraft value) => value.ToAsset();
    public override StringTableDraft CreateDraft(StringTableAsset value) => new(value);
    public override StringTableDraft CloneDraft(StringTableDraft value) => value.Clone();
    public override bool SemanticallyEquals(StringTableDraft left, StringTableDraft right) =>
        (left.Name, left.RowCount, left.ColumnCount) == (right.Name, right.RowCount, right.ColumnCount)
        && Enumerable.SequenceEqual(left.Cells, right.Cells);
}

internal sealed class LocalizeAdapter : AssetAuthoringAdapter<LocalizeAsset, LocalizeDraft>
{
    public override XAssetType AssetType => XAssetType.Localize;
    public override LocalizeAsset CreateDefinition(LocalizeDraft value) => value.ToAsset();
    public override LocalizeDraft CreateDraft(LocalizeAsset value) => new(value);
    public override LocalizeDraft CloneDraft(LocalizeDraft value) => value.Clone();
    public override bool SemanticallyEquals(LocalizeDraft left, LocalizeDraft right) =>
        (left.Name, left.Value) == (right.Name, right.Value);
}

internal sealed class RawFileAdapter : AssetAuthoringAdapter<RawFileAsset, RawFileDraft>
{
    public override XAssetType AssetType => XAssetType.RawFile;
    public override RawFileAsset CreateDefinition(RawFileDraft value) => value.ToAsset();
    public override RawFileDraft CreateDraft(RawFileAsset value) => new(value);
    public override RawFileDraft CloneDraft(RawFileDraft value) => value.Clone();
    public override bool SemanticallyEquals(RawFileDraft left, RawFileDraft right) =>
        (left.OriginalName, left.Mode, left.HasBuffer, left.CompressedLength, left.UncompressedLength) ==
        (right.OriginalName, right.Mode, right.HasBuffer, right.CompressedLength, right.UncompressedLength)
        && left.GetSerializedPayloadCopy().AsSpan().SequenceEqual(right.GetSerializedPayloadCopy());
}
