using System.Text;

namespace IW4.Render.Shaders;

internal static class RsxShaderRegisters
{
    internal static void AppendRegisterBankDeclaration(
        StringBuilder builder,
        string vectorType,
        string bank,
        SortedSet<int> registers,
        bool wgsl)
    {
        if (registers.Count == 0)
            return;
        if (wgsl)
            builder.AppendLine($"  var {bank}: array<vec4f, {registers.Max + 1}>;");
        else
            builder.AppendLine($"  {vectorType} {bank}[{registers.Max + 1}];");
    }

    internal static void AppendRegisterBankInitialization(
        StringBuilder builder,
        string bank,
        SortedSet<int> registers,
        string value)
    {
        foreach (int register in registers)
            builder.AppendLine($"  {bank}[{register}] = {value};");
    }
}
