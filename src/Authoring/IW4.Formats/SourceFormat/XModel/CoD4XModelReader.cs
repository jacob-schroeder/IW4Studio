using System.Numerics;
using System.Text;
using IW4.Formats.XModel;

namespace IW4.Formats.SourceFormat.XModel;

/// <summary>Reads the extensionless version-25 CoD4 raw model, parts, and surface files for preview.</summary>
internal static class CoD4XModelReader
{
    private const ushort Version = 25;
    private const int MaximumStringLength = 1024;

    internal static XModelExportDocument Read(string root, string name)
    {
        string modelPath = AssetPath(root, "xmodel", name);
        using var model = Open(modelPath);
        RequireVersion(model, modelPath);
        model.ReadByte(); // flags
        Skip(model, 6 * sizeof(float)); // stored bounds
        ReadString(model); // physics preset
        string lodName = "";
        for (int lod = 0; lod < 4; lod++)
        {
            model.ReadSingle(); // distance
            string filename = ReadString(model);
            if (lod == 0) lodName = filename;
        }
        if (lodName.Length == 0)
            throw new InvalidDataException($"CoD4 XModel '{name}' has no first render LOD.");
        model.ReadInt32(); // collision LOD
        int collisionSurfaces = Count(model.ReadInt32(), "collision surfaces", 4096);
        for (int index = 0; index < collisionSurfaces; index++)
        {
            int triangles = Count(model.ReadInt32(), "collision triangles", 1_000_000);
            Skip(model, checked(triangles * 48L + 36)); // planes, bounds, bone, contents, flags
        }
        int surfaceCount = Count(model.ReadUInt16(), "LOD surfaces", 4096);
        if (surfaceCount == 0) throw new InvalidDataException($"CoD4 XModel '{name}' has no render surfaces.");
        var materialNames = new string[surfaceCount];
        for (int surface = 0; surface < surfaceCount; surface++)
        {
            string material = ReadString(model).Replace('\\', '/');
            materialNames[surface] = material == "$default" ? "$default3d" : material;
        }

        string partsPath = AssetPath(root, "xmodelparts", lodName);
        using var parts = Open(partsPath);
        RequireVersion(parts, partsPath);
        int childBones = parts.ReadUInt16(), rootBones = parts.ReadUInt16();
        int boneCount = checked(childBones + rootBones);
        if (boneCount is < 1 or > 127 || rootBones < 1)
            throw new InvalidDataException($"CoD4 XModel '{name}' has an invalid bone count.");
        var parentIndices = new int[boneCount];
        var localOffsets = new Vector3[boneCount];
        var localRotations = new Quaternion[boneCount];
        for (int index = 0; index < rootBones; index++)
        {
            parentIndices[index] = -1;
            localRotations[index] = Quaternion.Identity;
        }
        for (int index = rootBones; index < boneCount; index++)
        {
            int parent = parts.ReadByte();
            if (parent >= index)
                throw new InvalidDataException($"CoD4 XModel '{name}' has an invalid bone parent.");
            parentIndices[index] = parent;
            localOffsets[index] = ReadVector3(parts);
            float x = parts.ReadInt16(), y = parts.ReadInt16(), z = parts.ReadInt16();
            float w = MathF.Floor(MathF.Sqrt(MathF.Max(0, 1_073_676_289 - (x * x + y * y + z * z))) + 0.5f);
            localRotations[index] = Quaternion.Normalize(new Quaternion(x, y, z, w));
        }
        var bones = new XModelExportBone[boneCount];
        for (int index = 0; index < boneCount; index++)
        {
            string boneName = ReadString(parts);
            int parent = parentIndices[index];
            Quaternion rotation = parent < 0 ? Quaternion.Identity :
                Quaternion.Normalize(Quaternion.Multiply(bones[parent].GlobalRotation, localRotations[index]));
            Vector3 offset = parent < 0 ? Vector3.Zero :
                Vector3.Transform(localOffsets[index], bones[parent].GlobalRotation) + bones[parent].GlobalOffset;
            bones[index] = new XModelExportBone(boneName, parent, offset, rotation);
        }

        string surfsPath = AssetPath(root, "xmodelsurfs", lodName);
        using var surfs = Open(surfsPath);
        RequireVersion(surfs, surfsPath);
        if (surfs.ReadUInt16() != surfaceCount)
            throw new InvalidDataException($"CoD4 XModel '{name}' and '{lodName}' disagree on the surface count.");

        var vertices = new List<XModelExportVertex>();
        var trianglesOut = new List<XModelExportTriangle>();
        var objects = new List<XModelExportObject>();
        var materialsOut = new List<XModelExportMaterial>();
        var materialIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int surface = 0; surface < surfaceCount; surface++)
        {
            surfs.ReadByte(); // tile mode
            surfs.ReadUInt16(); // reserved surface field
            int vertexCount = surfs.ReadUInt16();
            int triangleCount = surfs.ReadUInt16();
            if (vertexCount == 0 || triangleCount == 0)
                throw new InvalidDataException($"CoD4 XModel '{name}' has an empty surface.");
            int groupCount = 0, groupBone = 0;
            int rigidVertices = 0;
            while (true)
            {
                int count = surfs.ReadUInt16();
                if (count == 0) break;
                int bone = surfs.ReadUInt16();
                if (bone >= boneCount || rigidVertices + count > vertexCount)
                    throw new InvalidDataException($"CoD4 XModel '{name}' has an invalid rigid vertex group.");
                groupCount++;
                groupBone = bone;
                rigidVertices += count;
            }
            bool singleRigidGroup = groupCount == 1 && rigidVertices == vertexCount;
            if (!singleRigidGroup) surfs.ReadUInt16(); // blend count

            int vertexBase = vertices.Count;
            var corners = new (Vector3 Normal, Vector4 Color, Vector2 Uv)[vertexCount];
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                Vector3 normal = ReadVector3(surfs);
                byte blue = surfs.ReadByte(), green = surfs.ReadByte(), red = surfs.ReadByte(), alpha = surfs.ReadByte();
                Vector2 uv = new(ReadFinite(surfs), ReadFinite(surfs));
                Skip(surfs, 6 * sizeof(float)); // binormal and tangent
                int bone, extraWeights = 0;
                if (singleRigidGroup) bone = groupBone;
                else
                {
                    extraWeights = surfs.ReadByte();
                    bone = surfs.ReadUInt16();
                    if (extraWeights > 3 || bone >= boneCount)
                        throw new InvalidDataException($"CoD4 XModel '{name}' has invalid vertex bone weights.");
                }
                Vector3 position = ReadVector3(surfs);
                var weights = new XModelExportBoneWeight[extraWeights + 1];
                float firstWeight = 1;
                for (int weight = 1; weight < weights.Length; weight++)
                {
                    int blendBone = surfs.ReadUInt16();
                    float blendWeight = surfs.ReadUInt16() / 65535f;
                    if (blendBone >= boneCount)
                        throw new InvalidDataException($"CoD4 XModel '{name}' has an invalid blend bone.");
                    weights[weight] = new XModelExportBoneWeight(blendBone, blendWeight);
                    firstWeight -= blendWeight;
                }
                if (firstWeight < -0.001f)
                    throw new InvalidDataException($"CoD4 XModel '{name}' has invalid vertex bone weights.");
                weights[0] = new XModelExportBoneWeight(bone, MathF.Max(0, firstWeight));
                // The engine skins from the authored base pose with currentPose * inverseBasePose.
                // In that pose the stored position and normal are already in model coordinates.
                vertices.Add(new XModelExportVertex(position, weights));
                corners[vertex] = (normal, new Vector4(red / 255f, green / 255f, blue / 255f, alpha / 255f), uv);
            }
            string materialName = materialNames[surface];
            if (!materialIndices.TryGetValue(materialName, out int materialIndex))
            {
                materialIndex = materialsOut.Count;
                materialIndices.Add(materialName, materialIndex);
                materialsOut.Add(new XModelExportMaterial(materialName, ""));
            }
            int objectIndex = objects.Count;
            objects.Add(new XModelExportObject($"surf{surface}"));
            for (int triangle = 0; triangle < triangleCount; triangle++)
            {
                int first = surfs.ReadUInt16(), second = surfs.ReadUInt16(), third = surfs.ReadUInt16();
                if (first >= vertexCount || second >= vertexCount || third >= vertexCount)
                    throw new InvalidDataException($"CoD4 XModel '{name}' has a triangle outside its vertex range.");
                trianglesOut.Add(new XModelExportTriangle(objectIndex, materialIndex,
                    Corner(first), Corner(second), Corner(third)));
            }
            XModelExportCorner Corner(int index) => new(vertexBase + index,
                corners[index].Normal, corners[index].Color, corners[index].Uv);
        }
        return new XModelExportDocument(bones, vertices, trianglesOut, objects, materialsOut);
    }

    private static BinaryReader Open(string path) => new(File.OpenRead(path), Encoding.Latin1);

    private static string AssetPath(string root, string kind, string name)
    {
        string directory = Path.GetFullPath(Path.Combine(root, kind));
        string path = Path.GetFullPath(Path.Combine(directory, name.Replace('\\', '/')));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Path.IsPathRooted(name) || !path.StartsWith(directory + Path.DirectorySeparatorChar, comparison))
            throw new InvalidDataException($"CoD4 {kind} reference '{name}' must stay inside the raw asset folder.");
        return path;
    }

    private static void RequireVersion(BinaryReader reader, string path)
    {
        ushort version = reader.ReadUInt16();
        if (version != Version)
            throw new NotSupportedException($"CoD4 asset '{path}' uses version {version}; expected {Version}.");
    }

    private static string ReadString(BinaryReader reader)
    {
        var bytes = new List<byte>();
        for (int index = 0; index < MaximumStringLength; index++)
        {
            byte value = reader.ReadByte();
            if (value == 0) return Encoding.Latin1.GetString(bytes.ToArray());
            bytes.Add(value);
        }
        throw new InvalidDataException("CoD4 XModel contains an unterminated asset name.");
    }

    private static Vector3 ReadVector3(BinaryReader reader) =>
        new(ReadFinite(reader), ReadFinite(reader), ReadFinite(reader));

    private static float ReadFinite(BinaryReader reader)
    {
        float value = reader.ReadSingle();
        return float.IsFinite(value) ? value : throw new InvalidDataException("CoD4 XModel contains a nonfinite coordinate.");
    }

    private static int Count(int value, string label, int maximum) => value >= 0 && value <= maximum
        ? value : throw new InvalidDataException($"CoD4 XModel has an invalid {label} count ({value}).");

    private static void Skip(BinaryReader reader, long bytes)
    {
        if (bytes < 0 || reader.BaseStream.Position > reader.BaseStream.Length - bytes)
            throw new EndOfStreamException("CoD4 XModel ended before its declared data.");
        reader.BaseStream.Seek(bytes, SeekOrigin.Current);
    }
}
