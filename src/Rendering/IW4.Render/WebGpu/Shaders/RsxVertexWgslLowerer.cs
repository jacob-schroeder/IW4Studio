using System.Collections.Immutable;
using System.Text;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Shaders;

namespace IW4.Render.WebGpu.Shaders;

internal sealed class RsxVertexWgslLowerer(IReadOnlyDictionary<int, string> constants)
    : RsxVertexInstructionWriter("vec4f", "vec4<bool>", "", wgsl: true)
{
    internal static RsxShaderLoweringResult Lower(
        RsxVertexProgramIr program,
        IReadOnlyDictionary<int, string> constants,
        int cloudFrames, bool fountainColor, out int[] inputs)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(constants);

        inputs = [];
        var blockers = new SortedSet<string>(StringComparer.Ordinal);
        RsxVertexLoweringSemantics.AddProgramBlockers(program, blockers);
        if (program.Instructions.IsEmpty)
            return new RsxShaderLoweringResult(null, blockers.ToImmutableArray());

        foreach (RsxVertexInstruction instruction in program.Instructions)
        {
            if (RsxVertexLoweringSemantics.ReadsConstant(instruction) &&
                !constants.ContainsKey(instruction.ConstSource))
                blockers.Add($"vertexConstantC{instruction.ConstSource}=missing");
        }

        var writer = new RsxVertexWgslLowerer(constants);
        writer.WriteInstructions(program.Instructions, blockers);
        if (fountainColor)
            writer.InputRegisters.Add((int)MaterialStreamDestination.Color0);
        inputs = writer.InputRegisters.ToArray();
        if (inputs.Length > 16 - Math.Max(cloudFrames, 1) * 4)
            blockers.Add("vertexInputs=unsupportedCount");

        var builder = new StringBuilder();
        builder.AppendLine("fn rsxVertexSplat(value: f32) -> vec4f { return vec4f(value); }");
        builder.AppendLine("fn rsxVertexBool4(value: vec4<bool>) -> vec4f {");
        builder.AppendLine("  return select(vec4f(0.0), vec4f(1.0), value);");
        builder.AppendLine("}");
        if (writer.UsesConditionCodes)
            RsxShaderComponents.AppendWgslConditionFunctions(builder, "rsxVertexCcTest");

        builder.AppendLine("@vertex fn rsxVertex(");
        for (int index = 0; index < inputs.Length; index++)
            builder.AppendLine($"  @location({index}) a{index}: vec4f,");
        if (cloudFrames == 0)
        {
            builder.AppendLine("  @location(12) lighting: vec4f,");
            builder.AppendLine("  @location(13) row0: vec4f,");
            builder.AppendLine("  @location(14) row1: vec4f,");
            builder.AppendLine("  @location(15) row2: vec4f,");
        }
        for (int i = 0; i < cloudFrames; i++)
        {
            int start = 16 - (cloudFrames - i) * 4;
            builder.AppendLine($"  @location({start}) cloudRotation{i}: vec4f,");
            builder.AppendLine($"  @location({start + 1}) cloudPlacement{i}: vec4f,");
            builder.AppendLine($"  @location({start + 2}) cloudAxis{i}: vec4f,");
            builder.AppendLine($"  @location({start + 3}) cloudColor{i}: vec4f,");
        }
        builder.AppendLine(") -> RsxVaryings {");
        for (int i = 0; i < cloudFrames; i++)
            builder.AppendLine($"  let cloudWorld{i} = rsxCloudWorld(cloudRotation{i}, cloudPlacement{i});");
        writer.AppendDeclarations(builder);
        for (int index = 0; index < inputs.Length; index++)
            builder.AppendLine($"  V[{inputs[index]}] = a{index};");
        writer.AppendBody(builder);
        builder.AppendLine("  var result: RsxVaryings;");
        builder.AppendLine($"  result.position = O[{(byte)RsxVertexResult.Position}];");
        builder.AppendLine($"  result.color0 = O[{(byte)RsxVertexResult.FrontColor0}];");
        builder.AppendLine($"  result.color1 = O[{(byte)RsxVertexResult.FrontColor1}];");
        for (int index = 0; index < 8; index++)
            builder.AppendLine($"  result.texcoord{index} = O[{(byte)RsxVertexResult.TextureCoordinate0 + index}];");
        if (cloudFrames != 0)
            builder.AppendLine("  result.cloudColor = cloudColor0;");
        else if (writer.InputRegisters.Contains((int)MaterialStreamDestination.Position) &&
                 writer.InputRegisters.Contains((int)MaterialStreamDestination.Normal))
        {
            builder.AppendLine("  if (frame.fxPositions[0].w > 0.0) {");
            builder.AppendLine("    let fxWorld = rsxWorld(row0, row1, row2);");
            builder.AppendLine("    let p = (fxWorld * vec4f(V[0].xyz, 1.0)).xyz;");
            builder.AppendLine("    let n = (fxWorld * vec4f(V[2].xyz, 0.0)).xyz;");
            builder.AppendLine("    result.fxPosition = vec3f(p.x, p.z, -p.y) + frame.camera.xyz;");
            builder.AppendLine("    result.fxNormal = vec3f(n.x, n.z, -n.y);");
            builder.AppendLine("  }");
        }
        builder.AppendLine("  return result;");
        builder.AppendLine("}");
        return new RsxShaderLoweringResult(builder.ToString(), blockers.ToImmutableArray());
    }

    protected override string ConstantSource(int destination) =>
        constants.TryGetValue(destination, out string? expression)
            ? $"({expression})"
            : "vec4f(0.0)";

    protected override string? ComparisonExpression(
        RsxVertexVectorOpcode opcode, string s0, string s1) => opcode switch
    {
        RsxVertexVectorOpcode.SetLessThan => $"rsxVertexBool4({s0} < {s1})",
        RsxVertexVectorOpcode.SetGreaterThanOrEqual => $"rsxVertexBool4({s0} >= {s1})",
        RsxVertexVectorOpcode.SetEqual => $"rsxVertexBool4({s0} == {s1})",
        RsxVertexVectorOpcode.SetGreaterThan => $"rsxVertexBool4({s0} > {s1})",
        RsxVertexVectorOpcode.SetLessThanOrEqual => $"rsxVertexBool4({s0} <= {s1})",
        RsxVertexVectorOpcode.SetNotEqual => $"rsxVertexBool4({s0} != {s1})",
        _ => null
    };
}
