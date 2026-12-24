using System.Numerics;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Render.Geometry;
using IW4.Render.Geometry.XModel;
using IW4.Render.Lighting;
using IW4.Render.Scheduling.Shadows;
using IW4.Render.Transforms;
using IW4.Runtime.Assets;

namespace IW4.Render.SceneBuilding;

// Build a snapshot without writing to the engine's runtime pose, light or
// visibility arrays. Model and brush IDs occupy separate lists in ClipMap.
internal sealed class PreparedDynamicEntities
{
    private readonly List<MapRenderDynamicEntity> _entities = [];
    private readonly Dictionary<int, List<int>> _brushes = [];
    private readonly Dictionary<XModelAsset, IReadOnlyList<XModelLodGeometry>> _lods = new(ReferenceEqualityComparer.Instance);
    private readonly GfxWorldAsset _world;
    private readonly IReadOnlyList<ComPrimaryLight> _lights;

    internal IReadOnlyList<MapRenderDynamicEntity> Entities => _entities;
    internal IReadOnlyDictionary<int, List<int>> Brushes => _brushes;
    internal List<PreparedModelSource?> Models { get; } = [];
    internal PinnedModelLightingTiles LightingTiles { get; }

    internal PreparedDynamicEntities(ClipMapAsset clip, MapRenderWorldSceneSource source,
        XAssetPool assets, IReadOnlyList<D3dbspModelPlacement> destructibles,
        MapRenderStageSun? stages)
    {
        _world = source.World;
        _lights = source.SceneLights.Source?.ComWorld.PrimaryLights ?? [];
        int modelCount = clip.DynEntDefList.Count > (int)DynEntityDrawType.Model
            ? clip.DynEntDefList[(int)DynEntityDrawType.Model].Count
            : 0;
        LightingTiles = new PinnedModelLightingTiles(modelCount + destructibles.Count, ModelLightingAtlasLayout.EntryCapacity);
        Span<byte> blended = stackalloc byte[GfxLightGridColors.SerializedSize];

        AddDefinitions(clip, (int)DynEntityDrawType.Model, stages, blended);
        // Draw batches index the model prefix of Entities. Keep brushes after every model.
        foreach (var placement in destructibles)
        {
            if (assets.TryResolve(XAssetType.XModel, placement.ModelName, out XModelAsset? model) && model is not null)
                AddModel(model, ToPlacement(placement), stages, blended);
        }
        AddDefinitions(clip, (int)DynEntityDrawType.Brush, stages, blended);
    }

    private void AddDefinitions(ClipMapAsset clip, int type, MapRenderStageSun? stages, Span<byte> blended)
    {
        if (type >= clip.DynEntDefList.Count)
            return;

        var definitions = clip.DynEntDefList[type];
        for (int id = 0; id < definitions.Count; id++)
        {
            if (!TryGetPlacement(clip, type, id, out var placement))
                continue;

            DynEntityDef definition = definitions[id];
            if (type == (int)DynEntityDrawType.Brush)
                AddBrush(definition.BrushModel, placement);
            else if (definition.XModel is { } model)
                AddModel(model, placement, stages, blended);
        }
    }

    private static StaticModelPlacement ToPlacement(D3dbspModelPlacement placement)
    {
        static Vector3 Vector(IW4.Game.Math.Vec3 value) => new(value.X, value.Y, value.Z);

        return new StaticModelPlacement(Vector(placement.Origin),
            Vector(placement.Axis[0]) * placement.Scale,
            Vector(placement.Axis[1]) * placement.Scale,
            Vector(placement.Axis[2]) * placement.Scale);
    }

    private void AddModel(XModelAsset model, StaticModelPlacement placement, MapRenderStageSun? stages, Span<byte> blended)
    {
        if (!_lods.TryGetValue(model, out var lods))
        {
            if (!XModelLodGeometryCatalog.TryCreate(model, out lods))
                return;
            _lods.Add(model, lods);
        }

        var midpoint = model.Bounds.MidPoint;
        var half = model.Bounds.HalfSize;
        if (!TryLink(placement, new Vector3(midpoint.X, midpoint.Y, midpoint.Z),
                new Vector3(half.X, half.Y, half.Z), model, out var entity, out byte nearest))
            return;

        int sun = stages?.LightAt(placement.Origin) ?? _world.SunPrimaryLightIndex;
        byte primary = nearest == 0 && (uint)sun <= byte.MaxValue ? (byte)sun : nearest;
        int index = Models.Count;
        Vector4 ambient = Vector4.Zero;
        Vector4 coordinates = Vector4.Zero;
        if (index < LightingTiles.Count)
            ambient = LightingTiles.Sample(_world.LightGrid, placement.Origin, nearest, blended, index, out coordinates);

        Models.Add(new PreparedModelSource(placement, model, lods, primary,
            NearestProbe(_world.WorldDraw.ReflectionProbeOrigins, entity.GameBounds.Center), ambient, coordinates, null));
        _entities.Add(entity);
    }

    private void AddBrush(int index, StaticModelPlacement placement)
    {
        if (index <= 0 || index >= _world.Models.Count)
            return;

        // FUN_0012AEB8 links the model's +0x18 Bounds (midpoint, half-size).
        GfxBrushModel brush = _world.Models[index];
        if (brush.SurfaceCount == 0 || brush.BoundsMins.Count != 3 || brush.BoundsMaxs.Count != 3)
            return;

        var center = new Vector3(brush.BoundsMins[0], brush.BoundsMins[1], brush.BoundsMins[2]);
        var halfSize = new Vector3(brush.BoundsMaxs[0], brush.BoundsMaxs[1], brush.BoundsMaxs[2]);
        if (!TryLink(placement, center, halfSize, null, out var entity, out _))
            return;

        if (!_brushes.TryGetValue(index, out var owners))
        {
            owners = [];
            _brushes.Add(index, owners);
        }
        owners.Add(_entities.Count);
        _entities.Add(entity);
    }

    internal IReadOnlyDictionary<int, Vector3> IncludeBrushOrigins(IReadOnlyDictionary<int, Vector3> authored)
    {
        var origins = new Dictionary<int, Vector3>(authored);
        foreach (var (index, owners) in _brushes)
        {
            // Camera vertices already include the inline MapEnts translation.
            // Keep that origin for shared geometry and undo it before rotating.
            origins.TryAdd(index, _entities[owners[0]].Placement.Origin);
            Vector3 baked = RenderCoordinateConverter.GameToRenderPosition(origins[index]);
            foreach (int owner in owners)
            {
                var entity = _entities[owner];
                var pose = entity.Placement;
                _entities[owner] = entity with
                {
                    CameraPlacement = pose with { Origin = pose.Origin - pose.Rotate(baked) }
                };
            }
        }
        return origins;
    }

    private static bool TryGetPlacement(ClipMapAsset clip, int type, int id, out StaticModelPlacement placement)
    {
        placement = default;
        GfxPlacement pose = clip.DynEntDefList[type][id].Pose;
        // TU1.14 0x12B3A0 seeds an empty runtime pose from the definition.
        // A linked inactive object can remain visible. Active is a physics flag.
        if (type < clip.DynEntPoseList.Count && id < clip.DynEntPoseList[type].Count)
        {
            GfxPlacement runtime = clip.DynEntPoseList[type][id].Pose;
            if (runtime.Quat.Count != 0 && runtime.Quat is not [0f, 0f, 0f, 0f])
            {
                if (type < clip.DynEntClientList.Count && id < clip.DynEntClientList[type].Count &&
                    (clip.DynEntClientList[type][id].Flags & DynEntityClientFlags.Visible) == 0)
                    return false;
                pose = runtime;
            }
        }

        if (pose.Quat is not [float x, float y, float z, float w])
            return false;
        var quat = new Quaternion(x, y, z, w);
        var origin = new Vector3(pose.Origin.X, pose.Origin.Y, pose.Origin.Z);
        float length = quat.LengthSquared();
        if (!(length > 0f) || !float.IsFinite(length) || !float.IsFinite(origin.LengthSquared()))
            return false;

        quat = Quaternion.Normalize(quat);
        placement = new StaticModelPlacement(origin, Vector3.Transform(Vector3.UnitX, quat),
            Vector3.Transform(Vector3.UnitY, quat), Vector3.Transform(Vector3.UnitZ, quat));
        return true;
    }

    private bool TryLink(StaticModelPlacement placement, Vector3 midpoint, Vector3 half,
        XModelAsset? model, out MapRenderDynamicEntity entity, out byte nearest)
    {
        nearest = 0;
        entity = default;
        Vector3 center = placement.Origin + placement.Rotate(midpoint);
        Vector3 halfSize = Vector3.Abs(placement.Axis0) * half.X +
            Vector3.Abs(placement.Axis1) * half.Y + Vector3.Abs(placement.Axis2) * half.Z;
        if (!float.IsFinite(center.LengthSquared()) || !float.IsFinite(halfSize.LengthSquared()) ||
            half.X < 0 || half.Y < 0 || half.Z < 0)
            return false;

        float minimum = float.MaxValue;
        int count = Math.Min(_world.PrimaryLightCount, Math.Min(_lights.Count, _world.LightRegions.Count));
        uint[] bits = new uint[(count + 31) / 32];
        for (int i = _world.SunPrimaryLightIndex + 1; i < count; i++)
        {
            if (!MapRenderPrimaryLightCuller.IntersectsBounds(
                    _lights[i], _world.LightRegions[i], center, halfSize, out float distanceSquared))
                continue;

            bits[i >> 5] |= 1u << (i & 31);
            if (distanceSquared < minimum && i <= byte.MaxValue)
            {
                nearest = (byte)i;
                minimum = distanceSquared;
            }
        }
        // World vertices are already in viewer coordinates (x, z, -y).
        // Model vertices stay in the original local coordinates.
        if (model is null)
            placement = new StaticModelPlacement(placement.Origin, placement.Axis0, placement.Axis2, -placement.Axis1);
        entity = new MapRenderDynamicEntity(placement,
            new RenderBounds(center - halfSize, center + halfSize), model, bits);
        return true;
    }

    internal static byte NearestProbe(IReadOnlyList<GfxReflectionProbe> probes, Vector3 center)
    {
        byte nearest = 0;
        float minimum = float.PositiveInfinity;
        for (int i = 1; i < probes.Count && i <= byte.MaxValue; i++)
        {
            var probe = probes[i];
            float distance = Vector3.DistanceSquared(center, new Vector3(probe.OffsetX, probe.OffsetY, probe.OffsetZ));
            if (distance >= minimum)
                continue;
            minimum = distance;
            nearest = (byte)i;
        }
        return nearest;
    }
}
