using System.Numerics;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Codecs.GfxMap;
using IW4.Radiant.Desktop.Editing;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal sealed class MapSurfaceRecovery(GfxWorldAsset gfx, MapBrushRecovery brushes, TerrainMaterialRecovery materials)
{
    private readonly Dictionary<string, string[]> _layerMaterials = new(StringComparer.Ordinal);
    private readonly List<string> _editorLayers = [];
    private readonly byte[] _positions = gfx.WorldDraw.VertexData.PackedVertices as byte[] ??
        gfx.WorldDraw.VertexData.PackedVertices.ToArray();
    private readonly byte[] _layers = gfx.WorldDraw.VertexLayerData.PackedLayerData as byte[] ??
        gfx.WorldDraw.VertexLayerData.PackedLayerData.ToArray();

    internal void Recover(ClipMapAsset clip, MapDocument map, IReadOnlyDictionary<int, MapEntity> brushModels,
        Action<string> warning)
    {
        var world = map.World;
        var owners = new MapEntity?[gfx.Dpvs.Surfaces.Count];
        foreach (var (modelIndex, entity) in brushModels)
        {
            if ((uint)modelIndex >= (uint)gfx.Models.Count)
                throw new InvalidDataException($"Missing render brush model *{modelIndex}.");
            var model = gfx.Models[modelIndex];
            if (model.SurfaceCount == 0) continue;
            if (model.StartSurfIndex + model.SurfaceCount > owners.Length)
                throw new InvalidDataException($"Brush model *{modelIndex} has invalid surface bounds.");
            Array.Fill(owners, entity, model.StartSurfIndex, model.SurfaceCount);
        }

        var terrain = new TerrainCollisionRecovery(clip);
        int skipped = 0;
        var unresolved = new HashSet<string>(StringComparer.Ordinal);
        var surfaces = D3dbspGfxCodec.EnumerateSourceSurfaces(gfx)
            .Select((entry, index) => (entry.Surface, entry.LayerStride, Index: index));
        foreach (var group in surfaces.GroupBy(row => owners[row.Index] ?? world))
        {
            MapEntity owner = group.Key;
            var transform = Matrix4x4.Identity;
            if (owner != world)
            {
                owner.TryGetOrigin(out var origin);
                transform = EntityOrientation.Rotation(owner) * Matrix4x4.CreateTranslation(origin);
            }

            var matcher = new BrushFaceMatcher(owner, brushes);
            var batches = new List<MapSurfaceBatch>();
            foreach (var material in group.GroupBy(row => (
                Name: row.Surface.Material?.Info.Name?.TrimStart(','),
                Format: row.Surface.Material?.TechniqueSet?.WorldVertexFormat ?? MaterialWorldVertexFormat.MTL_WORLDVERT_TEX_1_NRM_1)))
            {
                var (name, format) = material.Key;
                if (string.IsNullOrWhiteSpace(name))
                    throw new InvalidDataException($"Surface {material.First().Index} has no material name.");
                var batch = ReadBatch(name, material, format, transform);
                skipped += batch.MatchCollision(owner == world ? terrain : null);
                matcher.Attach(batch);
                batches.Add(batch);
            }

            MeshBrushRecovery.Recover(owner, batches);
            foreach (var batch in batches)
            {
                RecoveredTerrainLayer[] layers = batch.HasExtraLayers ? ResolveLayers(map, batch) : [];
                if (batch.HasExtraLayers && layers.Length == 0) unresolved.Add(batch.Material);
                new MapMeshRecovery(batch.Vertices, batch.Indices, batch.Used, batch.Collision, gfx.WorldDraw.Lightmaps)
                    .AppendTo(owner, batch.Material, layers, owner == world ? terrain : null);
            }
        }
        if (skipped > 0) warning($"Omitted {skipped} zero-area render triangles.");
        if (unresolved.Count > 0)
            warning($"Kept only base UVs for {unresolved.Count} unsupported layered materials including {string.Join(", ", unresolved.Take(5))}.");
        terrain.AppendUnmatched(map, warning);
    }

    private RecoveredTerrainLayer[] ResolveLayers(MapDocument map, MapSurfaceBatch batch)
    {
        if (!_layerMaterials.TryGetValue(batch.Material, out string[]? names))
        {
            names = materials.Resolve(batch.Material);
            _layerMaterials.Add(batch.Material, names);
        }
        if (names.Length < 2 || D3dbspGfxCodec.LayerTextureOffset(batch.Format, names.Length - 1) is null)
            return [];

        var layers = new RecoveredTerrainLayer[names.Length];
        for (int slot = 0; slot < layers.Length; slot++)
        {
            int offset = D3dbspGfxCodec.LayerTextureOffset(batch.Format, slot)
                ?? throw new InvalidDataException($"Missing UVs for layer {slot} of '{batch.Material}'.");
            if (slot == _editorLayers.Count)
                _editorLayers.Add(RecoveredMapLayers.CreateTerrainLayer(map, slot));
            layers[slot] = new(names[slot], _editorLayers[slot], offset);
        }
        return layers;
    }

    private MapSurfaceBatch ReadBatch(string material, IEnumerable<(GfxSurface Surface, int LayerStride, int Index)> rows,
        MaterialWorldVertexFormat format, Matrix4x4 transform)
    {
        var vertices = new List<MapSurfaceVertex>();
        var indices = new List<int>();
        var firstCorner = new Dictionary<Vector3, int>();
        var nextCorner = new List<int>();
        foreach (var (surface, stride, index) in rows)
        {
            var range = surface.Triangles;
            byte lightmapPage = D3dbspGfxCodec.SourceLightmapIndex(surface);
            int first = checked((int)range.MinVertexIndex);
            var local = new int[range.VertexCount];
            for (int i = 0; i < local.Length; i++)
            {
                int vertex = first + i;
                int layerOffset = checked(range.VertexLayerData + vertex * stride);
                var point = MapSurfaceVertex.Read(
                    _positions.AsSpan(checked((range.BaseVertex + vertex) * WorldVertexCodec.PositionStride)),
                    _layers.AsMemory(layerOffset, stride), lightmapPage, transform);
                local[i] = Weld(point);
            }
            // Reverse the clockwise PS3 index order written by BrushRenderCompiler.
            for (int start = 0; start < range.TriCount * 3; start += 3)
            for (int j = 0; j < 3; j++)
            {
                int corner = gfx.WorldDraw.Indices[range.BaseIndex + start + (3 - j) % 3] - first;
                if ((uint)corner >= (uint)local.Length)
                    throw new InvalidDataException($"Surface {index} has an out-of-range vertex index.");
                indices.Add(local[corner]);
            }
        }
        return new MapSurfaceBatch(material, vertices.ToArray(), indices.ToArray(), format);

        int Weld(MapSurfaceVertex point)
        {
            // Most positions have just one corner. Chain only the variants
            // at a seam without allocating a list for each vertex.
            int first = firstCorner.GetValueOrDefault(point.Position, -1);
            for (int candidate = first; candidate >= 0; candidate = nextCorner[candidate])
                if (vertices[candidate].CanShareCorner(point)) return candidate;
            firstCorner[point.Position] = vertices.Count;
            nextCorner.Add(first);
            vertices.Add(point);
            return vertices.Count - 1;
        }
    }
}
