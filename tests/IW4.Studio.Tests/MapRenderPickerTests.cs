using System.Numerics;
using IW4.Render;
using IW4.Render.Geometry;
using IW4.Render.Picking;
using IW4.Render.SceneBuilding;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class MapRenderPickerTests
{
    private static readonly RenderCamera Camera = new(Vector3.Zero, 0, 0, 1, 0.1f, 100);
    private static readonly Vector2 Center = new(50, 50);
    private static readonly Vector2 Viewport = new(100, 100);

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Candidate_limit_does_not_disable_nearest_hit(int maxCount)
    {
        var scene = Scene(
            solid: [.. Triangle(-3), .. Triangle(-1)],
            solidIndices: [0, 1, 2, 3, 4, 5],
            solidRanges: [Range(4, 0, 6)]);

        var candidates = MapRenderPicker.PickCandidates(scene, Camera, Center, Viewport,
            out MapRenderPickHit? nearest, maxCount: maxCount);

        Assert.Empty(candidates);
        Assert.Equal(MapRenderPickKind.GfxSurface, nearest?.Kind);
        Assert.Equal(4, nearest?.ObjectIndex);
        Assert.Equal(1, nearest?.TriangleIndex);
        Assert.Equal(1f, nearest?.Distance);
    }

    [Fact]
    public void Candidate_priority_can_outrank_distance_without_changing_nearest_hit()
    {
        var scene = Scene(
            solid: Triangle(-3), solidIndices: [0, 1, 2], solidRanges: [Range(2)],
            fallback: Triangle(-2), fallbackRanges: [Range(1)],
            collision: [new(MapRenderPickKind.CollisionTriangle, 3, 3, 0, "collision",
                new(-1, -1, -1), new(1, -1, -1), new(0, 1, -1))]);

        var candidates = MapRenderPicker.PickCandidates(scene, Camera, Center, Viewport,
            out MapRenderPickHit? nearest, includeCollision: true, maxCount: 1,
            nearestSearchCount: 2);

        Assert.Equal(MapRenderPickKind.CollisionTriangle, nearest?.Kind);
        Assert.Equal(1f, nearest?.Distance);
        var selected = Assert.Single(candidates);
        Assert.Equal(MapRenderPickCandidateLayer.FallbackSolid, selected.Layer);
        Assert.Equal(2f, selected.Hit.Distance);
        Assert.Equal(2, selected.DistanceRank);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-7)]
    public void Nonpositive_search_window_still_ranks_the_nearest_candidate(int searchCount)
    {
        var scene = Scene(
            solid: Triangle(-3), solidIndices: [0, 1, 2], solidRanges: [Range(2)],
            fallback: Triangle(-2), fallbackRanges: [Range(1)],
            collision: [new(MapRenderPickKind.CollisionTriangle, 3, 3, 0, "collision",
                new(-1, -1, -1), new(1, -1, -1), new(0, 1, -1))]);

        var candidates = MapRenderPicker.PickCandidates(scene, Camera, Center, Viewport,
            out MapRenderPickHit? nearest, includeCollision: true, maxCount: 1,
            nearestSearchCount: searchCount);

        Assert.Equal(MapRenderPickKind.CollisionTriangle, nearest?.Kind);
        Assert.Equal(MapRenderPickCandidateLayer.Collision, Assert.Single(candidates).Layer);
    }

    private static float[] Triangle(float z) =>
        [-1, -1, z, 0, 0, 0, 1, -1, z, 0, 0, 0, 0, 1, z, 0, 0, 0];

    private static MapRenderPickRange Range(int id, int first = 0, int count = 3) =>
        new(MapRenderPickKind.GfxSurface, id, id, first, count, $"surface{id}");

    private static MapRenderScene Scene(float[]? solid = null, uint[]? solidIndices = null,
        MapRenderPickRange[]? solidRanges = null, float[]? fallback = null,
        MapRenderPickRange[]? fallbackRanges = null, MapRenderPickTriangle[]? collision = null) =>
        new("pick", [], solid ?? [], solidIndices ?? [], fallback ?? [],
            fallback is null ? [] : [0u, 1u, 2u], [], [], [], [], [],
            solidRanges ?? [], fallbackRanges ?? [], collision ?? [], default, default,
            MapRenderWorldSceneSourceBuildResult.NoWorld);
}
