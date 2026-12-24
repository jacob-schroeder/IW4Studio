using System.Numerics;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxSceneLight(Vector3 Position, Vector3 Color, float Radius, Vector3 Direction)
{
    // default_mp.elf 0x372308 and 0x3730E0 share one array of dynamic lights.
    internal const int Capacity = 32;
}
