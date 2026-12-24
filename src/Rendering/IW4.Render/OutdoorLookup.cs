using System.Numerics;
using IW4.Render.Textures;

namespace IW4.Render;

internal sealed record OutdoorLookup(Texture Image, Matrix4x4 Matrix);
