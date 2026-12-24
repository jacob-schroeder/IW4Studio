using IW4.Gsc.Semantics;
using IW4.Gsc.Syntax;

namespace IW4.Gsc.Analysis;

/// <summary>The combined lexical, syntactic, and semantic result for one source snapshot.</summary>
public sealed class GscAnalysisResult
{
    private readonly IReadOnlyList<GscToken> _tokens;
    private readonly IReadOnlyList<GscDiagnostic> _diagnostics;

    public GscAnalysisResult(
        IEnumerable<GscToken> tokens,
        IEnumerable<GscDiagnostic> diagnostics)
        : this(tokens, diagnostics, semanticModel: null)
    {
    }

    internal GscAnalysisResult(
        IEnumerable<GscToken> tokens,
        IEnumerable<GscDiagnostic> diagnostics,
        GscSemanticModel? semanticModel)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(diagnostics);

        _tokens = Array.AsReadOnly(tokens.ToArray());
        _diagnostics = CopyDiagnostics(diagnostics);
        SemanticModel = semanticModel;
    }

    // Workspace projections can share the immutable token stream without retaining the syntax tree.
    internal GscAnalysisResult(GscAnalysisResult source, IEnumerable<GscDiagnostic>? diagnostics = null)
    {
        _tokens = source._tokens;
        _diagnostics = diagnostics is null ? source._diagnostics : CopyDiagnostics(diagnostics);
    }

    private static IReadOnlyList<GscDiagnostic> CopyDiagnostics(IEnumerable<GscDiagnostic> diagnostics)
    {
        GscDiagnostic[] copiedDiagnostics = diagnostics.ToArray();
        if (copiedDiagnostics.Any(diagnostic => diagnostic is null))
        {
            throw new ArgumentException(
                "An analysis result cannot contain a null diagnostic.",
                nameof(diagnostics));
        }

        return Array.AsReadOnly(copiedDiagnostics);
    }

    public IReadOnlyList<GscToken> Tokens => _tokens;

    public IReadOnlyList<GscDiagnostic> Diagnostics => _diagnostics;

    public bool IsValid => !_diagnostics.Any(
        diagnostic => diagnostic.Severity == GscDiagnosticSeverity.Error);

    internal GscSemanticModel? SemanticModel { get; }
}
