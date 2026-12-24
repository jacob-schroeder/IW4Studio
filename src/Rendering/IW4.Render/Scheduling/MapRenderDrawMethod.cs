using IW4.Game.Assets.Material;

namespace IW4.Render.Scheduling;

/// <summary>
/// Managed view of the PS3 0x0C-byte header and its 13-by-7 technique table.
/// </summary>
public sealed class MapRenderDrawMethod
{
    internal const int PageCount = 13;
    internal const int VariantCount = 7;
    internal const int PageLength = 0x100;
    internal const int TechniqueTableLength = PageCount * VariantCount;
    internal const int AlternateVariantDelta = 3;

    private readonly byte[] _techniqueTable;

    internal MapRenderDrawMethod(
        MapRenderDrawSceneMode drawScene,
        int baseTechnique,
        int emissiveTechnique,
        byte[] techniqueTable)
    {
        ArgumentNullException.ThrowIfNull(techniqueTable);
        if (techniqueTable.Length != TechniqueTableLength)
        {
            throw new ArgumentException(
                "Invalid draw-method technique-table length.",
                nameof(techniqueTable));
        }

        DrawScene = drawScene;
        BaseTechnique = baseTechnique;
        EmissiveTechnique = emissiveTechnique;
        _techniqueTable = techniqueTable.ToArray();
    }

    public MapRenderDrawSceneMode DrawScene { get; }

    public int BaseTechnique { get; }

    public int EmissiveTechnique { get; }

    public ReadOnlySpan<byte> GetTechniqueRow(
        GfxDrawSurfSurfaceType surfaceType)
    {
        int pageIndex = (int)surfaceType;
        if ((uint)pageIndex >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(surfaceType));

        return _techniqueTable.AsSpan(
            pageIndex * VariantCount,
            VariantCount);
    }
}
