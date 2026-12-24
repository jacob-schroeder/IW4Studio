using IW4.Game.Assets.Menu;
using IW4.Studio.Documents.MenuEditing.Behavior.Expressions;

namespace IW4.Studio.Documents.MenuEditing.Debugging;

/// <summary>
/// Compiles the engine's flat expression stream with the same operator-stack
/// and operand-list rules used by the IW4 runtime.
/// </summary>
internal sealed class DebugExpressionTreeCompiler(
    IReadOnlyList<ExpressionEntry> entries,
    ExpressionSupportingData? supportingData) : MenuExpressionReducer<DebugExpressionNode>(entries)
{
    protected override string? OperatorError(ExpressionEntry entry, int index)
    {
        if (!entry.IsOperator)
            return $"Expression entry {index} has an unknown representation.";
        return BehaviorExpressionNativeGrammar.IsKnownOperation(entry.Operation)
            ? null
            : $"Expression entry {index} contains unsupported operator code {entry.OperationCode}.";
    }

    protected override DebugExpressionNode InvalidResult(int listCount, int valueCount) =>
        Invalid(listCount != 1
            ? $"Expression produced {listCount} operand lists instead of one."
            : $"Expression produced {valueCount} values instead of one.");

    protected override DebugExpressionNode Unary(OperationEnum operation, DebugExpressionNode operand) =>
        new DebugUnaryExpressionNode(operation, operand);

    protected override DebugExpressionNode Binary(
        OperationEnum operation, DebugExpressionNode left, DebugExpressionNode right) =>
        new DebugBinaryExpressionNode(operation, left, right);

    protected override string UnsupportedOperator(OperationEnum operation) =>
        operation == OperationEnum.OP_NOOP
            ? "The expression contains the invalid NOOP operator."
            : $"Unsupported expression operator '{operation}'.";

    protected override void CompileFunction(OperationEnum operation, DebugExpressionNode[] arguments)
    {
        string? staticDvarName = BehaviorExpressionCatalog.IsStaticDvar(operation)
            ? ResolveStaticDvarName(arguments.FirstOrDefault())
            : null;
        PushSingle(new DebugCallExpressionNode(
            operation,
            Array.AsReadOnly(arguments),
            staticDvarName));
    }

    protected override bool TryCompileOperand(ExpressionEntry entry, out DebugExpressionNode operand)
    {
        operand = entry.Operand.DataType switch
        {
            ExpDataType.VAL_INT when entry.Operand.Value is IntOperandValue value =>
                new DebugLiteralExpressionNode(MenuDebugValue.FromInt(value.Value)),
            ExpDataType.VAL_FLOAT when entry.Operand.Value is FloatOperandValue value =>
                new DebugLiteralExpressionNode(MenuDebugValue.FromFloat(value.Value)),
            ExpDataType.VAL_STRING =>
                new DebugLiteralExpressionNode(
                    MenuDebugValue.FromString(entry.StringValue ?? string.Empty)),
            ExpDataType.VAL_FUNCTION when entry.FunctionStatement is not null =>
                new DebugExpressionTreeCompiler(
                    entry.FunctionStatement.LoadedEntries,
                    entry.FunctionStatement.SupportingDataValue ?? supportingData)
                    .Compile(),
            ExpDataType.VAL_FUNCTION =>
                Invalid("Function operand has no loaded Statement."),
            _ => Invalid(
                $"Unsupported operand representation '{entry.Operand.DataType}'.")
        };
        return operand is not DebugInvalidExpressionNode;
    }

    private string? ResolveStaticDvarName(DebugExpressionNode? argument)
    {
        if (argument is not DebugLiteralExpressionNode literal ||
            !literal.Value.TryGetInt(out int index))
        {
            return null;
        }

        return supportingData?.StaticDvarList.LoadedStaticDvars
            .FirstOrDefault(reference => reference.Index == index)
            ?.StaticDvar?.DvarNameString;
    }

    protected override DebugInvalidExpressionNode Invalid(string message) => new(message);
}
