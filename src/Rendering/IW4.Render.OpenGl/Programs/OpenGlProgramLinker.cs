using Silk.NET.OpenGL;

namespace IW4.Render.OpenGl.Programs;

public static class OpenGlProgramLinker
{
    /// <summary>Links in the current context. The caller owns the returned program.</summary>
    public static uint Link(
        GL gl,
        string vertexSource,
        string fragmentSource,
        string diagnosticName,
        bool requestRetrievableBinary = false)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ArgumentNullException.ThrowIfNull(vertexSource);
        ArgumentNullException.ThrowIfNull(fragmentSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticName);

        uint vertex = Compile(ShaderType.VertexShader, vertexSource);
        uint fragment = 0;
        uint program = 0;
        try
        {
            fragment = Compile(ShaderType.FragmentShader, fragmentSource);
            program = gl.CreateProgram();
            gl.AttachShader(program, vertex);
            gl.AttachShader(program, fragment);
            if (requestRetrievableBinary)
                gl.ProgramParameter(program, ProgramParameterPName.BinaryRetrievableHint, 1);

            gl.LinkProgram(program);
            gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
            if (linked == 0)
            {
                throw new InvalidOperationException(
                    $"{diagnosticName} program link failed: {gl.GetProgramInfoLog(program)}");
            }

            return program;
        }
        catch
        {
            if (program != 0)
                gl.DeleteProgram(program);
            throw;
        }
        finally
        {
            if (fragment != 0)
                gl.DeleteShader(fragment);
            gl.DeleteShader(vertex);
        }

        uint Compile(ShaderType type, string source)
        {
            uint shader = gl.CreateShader(type);
            try
            {
                gl.ShaderSource(shader, source);
                gl.CompileShader(shader);
                gl.GetShader(shader, ShaderParameterName.CompileStatus, out int compiled);
                if (compiled == 0)
                {
                    throw new InvalidOperationException(
                        $"{diagnosticName} {type} compile failed: {gl.GetShaderInfoLog(shader)}");
                }

                return shader;
            }
            catch
            {
                gl.DeleteShader(shader);
                throw;
            }
        }
    }
}
