using IW4.Game.Assets.TechniqueSet;
using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.Execution;
using IW4.Render.SceneBuilding;
using IW4.Render.Scheduling.Lighting;
using IW4.Render.Shaders;
using static IW4.Render.Execution.FrameDirectCodeConstants;

namespace IW4.Render.WebGpu.Maps;

// Keep authored register numbers in the generated program. Only the static
// vertex values actually referenced by that program occupy uniform rows.
internal sealed class MapRsxConstants(MapRenderScene? scene, MapRenderWorldEvent20SceneLightFrameInput? lights,
    OutdoorLookup? outdoor)
{
    private const int StaticRows = 64;
    private const int Pixel = StaticRows;
    private const int Code = Pixel + StaticRows;
    internal const int Swizzle = Code + CodeConstantLayout.Float4Count;
    internal const int Bias = Swizzle + 16;
    internal const int Draw = Bias + 4;
    internal const int RowCount = Draw + 1;

    private readonly MapRenderEditorPreviewPrimaryLightVisionState? _primary =
        scene is null ? null : MapRenderEditorPreviewPrimaryLightInvocationPolicy.Resolve(
            scene.EditorPreviewVision?.Vision?.PrimaryLight, useHeroLighting: false);
    internal Dictionary<int, string> Vertex { get; } = [];
    internal Dictionary<int, string> Fragment { get; } = [];
    internal int CloudFrames { get; private set; }
    internal bool FountainColor { get; private set; }
    internal bool Animated { get; private set; }

    internal static Vector4 Vector(ShaderConstantValue value) => new(value.X, value.Y, value.Z, value.W);

    internal bool TryWrite(ShaderExecutionContract execution, RsxFragmentProgramIr fragment,
        byte lightIndex, bool world, Span<Vector4> rows)
    {
        var direct = TranslatedProgramDirectCodeConstantPlanner.TryPlan(
            execution.ConstantDestinations, execution.CodePixelConstantPatchPlans,
            scene?.EditorPreviewActiveFog is not null, scene?.EditorPreviewActiveFog, scene?.EditorPreviewLighting,
            _primary, lightIndex, lights);
        if (direct.Plan is not { } plan)
            return false;
        var vertex = TranslatedProgramVertexConstantBindingPlanner.TryPlan(
            execution.ProgramVertexConstantDestinations, execution.ConstantDestinations,
            execution.EmbeddedVertexConstants, plan);
        if (vertex.Plan is null)
            return false;

        rows.Clear();
        rows[Draw] = new Vector4(world ? 1 : 0, lightIndex, -1, -1);
        Vertex.Clear();
        Fragment.Clear();
        Animated = plan.IsDynamicSourceRow(GameTimeRowIndex);
        CloudFrames = plan.IsDynamicSourceRow((ushort)MaterialConstantSource.ParticleCloudMatrix0)
            ? plan.IsDynamicSourceRow((ushort)MaterialConstantSource.ParticleCloudMatrix2) ? 3 : 1
            : 0;
        // The fountain draw at 0x157DC0 submits finished strips and row
        // 0x43 without a cloud transform. Preserve the tint per strip.
        FountainColor = CloudFrames == 0 &&
            plan.IsDynamicSourceRow((ushort)MaterialConstantSource.ParticleCloudSparkColor0);
        foreach (var patch in fragment.StaticConstantPatches)
        {
            if ((uint)patch.ArgumentOrdinal >= StaticRows)
                return false;
            rows[Pixel + patch.ArgumentOrdinal] = Vector(patch.Value);
        }
        foreach (DirectCodeConstantRow row in plan.Rows)
        {
            int source = row.SourceRowIndex;
            rows[Code + source] = Vector(row.Value);
            Fragment[source] = $"material.code[{source}]";
        }
        foreach (ushort source in plan.DynamicSourceRows)
        {
            if (TranslatedProgramDirectCodeConstantRows.IsCloudVertexRow(source)) continue;
            if (source == DirectionalLightDirectionRowIndex)
            {
                if (lights is null)
                    return false;
                var origin = MapRenderWorldEvent20SceneLightDirectCodeConstantProducer.ProducePositionValue(
                    lights, lightIndex, Vector3.Zero);
                rows[Code + source] = Vector(origin);
            }
            if (source is StaticModelBaseLightingCoordsRowIndex or StaticModelLightProbeAmbientRowIndex)
                continue;
            string? expression = source switch
            {
                (ushort)MaterialConstantSource.ParticleCloudColor when CloudFrames > 0 => "rsxIn.cloudColor",
                GameTimeRowIndex => "frame.gameTime",
                DirectionalLightDirectionRowIndex => "rsxLightPosition()",
                LightSpotFactorsRowIndex => "rsxSpotFactors()",
                LightFalloffPlacementRowIndex => $"material.code[{source}]",
                SunShadowSwitchPartitionRowIndex => "frame.switchPartition",
                SunShadowMapScaleRowIndex => "rsxShadowScale()",
                ClipSpaceLookupScaleRowIndex => "frame.clipScale",
                ClipSpaceLookupOffsetRowIndex => "frame.clipOffset",
                ZNearRowIndex => "frame.zNear",
                _ => null
            };
            if (expression is null)
                return false;
            Fragment[source] = expression;
        }

        int count = 0;
        foreach (var binding in vertex.Plan.Bindings)
        {
            string? expression;
            if (binding.StaticValue is { } value)
            {
                if (count == StaticRows)
                    return false;
                rows[count] = Vector(value);
                expression = $"material.vertex[{count++}]";
            }
            else if (binding.DynamicCodeConstantSourceRow is { } source)
            {
                expression = source switch
                {
                    StaticModelBaseLightingCoordsRowIndex or StaticModelLightProbeAmbientRowIndex
                        when !world && CloudFrames == 0 => "lighting",
                    _ when TranslatedProgramDirectCodeConstantRows.IsCloudVertexRow(source) => CloudRow(source),
                    _ => Fragment.GetValueOrDefault(source)
                };
            }
            else
                expression = MatrixRow(binding);
            if (expression is null)
                return false;
            Vertex.Add(binding.Destination, expression);
        }
        return true;
    }

    private string? CloudRow(ushort source)
    {
        const int color = (int)MaterialConstantSource.ParticleCloudSparkColor0;
        if (FountainColor && source == color) return $"V[{(int)MaterialStreamDestination.Color0}]";
        int index = source - (source >= color ? color : (int)MaterialConstantSource.ParticleCloudMatrix0);
        if (index >= CloudFrames) return null;
        return source >= color ? $"cloudColor{index}" : $"cloudAxis{index}";
    }

    private string? MatrixRow(TranslatedProgramVertexConstantBinding binding)
    {
        string world = CloudFrames > 0 ? "cloudWorld0" : "rsxWorld(row0, row1, row2)";
        string? matrix = binding.CodeMatrixSemantic switch
        {
            CodeMatrixSemantic.World0 => world,
            CodeMatrixSemantic.View => "frame.gameView",
            CodeMatrixSemantic.Projection => "frame.projection",
            CodeMatrixSemantic.ViewProjection => "frame.gameViewProjection",
            CodeMatrixSemantic.WorldView0 => $"(frame.gameView * {world})",
            CodeMatrixSemantic.WorldView1 when CloudFrames == 3 => "(frame.gameView * cloudWorld1)",
            CodeMatrixSemantic.WorldView2 when CloudFrames == 3 => "(frame.gameView * cloudWorld2)",
            CodeMatrixSemantic.WorldViewProjection0 => $"(frame.gameViewProjection * {world})",
            CodeMatrixSemantic.ShadowLookup => "rsxShadowLookup()",
            CodeMatrixSemantic.WorldOutdoorLookup when outdoor is not null => $"rsxOutdoorLookup({world})",
            _ => null
        };
        if (matrix is null)
            return null;

        // TU1.14 0x3798E8 groups four transforms per source. WGSL columns
        // correspond to native rows, including after inversion.
        string? transformed = binding.CodeMatrixTransform switch
        {
            CodeMatrixTransform.None => matrix,
            CodeMatrixTransform.Transpose => $"transpose({matrix})",
            CodeMatrixTransform.Inverse => $"transpose(rsxInverseTranspose({matrix}))",
            CodeMatrixTransform.InverseTranspose => $"rsxInverseTranspose({matrix})",
            _ => null
        };
        return transformed is null ? null : $"{transformed}[{binding.CodeMatrixRow}]";
    }
}
