using IW4.Render.Techniques;

namespace IW4.Render.WebGpu.Maps;

// A portable request. Shader IDs and native handles are local to each device.
internal readonly record struct MapPipelineSource(
    string Vertex, string? Fragment, int InputCount, int CloudFrames, RenderState State);
