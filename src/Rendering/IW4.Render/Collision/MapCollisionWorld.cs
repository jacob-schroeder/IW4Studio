using System.Numerics;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.XModel;
using IW4.Game.Codecs.XModel;
using ModelBounds = IW4.Game.Math.Bounds;
using Vec3 = IW4.Game.Math.Vec3;
using IW4.Render.Transforms;

namespace IW4.Render.Collision;

/// <summary>Shared static ClipMap sweeps in native Z-up coordinates.</summary>
internal sealed class MapCollisionWorld
{
    // FUN_00160b10 in default_mp.elf passes 0x811, or 0xc11 for item-clip FX.
    private const uint FxContents = 0x811;
    private const uint FxItemContents = 0xc11;
    private const uint FountainContents = 0x2001;
    // TU1.14 player think 0x169328 writes this mask to pmove +0x54.
    // The script playerPhysicsTrace mask omits PlayerClip.
    private const uint PlayerContents = 0x02810011;
    // TU1.14 Bullet_Trace 0x1646C4-0x1646E0 passes 0x02806831 to the world trace.
    private const uint BulletContents = 0x02806831;
    private const uint IncludedContents = FxItemContents | FountainContents | PlayerContents | BulletContents;
    private const int LeafSize = 8;

    private readonly ClipMapAsset _clip;
    private readonly Matrix4x4[] _modelWorldToLocal;
    private readonly MapCollisionPrimitive[] _primitives;
    private readonly int[] _order;
    private readonly MapCollisionNode[] _nodes;

    internal MapCollisionWorld(ClipMapAsset clip)
    {
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        _modelWorldToLocal = new Matrix4x4[clip.StaticModelList.Count];

        var primitives = new List<MapCollisionPrimitive>();
        AddWorldBrushes(primitives);
        AddWorldTriangles(primitives);
        AddStaticModels(primitives);
        foreach (MapCollisionPrimitive primitive in primitives)
        {
            if (primitive.Kind != MapCollisionKind.StaticModel &&
                (primitive.Contents & PlayerContents) != 0 &&
                (LowestPlayerSurface is null || primitive.Min.Z < LowestPlayerSurface))
                LowestPlayerSurface = primitive.Min.Z;
        }
        _primitives = primitives.ToArray();
        _order = Enumerable.Range(0, _primitives.Length).ToArray();
        _nodes = _order.Length == 0 ? [] : new MapCollisionNode[CountNodes(_order.Length)];
        if (_order.Length == 0) return;

        // Sort indices so partitioning never needs to move the geometry.
        IComparer<int>[] comparers = [CompareAxis(0), CompareAxis(1), CompareAxis(2)];
        int next = 0;
        BuildNode(0, _order.Length, comparers, ref next);

        IComparer<int> CompareAxis(int axis) => Comparer<int>.Create((a, b) =>
            Center(a, axis).CompareTo(Center(b, axis)));

        float Center(int primitive, int axis) => _primitives[primitive].Min[axis] + _primitives[primitive].Max[axis];
    }

    internal float? LowestPlayerSurface { get; }

    internal MapCollisionHit TracePlayer(Vector3 start, Vector3 end, float height)
    {
        // Player origin is at the feet. Bounds at 0x511390 and stance code at 0x234EC.
        float halfHeight = height * 0.5f;
        Vector3 midpoint = new(0, 0, halfHeight);
        TraceCore(start + midpoint, end + midpoint, new Vector3(15, 15, halfHeight), PlayerContents, out var hit);
        return hit;
    }

    internal MapCollisionHit TraceBullet(Vector3 start, Vector3 end)
    {
        TraceCore(start, end, Vector3.Zero, BulletContents, out var hit);
        return hit;
    }

    internal bool TraceEffect(
        Vector3 start,
        Vector3 end,
        Vector3 halfSize,
        out MapCollisionHit hit,
        bool useItemClip = false)
        => TraceCore(start, end, halfSize, useItemClip ? FxItemContents : FxContents, out hit);

    internal bool TraceFountain(Vector3 start, Vector3 end, out MapCollisionHit hit) =>
        TraceCore(start, end, Vector3.Zero, FountainContents, out hit);

    private bool TraceCore(
        Vector3 start, Vector3 end, Vector3 halfSize, uint mask,
        out MapCollisionHit hit)
    {
        hit = new MapCollisionHit(1f, Vector3.Zero, false, CollisionSurfaceFlags.None);
        if (_nodes.Length == 0)
            return false;

        halfSize = Vector3.Abs(halfSize);
        TraceNode(0, start, end - start, halfSize, mask, ref hit);
        return hit.Fraction < 1f || hit.StartSolid;
    }

    private void AddWorldBrushes(List<MapCollisionPrimitive> primitives)
    {
        var included = new bool[_clip.Brushes.Count];
        foreach (CLeaf leaf in _clip.Leafs)
            CollectLeafBrushes(leaf.LeafBrushNode, included, 0);

        int count = Math.Min(_clip.Brushes.Count, Math.Min(_clip.BrushBounds.Count, _clip.BrushContents.Count));
        for (int i = 0; i < count; i++)
        {
            uint brushContents = _clip.BrushContents[i];
            if (!included[i] || (brushContents & IncludedContents) == 0)
                continue;

            ModelBounds bounds = _clip.BrushBounds[i];
            Vector3 center = ToVector(bounds.MidPoint);
            Vector3 extent = Vector3.Abs(ToVector(bounds.HalfSize));
            if (!RenderNumerics.IsFinite(center) || !RenderNumerics.IsFinite(extent))
                continue;

            primitives.Add(new MapCollisionPrimitive(MapCollisionKind.Brush, i, brushContents,
                center - extent, center + extent, CollisionSurfaceFlags.None));
        }
    }

    private void CollectLeafBrushes(int index, bool[] included, int depth)
    {
        if (index <= 0 || index >= _clip.LeafBrushNodes.Count || depth > _clip.LeafBrushNodes.Count)
            return;

        CLeafBrushNode node = _clip.LeafBrushNodes[index];
        if (node.LeafBrushCount > 0)
        {
            foreach (ushort brushIndex in node.Data.Brushes)
                if (brushIndex < included.Length)
                    included[brushIndex] = true;
            return;
        }

        IReadOnlyList<ushort>? children = node.Data.Children?.ChildOffsets;
        if (children is null)
            return;
        if (node.LeafBrushCount == -1)
            CollectLeafBrushes(index + 1, included, depth + 1);
        foreach (ushort offset in children)
            if (offset != 0)
                CollectLeafBrushes(index + offset, included, depth + 1);
    }

    private void AddWorldTriangles(List<MapCollisionPrimitive> primitives)
    {
        int triangleCount = Math.Min(_clip.TriCount, _clip.TriIndices.Count / 3);
        var triangleContents = new uint[triangleCount];
        var triangleSurfaceFlags = new CollisionSurfaceFlags[triangleCount];
        foreach (CLeaf leaf in _clip.Leafs)
        {
            int end = Math.Min(_clip.AabbTrees.Count, leaf.FirstCollAabbIndex + leaf.CollAabbCount);
            for (int i = leaf.FirstCollAabbIndex; i < end; i++)
                CollectTerrainContents(i, triangleContents, triangleSurfaceFlags, 0);
        }

        for (int i = 0; i < triangleCount; i++)
        {
            uint value = triangleContents[i];
            if ((value & IncludedContents) == 0)
                continue;

            int first = i * 3;
            int i0 = _clip.TriIndices[first];
            int i1 = _clip.TriIndices[first + 1];
            int i2 = _clip.TriIndices[first + 2];
            if (i0 >= _clip.Verts.Count || i1 >= _clip.Verts.Count || i2 >= _clip.Verts.Count)
                continue;

            Vector3 a = ToVector(_clip.Verts[i0]);
            Vector3 b = ToVector(_clip.Verts[i1]);
            Vector3 c = ToVector(_clip.Verts[i2]);
            if (!RenderNumerics.IsFinite(a) || !RenderNumerics.IsFinite(b) || !RenderNumerics.IsFinite(c) ||
                Vector3.Cross(b - a, c - a).LengthSquared() < 1e-12f)
                continue;

            primitives.Add(new MapCollisionPrimitive(MapCollisionKind.Terrain, i, value,
                Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)),
                triangleSurfaceFlags[i]));
        }
    }

    private void CollectTerrainContents(
        int index, uint[] contents, CollisionSurfaceFlags[] surfaceFlags, int depth)
    {
        if (index < 0 || index >= _clip.AabbTrees.Count || depth > _clip.AabbTrees.Count)
            return;

        CollisionAabbTree tree = _clip.AabbTrees[index];
        if (tree.ChildCount != 0)
        {
            int end = Math.Min(_clip.AabbTrees.Count, tree.FirstChildOrPartitionIndex + tree.ChildCount);
            for (int child = tree.FirstChildOrPartitionIndex; child < end; child++)
                CollectTerrainContents(child, contents, surfaceFlags, depth + 1);
            return;
        }

        int partitionIndex = tree.FirstChildOrPartitionIndex;
        if (partitionIndex < 0 || partitionIndex >= _clip.Partitions.Count ||
            tree.MaterialIndex >= _clip.Materials.Count)
            return;

        CollisionPartition partition = _clip.Partitions[partitionIndex];
        ClipMaterial material = _clip.Materials[tree.MaterialIndex];
        uint materialContents = unchecked((uint)material.Contents);
        int endTri = Math.Min(contents.Length, partition.FirstTri + partition.TriCount);
        for (int tri = Math.Max(0, partition.FirstTri); tri < endTri; tri++)
        {
            if (contents[tri] == 0 ||
                ((contents[tri] & PlayerContents) == 0 && (materialContents & PlayerContents) != 0))
                surfaceFlags[tri] = material.SurfaceFlags;
            contents[tri] |= materialContents;
        }
    }

    private void AddStaticModels(List<MapCollisionPrimitive> primitives)
    {
        for (int i = 0; i < _clip.StaticModelList.Count; i++)
        {
            ClipStaticModel placement = _clip.StaticModelList[i];
            XModelAsset? model = placement.XModel;
            if (model is null || !TryGetCollisionSurfaces(model, out IReadOnlyList<XSurface> surfaces,
                    out int surfaceCount))
                continue;

            uint modelContents = unchecked((uint)model.Contents);
            foreach (XModelCollSurf collisionSurface in model.CollSurfs)
                modelContents |= unchecked((uint)collisionSurface.Contents);
            if ((modelContents & IncludedContents) == 0)
                continue;
            bool hasCollisionGeometry = false;
            for (int surfaceIndex = 0; surfaceIndex < surfaceCount; surfaceIndex++)
            {
                XSurface surface = surfaces[surfaceIndex];
                foreach (XRigidVertList rigid in surface.VertList)
                {
                    if (rigid.TriCount > 0 && rigid.CollisionTree is { Nodes.Count: > 0 })
                    {
                        hasCollisionGeometry = true;
                        break;
                    }
                }
                if (hasCollisionGeometry)
                    break;
            }
            if (!hasCollisionGeometry ||
                !TryGetStaticTransforms(placement, out Matrix4x4 worldToLocal))
                continue;

            Vector3 center = ToVector(placement.Bounds.MidPoint);
            Vector3 extent = Vector3.Abs(ToVector(placement.Bounds.HalfSize));
            if (!RenderNumerics.IsFinite(center) || !RenderNumerics.IsFinite(extent))
                continue;
            _modelWorldToLocal[i] = worldToLocal;
            primitives.Add(new MapCollisionPrimitive(MapCollisionKind.StaticModel, i, modelContents,
                center - extent, center + extent, CollisionSurfaceFlags.None));
        }
    }

    private static bool TryGetCollisionSurfaces(
        XModelAsset model, out IReadOnlyList<XSurface> surfaces, out int surfaceCount)
    {
        surfaces = [];
        surfaceCount = 0;
        int lodIndex = model.CollLod;
        if (lodIndex < model.MaxLoadedLod || lodIndex >= model.Lods.Count ||
            (model.NumLods != 0 && lodIndex >= model.NumLods))
            return false;
        XModelLodInfo lod = model.Lods[lodIndex];
        IReadOnlyList<XSurface>? rows = lod.ModelSurfs?.Surfaces;
        if (rows is null || lod.NumSurfs == 0 || lod.NumSurfs > rows.Count)
            return false;
        surfaces = rows;
        surfaceCount = lod.NumSurfs;
        return true;
    }

    private static bool TryGetStaticTransforms(
        ClipStaticModel placement,
        out Matrix4x4 worldToLocal)
    {
        worldToLocal = default;
        if (placement.InvScaledAxis.Count != 3)
            return false;

        Vector3 axis0 = ToVector(placement.InvScaledAxis[0]);
        Vector3 axis1 = ToVector(placement.InvScaledAxis[1]);
        Vector3 axis2 = ToVector(placement.InvScaledAxis[2]);
        if (!RenderNumerics.IsFinite(axis0) || !RenderNumerics.IsFinite(axis1) || !RenderNumerics.IsFinite(axis2) ||
            !RenderNumerics.IsFinite(ToVector(placement.Origin)))
            return false;

        // ClipStaticModel stores the transposed inverse-scaled placement axes.
        worldToLocal = new Matrix4x4(
            axis0.X, axis0.Y, axis0.Z, 0f,
            axis1.X, axis1.Y, axis1.Z, 0f,
            axis2.X, axis2.Y, axis2.Z, 0f,
            0f, 0f, 0f, 1f);
        return Matrix4x4.Invert(worldToLocal, out Matrix4x4 localToWorld) &&
            RenderNumerics.IsFinite(new Vector3(localToWorld.M11, localToWorld.M12, localToWorld.M13)) &&
            RenderNumerics.IsFinite(new Vector3(localToWorld.M21, localToWorld.M22, localToWorld.M23)) &&
            RenderNumerics.IsFinite(new Vector3(localToWorld.M31, localToWorld.M32, localToWorld.M33));
    }

    private int BuildNode(int start, int count, IComparer<int>[] comparers, ref int next)
    {
        int node = next++;
        Vector3 min = new(float.PositiveInfinity);
        Vector3 max = new(float.NegativeInfinity);
        for (int i = start; i < start + count; i++)
        {
            ref readonly var primitive = ref _primitives[_order[i]];
            min = Vector3.Min(min, primitive.Min);
            max = Vector3.Max(max, primitive.Max);
        }

        int left = 0, right = 0;
        if (count > LeafSize)
        {
            Vector3 size = max - min;
            int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            Array.Sort(_order, start, count, comparers[axis]);
            int leftCount = count / 2;
            left = BuildNode(start, leftCount, comparers, ref next);
            right = BuildNode(start + leftCount, count - leftCount, comparers, ref next);
        }
        _nodes[node] = new MapCollisionNode(min, max, start, count, left, right);
        return node;
    }

    private static int CountNodes(int count)
    {
        if (count <= LeafSize)
            return 1;
        int leftCount = count / 2;
        return 1 + CountNodes(leftCount) + CountNodes(count - leftCount);
    }

    private void TraceNode(int index, Vector3 start, Vector3 delta, Vector3 halfSize, uint mask,
        ref MapCollisionHit hit)
    {
        ref readonly var node = ref _nodes[index];
        if (hit.StartSolid ||
            !SweepIntersectsBounds(start, delta, halfSize, node.Min, node.Max, hit.Fraction))
            return;

        if (node.Count > LeafSize)
        {
            TraceNode(node.Left, start, delta, halfSize, mask, ref hit);
            TraceNode(node.Right, start, delta, halfSize, mask, ref hit);
            return;
        }

        int end = node.Start + node.Count;
        for (int i = node.Start; i < end && !hit.StartSolid; i++)
        {
            ref readonly var primitive = ref _primitives[_order[i]];
            // 0x227E14-0x227E4C reaches static models only for a point trace.
            if ((mask == PlayerContents && primitive.Kind == MapCollisionKind.StaticModel) ||
                (primitive.Contents & mask) == 0 ||
                !SweepIntersectsBounds(start, delta, halfSize, primitive.Min, primitive.Max, hit.Fraction))
                continue;

            switch (primitive.Kind)
            {
                case MapCollisionKind.Brush:
                    TraceBrush(_clip.Brushes[primitive.Index], primitive.Min, primitive.Max,
                        start, delta, halfSize, ref hit);
                    break;
                case MapCollisionKind.Terrain:
                    TraceTerrainTriangle(primitive.Index, primitive.SurfaceFlags,
                        start, delta, halfSize, ref hit);
                    break;
                case MapCollisionKind.StaticModel:
                    TraceStaticModel(primitive.Index, primitive.Contents,
                        start, delta, halfSize, mask, ref hit);
                    break;
            }
        }
    }

    private void TraceStaticModel(
        int modelIndex, uint modelContents,
        Vector3 start, Vector3 delta, Vector3 halfSize, uint mask,
        ref MapCollisionHit hit)
    {
        ClipStaticModel placement = _clip.StaticModelList[modelIndex];
        XModelAsset? model = placement.XModel;
        if (model is null || !TryGetCollisionSurfaces(model, out IReadOnlyList<XSurface> surfaces,
                out int surfaceCount))
            return;

        Matrix4x4 worldToLocal = _modelWorldToLocal[modelIndex];
        Vector3 localStart = Vector3.TransformNormal(start - ToVector(placement.Origin), worldToLocal);
        Vector3 localDelta = Vector3.TransformNormal(delta, worldToLocal);
        Vector3 axisX = Vector3.TransformNormal(Vector3.UnitX, worldToLocal);
        Vector3 axisY = Vector3.TransformNormal(Vector3.UnitY, worldToLocal);
        Vector3 axisZ = Vector3.TransformNormal(Vector3.UnitZ, worldToLocal);
        Vector3 localEnvelope = Vector3.Abs(axisX) * halfSize.X +
            Vector3.Abs(axisY) * halfSize.Y + Vector3.Abs(axisZ) * halfSize.Z;
        Matrix4x4 normalToWorld = Matrix4x4.Transpose(worldToLocal);

        int rigidOrdinal = 0;
        for (int surfaceIndex = 0; surfaceIndex < surfaceCount && !hit.StartSolid; surfaceIndex++)
        {
            XSurface surface = surfaces[surfaceIndex];
            for (int index = 0; index < surface.VertList.Count; index++)
            {
                XRigidVertList rigid = surface.VertList[index];
                XModelCollSurf? collisionSurface = rigidOrdinal < model.CollSurfs.Count
                    ? model.CollSurfs[rigidOrdinal]
                    : null;
                rigidOrdinal++;
                uint contents = mask == BulletContents && collisionSurface is not null
                    ? unchecked((uint)collisionSurface.Contents)
                    : modelContents;
                if ((contents & mask) == 0)
                    continue;
                XSurfaceCollisionTree? tree = rigid.CollisionTree;
                if (rigid.TriCount == 0 || tree is not { Nodes.Count: > 0 })
                    continue;
                TraceStaticTree(tree, surface, rigid, 0,
                    localStart, localDelta, localEnvelope, halfSize,
                    axisX, axisY, axisZ, normalToWorld,
                    collisionSurface?.SurfaceFlags ?? CollisionSurfaceFlags.None, ref hit, 0);
                if (hit.StartSolid)
                    return;
            }
        }
    }

    private static void TraceStaticTree(
        XSurfaceCollisionTree tree,
        XSurface surface,
        XRigidVertList rigid,
        int nodeIndex,
        Vector3 start,
        Vector3 delta,
        Vector3 localEnvelope,
        Vector3 halfSize,
        Vector3 axisX,
        Vector3 axisY,
        Vector3 axisZ,
        Matrix4x4 normalToWorld,
        CollisionSurfaceFlags surfaceFlags,
        ref MapCollisionHit hit,
        int depth)
    {
        if (hit.StartSolid || depth > tree.Nodes.Count ||
            (uint)nodeIndex >= (uint)tree.Nodes.Count)
            return;
        XSurfaceCollisionNode node = tree.Nodes[nodeIndex];
        if (TryGetStaticNodeBounds(tree, node.Aabb, out Vector3 min, out Vector3 max) &&
            !SweepIntersectsBounds(start, delta, localEnvelope, min, max, hit.Fraction))
            return;

        int count = node.ChildCount & 0x7fff;
        int first = node.ChildBeginIndex;
        if ((node.ChildCount & 0x8000) == 0)
        {
            int endNode = Math.Min(tree.Nodes.Count, first + count);
            for (int child = first; child < endNode && !hit.StartSolid; child++)
                TraceStaticTree(tree, surface, rigid, child, start, delta,
                    localEnvelope, halfSize, axisX, axisY, axisZ, normalToWorld,
                    surfaceFlags, ref hit, depth + 1);
            return;
        }

        int endLeaf = Math.Min(tree.Leafs.Count, first + count);
        for (int leafIndex = first; leafIndex < endLeaf && !hit.StartSolid; leafIndex++)
        {
            ushort encoded = tree.Leafs[leafIndex].TriangleBeginIndex;
            int triangle = encoded & 0x7fff;
            int triangleCount = (encoded & 0x8000) != 0 ? 2 : 1;
            int rigidEnd = rigid.TriOffset + rigid.TriCount;
            for (int i = 0; i < triangleCount && !hit.StartSolid; i++)
            {
                int triangleIndex = triangle + i;
                int firstIndex = triangleIndex * 3;
                if (triangleIndex < rigid.TriOffset || triangleIndex >= rigidEnd ||
                    firstIndex > surface.TriIndices.Count - 3)
                    continue;

                int i0 = surface.TriIndices[firstIndex];
                int i1 = surface.TriIndices[firstIndex + 1];
                int i2 = surface.TriIndices[firstIndex + 2];
                if (i0 >= surface.VertCount || i1 >= surface.VertCount || i2 >= surface.VertCount ||
                    !XSurfaceVertexCodec.TryReadPosition(surface.Verts0, i0, out Vector3 a) ||
                    !XSurfaceVertexCodec.TryReadPosition(surface.Verts0, i1, out Vector3 b) ||
                    !XSurfaceVertexCodec.TryReadPosition(surface.Verts0, i2, out Vector3 c))
                    continue;

                TraceTriangle(a, b, c, start, delta, halfSize,
                    axisX, axisY, axisZ, normalToWorld, surfaceFlags, ref hit);
            }
        }
    }

    private static bool TryGetStaticNodeBounds(
        XSurfaceCollisionTree tree,
        XSurfaceCollisionAabb aabb,
        out Vector3 min,
        out Vector3 max)
    {
        min = max = default;
        Vector3 scale = ToVector(tree.Scale);
        Vector3 translation = ToVector(tree.Trans);
        if (!RenderNumerics.IsFinite(translation) ||
            scale.X <= 0f || scale.Y <= 0f || scale.Z <= 0f ||
            float.IsNaN(scale.X) || float.IsNaN(scale.Y) || float.IsNaN(scale.Z))
            return false;

        min = new Vector3(aabb.MinsX / scale.X, aabb.MinsY / scale.Y, aabb.MinsZ / scale.Z) - translation;
        max = new Vector3(aabb.MaxsX / scale.X, aabb.MaxsY / scale.Y, aabb.MaxsZ / scale.Z) - translation;
        return RenderNumerics.IsFinite(min) && RenderNumerics.IsFinite(max) &&
            min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z;
    }

    private static bool SweepIntersectsBounds(
        Vector3 start, Vector3 delta, Vector3 halfSize,
        Vector3 min, Vector3 max, float maxFraction)
    {
        float enter = 0f;
        float leave = maxFraction;
        for (int axis = 0; axis < 3; axis++)
        {
            float origin = start[axis];
            float velocity = delta[axis];
            float low = min[axis] - halfSize[axis];
            float high = max[axis] + halfSize[axis];
            if (velocity == 0f)
            {
                if (origin < low || origin > high)
                    return false;
                continue;
            }

            float first = (low - origin) / velocity;
            float last = (high - origin) / velocity;
            if (velocity < 0f)
                (first, last) = (last, first);
            enter = MathF.Max(enter, first);
            leave = MathF.Min(leave, last);
            if (enter > leave)
                return false;
        }
        return true;
    }

    private void TraceBrush(
        CBrush brush, Vector3 min, Vector3 max,
        Vector3 start, Vector3 delta, Vector3 halfSize,
        ref MapCollisionHit hit)
    {
        float enter = float.NegativeInfinity;
        float leave = hit.Fraction;
        Vector3 normal = Vector3.Zero;
        CollisionSurfaceFlags surfaceFlags = CollisionSurfaceFlags.None;
        bool startInside = true;
        for (int axis = 0; axis < 3; axis++)
        {
            Vector3 positive = axis switch
            {
                0 => Vector3.UnitX,
                1 => Vector3.UnitY,
                _ => Vector3.UnitZ
            };
            int positiveMaterial = axis + 3 < brush.AxialMaterialNum.Count
                ? brush.AxialMaterialNum[axis + 3]
                : -1;
            int negativeMaterial = axis < brush.AxialMaterialNum.Count
                ? brush.AxialMaterialNum[axis]
                : -1;
            if (!ClipBrushPlane(positive, max[axis], GetSurfaceFlags(positiveMaterial),
                    start, delta, halfSize,
                    ref enter, ref leave, ref normal, ref surfaceFlags, ref startInside) ||
                !ClipBrushPlane(-positive, -min[axis], GetSurfaceFlags(negativeMaterial),
                    start, delta, halfSize,
                    ref enter, ref leave, ref normal, ref surfaceFlags, ref startInside))
                return;
        }

        for (int index = 0; index < brush.Sides.Count; index++)
        {
            CPlane? plane = brush.Sides[index].Plane;
            if (plane is null)
                continue;
            if (!ClipBrushPlane(ToVector(plane.Normal), plane.Dist, GetSurfaceFlags(brush.Sides[index].MaterialNum),
                    start, delta, halfSize, ref enter, ref leave, ref normal, ref surfaceFlags, ref startInside))
                return;
        }

        if (startInside)
            hit = new MapCollisionHit(0f, Vector3.Zero, true, CollisionSurfaceFlags.None);
        else if (enter >= 0f && enter < hit.Fraction)
            hit = new MapCollisionHit(enter, normal, false, surfaceFlags);
    }

    private CollisionSurfaceFlags GetSurfaceFlags(int materialIndex) =>
        (uint)materialIndex < (uint)_clip.Materials.Count
            ? _clip.Materials[materialIndex].SurfaceFlags
            : CollisionSurfaceFlags.None;

    private static bool ClipBrushPlane(
        Vector3 normal, float dist, CollisionSurfaceFlags planeSurfaceFlags,
        Vector3 start, Vector3 delta, Vector3 halfSize,
        ref float enter, ref float leave, ref Vector3 hitNormal,
        ref CollisionSurfaceFlags hitSurfaceFlags, ref bool startInside)
    {
        float expanded = dist + Vector3.Dot(Vector3.Abs(normal), halfSize);
        float startDistance = Vector3.Dot(start, normal) - expanded;
        if (startDistance >= 0f)
            startInside = false;
        float movement = Vector3.Dot(delta, normal);
        if (startDistance == 0f && movement >= 0f)
            return false;
        if (movement == 0f)
            return startDistance <= 0f;

        float fraction = -startDistance / movement;
        if (movement < 0f)
        {
            if (fraction > enter)
            {
                enter = fraction;
                hitNormal = normal;
                hitSurfaceFlags = planeSurfaceFlags;
            }
        }
        else
            leave = MathF.Min(leave, fraction);
        return enter <= leave;
    }

    private void TraceTerrainTriangle(
        int index, CollisionSurfaceFlags surfaceFlags,
        Vector3 start, Vector3 delta, Vector3 halfSize,
        ref MapCollisionHit hit)
    {
        int first = index * 3;
        Vector3 a = ToVector(_clip.Verts[_clip.TriIndices[first]]);
        Vector3 b = ToVector(_clip.Verts[_clip.TriIndices[first + 1]]);
        Vector3 c = ToVector(_clip.Verts[_clip.TriIndices[first + 2]]);
        TraceTriangle(a, b, c, start, delta, halfSize,
            Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Matrix4x4.Identity,
            surfaceFlags, ref hit);
    }

    private static void TraceTriangle(
        Vector3 a, Vector3 b, Vector3 c,
        Vector3 start, Vector3 delta, Vector3 halfSize,
        Vector3 axisX, Vector3 axisY, Vector3 axisZ,
        Matrix4x4 normalToWorld,
        CollisionSurfaceFlags surfaceFlags,
        ref MapCollisionHit hit)
    {
        Vector3 ab = b - a;
        Vector3 bc = c - b;
        Vector3 ca = a - c;
        Vector3 faceNormal = Vector3.Cross(ab, bc);
        if (faceNormal.LengthSquared() < 1e-12f ||
            (halfSize == Vector3.Zero && Vector3.Dot(start - a, faceNormal) == 0f))
            return;
        float enter = float.NegativeInfinity;
        float leave = hit.Fraction;
        Vector3 normal = Vector3.Zero;
        bool startInside = true;

        // The separating axes are the box faces, triangle face and all
        // nine edge cross products. Clip the same time interval on each.
        if (!ClipAxis(Vector3.Cross(axisY, axisZ)) ||
            !ClipAxis(Vector3.Cross(axisZ, axisX)) ||
            !ClipAxis(Vector3.Cross(axisX, axisY)) ||
            !ClipAxis(faceNormal) || !ClipEdge(ab) || !ClipEdge(bc) || !ClipEdge(ca))
            return;

        if (startInside)
            hit = new MapCollisionHit(0f, Vector3.Zero, true, CollisionSurfaceFlags.None);
        else if (enter >= 0f && enter < hit.Fraction)
            hit = new MapCollisionHit(enter,
                Vector3.Normalize(Vector3.TransformNormal(normal, normalToWorld)), false,
                surfaceFlags);

        bool ClipEdge(Vector3 edge) =>
            ClipAxis(Vector3.Cross(edge, axisX)) &&
            ClipAxis(Vector3.Cross(edge, axisY)) &&
            ClipAxis(Vector3.Cross(edge, axisZ));

        bool ClipAxis(Vector3 axis)
        {
            float lengthSquared = axis.LengthSquared();
            if (lengthSquared < 1e-12f)
                return true;

            float aProjection = Vector3.Dot(a, axis);
            float bProjection = Vector3.Dot(b, axis);
            float cProjection = Vector3.Dot(c, axis);
            float low = MathF.Min(aProjection, MathF.Min(bProjection, cProjection));
            float high = MathF.Max(aProjection, MathF.Max(bProjection, cProjection));
            float radius = MathF.Abs(Vector3.Dot(axis, axisX)) * halfSize.X +
                MathF.Abs(Vector3.Dot(axis, axisY)) * halfSize.Y +
                MathF.Abs(Vector3.Dot(axis, axisZ)) * halfSize.Z;
            float origin = Vector3.Dot(start, axis);
            float velocity = Vector3.Dot(delta, axis);
            float minCenter = low - radius;
            float maxCenter = high + radius;
            if (origin <= minCenter || origin >= maxCenter)
                startInside = false;
            if (minCenter < maxCenter &&
                ((origin == minCenter && velocity <= 0f) ||
                 (origin == maxCenter && velocity >= 0f)))
                return false;
            if (velocity == 0f)
                return origin >= minCenter && origin <= maxCenter;

            float first = (minCenter - origin) / velocity;
            float last = (maxCenter - origin) / velocity;
            Vector3 candidateNormal = -axis;
            if (velocity < 0f)
            {
                (first, last) = (last, first);
                candidateNormal = axis;
            }
            if (first > enter)
            {
                enter = first;
                normal = candidateNormal;
            }
            leave = MathF.Min(leave, last);
            return enter <= leave;
        }
    }

    private static Vector3 ToVector(Vec3 value) => new(value.X, value.Y, value.Z);
}
