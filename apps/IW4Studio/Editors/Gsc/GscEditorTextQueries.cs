using IW4.Gsc.Syntax;

namespace IW4.Studio.Desktop.Editors.Gsc;

/// <summary>
/// Caret-oriented text queries that remain useful while the editor buffer is
/// syntactically incomplete. Workspace binding stays in IW4.Gsc.
/// </summary>
internal static class GscEditorTextQueries
{
    internal static GscCallSite? FindContainingCall(
        string source,
        int caretOffset,
        CancellationToken cancellationToken = default)
    {
        GscSyntaxResult syntax = new GscSyntaxAnalyzer().Analyze(
            source,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return FindContainingCall(source, caretOffset, syntax.Tokens);
    }

    internal static GscCallSite? FindContainingCall(
        string source,
        int caretOffset,
        IReadOnlyList<GscToken> tokens)
    {
        int openIndex = FindContainingOpenParenthesis(tokens, caretOffset);
        if (openIndex <= 0 || tokens[openIndex - 1].Kind is not
            (GscTokenKind.Identifier or GscTokenKind.WaitTillKeyword or
             GscTokenKind.WaitTillMatchKeyword or GscTokenKind.NotifyKeyword or GscTokenKind.EndOnKeyword))
        {
            return null;
        }

        GscToken nameToken = tokens[openIndex - 1];
        string name = source.Substring(
            nameToken.Span.Start,
            nameToken.Span.Length).ToLowerInvariant();
        string? qualifier = ReadQualifier(source, tokens, openIndex);
        int? activeParameter = CountActiveParameter(tokens, openIndex, caretOffset, out int argumentStart);
        int receiverIndex = openIndex - 2;
        if (receiverIndex >= 0 && tokens[receiverIndex].Kind is
            GscTokenKind.ThreadKeyword or GscTokenKind.ChildThreadKeyword)
        {
            receiverIndex--;
        }
        bool isMethod = receiverIndex >= 0 &&
            GscCompletionContextQueries.CanEndPrimary(tokens[receiverIndex].Kind);
        if (isMethod && tokens[receiverIndex].Kind == GscTokenKind.CloseParenthesis)
        {
            // A condition can precede a global call with no intervening brace.
            int condition = FindContainingOpenParenthesis(tokens, tokens[receiverIndex].Span.Start);
            if (condition > 0 && tokens[condition - 1].Kind is GscTokenKind.IfKeyword
                or GscTokenKind.WhileKeyword or GscTokenKind.ForKeyword or GscTokenKind.ForeachKeyword)
                isMethod = false;
        }
        return activeParameter is null
            ? null
            : new GscCallSite(
                name,
                qualifier,
                activeParameter.Value,
                nameToken.Span.Start,
                isMethod,
                argumentStart);
    }

    internal static int FirstTokenAtOrAfter(IReadOnlyList<GscToken> tokens, int offset)
    {
        int low = 0;
        int high = tokens.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (tokens[middle].Span.Start < offset)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private static int FindContainingOpenParenthesis(
        IReadOnlyList<GscToken> tokens,
        int caretOffset)
    {
        int depth = 0;
        for (int index = FirstTokenAtOrAfter(tokens, caretOffset) - 1; index >= 0; index--)
        {
            switch (tokens[index].Kind)
            {
                case GscTokenKind.Semicolon or GscTokenKind.OpenBrace or GscTokenKind.CloseBrace:
                    return -1;
                case GscTokenKind.CloseParenthesis:
                    depth++;
                    break;
                case GscTokenKind.OpenParenthesis when depth == 0:
                    return index;
                case GscTokenKind.OpenParenthesis:
                    depth--;
                    break;
            }
        }

        return -1;
    }

    private static string? ReadQualifier(
        string source,
        IReadOnlyList<GscToken> tokens,
        int openIndex)
    {
        if (openIndex < 3 ||
            tokens[openIndex - 2].Kind != GscTokenKind.Scope ||
            tokens[openIndex - 3].Kind is not (
                GscTokenKind.Path or GscTokenKind.Identifier))
        {
            return null;
        }

        GscToken pathToken = tokens[openIndex - 3];
        return source.Substring(pathToken.Span.Start, pathToken.Span.Length);
    }

    private static int? CountActiveParameter(
        IReadOnlyList<GscToken> tokens,
        int openIndex,
        int caretOffset,
        out int argumentStart)
    {
        argumentStart = tokens[openIndex].Span.End;
        int activeParameter = 0;
        int depth = 0;
        for (int index = openIndex + 1; index < tokens.Count; index++)
        {
            GscToken token = tokens[index];
            if (token.Span.Start >= caretOffset)
                break;

            switch (token.Kind)
            {
                case GscTokenKind.OpenParenthesis:
                case GscTokenKind.OpenBracket:
                    depth++;
                    break;
                case GscTokenKind.CloseParenthesis when depth == 0:
                    return null;
                case GscTokenKind.CloseParenthesis:
                case GscTokenKind.CloseBracket:
                    depth--;
                    break;
                case GscTokenKind.Comma when depth == 0:
                    argumentStart = token.Span.End;
                    activeParameter++;
                    break;
            }
        }

        return activeParameter;
    }
}

internal sealed record GscCallSite(
    string Name,
    string? Qualifier,
    int ActiveParameter,
    int NameStart,
    bool IsMethod,
    int ArgumentStart);
