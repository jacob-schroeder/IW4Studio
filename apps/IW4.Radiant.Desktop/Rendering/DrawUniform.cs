using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.Material;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Rendering;

[StructLayout(LayoutKind.Sequential)]
internal struct DrawUniform
{
    internal Matrix4x4 Model;
    internal Vector4 Tint;
    internal Vector4 Flags;
    internal Vector4 Material;
    internal Vector4 Maps;
    internal Vector4 WaterShape;
    internal Vector4 WaterMotion;
    internal Vector4 WaterColor;
    internal Vector4 Environment;
    internal Vector4 Compiled;
    internal Vector4 PrimaryPositionRadius;
    internal Vector4 PrimaryColor;
    internal Vector4 PrimaryDirectionOuter;
    internal Vector4 PrimaryInnerExponent;
    internal Vector4 CompiledSunDirection;
    internal Vector4 CompiledSunColor;
    internal Vector4 OverlayTint1;
    internal Vector4 OverlayTint2;
    internal Vector4 OverlayEnvironment1;
    internal Vector4 OverlayEnvironment2;
    internal Vector4 OverlayDetail;

    internal DrawUniform(MaterialSurfaceState state, Vector4 flags, MaterialSource? source = null,
        bool previewMaterialShaders = false)
    {
        Model = Matrix4x4.Identity;
        Tint = new Vector4(source?.ColorTint ?? Vector3.One, 1);
        Flags = flags;
        bool premultiplied = state.BlendOperation == GfxBlendOperation.Add && state.Source == GfxBlend.One &&
            state.Destination == GfxBlend.InverseSourceAlpha;
        bool multiply = source?.TechniqueSetBasename == "wc_unlit_multiply_lin" &&
            state.BlendOperation == GfxBlendOperation.Add && state.Source == GfxBlend.Zero &&
            state.Destination == GfxBlend.SourceColor;
        Material = new Vector4((float)state.ShadowAlphaTest.GetValueOrDefault(), premultiplied ? 1 : 0, 0, multiply ? 1 : 0);
        if (previewMaterialShaders && source is not null)
        {
            Environment = source.EnvMapParms;
            Maps = new Vector4(source.DetailScale,
                source.NormalMap is null ? 0 : source.DetailMap is null ? 1 : 2,
                source.SpecularMap is null ? 0 : 1);
        }
    }
}
