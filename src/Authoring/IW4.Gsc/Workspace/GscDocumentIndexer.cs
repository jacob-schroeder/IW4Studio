using IW4.Gsc.Analysis;
using IW4.Gsc.BuiltIns;
using IW4.Gsc.Semantics;
using IW4.Gsc.Syntax;

namespace IW4.Gsc.Workspace;

/// <summary>Projects one exact syntax/binding result into immutable workspace facts.</summary>
internal static class GscDocumentIndexer
{
    internal static GscWorkspaceSourceDocument Build(
        GscDocumentSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        GscAnalysisResult analysis = new GscAnalyzer().Analyze(
            snapshot.Source,
            cancellationToken);
        if (analysis.SemanticModel is not { } model)
        {
            return new GscWorkspaceSourceDocument(
                snapshot,
                analysis,
                [],
                [],
                [],
                [],
                [],
                [],
                false,
                []);
        }

        var definitions = new List<GscSymbolDefinition>();
        var references = new List<GscSymbolReference>();
        var functions = new List<GscFunctionDefinition>();
        var definitionBySymbol = new Dictionary<GscSymbol, GscSymbolDefinition>();
        var parameterDefinitionBySpan = new Dictionary<GscTextSpan, GscSymbolDefinition>();

        foreach (GscSymbol define in model.Defines.Values)
            AddDefinition(define, containingFunction: null, parameterOrdinal: null);

        foreach (GscBoundFunction function in model.Functions)
        {
            GscSymbolDefinition functionDefinition = AddDefinition(
                function.Symbol,
                containingFunction: null,
                parameterOrdinal: null);
            var parameters = new List<GscSymbolDefinition>();
            GscSyntaxTokenElement[] parameterTokens = GscSemanticSyntax
                .EnumerateParameters(GscSemanticSyntax.Node(function.Syntax.Children[2]))
                .ToArray();
            if (parameterTokens.Length != function.Parameters.Count)
            {
                throw new InvalidOperationException(
                    "The bound parameter list does not match the recovered syntax tree.");
            }

            for (int ordinal = 0; ordinal < function.Parameters.Count; ordinal++)
            {
                GscSymbol parameter = function.Parameters[ordinal];
                GscTextSpan declarationSpan = parameterTokens[ordinal].Token.Span;
                GscSymbolDefinition definition;
                if (!definitionBySymbol.TryGetValue(parameter, out definition!))
                {
                    definition = AddDefinition(
                        parameter,
                        functionDefinition.Id,
                        ordinal);
                }
                else if (definition.Location.Span != declarationSpan)
                {
                    definition = CreateParameterOccurrence(
                        parameter,
                        functionDefinition.Id,
                        ordinal,
                        declarationSpan);
                }

                parameterDefinitionBySpan.Add(declarationSpan, definition);
                parameters.Add(definition);
            }

            foreach (GscSymbol variable in function.Variables.Values)
            {
                _ = AddDefinition(
                    variable,
                    functionDefinition.Id,
                    parameterOrdinal: null);
            }

            int signatureStart = function.Syntax.Children[0].Span.Start;
            int signatureEnd = function.Syntax.Children[3].Span.End;
            string declarationSignature = snapshot.Source.Text.Substring(
                signatureStart,
                signatureEnd - signatureStart);
            functions.Add(new GscFunctionDefinition(
                functionDefinition,
                parameters,
                declarationSignature,
                function.DeveloperOnly));
        }

        foreach (GscBoundReference reference in model.References)
        {
            if (reference.Symbol.Kind == GscSymbolKind.Function &&
                reference.Kind != GscBoundReferenceKind.Declaration)
            {
                continue;
            }

            GscSymbolDefinition target =
                reference.Kind == GscBoundReferenceKind.Declaration &&
                reference.Symbol.Kind == GscSymbolKind.Parameter &&
                parameterDefinitionBySpan.TryGetValue(reference.Span, out var parameter)
                    ? parameter
                    : definitionBySymbol[reference.Symbol];
            references.Add(new GscSymbolReference(
                new GscSourceLocation(snapshot.Path, reference.Span),
                reference.Symbol.Name,
                ReadSource(reference.Span),
                ConvertReferenceKind(reference.Kind),
                [target.Id]));
        }

        return new GscWorkspaceSourceDocument(
            snapshot,
            new GscAnalysisResult(analysis),
            definitions,
            references,
            ExtractIncludes(snapshot, model.SyntaxTree).ToArray(),
            functions,
            ExtractObservedFields(
                    snapshot,
                    model,
                    definitionBySymbol,
                    cancellationToken)
                .ToArray(),
            ExtractFunctionReferences(snapshot, model.SyntaxTree).ToArray(),
            true,
            GscWorkspaceResolver.FindAnimationReferences(
                snapshot.Source, model, cancellationToken).ToArray());

        GscSymbolDefinition AddDefinition(
            GscSymbol symbol,
            GscSymbolId? containingFunction,
            int? parameterOrdinal)
        {
            if (definitionBySymbol.TryGetValue(symbol, out GscSymbolDefinition? existing))
                return existing;

            var location = new GscSourceLocation(snapshot.Path, symbol.DeclarationSpan);
            var id = new GscSymbolId(location, symbol.Kind);
            var definition = new GscSymbolDefinition(
                id,
                symbol.Name,
                ReadSource(symbol.DeclarationSpan),
                containingFunction,
                parameterOrdinal);
            definitionBySymbol.Add(symbol, definition);
            definitions.Add(definition);
            return definition;
        }

        GscSymbolDefinition CreateParameterOccurrence(
            GscSymbol symbol,
            GscSymbolId containingFunction,
            int parameterOrdinal,
            GscTextSpan declarationSpan)
        {
            var location = new GscSourceLocation(snapshot.Path, declarationSpan);
            var id = new GscSymbolId(location, GscSymbolKind.Parameter);
            var definition = new GscSymbolDefinition(
                id,
                symbol.Name,
                ReadSource(declarationSpan),
                containingFunction,
                parameterOrdinal);
            definitions.Add(definition);
            return definition;
        }

        string ReadSource(GscTextSpan span) => snapshot.Source.Text.Substring(
            span.Start,
            span.Length);
    }

    private static IEnumerable<GscObservedField> ExtractObservedFields(
        GscDocumentSnapshot snapshot,
        GscSemanticModel model,
        IReadOnlyDictionary<GscSymbol, GscSymbolDefinition> definitions,
        CancellationToken cancellationToken)
    {
        foreach (GscSyntaxNode node in DescendantNodes(model.SyntaxTree.Root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.Production != GscProduction.FieldLValue)
                continue;

            GscSyntaxElement receiverElement = node.Children[0];
            GscSyntaxTokenElement fieldToken = GscSemanticSyntax.Token(
                node.Children[2]);
            string sourceName = GscSemanticSyntax.Text(
                snapshot.Source,
                fieldToken);

            string receiverSource = snapshot.Source.GetText(receiverElement.Span);
            GscSymbolId? binding = TryGetReceiverBinding(
                receiverElement,
                model,
                definitions);
            yield return new GscObservedField(
                new GscSourceLocation(snapshot.Path, fieldToken.Token.Span),
                sourceName.ToLowerInvariant(),
                sourceName,
                new GscObservedReceiver(receiverSource, binding));
        }
    }

    private static GscSymbolId? TryGetReceiverBinding(
        GscSyntaxElement receiver,
        GscSemanticModel model,
        IReadOnlyDictionary<GscSymbol, GscSymbolDefinition> definitions)
    {
        if (!TryGetReceiverRootToken(receiver, out GscSyntaxTokenElement root) ||
            !model.TryGetReference(root, out GscBoundReference reference) ||
            !definitions.TryGetValue(
                reference.Symbol,
                out GscSymbolDefinition? definition) ||
            definition.Kind is not (
                GscSymbolKind.Local or
                GscSymbolKind.Parameter))
        {
            return null;
        }

        return definition.Id;
    }

    private static bool TryGetReceiverRootToken(
        GscSyntaxElement element,
        out GscSyntaxTokenElement token)
    {
        if (element is not GscSyntaxNode node)
        {
            token = null!;
            return false;
        }

        if (node.Production == GscProduction.LocalLValue)
        {
            token = GscSemanticSyntax.Token(node.Children[0]);
            return true;
        }

        if (node.Production is GscProduction.FieldLValue or
            GscProduction.IndexLValue or
            GscProduction.PrimaryLValueExpression)
        {
            return TryGetReceiverRootToken(node.Children[0], out token);
        }

        if (node.Production == GscProduction.ParenthesizedExpressionList)
        {
            GscSyntaxNode optional = GscSemanticSyntax.Node(node.Children[1]);
            if (optional.Production ==
                GscProduction.OptionalExpressionListPresent)
            {
                GscSyntaxNode[] expressions = GscSemanticSyntax
                    .EnumerateExpressions(
                        GscSemanticSyntax.Node(optional.Children[0]))
                    .Take(2)
                    .ToArray();
                if (expressions.Length == 1)
                    return TryGetReceiverRootToken(expressions[0], out token);
            }
        }

        if (node.Children.Count == 1)
            return TryGetReceiverRootToken(node.Children[0], out token);

        token = null!;
        return false;
    }

    private static IEnumerable<GscIncludeReference> ExtractIncludes(
        GscDocumentSnapshot snapshot,
        GscSyntaxTree tree)
    {
        GscSyntaxNode includeList = GscSemanticSyntax.Node(tree.Root.Children[1]);
        foreach (GscSyntaxNode include in GscSemanticSyntax.EnumerateIncludes(includeList))
        {
            GscSyntaxNode path = GscSemanticSyntax.Node(include.Children[1]);
            GscSyntaxTokenElement token = GscSemanticSyntax.Token(path.Children[0]);
            string text = GscSemanticSyntax.Text(snapshot.Source, token);
            yield return new GscIncludeReference(
                new GscSourceLocation(snapshot.Path, token.Token.Span),
                snapshot.Path.ResolveReference(text));
        }
    }

    private static IEnumerable<GscPendingFunctionReference> ExtractFunctionReferences(
        GscDocumentSnapshot snapshot,
        GscSyntaxTree tree)
    {
        bool developer = false;
        var items = GscSemanticSyntax.Node(tree.Root.Children[2]);
        foreach (GscSyntaxNode item in GscSemanticSyntax.EnumerateTopLevelItems(items))
        {
            if (item.Production == GscProduction.DeveloperSectionOpen)
                developer = true;
            else if (item.Production == GscProduction.DeveloperSectionClose)
                developer = false;
            else
            {
                foreach (GscPendingFunctionReference reference in Traverse(item, developer))
                    yield return reference;
            }
        }

        IEnumerable<GscPendingFunctionReference> Traverse(
            GscSyntaxNode start,
            bool initialDeveloper)
        {
            var pending = new Stack<(
                GscSyntaxNode Node,
                bool Developer,
                Iw4GscBuiltInKind? NativeKind)>();
            pending.Push((start, initialDeveloper, null));

            while (pending.Count != 0)
            {
                (GscSyntaxNode node, bool nodeDeveloper, Iw4GscBuiltInKind? nodeNativeKind) = pending.Pop();
                if (node.Production == GscProduction.DeveloperBlockStatement)
                    nodeDeveloper = true;
                if (Iw4GscBuiltInCatalog.ResolveCall(snapshot.Source, node) is { DeveloperOnly: true })
                    nodeDeveloper = true;
                if (node.Production is GscProduction.CallExpression or GscProduction.MethodCallExpression)
                {
                    nodeNativeKind = node.Production == GscProduction.CallExpression
                        ? Iw4GscBuiltInKind.Function
                        : Iw4GscBuiltInKind.Method;
                }
                if (node.Production is GscProduction.CallKindThread or
                    GscProduction.CallKindChildThread or
                    GscProduction.CallKindCallPointer)
                {
                    nodeNativeKind = null;
                }
                if (node.Production is GscProduction.FunctionReferenceLocal or
                    GscProduction.FunctionReferenceQualified)
                {
                    nodeNativeKind = Iw4GscBuiltInKind.Function;
                }

                if (node.Production is GscProduction.NamedFunctionLocal or
                    GscProduction.NamedFunctionQualified or
                    GscProduction.FunctionReferenceLocal or
                    GscProduction.FunctionReferenceQualified)
                {
                    GscSyntaxTokenElement nameToken;
                    GscScriptPath? target = null;
                    GscWorkspaceReferenceKind kind;
                    switch (node.Production)
                    {
                        case GscProduction.NamedFunctionLocal:
                            nameToken = GscSemanticSyntax.Token(node.Children[0]);
                            kind = GscWorkspaceReferenceKind.Call;
                            break;

                        case GscProduction.NamedFunctionQualified:
                            target = ResolveQualifiedTarget(snapshot, node.Children[0]);
                            nameToken = GscSemanticSyntax.Token(node.Children[2]);
                            kind = GscWorkspaceReferenceKind.Call;
                            break;

                        case GscProduction.FunctionReferenceLocal:
                            nameToken = GscSemanticSyntax.Token(node.Children[1]);
                            kind = GscWorkspaceReferenceKind.FunctionReference;
                            break;

                        case GscProduction.FunctionReferenceQualified:
                            target = ResolveQualifiedTarget(snapshot, node.Children[0]);
                            nameToken = GscSemanticSyntax.Token(node.Children[2]);
                            kind = GscWorkspaceReferenceKind.FunctionReference;
                            break;

                        default:
                            throw new InvalidOperationException("Expected a named function.");
                    }

                    string sourceName = GscSemanticSyntax.Text(snapshot.Source, nameToken);
                    IReadOnlyList<Iw4GscBuiltInDefinition> builtIns = [];
                    if (target is null && nodeNativeKind is { } expectedKind)
                    {
                        builtIns = Iw4GscBuiltInCatalog.Multiplayer.FindCallablesByName(sourceName);
                        if (kind == GscWorkspaceReferenceKind.Call && builtIns.Any(definition => definition.Kind != expectedKind))
                            builtIns = Array.AsReadOnly(builtIns
                                .Where(definition => definition.Kind == expectedKind).ToArray());
                    }
                    yield return new GscPendingFunctionReference(
                        new GscSourceLocation(snapshot.Path, nameToken.Token.Span),
                        GscSemanticSyntax.IdentifierText(snapshot.Source, nameToken),
                        sourceName,
                        kind,
                        target,
                        builtIns,
                        nodeDeveloper);
                }

                for (int index = node.Children.Count - 1; index >= 0; index--)
                {
                    if (node.Children[index] is GscSyntaxNode child)
                        pending.Push((child, nodeDeveloper, nodeNativeKind));
                }
            }
        }
    }

    private static GscScriptPath ResolveQualifiedTarget(
        GscDocumentSnapshot snapshot,
        GscSyntaxElement pathElement)
    {
        GscSyntaxNode path = GscSemanticSyntax.Node(pathElement);
        GscSyntaxTokenElement token = GscSemanticSyntax.Token(path.Children[0]);
        return snapshot.Path.ResolveReference(GscSemanticSyntax.Text(snapshot.Source, token));
    }

    private static IEnumerable<GscSyntaxNode> DescendantNodes(GscSyntaxElement element)
    {
        if (element is not GscSyntaxNode node)
            yield break;

        yield return node;
        foreach (GscSyntaxElement child in node.Children)
        {
            foreach (GscSyntaxNode descendant in DescendantNodes(child))
                yield return descendant;
        }
    }

    private static GscWorkspaceReferenceKind ConvertReferenceKind(
        GscBoundReferenceKind kind) => kind switch
    {
        GscBoundReferenceKind.Declaration => GscWorkspaceReferenceKind.Declaration,
        GscBoundReferenceKind.Read => GscWorkspaceReferenceKind.Read,
        GscBoundReferenceKind.Write => GscWorkspaceReferenceKind.Write,
        GscBoundReferenceKind.ReadWrite => GscWorkspaceReferenceKind.ReadWrite,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
