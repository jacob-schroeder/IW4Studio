using IW4.Formats.SourceFormat.Material;
using IW4.Radiant.Desktop.Compilation;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.MapCommands;

internal sealed class MapSourceBuildCommand : IProgress<string>
{
    public void Report(string message) => Console.Error.WriteLine(message);

    internal static int Build(string source, string library, string output, bool fastCompression)
    {
        source = Path.GetFullPath(source);
        if (!Path.GetExtension(source).Equals(".map", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a .map source file.");
        var skipped = new List<int>();
        MapDocument document = MapFile.Read(source, skipped);
        if (skipped.Count != 0)
            throw new InvalidDataException($"Degenerate brush at line {skipped[0]}.");
        XModelCatalog catalog = XModelCatalog.Read(library);
        var (materials, models) = MapBuildPipeline.ResolveBuildAssets(document, source, catalog.Resolve, ResolveMaterial);
        string destination = MapBuildPipeline.BuildAsync(document, source, materials, models, catalog.RootDirectory,
            Directory.CreateDirectory(output).FullName, fastCompression, new MapSourceBuildCommand(), CancellationToken.None)
            .GetAwaiter().GetResult();
        Console.WriteLine(destination);
        return 0;

        MaterialSource? ResolveMaterial(string name, IReadOnlyDictionary<string, WaterMaterialDefinition> water)
        {
            if (water.TryGetValue(name, out WaterMaterialDefinition? definition))
                return catalog.ResolveMaterial(definition.SourceMaterial)?.CreateAuthoredWater(definition);
            return WaterMaterialAuthoring.IsAuthoredMaterialName(name) ? null : catalog.ResolveMaterial(name);
        }
    }
}
