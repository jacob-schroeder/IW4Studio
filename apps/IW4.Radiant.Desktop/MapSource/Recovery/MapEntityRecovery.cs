using System.Numerics;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Formats.SourceFormat.Physics;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Math;
using IW4.Radiant.Desktop.Compilation;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal static class MapEntityRecovery
{
    internal static MapDocument Recover(MapEntsAsset ents, GfxWorldAsset gfx, ComWorldAsset com, ClipMapAsset clip,
        Dictionary<int, MapEntity> brushModels, Action<string> warning)
    {
        MapTriggers triggers = ents.Trigger;
        if (triggers.Count != triggers.Models.Count || triggers.HullCount != triggers.Hulls.Count ||
            triggers.SlabCount != triggers.Slabs.Count || ents.StageCount != ents.Stages.Count)
            throw new InvalidDataException("The retained MapEnts trigger or stage table has inconsistent counts.");
        D3dbspMapEntsCodec.ValidateTriggerTableRanges(triggers);

        var document = new MapDocument();
        var triggerOwners = new Dictionary<int, MapEntity>();
        foreach (IReadOnlyDictionary<string, string> properties in D3dbspMapEntsCodec.DecodeEntities(ents))
        {
            var entity = new MapEntity();
            foreach (var property in properties)
                entity.Properties.Add(property.Key, property.Value);
            document.Entities.Add(entity);
            if (!entity.Properties.TryGetValue("model", out string? reference)) continue;
            if (reference.StartsWith('*'))
            {
                int index = D3dbspMapEntsCodec.ParseBrushModelReference(reference);
                if (!brushModels.TryAdd(index, entity))
                    throw new InvalidDataException($"Brush model '{reference}' has multiple retained entity owners.");
                entity.Properties.Remove("model");
            }
            else if (reference.StartsWith('?'))
            {
                int index = D3dbspMapEntsCodec.ParseMapTriggerReference(reference);
                if ((uint)index >= (uint)triggers.Models.Count || !triggerOwners.TryAdd(index, entity))
                    throw new InvalidDataException($"Trigger model '{reference}' is outside the table or has multiple owners.");
                entity.Properties.Remove("model");
            }
        }

        MapEntity[] worlds = document.Entities.Where(entity => entity.ClassName == "worldspawn").ToArray();
        if (worlds.Length != 1)
            throw new InvalidDataException("MapEnts recovery needs exactly one retained worldspawn.");
        document.Entities.Remove(worlds[0]);
        document.Entities.Insert(0, worlds[0]);

        MapLightingRecovery.Recover(document, ents.Stages, gfx.SunPrimaryLightIndex, com,
            triggers.Models.Count, triggerOwners, warning);
        foreach (var (index, entity) in triggerOwners)
            AddTriggerBrushes(entity, triggers, index, warning);
        if (triggerOwners.Count != triggers.Models.Count)
            warning($"{triggers.Models.Count - triggerOwners.Count} compiled trigger models have no retained entity owner.");

        AddStaticModels(document, gfx);
        AddDynamicEntities(document, clip, brushModels, warning);
        AddProbes(document, gfx);
        return document;
    }

    private static void AddTriggerBrushes(MapEntity entity, MapTriggers triggers, int index, Action<string> warning)
    {
        if (!entity.TryGetOrigin(out Vector3 origin) && entity.Properties.ContainsKey("origin"))
            throw new InvalidDataException($"Trigger model '?{index}' has an invalid entity origin.");
        // Stage selection uses a translation-only hull. Other brush-backed triggers
        // use the entity transform, reversing BrushCollisionCompiler's localization.
        Matrix4x4 transform = Matrix4x4.CreateTranslation(origin);
        if (entity.ClassName != "stage")
            transform = EntityOrientation.Rotation(entity) * transform;
        string material = entity.ClassName switch
        {
            "stage" => CaulkMaterial.Name,
            "info_volume" => MapCompiler.VolumeMaterial,
            _ => MapCompiler.TriggerMaterial
        };
        TriggerModel model = triggers.Models[index];
        if (model.HullCount == 0)
            warning($"Trigger model '?{index}' has no hulls.");
        for (int hullOffset = 0; hullOffset < model.HullCount; hullOffset++)
        {
            int hullIndex = model.FirstHull + hullOffset;
            TriggerHull hull = triggers.Hulls[hullIndex];
            D3dbspMapEntsCodec.ValidateTriggerBounds(hull.Bounds, $"MapTriggers hull {hullIndex}");
            var planes = new List<BrushHullPlane>(hull.SlabCount * 2);
            for (int slabOffset = 0; slabOffset < hull.SlabCount; slabOffset++)
            {
                int slabIndex = hull.FirstSlab + slabOffset;
                var (upper, lower) = D3dbspMapEntsCodec.CreateTriggerPlanes(triggers.Slabs[slabIndex], slabIndex);
                planes.Add(new(ToVector(upper.Normal), upper.Dist, material));
                planes.Add(new(ToVector(lower.Normal), lower.Dist, material));
            }
            Vector3 midpoint = ToVector(hull.Bounds.MidPoint);
            Vector3 halfSize = ToVector(hull.Bounds.HalfSize);
            MapBrush? brush = BrushHullRecovery.Create(midpoint - halfSize, midpoint + halfSize,
                planes, _ => (material, false), out double planeOffset, out _);
            if (brush is null)
            {
                warning($"Trigger model '?{index}' hull {hullIndex} could not be recovered as a closed brush.");
                continue;
            }
            try
            {
                if (transform != Matrix4x4.Identity) brush.Transform(transform, textureLock: false);
            }
            catch (ArgumentException exception)
            {
                warning($"Trigger model '?{index}' hull {hullIndex} could not be placed in world space. {exception.Message}");
                continue;
            }
            if (planeOffset != 0)
                warning($"Trigger model '?{index}' hull {hullIndex} needed a {planeOffset:G4} unit plane offset to close.");
            entity.Brushes.Add(brush);
        }
    }

    private static void AddStaticModels(MapDocument document, GfxWorldAsset gfx)
    {
        foreach (D3dbspStaticModelEntity model in D3dbspMapEntsCodec.ReconstructStaticModelEntities(gfx))
        {
            var entity = new MapEntity();
            foreach (var (key, value, _) in D3dbspMapEntsCodec.StaticModelProperties(model))
                entity.Properties.Add(key, value);
            document.Entities.Add(entity);
        }
    }

    private static void AddDynamicEntities(MapDocument document, ClipMapAsset clip,
        Dictionary<int, MapEntity> brushModels, Action<string> warning)
    {
        // The definition records the placed pose. Client physics can move the runtime pose.
        int recovered = 0;
        for (int type = 0; type < clip.DynEntDefList.Count; type++)
        foreach (var definition in clip.DynEntDefList[type])
        {
            var pose = definition.Pose;
            var orientation = pose.Quat is [float x, float y, float z, float w] ? new Quaternion(x, y, z, w) : default;
            float length = orientation.LengthSquared();
            if (length == 0 || !float.IsFinite(length))
            {
                warning("Skipped a dynamic entity with an invalid placement quaternion.");
                continue;
            }
            bool brush = type == (int)DynEntityDrawType.Brush;
            var entity = CreatePoint(brush ? "dyn_brushmodel" : RuntimePhysicsAuthoring.ClassName, pose.Origin);
            if (brush)
            {
                if (definition.BrushModel == 0 || !brushModels.TryAdd(definition.BrushModel, entity))
                {
                    warning($"Dynamic brush model *{definition.BrushModel} has no unique placement.");
                    continue;
                }
            }
            else if (definition.XModel?.Name is { Length: > 0 } model)
                entity.Properties.Add("model", model.TrimStart(','));
            else
            {
                warning("Skipped a dynamic entity without an XModel.");
                continue;
            }
            var rotation = Quaternion.Normalize(orientation);
            EntityOrientation.Transform(entity, Matrix4x4.CreateFromQuaternion(rotation));
            document.Entities.Add(entity);
            recovered++;
        }
        if (recovered > 0)
            warning($"Recovered {recovered} dynamic placements without their destruction or simulation settings.");
    }

    private static void AddProbes(MapDocument document, GfxWorldAsset gfx)
    {
        IReadOnlyList<GfxReflectionProbe> probes = gfx.WorldDraw.ReflectionProbeOrigins;
        if (gfx.WorldDraw.ReflectionProbeCount != probes.Count)
            throw new InvalidDataException("GfxWorld reflection-probe count differs from its origin table.");
        // Probe zero is the native fallback. Authored capture positions start at one.
        for (int index = 1; index < probes.Count; index++)
        {
            GfxReflectionProbe probe = probes[index];
            document.Entities.Add(CreatePoint("reflection_probe", new Vec3
            {
                X = probe.OffsetX, Y = probe.OffsetY, Z = probe.OffsetZ
            }));
        }
    }

    internal static MapEntity CreatePoint(string classname, Vec3 origin)
    {
        var entity = new MapEntity();
        entity.Properties.Add("classname", classname);
        entity.Properties.Add("origin", D3dbspMapEntsCodec.FormatVec3(origin));
        return entity;
    }

    internal static Vector3 ToVector(Vec3 value) => new(value.X, value.Y, value.Z);
}
