using System.Numerics;
using IW4.Formats.XModel;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.XModel;
using IW4.Game.Codecs.XModel;
using MapConverter.Game.IW4.PC.Rules;
using MapConverter.Game.IW4.PS3.Conversion;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private XModelAsset ReadModel(int p)
    {
        string? name = String(p);
        byte bones = B(p + 4), roots = B(p + 5), surfaces = B(p + 6);
        if (roots > bones) throw new InvalidDataException($"Invalid root bone count in '{name}'.");
        int children = bones - roots;
        int names = ArrayAt(p + 36, bones, 2, 2);
        int parents = ArrayAt(p + 40, children, 1, 1);
        int quats = ArrayAt(p + 44, children, 8, 2);
        int trans = ArrayAt(p + 48, children, 12);
        int classes = ArrayAt(p + 52, bones, 1, 1);
        int matrices = ArrayAt(p + 56, bones, 32);
        var materials = Rows(ArrayAt(p + 60, surfaces, 4), surfaces, 4, Material);
        Iw4PcMaterialRules.ApplyModelOverride(zoneName, name, materials, definitions);
        var lods = Rows(p + 64, 4, 44, l => new XModelLodInfo
        {
            Dist = F32(l), NumSurfs = U16(l + 4), SurfIndex = U16(l + 6),
            ModelSurfs = (XModelSurfsAsset?)Asset(l + 8, PcAssetType.XModelSurfs),
            PartBits = Rows(l + 12, 6, 4, U32)
        });
        byte collLod = B(p + 242);
        foreach (int lod in Iw4PcModelRules.CpuLods(name, B(p + 241), collLod))
        {
            var mesh = lods[lod].ModelSurfs;
            if (mesh is not null && Ps3MapPackage.IsExternal(mesh)) continue;
            // ReadSurfs owns these rows. Update the shared mesh so aliased
            // references and the linker's provider see the same stream flags.
            if (mesh?.Surfaces is not XSurface[] rows || rows.Length != lods[lod].NumSurfs)
                throw new InvalidDataException($"Missing CPU geometry for '{name}' LOD {lod}.");
            for (int i = 0; i < rows.Length; i++)
            {
                XSurface surface = rows[i];
                rows[i] = Iw4PcModelRules.CpuSurface(lod, surface, rigid =>
                {
                    string path = $"'{name}' LOD {lod} surface {i} at triangle {rigid.TriOffset}";
                    if (!XModelCollisionTreeCompiler.TryBuildRigidTree(surface, rigid, path, out var tree, out var error)
                        || tree is null)
                        throw new InvalidDataException(error);
                    return tree;
                });
            }
        }
        var (lodCount, lodMaterials) = Iw4PcModelRules.AddPineLod(zoneName, name, B(p + 241), materials, lods, definitions);
        surfaces = checked((byte)lodMaterials.Length);
        int collCount = I32(p + 248);
        var collision = Rows(ArrayAt(p + 244, collCount, 44), collCount, 44, c =>
        {
            // The PS3 collision row retains the bounds and flags without the PC triangle cache.
            ArrayAt(c, I32(c + 4), 48);
            return new XModelCollSurf(BoundsAt(c + 8), I32(c + 32),
                (CollisionContents)I32(c + 36), (CollisionSurfaceFlags)I32(c + 40));
        });
        int info = ArrayAt(p + 256, bones, 28);
        return new XModelAsset
        {
            Name = name, NumBones = bones, NumRootBones = roots, NumSurfs = surfaces,
            LodRampType = (XModelLodRampType)B(p + 7), Scale = F32(p + 8), NoScalePartBits = Rows(p + 12, 6, 4, U32),
            BoneNames = Rows(names, bones, 2, ScriptName), ParentList = Rows(parents, children, 1, B),
            Quats = Rows(quats, children * 4, 2, I16), Trans = Rows(trans, children * 3, 4, F32),
            PartClassification = Rows(classes, bones, 1, B),
            BaseMat = Rows(matrices, bones, 32, m => new DObjAnimMat(
                new DObjQuat(F32(m), F32(m + 4), F32(m + 8), F32(m + 12)), Vec(m + 16), F32(m + 28))),
            Materials = lodMaterials, Lods = lods, MaxLoadedLod = B(p + 240), NumLods = lodCount,
            CollLod = collLod, Flags = (XModelFlags)B(p + 243), NumCollSurfs = collCount,
            CollSurfs = collision, Contents = I32(p + 252),
            BoneInfo = Rows(info, bones, 28, b => new XBoneInfo(BoundsAt(b), F32(b + 24))),
            Radius = F32(p + 260), Bounds = BoundsAt(p + 264), InvHighMipRadius = new ushort[surfaces],
            MemUsage = I32(p + 288), PhysPreset = PhysPreset(p + 296),
            PhysCollmap = (PhysCollmapAsset?)Asset(p + 300, PcAssetType.PhysCollmap)
        };
    }

    private XModelSurfsAsset ReadSurfs(int p)
    {
        string? name = String(p);
        ushort count = U16(p + 8);
        return new XModelSurfsAsset
        {
            Name = name, NumSurfs = count, PartBits = Rows(p + 12, 6, 4, U32),
            Surfaces = Rows(ArrayAt(p + 4, count, 64), count, 64, ReadSurface)
        };
    }

    private XSurface ReadSurface(int p)
    {
        ushort verts = U16(p + 2), tris = U16(p + 4);
        ushort b0 = U16(p + 16), b1 = U16(p + 18), b2 = U16(p + 20), b3 = U16(p + 22);
        int weights = b0 + 3 * b1 + 5 * b2 + 7 * b3;
        int blend = ArrayAt(p + 24, weights, 2, 2);
        int packed = ArrayAt(p + 28, verts, 32, 16, 6);
        var positions = new byte[verts * XSurfaceVertexCodec.StreamStride];
        var attributes = new byte[positions.Length];
        for (int i = 0; i < verts; i++)
        {
            int v = packed + i * 32;
            var uv = new Vector2((float)BitConverter.UInt16BitsToHalf(U16(v + 22)),
                (float)BitConverter.UInt16BitsToHalf(U16(v + 20)));
            var color = new Vector4(B(v + 16), B(v + 17), B(v + 18), B(v + 19)) / 255f;
            XSurfaceVertexCodec.WriteVertex(positions, attributes, i,
                new Vector3(F32(v), F32(v + 4), F32(v + 8)), uv, color,
                PackedDirection(v + 24), PackedDirection(v + 28), F32(v + 12));
        }
        int rigidCount = I32(p + 32);
        var rigid = Rows(ArrayAt(p + 36, rigidCount, 12), rigidCount, 12, r => new XRigidVertList
        {
            BoneOffset = U16(r), VertCount = U16(r + 2), TriOffset = U16(r + 4), TriCount = U16(r + 6),
            CollisionTree = ReadTree(r + 8)
        });
        int indices = ArrayAt(p + 12, tris, 6, 16, 7);
        return new XSurface
        {
            TileMode = (XSurfaceTileMode)B(p), DeformedRaw = B(p + 1), VertCount = verts, TriCount = tris,
            VertexInfo = new XSurfaceVertexInfo { Blend0 = b0, Blend1 = b1, Blend2 = b2, Blend3 = b3,
                VertsBlend = Rows(blend, weights, 2, U16) },
            Verts0 = positions, Verts1 = attributes, VertListCount = rigidCount, VertList = rigid,
            TriIndices = Rows(indices, tris * 3, 2, U16), PartBits = Rows(p + 40, 6, 4, U32)
        };
    }

    // The common scale in the fourth byte cancels when the PS3 codec normalizes the vector.
    private Vector3 PackedDirection(int p) => new(B(p) - 127, B(p + 1) - 127, B(p + 2) - 127);

    private readonly Dictionary<int, XSurfaceCollisionTree> trees = [];

    private XSurfaceCollisionTree? ReadTree(int field)
    {
        int p = ArrayAt(field, 1, 40);
        if (p == 0) return null;
        if (trees.TryGetValue(p, out var existing)) return existing;
        int count = I32(p + 24), leaves = I32(p + 32);
        return trees[p] = new XSurfaceCollisionTree
        {
            Trans = Vec(p), Scale = Vec(p + 12), NodeCount = count,
            Nodes = Rows(ArrayAt(p + 28, count, 16, 16), count, 16, n => new XSurfaceCollisionNode(
                new XSurfaceCollisionAabb(U16(n), U16(n + 2), U16(n + 4), U16(n + 6), U16(n + 8), U16(n + 10)),
                U16(n + 12), U16(n + 14))),
            LeafCount = leaves, Leafs = Rows(ArrayAt(p + 36, leaves, 2, 2), leaves, 2,
                l => new XSurfaceCollisionLeaf(U16(l)))
        };
    }

    private PhysPresetAsset ReadPreset(int p) => new()
    {
        Name = String(p), SoundClassIndex = I32(p + 4), Mass = F32(p + 8), Bounce = F32(p + 12),
        Friction = F32(p + 16), BulletForceScale = F32(p + 20), ExplosiveForceScale = F32(p + 24),
        SndAliasPrefix = String(p + 28), PiecesSpreadFraction = F32(p + 32), PiecesUpwardVelocity = F32(p + 36),
        TempDefaultToCylinder = B(p + 40), PerSurfaceSndAlias = B(p + 41)
    };

    private PhysCollmapAsset ReadPhysCollmap(int p)
    {
        string? name = String(p);
        int count = I32(p + 4);
        return new PhysCollmapAsset
        {
            Name = name, Count = count, Mass = new PhysMass { CenterOfMass = Vec(p + 12),
                MomentsOfInertia = Vec(p + 24), ProductsOfInertia = Vec(p + 36) }, Bounds = BoundsAt(p + 48),
            Geoms = Rows(ArrayAt(p + 8, count, 68), count, 68, g => new PhysGeomInfo
            {
                BrushWrapper = ReadWrapper(g), Type = (PhysGeomPrimitive)I32(g + 4),
                Orientation = Rows(g + 8, 3, 12, Vec), Bounds = BoundsAt(g + 44)
            })
        };
    }

    private BrushWrapper? ReadWrapper(int field)
    {
        int p = ArrayAt(field, 1, 68);
        if (p == 0) return null;
        ushort sides = U16(p + 24);
        int edges = I32(p + 60);
        return new BrushWrapper
        {
            Bounds = BoundsAt(p), TotalEdgeCount = edges,
            Brush = new CBrush
            {
                NumSides = sides, GlassPieceIndex = U16(p + 26),
                Sides = Rows(ArrayAt(p + 28, sides, 8), sides, 8, SideAt),
                BaseAdjacentSide = Rows(ArrayAt(p + 32, edges, 1, 1), edges, 1, B),
                AxialMaterialNum = Rows(p + 36, 6, 2, I16),
                FirstAdjacentSideOffsets = Bytes(p + 48, 6).ToArray(), EdgeCount = Bytes(p + 54, 6).ToArray()
            },
            Planes = Rows(ArrayAt(p + 64, sides, 20), sides, 20, PlaneAt)
        };
    }
}
