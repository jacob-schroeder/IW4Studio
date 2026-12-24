using System.Text;
using IW4.Render.WebGpu.Graphics;

namespace IW4.Radiant.Desktop.Rendering;

internal static class SceneShader
{
    private static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Shaders", name + ".wgsl"));

    internal static string Fullscreen(string name) => GpuResources.ShaderSource("Graphics.Fullscreen") + Read(name);

    internal static string Load(params ReadOnlySpan<string> names)
    {
        var source = new StringBuilder();
        source.AppendLine(Read("Material"));
        foreach (string name in names)
            source.AppendLine(Read(name));
        return source.ToString();
    }
}
