using System.Collections.ObjectModel;
using IW4.Gsc.Analysis;
using IW4.Gsc.Syntax;

namespace IW4.Gsc.Workspace;

/// <summary>
/// Immutable semantic index over a complete set of host-supplied script
/// snapshots. It has no dependency on asset pools, zones, or editor state.
/// </summary>
public sealed class GscWorkspaceIndex
{
    private readonly IReadOnlyDictionary<GscScriptPath, GscWorkspaceSourceDocument> _sources;
    private readonly IReadOnlyDictionary<GscScriptPath, GscIndexedDocument> _documentsByPath;
    private readonly IReadOnlyDictionary<GscSymbolId, GscSymbolDefinition> _definitionsById;
    private readonly IReadOnlyList<GscIndexedDocument> _documents;
    private readonly IReadOnlyList<GscFunctionDefinition> _functions;
    private readonly IReadOnlyDictionary<string, GscSourceText> _animationTrees;

    private GscWorkspaceIndex(
        IReadOnlyDictionary<GscScriptPath, GscWorkspaceSourceDocument> sources,
        IReadOnlyDictionary<string, GscSourceText> animationTrees,
        CancellationToken cancellationToken)
    {
        _sources = new ReadOnlyDictionary<GscScriptPath, GscWorkspaceSourceDocument>(
            new Dictionary<GscScriptPath, GscWorkspaceSourceDocument>(sources));
        _animationTrees = new ReadOnlyDictionary<string, GscSourceText>(
            new Dictionary<string, GscSourceText>(animationTrees, StringComparer.OrdinalIgnoreCase));

        Dictionary<GscScriptPath, GscIndexedDocument> resolved =
            GscWorkspaceResolver.Resolve(_sources, _animationTrees, cancellationToken);
        _documentsByPath = new ReadOnlyDictionary<GscScriptPath, GscIndexedDocument>(resolved);
        _documents = Array.AsReadOnly(
            resolved.Values
                .OrderBy(document => document.Path.Value, StringComparer.Ordinal)
                .ToArray());
        _functions = Array.AsReadOnly(
            _documents.SelectMany(document => document.Functions)
                .OrderBy(function => function.Location.Path.Value, StringComparer.Ordinal)
                .ThenBy(function => function.Location.Span.Start)
                .ToArray());
        _definitionsById = new ReadOnlyDictionary<GscSymbolId, GscSymbolDefinition>(
            _documents.SelectMany(document => document.Definitions)
                .ToDictionary(definition => definition.Id));
    }

    public IReadOnlyList<GscIndexedDocument> Documents => _documents;

    public IReadOnlyList<GscFunctionDefinition> Functions => _functions;

    public static GscWorkspaceIndex Create(
        IEnumerable<GscDocumentSnapshot> documents,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, GscSourceText>? animationTrees = null)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var sources = new Dictionary<GscScriptPath, GscWorkspaceSourceDocument>();
        foreach (GscDocumentSnapshot document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document is null)
                throw new ArgumentException("A workspace document cannot be null.", nameof(documents));
            if (!sources.TryAdd(
                    document.Path,
                    GscDocumentIndexer.Build(document, cancellationToken)))
            {
                throw new ArgumentException(
                    $"The workspace contains duplicate script path '{document.Path}'.",
                    nameof(documents));
            }
        }

        return new GscWorkspaceIndex(sources, animationTrees ?? new Dictionary<string, GscSourceText>(), cancellationToken);
    }

    /// <summary>
    /// Returns an index in which <paramref name="document"/> adds or
    /// replaces exactly one normalized path. Unchanged documents are not
    /// parsed or bound again.
    /// </summary>
    public GscWorkspaceIndex WithDocument(
        GscDocumentSnapshot document,
        CancellationToken cancellationToken = default) =>
        WithDocuments([document], cancellationToken);

    /// <summary>
    /// Returns an index in which each supplied document adds or replaces
    /// one normalized path. All replacements are indexed before the workspace
    /// is resolved, avoiding one full resolution pass per document.
    /// </summary>
    public GscWorkspaceIndex WithDocuments(
        IEnumerable<GscDocumentSnapshot> documents,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documents);
        cancellationToken.ThrowIfCancellationRequested();

        Dictionary<GscScriptPath, GscWorkspaceSourceDocument>? sources = null;
        foreach (GscDocumentSnapshot document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document is null)
            {
                throw new ArgumentException(
                    "A workspace replacement document cannot be null.",
                    nameof(documents));
            }

            if ((sources ?? _sources).TryGetValue(document.Path, out GscWorkspaceSourceDocument? current) &&
                string.Equals(current.Snapshot.Source.Text, document.Source.Text, StringComparison.Ordinal) &&
                current.Snapshot.Source.Bytes.SequenceEqual(document.Source.Bytes))
            {
                continue;
            }

            sources ??= new(_sources);
            sources[document.Path] = GscDocumentIndexer.Build(document, cancellationToken);
        }

        return sources is null ? this : new GscWorkspaceIndex(sources, _animationTrees, cancellationToken);
    }

    public GscWorkspaceIndex WithAnimationTrees(IReadOnlyDictionary<string, GscSourceText> replacements,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        var trees = new Dictionary<string, GscSourceText>(_animationTrees, StringComparer.OrdinalIgnoreCase);
        foreach (var replacement in replacements) trees[replacement.Key] = replacement.Value;
        return new GscWorkspaceIndex(_sources, trees, cancellationToken);
    }

    public GscAnalysisResult GetAnalysis(GscScriptPath path) =>
        GetDocument(path).Analysis;

    /// <summary>Checks a script and its loaded dependencies, retaining the source of each finding.</summary>
    public IReadOnlyList<(GscScriptPath Path, GscDiagnostic Diagnostic)> GetCompilationDiagnostics(
        GscScriptPath path,
        CancellationToken cancellationToken = default)
    {
        const int precacheLimit = 1024;
        var findings = new List<(GscScriptPath Path, GscDiagnostic Diagnostic)>();
        var loaded = new HashSet<GscScriptPath>();
        var beyondPrecacheLimit = new Queue<GscIndexedDocument>();
        Visit(GetDocument(path), reserved: 0);
        // A failed load has no child reservation. Its indexed sources can still
        // have findings of their own, including when reached only by this route.
        while (beyondPrecacheLimit.TryDequeue(out var remaining))
            Visit(remaining, reserved: null);
        return findings
            .OrderBy(finding => finding.Path != path)
            .ThenBy(finding => finding.Path.Value, StringComparer.Ordinal)
            .ThenBy(finding => finding.Diagnostic.Span.Start)
            .ToArray();

        void Visit(GscIndexedDocument document, int? reserved)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!loaded.Add(document.Path))
                return;

            foreach (GscDiagnostic diagnostic in document.Analysis.Diagnostics)
                findings.Add((document.Path, diagnostic));

            GscWorkspaceSourceDocument source = _sources[document.Path];
            var dependencies = new List<(GscScriptPath Path, GscTextSpan Span, bool Developer)>();
            foreach (GscIncludeReference include in source.Includes)
                dependencies.Add((include.TargetPath, include.Location.Span, false));
            foreach (GscPendingFunctionReference reference in source.FunctionReferences)
            {
                if (reference.QualifiedTarget is { } target)
                    dependencies.Add((target, reference.Location.Span, reference.Developer));
            }

            // Includes and far references each reserve an entry, even repeated paths.
            int? childReserved = reserved + dependencies.Count(dependency => !dependency.Developer);
            if (reserved is int used && dependencies.Count > precacheLimit - used)
            {
                GscTextSpan span = dependencies[precacheLimit - used].Span;
                findings.Add((document.Path, new GscDiagnostic(
                    GscDiagnosticCodes.CompilerCapacityExceeded, GscDiagnosticStage.Semantic,
                    GscDiagnosticSeverity.Error, span, document.Snapshot.Source.GetLinePositionSpan(span),
                    "MAX_PRECACHE_ENTRIES exceeded")));
                childReserved = null;
            }

            foreach (var dependency in dependencies)
            {
                if (dependency.Developer || !_documentsByPath.TryGetValue(dependency.Path, out var child))
                    continue;
                if (childReserved.HasValue)
                    Visit(child, childReserved);
                else
                    beyondPrecacheLimit.Enqueue(child);
            }
        }
    }

    public GscIndexedDocument GetDocument(GscScriptPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _documentsByPath.TryGetValue(path, out GscIndexedDocument? document)
            ? document
            : throw new KeyNotFoundException($"Script '{path}' is not indexed.");
    }

    public IReadOnlyList<GscSymbolDefinition> FindDefinitions(
        GscScriptPath sourcePath,
        int sourceOffset)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceOffset);
        GscIndexedDocument document = GetDocument(sourcePath);
        if (sourceOffset > document.Snapshot.Source.Length)
            throw new ArgumentOutOfRangeException(nameof(sourceOffset));

        GscSymbolReference[] matchingReferences = document.References
            .Where(reference => Contains(reference.Location.Span, sourceOffset))
            .ToArray();
        if (matchingReferences.Length == 0 && sourceOffset > 0)
        {
            matchingReferences = document.References
                .Where(reference => Contains(reference.Location.Span, sourceOffset - 1))
                .ToArray();
        }

        GscSymbolId[] referencedIds = matchingReferences
            .SelectMany(reference => reference.Targets)
            .Distinct()
            .ToArray();
        IEnumerable<GscSymbolDefinition> definitions;
        if (referencedIds.Length != 0)
        {
            definitions = referencedIds.Select(id => _definitionsById[id]);
        }
        else
        {
            GscSymbolDefinition[] matchingDefinitions = document.Definitions
                .Where(definition => Contains(definition.Location.Span, sourceOffset))
                .ToArray();
            if (matchingDefinitions.Length == 0 && sourceOffset > 0)
            {
                matchingDefinitions = document.Definitions
                    .Where(definition => Contains(
                        definition.Location.Span,
                        sourceOffset - 1))
                    .ToArray();
            }
            definitions = matchingDefinitions;
        }

        return Array.AsReadOnly(
            definitions
                .DistinctBy(definition => definition.Id)
                .OrderBy(definition => definition.Location.Path.Value, StringComparer.Ordinal)
                .ThenBy(definition => definition.Location.Span.Start)
                .ToArray());
    }

    public IReadOnlyList<GscSymbolReference> FindUsages(GscSymbolId definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!_definitionsById.ContainsKey(definition))
            return [];

        return Array.AsReadOnly(
            _documents.SelectMany(document => document.References)
                .Where(reference =>
                    reference.Kind != GscWorkspaceReferenceKind.Declaration &&
                    reference.Targets.Contains(definition))
                .OrderBy(reference => reference.Location.Path.Value, StringComparer.Ordinal)
                .ThenBy(reference => reference.Location.Span.Start)
                .ToArray());
    }

    /// <summary>
    /// Searches indexed declarations without parsing a potentially incomplete
    /// editor buffer.
    /// </summary>
    public IReadOnlyList<GscFunctionDefinition> FindFunctions(
        string namePrefix,
        GscScriptPath? targetPath = null)
    {
        ArgumentNullException.ThrowIfNull(namePrefix);
        IEnumerable<GscFunctionDefinition> candidates;
        if (targetPath is null)
        {
            candidates = _functions;
        }
        else if (_documentsByPath.TryGetValue(
                     targetPath,
                     out GscIndexedDocument? targetDocument))
        {
            candidates = targetDocument.Functions;
        }
        else
        {
            return [];
        }

        string canonicalPrefix = namePrefix.ToLowerInvariant();
        return Array.AsReadOnly(
            candidates.Where(function =>
                    function.Name.StartsWith(canonicalPrefix, StringComparison.Ordinal))
                .OrderBy(function => function.Name, StringComparer.Ordinal)
                .ThenBy(function => function.Location.Path.Value, StringComparer.Ordinal)
                .ThenBy(function => function.Location.Span.Start)
                .ToArray());
    }

    /// <summary>
    /// Resolves signatures from the same declarations and direct includes as binding.
    /// </summary>
    public IReadOnlyList<GscFunctionDefinition> FindFunctionSignatures(
        GscScriptPath callingPath,
        string functionName,
        GscScriptPath? qualifiedTarget = null)
    {
        ArgumentNullException.ThrowIfNull(callingPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(functionName);
        GscScriptPath target = qualifiedTarget ?? callingPath;
        if (!_documentsByPath.TryGetValue(target, out GscIndexedDocument? targetDocument))
            return [];

        string canonicalName = functionName.ToLowerInvariant();
        IEnumerable<GscFunctionDefinition> candidates = targetDocument.Functions;
        if (qualifiedTarget is null)
            candidates = candidates.Concat(targetDocument.Includes.Select(include => include.TargetPath).Distinct()
                .Where(_documentsByPath.ContainsKey)
                .SelectMany(path => _documentsByPath[path].Functions));
        return Array.AsReadOnly(
            candidates
                .Where(function => function.Name == canonicalName && !function.DeveloperOnly)
                .OrderBy(function => function.Location.Span.Start)
                .ToArray());
    }

    private static bool Contains(GscTextSpan span, int offset) =>
        span.Length == 0
            ? offset == span.Start
            : offset >= span.Start && offset < span.End;
}
