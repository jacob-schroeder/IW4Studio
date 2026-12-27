using System.Diagnostics;
using System.Numerics;
using IW4.Formats.SourceFormat.Fx;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Render.Geometry;
using IW4.Render.SceneBuilding;
using IW4.Runtime.Assets;
using static IW4.Render.EditorPreview.FxPreviewRandom;
using static IW4.Render.EditorPreview.FxParticleMotion;

namespace IW4.Render.EditorPreview;

// Source FX preview. Sampling is deterministic and all source/model I/O happens during Load.
public sealed class FxSpritePreview
{
    private const int BoundsSampleWindowMilliseconds = 8_000;
    private const int MaximumSprites = 128;
    internal const int MaximumSequencesPerElement = 256;
    private readonly FxEffectNode _effect;
    private readonly FxSimulation _preview = new(null);
    private readonly Stopwatch _clock = new();
    private readonly Matrix4x4 _orientation;
    private readonly string[] _materials;
    private double _timelineOffsetMilliseconds;
    private bool _repeat;

    private FxSpritePreview(FxEffectNode effect, Vector3 origin, Matrix4x4 orientation,
        IReadOnlyCollection<string> notices)
    {
        _effect = effect;
        Origin = origin;
        _orientation = orientation;
        _materials = effect.Materials.Distinct(StringComparer.Ordinal).ToArray();
        HasDrawableElements = _materials.Length != 0;
        HasLights = effect.HasLights;
        HasSounds = effect.HasSounds;
        Notice = string.Join("; ", notices);
        PreviewBounds = EstimateBounds(effect, out RenderBounds focusBounds);
        FocusBounds = focusBounds;
        _clock.Start();
    }

    private FxSpritePreview(FxSpritePreview prototype, Vector3 origin, Matrix4x4 orientation)
    {
        _effect = prototype._effect;
        _orientation = orientation;
        _materials = prototype._materials;
        Origin = origin;
        HasDrawableElements = prototype.HasDrawableElements;
        HasLights = prototype.HasLights;
        HasSounds = prototype.HasSounds;
        Notice = prototype.Notice;
        PreviewBounds = prototype.PreviewBounds;
        FocusBounds = prototype.FocusBounds;
        _clock.Start();
    }

    internal bool NeedsCollision => _effect.NeedsCollision;
    internal bool HasLights { get; }
    internal bool HasSounds { get; }
    internal double DurationMilliseconds => _effect.DurationMilliseconds;
    public Vector3 Origin { get; }
    public string? Notice { get; }
    public bool HasDrawableElements { get; }
    public bool IsPaused => !_clock.IsRunning;
    public bool IsLooping => double.IsPositiveInfinity(_effect.DurationMilliseconds);
    public bool IsFinished => !IsLooping && !Repeat &&
        TimelineMilliseconds >= _effect.DurationMilliseconds;
    public bool IsPlaying => !IsPaused && !IsFinished;
    public bool Repeat
    {
        get => _repeat;
        set
        {
            if (_repeat == value) return;
            if (!IsLooping && _effect.DurationMilliseconds > 0)
            {
                double elapsed = TimelineMilliseconds;
                if (_repeat)
                    _timelineOffsetMilliseconds -= Math.Floor(elapsed / _effect.DurationMilliseconds) *
                        _effect.DurationMilliseconds;
                else if (elapsed >= _effect.DurationMilliseconds)
                    _timelineOffsetMilliseconds -= elapsed;
            }
            _repeat = value;
        }
    }
    private double TimelineMilliseconds => _clock.Elapsed.TotalMilliseconds + _timelineOffsetMilliseconds;
    public IReadOnlyList<string> Materials => _materials;
    public (Vector3 Min, Vector3 Max) PreviewBounds { get; }
    internal RenderBounds FocusBounds { get; }

    public FxSpritePreview CreateInstance() => new(this, Origin, _orientation);

    public FxSpritePreview CreateInstance(Vector3 origin, Matrix4x4 orientation) =>
        new(this, origin, orientation);

    public void SetPaused(bool paused)
    {
        if (paused) _clock.Stop();
        else _clock.Start();
    }

    public void Restart()
    {
        bool paused = IsPaused;
        _clock.Reset();
        _timelineOffsetMilliseconds = 0;
        if (!paused) _clock.Start();
    }

    public static FxSpritePreview Load(string sourceDirectory, string assetName, Vector3 origin,
        Matrix4x4 orientation)
    {
        var exchange = new FxExchange();
        return LoadGraph(assetName, origin, orientation,
            name => exchange.Link(sourceDirectory, name),
            name => FxModelPreviewGeometry.Load(sourceDirectory, name),
            fromSourceDirectory: true);
    }

    internal static FxSpritePreview Load(FxEffectDefAsset effect, XAssetPool pool, int? selectedElementIndex = null,
        Lazy<FxMarkWorld>? markWorld = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(effect.Name);
        return LoadGraph(effect.Name, Vector3.Zero, Matrix4x4.Identity, Resolve,
            model => pool.TryResolve(XAssetType.XModel, model, out XModelAsset? loaded) && loaded is not null
                ? FxModelPreviewGeometry.FromModel(loaded)
                : throw new InvalidDataException($"FX model '{model}' is unavailable."),
            selectedElementIndex, markWorld: markWorld);

        FxEffectDefAsset Resolve(string name)
        {
            if (name == effect.Name) return effect;
            return pool.TryResolve(XAssetType.Fx, name, out FxEffectDefAsset? nested) && nested is not null
                ? nested : throw new InvalidDataException($"FX child '{name}' is unavailable.");
        }
    }

    private static FxSpritePreview LoadGraph(string assetName, Vector3 origin, Matrix4x4 orientation,
        Func<string, FxEffectDefAsset> resolveEffect,
        Func<string, IReadOnlyList<(string Material, FxPreviewVertex[] Vertices)>> resolveModel,
        int? selectedElementIndex = null,
        bool fromSourceDirectory = false, Lazy<FxMarkWorld>? markWorld = null)
    {
        var cache = new Dictionary<string, FxEffectNode>(StringComparer.Ordinal);
        var modelCache = new Dictionary<string, IReadOnlyList<(string Material, FxPreviewVertex[] Vertices)>>(StringComparer.Ordinal);
        var notices = new HashSet<string>(StringComparer.Ordinal);
        FxEffectNode LoadEffect(string name, HashSet<string> ancestry, bool root = false)
        {
            if (cache.TryGetValue(name, out FxEffectNode? cached)) return cached;
            if (!ancestry.Add(name))
            {
                notices.Add("cyclic FX reference omitted");
                return new FxEffectNode([], 0, 0);
            }
            FxEffectDefAsset effect = resolveEffect(name);
            ValidateCounts(effect);
            var elements = new List<FxElementNode>();
            FxEffectNode? ResolveChild(string? childName)
            {
                if (string.IsNullOrEmpty(childName)) return null;
                try { return LoadEffect(childName, ancestry); }
                catch (Exception exception) when (exception is IOException or InvalidDataException or
                    UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
                {
                    ancestry.Remove(childName);
                    notices.Add($"FX child {childName} unavailable");
                    return null;
                }
            }

            // 0x16194C starts the referenced child. The emission suffix
            // contains copied templates and must not also spawn at the root.
            int rootCount = effect.ElemDefCountLooping + effect.ElemDefCountOneShot;
            for (int index = 0; index < rootCount; index++)
            {
                if (root && selectedElementIndex is { } selected && index != selected)
                    continue;
                FxElemDef element = effect.ElemDefs[index];
                bool light = element.ElemType is FxElemType.OmniLight or FxElemType.SpotLight;
                FxMarkWorld? receivers = element.ElemType == FxElemType.Decal ? markWorld?.Value : null;
                bool looping = index < effect.ElemDefCountLooping;
                FxTrailDef? trail = null;
                if (element.ElemType == FxElemType.Trail && !fromSourceDirectory)
                {
                    // default_mp.elf 0x15E9D0 skips trails in the one-shot dispatcher.
                    if (!looping) continue;
                    trail = element.Extended?.TrailDef;
                    if (!FxTrailSection.IsValid(trail))
                    {
                        notices.Add($"invalid trail definition at element {index}");
                        continue;
                    }
                    if (trail.IndCount / 2 > MaximumSprites)
                    {
                        notices.Add($"trail at element {index} exceeds the preview vertex limit");
                        continue;
                    }
                }
                else if (!light && receivers is null &&
                    element.ElemType is not (FxElemType.Sound or FxElemType.SpriteBillboard or FxElemType.SpriteOriented or
                    FxElemType.Tail or FxElemType.Cloud or FxElemType.SparkCloud or
                    FxElemType.SparkFountain or FxElemType.Model or FxElemType.Runner))
                {
                    notices.Add($"{element.ElemType} elements omitted");
                    continue;
                }
                if ((!light && element.VisualCount == 0) || element.SpawnOrigin.Count != 3 ||
                    (element.ElemType is not (FxElemType.Runner or FxElemType.Sound) && element.VisSamples.Count == 0))
                {
                    notices.Add($"incomplete {element.ElemType} element omitted");
                    continue;
                }
                var impact = ResolveChild(element.EffectOnImpact.Name);
                var death = ResolveChild(element.EffectOnDeath.Name);
                var emission = ResolveChild(element.EffectEmitted.Name);
                if (light)
                {
                    elements.Add(new FxElementNode(index, element, looping, [], null, impact, death, emission));
                    continue;
                }
                if (receivers is not null)
                {
                    if (element.MarkVisualArray.Count != element.VisualCount)
                    {
                        notices.Add("incomplete Decal visual array");
                        continue;
                    }
                    var marks = element.MarkVisualArray.Select(receivers.Register).ToArray();
                    if (marks.Any(mark => mark.Material is null)) notices.Add("Decal world material unavailable");
                    elements.Add(new FxElementNode(index, element, looping, marks, null, impact, death, emission, receivers));
                    continue;
                }
                var visuals = new List<FxVisualNode>();
                foreach (FxElemDefVisuals visual in element.VisualCount > 1
                    ? element.VisualArray : new[] { element.Visuals })
                {
                    string? material = visual.Material?.Material?.Info.Name?.TrimStart(',');
                    if (material is { Length: > 0 })
                        visuals.Add(new FxVisualNode(material, null, null));
                    else if (visual.Model?.Model is { Name: { Length: > 0 } modelName } model)
                    {
                        if (!modelCache.TryGetValue(modelName, out var geometry))
                        {
                            try { geometry = resolveModel(modelName); }
                            catch (Exception exception) when (exception is IOException or InvalidDataException or
                                UnauthorizedAccessException or ArgumentException or NotSupportedException or
                                System.Text.Json.JsonException)
                            {
                                notices.Add($"model {modelName} unavailable");
                                geometry = [];
                            }
                            modelCache.Add(modelName, geometry);
                        }
                        if (geometry.Count == 0) notices.Add($"model {modelName} unavailable");
                        var body = element.Flags.UsesModelPhysics ? FxModelBody.FromModel(model) : null;
                        if (element.Flags.UsesModelPhysics && body is null)
                            notices.Add($"Model {modelName} has no loaded physics preset");
                        visuals.Add(new FxVisualNode(null, geometry, null, body));
                    }
                    else if (visual.Effect?.EffectDef.Name is { Length: > 0 } childName)
                    {
                        visuals.Add(new FxVisualNode(null, null, ResolveChild(childName)));
                    }
                    else if (visual.Sound?.SoundName is { Length: > 0 } soundName)
                        visuals.Add(new FxVisualNode(null, null, null, SoundName: soundName));
                    else
                        visuals.Add(new FxVisualNode(null, null, null));
                }
                if (visuals.Count != element.VisualCount)
                    notices.Add($"incomplete {element.ElemType} visual array");
                if (visuals.Count == 0) continue;
                if (trail is not null) notices.Add("Linear trail path");
                elements.Add(new FxElementNode(index, element, looping, visuals, trail, impact, death, emission));
            }
            ancestry.Remove(name);
            double loopingLife = effect.MsecLoopingLife == int.MaxValue
                ? double.PositiveInfinity : Math.Max(0, effect.MsecLoopingLife);
            var node = new FxEffectNode(elements, CalculateDuration(elements, loopingLife), loopingLife);
            cache.Add(name, node);
            return node;
        }
        FxEffectNode root = LoadEffect(assetName, new HashSet<string>(StringComparer.Ordinal), root: true);
        if (root.Materials.Any() && fromSourceDirectory)
            notices.Add("Particle lighting and soft intersections are approximated.");
        return new FxSpritePreview(root, origin, orientation, notices);
    }

    public IReadOnlyList<(string Material, FxPreviewVertex[] Vertices)> Sample(Vector3 eye,
        bool applyDistanceFade = false) =>
        Sample(eye, Origin, _orientation, MaximumSprites, out _, applyDistanceFade);

    internal void Sample(Vector3 eye, Dictionary<string, FxDrawBatch> batches, out float materialTimeSeconds)
    {
        double time = SampleTimeMilliseconds();
        materialTimeSeconds = (float)(time / 1000d);
        SampleAtTime(eye, Origin, _orientation, time, Vector3.One, 0, batches, map: false);
    }

    public IReadOnlyList<(string Material, FxPreviewVertex[] Vertices)> Sample(Vector3 eye, Vector3 origin,
        Matrix4x4 orientation, int maximumSprites, out int spritesUsed, bool applyDistanceFade, uint variationSeed = 0)
    {
        int limit = Math.Clamp(maximumSprites, 0, MaximumSprites) * 6;
        spritesUsed = 0;
        if (limit == 0) return [];
        var batches = new Dictionary<string, FxDrawBatch>(StringComparer.Ordinal);
        int remaining = SampleAtTime(eye, origin, orientation, SampleTimeMilliseconds(), Vector3.One, variationSeed,
            batches, map: false, applyDistanceFade, limit);
        // A model consumes one spawn even when it spans several materials.
        // Charge projected clouds for the actual triangles drawn by Radiant.
        int clouds = batches.Values.Sum(batch => batch.Clouds.Count);
        remaining += clouds * 6;
        foreach (FxDrawBatch batch in batches.Values)
        {
            batch.ExpandModels();
            foreach (FxCloudInstance cloud in batch.Clouds)
            {
                int before = batch.Vertices.Count;
                FxCloudGeometry.AppendTriangles(cloud, eye, remaining / clouds, batch.Vertices);
                clouds--;
                remaining -= batch.Vertices.Count - before;
            }
        }
        spritesUsed = (limit - remaining + 5) / 6;
        return batches.Where(batch => batch.Value.Vertices.Count != 0)
            .Select(batch => (batch.Key, batch.Value.Vertices.ToArray())).ToArray();
    }

    internal int SampleAtTime(Vector3 eye, Vector3 origin, Matrix4x4 orientation,
        double timeMilliseconds, Vector3 rootLighting, uint variationSeed,
        Dictionary<string, FxDrawBatch> batches, bool map = true, bool applyDistanceFade = false,
        int budget = MaximumSprites * 6, FxSimulation? simulation = null, Matrix4x4? attachment = null)
    {
        if (simulation is null)
        {
            simulation = _preview;
            simulation.BeginFrame();
        }
        foreach (FxDrawBatch batch in batches.Values) batch.Clear();
        if (simulation.ViewModelBatches is { } viewModel)
            foreach (FxDrawBatch batch in viewModel.Values) batch.Clear();
        if ((!HasDrawableElements && !HasLights) || timeMilliseconds < 0 ||
            (!IsLooping && timeMilliseconds >= _effect.DurationMilliseconds)) return budget;
        SampleEffect(_effect, timeMilliseconds, eye, origin, orientation,
            FxPreviewRandom.Mix(0x46585052u ^ variationSeed), map || applyDistanceFade, map,
            rootLighting, batches, ref budget, simulation, attachment);
        return budget;
    }

    private double SampleTimeMilliseconds()
    {
        double time = TimelineMilliseconds;
        if (Repeat && !IsLooping && _effect.DurationMilliseconds > 0)
            time %= _effect.DurationMilliseconds;
        return time;
    }

    // Visual sampling and sound dispatch must choose the same spawns and variations.
    private static (long First, long Last, int Interval) SpawnWindow(FxElementNode node, uint parentSeed,
        double start, double end, double duration, double loopingLife)
    {
        var element = node.Definition;
        if (!node.Looping)
        {
            var spawn = element.Spawn.OneShotCount;
            int count = SampleIntRange(spawn.Base, spawn.Amplitude, Random(parentSeed, 19));
            return (0, Math.Clamp(count, 0, MaximumSequencesPerElement), 0);
        }

        var loop = element.Spawn.Looping;
        int interval = loop.IntervalMsec;
        if (interval <= 0 || loop.Count <= 0) return default;
        long limit = loop.Count == int.MaxValue ? long.MaxValue : loop.Count;
        long last = Math.Min(limit, Math.Max(0, (long)Math.Floor(Math.Min(end, loopingLife) / interval) + 1));
        double active = Maximum(element.SpawnDelayMsec) + duration;
        long first = double.IsPositiveInfinity(active) ? 0 : Math.Max(0, (long)Math.Floor((start - active) / interval));
        return (Math.Max(first, last - MaximumSequencesPerElement), last, interval);
    }

    private static uint SpawnSeed(uint parentSeed, int index, long sequence)
    {
        uint elementSeed = parentSeed ^ ((uint)(index + 1) * 0x9e3779b9u);
        return Mix(elementSeed ^ ((uint)(sequence + 1) * 0x85ebca6bu));
    }

    internal void CollectSoundEvents(double previousMilliseconds, double currentMilliseconds,
        double effectStartMilliseconds, Vector3 origin, Matrix4x4 orientation, uint variationSeed,
        List<MapFxSoundEvent> events)
    {
        if (!HasSounds) return;
        CollectEffectSounds(_effect, previousMilliseconds, currentMilliseconds,
            effectStartMilliseconds, origin, orientation, Mix(0x46585052u ^ variationSeed),
            events);
    }

    private static void CollectEffectSounds(FxEffectNode effect, double windowStart, double windowEnd,
        double effectStart, Vector3 origin, Matrix4x4 orientation, uint parentSeed,
        List<MapFxSoundEvent> events)
    {
        foreach (FxElementNode node in effect.Elements)
        {
            bool sound = node.Definition.ElemType == FxElemType.Sound;
            bool runner = node.Definition.ElemType == FxElemType.Runner &&
                node.Visuals.Any(visual => visual.Child?.HasSounds == true);
            bool death = node.Death?.HasSounds == true;
            if (!sound && !runner && !death) continue;

            FxElemDef element = node.Definition;
            double childDuration = runner
                ? node.Visuals.Max(visual => visual.Child?.DurationMilliseconds ?? 0)
                : 0;
            if (death)
                childDuration = Math.Max(childDuration, Maximum(element.LifeSpanMsec) +
                    (node.Death?.DurationMilliseconds ?? 0));
            var (first, last, interval) = SpawnWindow(node, parentSeed, windowStart - effectStart,
                windowEnd - effectStart, childDuration, effect.LoopingLifeMilliseconds);
            for (long sequence = first; sequence < last; sequence++)
            {
                uint seed = SpawnSeed(parentSeed, node.Index, sequence);
                double birth = effectStart + sequence * (double)interval + SpawnDelay(element, seed);
                if (sound && birth > windowStart && birth <= windowEnd)
                {
                    string? alias = SelectVisual(node, seed).SoundName;
                    if (alias is not null)
                    {
                        float life = Math.Max(0, LifeSpan(element, seed));
                        events.Add(new MapFxSoundEvent(alias,
                            SampleOrigin(element, seed, origin, orientation), birth, birth + life));
                    }
                }
                if (runner && SelectVisual(node, seed).Child is { HasSounds: true } child &&
                    birth <= windowEnd && birth + child.DurationMilliseconds >= windowStart)
                {
                    CollectEffectSounds(child, windowStart, windowEnd, birth,
                        SampleOrigin(element, seed, origin, orientation),
                        ElementOrientation(element, orientation, seed), seed, events);
                }
                if (death && node.Death is { } deathEffect)
                {
                    float life = LifeSpan(element, seed);
                    double deathStart = birth + life;
                    if (life <= 0 || deathStart > windowEnd ||
                        deathStart + deathEffect.DurationMilliseconds < windowStart) continue;
                    FxParticleMotion motion = CreateMotion(element, seed, life, origin, orientation);
                    CollectEffectSounds(deathEffect, windowStart, windowEnd, deathStart,
                        motion.Position(life), motion.Orientation, Mix(~seed),
                        events);
                }
            }
        }
    }

    private static void SampleEffect(FxEffectNode effect, double time, Vector3 eye, Vector3 spawnOrigin,
        Matrix4x4 spawnOrientation, uint parentSeed, bool applyDistanceFade, bool normalView,
        Vector3 rootLighting,
        Dictionary<string, FxDrawBatch> batches, ref int budget, FxSimulation? simulation = null,
        Matrix4x4? attachment = null)
    {
        for (int elementIndex = 0; elementIndex < effect.Elements.Count; elementIndex++)
        {
            if (budget < 3) return;
            FxElementNode node = effect.Elements[elementIndex];
            FxElemDef element = node.Definition;
            if (element.ElemType == FxElemType.Sound || (normalView && element.Flags.DrawInThermalViewOnly)) continue;
            // A bolted effect may contain both attached particles and smoke left at the shot origin.
            Vector3 origin = spawnOrigin;
            Matrix4x4 orientation = spawnOrientation;
            if (element.Flags.RunRelativeTo == FxRunRelativeTo.Effect && attachment is { } current)
            {
                origin = current.Translation;
                orientation = current;
                orientation.Translation = Vector3.Zero;
            }
            var output = element.Flags.DrawWithViewmodel && simulation?.ViewModelBatches is { } viewModel
                ? viewModel : batches;
            int remaining = effect.Elements.Count - elementIndex;
            if (node.Trail is { } trail)
            {
                // A trail step costs one quad for each edge of its cross section.
                int edges = trail.IndCount / 2;
                if (budget < 6 * edges) continue;
                int segments = Math.Max(1, budget / (6 * (edges + remaining - 1)));
                budget -= SampleTrail(node, trail, time, Math.Min(time, effect.LoopingLifeMilliseconds),
                    eye, origin, orientation, parentSeed, applyDistanceFade, rootLighting, segments, output);
                continue;
            }
            double activeDuration = ActiveDuration(node);
            var (first, last, interval) = SpawnWindow(node, parentSeed, time, time, activeDuration,
                effect.LoopingLifeMilliseconds);
            int elementBudget = Math.Max(6, budget / remaining);
            for (long sequence = first; sequence < last && elementBudget >= 3 && budget >= 3; sequence++)
            {
                uint seed = SpawnSeed(parentSeed, node.Index, sequence);
                double birth = sequence * (double)interval + SpawnDelay(element, seed);
                double elapsed = time - birth;
                if (elapsed < 0 || elapsed >= activeDuration) continue;

                if (element.ElemType == FxElemType.Runner)
                {
                    if (SelectVisual(node, seed).Child is not { } child) continue;
                    Vector3 childOrigin = SampleOrigin(element, seed, origin, orientation);
                    int childBudget = Math.Min(budget, elementBudget);
                    SampleEffect(child, elapsed, eye, childOrigin,
                        ElementOrientation(element, orientation, seed), seed,
                        applyDistanceFade, normalView, rootLighting, batches, ref childBudget, simulation);
                    int used = Math.Min(budget, elementBudget) - childBudget;
                    budget -= used;
                    elementBudget -= used;
                    continue;
                }
                float life = LifeSpan(element, seed);
                if (life <= 0) continue;
                if (node.MarkWorld is { } world)
                {
                    if (simulation is null || elapsed >= life) continue;
                    var impact = new FxParticleMotion(element, seed, life, origin, orientation);
                    int used = SampleMark(world, node, impact, elapsed, eye, rootLighting, simulation,
                        output, Math.Min(budget, elementBudget));
                    elementBudget -= used;
                    budget -= used;
                    continue;
                }
                float age = Math.Min((float)elapsed, life);
                FxVisualNode? visual = node.Visuals.Count > 0 ? SelectVisual(node, seed) : null;
                var motion = CreateMotion(element, seed, life, origin, orientation, visual?.Body);
                FxMotionState state;
                FxParticlePath? path = null;
                if (simulation is not null && (node.Emission is not null ||
                    (simulation.World is not null && (element.Flags.UsesCollision || motion.Body is not null))))
                {
                    path = simulation.Path(motion);
                    state = path.Sample(motion, age, simulation.World, node.Emission is not null);
                }
                else
                    state = new FxMotionState(motion.Position(age)) { Age = age };

                if (simulation is not null && (path is not null || node.Death is not null))
                {
                    int childBudget = Math.Min(budget, elementBudget);
                    int used = SampleChildren(node, motion, state, path, elapsed, eye, applyDistanceFade,
                        normalView, rootLighting, batches, childBudget, simulation);
                    budget -= used;
                    elementBudget -= used;
                }
                if (state.Dead || elapsed >= life) continue;
                float fractionLife = Math.Clamp(age / life, 0, MathF.BitDecrement(1));
                var particle = SampleParticle(motion, age, fractionLife, state.Position, eye,
                    applyDistanceFade, rootLighting);
                if (element.ElemType is FxElemType.OmniLight or FxElemType.SpotLight)
                {
                    if (simulation is not null && simulation.Lights.Count < FxSceneLight.Capacity &&
                        particle.Size.X > 0 && particle.Scale > 0)
                    {
                        // 0x134A28 / 0x134938 use RGB * scale / 255 and size[0].
                        Vector3 color = new(particle.Color.X, particle.Color.Y, particle.Color.Z);
                        Vector3 direction = element.ElemType == FxElemType.SpotLight
                            ? Vector3.TransformNormal(Vector3.UnitX, orientation) : Vector3.Zero;
                        simulation.Lights.Add(new FxSceneLight(particle.Center, color * particle.Scale,
                            particle.Size.X, direction));
                    }
                    continue;
                }
                if (visual is null || particle.Color.W <= 0 || budget < 6 || elementBudget < 6) continue;
                if (element.ElemType == FxElemType.Model)
                {
                    if (visual.Model is null || !float.IsFinite(particle.Scale) || particle.Scale <= 0) continue;
                    Matrix4x4 axis = ElementAxis(element, state.Resting ? state.Age : age, seed, particle.Orientation);
                    var placement = new StaticModelPlacement(particle.Center,
                        Vector3.TransformNormal(Vector3.UnitX, axis) * particle.Scale,
                        Vector3.TransformNormal(Vector3.UnitY, axis) * particle.Scale,
                        Vector3.TransformNormal(Vector3.UnitZ, axis) * particle.Scale);
                    foreach (var (material, vertices) in visual.Model)
                        Batch(output, material).Models.Add(new FxModelInstance(vertices, placement, particle.Color));
                    budget -= 6;
                    elementBudget -= 6;
                    continue;
                }
                if (visual.Material is null) continue;
                Vector2 size = particle.Size;
                if (element.ElemType == FxElemType.SparkFountain)
                {
                    int used = FxSparkFountainGeometry.AppendTriangles(element, seed, age, eye,
                        particle.Center, particle.Orientation, particle.Color, size, simulation?.World,
                        Math.Min(budget, elementBudget), Batch(output, visual.Material).Vertices);
                    budget -= used;
                    elementBudget -= used;
                    continue;
                }
                Vector3 velocity = state.Resting ? Vector3.Zero : motion.Velocity(age) + state.VelocityOffset;
                if (element.ElemType is FxElemType.Cloud or FxElemType.SparkCloud)
                {
                    if (!float.IsFinite(particle.Scale) || particle.Scale <= 0 || !float.IsFinite(size.X) ||
                        !float.IsFinite(size.Y) || size.X <= 0 || size.Y < 0) continue;
                    if (simulation is not null)
                    {
                        FxCloudFrame frame = CloudFrame(element, particle, seed, age, velocity);
                        // 0x132210 samples the spark's 32-frame history. Evaluate the
                        // same graph at both offsets so seeks do not depend on prior draws.
                        FxCloudFrame middle = default, oldest = default;
                        if (element.ElemType == FxElemType.SparkCloud)
                        {
                            middle = History(500 * size.Y);
                            oldest = History(1000 * size.Y);
                        }
                        Batch(output, visual.Material).Clouds.Add(
                            new FxCloudInstance(element.Flags.CloudShape, element.ElemType == FxElemType.SparkCloud,
                                frame, middle, oldest));

                        FxCloudFrame History(float offset)
                        {
                            float sampleAge = Math.Max(0, age - offset);
                            float sampleFraction = sampleAge / life;
                            var sample = SampleParticle(motion, sampleAge, sampleFraction, motion.Position(sampleAge),
                                eye, applyDistanceFade, rootLighting);
                            return CloudFrame(element, sample, seed, sampleAge, Vector3.Zero);
                        }

                        budget -= 6;
                        elementBudget -= 6;
                        continue;
                    }
                    // The framing pass measures the envelope of the whole cloud.
                    size = new Vector2(particle.Scale) + size;
                }
                if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 0 || size.Y <= 0) continue;
                Vector4 uv = AtlasUv(element.Atlas, SampleAtlas(element.Atlas, fractionLife, age,
                    (int)sequence, seed));
                Matrix4x4 spriteOrientation = element.ElemType == FxElemType.SpriteOriented
                    ? ElementAxis(element, age, seed, particle.Orientation) : particle.Orientation;
                AddParticle(output, visual.Material, element.ElemType, eye, particle.Center, velocity,
                    spriteOrientation, size.X, size.Y, particle.Rotation, particle.Color, uv);
                budget -= 6;
                elementBudget -= 6;
            }
        }
    }

    private static int SampleMark(FxMarkWorld world, FxElementNode node, in FxParticleMotion impact,
        double elapsed, Vector3 eye, Vector3 lighting, FxSimulation simulation,
        Dictionary<string, FxDrawBatch> batches, int budget)
    {
        // default_mp.elf 0x14C6F0 selects a mark pair on channel 21. The impact frame,
        // size and rotation stay fixed while 0x14CA98 ramps the mark's initial alpha.
        FxElemDef element = impact.Element;
        int index = (int)(Random(impact.Seed, 21) * element.VisualCount);
        if (node.Visuals[index].Material is not { } name ||
            element.MarkVisualArray[index].Material1 is not { } material) return 0;
        var sample = SampleParticle(impact, 0, 0, impact.Origin, eye, true, lighting);
        Vector4 color = sample.Color;
        if (element.MarkFadeInMilliseconds > 0)
            color.W *= Math.Min(1, (float)elapsed / element.MarkFadeInMilliseconds);
        if (color.W <= 0) return 0;
        if (!simulation.Marks.TryGetValue(impact, out var vertices))
        {
            vertices = world.Project(sample, material.Info.SurfaceTypeBits);
            simulation.Marks.Add(impact, vertices);
        }
        int count = Math.Min(budget - budget % 3, vertices.Length);
        if (count == 0) return 0;
        var output = Batch(batches, name).Vertices;
        foreach (ref readonly var vertex in vertices.AsSpan(0, count))
            output.Add(vertex.WithColor(color));
        return count;
    }

    private static float SpawnDelay(FxElemDef element, uint seed) =>
        SampleIntRange(element.SpawnDelayMsec.Base, element.SpawnDelayMsec.Amplitude, Random(seed, 18));

    private static float LifeSpan(FxElemDef element, uint seed) =>
        SampleIntRange(element.LifeSpanMsec.Base, element.LifeSpanMsec.Amplitude, Random(seed, 17));

    private static FxVisualNode SelectVisual(FxElementNode node, uint seed) =>
        node.Visuals[Math.Min(node.Visuals.Count - 1, (int)(Random(seed, 1) * node.Visuals.Count))];

    private static int SampleChildren(FxElementNode node, in FxParticleMotion motion, FxMotionState state,
        FxParticlePath? path, double elapsed, Vector3 eye, bool applyDistanceFade, bool normalView,
        Vector3 lighting, Dictionary<string, FxDrawBatch> batches, int budget, FxSimulation simulation)
    {
        int remaining = budget;
        if (path is not null)
        {
            for (int i = 0; i < path.Events.Count && remaining >= 6; i++)
            {
                FxSpawnEvent spawn = path.Events[i];
                FxEffectNode? child = spawn.Impact ? node.Impact : node.Emission;
                double time = elapsed - spawn.Age;
                if (child is null || time < 0 || time >= child.DurationMilliseconds) continue;
                Matrix4x4 axis = !spawn.Impact && node.Definition.Flags.EmitOrientedByElement
                    ? ElementAxis(node.Definition, spawn.Age, motion.Seed, motion.Orientation)
                    : DirectionAxis(spawn.Direction);
                SampleEffect(child, time, eye, spawn.Origin, axis, FxPreviewRandom.Mix(motion.Seed + (uint)i),
                    applyDistanceFade, normalView, lighting, batches, ref remaining, simulation);
            }
        }
        double deathAge = elapsed - (state.Dead ? state.Age : motion.Life);
        if (node.Death is { } death && deathAge >= 0 && deathAge < death.DurationMilliseconds && remaining >= 6)
            SampleEffect(death, deathAge, eye, state.Position, motion.Orientation, FxPreviewRandom.Mix(~motion.Seed),
                applyDistanceFade, normalView, lighting, batches, ref remaining, simulation);
        return budget - remaining;
    }

    private static FxParticleMotion CreateMotion(FxElemDef element, uint seed, float life,
        Vector3 origin, Matrix4x4 orientation, FxModelBody? body = null) => new(element, seed, life,
            SampleOrigin(element, seed, origin, orientation), ElementOrientation(element, orientation, seed), body);

    private static FxParticleSample SampleParticle(in FxParticleMotion motion, float age, float fractionLife,
        Vector3 center, Vector3 eye, bool applyDistanceFade, Vector3 rootLighting)
    {
        FxElemDef element = motion.Element;
        uint seed = motion.Seed;
        float life = motion.Life;
        SampleVisual(element, fractionLife, out FxElemVisStateSample state,
            out FxElemVisStateSample next, out float fraction);
        Vector4 color = Vector4.Lerp(SampleColor(state, seed), SampleColor(next, seed), fraction);
        float lightingFraction = element.LightingFrac / 255f;
        color.X *= 1f + (rootLighting.X - 1f) * lightingFraction;
        color.Y *= 1f + (rootLighting.Y - 1f) * lightingFraction;
        color.Z *= 1f + (rootLighting.Z - 1f) * lightingFraction;
        if (applyDistanceFade)
            color.W *= DistanceFade(element, Vector3.Distance(eye, center));
        float rotation = SampleRange(element.InitialRotation.Base, element.InitialRotation.Amplitude,
            Random(seed, 20));
        float halfSquared = fraction * fraction * 0.5f;
        float rotationRandom = Random(seed, 21);
        rotation += life * (SampleRange(state.Base.RotationTotal, state.Amplitude.RotationTotal,
            rotationRandom) + SampleRange(state.Base.RotationDelta, state.Amplitude.RotationDelta,
            rotationRandom) * (fraction - halfSquared) +
            SampleRange(next.Base.RotationDelta, next.Amplitude.RotationDelta,
                rotationRandom) * halfSquared);
        float size0 = VisualSize(state.Base.Size0, state.Amplitude.Size0,
            next.Base.Size0, next.Amplitude.Size0, fraction, Random(seed, 7));
        float size1 = element.Flags.HasNonuniformScale
            ? VisualSize(state.Base.Size1, state.Amplitude.Size1,
                next.Base.Size1, next.Amplitude.Size1, fraction, Random(seed, 8)) : size0;
        float scale = element.ElemType is FxElemType.Cloud or FxElemType.SparkCloud or FxElemType.Model
            or FxElemType.OmniLight or FxElemType.SpotLight
            ? VisualSize(state.Base.Scale, state.Amplitude.Scale, next.Base.Scale, next.Amplitude.Scale,
                fraction, Random(seed, element.ElemType == FxElemType.Model ? 7u : 9u)) : 1;
        return new FxParticleSample(center, motion.Orientation, color, new Vector2(size0, size1), rotation, scale);
    }

    private static FxCloudFrame CloudFrame(FxElemDef element, FxParticleSample particle, uint seed,
        float age, Vector3 velocity)
    {
        var rotation = Quaternion.CreateFromRotationMatrix(ElementAxis(element, age, seed, particle.Orientation));
        // 0x132000 writes size[0] to both spark radii. Only ordinary clouds
        // orient the two independent radii using endpos = origin - velocity.
        bool spark = element.ElemType == FxElemType.SparkCloud;
        Vector2 radius = spark ? new Vector2(particle.Size.X) : particle.Size;
        return new FxCloudFrame(rotation, new Vector4(particle.Center, particle.Scale),
            radius, velocity, particle.Color);
    }

    private static int SampleTrail(FxElementNode node, FxTrailDef trail, double time, double headTime,
        Vector3 eye, Vector3 origin, Matrix4x4 orientation, uint effectSeed, bool applyDistanceFade,
        Vector3 rootLighting,
        int maximumSegments, Dictionary<string, FxDrawBatch> batches)
    {
        // An isolated asset has no moving owner. Keep the head at the editor origin
        // and travel one texture repeat per second along the effect's forward axis.
        // 0x162020-0x162030 adds distance, angular and time progress. This path has no turns.
        double speed = trail.RepeatDist / 1000d;
        double rate = speed * trail.InvSplitDist + trail.InvSplitTime;
        double phase = headTime * rate;
        if (phase >= long.MaxValue) return 0;

        // 0x15F514 / 0x15F690 start a committed point and a live head. Reconstruct
        // the intervening split crossings directly so pause and seek need no history.
        FxElemDef element = node.Definition;
        long head = (long)phase + 1;
        double oldest = time - Maximum(element.SpawnDelayMsec) - ActiveDuration(node);
        if (oldest > headTime) return 0;
        long first = (long)(Math.Max(0, oldest) * rate);
        int segments = (int)Math.Min(head - first, maximumSegments);
        uint headSeed = (uint)FxPreviewRandom.SequenceSeed(effectSeed, head);
        string? material = SelectVisual(node, headSeed).Material;
        if (material is null) return 0;

        Vector3 forward = Vector3.TransformNormal(Vector3.UnitX, orientation);
        Vector3 right = Vector3.TransformNormal(Vector3.UnitY, orientation);
        Vector3 up = Vector3.TransformNormal(Vector3.UnitZ, orientation);
        double uOffset = TrailTextureOffset(trail.ScrollTimeMsec, time);
        List<FxPreviewVertex>? output = null;
        FxTrailSection? previous = null;
        float previousFraction = 0;
        int written = 0;
        for (int step = 0; step <= segments; step++)
        {
            // Keep both ends of a long trail when only some crossings fit the vertex budget.
            bool liveHead = step == segments;
            long sequence = liveHead ? head : first + (long)((double)step * (head - first) / segments);
            double splitTime = sequence == 0 ? 0 : liveHead ? headTime : sequence / rate;
            uint seed = liveHead ? headSeed : (uint)FxPreviewRandom.SequenceSeed(effectSeed, sequence);
            double elapsed = time - splitTime - (liveHead ? 0 : SpawnDelay(element, seed));
            float life = LifeSpan(element, seed);
            if (elapsed < 0 || life <= 0) continue;

            float fraction = (float)(elapsed / life);
            Vector3 anchor = origin - forward * (float)((headTime - splitTime) * speed);
            float age = Math.Min((float)elapsed, life);
            var motion = CreateMotion(element, seed, life, anchor, orientation);
            var particle = SampleParticle(motion, age, Math.Min(fraction, 1), motion.Position(age),
                eye, applyDistanceFade, rootLighting);
            Vector4 color = particle.Color;
            if (sequence == 0) color.W = 0;
            double repeats = splitTime * speed / trail.RepeatDist;
            if (previous is null) uOffset -= Math.Floor(repeats);
            var current = new FxTrailSection(particle.Center, right, up, (float)(repeats + uOffset),
                particle.Size, particle.Rotation, color);
            if (element.Flags.TrailOrientedByVelocity && previous is { } prior)
                current = current.OrientAlong(current.Center - prior.Center);
            if (fraction < 1)
            {
                // Clip in the spawn frame before rotating the visible cross section.
                var rotated = current.Rotate();
                if (previous is { } start)
                {
                    if (previousFraction >= 1)
                    {
                        float clip = (previousFraction - 1) / (previousFraction - fraction);
                        start = start.ClipTo(current, clip).Rotate();
                    }
                    output ??= Batch(batches, material).Vertices;
                    start.AppendSegment(trail, rotated, output);
                    written += trail.IndCount * 3;
                }
                current = rotated;
            }
            previous = current;
            previousFraction = fraction;
        }
        return written;
    }

    // 0x135DC4-0x135E18 and 0x1364E8-0x13652C scroll in opposite directions.
    private static double TrailTextureOffset(int period, double time)
    {
        if (period == 0) return 0;
        double fraction = Math.Truncate(time) % period / period;
        return (period < 0 ? 1 : 0) - fraction;
    }

    private static (Vector3 Min, Vector3 Max) EstimateBounds(FxEffectNode effect, out RenderBounds focusBounds)
    {
        // The map camera uses the travel envelope. The asset editor focuses on the
        // strongest visible moment, so a few falling shards cannot pull it off the burst.
        Vector3 min = new(-8), max = new(8);
        double window = double.IsPositiveInfinity(effect.DurationMilliseconds)
            ? BoundsSampleWindowMilliseconds : effect.DurationMilliseconds;
        double interval = window / 25;
        bool fountainOnly = effect.Elements.All(node => node.Definition.ElemType == FxElemType.SparkFountain);
        double focusWeight = 0;
        var framePoints = new List<(Vector3 Position, float Weight)>();
        var focusPoints = new List<(Vector3 Position, float Weight)>();
        var modelBounds = new Dictionary<FxPreviewVertex[], RenderBounds>();
        for (int frame = 0; frame <= 24; frame++)
        {
            // Include the opening burst even when a long-lived layer dominates the duration.
            double time = frame == 0 ? Math.Min(32, interval * 0.5) : frame * interval;
            int budget = MaximumSprites * 6;
            var batches = new Dictionary<string, FxDrawBatch>(StringComparer.Ordinal);
            SampleEffect(effect, time, new Vector3(128, -128, 96),
                Vector3.Zero, Matrix4x4.Identity, FxPreviewRandom.Mix(0x46585052u), false, false,
                Vector3.One, batches, ref budget);
            framePoints.Clear();
            double frameWeight = 0;
            foreach (FxDrawBatch batch in batches.Values)
            {
                foreach (var model in batch.Models)
                {
                    if (!modelBounds.TryGetValue(model.Vertices, out var bounds))
                    {
                        bounds = RenderBounds.Empty;
                        foreach (var vertex in model.Vertices) bounds = bounds.Include(vertex.Position);
                        modelBounds.Add(model.Vertices, bounds);
                    }
                    if (!bounds.IsValid) continue;
                    var placement = model.Placement;
                    float weight = Vector3.DistanceSquared(bounds.Max, bounds.Min) *
                        placement.Axis0.LengthSquared() * model.Color.W;
                    for (int corner = 0; corner < 8; corner++)
                    {
                        Vector3 point = new((corner & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                            (corner & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                            (corner & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
                        Vector3 position = placement.Origin + placement.Rotate(point);
                        min = Vector3.Min(min, position);
                        max = Vector3.Max(max, position);
                        framePoints.Add((position, weight));
                        frameWeight += weight;
                    }
                }
                var vertices = batch.Vertices;
                for (int i = 0; i < vertices.Count; i += 3)
                {
                    var a = vertices[i];
                    var b = vertices[i + 1];
                    var c = vertices[i + 2];
                    if (frame != 0)
                    {
                        IncludeTravelVertex(a);
                        IncludeTravelVertex(b);
                        IncludeTravelVertex(c);
                    }
                    float area = Vector3.Cross(b.Position - a.Position, c.Position - a.Position).Length();
                    float weight = area * (a.Color.W + b.Color.W + c.Color.W) / 3f;
                    if (!float.IsFinite(weight) || weight <= 0) continue;
                    frameWeight += 3d * weight;
                    framePoints.Add((a.Position, weight));
                    framePoints.Add((b.Position, weight));
                    framePoints.Add((c.Position, weight));
                }
            }
            // A fountain can leave its emitter completely. Frame its visible
            // trajectory instead of just the brightest instant at ignition.
            if (fountainOnly)
            {
                focusPoints.AddRange(framePoints);
                focusWeight += frameWeight;
            }
            else if (frameWeight > focusWeight * 1.2)
            {
                focusWeight = frameWeight;
                (focusPoints, framePoints) = (framePoints, focusPoints);
            }
        }
        var travel = (Min: min - new Vector3(8), Max: max + new Vector3(8));
        focusBounds = new RenderBounds(travel.Min, travel.Max);
        if (focusPoints.Count > 0)
        {
            var x = FocusRange(p => p.X);
            var y = FocusRange(p => p.Y);
            var z = FocusRange(p => p.Z);
            focusBounds = new RenderBounds(new(x.Min, y.Min, z.Min), new(x.Max, y.Max, z.Max));
            // The live head can be transparent and outside the weighted range.
            if (effect.Elements.Any(element => element.Trail is not null ||
                element.Definition.ElemType == FxElemType.SparkFountain))
                focusBounds = focusBounds.Include(Vector3.Zero);
        }
        return travel;

        void IncludeTravelVertex(FxPreviewVertex vertex)
        {
            if (vertex.Color.W < 0.1f || !float.IsFinite(vertex.Position.X) ||
                !float.IsFinite(vertex.Position.Y) || !float.IsFinite(vertex.Position.Z)) return;
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }

        (float Min, float Max) FocusRange(Func<Vector3, float> axis)
        {
            // Frame the middle 90% of visible area on each axis.
            focusPoints.Sort((a, b) => axis(a.Position).CompareTo(axis(b.Position)));
            double tail = focusWeight * 0.05;
            double accumulated = 0;
            int first = 0;
            while (first < focusPoints.Count - 1 && accumulated + focusPoints[first].Weight <= tail)
                accumulated += focusPoints[first++].Weight;
            accumulated = 0;
            int last = focusPoints.Count - 1;
            while (last > first && accumulated + focusPoints[last].Weight <= tail)
                accumulated += focusPoints[last--].Weight;
            return (axis(focusPoints[first].Position), axis(focusPoints[last].Position));
        }
    }

    private static double CalculateDuration(IReadOnlyList<FxElementNode> elements, double loopingLife)
    {
        double duration = 0;
        foreach (FxElementNode node in elements)
        {
            FxElemDef element = node.Definition;
            double active = ActiveDuration(node);
            if (node.Trail is not null)
                duration = Math.Max(duration, loopingLife + Maximum(element.SpawnDelayMsec) + active);
            else if (node.Looping)
            {
                if (element.Spawn.Looping.Count <= 0 || element.Spawn.Looping.IntervalMsec <= 0) continue;
                double lastSpawn = element.Spawn.Looping.Count == int.MaxValue
                    ? loopingLife : Math.Min(loopingLife, (element.Spawn.Looping.Count - 1d) *
                        element.Spawn.Looping.IntervalMsec);
                duration = Math.Max(duration, lastSpawn + Maximum(element.SpawnDelayMsec) + active);
            }
            else if (element.Spawn.OneShotCount.Base > 0 || element.Spawn.OneShotCount.Amplitude > 0)
                duration = Math.Max(duration, Maximum(element.SpawnDelayMsec) + active);
        }
        return duration;
    }

    private static double ActiveDuration(FxElementNode node)
    {
        if (node.Definition.ElemType == FxElemType.Runner)
            return node.Visuals.Max(visual => visual.Child?.DurationMilliseconds ?? 0);
        double childDuration = Math.Max(node.Impact?.DurationMilliseconds ?? 0,
            Math.Max(node.Death?.DurationMilliseconds ?? 0, node.Emission?.DurationMilliseconds ?? 0));
        return Math.Max(0, Maximum(node.Definition.LifeSpanMsec)) + childDuration;
    }

    private static float DistanceFade(FxElemDef element, float distance)
    {
        float fade = 1;
        if (element.FadeInRange.Amplitude > 0)
            fade = MathF.Min(fade, Math.Clamp(1 -
                (distance - element.FadeInRange.Base) / element.FadeInRange.Amplitude, 0, 1));
        if (element.FadeOutRange.Amplitude > 0)
            fade = MathF.Min(fade, Math.Clamp(
                (distance - element.FadeOutRange.Base) / element.FadeOutRange.Amplitude, 0, 1));
        return fade;
    }

    private static void ValidateCounts(FxEffectDefAsset effect)
    {
        if (effect.ElemDefCountLooping < 0 || effect.ElemDefCountOneShot < 0 ||
            effect.ElemDefCountEmission < 0 || effect.ElemDefCount != effect.ElemDefs.Count)
            throw new InvalidDataException("FX element counts are invalid.");
    }

    private static Vector3 SampleOrigin(FxElemDef element, uint seed, Vector3 origin,
        Matrix4x4 orientation)
    {
        Vector3 source = new(
            SampleRange(element.SpawnOrigin[0].Base, element.SpawnOrigin[0].Amplitude, Random(seed, 2)),
            SampleRange(element.SpawnOrigin[1].Base, element.SpawnOrigin[1].Amplitude, Random(seed, 3)),
            SampleRange(element.SpawnOrigin[2].Base, element.SpawnOrigin[2].Amplitude, Random(seed, 4)));
        // Spawn-relative coordinates rotate with the placed effect; world-relative
        // coordinates stay on world axes. Static editor placements share spawn/now frames.
        Vector3 spawned = origin + (element.Flags.SpawnRelativeToEffect
            ? Vector3.TransformNormal(source, orientation) : source);
        return spawned + SampleOffset(element, seed, orientation);
    }

    private static Vector3 SampleOffset(FxElemDef element, uint seed, Matrix4x4 orientation)
    {
        float radius = SampleRange(element.SpawnOffsetRadius.Base, element.SpawnOffsetRadius.Amplitude,
            Random(seed, 24));
        float angle = Random(seed, 25) * MathF.Tau;
        switch (element.Flags.SpawnOffsetMode)
        {
            case FxSpawnOffsetMode.Sphere:
                float z = Random(seed, 26) * 2 - 1;
                float xy = MathF.Sqrt(Math.Max(0, 1 - z * z));
                return radius * new Vector3(MathF.Cos(angle) * xy, MathF.Sin(angle) * xy, z);
            case FxSpawnOffsetMode.Cylinder:
                float height = SampleRange(element.SpawnOffsetHeight.Base,
                    element.SpawnOffsetHeight.Amplitude, Random(seed, 27));
                return Vector3.TransformNormal(new Vector3(height,
                    radius * MathF.Cos(angle), radius * MathF.Sin(angle)), orientation);
        }
        return Vector3.Zero;
    }

    private static Matrix4x4 ElementOrientation(FxElemDef element, Matrix4x4 orientation, uint seed)
    {
        switch (element.Flags.RunRelativeTo)
        {
            case FxRunRelativeTo.Spawn:
            case FxRunRelativeTo.Effect:
                return orientation;
            case FxRunRelativeTo.Offset: // Align the local X axis with the sampled offset.
                Vector3 forward = SampleOffset(element, seed, orientation);
                if (forward.LengthSquared() < 0.0001f) return orientation;
                return DirectionAxis(forward);
            default: // world-relative particles retain world axes after spawning
                return Matrix4x4.Identity;
        }
    }

    internal static Matrix4x4 DirectionAxis(Vector3 forward)
    {
        forward = Vector3.Normalize(forward);
        Vector3 reference = MathF.Abs(forward.Z) < 0.999f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 right = Vector3.Normalize(Vector3.Cross(reference, forward));
        Vector3 up = Vector3.Cross(forward, right);
        return new Matrix4x4(forward.X, forward.Y, forward.Z, 0,
            right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, 0, 0, 0, 1);
    }

    private static float VisualSize(float firstBase, float firstAmplitude, float lastBase,
        float lastAmplitude, float fraction, float random)
    {
        float first = firstBase + firstAmplitude * random;
        return first + (lastBase + lastAmplitude * random - first) * fraction;
    }

    private static Vector4 SampleColor(FxElemVisStateSample sample, uint seed)
    {
        // The authored colors are endpoints of one range; preserve their hue relationship.
        float random = Random(seed, 14);
        return new Vector4(
            SampleColorChannel(sample.Base.Color.Red, sample.Amplitude.Color.Red, random),
            SampleColorChannel(sample.Base.Color.Green, sample.Amplitude.Color.Green, random),
            SampleColorChannel(sample.Base.Color.Blue, sample.Amplitude.Color.Blue, random),
            SampleColorChannel(sample.Base.Color.Alpha, sample.Amplitude.Color.Alpha, random));
    }

    private static float SampleColorChannel(byte first, byte last, float random) =>
        (first + (last - first) * random) / 255f;

    private static int SampleAtlas(FxElemAtlas atlas, float normalizedLife, float age,
        int sequence, uint seed)
    {
        if (atlas.EntryCount <= 1) return 0;
        int frame = atlas.GetStartMode() switch
        {
            FxAtlasBehavior.StartRandom => (int)(Random(seed, 22) * atlas.EntryCount),
            FxAtlasBehavior.StartIndexed or FxAtlasBehavior.StartIndexedAlternate =>
                sequence & (atlas.EntryCount - 1),
            _ => atlas.Index
        };
        frame += (atlas.Behavior & FxAtlasBehavior.PlayOverLife) != 0
            ? (int)(normalizedLife * atlas.EntryCount)
            : (int)(atlas.Fps * age / 1000);
        if ((atlas.Behavior & FxAtlasBehavior.LoopOnlyNTimes) != 0 && frame >= atlas.EntryCount * atlas.LoopCount)
            frame = atlas.EntryCount - 1;
        return ((frame % atlas.EntryCount) + atlas.EntryCount) % atlas.EntryCount;
    }

    internal static Vector4 AtlasUv(FxElemAtlas atlas, int index)
    {
        int columns = 1 << atlas.ColIndexBits, rows = 1 << atlas.RowIndexBits;
        int column = index & (columns - 1), row = (index >> atlas.ColIndexBits) & (rows - 1);
        return new Vector4((float)column / columns, (float)row / rows,
            (float)(column + 1) / columns, (float)(row + 1) / rows);
    }

    private static FxDrawBatch Batch(
        Dictionary<string, FxDrawBatch> batches, string material)
    {
        if (!batches.TryGetValue(material, out var batch))
            batches.Add(material, batch = new FxDrawBatch());
        return batch;
    }

    private static void AddParticle(Dictionary<string, FxDrawBatch> batches, string material,
        FxElemType type, Vector3 eye, Vector3 center, Vector3 velocity, Matrix4x4 orientation,
        float size0, float size1, float rotation, Vector4 color, Vector4 uv)
    {
        Vector3 forward = type == FxElemType.SpriteOriented
            ? Vector3.TransformNormal(Vector3.UnitX, orientation) : eye - center;
        if (forward.LengthSquared() < 0.0001f) forward = Vector3.UnitY;
        forward = Vector3.Normalize(forward);
        Vector3 right, up, tangent;
        if (type == FxElemType.Tail)
        {
            if (velocity.LengthSquared() < 0.0001f) velocity = Vector3.UnitX;
            velocity = Vector3.Normalize(velocity);
            right = Vector3.Cross(velocity, forward);
            if (right.LengthSquared() < 0.0001f)
                right = Vector3.Cross(velocity, MathF.Abs(velocity.Z) < 0.9f
                    ? Vector3.UnitZ : Vector3.UnitY);
            tangent = Vector3.Normalize(right);
            right = tangent * size0;
            up = velocity * (size1 * 2);
        }
        else
        {
            if (type == FxElemType.SpriteOriented)
            {
                right = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, orientation));
                up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, orientation));
            }
            else
            {
                right = Vector3.Cross(Vector3.UnitZ, forward);
                if (right.LengthSquared() < 0.0001f) right = Vector3.UnitX;
                right = Vector3.Normalize(right);
                up = Vector3.Normalize(Vector3.Cross(forward, right));
            }
            float cosine = MathF.Cos(rotation), sine = MathF.Sin(rotation);
            (right, up) = (right * cosine + up * sine, up * cosine - right * sine);
            tangent = right;
            right *= size0;
            up *= size1;
        }
        Vector3 a = center - right - up, b = center + right - up;
        Vector3 c = type == FxElemType.Tail ? center + right : center + right + up;
        Vector3 d = type == FxElemType.Tail ? center - right : center - right + up;
        var vertices = Batch(batches, material).Vertices;
        // FX code-mesh cards wind clockwise when viewed from the normal.
        // Keep the atlas UV attached to each corner when emitting the triangles.
        // default_mp.elf 0x134CBC-0x134CF8 keeps the rotated U axis before
        // scaling. Each corner stores position.w = -1 and the same tangent.
        FxPreviewVertex Corner(Vector3 point, float u, float v) =>
            new(point, forward, new Vector2(u, v), color, tangent, hasTangent: true, positionW: -1f);

        var first = Corner(a, uv.X, uv.W);
        var opposite = Corner(c, uv.Z, uv.Y);
        vertices.Add(first);
        vertices.Add(Corner(d, uv.X, uv.Y));
        vertices.Add(opposite);
        vertices.Add(opposite);
        vertices.Add(Corner(b, uv.Z, uv.W));
        vertices.Add(first);
    }

    private static void SampleVisual(FxElemDef element, float normalizedLife,
        out FxElemVisStateSample visual, out FxElemVisStateSample next, out float fraction)
    {
        if (element.VisStateIntervalCount == 0)
        {
            visual = next = element.VisSamples[0];
            fraction = 0;
            return;
        }
        float sample = normalizedLife * element.VisStateIntervalCount;
        int index = Math.Min(element.VisStateIntervalCount - 1, (int)sample);
        fraction = sample - index;
        visual = element.VisSamples[index];
        next = element.VisSamples[index + 1];
    }
}
