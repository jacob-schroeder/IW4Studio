using System.Numerics;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;
using IW4.Game.Codecs.XModel;

namespace MapConverter.Game.IW4.PC.Conversion;

internal static class Iw4PcSnowballModel
{
    // The original hand animation moves tag_clip independently of the pull
    // ring. Keep the complete skeleton, but bind only the body to the mesh.
    internal static XModelAsset Create(string name, XModelAsset source, string bodyTag,
        MaterialAsset snow, float radius, float centerZ, Action<XModelSurfsAsset> register)
    {
        if (source.NumLods is < 1 or > 3 || source.CollLod != byte.MaxValue ||
            source.Lods[0].ModelSurfs?.Surfaces.FirstOrDefault() is not { VertList.Count: 1 } body)
            throw new InvalidDataException($"Unexpected grenade mesh for '{source.Name}'.");
        ushort offset = body.VertList[0].BoneOffset;
        if (source.BoneNames.ElementAtOrDefault(offset / 64)?.Text != bodyTag)
            throw new InvalidDataException($"Grenade '{source.Name}' does not use '{bodyTag}' for its body.");

        var lods = new XModelLodInfo[4];
        for (int i = 0; i < lods.Length; i++)
        {
            if (i >= source.NumLods)
            {
                lods[i] = new XModelLodInfo { SurfIndex = source.NumLods, PartBits = new uint[6] };
                continue;
            }
            var surface = BuildSurface(i, radius, centerZ, offset, body.PartBits);
            var mesh = new XModelSurfsAsset
            {
                Name = $"{name}_lod{i}", NumSurfs = 1, PartBits = surface.PartBits, Surfaces = [surface]
            };
            register(mesh);
            lods[i] = new XModelLodInfo
            {
                Dist = source.Lods[i].Dist, NumSurfs = 1, SurfIndex = (ushort)i,
                ModelSurfs = mesh, PartBits = mesh.PartBits
            };
        }
        return new XModelAsset
        {
            Name = name, NumBones = source.NumBones, NumRootBones = source.NumRootBones,
            BoneNames = source.BoneNames, ParentList = source.ParentList, Quats = source.Quats,
            Trans = source.Trans, PartClassification = source.PartClassification, BaseMat = source.BaseMat,
            BoneInfo = source.BoneInfo, NoScalePartBits = source.NoScalePartBits, Scale = source.Scale,
            Bounds = source.Bounds, Radius = source.Radius, Flags = source.Flags,
            LodRampType = source.LodRampType, Lods = lods, NumLods = source.NumLods, CollLod = source.CollLod,
            NumSurfs = source.NumLods, Materials = Enumerable.Repeat(snow, source.NumLods).ToArray(),
            InvHighMipRadius = new ushort[source.NumLods]
        };
    }

    private static XSurface BuildSurface(int lod, float radius, float centerZ, ushort boneOffset,
        IReadOnlyList<uint> partBits)
    {
        int slices = lod switch { 0 => 16, 1 => 10, _ => 6 };
        int rings = slices / 2;
        ushort vertices = (ushort)((rings + 1) * (slices + 1));
        var positions = new byte[vertices * XSurfaceVertexCodec.StreamStride];
        var attributes = new byte[positions.Length];
        var indices = new List<ushort>();
        for (int row = 0; row <= rings; row++)
        {
            float v = (float)row / rings;
            var (radial, z) = MathF.SinCos(MathF.PI * v);
            if (row == rings) radial = 0;
            for (int col = 0; col <= slices; col++)
            {
                float u = (float)col / slices;
                var (sin, cos) = MathF.SinCos(col == slices ? 0 : MathF.Tau * u);
                var normal = new Vector3(radial * cos, radial * sin, z);
                // Small, continuous dents give the snow a packed surface.
                float dent = MathF.Sin(5 * normal.X + 2 * z) * MathF.Cos(4 * normal.Y - 3 * z);
                var point = normal * (radius * (0.98f + 0.02f * dent)) + Vector3.UnitZ * centerZ;
                int a = row * (slices + 1) + col;
                XSurfaceVertexCodec.WriteVertex(positions, attributes, a, point, new Vector2(u, v * 0.5f),
                    Vector4.One, normal, new Vector3(-sin, cos, 0), -1f);
                if (row == rings || col == slices) continue;
                // Native clockwise winding, with a single triangle at each pole.
                int b = a + slices + 1;
                if (row != 0) indices.AddRange([(ushort)a, (ushort)(a + 1), (ushort)b]);
                if (row != rings - 1) indices.AddRange([(ushort)(a + 1), (ushort)(b + 1), (ushort)b]);
            }
        }
        ushort triangles = (ushort)(indices.Count / 3);
        return new XSurface
        {
            VertCount = vertices, TriCount = triangles, TriIndices = indices.ToArray(), PartBits = partBits,
            Verts0 = positions, Verts1 = attributes, VertListCount = 1,
            VertList = [new XRigidVertList { BoneOffset = boneOffset, VertCount = vertices, TriCount = triangles }]
        };
    }
}
