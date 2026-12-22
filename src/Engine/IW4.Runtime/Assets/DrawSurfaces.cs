using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Zone;
using IW4.Runtime.Database;
using static IW4.Runtime.Assets.MaterialPostLoadProcessor;
using static System.Buffers.Binary.BinaryPrimitives;

namespace IW4.Runtime.Assets;

internal sealed class MaterialEntryComparer : IComparer<XAssetPoolEntry>
{
    readonly MaterialGraphResolver graph;
    readonly Dictionary<XAssetPoolEntry, Key> keys = new(ReferenceEqualityComparer.Instance);
    public MaterialEntryComparer(MaterialGraphResolver resolver) =>
        graph = resolver ?? throw new ArgumentNullException(nameof(resolver));

    record Key(MaterialAsset Source, bool Lit, bool Emissive, MaterialPrepassType Prepass, bool Depth,
        string Pixel, string Vertex, string Set, ushort[] Indices, ResolvedConstant[] Values)
    {
        public bool Lightmap => (Source.Info.GameFlags & MaterialGameFlags.HasLightmap) != 0;
        public bool Present => Lit || Emissive;
    }

    Key SortKey(XAssetPoolEntry item)
    {
        if (keys.TryGetValue(item, out var saved)) return saved;
        var material = (MaterialAsset)item.Asset;
        var lit = graph.GetTechnique(material, LitTechniqueSlot);
        var emissive = graph.GetTechnique(material, EmissiveTechniqueSlot);
        var pass = (lit ?? emissive)?.Passes.FirstOrDefault();
        var args = MaterialStableArgumentResolver.GetStableArguments(pass);
        return keys[item] = new(material, lit != null, emissive != null, GetStandardPrepassSortKey(material, graph),
            (material.StateFlags & MaterialStateFlags.WritesDepth) != 0, pass?.PixelShader?.Name ?? "",
            pass?.VertexShader?.Name ?? "", graph.GetTechniqueSet(material)?.Name ?? "",
            MaterialStableArgumentResolver.GetCodePixelConstantIndices(args), MaterialStableArgumentResolver.ResolvePixelConstants(material, args));
    }

    public int Compare(XAssetPoolEntry? x, XAssetPoolEntry? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x == null || y == null) return x == null ? -1 : 1;
        var left = SortKey(x);
        var right = SortKey(y);
        int order = left.Source.Info.SortKey.CompareTo(right.Source.Info.SortKey);
        if (order == 0) order = left.Lit ? right.Lightmap.CompareTo(left.Lightmap) : right.Emissive.CompareTo(left.Emissive);
        if (order == 0) order = left.Prepass.CompareTo(right.Prepass);
        if (order == 0) order = right.Depth.CompareTo(left.Depth);
        if (order == 0 && left.Present && right.Present)
        {
            order = string.CompareOrdinal(left.Pixel, right.Pixel);
            if (order == 0 && (!left.Lit || left.Depth)) order = CompareConstants(left, right);
            if (order == 0) order = string.CompareOrdinal(left.Vertex, right.Vertex);
        }
        if (order == 0) order = string.CompareOrdinal(left.Set, right.Set);
        return order != 0 ? order : string.CompareOrdinal(left.Source.Info.Name ?? "", right.Source.Info.Name ?? "");
    }

    // Compare stable argument tails by source index, then destination and float components.
    static int CompareConstants(Key left, Key right)
    {
        int order = left.Indices.Length.CompareTo(right.Indices.Length);
        if (order == 0) order = left.Indices.AsSpan().SequenceCompareTo(right.Indices);
        if (order == 0) order = left.Values.Length.CompareTo(right.Values.Length);
        for (int i = 0; order == 0 && i < left.Values.Length; ++i)
        {
            var leftValue = left.Values[i];
            var rightValue = right.Values[i];
            order = (leftValue.Destination, leftValue.Value.X, leftValue.Value.Y, leftValue.Value.Z, leftValue.Value.W)
                .CompareTo((rightValue.Destination, rightValue.Value.X, rightValue.Value.Y, rightValue.Value.Z, rightValue.Value.W));
        }
        return order;
    }
}

// Rebuild material ordering and replace staged draw-surface values with runtime keys.
public static class MaterialPostLoadProcessor
{
    internal const int LitTechniqueSlot = (int)MaterialTechniqueType.Lit,
        EmissiveTechniqueSlot = (int)MaterialTechniqueType.Emissive;

    public static void RebuildDrawSurfs(XAssetPool assetPool)
    {
        ArgumentNullException.ThrowIfNull(assetPool);
        RebuildDrawSurfs(assetPool, assetPool.Entries);
    }

    internal static void RebuildDrawSurfs(XAssetPool assetPool, IReadOnlyCollection<XAssetPoolEntry> activeEntries)
    {
        ArgumentNullException.ThrowIfNull(assetPool);
        ArgumentNullException.ThrowIfNull(activeEntries);
        var sorted = activeEntries.Where(entry => entry is { AssetType: XAssetType.Material,
            IsReferencePlaceholder: false, Asset: MaterialAsset }).ToArray();
        if (sorted.Length > GfxDrawSurf.MaterialSortedIndexMask + 1)
            throw new InvalidDataException($"default_mp materialSortedIndex is 13 bits, but {sorted.Length} canonical materials are registered.");
        var graph = new MaterialGraphResolver(assetPool);
        Array.Sort(sorted, new MaterialEntryComparer(graph));
        int position = 0;
        foreach (var item in sorted)
        {
            var material = (MaterialAsset)item.Asset;
            var surf = Encode(material, position++, graph);
            material.Info.DrawSurf = new GfxDrawSurf(surf);
            item.SourceBlocks?.WriteUInt64(item.StagingAddress.Add(8), surf);
            if (item.HeaderBytes.Length >= 16) WriteUInt64BigEndian(item.HeaderBytes.AsSpan(8), surf);
        }
    }

    public static ulong PackDrawSurf(MaterialAsset material, int sortedIndex, XAssetPool assetPool)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(assetPool);
        if ((uint)sortedIndex > GfxDrawSurf.MaterialSortedIndexMask) throw new ArgumentOutOfRangeException(nameof(sortedIndex));
        byte key = (byte)material.Info.SortKey;
        if (key > 63) throw new InvalidDataException($"Material '{material.Info.Name}' has invalid 6-bit sort key {key}.");
        return Encode(material, sortedIndex, new MaterialGraphResolver(assetPool));
    }

    static ulong Encode(MaterialAsset material, int index, MaterialGraphResolver graph) =>
        ((ulong)index << GfxDrawSurf.MaterialSortedIndexShift) |
        ((ulong)(byte)material.Info.SortKey << GfxDrawSurf.PrimarySortKeyShift) |
        ((ulong)(byte)GetStandardPrepassSortKey(material, graph) << GfxDrawSurf.PrepassShift) |
        ((ulong)(byte)(material.Info.GameFlags & MaterialGameFlags.ShadowCasterRouteMask) >> 6 << GfxDrawSurf.CustomIndexShift);

    internal static MaterialPrepassType GetStandardPrepassSortKey(MaterialAsset material, MaterialGraphResolver resolver)
    {
        var depth = resolver.GetTechnique(material, (int)MaterialTechniqueType.DepthPrepass);
        if (depth == null || (material.StateFlags & MaterialStateFlags.Decal) != 0) return MaterialPrepassType.None;
        return (depth.Flags & MaterialTechniqueFlags.ZPrepass) == 0 ? MaterialPrepassType.Alpha : MaterialPrepassType.Standard;
    }

    internal static MaterialShaderAsset? GetShader(MaterialPassAsset pass, MaterialShaderKind kind, MaterialGraphResolver resolver) =>
        kind == MaterialShaderKind.Vertex ? pass.VertexShader : pass.PixelShader;
}
