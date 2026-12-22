using System.Text;
using IW4.Game.Assets.StringTable;

namespace IW4.Formats.SourceFormat.StringTable;

// The OpenAssetTools CSV format treats every record as data. Cell hashes are recomputed on import.
public sealed class StringTableExchange
{
    public StringTableAsset ReadCsv(TextReader reader, string? assetName, bool allowEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var text = new StringBuilder();
        var rows = new List<List<string>>();
        int width = 0, line = 1;
        int next = reader.Read();
        while (next >= 0)
        {
            List<string> values = [];
            while (true)
            {
                text.Clear();
                if (next == '"')
                {
                    while (true)
                    {
                        next = reader.Read();
                        if (next < 0) throw Error("has an unterminated quoted field");
                        if (next == '"')
                        {
                            if (reader.Peek() != '"') break;
                            reader.Read();
                        }
                        if (next == 0) throw Error("contains an embedded null");
                        text.Append((char)next);
                        if (next is '\n' or '\r') AdvanceLine(true);
                    }
                    next = reader.Read();
                    if (next == 0) throw Error("contains an embedded null");
                    if (!AtEnd()) throw Error("has characters after a closing quote");
                }
                else
                {
                    while (!AtEnd())
                    {
                        if (next == '"') throw Error("has a quote in an unquoted field");
                        if (next == 0) throw Error("contains an embedded null");
                        text.Append((char)next);
                        next = reader.Read();
                    }
                }
                values.Add(text.ToString());
                if (next != ',') break;
                next = reader.Read();
            }

            rows.Add(values);
            width = Math.Max(width, values.Count);
            if (next < 0) break;
            AdvanceLine(false);
            next = reader.Read();
        }

        if (!allowEmpty && rows.Count == 0) throw new InvalidDataException("CSV file contains no rows.");
        var result = new StringTableCell[checked(width * rows.Count)];
        int pos = 0;
        foreach (var values in rows)
            for (int i = 0; i < width; ++i)
            {
                var value = i >= values.Count ? "" : values[i];
                result[pos++] = new() { String = value, Hash = StringTableCell.CalculateHash(value) };
            }

        return new() { Name = assetName, RowCount = rows.Count, ColumnCount = width, Cells = result };

        bool AtEnd() => next is < 0 or ',' or '\r' or '\n';

        InvalidDataException Error(string message) => new($"CSV record {rows.Count + 1}, line {line} {message}.");

        void AdvanceLine(bool preserve)
        {
            ++line;
            if (next != '\r' || reader.Peek() != '\n') return;
            reader.Read();
            if (preserve) text.Append('\n');
        }
    }

    public IReadOnlyList<string> Unlink(string sourceDirectory, StringTableAsset asset)
    {
        var path = ValidateTable(asset, false);
        return new SourceOutput(sourceDirectory).WriteTextBatch([(path, writer => Emit(writer, asset))]);
    }

    public void WriteCsv(TextWriter writer, StringTableAsset asset)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ValidateTable(asset, true);
        Emit(writer, asset);
    }

    private static string ValidateTable(StringTableAsset asset, bool standalone)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var path = SourceOutput.NormalizeOwnedAssetName(asset.Name, "StringTable");
        var label = $"StringTable '{path}'";
        int rowCount = asset.RowCount, columnCount = asset.ColumnCount;
        if (rowCount < 0 || columnCount < 0) throw new InvalidDataException($"{label} has negative dimensions {rowCount}x{columnCount}.");
        int count;
        try { count = asset.CellCount; }
        catch (OverflowException error) { throw new InvalidDataException($"{label} dimensions overflow its cell count.", error); }
        if (count != asset.Cells.Count)
            throw new InvalidDataException($"{label} has {asset.Cells.Count} cells; expected {count}.");
        for (int i = 0; i < count; ++i)
        {
            var cell = asset.Cells[i] ?? throw new InvalidDataException($"{label} cell {i} is null.");
            if (cell.String?.Contains('\0') == true)
                throw new InvalidDataException($"{label} cell {i} contains an embedded null.");
        }
        if (standalone && (rowCount == 0 ^ columnCount == 0))
            throw new InvalidDataException($"{label} has dimensions that CSV cannot represent.");
        return path;
    }

    private static void Emit(TextWriter output, StringTableAsset table)
    {
        int pos = 0;
        for (int row = 0; row < table.RowCount; ++row)
        {
            for (int column = 0; column < table.ColumnCount; ++column)
            {
                if (column > 0) output.Write(',');
                var value = table.Cells[pos++].String ?? "";
                if (value.AsSpan().ContainsAny(",\r\n\""))
                {
                    output.Write('"');
                    output.Write(value.Replace("\"", "\"\""));
                    output.Write('"');
                }
                else output.Write(value);
            }
            output.WriteLine();
        }
    }
}
