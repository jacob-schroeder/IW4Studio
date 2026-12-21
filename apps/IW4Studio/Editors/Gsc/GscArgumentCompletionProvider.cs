using IW4.Gsc.BuiltIns;
using IW4.Gsc.Syntax;
using IW4.Gsc.Workspace;
using IW4.Studio.Desktop.Gsc;

namespace IW4.Studio.Desktop.Editors.Gsc;

internal static class GscArgumentCompletionProvider
{
    internal static IReadOnlyList<GscEditorCompletion> GetCompletions(
        GscWorkspaceIndexService workspace,
        GscWorkspaceSnapshot snapshot,
        GscArgumentCompletionContext context,
        CancellationToken cancellationToken)
    {
        Iw4GscBuiltInKind callKind = context.Call.IsMethod
            ? Iw4GscBuiltInKind.Method
            : Iw4GscBuiltInKind.Function;
        var kinds = Iw4GscBuiltInCatalog.Multiplayer.FindCallablesByName(context.Call.Name)
            .Where(definition => definition.Kind == callKind)
            .Select(definition => definition.GetCompletionKind(context.Call.ActiveParameter))
            .Where(kind => kind != Iw4GscArgumentKind.None &&
                (!context.Localized || kind == Iw4GscArgumentKind.LocalizedString))
            .Distinct();
        var candidates = new Dictionary<string, GscEditorCompletion>(StringComparer.OrdinalIgnoreCase);
        foreach (Iw4GscArgumentKind kind in kinds)
        {
            foreach (string name in workspace.GetArgumentNames(kind, cancellationToken))
                Add(name, kind, loaded: true);
            foreach (string value in FindObservedValues(snapshot, kind, cancellationToken))
                Add(value, kind, loaded: false);
        }
        return candidates.Values
            .OrderByDescending(item => item.Priority)
            .ThenBy(item => item.FilterText, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        void Add(string name, Iw4GscArgumentKind kind, bool loaded)
        {
            if (string.IsNullOrWhiteSpace(name) ||
                !name.StartsWith(context.Prefix, StringComparison.OrdinalIgnoreCase) ||
                name.IndexOfAny(['"', '\n', '\r']) >= 0 ||
                candidates.ContainsKey(name))
                return;
            bool localized = kind == Iw4GscArgumentKind.LocalizedString;
            string opening = localized && !context.Localized ? "&\"" : context.HasOpeningQuote ? "" : "\"";
            string closing = context.HasClosingQuote ? "" : "\"";
            // A plain opening quote must be replaced when inserting a localized literal.
            int start = context.ReplacementStart -
                (localized && !context.Localized && context.HasOpeningQuote ? 1 : 0);
            candidates.Add(name, new GscEditorCompletion(
                start,
                opening + name + closing,
                name,
                start < context.ReplacementStart ? "\"" + name : name,
                loaded ? $"{kind} from the workspace" : $"{kind} used in a script",
                GscEditorCompletionKind.Argument,
                loaded ? 100 : 50,
                context.Suffix));
        }
    }

    private static IEnumerable<string> FindObservedValues(
        GscWorkspaceSnapshot snapshot,
        Iw4GscArgumentKind kind,
        CancellationToken cancellationToken)
    {
        // Use already-bound calls. A literal inside a nested call, expression
        // or script function is not evidence for the outer engine argument.
        foreach (GscIndexedDocument document in snapshot.Index.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<GscToken> tokens = document.Analysis.Tokens;
            foreach (GscSymbolReference reference in document.References)
            {
                if (reference.Kind != GscWorkspaceReferenceKind.Call ||
                    reference.BuiltInTargets.Count == 0)
                    continue;

                cancellationToken.ThrowIfCancellationRequested();
                int open = GscEditorTextQueries.FirstTokenAtOrAfter(tokens, reference.Location.Span.End);
                if (open >= tokens.Count || tokens[open].Kind != GscTokenKind.OpenParenthesis)
                    continue;
                int start = open + 1;
                int argument = 0;
                int depth = 0;
                for (int i = start; i < tokens.Count; i++)
                {
                    GscTokenKind token = tokens[i].Kind;
                    if (token == GscTokenKind.Semicolon)
                        break;
                    if (depth == 0 && token is GscTokenKind.Comma or GscTokenKind.CloseParenthesis)
                    {
                        if (i == start + 1 &&
                            tokens[start].Kind is GscTokenKind.String or GscTokenKind.LocalizedString &&
                            reference.BuiltInTargets.Any(target => target.GetCompletionKind(argument) == kind))
                        {
                            string literal = document.Snapshot.Source.GetText(tokens[start].Span);
                            yield return literal[(tokens[start].Kind == GscTokenKind.LocalizedString ? 2 : 1)..^1];
                        }
                        if (token == GscTokenKind.CloseParenthesis)
                            break;
                        start = i + 1;
                        argument++;
                    }
                    else if (token is GscTokenKind.OpenParenthesis or GscTokenKind.OpenBracket)
                        depth++;
                    else if (token is GscTokenKind.CloseParenthesis or GscTokenKind.CloseBracket)
                        depth--;
                }
            }
        }
    }
}
