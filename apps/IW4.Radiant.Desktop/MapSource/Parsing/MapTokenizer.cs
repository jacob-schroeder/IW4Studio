using System.Text;

namespace IW4.Radiant.Desktop.MapSource.Parsing;

internal struct MapTokenizer(string source)
{
    private int _position;
    private int _line = 1, _logicalLine = 1;

    public static List<MapToken> Tokenize(string text)
    {
        List<MapToken> tokens = [];
        var scanner = new MapTokenizer(text);
        while (scanner.TryRead(out MapToken token)) tokens.Add(token);
        return tokens;
    }

    internal bool TryRead(out MapToken token)
    {
        while (_position < source.Length)
        {
            char character = source[_position];
            if (char.IsWhiteSpace(character) || character == '\uFEFF')
            {
                if (character == '\n' || character == '\r' && (_position + 1 == source.Length || source[_position + 1] != '\n'))
                {
                    _line++;
                    _logicalLine++;
                }
                _position++;
                continue;
            }
            if (character == '/' && _position + 1 < source.Length && source[_position + 1] == '/')
            {
                _position = LineEnd(source, _position);
                continue;
            }
            int start = _position, tokenLine = _line;
            if (character == '/' && _position + 1 < source.Length && source[_position + 1] == '*')
            {
                _position += 2;
                while (_position + 1 < source.Length && !(source[_position] == '*' && source[_position + 1] == '/'))
                {
                    if (source[_position] == '\n' || source[_position] == '\r' && source[_position + 1] != '\n') _line++;
                    _position++;
                }
                if (_position + 1 >= source.Length)
                    throw new FormatException($"Line {tokenLine}: Unterminated block comment.");
                _position += 2;
                continue;
            }
            if (character == '"')
            {
                _position++;
                var value = new StringBuilder();
                while (_position < source.Length && source[_position] != '"')
                {
                    character = source[_position++];
                    if (character is '\r' or '\n' or '\0')
                        throw new FormatException($"Line {tokenLine}: Unterminated quoted string.");
                    if (character == '\\' && _position < source.Length && source[_position] is '\\' or '"')
                        character = source[_position++];
                    value.Append(character);
                }
                if (_position == source.Length)
                    throw new FormatException($"Line {tokenLine}: Unterminated quoted string.");
                token = new MapToken(value.ToString(), start, ++_position, tokenLine, _logicalLine, true);
                return true;
            }
            if ("{}();".Contains(character))
                _position++;
            else
                while (_position < source.Length && !char.IsWhiteSpace(source[_position]) && !"{}();\"".Contains(source[_position]))
                {
                    if (source[_position] == '\0')
                        throw new FormatException($"Line {_line}: Unexpected null character.");
                    _position++;
                }
            token = new MapToken(source, start, _position, tokenLine, _logicalLine);
            return true;
        }
        token = default;
        return false;
    }

    private static int LineEnd(string source, int start)
    {
        int end = start;
        while (end < source.Length && source[end] is not '\r' and not '\n')
            end++;
        return end;
    }
}
