using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Physics;
using IW4.Game.Math;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private CPlane PlaneAt(int p) => new() { Normal = Vec(p), Dist = F32(p + 12),
        Type = (CPlaneType)B(p + 16), SignBits = B(p + 17), Pad12 = Bytes(p + 18, 2).ToArray() };
    private CBrushSide SideAt(int p) => new() { Plane = PlanePointerAt(p), MaterialNum = U16(p + 4),
        FirstAdjacentSideOffset = B(p + 6), EdgeCount = B(p + 7) };
    private CPlane? PlanePointerAt(int field) => U32(field) == 0 ? null : PlaneAt(ArrayAt(field, 1, CPlane.SerializedSize));
    private CLeaf LeafAt(int p) => new() { FirstCollAabbIndex = U16(p), CollAabbCount = U16(p + 2),
        BrushContents = (CollisionContents)I32(p + 4), TerrainContents = (CollisionContents)I32(p + 8),
        Mins = Vec(p + 12), Maxs = Vec(p + 24), LeafBrushNode = I32(p + 36) };

    private ClipMapAsset ReadClipMap(int p)
    {
        var name = String(p);
        int planeCount = I32(p + 8);
        int planeBase = ArrayAt(p + 0xC, planeCount, CPlane.SerializedSize);
        var planes = new CPlane[planeCount];
        for (int i = 0; i < planes.Length; i++) planes[i] = PlaneAt(planeBase + i * CPlane.SerializedSize);
        int staticCount = Count(U32(p + 0x10));
        int staticBase = ArrayAt(p + 0x14, staticCount, ClipStaticModel.SerializedSize);
        var statics = new ClipStaticModel[staticCount];
        for (int i = 0; i < staticCount; i++)
        {
            int s = staticBase + i * ClipStaticModel.SerializedSize;
            statics[i] = new ClipStaticModel { XModel = Model(s), Origin = Vec(s + 4),
                InvScaledAxis = [Vec(s + 0x10), Vec(s + 0x1C), Vec(s + 0x28)], Bounds = BoundsAt(s + 0x34) };
        }
        int materialCount = Count(U32(p + 0x18));
        int materialBase = ArrayAt(p + 0x1C, materialCount, ClipMaterial.SerializedSize);
        var materials = new ClipMaterial[materialCount];
        for (int i = 0; i < materialCount; i++)
        {
            int m = materialBase + i * ClipMaterial.SerializedSize;
            materials[i] = new ClipMaterial { Name = String(m), SurfaceFlags = (CollisionSurfaceFlags)I32(m + 4),
                Contents = (CollisionContents)I32(m + 8) };
        }
        int sideCount = Count(U32(p + 0x20));
        int sideBase = ArrayAt(p + 0x24, sideCount, CBrushSide.SerializedSize);
        var sides = new CBrushSide[sideCount];
        for (int i = 0; i < sideCount; i++) sides[i] = SideAt(sideBase + i * CBrushSide.SerializedSize);
        int edgeCount = Count(U32(p + 0x28));
        int edges = ArrayAt(p + 0x2C, edgeCount, 1, 1);
        int nodeCount = Count(U32(p + 0x30));
        int nodeBase = ArrayAt(p + 0x34, nodeCount, CNode.SerializedSize);
        var nodes = new CNode[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            int n = nodeBase + i * CNode.SerializedSize;
            nodes[i] = new CNode { Plane = PlanePointerAt(n), Children = [I16(n + 4), I16(n + 6)] };
        }
        int leafCount = Count(U32(p + 0x38));
        int leafBase = ArrayAt(p + 0x3C, leafCount, CLeaf.SerializedSize);
        var leafs = new CLeaf[leafCount];
        for (int i = 0; i < leafCount; i++) leafs[i] = LeafAt(leafBase + i * CLeaf.SerializedSize);
        int leafBrushCount = Count(U32(p + 0x48));
        int leafBrushBase = ArrayAt(p + 0x4C, leafBrushCount, 2, 2);
        var leafBrushes = new ushort[leafBrushCount];
        for (int i = 0; i < leafBrushCount; i++) leafBrushes[i] = U16(leafBrushBase + 2 * i);
        int leafNodeCount = Count(U32(p + 0x40));
        int leafNodeBase = ArrayAt(p + 0x44, leafNodeCount, CLeafBrushNode.SerializedSize);
        var leafNodes = new CLeafBrushNode[leafNodeCount];
        for (int i = 0; i < leafNodeCount; i++)
        {
            int n = leafNodeBase + i * CLeafBrushNode.SerializedSize;
            short count = I16(n + 2);
            int leafBaseOffset = count > 0 ? ArrayAt(n + 8, count, 2, 2) : 0;
            var brushRows = new ushort[System.Math.Max(0, (int)count)];
            for (int j = 0; j < brushRows.Length; j++) brushRows[j] = U16(leafBaseOffset + 2 * j);
            leafNodes[i] = new CLeafBrushNode { Axis = B(n), Pad01 = B(n + 1), LeafBrushCount = count,
                Contents = I32(n + 4), Data = new CLeafBrushNodeData { Brushes = brushRows,
                    Children = count <= 0 ? new CLeafBrushNodeChildren { Dist = F32(n + 8), Range = F32(n + 12),
                        ChildOffsets = [U16(n + 16), U16(n + 18)] } : null } };
        }
        int surfaceCount = Count(U32(p + 0x50));
        int surfaceBase = ArrayAt(p + 0x54, surfaceCount, 4);
        var surfaces = new uint[surfaceCount];
        for (int i = 0; i < surfaceCount; i++) surfaces[i] = U32(surfaceBase + 4 * i);
        int vertCount = Count(U32(p + 0x58));
        int vertBase = ArrayAt(p + 0x5C, vertCount, 12);
        var verts = new Vec3[vertCount];
        for (int i = 0; i < vertCount; i++) verts[i] = Vec(vertBase + 12 * i);
        int triCount = I32(p + 0x60);
        int triBase = ArrayAt(p + 0x64, checked(triCount * 3), 2, 2);
        var indices = new ushort[checked(triCount * 3)];
        for (int i = 0; i < indices.Length; i++) indices[i] = U16(triBase + 2 * i);
        int walkCount = checked(((3 * triCount + 31) / 32) * 4);
        int walk = ArrayAt(p + 0x68, walkCount, 1, 1);
        int borderCount = I32(p + 0x6C);
        int borderBase = ArrayAt(p + 0x70, borderCount, CollisionBorder.SerializedSize);
        var borders = new CollisionBorder[borderCount];
        for (int i = 0; i < borderCount; i++) borders[i] = BorderAt(borderBase + i * CollisionBorder.SerializedSize);
        int partitionCount = I32(p + 0x74);
        int partitionBase = ArrayAt(p + 0x78, partitionCount, CollisionPartition.SerializedSize);
        var partitions = new CollisionPartition[partitionCount];
        for (int i = 0; i < partitionCount; i++)
        {
            int part = partitionBase + i * CollisionPartition.SerializedSize;
            int count = B(part + 1);
            int pb = ArrayAt(part + 8, count, CollisionBorder.SerializedSize);
            var partBorders = new CollisionBorder[count];
            for (int j = 0; j < count; j++) partBorders[j] = BorderAt(pb + j * CollisionBorder.SerializedSize);
            partitions[i] = new CollisionPartition { TriCount = B(part), BorderCount = (byte)count,
                FirstVertSegment = B(part + 2), Pad03 = B(part + 3), FirstTri = I32(part + 4), Borders = partBorders };
        }
        int aabbCount = I32(p + 0x7C);
        int aabbBase = ArrayAt(p + 0x80, aabbCount, CollisionAabbTree.SerializedSize, 16);
        var aabbs = new CollisionAabbTree[aabbCount];
        for (int i = 0; i < aabbCount; i++)
        {
            int a = aabbBase + i * CollisionAabbTree.SerializedSize;
            aabbs[i] = new CollisionAabbTree { Origin = Vec(a), MaterialIndex = U16(a + 12),
                ChildCount = U16(a + 14), HalfSize = Vec(a + 16), FirstChildOrPartitionIndex = I32(a + 28) };
        }
        int subCount = Count(U32(p + 0x84));
        int subBase = ArrayAt(p + 0x88, subCount, CModel.SerializedSize);
        var submodels = new CModel[subCount];
        for (int i = 0; i < subCount; i++)
        {
            int c = subBase + i * CModel.SerializedSize;
            submodels[i] = new CModel { Mins = Vec(c), Maxs = Vec(c + 12), Radius = F32(c + 24), Leaf = LeafAt(c + 28) };
        }
        int brushCount = U16(p + 0x8C);
        int brushBase = ArrayAt(p + 0x90, brushCount, CBrush.SerializedSize, 128);
        var brushes = new CBrush[brushCount];
        for (int i = 0; i < brushCount; i++)
        {
            int b = brushBase + i * CBrush.SerializedSize;
            int count = U16(b);
            int sb = ArrayAt(b + 4, count, CBrushSide.SerializedSize);
            var bs = sb == 0 ? [] : new CBrushSide[count];
            for (int j = 0; j < bs.Length; j++) bs[j] = SideAt(sb + j * CBrushSide.SerializedSize);
            int length = 0;
            for (int j = 0; j < 6; j++) length = Math.Max(length, B(b + 24 + j) + B(b + 30 + j));
            foreach (var side in bs) length = Math.Max(length, side.FirstAdjacentSideOffset + side.EdgeCount);
            int adj = ArrayAt(b + 8, length, 1, 1);
            var axial = new short[6];
            for (int j = 0; j < 6; j++) axial[j] = I16(b + 12 + j * 2);
            brushes[i] = new CBrush { NumSides = (ushort)count, GlassPieceIndex = U16(b + 2),
                Sides = bs, BaseAdjacentSide = adj == 0 ? [] : Bytes(adj, length).ToArray(),
                AxialMaterialNum = axial, FirstAdjacentSideOffsets = Bytes(b + 24, 6).ToArray(),
                EdgeCount = Bytes(b + 30, 6).ToArray() };
        }
        int boundsBase = ArrayAt(p + 0x94, brushCount, 24, 128);
        var brushBounds = new Bounds[brushCount];
        for (int i = 0; i < brushCount; i++) brushBounds[i] = BoundsAt(boundsBase + 24 * i);
        int contentsBase = ArrayAt(p + 0x98, brushCount, 4);
        var contents = new uint[brushCount];
        for (int i = 0; i < brushCount; i++) contents[i] = U32(contentsBase + 4 * i);
        int smodelCount = U16(p + 0xA0);
        int smodelBase = ArrayAt(p + 0xA4, smodelCount, SModelAabbNode.SerializedSize);
        var smodels = new SModelAabbNode[smodelCount];
        for (int i = 0; i < smodelCount; i++)
        {
            int s = smodelBase + i * SModelAabbNode.SerializedSize;
            smodels[i] = new SModelAabbNode { Bounds = BoundsAt(s), FirstChild = U16(s + 24), ChildCount = U16(s + 26) };
        }
        var mapEnts = MapEnts(p + 0x9C);
        var dynCounts = new ushort[] { U16(p + 0xA8), U16(p + 0xAA) };
        var dynDefs = new IReadOnlyList<DynEntityDef>[2];
        for (int k = 0; k < 2; k++)
        {
            int dbase = ArrayAt(p + 0xAC + 4 * k, dynCounts[k], DynEntityDef.SerializedSize);
            var defs = new DynEntityDef[dynCounts[k]];
            for (int i = 0; i < defs.Length; i++) defs[i] = DynDefAt(dbase + i * DynEntityDef.SerializedSize);
            dynDefs[k] = defs;
        }
        for (int k = 0; k < 2; k++) Runtime(p + 0xB4 + 4 * k, dynCounts[k] * DynEntityPose.SerializedSize);
        for (int k = 0; k < 2; k++) Runtime(p + 0xBC + 4 * k, dynCounts[k] * DynEntityClient.SerializedSize);
        for (int k = 0; k < 2; k++) Runtime(p + 0xC4 + 4 * k, dynCounts[k] * DynEntityColl.SerializedSize);
        return new ClipMapAsset { Name = name, IsInUse = I32(p + 4), PlaneCount = planeCount, Planes = planes,
            NumStaticModels = staticCount, StaticModelList = statics, NumMaterials = materialCount, Materials = materials,
            NumBrushSides = sideCount, BrushSides = sides, NumBrushEdges = edgeCount,
            BrushEdges = edges == 0 ? [] : Bytes(edges, edgeCount).ToArray(), NumNodes = nodeCount, Nodes = nodes,
            NumLeafs = leafCount, Leafs = leafs, LeafBrushNodesCount = leafNodeCount, LeafBrushNodes = leafNodes,
            NumLeafBrushes = leafBrushCount, LeafBrushes = leafBrushes, NumLeafSurfaces = surfaceCount, LeafSurfaces = surfaces,
            VertCount = vertCount, Verts = verts, TriCount = triCount, TriIndices = indices,
            TriEdgeIsWalkable = walk == 0 ? [] : Bytes(walk, walkCount).ToArray(), BorderCount = borderCount, Borders = borders,
            PartitionCount = partitionCount, Partitions = partitions, AabbTreeCount = aabbCount, AabbTrees = aabbs,
            NumSubModels = subCount, CModels = submodels, NumBrushes = (ushort)brushCount, Brushes = brushes,
            BrushBounds = brushBounds, BrushContents = contents, MapEnts = mapEnts, SModelNodeCount = (ushort)smodelCount,
            SModelNodes = smodels, DynEntCount = dynCounts, DynEntDefList = dynDefs,
            DynEntDefListPointers = [default, default], DynEntPoseListPointers = [default, default],
            DynEntClientListPointers = [default, default], DynEntCollListPointers = [default, default],
            DynEntPoseList = [[], []], DynEntClientList = [[], []], DynEntCollList = [[], []], Checksum = U32(p + 0xCC),
            PadD0ToFF = Bytes(p + 0xD0, 0x30).ToArray() };
    }

    private CollisionBorder BorderAt(int p) => new() { DistEq = [F32(p), F32(p + 4), F32(p + 8)],
        ZBase = F32(p + 12), ZSlope = F32(p + 16), Start = F32(p + 20), Length = F32(p + 24) };

    private DynEntityDef DynDefAt(int p)
    {
        var model = Model(p + 0x20);
        var effect = Effect(p + 0x28);
        var preset = PhysPreset(p + 0x2C);
        return new DynEntityDef { Type = (DynEntityType)I32(p), Pose = new GfxPlacement
        {
            Quat = [F32(p + 4), F32(p + 8), F32(p + 12), F32(p + 16)], Origin = Vec(p + 20)
        }, XModel = model, BrushModel = U16(p + 0x24), PhysicsBrushModel = U16(p + 0x26),
            DestroyFx = effect, PhysPreset = preset, Health = I32(p + 0x30), Mass = new PhysMass
            {
                CenterOfMass = Vec(p + 0x34), MomentsOfInertia = Vec(p + 0x40), ProductsOfInertia = Vec(p + 0x4C)
            }, Contents = (CollisionContents)I32(p + 0x58) };
    }
}
