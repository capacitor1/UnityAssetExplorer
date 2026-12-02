using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UnityAssetExplorer.App;

/// <summary>How a text term is interpreted. Syntax filters are always literal.</summary>
internal enum AssetSearchMode
{
    /// <summary>Literal substring search with exact case, the historical "C" mode.</summary>
    Literal,
    /// <summary>Everything-style <c>*</c>/<c>?</c> wildcard match against a whole field.</summary>
    Wildcard,
    /// <summary>User-supplied regular expression, matched anywhere in a field.</summary>
    Regex,
}

/// <summary>The immutable fields a search term can inspect; no source or catalog access.</summary>
internal readonly record struct AssetSearchCandidate(
    string Name, string TypeName, string Container, long PathId, uint Size);

/// <summary>
/// Everything-style query: whitespace is AND, <c>|</c> is OR, parentheses override precedence.
/// Text terms use <see cref="AssetSearchMode"/>; <c>size:</c>, <c>type:</c> and <c>path:</c>
/// terms are syntax and always use their own semantics. Quotes group spaces/operators.
/// </summary>
internal sealed class AssetSearchQuery
{
    private readonly Node? _root;

    private AssetSearchQuery(Node? root, string? error)
    {
        _root = root;
        Error = error;
    }

    public static AssetSearchQuery MatchAll { get; } = new(null, null);

    public string? Error { get; }
    public bool IsValid => Error is null;
    public bool IsEmpty => _root is null;

    public bool Matches(in AssetSearchCandidate candidate) => _root is null || _root.Matches(in candidate, default);

    public bool Matches(in AssetSearchCandidate candidate, CancellationToken cancellationToken)
        => _root is null || _root.Matches(in candidate, cancellationToken);

    public static bool TryParse(string text, AssetSearchMode mode, out AssetSearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(text);
        query = MatchAll;
        if (string.IsNullOrWhiteSpace(text)) return true;
        try
        {
            var root = new Parser(text, mode).Parse();
            query = new AssetSearchQuery(root, null);
            return true;
        }
        catch (SearchSyntaxException ex)
        {
            query = new AssetSearchQuery(null, ex.Message);
            return false;
        }
    }

    private abstract class Node
    {
        public abstract bool Matches(in AssetSearchCandidate candidate, CancellationToken cancellationToken);
    }

    /// <summary>
    /// One precedence level, evaluated strictly left to right. Terms stay flat so a pasted query
    /// with tens of thousands of words cannot build a nesting deep enough to overflow the stack.
    /// </summary>
    private sealed class SequenceNode(Node[] terms, bool[] orOperators) : Node
    {
        public override bool Matches(in AssetSearchCandidate candidate, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = terms[0].Matches(in candidate, cancellationToken);
            for (var i = 1; i < terms.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (orOperators[i - 1])
                {
                    if (result) continue;
                    result = terms[i].Matches(in candidate, cancellationToken);
                }
                else
                {
                    if (!result) continue;
                    result = terms[i].Matches(in candidate, cancellationToken);
                }
            }

            return result;
        }
    }

    private sealed class TextNode(AssetSearchMode mode, string pattern) : Node
    {
        private readonly Regex? _wildcard = mode == AssetSearchMode.Wildcard ? BuildWildcard(pattern) : null;
        private readonly Regex? _regex = mode == AssetSearchMode.Regex ? BuildRegex(pattern) : null;
        private readonly bool _checkPathId = CouldMatchPathId(mode, pattern);

        public override bool Matches(in AssetSearchCandidate candidate, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (MatchesField(candidate.Name, cancellationToken) ||
                MatchesField(candidate.TypeName, cancellationToken) ||
                MatchesField(candidate.Container, cancellationToken))
                return true;
            return _checkPathId && MatchesPathId(in candidate, cancellationToken);
        }

        private bool MatchesField(string value, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return mode switch
            {
                AssetSearchMode.Literal => value.Contains(pattern, StringComparison.Ordinal),
                AssetSearchMode.Wildcard => _wildcard!.IsMatch(value),
                AssetSearchMode.Regex => _regex!.IsMatch(value),
                _ => false,
            };
        }

        private bool MatchesPathId(in AssetSearchCandidate candidate, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<char> buffer = stackalloc char[20];
            if (!candidate.PathId.TryFormat(buffer, out var length, provider: CultureInfo.InvariantCulture))
                return false;
            var value = buffer[..length];
            return mode switch
            {
                AssetSearchMode.Literal => value.Contains(pattern.AsSpan(), StringComparison.Ordinal),
                AssetSearchMode.Wildcard => _wildcard!.IsMatch(value),
                AssetSearchMode.Regex => _regex!.IsMatch(value),
                _ => false,
            };
        }

        private static Regex BuildWildcard(string pattern)
        {
            var escaped = Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal)
                .Replace("\\?", ".", StringComparison.Ordinal);
            return new Regex(@"\A" + escaped + @"\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static bool CouldMatchPathId(AssetSearchMode mode, string pattern)
        {
            if (mode == AssetSearchMode.Regex) return true;
            foreach (var c in pattern)
            {
                if (char.IsAsciiDigit(c) || c == '-') return true;
                if (mode == AssetSearchMode.Wildcard && c is '*' or '?') return true;
            }
            return false;
        }

        private static Regex BuildRegex(string pattern)
        {
            try
            {
                return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException ex)
            {
                throw new SearchSyntaxException(AppI18n.T("app.search.error.regex", ex.Message));
            }
        }
    }

    private sealed class SizeNode(SizeOperator op, long value) : Node
    {
        public override bool Matches(in AssetSearchCandidate candidate, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var size = (long)candidate.Size;
            return op switch
            {
                SizeOperator.Equal => size == value,
                SizeOperator.Greater => size > value,
                SizeOperator.GreaterOrEqual => size >= value,
                SizeOperator.Less => size < value,
                SizeOperator.LessOrEqual => size <= value,
                _ => false,
            };
        }
    }

    private sealed class TypeNode(string type) : Node
    {
        public override bool Matches(in AssetSearchCandidate candidate, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return string.Equals(candidate.TypeName, type, StringComparison.Ordinal);
        }
    }

    private sealed class PathNode(string path) : Node
    {
        public override bool Matches(in AssetSearchCandidate candidate, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return path.Length == 0 || candidate.Container.Contains(path, StringComparison.OrdinalIgnoreCase);
        }
    }

    private enum SizeOperator { Equal, Greater, GreaterOrEqual, Less, LessOrEqual }

    private sealed class Parser(string text, AssetSearchMode mode)
    {
        private int _position;

        public Node Parse()
        {
            SkipWhitespace();
            if (AtEnd) throw Error(AppI18n.T("app.search.error.empty"));
            var root = ParseExpression();
            SkipWhitespace();
            if (!AtEnd) throw Error(AppI18n.T("app.search.error.unexpected", text[_position]));
            return root;
        }

        // Everything-style operators are evaluated strictly left to right; parentheses are the
        // only way to override the order. This makes "A|B size:>=1" mean "(A|B) AND size>=1".
        private Node ParseExpression()
        {
            var terms = new List<Node> { ParsePrimary() };
            var orOperators = new List<bool>();
            while (true)
            {
                SkipWhitespace();
                if (AtEnd || Current == ')') break;
                orOperators.Add(Match('|'));
                SkipWhitespace();
                terms.Add(ParsePrimary());
            }

            return terms.Count == 1 ? terms[0] : new SequenceNode([.. terms], [.. orOperators]);
        }

        private Node ParsePrimary()
        {
            SkipWhitespace();
            if (AtEnd) throw Error(AppI18n.T("app.search.error.expectedTerm"));
            if (Match('('))
            {
                var node = ParseExpression();
                SkipWhitespace();
                if (!Match(')')) throw Error(AppI18n.T("app.search.error.missingParen"));
                return node;
            }
            if (Current == '"')
            {
                var quoted = ReadQuoted();
                if (quoted.Length == 0) throw Error(AppI18n.T("app.search.error.emptyQuote"));
                return new TextNode(mode, quoted);
            }
            if (TryKeyword("size:", out var sizeValue)) return ParseSize(sizeValue);
            if (TryKeyword("type:", out var typeValue))
            {
                if (typeValue.Length == 0) throw Error(AppI18n.T("app.search.error.typeValue"));
                return new TypeNode(typeValue);
            }
            if (TryKeyword("path:", out var pathValue))
            {
                if (pathValue.Length == 0) throw Error(AppI18n.T("app.search.error.pathValue"));
                return new PathNode(pathValue);
            }
            var token = ReadBareToken();
            if (token.Length == 0) throw Error(AppI18n.T("app.search.error.expectedTerm"));
            return new TextNode(mode, token);
        }

        private SizeNode ParseSize(string value)
        {
            var op = SizeOperator.Equal;
            var numberText = value;
            if (value.StartsWith(">=", StringComparison.Ordinal))
            {
                op = SizeOperator.GreaterOrEqual;
                numberText = value[2..];
            }
            else if (value.StartsWith("<=", StringComparison.Ordinal))
            {
                op = SizeOperator.LessOrEqual;
                numberText = value[2..];
            }
            else if (value.StartsWith('>'))
            {
                op = SizeOperator.Greater;
                numberText = value[1..];
            }
            else if (value.StartsWith('<'))
            {
                op = SizeOperator.Less;
                numberText = value[1..];
            }
            else if (value.StartsWith('='))
            {
                numberText = value[1..];
            }
            if (!long.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size < 0)
                throw Error(AppI18n.T("app.search.error.sizeValue", value));
            return new SizeNode(op, size);
        }

        private bool TryKeyword(string keyword, out string value)
        {
            SkipWhitespace();
            if (_position + keyword.Length > text.Length ||
                !text.AsSpan(_position, keyword.Length).Equals(keyword, StringComparison.OrdinalIgnoreCase))
            {
                value = string.Empty;
                return false;
            }
            _position += keyword.Length;
            value = ReadValue();
            return true;
        }

        private string ReadValue()
        {
            SkipWhitespace();
            if (AtEnd) throw Error(AppI18n.T("app.search.error.expectedFilterValue"));
            if (Current == '"')
            {
                var quoted = ReadQuoted();
                if (quoted.Length == 0) throw Error(AppI18n.T("app.search.error.emptyFilterValue"));
                return quoted;
            }
            if (Current is '|' or '(' or ')') throw Error(AppI18n.T("app.search.error.expectedFilterValue"));
            var start = _position;
            while (!AtEnd && !char.IsWhiteSpace(Current) && Current is not ('|' or '(' or ')'))
                _position++;
            if (_position == start) throw Error(AppI18n.T("app.search.error.expectedFilterValue"));
            return text[start.._position];
        }

        private string ReadBareToken()
        {
            if (AtEnd || Current is '|' or '(' or ')') return string.Empty;
            var start = _position;
            while (!AtEnd && !char.IsWhiteSpace(Current) && Current is not ('|' or '(' or ')'))
                _position++;
            return text[start.._position];
        }

        private string ReadQuoted()
        {
            _position++; // opening quote
            var builder = new StringBuilder();
            while (!AtEnd)
            {
                var c = text[_position++];
                if (c == '"') return builder.ToString();
                if (c == '\\' && !AtEnd && text[_position] is '"' or '\\')
                {
                    builder.Append(text[_position++]);
                    continue;
                }
                builder.Append(c);
            }
            throw Error(AppI18n.T("app.search.error.missingQuote"));
        }

        private bool Match(char value)
        {
            if (!AtEnd && Current == value)
            {
                _position++;
                return true;
            }
            return false;
        }

        private void SkipWhitespace()
        {
            while (!AtEnd && char.IsWhiteSpace(Current)) _position++;
        }

        private bool AtEnd => _position >= text.Length;
        private char Current => text[_position];

        private SearchSyntaxException Error(string message)
            => new(AppI18n.T("app.search.error.atCharacter", message, _position + 1));
    }

    private sealed class SearchSyntaxException(string message) : Exception(message);

}
