using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Math;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Compilation;

// Each authored winding supplies a candidate cut, not an assumption that its
// entire plane is opaque. The free part of every shared cell face becomes a
// portal, including openings that were not explicitly marked by the author.
internal static class AuthoredRenderCellCompiler
{
    private const int MaximumCells = 1024; // PS3 camera traversal cell storage.
    private const int MaximumFreeFragments = 1024; // Beyond this, retain the whole face conservatively.
    private const float PlaneTolerance = 0.02f;
    private const float MinimumArea = 0.001f;

    private readonly record struct Plane(Vector3 Normal, float Distance);
    private readonly record struct Side(int PlaneIndex, bool Positive);
    private sealed record Winding(Vector3[] Vertices, Plane Plane, int AuthoredIndex);
    private sealed class Node
    {
        internal int PlaneIndex = -1;
        internal int CellIndex = -1;
        internal Node? Positive;
        internal Node? Negative;
    }
    private sealed record Leaf(int Index, Side[] Sides);

    internal static (GfxWorldDpvsPlanes Planes, GfxCell[] Cells, GfxCellTree[] Trees, ushort[] SortedSurfaces)
        Compile(Bounds world, GfxSurfaceBounds[] surfaces, ushort[] ids, byte[] probes,
            IReadOnlyList<Vector3[]> authoredPortals, IReadOnlyList<MapBrush> structuralBrushes,
            CancellationToken cancellationToken)
    {
        if (probes.Length > byte.MaxValue)
            throw new InvalidDataException("Portal cells cannot store more than 255 reflection-probe indices.");
        var windings = new List<Winding>(authoredPortals.Count);
        for (int index = 0; index < authoredPortals.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Vector3[] vertices = authoredPortals[index];
            Plane plane = ValidateWinding(vertices, index);
            if (vertices.Any(vertex => !InsideBounds(vertex, world)))
                throw new InvalidDataException($"Portal {index} extends beyond the render-world bounds.");
            windings.Add(new(vertices, plane, index));
        }

        var planes = new List<Plane>();
        var leaves = new List<Leaf>();
        Node root = Build([], windings, planes, leaves, world, cancellationToken);
        if (leaves.Count < 2)
            throw new InvalidDataException("Authored portals do not divide the render world into two nonempty cells.");

        var cellPortals = Enumerable.Range(0, leaves.Count).Select(_ => new List<GfxPortal>()).ToArray();
        bool[] realized = new bool[authoredPortals.Count];
        PopulatePortals(root, [], world, planes, windings, structuralBrushes, cellPortals,
            realized, cancellationToken);
        for (int index = 0; index < realized.Length; index++)
            if (!realized[index])
                throw new InvalidDataException($"Portal {index} has no opening between adjacent cells; it is buried in structural geometry or clipped out by the cell layout.");

        ushort[] sortedIds = ids.Select((id, order) =>
            {
                if ((order & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                return (id, order, cell: Locate(root, planes, Vector(surfaces[id].Bounds.MidPoint)));
            })
            .OrderBy(item => item.cell)
            .ThenBy(item => item.order).Select(item => item.id).ToArray();
        var trees = new GfxCellTree[leaves.Count];
        var cells = new GfxCell[leaves.Count];
        for (int index = 0; index < leaves.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Leaf leaf = leaves[index];
            Bounds regionBounds = RegionBounds(world, leaf.Sides, planes);
            trees[index] = Tree(regionBounds, surfaces, sortedIds, leaf.Sides, planes, cancellationToken);
            GfxPortal[] portals = cellPortals[index].ToArray();
            cells[index] = new GfxCell
            {
                Bounds = regionBounds,
                Portals = portals,
                PortalCount = portals.Length,
                ReflectionProbes = probes,
                ReflectionProbeCount = checked((byte)probes.Length)
            };
        }

        // Packed leaf zero is the native outside-world sentinel. Keep the
        // authored partition unchanged inside the finite render-world box;
        // exterior cameras visit all cells instead of relying on cut portals.
        Node encodedRoot = WrapOutsideWorld(root, world, planes);
        var nodes = new List<ushort>();
        Encode(encodedRoot, leaves.Count, nodes);
        DpvsPlane[] nativePlanes = planes.Select(plane => new DpvsPlane(
            plane.Normal.X, plane.Normal.Y, plane.Normal.Z, plane.Distance,
            AxisType(plane.Normal), SignBits(plane.Normal), 0)).ToArray();
        return (new GfxWorldDpvsPlanes { CellCount = leaves.Count, Planes = nativePlanes, Nodes = nodes },
            cells, trees, sortedIds);
    }

    private static int Locate(Node node, IReadOnlyList<Plane> planes, Vector3 point)
    {
        while (node.PlaneIndex >= 0)
        {
            Plane plane = planes[node.PlaneIndex];
            node = Vector3.Dot(point, plane.Normal) - plane.Distance > 0
                ? node.Positive ?? throw new InvalidDataException("The portal BSP has no positive child.")
                : node.Negative ?? throw new InvalidDataException("The portal BSP has no negative child.");
        }
        return node.CellIndex;
    }

    private static Node WrapOutsideWorld(Node inside, Bounds world, List<Plane> planes)
    {
        Vector3 min = Vector(world.MidPoint) - Vector(world.HalfSize);
        Vector3 max = Vector(world.MidPoint) + Vector(world.HalfSize);
        Plane[] boundaries =
        [
            new(Vector3.UnitX, max.X), new(-Vector3.UnitX, -min.X),
            new(Vector3.UnitY, max.Y), new(-Vector3.UnitY, -min.Y),
            new(Vector3.UnitZ, max.Z), new(-Vector3.UnitZ, -min.Z)
        ];
        foreach (Plane boundary in boundaries)
        {
            int planeIndex = planes.Count;
            planes.Add(boundary);
            inside = new Node
            {
                PlaneIndex = planeIndex,
                Positive = new Node { CellIndex = -1 },
                Negative = inside
            };
        }
        return inside;
    }

    private static Node Build(Side[] sides, List<Winding> windings, List<Plane> planes,
        List<Leaf> leaves, Bounds world, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (windings.Count == 0)
        {
            int index = leaves.Count;
            if (index >= MaximumCells)
                throw new InvalidDataException("The authored portal layout exceeds the native 1024 render-cell capacity. Simplify intersecting portal planes.");
            leaves.Add(new(index, sides));
            return new Node { CellIndex = index };
        }

        if (planes.Count >= MaximumCells - 1)
            throw new InvalidDataException("The authored portal layout exceeds the native 1024 render-cell capacity. Simplify intersecting portal planes.");
        int chosenIndex = ChooseBalancedCut(windings, cancellationToken);
        Winding chosen = windings[chosenIndex];
        if (sides.Any(side => Coplanar(planes[side.PlaneIndex], chosen)))
            throw new InvalidDataException($"Portal {chosen.AuthoredIndex} lies on an existing cell boundary; move it into the intended room opening.");
        Vector3[] section = ClipToRegion(Section(world, chosen.Plane), sides, planes);
        if (Area(section, chosen.Plane.Normal) <= MinimumArea ||
            Area(ClipToRegion(chosen.Vertices, sides, planes), chosen.Plane.Normal) <= MinimumArea)
            throw new InvalidDataException($"Portal {chosen.AuthoredIndex} does not cross a nonempty render-cell region.");
        float offset = MathF.Max(0.0001f, MathF.Abs(chosen.Plane.Distance) * 1e-6f);
        if (Area(ClipToRegion(Section(world, chosen.Plane with { Distance = chosen.Plane.Distance + offset }),
                sides, planes), chosen.Plane.Normal) <= MinimumArea ||
            Area(ClipToRegion(Section(world, chosen.Plane with { Distance = chosen.Plane.Distance - offset }),
                sides, planes), chosen.Plane.Normal) <= MinimumArea)
            throw new InvalidDataException($"Portal {chosen.AuthoredIndex} lies on a render-cell or world boundary instead of between two regions.");

        int planeIndex = planes.Count;
        planes.Add(chosen.Plane);
        var positive = new List<Winding>();
        var negative = new List<Winding>();
        for (int windingIndex = 0; windingIndex < windings.Count; windingIndex++)
        {
            if (windingIndex == chosenIndex) continue;
            Winding winding = windings[windingIndex];
            cancellationToken.ThrowIfCancellationRequested();
            if (Coplanar(chosen.Plane, winding))
                continue;
            Vector3[] front = Clip(winding.Vertices, chosen.Plane, true);
            Vector3[] back = Clip(winding.Vertices, chosen.Plane, false);
            float frontArea = Area(front, winding.Plane.Normal);
            float backArea = Area(back, winding.Plane.Normal);
            if (frontArea is > 0 and <= MinimumArea || backArea is > 0 and <= MinimumArea)
                throw new InvalidDataException($"Portal {winding.AuthoredIndex} has a sliver where it crosses another portal plane; move or simplify the opening.");
            if (frontArea > MinimumArea)
                positive.Add(winding with { Vertices = front });
            if (backArea > MinimumArea)
                negative.Add(winding with { Vertices = back });
        }
        return new Node
        {
            PlaneIndex = planeIndex,
            Positive = Build([.. sides, new(planeIndex, true)], positive, planes, leaves, world, cancellationToken),
            Negative = Build([.. sides, new(planeIndex, false)], negative, planes, leaves, world, cancellationToken)
        };
    }

    private static int ChooseBalancedCut(IReadOnlyList<Winding> windings, CancellationToken cancellationToken)
    {
        int chosen = 0, bestScore = int.MaxValue;
        for (int candidate = 0; candidate < windings.Count; candidate++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Plane plane = windings[candidate].Plane;
            int front = 0, back = 0, crossing = 0;
            for (int other = 0; other < windings.Count; other++)
            {
                if (candidate == other || Coplanar(plane, windings[other])) continue;
                float minimum = float.PositiveInfinity, maximum = float.NegativeInfinity;
                foreach (Vector3 point in windings[other].Vertices)
                {
                    float signed = Vector3.Dot(point, plane.Normal) - plane.Distance;
                    minimum = MathF.Min(minimum, signed);
                    maximum = MathF.Max(maximum, signed);
                }
                if (maximum > PlaneTolerance && minimum < -PlaneTolerance) crossing++;
                else if (maximum > PlaneTolerance) front++;
                else if (minimum < -PlaneTolerance) back++;
            }
            int score = checked(Math.Max(front, back) * 4 + crossing * 8);
            if (score >= bestScore) continue;
            chosen = candidate;
            bestScore = score;
        }
        return chosen;
    }

    private static void Encode(Node node, int cellCount, List<ushort> words)
    {
        if (node.PlaneIndex < 0)
        {
            words.Add(checked((ushort)(node.CellIndex + 1)));
            return;
        }
        int start = words.Count;
        words.Add(checked((ushort)(cellCount + 1 + node.PlaneIndex)));
        words.Add(0);
        if (node.Positive is null || node.Negative is null)
            throw new InvalidDataException("The authored portal BSP has an incomplete branch.");
        Encode(node.Positive, cellCount, words);
        words[start + 1] = checked((ushort)(words.Count - start));
        Encode(node.Negative, cellCount, words);
    }

    private static void PopulatePortals(Node node, Side[] sides, Bounds world,
        IReadOnlyList<Plane> planes, IReadOnlyList<Winding> authored,
        IReadOnlyList<MapBrush> structuralBrushes, List<GfxPortal>[] cellPortals, bool[] realized,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (node.PlaneIndex < 0) return;
        if (node.Positive is null || node.Negative is null)
            throw new InvalidDataException("The authored portal BSP has an incomplete branch.");
        Plane plane = planes[node.PlaneIndex];
        Vector3[] section = ClipToRegion(Section(world, plane), sides, planes);
        var crossingBrushes = new List<MapBrush>();
        for (int index = 0; index < structuralBrushes.Count; index++)
        {
            if ((index & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (BrushCrossesPlane(structuralBrushes[index], plane))
                crossingBrushes.Add(structuralBrushes[index]);
        }
        Winding[] coplanar = authored.Where(opening => Coplanar(plane, opening)).ToArray();
        var positives = new List<(int Cell, Vector3[] Polygon)>();
        var negatives = new List<(int Cell, Vector3[] Polygon)>();
        CollectFace(node.Positive, section, plane.Normal, planes, positives, cancellationToken);
        CollectFace(node.Negative, section, plane.Normal, planes, negatives, cancellationToken);
        foreach (var positive in positives)
        foreach (var negative in negatives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Vector3[] shared = ClipToPolygon(positive.Polygon, negative.Polygon, plane.Normal);
            if (Area(shared, plane.Normal) <= 0) continue;
            List<Vector3[]> free = SubtractSolids([shared], crossingBrushes, plane.Normal, cancellationToken);
            var bypass = new List<Vector3[]>(free);
            foreach (Winding opening in coplanar)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Vector3[] projected = opening.Vertices.Select(point =>
                    point + (plane.Distance - Vector3.Dot(point, plane.Normal)) * plane.Normal).ToArray();
                if (Vector3.Dot(opening.Plane.Normal, plane.Normal) < 0) Array.Reverse(projected);
                Vector3[] candidate = ClipToPolygon(shared, projected, plane.Normal);
                if (Area(candidate, plane.Normal) <= 0) continue;
                List<Vector3[]> uncovered = SubtractSolids([candidate], crossingBrushes,
                    plane.Normal, cancellationToken);
                if (uncovered.Count != 0) realized[opening.AuthoredIndex] = true;
                foreach (Vector3[] fragment in uncovered)
                {
                    // Earlier authored openings take precedence where windings overlap.
                    var distinct = new List<Vector3[]> { fragment };
                    foreach (Winding earlier in coplanar)
                    {
                        if (earlier.AuthoredIndex >= opening.AuthoredIndex) continue;
                        Vector3[] earlierProjected = earlier.Vertices.Select(point =>
                            point + (plane.Distance - Vector3.Dot(point, plane.Normal)) * plane.Normal).ToArray();
                        if (Vector3.Dot(earlier.Plane.Normal, plane.Normal) < 0) Array.Reverse(earlierProjected);
                        distinct = SubtractPolygon(distinct, earlierProjected, plane.Normal);
                    }
                    foreach (Vector3[] piece in distinct)
                    {
                        AddPair(piece, plane, negative.Cell, positive.Cell, cellPortals);
                    }
                }
                bypass = SubtractPolygon(bypass, projected, plane.Normal);
            }
            foreach (Vector3[] fragment in MergeConvex(bypass, plane.Normal))
                AddPair(fragment, plane, negative.Cell, positive.Cell, cellPortals);
        }
        PopulatePortals(node.Positive, [.. sides, new(node.PlaneIndex, true)], world,
            planes, authored, structuralBrushes, cellPortals, realized, cancellationToken);
        PopulatePortals(node.Negative, [.. sides, new(node.PlaneIndex, false)], world,
            planes, authored, structuralBrushes, cellPortals, realized, cancellationToken);
    }

    private static void CollectFace(Node node, Vector3[] polygon, Vector3 faceNormal,
        IReadOnlyList<Plane> planes,
        List<(int Cell, Vector3[] Polygon)> result, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Area(polygon, faceNormal) <= 0)
            return;
        if (node.PlaneIndex < 0)
        {
            result.Add((node.CellIndex, polygon));
            return;
        }
        if (node.Positive is null || node.Negative is null)
            throw new InvalidDataException("The authored portal BSP has an incomplete branch.");
        Plane plane = planes[node.PlaneIndex];
        CollectFace(node.Positive, Clip(polygon, plane, true), faceNormal, planes, result, cancellationToken);
        CollectFace(node.Negative, Clip(polygon, plane, false), faceNormal, planes, result, cancellationToken);
    }

    private static void AddPair(Vector3[] polygon, Plane plane, int negativeCell, int positiveCell,
        List<GfxPortal>[] cellPortals)
    {
        float area = Area(polygon, plane.Normal);
        if (area <= 0) return;
        if (polygon.Length > 128)
            throw new InvalidDataException("A generated portal has more than 128 vertices. Simplify the opening boundary.");
        cellPortals[negativeCell].Add(Portal(polygon, plane, positiveCell, false));
        cellPortals[positiveCell].Add(Portal(polygon, plane, negativeCell, true));
    }

    private static List<Vector3[]> SubtractSolids(List<Vector3[]> free, IReadOnlyList<MapBrush> brushes,
        Vector3 normal, CancellationToken cancellationToken)
    {
        List<Vector3[]> conservative = free;
        foreach (MapBrush brush in brushes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = new List<Vector3[]>();
            foreach (Vector3[] fragment in free)
            {
                Vector3[] solid = ClipToBrush(fragment, brush);
                if (Area(solid, normal) <= 0) next.Add(fragment);
                else next.AddRange(Subtract(fragment, solid, normal));
            }
            free = next;
            if (free.Count > MaximumFreeFragments)
                return conservative;
        }
        return free;
    }

    private static bool BrushCrossesPlane(MapBrush brush, Plane plane)
    {
        var (min, max) = brush.GetBounds();
        Vector3 mid = (min + max) * 0.5f, half = (max - min) * 0.5f;
        float center = Vector3.Dot(mid, plane.Normal) - plane.Distance;
        float radius = Vector3.Dot(Vector3.Abs(plane.Normal), half);
        return MathF.Abs(center) <= radius + PlaneTolerance;
    }

    private static List<Vector3[]> SubtractPolygon(List<Vector3[]> sources, Vector3[] cutter, Vector3 normal)
    {
        var result = new List<Vector3[]>();
        foreach (Vector3[] source in sources)
        {
            Vector3[] overlap = ClipToPolygon(source, cutter, normal);
            if (Area(overlap, normal) <= 0) result.Add(source);
            else result.AddRange(Subtract(source, overlap, normal));
        }
        return result;
    }

    private static Vector3[] ClipToPolygon(Vector3[] source, Vector3[] cutter, Vector3 normal)
    {
        if (cutter.Length < 3) return [];
        foreach (int index in Enumerable.Range(0, cutter.Length))
        {
            Vector3 start = cutter[index], end = cutter[(index + 1) % cutter.Length];
            Vector3 inward = Vector3.Cross(normal, end - start);
            source = Clip(source, new(inward, Vector3.Dot(inward, start)), true);
        }
        return source;
    }

    private static Bounds RegionBounds(Bounds world, Side[] sides, IReadOnlyList<Plane> planes)
    {
        Vector3 min = Vector(world.MidPoint) - Vector(world.HalfSize);
        Vector3 max = Vector(world.MidPoint) + Vector(world.HalfSize);
        var points = new List<Vector3>();
        void Add(Vector3[] polygon) => points.AddRange(ClipToRegion(polygon, sides, planes));
        Add([new(min.X, min.Y, min.Z), new(min.X, max.Y, min.Z), new(min.X, max.Y, max.Z), new(min.X, min.Y, max.Z)]);
        Add([new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(max.X, min.Y, max.Z)]);
        Add([new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, min.Y, max.Z), new(min.X, min.Y, max.Z)]);
        Add([new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z)]);
        Add([new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z)]);
        Add([new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z)]);
        foreach (Side side in sides)
        {
            Vector3[] cut = Section(world, planes[side.PlaneIndex]);
            foreach (Side other in sides)
                if (other.PlaneIndex != side.PlaneIndex)
                    cut = Clip(cut, planes[other.PlaneIndex], other.Positive);
            points.AddRange(cut);
        }
        if (points.Count == 0)
            throw new InvalidDataException("An authored portal created an empty render cell. Move the opening off its neighboring boundary.");
        Vector3 low = points.Aggregate(Vector3.Min), high = points.Aggregate(Vector3.Max);
        // Leave rounding headroom at oblique cuts so cell-bound tests cannot
        // discard a surface or shadow exactly on the split plane.
        low -= new Vector3(PlaneTolerance);
        high += new Vector3(PlaneTolerance);
        return new Bounds { MidPoint = Vec((low + high) * 0.5f), HalfSize = Vec((high - low) * 0.5f) };
    }

    private static GfxCellTree Tree(Bounds regionBounds, GfxSurfaceBounds[] surfaces, ushort[] ids,
        Side[] sides, IReadOnlyList<Plane> planes, CancellationToken cancellationToken)
    {
        var runs = new List<(int First, int Count)>();
        for (int index = 0; index < ids.Length; index++)
        {
            if ((index & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!Intersects(surfaces[ids[index]].Bounds, sides, planes))
                continue;
            if (runs.Count != 0 && runs[^1].First + runs[^1].Count == index &&
                runs[^1].Count < GfxAabbTree.MaxIndexCount)
            {
                var last = runs[^1];
                runs[^1] = (last.First, last.Count + 1);
            }
            else runs.Add((index, 1));
        }
        if (runs.Count == 0)
            return new GfxCellTree { AabbTrees = [new GfxAabbTree { Bounds = regionBounds }] };

        GfxAabbTree Leaf((int First, int Count) run)
        {
            Bounds bounds = surfaces[ids[run.First]].Bounds;
            Vector3 min = Vector(bounds.MidPoint) - Vector(bounds.HalfSize);
            Vector3 max = Vector(bounds.MidPoint) + Vector(bounds.HalfSize);
            for (int i = run.First + 1; i < run.First + run.Count; i++)
            {
                bounds = surfaces[ids[i]].Bounds;
                min = Vector3.Min(min, Vector(bounds.MidPoint) - Vector(bounds.HalfSize));
                max = Vector3.Max(max, Vector(bounds.MidPoint) + Vector(bounds.HalfSize));
            }
            return new GfxAabbTree
            {
                Bounds = new Bounds { MidPoint = Vec((min + max) * 0.5f), HalfSize = Vec((max - min) * 0.5f) },
                StartSurfIndex = checked((ushort)run.First),
                SurfaceCount = checked((ushort)run.Count)
            };
        }
        if (runs.Count == 1)
            return new GfxCellTree { AabbTrees = [Leaf(runs[0])] };
        GfxAabbTree[] children = runs.Select(Leaf).ToArray();
        Vector3 rootMin = Vector(regionBounds.MidPoint) - Vector(regionBounds.HalfSize);
        Vector3 rootMax = Vector(regionBounds.MidPoint) + Vector(regionBounds.HalfSize);
        foreach (GfxAabbTree child in children)
        {
            rootMin = Vector3.Min(rootMin, Vector(child.Bounds.MidPoint) - Vector(child.Bounds.HalfSize));
            rootMax = Vector3.Max(rootMax, Vector(child.Bounds.MidPoint) + Vector(child.Bounds.HalfSize));
        }
        return new GfxCellTree
        {
            AabbTrees = [new GfxAabbTree
            {
                Bounds = new Bounds { MidPoint = Vec((rootMin + rootMax) * 0.5f),
                    HalfSize = Vec((rootMax - rootMin) * 0.5f) },
                ChildCount = checked((ushort)runs.Count),
                ChildrenOffset = GfxAabbTree.SerializedSize
            }, .. children]
        };
    }

    private static bool Intersects(Bounds bounds, Side[] sides, IReadOnlyList<Plane> planes)
    {
        Vector3 mid = Vector(bounds.MidPoint), half = Vector(bounds.HalfSize);
        foreach (Side side in sides)
        {
            Plane plane = planes[side.PlaneIndex];
            float center = Vector3.Dot(mid, plane.Normal) - plane.Distance;
            float radius = Vector3.Dot(Vector3.Abs(plane.Normal), half);
            if (side.Positive ? center + radius < -PlaneTolerance : center - radius > PlaneTolerance)
                return false;
        }
        return true;
    }

    private static GfxPortal Portal(Vector3[] section, Plane plane, int destination, bool ownerPositive)
    {
        Vector3 normal = ownerPositive ? -plane.Normal : plane.Normal;
        Vector3 axis0 = Basis(plane.Normal);
        Vector3 axis1 = Vector3.Cross(plane.Normal, axis0);
        if (ownerPositive) axis0 = -axis0;
        IEnumerable<Vector3> vertices = ownerPositive ? section : section.Reverse();
        return new GfxPortal
        {
            Plane = new GfxPortalPlane(normal.X, normal.Y, normal.Z, -Vector3.Dot(normal, section[0])),
            CellIndex = checked((ushort)destination),
            VertexCount = checked((byte)section.Length),
            Vertices = vertices.Select(vertex => new GfxPortalVertex(vertex.X, vertex.Y, vertex.Z)).ToArray(),
            HullAxis = [axis0.X, axis0.Y, axis0.Z, axis1.X, axis1.Y, axis1.Z]
        };
    }

    private static Plane ValidateWinding(Vector3[] vertices, int index)
    {
        if (vertices.Length is < 3 or > 128 || vertices.Any(vertex => !Finite(vertex)))
            throw new InvalidDataException($"Portal {index} needs three to 128 finite winding vertices.");
        Vector3 cross = Vector3.Zero;
        for (int i = 1; i + 1 < vertices.Length; i++)
            cross += Vector3.Cross(vertices[i] - vertices[0], vertices[i + 1] - vertices[0]);
        if (cross.LengthSquared() <= 1e-8f)
            throw new InvalidDataException($"Portal {index} has a degenerate opening winding.");
        Vector3 normal = Vector3.Normalize(cross);
        float distance = Vector3.Dot(normal, vertices[0]);
        if (Area(vertices, normal) <= MinimumArea)
            throw new InvalidDataException($"Portal {index} opening area is below the supported geometric precision.");
        if (vertices.Any(vertex => MathF.Abs(Vector3.Dot(normal, vertex) - distance) > PlaneTolerance))
            throw new InvalidDataException($"Portal {index} winding is not planar.");
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 edge = vertices[(i + 1) % vertices.Length] - vertices[i];
            Vector3 next = vertices[(i + 2) % vertices.Length] - vertices[(i + 1) % vertices.Length];
            if (Vector3.Dot(normal, Vector3.Cross(edge, next)) <= 0)
                throw new InvalidDataException($"Portal {index} winding is concave or has duplicate vertices.");
        }
        return new(normal, distance);
    }

    private static bool Coplanar(Plane plane, Winding winding)
    {
        // The previous dot-product threshold merged planes tilted by roughly
        // half a degree. Check angular agreement and the actual authored
        // polygon, so close origins do not erase a real spatial split.
        if (Vector3.Cross(plane.Normal, winding.Plane.Normal).LengthSquared() > 1e-8f)
            return false;
        return winding.Vertices.All(vertex =>
            MathF.Abs(Vector3.Dot(plane.Normal, vertex) - plane.Distance) <= PlaneTolerance);
    }

    private static Vector3[] ClipToRegion(Vector3[] polygon, Side[] sides, IReadOnlyList<Plane> planes)
    {
        foreach (Side side in sides)
            polygon = Clip(polygon, planes[side.PlaneIndex], side.Positive);
        return polygon;
    }

    private static Vector3[] ClipToBrush(Vector3[] polygon, MapBrush brush)
    {
        foreach (MapFace face in brush.Faces)
            polygon = Clip(polygon, new(face.Normal, Vector3.Dot(face.Normal, face.A)), false);
        return polygon;
    }

    private static List<Vector3[]> Subtract(Vector3[] polygon, Vector3[] cutter, Vector3 normal)
    {
        var result = new List<Vector3[]>();
        Vector3[] remainder = polygon;
        for (int index = 0; index < cutter.Length; index++)
        {
            Vector3 start = cutter[index], end = cutter[(index + 1) % cutter.Length];
            Vector3 edgeNormal = Vector3.Cross(normal, end - start);
            var edge = new Plane(edgeNormal, Vector3.Dot(edgeNormal, start));
            Vector3[] outside = Clip(remainder, edge, false);
            if (Area(outside, normal) > 0) result.Add(outside);
            remainder = Clip(remainder, edge, true);
            if (remainder.Length == 0) break;
        }
        return result;
    }

    private static List<Vector3[]> MergeConvex(List<Vector3[]> fragments, Vector3 normal)
    {
        Vector3 u = Basis(normal), v = Vector3.Cross(normal, u);
        for (int first = 0; first < fragments.Count; first++)
        for (int second = first + 1; second < fragments.Count; second++)
        {
            Vector3[] a = fragments[first], b = fragments[second];
            if (!a.Any(point => b.Any(other => Vector3.DistanceSquared(point, other) <= 1e-6f)))
                continue;
            var points = new List<(Vector3 World, Vector2 Local)>();
            foreach (Vector3 point in a.Concat(b))
                if (!points.Any(other => Vector3.DistanceSquared(other.World, point) <= 1e-6f))
                    points.Add((point, new(Vector3.Dot(point, u), Vector3.Dot(point, v))));
            points.Sort((left, right) => left.Local.X == right.Local.X
                ? left.Local.Y.CompareTo(right.Local.Y) : left.Local.X.CompareTo(right.Local.X));
            var lower = new List<(Vector3 World, Vector2 Local)>();
            foreach (var point in points)
            {
                while (lower.Count >= 2 && Turn(lower[^2].Local, lower[^1].Local, point.Local) <= 0)
                    lower.RemoveAt(lower.Count - 1);
                lower.Add(point);
            }
            var upper = new List<(Vector3 World, Vector2 Local)>();
            for (int index = points.Count - 1; index >= 0; index--)
            {
                var point = points[index];
                while (upper.Count >= 2 && Turn(upper[^2].Local, upper[^1].Local, point.Local) <= 0)
                    upper.RemoveAt(upper.Count - 1);
                upper.Add(point);
            }
            Vector3[] hull = lower.Take(lower.Count - 1).Concat(upper.Take(upper.Count - 1))
                .Select(point => point.World).ToArray();
            float sum = Area(a, normal) + Area(b, normal);
            if (hull.Length < 3 || MathF.Abs(Area(hull, normal) - sum) > MathF.Max(0.001f, sum * 0.0001f))
                continue;
            fragments[first] = hull;
            fragments.RemoveAt(second);
            first = -1;
            break;
        }
        return fragments;
    }

    private static float Turn(Vector2 a, Vector2 b, Vector2 c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static Vector3[] Clip(Vector3[] polygon, Plane plane, bool positive)
    {
        if (polygon.Length == 0) return polygon;
        var result = new List<Vector3>(polygon.Length + 2);
        Vector3 prior = polygon[^1];
        float priorDistance = Vector3.Dot(prior, plane.Normal) - plane.Distance;
        bool priorInside = positive ? priorDistance >= 0 : priorDistance <= 0;
        foreach (Vector3 current in polygon)
        {
            float distance = Vector3.Dot(current, plane.Normal) - plane.Distance;
            bool inside = positive ? distance >= 0 : distance <= 0;
            if (inside != priorInside)
            {
                float fraction = priorDistance / (priorDistance - distance);
                Vector3 point = Vector3.Lerp(prior, current, fraction);
                if (result.Count == 0 || Vector3.DistanceSquared(result[^1], point) > 1e-8f)
                    result.Add(point);
            }
            if (inside && (result.Count == 0 || Vector3.DistanceSquared(result[^1], current) > 1e-8f))
                result.Add(current);
            prior = current;
            priorDistance = distance;
            priorInside = inside;
        }
        if (result.Count > 1 && Vector3.DistanceSquared(result[0], result[^1]) <= 1e-8f)
            result.RemoveAt(result.Count - 1);
        return result.Count < 3 ? [] : result.ToArray();
    }

    private static Vector3[] Section(Bounds world, Plane plane)
    {
        Vector3 min = Vector(world.MidPoint) - Vector(world.HalfSize);
        Vector3 max = Vector(world.MidPoint) + Vector(world.HalfSize);
        var corners = new Vector3[8];
        for (int index = 0; index < 8; index++)
            corners[index] = new((index & 1) == 0 ? min.X : max.X,
                (index & 2) == 0 ? min.Y : max.Y, (index & 4) == 0 ? min.Z : max.Z);
        var points = new List<Vector3>();
        for (int first = 0; first < 8; first++)
        for (int axis = 0; axis < 3; axis++)
        {
            int second = first ^ (1 << axis);
            if (first >= second) continue;
            float a = Vector3.Dot(corners[first], plane.Normal) - plane.Distance;
            float b = Vector3.Dot(corners[second], plane.Normal) - plane.Distance;
            if (a * b > 0) continue;
            Vector3 point = MathF.Abs(a - b) < 1e-7f ? corners[first] :
                Vector3.Lerp(corners[first], corners[second], a / (a - b));
            if (!points.Any(other => Vector3.DistanceSquared(other, point) <= 1e-8f)) points.Add(point);
        }
        if (points.Count < 3) return [];
        Vector3 center = points.Aggregate(Vector3.Zero, (sum, point) => sum + point) / points.Count;
        Vector3 u = Basis(plane.Normal), v = Vector3.Cross(plane.Normal, u);
        return points.OrderBy(point => MathF.Atan2(Vector3.Dot(point - center, v), Vector3.Dot(point - center, u))).ToArray();
    }

    private static Vector3 Basis(Vector3 normal) => Vector3.Normalize(
        Vector3.Cross(MathF.Abs(normal.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitY, normal));

    private static float Area(Vector3[] polygon, Vector3 normal)
    {
        if (polygon.Length < 3) return 0;
        Vector3 area = Vector3.Zero;
        for (int index = 1; index + 1 < polygon.Length; index++)
            area += Vector3.Cross(polygon[index] - polygon[0], polygon[index + 1] - polygon[0]);
        return MathF.Abs(Vector3.Dot(area, normal)) * 0.5f;
    }

    private static bool InsideBounds(Vector3 point, Bounds bounds)
    {
        Vector3 delta = Vector3.Abs(point - Vector(bounds.MidPoint));
        Vector3 half = Vector(bounds.HalfSize);
        return delta.X <= half.X + PlaneTolerance && delta.Y <= half.Y + PlaneTolerance && delta.Z <= half.Z + PlaneTolerance;
    }

    private static byte AxisType(Vector3 normal) =>
        normal == Vector3.UnitX ? (byte)0 :
        normal == Vector3.UnitY ? (byte)1 :
        normal == Vector3.UnitZ ? (byte)2 : (byte)3;
    private static byte SignBits(Vector3 normal) => (byte)((normal.X < 0 ? 1 : 0) |
        (normal.Y < 0 ? 2 : 0) | (normal.Z < 0 ? 4 : 0));
    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static Vector3 Vector(Vec3 value) => new(value.X, value.Y, value.Z);
    private static Vec3 Vec(Vector3 value) => new() { X = value.X, Y = value.Y, Z = value.Z };
}
