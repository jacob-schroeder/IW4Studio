using System.Numerics;

namespace IW4.Formats.XModel;

/// <summary>
/// The complete, lossless XMODEL_EXPORT version-6 handoff for one loaded IW4
/// XModel LOD. Object names are deterministic surface identities (surf0,
/// surf1, ...); IW4 runtime assets do not retain Maya object names.
/// </summary>
public sealed record XModelExportDocument(
    IReadOnlyList<XModelExportBone> Bones,
    IReadOnlyList<XModelExportVertex> Vertices,
    IReadOnlyList<XModelExportTriangle> Triangles,
    IReadOnlyList<XModelExportObject> Objects,
    IReadOnlyList<XModelExportMaterial> Materials)
{
    /// <summary>Studio GLBs retain native triangle winding in their index streams.</summary>
    public bool HasNativeGlbWinding { get; init; }

    /// <summary>Apply the new-model GLB geometry conversion at native LOD compilation.</summary>
    public bool IsNewModelGlbImport { get; init; }
    public int SourceAnimationCount { get; init; }
}

public sealed record XModelExportBone(
    string Name,
    int ParentIndex,
    Vector3 GlobalOffset,
    Quaternion GlobalRotation);

public sealed record XModelExportVertex(
    Vector3 Position,
    IReadOnlyList<XModelExportBoneWeight> Weights);

public sealed record XModelExportBoneWeight(int BoneIndex, float Weight);

public sealed record XModelExportTriangle(
    int ObjectIndex,
    int MaterialIndex,
    XModelExportCorner First,
    XModelExportCorner Second,
    XModelExportCorner Third);

public sealed record XModelExportCorner(
    int VertexIndex,
    Vector3 Normal,
    Vector4 Color,
    Vector2 Uv0);

public sealed record XModelExportObject(string SurfaceIdentity);

/// <summary>
/// IW4 retains material identity, but not source shader properties. The Phong
/// fields written for this row are the OpenAssetTools XModelCommon v6 handoff
/// defaults, not recovered IW4 material properties. ColorMapPath is populated
/// only from one unambiguous semantic-2 color image; otherwise it is empty.
/// </summary>
public sealed record XModelExportMaterial(
    string Name,
    string ColorMapPath)
{
    /// <summary>
    /// Optional glTF material facts retained for Studio import. XMODEL_EXPORT
    /// rows leave this null because that format does not carry shader facts.
    /// </summary>
    public XModelImportMaterial? ImportMaterial { get; init; }
}

/// <summary>
/// Material inputs retained for IW4 authoring, with any unsupported source properties.
/// </summary>
public sealed record XModelImportMaterial(
    Vector4 BaseColorFactor,
    XModelImportImage? BaseColorImage,
    XModelImportImage? NormalImage,
    float NormalScale,
    bool DoubleSided,
    XModelImportAlphaMode AlphaMode,
    float AlphaCutoff,
    IReadOnlyList<string> Warnings)
{
    public float? MetallicFactor { get; init; }
    public float? RoughnessFactor { get; init; }
    public XModelImportImage? MetallicRoughnessImage { get; init; }
    public bool HasMetallicRoughness => MetallicFactor.HasValue || RoughnessFactor.HasValue || MetallicRoughnessImage is not null;
}

/// <summary>Decoded, straight-alpha RGBA8 pixels from an embedded GLB image.</summary>
public sealed record XModelImportImage(
    int Width,
    int Height,
    IReadOnlyList<byte> RgbaBytes);

public enum XModelImportAlphaMode
{
    Opaque,
    Mask,
    Blend
}
