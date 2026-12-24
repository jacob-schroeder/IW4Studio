using IW4.Render.Materials;

namespace IW4.Render.Picking;

public sealed record MapRenderPickMaterialSamplerInfo(
    int SamplerArgIndex,
    ushort SamplerDest,
    uint SamplerHash,
    byte TextureSemantic,
    string TextureName,
    UvRoute? UvRoute);
