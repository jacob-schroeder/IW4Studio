using System.Numerics;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Shaders;

namespace IW4.Render.WebGpu.Maps;

// The foa vertex programs share C13-C15 across static beams and world dust.
internal readonly struct MapVertexFalloff
{
    private readonly Vector4 _parameters;
    private readonly Vector4 _begin;
    private readonly Vector4 _end;

    internal MapVertexFalloff(IReadOnlyList<ShaderConstantDestination> constants)
    {
        foreach (var constant in constants)
        {
            if (constant.ArgumentType != nameof(MaterialShaderArgumentType.MaterialVertexConst) ||
                constant.Value is not { } value)
                continue;

            var literal = new Vector4(value.X, value.Y, value.Z, value.W);
            switch (constant.Argument)
            {
                case 0xBDDE5CF5: _parameters = literal; break; // falloffParms
                case 0x3D05A1F2: _begin = literal; break;      // falloffBeginColor
                case 0x6B1DA6FA: _end = literal; break;        // falloffEndColor
            }
        }
    }
}
