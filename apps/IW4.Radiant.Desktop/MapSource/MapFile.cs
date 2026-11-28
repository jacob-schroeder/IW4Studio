using System.Text;
using IW4.Radiant.Desktop.MapSource.Parsing;

namespace IW4.Radiant.Desktop.MapSource;

internal static class MapFile
{
    public static MapDocument Read(string path, List<int>? skippedFaceLines = null, bool allowAdditionalWorldspawns = false)
    {
        try
        {
            return Parse(File.ReadAllText(path, new UTF8Encoding(false, true)), path, skippedFaceLines, allowAdditionalWorldspawns);
        }
        catch (DecoderFallbackException exception)
        {
            throw new FormatException($"{Path.GetFileName(path)}: The source contains invalid text encoding; convert it to UTF-8 before opening.", exception);
        }
    }

    private static MapDocument Parse(string contents, string path, List<int>? skippedFaceLines = null, bool allowAdditionalWorldspawns = false)
    {
        try { return new MapReader(contents, skippedFaceLines).Read(allowAdditionalWorldspawns); }
        catch (FormatException exception)
        {
            throw new FormatException($"{Path.GetFileName(path)}: {exception.Message}", exception);
        }
    }

    public static void Write(MapDocument document, string path) => Write(MapWriter.Serialize(document), path);

    internal static MapDocument WriteSnapshot(MapDocument document, string path, out string contents)
    {
        contents = MapWriter.Serialize(document);
        Write(contents, path);
        return Parse(contents, path);
    }

    private static void Write(string contents, string path)
    {
        string destination = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(destination) ?? ".",
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false, true), leaveOpen: true))
                    writer.Write(contents);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
