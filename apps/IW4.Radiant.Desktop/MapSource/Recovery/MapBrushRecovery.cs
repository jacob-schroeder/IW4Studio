using System.Numerics;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Material;
using IW4.Game.Math;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal sealed class MapBrushRecovery
{
    private readonly Dictionary<MapFace, string> _visibleMaterials = [];
    private readonly HashSet<string> _skyMaterials = new(StringComparer.Ordinal);
    internal IReadOnlySet<string> SkyMaterials => _skyMaterials;

    internal MapBrushRecovery(GfxWorldAsset gfx)
    {
        foreach (var surface in gfx.Dpvs.Surfaces)
            if (surface.Material?.Info is { Name: { } name } info && (info.GameFlags & MaterialGameFlags.Sky) != 0)
                _skyMaterials.Add(name.TrimStart(','));
    }

    internal bool HasVisibleMaterial(MapFace face) => _visibleMaterials.ContainsKey(face);

    internal bool MatchesMaterial(MapFace face, string material)
    {
        if (!_visibleMaterials.TryGetValue(face, out var name)) return false;
        if (name == material) return true;
        // Clip materials can use the bare world name.
        int separator = material.IndexOf('/');
        return separator > 0 && material.AsSpan(0, separator) is "w" or "wc" &&
            material.AsSpan(separator + 1).SequenceEqual(name);
    }

    internal void Recover(ClipMapAsset clip, MapDocument map,
        IReadOnlyDictionary<int, MapEntity> brushModels, Action<string> warning)
    {
        var approximatedContents = new SortedSet<uint>();
        var worldBrushes = new SortedSet<ushort>();
        for (int index = 0; index < clip.Leafs.Count; index++)
        {
            CLeaf leaf = clip.Leafs[index];
            if (leaf.LeafBrushNode != 0)
                worldBrushes.UnionWith(ReadLeafBrushes(clip, leaf, $"Collision leaf {index}", warning));
        }
        for (int index = 1; index < clip.CModels.Count; index++)
        {
            string model = $"Collision model *{index}";
            IReadOnlyList<ushort> brushes = ReadLeafBrushes(clip, clip.CModels[index].Leaf, model, warning);
            if (brushes.Count == 0) continue;
            // Entity brushes are model-local even when a world leaf also references the row.
            worldBrushes.ExceptWith(brushes);
            if (!brushModels.TryGetValue(index, out MapEntity? entity))
            {
                warning($"Collision model *{index} has {brushes.Count} brushes without an owning entity.");
                continue;
            }
            if (!entity.TryGetOrigin(out Vector3 origin) && entity.Properties.ContainsKey("origin"))
            {
                warning($"Collision model *{index} has an invalid entity origin.");
                continue;
            }

            Matrix4x4 world;
            try
            {
                // BrushCollisionCompiler stores entity brushes relative to their origin and orientation.
                // Stage rows translate their geometry and carry no engine rotation.
                world = entity.ClassName == "stage" ? Matrix4x4.Identity : EntityOrientation.Rotation(entity);
                world.Translation = origin;
            }
            catch (ArgumentException exception)
            {
                warning($"Collision model *{index} has an invalid entity orientation. {exception.Message}");
                continue;
            }
            foreach (ushort brush in brushes)
                RecoverBrush(clip, brush, map, entity, world, model, approximatedContents, warning);
        }

        MapEntity worldspawn = map.World;
        foreach (ushort brush in worldBrushes)
            RecoverBrush(clip, brush, map, worldspawn, Matrix4x4.Identity, "World collision", approximatedContents, warning);

        foreach (int index in brushModels.Keys.Order())
            if (index >= clip.CModels.Count)
                warning($"Entity brush model *{index} is outside the collision model table.");

        if (approximatedContents.Count > 0)
            warning($"Collision contents approximated by Radiant brush types: {string.Join(", ", approximatedContents.Select(mask => $"0x{mask:X8}"))}.");
    }

    private static IReadOnlyList<ushort> ReadLeafBrushes(ClipMapAsset clip, CLeaf leaf, string description,
        Action<string> warning)
    {
        try { return D3dbspCollisionCodec.GetTerminalBrushesForEncoding(clip, leaf, description); }
        catch (InvalidDataException exception)
        {
            warning(exception.Message);
            return [];
        }
    }

    private void RecoverBrush(ClipMapAsset clip, int index, MapDocument map, MapEntity owner, Matrix4x4 world,
        string description, ISet<uint> approximatedContents, Action<string> warning)
    {
        MapBrush? brush = ReadBrush(clip, index, out double planeOffset, out var shell);
        if (brush is null)
        {
            if (shell.Length > 0 && AppendShell(map, owner, world, shell))
                warning($"{description} brush {index} was recovered as editable collision meshes instead of a solid.");
            else
                warning($"{description} brush {index} could not be recovered.");
            return;
        }

        try
        {
            if (world != Matrix4x4.Identity) brush.Transform(world, textureLock: false);
        }
        catch (ArgumentException exception)
        {
            warning($"{description} brush {index} could not be placed in world space. {exception.Message}");
            return;
        }

        if (planeOffset != 0)
            warning($"{description} brush {index} needed a {planeOffset:G4} unit plane offset to close.");
        var contents = (CollisionContents)clip.BrushContents[index];
        if (contents == CollisionContents.Sky)
        {
            // The compiled sky draw is trimmed to the inside of the enclosing
            // brushes. Radiant requires sky on all sides, including hidden ones.
            var candidates = _skyMaterials.Count == 1 ? _skyMaterials.ToArray() :
                brush.Faces.Select(face => face.Material).Where(_skyMaterials.Contains).Distinct().ToArray();
            if (candidates is [var sky])
            {
                foreach (var face in brush.Faces)
                {
                    face.Material = sky;
                    _visibleMaterials.Add(face, sky);
                }
                owner.Brushes.Add(brush);
                return;
            }
        }
        // Collision names establish the intent of a clipped face, but supply
        // no texture alignment. Keep caulk until the renderer supplies its UVs.
        foreach (var face in brush.Faces)
        {
            if (MaterialSource.IsStockTool(face.Material)) continue;
            if (contents.HasFlag(CollisionContents.Solid)) _visibleMaterials.Add(face, face.Material);
            face.Material = CaulkMaterial.Name;
        }
        BrushKind kind = contents switch
        {
            (CollisionContents)ClipBrushMaterial.Contents when brush.Faces.All(face =>
                ClipBrushMaterial.IsLadder(face.Material)) => BrushKind.Ladder,
            (CollisionContents)ClipBrushMaterial.Contents or CollisionContents.PlayerClip => BrushKind.PlayerClip,
            (CollisionContents)ClipBrushMaterial.WeaponContents => BrushKind.WeaponClip,
            _ when brush.Faces.All(face => ClipBrushMaterial.IsWeaponClip(face.Material)) => BrushKind.WeaponClip,
            _ when (contents & (CollisionContents.Solid | CollisionContents.PlayerClip | CollisionContents.Glass)) == 0
                => BrushKind.NonColliding,
            _ when contents.HasFlag(CollisionContents.Detail) => BrushKind.Detail,
            _ => BrushKind.Structural
        };
        BrushContents.Set(brush, kind);
        if (BrushContents.Compile(kind, CaulkMaterial.Contents) != (int)contents)
            approximatedContents.Add(clip.BrushContents[index]);
        owner.Brushes.Add(brush);
    }

    private static MapBrush? ReadBrush(ClipMapAsset clip, int index, out double planeOffset, out Vector3[][] shell)
    {
        planeOffset = 0;
        shell = [];
        if (index >= clip.BrushBounds.Count || index >= clip.BrushContents.Count) return null;
        var source = clip.Brushes[index];
        if (source.NumSides != source.Sides.Count || source.AxialMaterialNum.Count != 6) return null;

        var bounds = clip.BrushBounds[index];
        Vector3 center = ToVector(bounds.MidPoint);
        Vector3 extent = ToVector(bounds.HalfSize);
        bool hasAxialEdgeCounts = source.EdgeCount.Count == 6;
        var sides = new BrushHullPlane[source.Sides.Count];
        for (int side = 0; side < source.Sides.Count; side++)
        {
            var entry = source.Sides[side];
            if (entry.Plane is not { } plane) return null;
            sides[side] = new(ToVector(plane.Normal), plane.Dist, FaceMaterial(clip, entry.MaterialNum), entry.EdgeCount >= 3);
        }
        return BrushHullRecovery.Create(center - extent, center + extent, sides,
            axis => (FaceMaterial(clip, source.AxialMaterialNum[axis]), hasAxialEdgeCounts && source.EdgeCount[axis] >= 3),
            out planeOffset, out shell);
    }

    private static string FaceMaterial(ClipMapAsset clip, int index)
    {
        if ((uint)index >= (uint)clip.Materials.Count || clip.Materials[index] is not { Name: { Length: > 0 } name } material)
            return CaulkMaterial.Name;
        if (!material.SurfaceFlags.HasFlag(CollisionSurfaceFlags.NoDraw))
            return MaterialSource.IsStockTool(name) ? CaulkMaterial.Name : name.TrimStart(',');
        if (MaterialSource.IsStockTool(name) && !SpatialBrushMaterial.IsSpatial(name) && name != "trigger") return name;
        return CaulkMaterial.Name;
    }

    private static bool AppendShell(MapDocument map, MapEntity owner, Matrix4x4 world, Vector3[][] shell)
    {
        var vertices = new List<MapSurfaceVertex>();
        var indices = new List<int>();
        foreach (var face in shell)
        {
            int start = vertices.Count;
            foreach (var point in face)
                vertices.Add(new MapSurfaceVertex(Vector3.Transform(point, world), Vector2.Zero, Vector2.Zero, Vector4.One));
            for (int i = 1; i < face.Length - 1; i++)
            {
                if (Vector3.Cross(face[i] - face[0], face[i + 1] - face[0]).LengthSquared() <= 1e-8f) continue;
                // InPlaneAxes produces clockwise brush windings.
                indices.Add(start);
                indices.Add(start + i + 1);
                indices.Add(start + i);
            }
        }
        if (indices.Count == 0) return false;
        MapMeshRecovery.AppendCollision(map, owner, vertices.ToArray(), indices.ToArray(), new bool[indices.Count / 3]);
        return true;
    }

    private static Vector3 ToVector(Vec3 vector) => new(vector.X, vector.Y, vector.Z);
}
