using System.Numerics;
using IW4.Render.Materials;

namespace IW4.Render.SceneBuilding;

internal sealed record MapFxLighting(
    Vector4 Coordinates,
    Vector4 Ambient,
    MapRenderWorldMaterialSamplerBinding? Reflection);
