using IW4.Render.Shaders;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Shaders;
using Silk.NET.WebGPU;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapRsxPipelines(GpuDevice gpu, GpuResources resources)
{
    private readonly string _header = GpuResources.ShaderSource("Graphics.RsxTexture", "Maps.Frame", "Maps.Rsx");
    private readonly Dictionary<(string Program, string Rows, int CloudFrames), (RsxShaderLoweringResult Result, int[] Inputs)> _vertices = [];
    private readonly Dictionary<(string Program, string Rows, uint Control, RenderState State, RsxFrameSamplers Frame),
        RsxShaderLoweringResult> _fragments = [];
    private readonly Dictionary<string, nint> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<(nint Vertex, nint Fragment, RenderState State), nint> _pipelines = [];

    internal RenderPipeline* Get(RsxVertexProgramIr vertex, RsxFragmentProgramIr fragment,
        RenderState state, MapRsxConstants constants, out int[] inputs,
        RsxFrameSamplers frame, RenderState? depthState, out RenderPipeline* depth)
    {
        depth = null;
        // IR identity includes sampler shape and patch sites. Row routing can
        // still differ for two invocations of the same microcode.
        var vertexKey = (vertex.Identity, string.Join('|', constants.Vertex), constants.CloudFrames);
        if (!_vertices.TryGetValue(vertexKey, out var vs))
        {
            var result = RsxVertexWgslLowerer.Lower(vertex, constants.Vertex, constants.CloudFrames, constants.FountainColor, out int[] registers);
            vs = (result, registers);
            _vertices.Add(vertexKey, vs);
        }
        inputs = vs.Inputs;
        if (!vs.Result.IsReady || inputs.Length == 0)
            return null;

        var fragmentKey = (fragment.Identity, string.Join('|', constants.Fragment),
            fragment.ProgramControl.EmittedControl, state, frame);
        if (!_fragments.TryGetValue(fragmentKey, out var fs))
        {
            fs = RsxFragmentWgslLowerer.Lower(fragment, state, constants.Fragment, frame);
            _fragments.Add(fragmentKey, fs);
        }
        if (!fs.IsReady)
            return null;

        // Different material patches can yield identical code. Share each
        // compiled stage across all shader pairs and render states.
        ShaderModule* vertexShader = Module(vs.Result.Source);
        ShaderModule* fragmentShader = Module(fs.Source);
        // The transform-only prepass and its color pass must produce bit-identical
        // clip positions for EQUAL. Use the same vertex module, rows and inputs.
        if (depthState.HasValue)
            depth = Pipeline(vertexShader, null, inputs, depthState.Value, 0);
        return Pipeline(vertexShader, fragmentShader, inputs, state, constants.CloudFrames);
    }

    private RenderPipeline* Pipeline(ShaderModule* vertexShader, ShaderModule* fragmentShader,
        int[] inputs, RenderState state, int cloudFrames)
    {
        var key = ((nint)vertexShader, (nint)fragmentShader, state);
        if (_pipelines.TryGetValue(key, out nint existing))
            return (RenderPipeline*)existing;
        VertexAttribute* attributes = stackalloc VertexAttribute[inputs.Length];
        for (uint i = 0; i < inputs.Length; i++)
            attributes[i] = GpuPipeline.Attribute(i, VertexFormat.Float32x4, i * 4);
        var layout = new VertexBufferLayout
        {
            ArrayStride = (ulong)inputs.Length * 4 * sizeof(float),
            AttributeCount = (nuint)inputs.Length,
            Attributes = attributes
        };
        uint rowCount = (uint)Math.Max(1, cloudFrames) * 4;
        VertexAttribute* rows = stackalloc VertexAttribute[(int)rowCount];
        RenderPipeline* pipeline = GpuPipeline.Create(gpu, resources, vertexShader, "rsxVertex"u8,
            fragmentShader == null ? "rsxDepth"u8 : "rsxFragment"u8,
            [layout, MapPipelines.Placements(rows, rowCount, 16)], TextureFormat.Rgba8Unorm, state,
            fragmentShader: fragmentShader);
        _pipelines.Add(key, (nint)pipeline);
        return pipeline;
    }

    private ShaderModule* Module(string source)
    {
        if (!_modules.TryGetValue(source, out nint module))
        {
            module = (nint)resources.CompileShader(_header + source);
            _modules.Add(source, module);
        }
        return (ShaderModule*)module;
    }
}
