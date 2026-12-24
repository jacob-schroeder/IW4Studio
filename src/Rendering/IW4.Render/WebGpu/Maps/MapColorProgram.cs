namespace IW4.Render.WebGpu.Maps;

// Values are consumed by material.modulation.w in Map.wgsl.
internal enum MapColorProgram
{
    Surface,
    Additive,
    Multiply,
    MultiplyFog
}
