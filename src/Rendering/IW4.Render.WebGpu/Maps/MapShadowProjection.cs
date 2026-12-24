using System.Numerics;

namespace IW4.Render.WebGpu.Maps;

internal readonly record struct MapShadowProjection(Matrix4x4 Matrix, Vector4 Offset);
