using IW4.Game.Assets.Menu;
using static IW4.Studio.Documents.MenuEditing.Behavior.Expressions.BehaviorExpressionNativeGrammar;

namespace IW4.Studio.Documents.MenuEditing.Behavior.Expressions;

/// <summary>Reduces the native operand lists for both authoring and debugging.</summary>
internal abstract class MenuExpressionReducer<TNode>(IReadOnlyList<ExpressionEntry> entries) where TNode : class
{
    private readonly Stack<List<TNode>> _operands = new();
    private readonly Stack<BehaviorOperatorFrame> _operators = new();

    private string? _error;

    public TNode Compile()
    {
        if (entries.Count == 0)
            return Invalid("The statement contains no expression entries.");

        for (int index = 0; index < entries.Count && _error is null; index++)
        {
            ExpressionEntry entry = entries[index];
            if (entry.IsOperand)
            {
                if (!TryCompileOperand(entry, out TNode operand))
                    return operand;
                PushSingle(operand);
            }
            else if (OperatorError(entry, index) is { } error)
                return Invalid(error);
            else
                PushOperator(entry.Operation);
        }

        while (_error is null && _operators.TryPop(out var frame))
            Reduce(frame);

        if (_error is not null)
            return Invalid(_error);
        if (_operands.Count == 1 && _operands.Peek() is [var result])
            return result;
        return InvalidResult(_operands.Count, _operands.TryPeek(out var top) ? top.Count : 0);
    }

    protected abstract bool TryCompileOperand(ExpressionEntry entry, out TNode operand);
    protected abstract string? OperatorError(ExpressionEntry entry, int index);
    protected abstract TNode Invalid(string message);
    protected abstract TNode InvalidResult(int listCount, int valueCount);
    protected abstract TNode Unary(OperationEnum operation, TNode operand);
    protected abstract TNode Binary(OperationEnum operation, TNode left, TNode right);
    protected abstract void CompileFunction(OperationEnum operation, TNode[] arguments);
    protected abstract string UnsupportedOperator(OperationEnum operation);

    protected void Fail(string message) => _error ??= message;

    protected void PushSingle(TNode node)
    {
        if (_operands.Count == MaximumStackDepth)
            Fail("Expression contains more operands than the engine stack accepts.");
        else
            _operands.Push([node]);
    }

    private void PushOperator(OperationEnum operation)
    {
        while (_error is null && ShouldReduce(_operators, operation))
            Reduce(_operators.Pop());

        // A function's argument boundary depends on the depth after earlier reductions.
        if (_error is null && !TryPushOperator(_operators, operation, _operands.Count))
            Fail(OperatorStackOverflow);
    }

    private void Reduce(BehaviorOperatorFrame frame)
    {
        var operation = frame.Operation;
        switch (operation)
        {
            case OperationEnum.OP_LEFTPAREN:
                return;
            case OperationEnum.OP_RIGHTPAREN:
                while (_error is null && _operators.TryPop(out var paired))
                {
                    Reduce(paired);
                    if (PairsWithRightParenthesis(paired.Operation)) return;
                }
                Fail("A right parenthesis has no matching group or function.");
                return;
            case OperationEnum.OP_COMMA:
                CombineArguments();
                return;
            case OperationEnum.OP_SUBTRACT:
                Subtract();
                return;
        }

        if (IsUnaryOperator(operation))
        {
            if (PopSingle() is { } operand)
                PushSingle(Unary(operation, operand));
            else
                Fail($"Unary operator '{operation}' has no scalar operand.");
        }
        else if (IsBinaryOperator(operation))
        {
            if (PopSingle() is { } right && PopSingle() is { } left)
                PushSingle(Binary(operation, left, right));
            else
                Fail($"Binary operator '{operation}' does not have two scalar operands.");
        }
        else if (IsFunction(operation))
        {
            int available = _operands.Count - frame.OperandDepth;
            if (available is < 0 or > 1)
                Fail($"Function '{operation}' has an invalid operand-list boundary.");
            else
                CompileFunction(operation, available == 0 ? [] : _operands.Pop().ToArray());
        }
        else
            Fail(UnsupportedOperator(operation));
    }

    private TNode? PopSingle() =>
        _operands.TryPop(out var values) && values.Count == 1 ? values[0] : null;

    private void Subtract()
    {
        if (PopSingle() is not { } right)
            Fail("Subtraction or negation has no scalar operand.");
        else if (_operands.Count == 0)
            PushSingle(Unary(OperationEnum.OP_SUBTRACT, right));
        else if (PopSingle() is { } left)
            PushSingle(Binary(OperationEnum.OP_SUBTRACT, left, right));
        else
            Fail("Subtraction has an invalid left operand.");
    }

    private void CombineArguments()
    {
        if (!_operands.TryPop(out var right) || !_operands.TryPop(out var left))
        {
            Fail("Comma does not have two operand lists to combine.");
            return;
        }
        if (left.Count + right.Count > MaximumFunctionArguments)
        {
            Fail($"A function argument list exceeds the engine limit of {MaximumFunctionArguments} values.");
            return;
        }
        left.AddRange(right);
        _operands.Push(left);
    }
}
