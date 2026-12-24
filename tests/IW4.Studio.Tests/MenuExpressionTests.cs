using IW4.Game.Assets.Menu;
using IW4.Studio.Documents.MenuEditing.Behavior.Expressions;
using IW4.Studio.Documents.MenuEditing.Debugging;
using Xunit;
using static IW4.Game.Assets.Menu.OperationEnum;

namespace IW4.Studio.Tests;

public sealed class MenuExpressionTests
{
    [Fact]
    public void Authoring_and_debugging_preserve_precedence_and_the_original_statement()
    {
        ExpressionEntry[] entries = [Number(1), Operator(OP_ADD), Number(2), Operator(OP_MULTIPLY), Number(3)];
        var source = new Statement { NumEntries = entries.Length, LoadedEntries = entries };
        var imported = BehaviorExpressionStatementCodec.Import(source);
        var debug = new DebugExpressionTreeCompiler(entries, null).Compile();

        Assert.Empty(imported.Diagnostics);
        var sum = Assert.IsType<BehaviorBinaryExpression>(imported.Statement.Expression);
        Assert.Equal(OP_ADD, sum.Operation);
        Assert.Equal(OP_MULTIPLY, Assert.IsType<BehaviorBinaryExpression>(sum.Right).Operation);
        var debugSum = Assert.IsType<DebugBinaryExpressionNode>(debug);
        Assert.Equal(OP_ADD, debugSum.Operation);
        Assert.Equal(OP_MULTIPLY, Assert.IsType<DebugBinaryExpressionNode>(debugSum.Right).Operation);
        Assert.Same(source, BehaviorExpressionStatementCodec.Lower(imported.Statement).Value);
    }

    [Fact]
    public void An_unknown_opcode_keeps_its_source_and_distinct_diagnostics()
    {
        ExpressionEntry[] entries = [Number(1), Operator((OperationEnum)(-2))];
        var source = new Statement { NumEntries = entries.Length, LoadedEntries = entries };
        var imported = BehaviorExpressionStatementCodec.Import(source);
        var debug = new DebugExpressionTreeCompiler(entries, null).Compile();

        var warning = Assert.Single(imported.Diagnostics);
        Assert.Equal(BehaviorExpressionDiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("Expression entry 1 has an unknown representation or opcode -2.", warning.Message);
        Assert.Equal(warning.Message, Assert.IsType<BehaviorOpaqueExpression>(imported.Statement.Expression).Reason);
        Assert.Equal("Expression entry 1 contains unsupported operator code -2.",
            Assert.IsType<DebugInvalidExpressionNode>(debug).Message);
        Assert.Same(source, BehaviorExpressionStatementCodec.Lower(imported.Statement).Value);
    }

    private static ExpressionEntry Number(int value) => new()
    {
        Kind = ExpressionEntryKind.Operand,
        Operand = new Operand { DataType = ExpDataType.VAL_INT, Value = new IntOperandValue(value) }
    };

    private static ExpressionEntry Operator(OperationEnum operation) =>
        new() { Kind = ExpressionEntryKind.Operator, OperationCode = (int)operation };
}
