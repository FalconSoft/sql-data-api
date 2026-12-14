using System.Collections.Generic;
using System.Text;

namespace FalconSoft.SqlData.Security
{
    internal enum SqlTokenKind { Identifier, QuotedIdentifier, Number, String, Symbol, End }

    internal readonly struct SqlToken
    {
        public SqlToken(SqlTokenKind kind, string text, int position, bool flag = false)
        {
            Kind = kind;
            Text = text;
            Position = position;
            Flag = flag;
        }

        public SqlTokenKind Kind { get; }

        /// <summary>The content: a name without its quotes, a string without its quotes, a number or a symbol as written.</summary>
        public string Text { get; }

        public int Position { get; }

        /// <summary>A quoted identifier written in square brackets; a string written with the <c>N</c> prefix.</summary>
        public bool Flag { get; }

        public bool IsName => Kind == SqlTokenKind.Identifier || Kind == SqlTokenKind.QuotedIdentifier;

        public bool Is(string symbol) => Kind == SqlTokenKind.Symbol && Text == symbol;

        /// <summary>A keyword: an unquoted identifier, compared without case.</summary>
        public bool IsWord(string word) =>
            Kind == SqlTokenKind.Identifier && string.Equals(Text, word, System.StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Splits an expression into the tokens the safe grammar knows. There is no token for a comment, a statement
    /// separator, a parameter or a variable: any of them is an error, as is every character not listed here.
    /// </summary>
    internal static class SqlTokenizer
    {
        public const int MaxLength = 8000;

        private static readonly string[] TwoCharSymbols = { "<=", ">=", "<>", "!=", "||", "::" };

        private const string OneCharSymbols = "(),.+-*/%=<>|";

        public static List<SqlToken> Tokenize(string text)
        {
            text = text ?? "";
            if (text.Length > MaxLength)
            {
                throw new SqlExpressionException($"The expression is longer than {MaxLength} characters");
            }

            var tokens = new List<SqlToken>();
            var i = 0;

            while (i < text.Length)
            {
                var c = text[i];
                var start = i;

                if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (c == '\'')
                {
                    tokens.Add(new SqlToken(SqlTokenKind.String, ReadDelimited(text, ref i, '\'', "text value"), start));
                }
                else if ((c == 'N' || c == 'n') && i + 1 < text.Length && text[i + 1] == '\'')
                {
                    i++;
                    tokens.Add(new SqlToken(SqlTokenKind.String, ReadDelimited(text, ref i, '\'', "text value"), start, flag: true));
                }
                else if (c == '[')
                {
                    tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, ReadDelimited(text, ref i, ']', "name"), start, flag: true));
                }
                else if (c == '"')
                {
                    tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, ReadDelimited(text, ref i, '"', "name"), start));
                }
                else if (IsIdentifierStart(c))
                {
                    while (i < text.Length && IsIdentifierPart(text[i]))
                    {
                        i++;
                    }

                    tokens.Add(new SqlToken(SqlTokenKind.Identifier, text.Substring(start, i - start), start));
                }
                else if (IsDigit(c) || (c == '.' && i + 1 < text.Length && IsDigit(text[i + 1])))
                {
                    tokens.Add(new SqlToken(SqlTokenKind.Number, ReadNumber(text, ref i), start));
                }
                else
                {
                    tokens.Add(new SqlToken(SqlTokenKind.Symbol, ReadSymbol(text, ref i), start));
                }
            }

            tokens.Add(new SqlToken(SqlTokenKind.End, "", text.Length));
            return tokens;
        }

        private static bool IsDigit(char c) => c >= '0' && c <= '9';

        private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

        private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$';

        /// <summary>Reads <c>'...'</c>, <c>[...]</c> or <c>"..."</c>; the closing character is written twice to mean itself.</summary>
        private static string ReadDelimited(string text, ref int i, char close, string what)
        {
            var start = i;
            var content = new StringBuilder();
            i++;

            while (true)
            {
                if (i >= text.Length)
                {
                    throw new SqlExpressionException($"The {what} that starts at position {start + 1} is not closed");
                }

                var c = text[i++];
                if (c != close)
                {
                    content.Append(c);
                }
                else if (i < text.Length && text[i] == close)
                {
                    content.Append(close);
                    i++;
                }
                else
                {
                    return content.ToString();
                }
            }
        }

        private static string ReadNumber(string text, ref int i)
        {
            var start = i;

            while (i < text.Length && IsDigit(text[i]))
            {
                i++;
            }

            if (i < text.Length && text[i] == '.')
            {
                i++;
                while (i < text.Length && IsDigit(text[i]))
                {
                    i++;
                }
            }

            if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
            {
                var exponent = i + 1;
                if (exponent < text.Length && (text[exponent] == '+' || text[exponent] == '-'))
                {
                    exponent++;
                }

                if (exponent < text.Length && IsDigit(text[exponent]))
                {
                    i = exponent;
                    while (i < text.Length && IsDigit(text[i]))
                    {
                        i++;
                    }
                }
            }

            // 0x1F, 1abc, 12e: a number must end where it ends
            if (i < text.Length && IsIdentifierPart(text[i]))
            {
                throw new SqlExpressionException($"'{text.Substring(start, i - start + 1)}' at position {start + 1} is not a number");
            }

            return text.Substring(start, i - start);
        }

        private static string ReadSymbol(string text, ref int i)
        {
            if (i + 1 < text.Length)
            {
                var pair = text.Substring(i, 2);
                foreach (var symbol in TwoCharSymbols)
                {
                    if (symbol == pair)
                    {
                        i += 2;
                        return symbol;
                    }
                }
            }

            var c = text[i];
            if (OneCharSymbols.IndexOf(c) < 0)
            {
                throw new SqlExpressionException($"The character '{c}' at position {i + 1} is not allowed");
            }

            i++;
            return c.ToString();
        }
    }
}
