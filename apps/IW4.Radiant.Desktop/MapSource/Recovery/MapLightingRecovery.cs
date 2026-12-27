using System.Globalization;
using System.Numerics;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Math;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal static class MapLightingRecovery
{
    internal static void Recover(MapDocument document, IReadOnlyList<Stage> stages, int fallbackSunIndex,
        ComWorldAsset com, int triggerCount, Dictionary<int, MapEntity> triggerOwners, Action<string> warning)
    {
        IReadOnlyList<ComPrimaryLight> lights = com.PrimaryLights;
        if (com.PrimaryLightCount != lights.Count)
            throw new InvalidDataException("ComWorld primary-light count differs from its light table.");
        int worldSunIndex = stages.Count == 0 ? fallbackSunIndex : stages[0].SunPrimaryLightIndex;
        ComPrimaryLight? worldSun = worldSunIndex == 0 ? null : ReadSun(lights, worldSunIndex);
        if (worldSun is not null)
            RecoverSun(document.World, worldSun, null);

        // Native stage precedence is the serialized Stage order. The fallback
        // row only supplies the world Sun. It has no editable trigger volume.
        var orderedStages = new List<MapEntity>();
        for (int index = 1; index < stages.Count; index++)
        {
            Stage stage = stages[index];
            if (stage.TriggerIndex >= triggerCount)
                throw new InvalidDataException($"Stage {index} trigger '?{stage.TriggerIndex}' is outside the table.");
            if (!triggerOwners.TryGetValue(stage.TriggerIndex, out MapEntity? entity))
            {
                entity = MapEntityRecovery.CreatePoint("stage", stage.Origin);
                triggerOwners.Add(stage.TriggerIndex, entity);
            }
            else if (entity.ClassName != "stage" || orderedStages.Contains(entity))
                throw new InvalidDataException($"Stage {index} trigger '?{stage.TriggerIndex}' has a conflicting owner.");

            if (!entity.TryGetOrigin(out Vector3 retainedOrigin) || retainedOrigin != MapEntityRecovery.ToVector(stage.Origin))
            {
                if (entity.Properties.ContainsKey("origin"))
                    warning($"Stage {index} uses the compiled trigger origin because its retained origin differs.");
                entity.Properties["origin"] = D3dbspMapEntsCodec.FormatVec3(stage.Origin);
            }
            RecoverSun(entity, ReadSun(lights, stage.SunPrimaryLightIndex), worldSun);
            document.Entities.Remove(entity);
            orderedStages.Add(entity);
        }
        document.Entities.AddRange(orderedStages);
        AddLocalLights(document, lights, warning);
    }

    private static ComPrimaryLight ReadSun(IReadOnlyList<ComPrimaryLight> lights, int index)
    {
        if ((uint)index >= (uint)lights.Count || lights[index].Type != GfxLightType.Directional)
            throw new InvalidDataException($"Primary-light row {index} is outside the table or is not a Sun.");
        return lights[index];
    }

    private static void RecoverSun(MapEntity entity, ComPrimaryLight light, ComPrimaryLight? inherited)
    {
        if (inherited is null || light.Color != inherited.Color)
        {
            Vector3 color = MapEntityRecovery.ToVector(light.Color);
            float intensity = MaxComponent(color);
            entity.Properties.TryAdd("sunlight", D3dbspMapEntsCodec.FormatFloat(intensity));
            entity.Properties.TryAdd("suncolor", intensity == 0
                ? MapLightDefaults.Color : VectorText(color / intensity));
        }
        if (inherited is null || light.Dir != inherited.Dir)
        {
            Vector3 direction = MapEntityRecovery.ToVector(light.Dir);
            float pitch = MathF.Atan2(-direction.Z, new Vector2(direction.X, direction.Y).Length());
            float yaw = MathF.Atan2(direction.Y, direction.X);
            entity.Properties.TryAdd("sundirection", VectorText(new Vector3(
                pitch * (180 / MathF.PI), yaw * (180 / MathF.PI), 0)));
        }
    }

    private static void AddLocalLights(MapDocument document, IReadOnlyList<ComPrimaryLight> lights, Action<string> warning)
    {
        var names = document.Entities.SelectMany(entity => new[]
            {
                entity.Properties.GetValueOrDefault("targetname"),
                entity.Properties.GetValueOrDefault("target")
            })
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        for (int index = 0; index < lights.Count; index++)
        {
            ComPrimaryLight light = lights[index];
            if (light.Type is GfxLightType.None or GfxLightType.Directional) continue;
            if (light.Type is not (GfxLightType.Omni or GfxLightType.Spot))
            {
                warning($"Primary-light row {index} has unsupported type {light.Type}.");
                continue;
            }
            string ordinal = index.ToString(CultureInfo.InvariantCulture);
            MapEntity? retained = document.Entities.FirstOrDefault(entity =>
                entity.ClassName == "light" && entity.Properties.GetValueOrDefault("pl#") == ordinal);
            MapEntity source = MapEntityRecovery.CreatePoint("light", light.Origin);
            bool spot = light.Type == GfxLightType.Spot;
            string target = "";
            if (spot)
            {
                target = retained?.Properties.GetValueOrDefault("target") ?? "";
                if (target.Length == 0 || !document.Entities.Any(entity =>
                    entity.Properties.GetValueOrDefault("targetname") == target && entity.TryGetOrigin(out _)))
                {
                    target = AddSpotTarget(document, names, light, ordinal);
                    if (retained is not null) retained.Properties["target"] = target;
                }
            }
            Vector3 color = MapEntityRecovery.ToVector(light.Color);
            float intensity = MaxComponent(color);
            var properties = new MapLightProperties
            {
                Definition = string.IsNullOrWhiteSpace(light.DefName) ? MapLightDefaults.Definition : light.DefName,
                Color = intensity == 0 ? Vector3.One : color / intensity,
                Intensity = intensity,
                Radius = light.Radius,
                Target = target,
                OuterFov = spot ? FullFov(light.CosHalfFovOuter) : null,
                InnerFov = spot ? FullFov(light.CosHalfFovInner) : 0,
                Exponent = spot ? light.Exponent : 0,
                SpawnFlags = spot ? MapLightDefaults.PrimarySpot : MapLightDefaults.PrimaryOmni,
                DynamicShadows = light.CanUseShadowMap
            };
            properties.ApplyTo(source);
            if (retained is null)
                document.Entities.Add(source);
            else
                foreach (var property in source.Properties)
                    retained.Properties.TryAdd(property.Key, property.Value);
            if (properties.Definition != MapLightDefaults.Definition)
                warning($"Primary-light row {index} uses '{properties.Definition}', outside Radiant's supported light definitions.");
            if (light.TranslationLimit != 0 ||
                spot && light.CosHalfFovExpanded < light.CosHalfFovOuter - 0.0001f)
                warning($"Primary-light row {index} retains motion limits. Its original animation is unavailable in the light table.");
        }
    }

    private static string AddSpotTarget(MapDocument document, HashSet<string> names, ComPrimaryLight light, string ordinal)
    {
        string name = $"recovered_primary_{ordinal}_aim";
        while (!names.Add(name)) name += "_";

        // The native direction points from the aim point toward the light.
        // Explicit FOV keys keep cone width independent of the chosen target distance.
        Vector3 direction = Vector3.Normalize(MapEntityRecovery.ToVector(light.Dir));
        Vector3 origin = MapEntityRecovery.ToVector(light.Origin) - direction * MapLightDefaults.TargetRadius;
        var target = new MapEntity();
        target.Properties.Add("classname", "info_null");
        target.Properties.Add("origin", VectorText(origin));
        target.Properties.Add("targetname", name);
        document.Entities.Add(target);
        return name;
    }

    private static float FullFov(float cosine) => MathF.Acos(Math.Clamp(cosine, -1, 1)) * (360 / MathF.PI);

    private static float MaxComponent(Vector3 color) => Math.Max(color.X, Math.Max(color.Y, color.Z));

    private static string VectorText(Vector3 value) =>
        D3dbspMapEntsCodec.FormatVec3(new Vec3 { X = value.X, Y = value.Y, Z = value.Z });
}
