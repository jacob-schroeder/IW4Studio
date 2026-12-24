using IW4.Game.Assets.Menu;
using IW4.Game.Pointers;

namespace IW4.Studio.Documents.MenuEditing.Behavior.Expressions;

/// <summary>
/// Immutable authoring wrapper for one Statement. Imported statements retain a
/// source reference for lossless emission. Newly authored expressions
/// rebuild the token stream with canonical zero operator tails.
/// </summary>
public sealed class BehaviorExpressionStatement
{
    private readonly IReadOnlyList<BehaviorExpressionDiagnostic> _diagnostics;

    public BehaviorExpressionStatement(
        BehaviorExpression expression,
        BehaviorExpressionSupport? support = null)
        : this(expression, support ?? BehaviorExpressionSupport.Empty, null, [])
    {
    }

    internal BehaviorExpressionStatement(
        BehaviorExpression expression,
        BehaviorExpressionSupport support,
        Statement? source,
        IEnumerable<BehaviorExpressionDiagnostic> diagnostics)
    {
        Expression = expression ?? throw new ArgumentNullException(nameof(expression));
        Support = support ?? throw new ArgumentNullException(nameof(support));
        Source = source;
        _diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    public BehaviorExpression Expression { get; }
    public BehaviorExpressionSupport Support { get; }
    public IReadOnlyList<BehaviorExpressionDiagnostic> Diagnostics => _diagnostics;
    internal Statement? Source { get; }
}

public sealed class BehaviorExpressionImportResult
{
    private readonly IReadOnlyList<BehaviorExpressionDiagnostic> _diagnostics;

    internal BehaviorExpressionImportResult(
        BehaviorExpressionStatement statement,
        IEnumerable<BehaviorExpressionDiagnostic> diagnostics)
    {
        Statement = statement;
        _diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    public BehaviorExpressionStatement Statement { get; }
    public IReadOnlyList<BehaviorExpressionDiagnostic> Diagnostics => _diagnostics;
    public bool HasErrors => _diagnostics.Any(value => value.Severity == BehaviorExpressionDiagnosticSeverity.Error);
}

/// <summary>
/// Imports native Statements into a semantic tree and lowers semantic trees
/// back to Statements. Desktop consumes only the semantic wrapper/results.
/// </summary>
public static class BehaviorExpressionStatementCodec
{
    public static BehaviorExpressionImportResult Import(
        Statement statement,
        ExpressionSupportingData? fallbackSupportingData = null,
        BehaviorExpressionCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var diagnostics = new List<BehaviorExpressionDiagnostic>();
        BehaviorExpressionSupport support = BehaviorExpressionSupport.Import(
            statement.SupportingDataValue ?? fallbackSupportingData);
        var compiler = new StatementImporter(
            statement.LoadedEntries,
            support,
            catalog ?? BehaviorExpressionCatalog.Default,
            diagnostics);
        BehaviorExpression expression = compiler.Compile();
        if (statement.NumEntries != statement.LoadedEntries.Count)
        {
            diagnostics.Add(new(
                BehaviorExpressionDiagnosticCode.InvalidStatementShape,
                BehaviorExpressionDiagnosticSeverity.Warning,
                $"Statement declares {statement.NumEntries} entries but loaded {statement.LoadedEntries.Count}."));
        }
        var result = new BehaviorExpressionStatement(
            expression,
            support,
            statement,
            diagnostics);
        return new BehaviorExpressionImportResult(result, diagnostics);
    }

    public static BehaviorExpressionResult<Statement> Lower(
        BehaviorExpressionStatement statement,
        BehaviorExpressionCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(statement);
        if (statement.Source is { } source)
            return new(source, statement.Diagnostics);

        var diagnostics = new List<BehaviorExpressionDiagnostic>(statement.Diagnostics);
        BehaviorExpressionValidation.Validate(statement.Expression, statement.Support, catalog ?? BehaviorExpressionCatalog.Default, diagnostics);
        if (diagnostics.Any(value => value.Severity == BehaviorExpressionDiagnosticSeverity.Error))
            return new(null, diagnostics);

        var entries = new List<ExpressionEntry>();
        new StatementLowerer(statement.Support, diagnostics).Append(statement.Expression, entries);
        if (diagnostics.Any(value => value.Severity == BehaviorExpressionDiagnosticSeverity.Error))
            return new(null, diagnostics);

        return new(new Statement
        {
            NumEntries = entries.Count,
            Entries = entries.Count == 0
                ? default
                : new XPointer<ExpressionEntry[]>(-1),
            LoadedEntries = entries.ToArray(),
            SupportingData = statement.Support.Source is null
                ? default
                : new XPointer<ExpressionSupportingData>(-1),
            SupportingDataValue = statement.Support.Source,
            LastExecuteTime = 0,
            LastResult = new Operand
            {
                DataType = ExpDataType.VAL_INT,
                Value = new IntOperandValue(0)
            }
        }, diagnostics);
    }

    private sealed class StatementImporter(
        IReadOnlyList<ExpressionEntry> entries,
        BehaviorExpressionSupport support,
        BehaviorExpressionCatalog catalog,
        List<BehaviorExpressionDiagnostic> diagnostics) : MenuExpressionReducer<BehaviorExpression>(entries)
    {
        protected override string? OperatorError(ExpressionEntry entry, int index) =>
            entry.IsOperator && BehaviorExpressionNativeGrammar.IsKnownOperation(entry.Operation) &&
            catalog.TryGet(entry.Operation, out _)
                ? null
                : $"Expression entry {index} has an unknown representation or opcode {entry.OperationCode}.";

        protected override BehaviorExpression InvalidResult(int listCount, int valueCount) =>
            Invalid("The statement did not reduce to one expression.");

        protected override bool TryCompileOperand(ExpressionEntry entry, out BehaviorExpression operand)
        {
            operand = entry.Operand.DataType switch
            {
                ExpDataType.VAL_INT when entry.Operand.Value is IntOperandValue value =>
                    new BehaviorIntegerExpression(value.Value),
                ExpDataType.VAL_FLOAT when entry.Operand.Value is FloatOperandValue value =>
                    new BehaviorFloatExpression(value.Value),
                ExpDataType.VAL_STRING => new BehaviorStringExpression(entry.StringValue ?? string.Empty),
                ExpDataType.VAL_FUNCTION when entry.FunctionStatement is { } statement &&
                    support.TryGetReusableExpression(statement, out var id) =>
                    new BehaviorReusableExpressionReferenceExpression(id),
                ExpDataType.VAL_FUNCTION =>
                    Invalid("A VAL_FUNCTION operand does not resolve to a reusable expression in the support table."),
                _ => Invalid($"Unsupported operand discriminator '{entry.Operand.DataType}'.")
            };
            return operand is not BehaviorOpaqueExpression;
        }

        protected override BehaviorExpression Unary(OperationEnum operation, BehaviorExpression operand) =>
            new BehaviorUnaryExpression(operation, operand);

        protected override BehaviorExpression Binary(
            OperationEnum operation, BehaviorExpression left, BehaviorExpression right) =>
            new BehaviorBinaryExpression(operation, left, right);

        protected override string UnsupportedOperator(OperationEnum operation) =>
            operation == OperationEnum.OP_NOOP
                ? "The expression contains OP_NOOP."
                : $"Unsupported expression operation '{operation}'.";

        protected override void CompileFunction(OperationEnum operation, BehaviorExpression[] arguments)
        {
            if (BehaviorExpressionCatalog.IsStaticDvar(operation))
            {
                if (arguments.Length != 1 || arguments[0] is not BehaviorIntegerExpression index ||
                    !support.TryGetStaticDvar(index.Value, out BehaviorStaticDvarReference dvar))
                {
                    Fail($"Static dvar function '{operation}' has no valid support-table index.");
                    return;
                }
                PushSingle(new BehaviorStaticDvarExpression(operation, dvar));
                return;
            }
            PushSingle(new BehaviorCallExpression(operation, arguments));
        }

        protected override BehaviorOpaqueExpression Invalid(string message)
        {
            diagnostics.Add(new(
                BehaviorExpressionDiagnosticCode.UnsupportedRawStatement,
                BehaviorExpressionDiagnosticSeverity.Warning,
                message));
            return new BehaviorOpaqueExpression(message);
        }
    }

    private sealed class StatementLowerer(
        BehaviorExpressionSupport support,
        List<BehaviorExpressionDiagnostic> diagnostics)
    {
        private readonly BehaviorExpressionSupport _support = support;
        private readonly List<BehaviorExpressionDiagnostic> _diagnostics = diagnostics;

        public void Append(BehaviorExpression expression, List<ExpressionEntry> entries)
        {
            switch (expression)
            {
                case BehaviorIntegerExpression value:
                    entries.Add(Operand(new Operand { DataType = ExpDataType.VAL_INT, Value = new IntOperandValue(value.Value) }));
                    return;
                case BehaviorFloatExpression value:
                    entries.Add(Operand(new Operand { DataType = ExpDataType.VAL_FLOAT, Value = new FloatOperandValue(value.Value, BitConverter.SingleToInt32Bits(value.Value)) }));
                    return;
                case BehaviorStringExpression value:
                    entries.Add(new ExpressionEntry
                    {
                        Kind = ExpressionEntryKind.Operand,
                        Operand = new Operand { DataType = ExpDataType.VAL_STRING, Value = new StringOperandValue(default) },
                        StringValue = value.Value
                    });
                    return;
                case BehaviorReusableExpressionReferenceExpression value:
                    AppendReusableExpression(value, entries);
                    return;
                case BehaviorStaticDvarExpression value:
                    entries.Add(Operator(value.Operation));
                    entries.Add(Operand(new Operand { DataType = ExpDataType.VAL_INT, Value = new IntOperandValue(value.Dvar.Index) }));
                    entries.Add(Operator(OperationEnum.OP_RIGHTPAREN));
                    return;
                case BehaviorUnaryExpression value:
                    entries.Add(Operator(OperationEnum.OP_LEFTPAREN));
                    entries.Add(Operator(value.Operation));
                    Append(value.Operand, entries);
                    entries.Add(Operator(OperationEnum.OP_RIGHTPAREN));
                    return;
                case BehaviorBinaryExpression value:
                    entries.Add(Operator(OperationEnum.OP_LEFTPAREN));
                    Append(value.Left, entries);
                    entries.Add(Operator(value.Operation));
                    Append(value.Right, entries);
                    entries.Add(Operator(OperationEnum.OP_RIGHTPAREN));
                    return;
                case BehaviorCallExpression value:
                    entries.Add(Operator(value.Operation));
                    for (int index = 0; index < value.Arguments.Count; index++)
                    {
                        Append(value.Arguments[index], entries);
                        if (index + 1 < value.Arguments.Count)
                            entries.Add(Operator(OperationEnum.OP_COMMA));
                    }
                    entries.Add(Operator(OperationEnum.OP_RIGHTPAREN));
                    return;
                case BehaviorOpaqueExpression value:
                    Error(BehaviorExpressionDiagnosticCode.UnsupportedOpaqueExpression, value.Reason);
                    return;
                default:
                    Error(BehaviorExpressionDiagnosticCode.UnsupportedOpaqueExpression, "Unknown semantic expression node.");
                    return;
            }
        }

        private void AppendReusableExpression(
            BehaviorReusableExpressionReferenceExpression value,
            List<ExpressionEntry> entries)
        {
            if (!_support.TryResolveReusableExpression(value.ReferenceId, out Statement? statement) || statement is null)
            {
                Error(BehaviorExpressionDiagnosticCode.InvalidReusableExpressionReference, $"Reusable expression {value.ReferenceId} cannot be resolved.");
                return;
            }
            entries.Add(new ExpressionEntry
            {
                Kind = ExpressionEntryKind.Operand,
                Operand = new Operand { DataType = ExpDataType.VAL_FUNCTION, Value = new FunctionOperandValue(default) },
                FunctionStatement = statement
            });
        }

        private void Error(BehaviorExpressionDiagnosticCode code, string message) =>
            _diagnostics.Add(new(code, BehaviorExpressionDiagnosticSeverity.Error, message));

        private static ExpressionEntry Operator(OperationEnum operation) => new()
        {
            Kind = ExpressionEntryKind.Operator,
            OperationCode = (int)operation,
            // New/rebuilt operators have no trustworthy imported tail. Imported
            // statements bypass this lowerer while untouched, preserving tails.
            OperatorTail = 0
        };

        private static ExpressionEntry Operand(Operand operand) => new()
        {
            Kind = ExpressionEntryKind.Operand,
            Operand = operand
        };
    }
}

/// <summary>Validation shared by formula and lowering callers.</summary>
public static class BehaviorExpressionValidation
{
    public static void Validate(
        BehaviorExpression expression,
        BehaviorExpressionSupport support,
        BehaviorExpressionCatalog catalog,
        ICollection<BehaviorExpressionDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(support);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(diagnostics);
        Visit(expression, support, catalog, diagnostics, depth: 0);
    }

    public static bool ContainsOpaque(BehaviorExpression expression) => expression switch
    {
        BehaviorOpaqueExpression => true,
        BehaviorUnaryExpression value => ContainsOpaque(value.Operand),
        BehaviorBinaryExpression value => ContainsOpaque(value.Left) || ContainsOpaque(value.Right),
        BehaviorCallExpression value => value.Arguments.Any(ContainsOpaque),
        _ => false
    };

    private static void Visit(
        BehaviorExpression expression,
        BehaviorExpressionSupport support,
        BehaviorExpressionCatalog catalog,
        ICollection<BehaviorExpressionDiagnostic> diagnostics,
        int depth)
    {
        if (depth >= BehaviorExpressionNativeGrammar.MaximumStackDepth)
        {
            diagnostics.Add(new(BehaviorExpressionDiagnosticCode.InvalidStatementShape, BehaviorExpressionDiagnosticSeverity.Error, "The expression exceeds the engine's 60-level stack limit."));
            return;
        }
        switch (expression)
        {
            case BehaviorOpaqueExpression value:
                diagnostics.Add(new(BehaviorExpressionDiagnosticCode.UnsupportedOpaqueExpression, BehaviorExpressionDiagnosticSeverity.Error, value.Reason));
                return;
            case BehaviorReusableExpressionReferenceExpression value when !support.Contains(value.ReferenceId):
                diagnostics.Add(new(BehaviorExpressionDiagnosticCode.InvalidReusableExpressionReference, BehaviorExpressionDiagnosticSeverity.Error, $"Reusable expression {value.ReferenceId} is not in the support table."));
                return;
            case BehaviorStaticDvarExpression value:
                if (!BehaviorExpressionCatalog.IsStaticDvar(value.Operation) ||
                    !support.TryGetStaticDvar(
                        value.Dvar.Index,
                        out BehaviorStaticDvarReference resolved) ||
                    resolved != value.Dvar)
                    diagnostics.Add(new(BehaviorExpressionDiagnosticCode.InvalidStaticDvarReference, BehaviorExpressionDiagnosticSeverity.Error, "The static-dvar reference is invalid for this support table."));
                return;
            case BehaviorUnaryExpression value:
                // Native OP_SUBTRACT is context-sensitive: it is binary when
                // a left operand is present and unary negation otherwise.
                if (value.Operation != OperationEnum.OP_SUBTRACT)
                {
                    RequireCategory(
                        value.Operation,
                        BehaviorExpressionOperationCategory.Unary,
                        catalog,
                        diagnostics);
                }
                Visit(value.Operand, support, catalog, diagnostics, depth + 1);
                return;
            case BehaviorBinaryExpression value:
                RequireCategory(value.Operation, BehaviorExpressionOperationCategory.Binary, catalog, diagnostics);
                Visit(value.Left, support, catalog, diagnostics, depth + 1);
                Visit(value.Right, support, catalog, diagnostics, depth + 1);
                return;
            case BehaviorCallExpression value:
                if (!BehaviorExpressionNativeGrammar.IsKnownOperation(value.Operation) ||
                    !catalog.TryGet(value.Operation, out BehaviorExpressionOperationMetadata metadata) ||
                    metadata.Category != BehaviorExpressionOperationCategory.Function)
                    diagnostics.Add(new(BehaviorExpressionDiagnosticCode.UnknownOperation, BehaviorExpressionDiagnosticSeverity.Error, $"'{value.Operation}' is not a callable expression operation."));
                else if (value.Arguments.Count > BehaviorExpressionNativeGrammar.MaximumFunctionArguments || !metadata.SupportsArgumentCount(value.Arguments.Count))
                    diagnostics.Add(new(BehaviorExpressionDiagnosticCode.InvalidArity, BehaviorExpressionDiagnosticSeverity.Error, $"'{metadata.FormulaName}' does not support {value.Arguments.Count} argument(s)."));
                foreach (BehaviorExpression argument in value.Arguments)
                    Visit(argument, support, catalog, diagnostics, depth + 1);
                return;
        }
    }

    private static void RequireCategory(
        OperationEnum operation,
        BehaviorExpressionOperationCategory category,
        BehaviorExpressionCatalog catalog,
        ICollection<BehaviorExpressionDiagnostic> diagnostics)
    {
        if (!catalog.TryGet(operation, out BehaviorExpressionOperationMetadata metadata) || metadata.Category != category)
            diagnostics.Add(new(BehaviorExpressionDiagnosticCode.UnknownOperation, BehaviorExpressionDiagnosticSeverity.Error, $"'{operation}' cannot be used as a {category.ToString().ToLowerInvariant()} operation."));
    }
}
