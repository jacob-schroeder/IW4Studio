using IW4.Gsc.Analysis;
using IW4.Gsc.BuiltIns;
using IW4.Gsc.Syntax;

namespace IW4.Gsc.Workspace;

internal sealed record GscWorkspaceSourceDocument(
    GscDocumentSnapshot Snapshot,
    GscAnalysisResult Analysis,
    IReadOnlyList<GscSymbolDefinition> Definitions,
    IReadOnlyList<GscSymbolReference> References,
    IReadOnlyList<GscIncludeReference> Includes,
    IReadOnlyList<GscFunctionDefinition> Functions,
    IReadOnlyList<GscObservedField> ObservedFields,
    IReadOnlyList<GscPendingFunctionReference> FunctionReferences,
    bool HasSemanticModel,
    IReadOnlyList<(string Tree, string? Name, GscTextSpan Span)> AnimationReferences);

internal sealed record GscPendingFunctionReference(
    GscSourceLocation Location,
    string Name,
    string SourceName,
    GscWorkspaceReferenceKind Kind,
    GscScriptPath? QualifiedTarget,
    IReadOnlyList<Iw4GscBuiltInDefinition> BuiltInTargets,
    bool Developer);
