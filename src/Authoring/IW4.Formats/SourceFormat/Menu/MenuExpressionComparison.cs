using IW4.Game.Assets.Menu;
using IW4.Game.Pointers;

namespace IW4.Formats.SourceFormat.Menu;

/// <summary>Compares the expression graph of one pair of detached menu definitions.</summary>
public sealed class MenuExpressionComparison
{
    private readonly ExpressionSupportingData? _leftRoot;
    private readonly ExpressionSupportingData? _rightRoot;
    private readonly bool _export;
    private readonly HashSet<(Statement, Statement)> _statements = [];
    private readonly HashSet<(ExpressionSupportingData, ExpressionSupportingData)> _tables = [];

    public MenuExpressionComparison(MenuDefAsset left, MenuDefAsset right)
    {
        _leftRoot = left.ExpressionDataValue;
        _rightRoot = right.ExpressionDataValue;
    }

    // Source export compares the indexed definitions alone. Editor equality also
    // checks local bindings and preserves unresolved operands.
    private MenuExpressionComparison() => _export = true;

    public static bool CanShareDefinitions(ExpressionSupportingData? left, ExpressionSupportingData? right) =>
        ReferenceEquals(left, right) || new MenuExpressionComparison().SameTable(left, right);

    public bool SameDefinitions() => Finish(SameTable(_leftRoot, _rightRoot));

    public bool SameStatement(Statement left, Statement right) => Finish(CompareStatement(left, right));

    private bool Finish(bool equal)
    {
        // Pairs entered while descending a cycle are only proven on success.
        if (!equal)
        {
            _statements.Clear();
            _tables.Clear();
        }
        return equal;
    }

    private bool SameTable(ExpressionSupportingData? left, ExpressionSupportingData? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        if (!_tables.Add((left, right)))
            return true;

        return left.UiFunctions.TotalFunctions == right.UiFunctions.TotalFunctions &&
            left.StaticDvarList.NumStaticDvars == right.StaticDvarList.NumStaticDvars &&
            left.UiStrings.TotalStrings == right.UiStrings.TotalStrings &&
            SameRows(left.StaticDvarList.LoadedStaticDvars, right.StaticDvarList.LoadedStaticDvars,
                row => row.Index, SameStaticDvar) &&
            SameRows(left.UiStrings.LoadedStrings, right.UiStrings.LoadedStrings,
                row => row.Index, (a, b) => SameString(a.Value, b.Value, a.Pointer, b.Pointer)) &&
            SameRows(left.UiFunctions.LoadedFunctions, right.UiFunctions.LoadedFunctions,
                row => row.Index, SameFunction);
    }

    private static bool SameRows<T>(
        IReadOnlyList<T> left, IReadOnlyList<T> right, Func<T, int> index, Func<T, T, bool> same)
    {
        if (left.Count != right.Count)
            return false;
        if (left.Count == 0)
            return true;

        T[] a = left.OrderBy(index).ToArray();
        T[] b = right.OrderBy(index).ToArray();
        for (int i = 0; i < a.Length; i++)
        {
            if (index(a[i]) != index(b[i]) || !same(a[i], b[i]))
                return false;
        }
        return true;
    }

    private bool SameString(string? left, string? right, XPointer<string> a, XPointer<string> b) =>
        left == right && (_export || left is not null || a.Raw == b.Raw);

    private bool SameStaticDvar(StaticDvarReference left, StaticDvarReference right)
    {
        if (left.StaticDvar is { } a && right.StaticDvar is { } b)
            return SameString(a.DvarNameString, b.DvarNameString, a.DvarName, b.DvarName);
        if (_export)
            return left.StaticDvar?.DvarNameString == right.StaticDvar?.DvarNameString;
        return left.StaticDvar is null && right.StaticDvar is null && left.Pointer.Raw == right.Pointer.Raw;
    }

    private bool SameFunction(StatementReference left, StatementReference right) =>
        left.Statement is { } a && right.Statement is { } b
            ? CompareStatement(a, b)
            : left.Statement is null && right.Statement is null && (_export || left.Pointer.Raw == right.Pointer.Raw);

    private bool CompareStatement(Statement left, Statement right)
    {
        if (ReferenceEquals(left, right) || !_statements.Add((left, right)))
            return true;
        if (left.NumEntries != right.NumEntries || left.LoadedEntries.Count != right.LoadedEntries.Count)
            return false;

        ExpressionSupportingData? leftSupport = left.SupportingDataValue ?? _leftRoot;
        ExpressionSupportingData? rightSupport = right.SupportingDataValue ?? _rightRoot;
        if (!_export && (!SameTable(leftSupport, rightSupport) ||
            (leftSupport is null && left.SupportingData.Raw != right.SupportingData.Raw) ||
            (left.NumEntries != left.LoadedEntries.Count && left.Entries.Raw != right.Entries.Raw)))
        {
            return false;
        }

        for (int i = 0; i < left.LoadedEntries.Count; i++)
        {
            ExpressionEntry a = left.LoadedEntries[i];
            ExpressionEntry b = right.LoadedEntries[i];
            if (a.Kind != b.Kind || a.OperationCode != b.OperationCode ||
                a.OperatorTail != b.OperatorTail || a.Operand.DataType != b.Operand.DataType ||
                !SameOperand(a, b, leftSupport, rightSupport))
            {
                return false;
            }
        }
        return true;
    }

    private bool SameOperand(
        ExpressionEntry left, ExpressionEntry right,
        ExpressionSupportingData? leftSupport, ExpressionSupportingData? rightSupport)
    {
        if (left.IsOperator)
            return true;

        return (left.Operand.Value, right.Operand.Value) switch
        {
            (IntOperandValue a, IntOperandValue b) => a.Value == b.Value,
            (FloatOperandValue a, FloatOperandValue b) => a.EncodedBits == b.EncodedBits,
            (StringOperandValue a, StringOperandValue b) =>
                SameString(left.StringValue, right.StringValue, a.StringPointer, b.StringPointer),
            (FunctionOperandValue a, FunctionOperandValue b) =>
                left.FunctionStatement is { } first && right.FunctionStatement is { } second
                    ? (_export || FunctionIndex(leftSupport, first) == FunctionIndex(rightSupport, second)) &&
                        CompareStatement(first, second)
                    : left.FunctionStatement is null && right.FunctionStatement is null &&
                        (_export || a.StatementPointer.Raw == b.StatementPointer.Raw),
            (ReservedOperandValue a, ReservedOperandValue b) => a.Reserved == b.Reserved,
            _ => false
        };
    }

    private static int? FunctionIndex(ExpressionSupportingData? support, Statement function) =>
        support?.UiFunctions.LoadedFunctions.FirstOrDefault(row => row.Statement == function)?.Index;
}
