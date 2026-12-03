using System.Numerics;
using IW4.Formats.XModel;
using IW4.Game.Assets.XModel;
using IW4.Game.Math;
using IW4.Game.ScriptStrings;

namespace IW4.Studio.Documents;

public sealed partial class XModelDraft
{
    /// <summary>Starts a native XModel definition from one GLB LOD and its own bind skeleton.</summary>
    public static XModelDraft FromGlb(
        string modelName,
        XModelExportDocument document,
        string source,
        string bootstrapDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(bootstrapDirectory);
        if (document.Bones.Count is < 1 or > 192 || document.Vertices.Count == 0 ||
            document.Triangles.Count == 0 || document.Objects.Count == 0)
            throw new InvalidDataException("A new XModel requires one to 192 bones and nonempty GLB geometry.");

        // IW4 stores every root first, followed by children whose parent is earlier.
        int[] order = OrderBones(document.Bones);
        int[] originalToNative = new int[order.Length];
        for (int index = 0; index < order.Length; index++) originalToNative[order[index]] = index;
        XModelExportBone[] bones = order.Select(index => document.Bones[index]).ToArray();
        bones = bones.Select(bone => bone with
        {
            ParentIndex = bone.ParentIndex < 0 ? -1 : originalToNative[bone.ParentIndex]
        }).ToArray();
        int rootCount = bones.Count(bone => bone.ParentIndex < 0);
        byte[] parentList = new byte[bones.Length - rootCount];
        short[] quats = new short[parentList.Length * 4];
        float[] trans = new float[parentList.Length * 3];
        DObjAnimMat[] baseMat = new DObjAnimMat[bones.Length];
        for (int index = 0; index < bones.Length; index++)
        {
            XModelExportBone bone = bones[index];
            if (string.IsNullOrWhiteSpace(bone.Name) || bone.Name.Any(char.IsControl) ||
                !Finite(bone.GlobalOffset) || !Finite(bone.GlobalRotation) ||
                MathF.Abs(bone.GlobalRotation.LengthSquared() - 1f) > 0.002f)
                throw new InvalidDataException($"GLB bone {index} has an invalid name or bind transform.");
            Quaternion globalRotation = Quaternion.Normalize(bone.GlobalRotation);
            baseMat[index] = new DObjAnimMat(
                new DObjQuat(globalRotation.X, globalRotation.Y, globalRotation.Z, globalRotation.W),
                ToGame(bone.GlobalOffset), 2f / globalRotation.LengthSquared());
            if (index < rootCount) continue;
            int parent = bone.ParentIndex;
            if (parent < 0 || parent >= index)
                throw new InvalidDataException($"GLB bone {index} has an invalid native parent.");
            int local = index - rootCount;
            parentList[local] = checked((byte)(index - parent));
            Quaternion parentRotation = Quaternion.Normalize(bones[parent].GlobalRotation);
            Quaternion inverseParent = Quaternion.Inverse(parentRotation);
            Quaternion localRotation = Quaternion.Normalize(inverseParent * globalRotation);
            Vector3 localOffset = Vector3.Transform(
                bone.GlobalOffset - bones[parent].GlobalOffset, inverseParent);
            quats[local * 4] = QuantizeQuat(localRotation.X);
            quats[local * 4 + 1] = QuantizeQuat(localRotation.Y);
            quats[local * 4 + 2] = QuantizeQuat(localRotation.Z);
            quats[local * 4 + 3] = QuantizeQuat(localRotation.W);
            trans[local * 3] = localOffset.X;
            trans[local * 3 + 1] = localOffset.Y;
            trans[local * 3 + 2] = localOffset.Z;
        }

        XModelExportVertex[] vertices = document.Vertices.Select(vertex => new XModelExportVertex(
            vertex.Position,
            vertex.Weights.Select(weight => new XModelExportBoneWeight(
                (uint)weight.BoneIndex < (uint)originalToNative.Length
                    ? originalToNative[weight.BoneIndex]
                    : throw new InvalidDataException("A GLB vertex references an invalid bone."),
                weight.Weight)).ToArray())).ToArray();
        XModelExportTriangle[] triangles = document.Triangles.Select(triangle =>
            document.HasNativeGlbWinding ? triangle : triangle with
            {
                Second = triangle.Third,
                Third = triangle.Second
            }).ToArray();
        XModelExportDocument native = new(
            bones, vertices, triangles, document.Objects, document.Materials)
        {
            HasNativeGlbWinding = true,
            IsNewModelGlbImport = true
        };

        Vector3 minimum = vertices[0].Position;
        Vector3 maximum = minimum;
        float radiusSquared = 0f;
        foreach (XModelExportVertex vertex in vertices)
        {
            if (!Finite(vertex.Position))
                throw new InvalidDataException("GLB geometry contains a non-finite position.");
            minimum = Vector3.Min(minimum, vertex.Position);
            maximum = Vector3.Max(maximum, vertex.Position);
            radiusSquared = MathF.Max(radiusSquared, vertex.Position.LengthSquared());
        }
        Vector3 midpoint = (minimum + maximum) * 0.5f;
        Vector3 halfSize = (maximum - minimum) * 0.5f;
        var model = new XModelAsset
        {
            Name = modelName,
            NumBones = checked((byte)bones.Length),
            NumRootBones = checked((byte)rootCount),
            Scale = 1f,
            NoScalePartBits = new uint[6],
            BoneNames = bones.Select(bone => new ScriptStringReference(
                0, bone.Name, ScriptStringHandle.Null, default)).ToArray(),
            ParentList = parentList,
            Quats = quats,
            Trans = trans,
            PartClassification = new byte[bones.Length],
            BaseMat = baseMat,
            BoneInfo = bones.Select(_ => new XBoneInfo(new Bounds(), 0f)).ToArray(),
            Bounds = new Bounds { MidPoint = ToGame(midpoint), HalfSize = ToGame(halfSize) },
            Radius = MathF.Sqrt(radiusSquared),
            Lods = Enumerable.Range(0, 4).Select(_ => new XModelLodInfo { PartBits = new uint[6] }).ToArray(),
            MaxLoadedLod = byte.MaxValue,
            CollLod = byte.MaxValue
        };
        var draft = new XModelDraft(model);
        draft.AppendImportedLod(native, source);
        draft.RebuildCharacterVisualBounds();
        draft.GlbRenderProviders = XModelStandaloneMaterialStager.Stage(draft, bootstrapDirectory);
        return draft;
    }

    private static int[] OrderBones(IReadOnlyList<XModelExportBone> bones)
    {
        int[] roots = Enumerable.Range(0, bones.Count)
            .Where(index => bones[index].ParentIndex == -1).ToArray();
        if (roots.Length == 0)
            throw new InvalidDataException("A GLB skeleton requires a root bone.");
        var order = new List<int>(roots);
        var placed = new HashSet<int>(roots);
        while (order.Count < bones.Count)
        {
            int before = order.Count;
            for (int index = 0; index < bones.Count; index++)
            {
                int parent = bones[index].ParentIndex;
                if (!placed.Contains(index) && parent >= 0 && parent < bones.Count && placed.Contains(parent))
                {
                    order.Add(index);
                    placed.Add(index);
                }
            }
            if (before == order.Count)
                throw new InvalidDataException("A GLB skeleton contains an invalid parent or cycle.");
        }
        return order.ToArray();
    }

    private static short QuantizeQuat(float value) => checked((short)Math.Clamp(
        (int)MathF.Round(value * short.MaxValue, MidpointRounding.AwayFromZero),
        short.MinValue, short.MaxValue));
    private static Vec3 ToGame(Vector3 value) => new(value.X, value.Y, value.Z);
    private static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool Finite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);
}
