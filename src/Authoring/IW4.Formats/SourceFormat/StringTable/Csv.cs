using System.Text;
using IW4.Game.Assets.StringTable;

namespace IW4.Formats.SourceFormat.StringTable;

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
                var s = i >= values.Count ? "" : values[i];
                result[pos++] = new() { String = s, Hash = StringTableCell.CalculateHash(s) };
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
        return new SourceOutput(sourceDirectory).WriteTextBatch([(path, w => Emit(w, asset))]);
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
        int h = asset.RowCount, w = asset.ColumnCount;
        if (h < 0 || w < 0) throw new InvalidDataException($"{label} has negative dimensions {h}x{w}.");
        int count;
        try { count = asset.CellCount; }
        catch (OverflowException e) { throw new InvalidDataException($"{label} dimensions overflow its cell count.", e); }
        if (count != asset.Cells.Count)
            throw new InvalidDataException($"{label} has {asset.Cells.Count} cells; expected {count}.");
        for (int i = 0; i < count; ++i)
        {
            var cell = asset.Cells[i] ?? throw new InvalidDataException($"{label} cell {i} is null.");
            if (cell.String?.Contains('\0') == true)
                throw new InvalidDataException($"{label} cell {i} contains an embedded null.");
        }
        if (standalone && (h == 0 ^ w == 0))
            throw new InvalidDataException($"{label} has dimensions that CSV cannot represent.");
        return path;
    }

    private static void Emit(TextWriter output, StringTableAsset table)
    {
        int pos = 0;
        for (int r = 0; r < table.RowCount; ++r)
        {
            for (int c = 0; c < table.ColumnCount; ++c)
            {
                if (c > 0) output.Write(',');
                var s = table.Cells[pos++].String ?? "";
                if (s.AsSpan().ContainsAny(",\r\n\""))
                {
                    output.Write('"');
                    output.Write(s.Replace("\"", "\"\""));
                    output.Write('"');
                }
                else output.Write(s);
            }
            output.WriteLine();
        }
    }
}
