using IW4.Gsc.Syntax;

namespace IW4.Studio.Desktop.Editors.Gsc;

internal sealed record GscArgumentCompletionContext(
    GscCallSite Call,
    int ReplacementStart,
    string Prefix,
    bool Localized,
    bool HasOpeningQuote,
    bool HasClosingQuote,
    string Suffix)
{
    internal static GscArgumentCompletionContext? Find(
        string source,
        int caretOffset,
        IReadOnlyList<GscToken> tokens)
    {
        if (caretOffset < 0 || caretOffset > source.Length)
            return null;
        GscCallSite? call = GscEditorTextQueries.FindContainingCall(source, caretOffset, tokens);
        if (call is null || call.Qualifier is not null)
            return null;

        // The lexer stops before an unterminated literal. Only inspect the
        // current argument, whose boundary comes from the normal call query.
        int start = call.ArgumentStart;
        while (start < caretOffset && char.IsWhiteSpace(source[start]))
            start++;
        int tokenStart = start;
        bool localized = start < caretOffset && source[start] == '&';
        if (localized)
            start++;
        bool quoted = start < caretOffset && source[start] == '"';
        if (quoted)
            start++;
        string prefix = source[start..caretOffset];
        if (!IsNameText(prefix) ||
            (!quoted && (localized || prefix.Any(c => c != '_' && !char.IsLetterOrDigit(c)))))
            return null;

        int end = caretOffset;
        int index = GscEditorTextQueries.FirstTokenAtOrAfter(tokens, tokenStart);
        if (index < tokens.Count && tokens[index].Span.Start == tokenStart &&
            tokens[index].Span.End > caretOffset)
        {
            GscToken token = tokens[index];
            if (token.Kind is GscTokenKind.String or GscTokenKind.LocalizedString)
            {
                // While typing an opening quote, the next quote may belong
                // to another argument. Never replace the intervening code.
                int contentStart = quoted ? caretOffset :
                    tokenStart + (token.Kind == GscTokenKind.LocalizedString ? 2 : 1);
                if (IsNameText(source[contentStart..(token.Span.End - 1)]))
                    end = token.Span.End - (quoted ? 1 : 0);
            }
            else if (!quoted && token.Kind == GscTokenKind.Identifier)
                end = token.Span.End;
        }
        bool closing = quoted && end < source.Length && source[end] == '"';
        return new(call, start, prefix, localized, quoted, closing, source[caretOffset..end]);
    }

    private static bool IsNameText(string text) =>
        !text.Contains("//", StringComparison.Ordinal) &&
        text.All(c => char.IsLetterOrDigit(c) || c is '_' or '/' or '\\' or '-' or '.' or ' ');
}
