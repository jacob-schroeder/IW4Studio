using IW4.Render.Techniques;

namespace IW4.Render.WebGpu.Maps;

// Shader indices refer only to the containing archive. -1 selects rsxDepth
// from the vertex module. No device handles or scene bindings are serialized.
internal readonly record struct MapPipelineRecipe(
    int Vertex, int Fragment, int InputCount, int CloudFrames, RenderState State);
