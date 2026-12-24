using System.Numerics;
using System.Runtime.CompilerServices;

using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.GfxMap;
using IW4.Render.SceneBuilding;
using IW4.Render.Scheduling.Dpvs;
using IW4.Render.Scheduling.Lighting;

namespace IW4.Render.Scheduling.Shadows;

/// <summary>
/// Scene-lifetime spot-caster membership plus the exact normal-camera
/// four-entry selection used by every renderer backend. The planner owns no
/// atlas state and publishes nothing; its returned plans remain valid until
/// the next call to <see cref="CreateFramePlans"/>.
/// </summary>
internal sealed class MapRenderSpotShadowPlanner
{
    // TU1.14 0x3679C8 scores visible spotlights against sm_minSpotLightScore.
    private const float MinimumSpotLightScore = 0.5f;
    private const float FadeSeconds = 1f;
    private const float MinimumFade = 0.01f;
    private const float EyeProjectionDistance = 64f;
    // TU1.14 0x367AE8 reads sm_sunSampleSizeNear and 0x367B10
    // scales it by the literal 1048576 for the view-sphere region query.
    private const float ViewSphereRadiusScale = 1048576f;
    private static readonly Vector3 LuminanceWeights = new(0.299f, 0.587f, 0.114f);

    private readonly MapRenderWorldSceneSource _source;
    private readonly MapRenderWorldEvent20SceneLightFrameInput _sceneLights;
    private readonly MapRenderSceneTechniqueVariantCatalog _techniques;
    private readonly SpotCasterMembership?[] _membershipByLight;
    private readonly int _surfaceCount;
    private readonly int _staticModelCount;
    private readonly HashSet<int> _visibleLightIndices = [];
    private readonly List<SpotCandidate> _candidates = [];
    private readonly List<MapRenderSpotShadowPlan> _plans = [];
    private readonly HashSet<int> _previouslyVisible = [];
    private readonly List<(SpotCandidate Candidate, float Fade, bool FadingOut)> _active = [];

    internal bool IsFading { get; private set; }

    private MapRenderSpotShadowPlanner(
        MapRenderWorldSceneSource source,
        MapRenderWorldEvent20SceneLightFrameInput sceneLights,
        MapRenderSceneTechniqueVariantCatalog techniques,
        SpotCasterMembership?[] membershipByLight,
        int surfaceCount,
        int staticModelCount)
    {
        _source = source;
        _sceneLights = sceneLights;
        _techniques = techniques;
        _membershipByLight = membershipByLight;
        _surfaceCount = surfaceCount;
        _staticModelCount = staticModelCount;
    }

    internal static MapRenderSpotShadowPlanner? TryCreate(
        MapRenderWorldSceneSource source,
        MapRenderWorldEvent20SceneLightFrameInput sceneLights,
        MapRenderSceneTechniqueVariantCatalog techniques)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sceneLights);
        ArgumentNullException.ThrowIfNull(techniques);

        GfxWorldAsset world = source.World;
        if (world.SurfaceCount < 0 ||
            world.Dpvs.SModelCount > int.MaxValue ||
            !source.AssetLookup.HasCanonicalAssetPoolRevision(
                sceneLights.AssetPoolRevision))
        {
            return null;
        }

        int surfaceCount = world.SurfaceCount;
        int staticModelCount = checked((int)world.Dpvs.SModelCount);
        var membershipByLight = new SpotCasterMembership?[world.ShadowGeom.Count];
        for (int sceneLightIndex = 0;
             sceneLightIndex < membershipByLight.Length;
             sceneLightIndex++)
        {
            membershipByLight[sceneLightIndex] = TryCreateMembership(
                world,
                sceneLightIndex,
                surfaceCount,
                staticModelCount);
        }

        int firstNonSunPrimaryLightIndex = checked(
            world.SunPrimaryLightIndex + 1);
        bool hasEligibleSpot = false;
        for (int sceneLightIndex = firstNonSunPrimaryLightIndex;
             sceneLightIndex < sceneLights.SceneLightCount &&
             sceneLightIndex < membershipByLight.Length;
             sceneLightIndex++)
        {
            MapRenderWorldEvent20SceneLight light =
                sceneLights.GetSceneLight(sceneLightIndex);
            if (light.Type == GfxLightType.Spot && light.CanUseShadowMap)
            {
                hasEligibleSpot = true;
                break;
            }
        }
        if (!hasEligibleSpot)
            return null;

        return new MapRenderSpotShadowPlanner(
            source,
            sceneLights,
            techniques,
            membershipByLight,
            surfaceCount,
            staticModelCount);
    }

    internal bool MatchesFrameCardinality(
        MapRenderWorldDpvsThreeViewFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return frame.Camera.SurfaceCount == _surfaceCount &&
            frame.Camera.StaticModelCount == _staticModelCount &&
            _source.AssetLookup.HasCanonicalAssetPoolRevision(
                _sceneLights.AssetPoolRevision);
    }

    // A still preview has no game clock and uses the settled selection.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal IReadOnlyList<MapRenderSpotShadowPlan> CreateFramePlans(
        MapRenderWorldDpvsThreeViewFrame frame, TimeSpan? elapsed = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        IsFading = false;
        _plans.Clear();
        if (!MatchesFrameCardinality(frame))
            return _plans;

        _visibleLightIndices.Clear();
        ReadOnlySpan<uint> visibleSurfaceWords = frame.Camera.SurfaceBitSpan;
        for (int wordIndex = 0;
             wordIndex < visibleSurfaceWords.Length;
             wordIndex++)
        {
            uint pending = visibleSurfaceWords[wordIndex];
            while (pending != 0)
            {
                int bitInWord = BitOperations.LeadingZeroCount(pending);
                int surfaceIndex = checked(wordIndex * 32 + bitInWord);
                pending &= ~(0x8000_0000u >> bitInWord);
                if (surfaceIndex >= frame.Camera.SurfaceCount)
                    break;

                if ((uint)surfaceIndex <
                        (uint)_techniques.WorldSurfaces.Count &&
                    _techniques.WorldSurfaces[surfaceIndex] is { } variants)
                {
                    _visibleLightIndices.Add(variants.PrimaryLightIndex);
                }
            }
        }

        _candidates.Clear();
        foreach (int sceneLightIndex in _visibleLightIndices)
        {
            if (sceneLightIndex <= _source.World.SunPrimaryLightIndex ||
                sceneLightIndex >= _sceneLights.SceneLightCount ||
                (uint)sceneLightIndex >= (uint)_membershipByLight.Length ||
                _membershipByLight[sceneLightIndex] is not { } membership)
            {
                continue;
            }

            MapRenderWorldEvent20SceneLight light =
                _sceneLights.GetSceneLight(sceneLightIndex);
            if (light.Type != GfxLightType.Spot ||
                !light.CanUseShadowMap ||
                !MapRenderSpotShadowProjectionCalculator.TryCreateAtlasEntry(
                    light,
                    sceneLightIndex,
                    atlasSlot: 0,
                    fade: 1f,
                    out _))
            {
                continue;
            }

            Vector3 eyeReference = frame.Projection.CameraOrigin +
                EyeProjectionDistance * frame.Projection.CameraForward;
            Vector3 focusDelta = light.Origin - eyeReference +
                (-light.Radius * 0.125f) * light.Direction;
            float luminance = Vector3.Dot(light.Color, LuminanceWeights);
            float score =
                light.Radius * luminance / (focusDelta.Length() + 1f);
            if (!float.IsFinite(score) || score < MinimumSpotLightScore)
                continue;

            if (_source.SceneLights.Source?.ComWorld.PrimaryLights is not { } primaryLights ||
                (uint)sceneLightIndex >= (uint)primaryLights.Count ||
                (uint)sceneLightIndex >= (uint)_source.World.LightRegions.Count ||
                !MapRenderPrimaryLightCuller.IntersectsViewSphere(
                    primaryLights[sceneLightIndex],
                    _source.World.LightRegions[sceneLightIndex],
                    frame.Projection.CameraOrigin,
                    MapRenderWorldDpvsSunShadowFullSetupState.ViewerSunSampleSizeNear * ViewSphereRadiusScale))
            {
                continue;
            }

            _candidates.Add(new SpotCandidate(
                sceneLightIndex,
                light,
                score,
                membership));
        }

        _candidates.Sort(CompareCandidates);
        int count = Math.Min(_candidates.Count, MapRenderSpotShadowAtlasLayout.MaximumEntryCount);
        if (elapsed is { } duration)
        {
            AdvanceSelection(count, FadeStep(duration));
            foreach (var (candidate, fade, fadingOut) in _active)
            {
                AddPlan(candidate, fade);
                IsFading |= fadingOut || fade < 1f;
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
                AddPlan(_candidates[i], 1f);
        }
        return _plans;
    }

    // A stationary camera needs new depth only when a retiring light frees
    // a slot. Until then the atlas and its lookup matrices are unchanged.
    internal bool TryAdvanceFades(TimeSpan elapsed, out Vector4 fades)
    {
        fades = default;
        float step = FadeStep(elapsed);
        for (int i = 0; i < _active.Count; i++)
        {
            var (_, fade, fadingOut) = _active[i];
            if (fadingOut && fade - step < MinimumFade)
                return false;
            fades[i] = fadingOut ? fade - step : Math.Min(1f, fade + step);
        }

        IsFading = false;
        for (int i = 0; i < _active.Count; i++)
        {
            var (candidate, _, fadingOut) = _active[i];
            _active[i] = (candidate, fades[i], fadingOut);
            IsFading |= fadingOut || fades[i] < 1f;
        }
        return true;
    }

    private static float FadeStep(TimeSpan elapsed) =>
        Math.Clamp((float)elapsed.TotalSeconds / FadeSeconds, 0f, 1f);

    // 0x3677E4 and 0x368004. Leaving the visible set releases a slot at
    // once. A still-visible light losing its rank keeps the slot as it fades.
    private void AdvanceSelection(int count, float step)
    {
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var (candidate, fade, fadingOut) = _active[i];
            if (fadingOut)
                fade -= step;
            if (!_visibleLightIndices.Contains(candidate.SceneLightIndex) || (fadingOut && fade < MinimumFade))
                _active.RemoveAt(i);
            else
                _active[i] = (candidate, fade, true);
        }

        for (int i = 0; i < count; i++)
        {
            SpotCandidate candidate = _candidates[i];
            int index = ActiveIndex(candidate.SceneLightIndex);
            if (index >= 0)
            {
                float fade = Math.Min(1f, _active[index].Fade + step);
                _active[index] = (candidate, fade, false);
            }
            else if (_active.Count < MapRenderSpotShadowAtlasLayout.MaximumEntryCount)
            {
                float fade = _previouslyVisible.Contains(candidate.SceneLightIndex) ? step : 1f;
                _active.Add((candidate, fade, false));
            }
        }
        _active.Sort(static (a, b) => CompareCandidates(a.Candidate, b.Candidate));
        _previouslyVisible.Clear();
        _previouslyVisible.UnionWith(_visibleLightIndices);
    }

    private int ActiveIndex(int light)
    {
        for (int i = 0; i < _active.Count; i++)
        {
            if (_active[i].Candidate.SceneLightIndex == light)
                return i;
        }
        return -1;
    }

    private void AddPlan(SpotCandidate candidate, float fade)
    {
        if (MapRenderSpotShadowProjectionCalculator.TryCreateAtlasEntry(
            candidate.Light, candidate.SceneLightIndex, _plans.Count, fade, out var entry) && entry is not null)
        {
            _plans.Add(new MapRenderSpotShadowPlan(entry,
                candidate.Membership.WorldSurfaceIndices, candidate.Membership.StaticDrawInstances));
        }
    }

    private static SpotCasterMembership? TryCreateMembership(
        GfxWorldAsset world,
        int sceneLightIndex,
        int surfaceCount,
        int staticModelCount)
    {
        if ((uint)sceneLightIndex >= (uint)world.ShadowGeom.Count ||
            world.ShadowGeom[sceneLightIndex] is not { } geometry ||
            geometry.SurfaceCount != geometry.SortedSurfIndex.Count ||
            geometry.SModelCount != geometry.SModelIndex.Count)
        {
            return null;
        }

        var surfaces = new int[geometry.SortedSurfIndex.Count];
        for (int index = 0; index < surfaces.Length; index++)
        {
            int surfaceIndex = geometry.SortedSurfIndex[index];
            if ((uint)surfaceIndex >= (uint)surfaceCount)
                return null;
            surfaces[index] = surfaceIndex;
        }

        var statics = new MapRenderSunShadowStaticCasterIdentity[
            geometry.SModelIndex.Count];
        for (int index = 0; index < statics.Length; index++)
        {
            int objectIndex = geometry.SModelIndex[index];
            if ((uint)objectIndex >= (uint)staticModelCount)
                return null;
            statics[index] = new MapRenderSunShadowStaticCasterIdentity(
                objectIndex,
                objectIndex,
                objectIndex);
        }
        return new SpotCasterMembership(surfaces, statics);
    }

    private static int CompareCandidates(
        SpotCandidate left,
        SpotCandidate right)
    {
        int score = right.Score.CompareTo(left.Score);
        return score != 0
            ? score
            : left.SceneLightIndex.CompareTo(right.SceneLightIndex);
    }

    private readonly record struct SpotCasterMembership(
        int[] WorldSurfaceIndices,
        MapRenderSunShadowStaticCasterIdentity[] StaticDrawInstances);

    private readonly record struct SpotCandidate(
        int SceneLightIndex,
        MapRenderWorldEvent20SceneLight Light,
        float Score,
        SpotCasterMembership Membership);
}

internal readonly record struct MapRenderSpotShadowPlan(
    MapRenderSpotShadowAtlasEntry Entry,
    int[] WorldSurfaceIndices,
    MapRenderSunShadowStaticCasterIdentity[] StaticDrawInstances);
