using System.Text.Json;
using IW4.Formats.SourceFormat.Material;
using IW4.Formats.XModel;
using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;

namespace IW4.Studio.Documents;

/// <summary>Stages native character material mappings and their stock shader providers for an imported model.</summary>
internal static class XModelStandaloneMaterialStager
{
    /// <param name="bootstrapDirectory">The installed Resources/Bootstrap/ps3 source directory.</param>
    public static IReadOnlyCollection<BaseAsset> Stage(XModelDraft draft, string bootstrapDirectory)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(bootstrapDirectory);
        XModelLodDraft[] importedLods = draft.LodAssembly
            .Where(lod => lod.ImportedDocument is not null).ToArray();
        if (importedLods.Length != 1)
            throw new InvalidDataException("Standalone GLB material staging requires exactly one imported XModel LOD.");
        XModelLodDraft lod = importedLods[0];
        XModelExportDocument document = lod.ImportedDocument!;

        var sources = new MaterialSourceCompiler(bootstrapDirectory);
        var mappings = new Dictionary<XModelImportAlphaMode, XModelMaterialMapping>();
        foreach (XModelImportAlphaMode mode in document.Materials
                     .Select(material => material.ImportMaterial?.AlphaMode ??
                         throw new InvalidDataException($"GLB material '{material.Name}' has no material facts."))
                     .Distinct())
        {
            (string stockModel, string stockMaterial) = mode switch
            {
                XModelImportAlphaMode.Opaque => ("mp_body_us_army_assault_a", "m/mtl_us_army_up_body_a"),
                XModelImportAlphaMode.Mask => ("mp_body_ally_sniper_ghillie_urban", "m/mtl_sniper_ghillie_urban"),
                XModelImportAlphaMode.Blend => ("head_us_army_a", "m/mtl_us_army_alpha_a"),
                _ => throw new InvalidDataException($"GLB alpha mode '{mode}' has no proven native character shader.")
            };
            ushort radius = ReadInvHigh(bootstrapDirectory, stockModel, stockMaterial);
            MaterialAsset template = sources.LoadMaterial(stockMaterial);
            RequireThreeTextures(template, stockMaterial);
            mappings.Add(mode, new XModelMaterialMapping(template, radius));
        }
        foreach (XModelExportMaterial material in document.Materials)
        {
            XModelMaterialMapping mapping = mappings[material.ImportMaterial!.AlphaMode];
            if (!XModelImportedMaterialCompiler.IsCompatibleImportTemplate(
                    material, mapping.Material, out string? blocker, standalone: true))
                throw new InvalidDataException($"GLB material '{material.Name}' cannot use stock character shader '{mapping.Material.Info.Name}': {blocker}");
        }
        for (int index = 0; index < document.Materials.Count; index++)
            draft.SetImportedMaterialMapping(lod.SlotIndex, index,
                mappings[document.Materials[index].ImportMaterial!.AlphaMode]);

        // Each owned material replaces its three texture rows. Keep the native
        // technique sets and compiled shaders, but omit stock painted images.
        return Array.AsReadOnly(sources.Assets
            .Where(asset => asset is MaterialTechniqueSetAsset or MaterialShaderAsset)
            .ToArray());
    }

    private static ushort ReadInvHigh(string bootstrapDirectory, string stockModel, string stockMaterial)
    {
        string modelPath = Path.Combine(bootstrapDirectory, "xmodel_native", stockModel + ".json");
        using JsonDocument model = JsonDocument.Parse(File.ReadAllText(modelPath));
        JsonElement materials = model.RootElement.GetProperty("materials");
        JsonElement invHigh = model.RootElement.GetProperty("invHighMipRadius");
        if (materials.GetArrayLength() != invHigh.GetArrayLength())
            throw new InvalidDataException($"Stock XModel '{stockModel}' has mismatched material and inv-high rows.");
        for (int index = 0; index < materials.GetArrayLength(); index++)
        {
            if (string.Equals(materials[index].GetString(), stockMaterial, StringComparison.Ordinal))
                return invHigh[index].GetUInt16();
        }
        throw new InvalidDataException($"Stock XModel '{stockModel}' has no '{stockMaterial}' material row.");
    }

    private static void RequireThreeTextures(MaterialAsset template, string stockMaterial)
    {
        if (template.Textures.Count != 3 ||
            template.Textures.Count(row => row.Semantic == TextureSemantic.ColorMap) != 1 ||
            template.Textures.Count(row => row.Semantic == TextureSemantic.NormalMap) != 1 ||
            template.Textures.Count(row => row.Semantic == TextureSemantic.SpecularMap) != 1)
        {
            throw new InvalidDataException($"Stock material '{stockMaterial}' no longer has the proven color, normal, and specular texture rows.");
        }
    }
}
