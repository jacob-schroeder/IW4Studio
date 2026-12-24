using System.Text;

namespace IW4.Render.Shaders;

internal static class RsxShaderComponents
{
    internal static void AppendWgslConditionFunctions(StringBuilder builder, string prefix)
    {
        builder.AppendLine($"fn {prefix}FL(v: f32) -> bool {{ return false; }}");
        builder.AppendLine($"fn {prefix}LT(v: f32) -> bool {{ return v < 0.0; }}");
        builder.AppendLine($"fn {prefix}EQ(v: f32) -> bool {{ return v == 0.0; }}");
        builder.AppendLine($"fn {prefix}LE(v: f32) -> bool {{ return v <= 0.0; }}");
        builder.AppendLine($"fn {prefix}GT(v: f32) -> bool {{ return v > 0.0; }}");
        builder.AppendLine($"fn {prefix}NE(v: f32) -> bool {{ return v != 0.0; }}");
        builder.AppendLine($"fn {prefix}GE(v: f32) -> bool {{ return v >= 0.0; }}");
        builder.AppendLine($"fn {prefix}TR(v: f32) -> bool {{ return true; }}");
    }

    internal static string ConditionTestName(RsxConditionTest test) => test switch
    {
        RsxConditionTest.False => "FL",
        RsxConditionTest.LessThan => "LT",
        RsxConditionTest.Equal => "EQ",
        RsxConditionTest.LessThanOrEqual => "LE",
        RsxConditionTest.GreaterThan => "GT",
        RsxConditionTest.NotEqual => "NE",
        RsxConditionTest.GreaterThanOrEqual => "GE",
        RsxConditionTest.True => "TR",
        _ => throw new ArgumentOutOfRangeException(nameof(test))
    };

    internal static char SwizzleChar(RsxSwizzleComponent component) => component switch
    {
        RsxSwizzleComponent.X => 'x',
        RsxSwizzleComponent.Y => 'y',
        RsxSwizzleComponent.Z => 'z',
        RsxSwizzleComponent.W => 'w',
        _ => throw new ArgumentOutOfRangeException(nameof(component))
    };

    // Vertex masks encode X in the high bit. Fragment masks encode it in the low bit.
    internal static string WriteMask(RsxVertexWriteMask mask) => WriteMask(
        (mask & RsxVertexWriteMask.X) != 0,
        (mask & RsxVertexWriteMask.Y) != 0,
        (mask & RsxVertexWriteMask.Z) != 0,
        (mask & RsxVertexWriteMask.W) != 0);

    internal static string WriteMask(RsxFragmentWriteMask mask) => WriteMask(
        (mask & RsxFragmentWriteMask.X) != 0,
        (mask & RsxFragmentWriteMask.Y) != 0,
        (mask & RsxFragmentWriteMask.Z) != 0,
        (mask & RsxFragmentWriteMask.W) != 0);

    private static string WriteMask(bool x, bool y, bool z, bool w)
    {
        Span<char> components = stackalloc char[4];
        int count = 0;
        if (x) components[count++] = 'x';
        if (y) components[count++] = 'y';
        if (z) components[count++] = 'z';
        if (w) components[count++] = 'w';
        return new string(components[..count]);
    }
}
