using IW4.Game.Assets.Material;
using IW4.Render.Geometry;
using IW4.Render.Scheduling;
using IW4.Render.Scheduling.Dpvs;

namespace IW4.Render.WebGpu.Maps;

// Event 0x0E selects the page. TU1.14 0x3A15F0 independently selects the
// allocation column. Neither choice changes the lifetime of the caster meshes.
internal sealed class MapCameraSurface
{
    private MapCameraPass[][]? _routes;
    private MapCameraPass[] _ordinary = [];
    private MapCameraPass _source;

    internal int PlacementCapacity { get; private set; }

    internal MapCameraPass[] Representative { get; private set; } = [];

    internal void Set(MapCameraPass[] passes, int route)
    {
        if (passes.Length == 0)
            return;
        if (Representative.Length == 0)
        {
            Representative = passes;
            _source = passes[0];
        }
        if (_source.Model is not null || _source.DynamicEntity >= 0)
            PlacementCapacity = Math.Max(PlacementCapacity, passes.Length);
        if (route < 0)
            _ordinary = passes;
        else
        {
            _routes ??= new MapCameraPass[4][];
            _routes[route] = passes;
        }
    }

    internal static int Route(bool noSun, bool allocated) => (noSun ? 2 : 0) + (allocated ? 1 : 0);

    // Prepare the same alternatives Select can return. Ordinary brush and
    // dynamic draws bypass the receiver pages.
    internal void Prepare(MapCameraGeometry geometry)
    {
        if (_routes is null || _source.DynamicEntity >= 0 ||
            _source.World?.PickRanges[_source.Index].Kind == MapRenderPickKind.GfxBrushModelSurface)
        {
            geometry.Prepare(_ordinary);
            return;
        }

        foreach (var chain in _routes)
            geometry.Prepare(chain);
    }

    internal ReadOnlySpan<MapCameraPass> Select(MapShadowAtlas shadows, MapStaticDraws models,
        MapDynamicDraws? dynamicDraws, MapRenderWorldDpvsViewVisibility? camera)
    {
        if (_source.DynamicEntity >= 0)
            return dynamicDraws?.IsSelected(_source.DynamicEntity, _source.Model?.LodIndex ?? 0) == true ? _ordinary : [];

        var visibility = shadows.Visibility;
        bool noSun = false;
        if (_source.World is { } world)
        {
            var range = world.PickRanges[_source.Index];
            if (range.Kind == MapRenderPickKind.GfxBrushModelSurface)
                return _ordinary;
            int index = range.SurfaceIndex;
            if (visibility is not null && (uint)index < (uint)visibility.WorldSurfaces.SurfaceCount)
            {
                var page = visibility.WorldSurfaces.Classify(index);
                if (page == MapRenderWorldSurfacePageMembership.Excluded)
                    return [];
                noSun = page == MapRenderWorldSurfacePageMembership.PageOne;
            }
            else if (camera is not null && (uint)index < (uint)camera.SurfaceCount &&
                !DpvsVisibilityBits.IsSet(camera.SurfaceBitSpan, index))
                return [];
        }
        else
        {
            var instance = _source.Instance;
            int lod = _source.ModelBatch.LodIndex;
            if (!models.IsSelected(instance.ObjectIndex, lod))
                return [];
            if (_routes is null)
                return _ordinary;
            noSun = instance.CameraRegion == GfxCameraRegionType.LightMapOpaque;
            if (visibility is not null && (uint)instance.ObjectIndex < (uint)visibility.StaticModelReceivers.StaticModelCount)
            {
                var page = visibility.StaticModelReceivers.Classify(new(instance, lod)).Page;
                if (page is null)
                    return [];
                noSun = page == MapRenderStaticModelReceiverPage.StaticModelRigidNoSunShadowPage3;
            }
        }

        if (_routes is null)
            return _ordinary;
        return _routes[Route(noSun, shadows.IsAllocated(_source.Light))];
    }
}
