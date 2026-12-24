namespace IW4.Render.EditorPreview;

internal enum MapRenderCreateArtLexicalFailure
{
    None,
    UnterminatedQuotedString,
    UnterminatedBlockComment
}

/// <summary>
/// Shared lexical mechanics for the small executable createart command
/// subsets interpreted by the editor preview.
/// </summary>
internal static class MapRenderCreateArtLexer
{
    internal static bool TryMaskComments(
        string text,
        out string masked,
        out MapRenderCreateArtLexicalFailure failure)
    {
        char[] result = text.ToCharArray();
        failure = MapRenderCreateArtLexicalFailure.None;
        for (int index = 0; index < result.Length;)
        {
            if (result[index] is '\'' or '"')
            {
                if (!TrySkipQuoted(text, index, out int next))
                {
                    masked = string.Empty;
                    failure = MapRenderCreateArtLexicalFailure
                        .UnterminatedQuotedString;
                    return false;
                }
                index = next;
                continue;
            }
            if (result[index] != '/' || index + 1 >= result.Length)
            {
                index++;
                continue;
            }
            if (result[index + 1] == '/')
            {
                result[index++] = ' ';
                result[index++] = ' ';
                while (index < result.Length &&
                       result[index] is not ('\r' or '\n'))
                {
                    result[index++] = ' ';
                }
                continue;
            }
            if (result[index + 1] == '*')
            {
                result[index++] = ' ';
                result[index++] = ' ';
                bool closed = false;
                while (index < result.Length)
                {
                    if (index + 1 < result.Length &&
                        result[index] == '*' && result[index + 1] == '/')
                    {
                        result[index++] = ' ';
                        result[index++] = ' ';
                        closed = true;
                        break;
                    }
                    if (result[index] is not ('\r' or '\n'))
                        result[index] = ' ';
                    index++;
                }
                if (!closed)
                {
                    masked = string.Empty;
                    failure = MapRenderCreateArtLexicalFailure
                        .UnterminatedBlockComment;
                    return false;
                }
                continue;
            }
            index++;
        }

        masked = new string(result);
        return true;
    }

    internal static bool TryReadCalls(string body, string function, out List<string> calls) =>
        TryReadCalls(body, (text, start, length) =>
            text.AsSpan(start, length).Equals(function, StringComparison.OrdinalIgnoreCase), out calls);

    // Search only executable identifiers. A call inside a comment or string
    // must never become the preview's startup command.
    internal static bool TryReadCalls(
        string masked, Func<string, int, int, bool> matches, out List<string> calls)
    {
        calls = [];
        int index = 0;
        while (TryReadIdentifier(masked, ref index, out int start))
        {
            if (!matches(masked, start, index - start))
                continue;

            while (index < masked.Length && char.IsWhiteSpace(masked[index]))
                index++;
            if (index == masked.Length || masked[index] != '(' ||
                !TryReadBalanced(masked, index, '(', ')', out int close))
                return false;

            calls.Add(masked[(index + 1)..close]);
            index = close + 1;
        }
        return true;
    }

    internal static bool Calls(string body, string function)
    {
        int index = 0;
        while (TryReadIdentifier(body, ref index, out _))
        {
            int start = index - function.Length;
            if (start < 0 || (start > 0 && (IsIdentifierPart(body[start - 1]) || body[start - 1] == ':')) ||
                !body.AsSpan(start, function.Length).Equals(function, StringComparison.OrdinalIgnoreCase))
                continue;
            if (body.AsSpan(index).TrimStart().StartsWith("("))
                return true;
        }
        return false;
    }

    // Branches can repeat the same startup choice (e.g. Oil Rig's two
    // underwater approaches). A conflicting name or duration is ambiguous.
    internal static bool TryReadSelection(List<string> calls, out string name, out string transition)
    {
        name = transition = string.Empty;
        foreach (string call in calls)
        {
            if (!TrySplitTopLevel(call, out string[] args, out _) ||
                args.Length != 2 || !TryReadName(args[0], out string selected))
                return false;
            if (name.Length > 0 && (selected != name || args[1] != transition))
                return false;
            name = selected;
            transition = args[1];
        }
        return name.Length > 0;
    }

    internal static bool TryReadName(ReadOnlySpan<char> value, out string name)
    {
        name = string.Empty;
        value = value.Trim();
        if (value.Length < 3 || value[0] is not ('\'' or '"') || value[^1] != value[0])
            return false;
        return TryCanonicalName(value[1..^1], out name);
    }

    internal static bool TryCanonicalName(ReadOnlySpan<char> value, out string name)
    {
        name = string.Empty;
        if (value.IsEmpty)
            return false;
        foreach (char c in value)
        {
            if (!IsIdentifierPart(c) && c != '-')
                return false;
        }
        name = value.ToString().ToLowerInvariant();
        return true;
    }

    internal static bool HasUtilityQualifier(string script, int identifierStart)
    {
        const string qualifier = "maps\\_utility::";
        int qualifierStart = identifierStart - qualifier.Length;
        return qualifierStart >= 0 &&
               script.AsSpan(qualifierStart, qualifier.Length)
                   .Equals(qualifier, StringComparison.OrdinalIgnoreCase) &&
               (qualifierStart == 0 ||
                !IsIdentifierPart(script[qualifierStart - 1]));
    }

    internal static bool TrySplitTopLevel(
        string text,
        out string[] fields,
        out string detail)
    {
        var result = new List<string>();
        int depth = 0;
        int start = 0;
        detail = string.Empty;
        for (int index = 0; index < text.Length; index++)
        {
            switch (text[index])
            {
                case '\'' or '"':
                    if (!TrySkipQuoted(text, index, out int next))
                    {
                        fields = [];
                        detail = "Argument list contains an unterminated quoted string.";
                        return false;
                    }
                    index = next - 1;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    if (--depth < 0)
                    {
                        fields = [];
                        detail = "Argument list has an unmatched closing parenthesis.";
                        return false;
                    }
                    break;
                case ',' when depth == 0:
                    result.Add(text[start..index].Trim());
                    start = index + 1;
                    break;
            }
        }

        if (depth != 0)
        {
            fields = [];
            detail = "Argument list has an unmatched opening parenthesis.";
            return false;
        }

        result.Add(text[start..].Trim());
        if (result.Any(string.IsNullOrWhiteSpace))
        {
            fields = [];
            detail = "Argument list contains an empty field.";
            return false;
        }

        fields = result.ToArray();
        return true;
    }

    internal static string? FindFunctionBody(string script, string function)
    {
        int index = 0;
        while (TryReadIdentifier(script, ref index, out int start))
        {
            if (!script.AsSpan(start, index - start).Equals(function, StringComparison.OrdinalIgnoreCase))
                continue;

            int brace = index;
            if (!Consume('(') || !TryReadBalanced(script, brace - 1, '(', ')', out int end))
                continue;
            brace = end + 1;
            if (Consume('{') &&
                TryReadBalanced(script, brace - 1, '{', '}', out int close))
                return script[brace..close];

            bool Consume(char token)
            {
                while (brace < script.Length && char.IsWhiteSpace(script[brace]))
                    brace++;
                return brace < script.Length && script[brace++] == token;
            }
        }
        return null;
    }

    private static bool TryReadIdentifier(string script, ref int index, out int start)
    {
        while (index < script.Length)
        {
            if (script[index] is '\'' or '"')
            {
                TrySkipQuoted(script, index, out index);
                continue;
            }
            if (!IsIdentifierStart(script[index]))
            {
                index++;
                continue;
            }
            start = index++;
            while (index < script.Length && IsIdentifierPart(script[index]))
                index++;
            return true;
        }
        start = index;
        return false;
    }

    private static bool TryReadBalanced(string text, int open, char left, char right, out int close)
    {
        close = -1;
        int depth = 0;
        for (int index = open; index < text.Length; index++)
        {
            if (text[index] is '\'' or '"')
            {
                if (!TrySkipQuoted(text, index, out int next))
                    return false;
                index = next - 1;
                continue;
            }
            if (text[index] == left)
                depth++;
            else if (text[index] == right && --depth == 0)
            {
                close = index;
                return true;
            }
        }
        return false;
    }

    private static bool TrySkipQuoted(string text, int quote, out int next)
    {
        char delimiter = text[quote];
        for (int index = quote + 1; index < text.Length; index++)
        {
            if (text[index] == '\\')
            {
                index++;
                continue;
            }
            if (text[index] == delimiter)
            {
                next = index + 1;
                return true;
            }
        }

        next = text.Length;
        return false;
    }

    private static bool IsIdentifierStart(char character) =>
        char.IsAsciiLetter(character) || character == '_';

    private static bool IsIdentifierPart(char character) =>
        IsIdentifierStart(character) || char.IsAsciiDigit(character);
}
