using IW4.Render.Shaders;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Shaders;

namespace IW4.Render.WebGpu.Maps;

internal sealed class MapRsxPipelines
{
    private readonly Dictionary<(string Program, string Rows, int CloudFrames, bool FountainColor),
        (RsxShaderLoweringResult Result, int[] Inputs)> _vertices = [];
    private readonly Dictionary<(string Program, string Rows, RsxFragmentProgramControl Control,
        bool ValidUpload, RenderState State, RsxFrameSamplers Frame),
        RsxShaderLoweringResult> _fragments = [];

    internal MapPipelineSource? Plan(RsxVertexProgramIr vertex, RsxFragmentProgramIr fragment,
        RenderState state, MapRsxConstants constants, out int[] inputs,
        RsxFrameSamplers frame, RenderState? depthState, out MapPipelineSource? depth)
    {
        depth = null;
        // IR identity includes sampler shape and patch sites. Row routing can
        // still differ for two invocations of the same microcode.
        var vertexKey = (vertex.Identity, string.Join('|', constants.Vertex), constants.CloudFrames, constants.FountainColor);
        if (!_vertices.TryGetValue(vertexKey, out var vs))
        {
            var result = RsxVertexWgslLowerer.Lower(vertex, constants.Vertex, constants.CloudFrames,
                constants.FountainColor, out int[] registers);
            vs = (result, registers);
            _vertices.Add(vertexKey, vs);
        }
        inputs = vs.Inputs;
        if (!vs.Result.IsReady || inputs.Length == 0)
            return null;

        var fragmentKey = (fragment.Identity, string.Join('|', constants.Fragment),
            fragment.ProgramControl, fragment.HasValidUpload, state, frame);
        if (!_fragments.TryGetValue(fragmentKey, out var fs))
        {
            fs = RsxFragmentWgslLowerer.Lower(fragment, state, constants.Fragment, frame);
            _fragments.Add(fragmentKey, fs);
        }
        if (!fs.IsReady)
            return null;

        // EQUAL requires identical vertex code and input layout for both passes.
        if (depthState.HasValue)
            depth = new MapPipelineSource(vs.Result.Source, null, inputs.Length, 0, depthState.Value);
        return new MapPipelineSource(vs.Result.Source, fs.Source, inputs.Length, constants.CloudFrames, state);
    }
}
