using System.Numerics;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Execution;
using IW4.Render.Materials;
using IW4.Render.Shaders;
using IW4.Render.WebGpu.Graphics;
using Texture = IW4.Render.Textures.Texture;

namespace IW4.Render.WebGpu.Maps;

// The layout matches Material in Map.wgsl. Every field or array row is a vec4.
internal unsafe struct MapMaterialParameters
{
    internal const int TextureCount = 14;
    internal Vector4 Options;
    private Vector4 _blendComponents;
    internal Vector4 Transfer;
    private Vector4 _modulation;
    private Vector4 _uvAnimation;
    private MapVertexFalloff _falloff;
    internal MapSceneLight Light;
    private Vector4 _environment;
    private Vector4 _environment1;
    private Vector4 _environment2;
    private Vector4 _tint;
    private Vector4 _tint1;
    private Vector4 _tint2;
    private Vector4 _tint3;
    private Vector4 _tint4;
    private fixed float _swizzle[TextureCount * 4];
    private fixed float _lodBias[16];

    internal void SetTexture(int index, Texture texture)
    {
        fixed (float* selectors = _swizzle)
            ((Vector4*)selectors)[index] = GpuTextures.ChannelSelectors(texture.RsxTextureCommandState);
        _lodBias[index] = texture.DecodedSamplerState.MipLodBias;
    }

    internal static MapColorProgram ColorProgram(string pixel) => pixel switch
    {
        "vertcol_simple_add_lin_fog.hlsl" => MapColorProgram.Additive,
        "mul.hlsl" => MapColorProgram.Multiply,
        "mul_fog.hlsl" or "mul_fog_dfog.hlsl" => MapColorProgram.MultiplyFog,
        _ => MapColorProgram.Surface
    };

    internal void SetColorInputs(ShaderExecutionContract execution, bool model, int layerCount)
    {
        string pixel = execution.PixelProgram.Name;
        bool lightProbe = pixel.StartsWith("lp_", StringComparison.Ordinal);
        bool lightmap = pixel.StartsWith("lm_", StringComparison.Ordinal);
        MapColorProgram program = ColorProgram(pixel);
        bool vertexColor = program != MapColorProgram.Surface ||
            pixel is "vertcol_simple_dfog_lin.hlsl" or "vertcol_simple_fog_lin.hlsl" or "vertcol_shaded_dfog_lin_nc.hlsl";
        if (!lightProbe && !lightmap && !vertexColor)
            return;

        // The stock linear programs also square through intervening tints,
        // predicates and vertex multiplies missed by the direct sampler mask.
        if (Options.W != 0 && layerCount > 0)
            Transfer.Y = (1 << Math.Min(layerCount, MapRenderScene.MaxColorLayerCount)) - 1;
        if (vertexColor)
            Options.Z = 0;
        if (layerCount != 1 || !execution.VertexInputPayloadReady)
            return;

        if (lightProbe && pixel.Contains("_gc_", StringComparison.Ordinal))
            _modulation.Z = 1;
        else if (execution.FragmentProgramIr is { } fragment && ReadsColor(fragment))
        {
            if (model)
                _modulation.Y = 1;
            else
                _modulation.X = 1;
        }
        _modulation.W = (float)program;
        if (execution.VertexProgram.Name != "vertcol_simple_fog_ua_foa.hlsl")
            return;

        _falloff = new MapVertexFalloff(execution.ConstantDestinations);
        foreach (var constant in execution.ConstantDestinations)
        {
            if (constant.ArgumentType == nameof(MaterialShaderArgumentType.MaterialVertexConst) &&
                constant.Argument == 0x70EBAF95 && constant.Value is { } motion)
            {
                _uvAnimation = new Vector4(motion.X, motion.Y, motion.Z, 1);
                break;
            }
        }
    }

    internal readonly bool HasUvMotion => _uvAnimation.X != 0 || _uvAnimation.Y != 0 || _uvAnimation.Z != 0;

    private static bool ReadsColor(RsxFragmentProgramIr fragment)
    {
        foreach (var instruction in fragment.Instructions)
        {
            if (instruction.SourceAttribute != RsxFragmentInputAttribute.Color0)
                continue;
            int count = instruction.OperandCount;
            if (count >= 1 && instruction.Source0Operand.RegisterKind == RsxFragmentRegisterType.Input ||
                count >= 2 && instruction.Source1Operand.RegisterKind == RsxFragmentRegisterType.Input ||
                count >= 3 && instruction.Source2Operand.RegisterKind == RsxFragmentRegisterType.Input)
                return true;
        }
        return false;
    }

    internal void SetLayer(int slot, MaterialColorLayer layer, string pixelProgram)
    {
        // The recovered lm programs route ATTR3.yzw to layers 1..3.
        // mN multiplies both lobes, bN blends by texture alpha.
        int index = layer.LayerIndex;
        _blendComponents[slot - 1] = layer.BlendWeightComponent;
        if (!pixelProgram.StartsWith("lm_", StringComparison.Ordinal) || index is < 1 or > 3)
            return;

        string multiply = index switch { 1 => "m1c1", 2 => "m2c2", _ => "m3c3" };
        string blend = index switch { 1 => "b1c1", 2 => "b2c2", _ => "b3c3" };
        if (pixelProgram.Contains(multiply, StringComparison.Ordinal))
            Transfer.W = (int)Transfer.W | (1 << slot);
        else if (!pixelProgram.Contains(blend, StringComparison.Ordinal))
            return;

        _blendComponents[slot - 1] = index;
    }

    internal void SetMaterialConstants(IReadOnlyList<ShaderConstantDestination> constants)
    {
        _tint = _tint1 = _tint2 = _tint3 = _tint4 = Vector4.One;
        foreach (ShaderConstantDestination constant in constants)
        {
            if (constant.ArgumentType != nameof(MaterialShaderArgumentType.MaterialPixelConst) ||
                constant.Value is not { } value)
                continue;

            // IW4 material name hashes. A missing envMapParms contributes no reflection.
            var literal = new Vector4(value.X, value.Y, value.Z, value.W);
            switch (constant.Argument)
            {
                case 0x3D9994DC: _environment = literal; break;  // envMapParms
                case 0xF0CC306D: _environment1 = literal; break; // envMapParms1
                case 0xF0CC306E: _environment2 = literal; break; // envMapParms2
                case 0xB60C3B3A: _tint = literal; break;         // colorTint
                case 0x7793A24B: _tint1 = literal; break;        // colorTint1
                case 0x7793A248: _tint2 = literal; break;        // colorTint2
                case 0x7793A249: _tint3 = literal; break;        // colorTint3
                case 0x7793A24E: _tint4 = literal; break;        // colorTint4
            }
        }
    }
}
