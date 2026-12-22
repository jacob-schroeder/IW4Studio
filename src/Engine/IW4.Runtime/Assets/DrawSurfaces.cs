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
        var m = (MaterialAsset)item.Asset;
        var lit = graph.GetTechnique(m, LitTechniqueSlot);
        var emissive = graph.GetTechnique(m, EmissiveTechniqueSlot);
        var pass = (lit ?? emissive)?.Passes.FirstOrDefault();
        var args = MaterialStableArgumentResolver.GetStableArguments(pass);
        return keys[item] = new(m, lit != null, emissive != null, GetStandardPrepassSortKey(m, graph),
            (m.StateFlags & MaterialStateFlags.WritesDepth) != 0, pass?.PixelShader?.Name ?? "",
            pass?.VertexShader?.Name ?? "", graph.GetTechniqueSet(m)?.Name ?? "",
            MaterialStableArgumentResolver.GetCodePixelConstantIndices(args), MaterialStableArgumentResolver.ResolvePixelConstants(m, args));
    }

    public int Compare(XAssetPoolEntry? x, XAssetPoolEntry? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x == null || y == null) return x == null ? -1 : 1;
        var a = SortKey(x);
        var b = SortKey(y);
        int order = a.Source.Info.SortKey.CompareTo(b.Source.Info.SortKey);
        if (order == 0) order = a.Lit ? b.Lightmap.CompareTo(a.Lightmap) : b.Emissive.CompareTo(a.Emissive);
        if (order == 0) order = a.Prepass.CompareTo(b.Prepass);
        if (order == 0) order = b.Depth.CompareTo(a.Depth);
        if (order == 0 && a.Present && b.Present)
        {
            order = string.CompareOrdinal(a.Pixel, b.Pixel);
            if (order == 0 && (!a.Lit || a.Depth)) order = CompareConstants(a, b);
            if (order == 0) order = string.CompareOrdinal(a.Vertex, b.Vertex);
        }
        if (order == 0) order = string.CompareOrdinal(a.Set, b.Set);
        return order != 0 ? order : string.CompareOrdinal(a.Source.Info.Name ?? "", b.Source.Info.Name ?? "");
    }

    static int CompareConstants(Key a, Key b)
    {
        int order = a.Indices.Length.CompareTo(b.Indices.Length);
        if (order == 0) order = a.Indices.AsSpan().SequenceCompareTo(b.Indices);
        if (order == 0) order = a.Values.Length.CompareTo(b.Values.Length);
        for (int i = 0; order == 0 && i < a.Values.Length; ++i)
        {
            var p = a.Values[i];
            var q = b.Values[i];
            order = (p.Destination, p.Value.X, p.Value.Y, p.Value.Z, p.Value.W)
                .CompareTo((q.Destination, q.Value.X, q.Value.Y, q.Value.Z, q.Value.W));
        }
        return order;
    }
}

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
        var sorted = activeEntries.Where(e => e is { AssetType: XAssetType.Material,
            IsReferencePlaceholder: false, Asset: MaterialAsset }).ToArray();
        if (sorted.Length > GfxDrawSurf.MaterialSortedIndexMask + 1)
            throw new InvalidDataException($"default_mp materialSortedIndex is 13 bits, but {sorted.Length} canonical materials are registered.");
        var graph = new MaterialGraphResolver(assetPool);
        Array.Sort(sorted, new MaterialEntryComparer(graph));
        int position = 0;
        foreach (var item in sorted)
        {
            var m = (MaterialAsset)item.Asset;
            var surf = Encode(m, position++, graph);
            m.Info.DrawSurf = new GfxDrawSurf(surf);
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

    static ulong Encode(MaterialAsset m, int index, MaterialGraphResolver graph) =>
        ((ulong)index << GfxDrawSurf.MaterialSortedIndexShift) |
        ((ulong)(byte)m.Info.SortKey << GfxDrawSurf.PrimarySortKeyShift) |
        ((ulong)(byte)GetStandardPrepassSortKey(m, graph) << GfxDrawSurf.PrepassShift) |
        ((ulong)(byte)(m.Info.GameFlags & MaterialGameFlags.ShadowCasterRouteMask) >> 6 << GfxDrawSurf.CustomIndexShift);

    internal static MaterialPrepassType GetStandardPrepassSortKey(MaterialAsset material, MaterialGraphResolver resolver)
    {
        var depth = resolver.GetTechnique(material, (int)MaterialTechniqueType.DepthPrepass);
        if (depth == null || (material.StateFlags & MaterialStateFlags.Decal) != 0) return MaterialPrepassType.None;
        return (depth.Flags & MaterialTechniqueFlags.ZPrepass) == 0 ? MaterialPrepassType.Alpha : MaterialPrepassType.Standard;
    }

    internal static MaterialShaderAsset? GetShader(MaterialPassAsset pass, MaterialShaderKind kind, MaterialGraphResolver resolver) =>
        kind == MaterialShaderKind.Vertex ? pass.VertexShader : pass.PixelShader;
}
