using IW4.Render.Execution;
using IW4.Render.Lighting;
using IW4.Render.Materials;

namespace IW4.Render.EditorPreview;

internal readonly record struct MapRenderGenericMaterialFallbackContract(
    int ColorInputLinearizationMask,
    bool UsesStaticModelLighting,
    bool StaticModelLightingAddsDirectionalDiffuse,
    bool StaticModelLightingAddsDirectionalSpecular)
{
    internal static MapRenderGenericMaterialFallbackContract Create(
        bool isStaticModel,
        ShaderExecutionContract execution,
        IReadOnlyList<MaterialColorLayer> colorLayers)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(colorLayers);

        int colorInputLinearizationMask =
            MapRenderGenericMaterialColorInputContract
                .ResolveLinearizationMask(
                    execution,
                    colorLayers,
                    MapRenderScene.MaxColorLayerCount);
        MapRenderStaticModelLightingContract lightingContract = default;
        bool usesStaticModelLighting =
            isStaticModel &&
            MapRenderStaticModelLightingContract.TryCreate(
                execution,
                out lightingContract);
        return new MapRenderGenericMaterialFallbackContract(
            colorInputLinearizationMask,
            usesStaticModelLighting,
            usesStaticModelLighting &&
                lightingContract.AddsDirectionalDiffuse,
            usesStaticModelLighting &&
                lightingContract.AddsDirectionalSpecular);
    }
}
