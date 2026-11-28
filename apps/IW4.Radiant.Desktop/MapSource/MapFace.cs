using System.Numerics;

namespace IW4.Radiant.Desktop.MapSource;

internal sealed class MapFace
{
    public Vector3 A { get; set; }
    public Vector3 B { get; set; }
    public Vector3 C { get; set; }
    public string Material { get; set; } = "";
    public string Projection { get; set; } = "64 64 0 0 0 0 lightmap_gray 16384 16384 0 0 0 0";
    // A placed prefab can carry its UV axes directly. The six projection numbers
    // in its source file still describe the face in prefab-local coordinates.
    internal sealed record TextureMapping(Vector3 U, Vector3 V, Vector2 Offset);
    internal TextureMapping? PreviewMapping { get; set; }
    internal (Vector3 U, Vector3 V, Vector2 Offset) GetMapping(Vector3 normal) =>
        PreviewMapping is { } mapping ? (mapping.U, mapping.V, mapping.Offset) :
            SurfaceProjection.Parse(Projection).GetMapping(normal);
    public Vector3 Normal => BrushGeometry.FaceNormal(A, B, C);
    public MapFace Clone() => (MapFace)MemberwiseClone();
}
