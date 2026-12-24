namespace IW4.Render.Shaders;

public sealed class RsxGenericMaterialFallbackPrograms
{
    internal RsxGenericMaterialFallbackPrograms(
        RsxVertexProgramIr vertexProgram,
        RsxFragmentProgramIr fragmentProgram)
    {
        ArgumentNullException.ThrowIfNull(vertexProgram);
        ArgumentNullException.ThrowIfNull(fragmentProgram);
        VertexProgram = vertexProgram;
        FragmentProgram = fragmentProgram;
    }

    public RsxVertexProgramIr VertexProgram { get; }

    public RsxFragmentProgramIr FragmentProgram { get; }
}
