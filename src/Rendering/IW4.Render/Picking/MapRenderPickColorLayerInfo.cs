using IW4.Render.Materials;

namespace IW4.Render.Picking;

public sealed record MapRenderPickColorLayerInfo(
    int LayerIndex,
    int SamplerArgIndex,
    ushort SamplerDest,
    uint SamplerHash,
    byte TextureSemantic,
    string TextureName,
    int BlendWeightComponent,
    UvRoute UvRoute);
