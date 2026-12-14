using System;
using System.Collections.Generic;
using System.Linq;

namespace FalconSoft.SqlData.Security
{
    /// <summary>One item of a select list, already written for the target database.</summary>
    internal sealed class SafeSelectItem
    {
        /// <summary>The expression, without its alias.</summary>
        public string Sql { get; set; }

        /// <summary>The alias part (with its leading space), or empty.</summary>
        public string AliasSql { get; set; } = "";

        public bool IsGroupBy { get; set; }

        public bool IsStar { get; set; }
    }

    internal sealed class SafeSelectList
    {
        public bool Distinct { get; set; }

        public List<SafeSelectItem> Items { get; } = new List<SafeSelectItem>();
    }

    internal sealed class SafeObjectName
    {
        /// <summary>Null when the name was written without a schema.</summary>
        public string SchemaName { get; set; }

        public string ObjectName { get; set; }
    }

    /// <summary>
    /// The safe expression grammar: reads an expression a caller wrote and writes it again for the target
    /// database. Nothing of the input is copied through: names are always quoted, text values are escaped again,
    /// operators, functions and types come from the lists below, and every operation is put in parentheses.
    /// What the grammar does not know (a subquery, a statement, a comment, a variable, a function or type that
    /// is not listed, a name of three parts) is an error, so the result can only be an expression over the
    /// tables of the query it is placed in.
    ///
    /// <code>
    /// expression := and ( OR and )*
    /// and        := not ( AND not )*
    /// not        := NOT not | predicate
    /// predicate  := sum [ compare sum | IS [NOT] NULL | [NOT] (LIKE | ILIKE) sum [ESCAPE text]
    ///                   | [NOT] IN ( list ) | [NOT] BETWEEN sum AND sum ]
    /// sum        := product ( (+ | - | ||) product )*
    /// product    := unary ( (* | / | %) unary )*
    /// unary      := (+ | -) unary | primary ( :: type )*
    /// primary    := number | text | NULL | TRUE | FALSE | column | ( expression ) | CASE ... END
    ///             | CAST ( expression AS type ) | CONVERT ( type , expression [, style] )
    ///             | EXTRACT ( part FROM expression ) | function ( [DISTINCT] list ) [ OVER ( ... ) ]
    /// column     := name [ . name ]
    /// </code>
    /// </summary>
    internal sealed class SafeSqlCompiler
    {
        private const int MaxDepth = 40;

        private static HashSet<string> Words(string list) =>
            new HashSet<string>(list.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

        // The lists are matched without case and the text written out is always the list's own entry, never the caller's.

        /// <summary>
        /// Functions that only compute over their arguments. Left out on purpose: anything that reads files, runs
        /// SQL, reaches another server, waits, reports on the server or its users, and the functions that build
        /// a text of a chosen length (REPLICATE, REPEAT, SPACE, LPAD, RPAD).
        /// </summary>
        private static readonly HashSet<string> Functions = Words(@"
            COUNT COUNT_BIG SUM AVG MIN MAX STDEV STDEVP VAR VARP STDDEV STDDEV_POP STDDEV_SAMP VARIANCE VAR_POP VAR_SAMP
            STRING_AGG BOOL_AND BOOL_OR EVERY
            ROW_NUMBER RANK DENSE_RANK NTILE LAG LEAD FIRST_VALUE LAST_VALUE
            LEN LENGTH CHAR_LENGTH CHARACTER_LENGTH DATALENGTH UPPER LOWER LTRIM RTRIM TRIM BTRIM SUBSTRING SUBSTR LEFT RIGHT
            REPLACE CHARINDEX PATINDEX STRPOS CONCAT CONCAT_WS REVERSE STUFF INITCAP TRANSLATE SPLIT_PART ASCII UNICODE CHAR NCHAR CHR STR
            FORMAT TO_CHAR TO_DATE TO_NUMBER TO_TIMESTAMP
            ISNULL COALESCE NULLIF IIF CHOOSE GREATEST LEAST ISNUMERIC ISDATE
            ABS ROUND FLOOR CEILING CEIL SIGN POWER SQRT SQUARE EXP LOG LOG10 LN MOD PI TRUNC
            GETDATE GETUTCDATE SYSDATETIME SYSUTCDATETIME NOW YEAR MONTH DAY EOMONTH DATEFROMPARTS DATE_TRUNC DATE_PART AGE MAKE_DATE
            JSON_VALUE JSON_QUERY ISJSON JSON_EXTRACT_PATH_TEXT JSONB_EXTRACT_PATH_TEXT");

        /// <summary>Functions whose first argument is a date part keyword, not an expression.</summary>
        private static readonly HashSet<string> DatePartFunctions = Words("DATEADD DATEDIFF DATEDIFF_BIG DATEPART DATENAME DATETRUNC");

        private static readonly HashSet<string> DateParts = Words(@"
            year yy yyyy quarter qq q month mm m dayofyear dy y day dd d week wk ww weekday dw hour hh minute mi n second ss s
            millisecond ms microsecond mcs nanosecond ns iso_week isowk isoww
            epoch dow doy isodow isoyear century decade millennium milliseconds microseconds");

        private static readonly HashSet<string> Types = Words(@"
            int integer bigint smallint tinyint bit boolean bool decimal numeric money smallmoney float real float4 float8 int2 int4 int8
            date time datetime datetime2 smalldatetime datetimeoffset timestamp timestamptz interval
            char nchar varchar nvarchar text uniqueidentifier uuid");

        /// <summary>Keywords that stand for a value without parentheses.</summary>
        private static readonly HashSet<string> ValueKeywords = Words("NULL TRUE FALSE CURRENT_TIMESTAMP CURRENT_DATE CURRENT_TIME LOCALTIMESTAMP");

        /// <summary>
        /// Words that start or continue a statement or a clause. Unquoted they are never a column, so the caller
        /// gets a clear message; a column that really has such a name is written in quotes.
        /// </summary>
        private static readonly HashSet<string> Reserved = Words(@"
            SELECT FROM WHERE GROUP HAVING ORDER UNION EXCEPT INTERSECT JOIN ON INTO VALUES WITH
            INSERT UPDATE DELETE MERGE DROP CREATE ALTER TRUNCATE EXEC EXECUTE DECLARE SET GRANT REVOKE USE GO
            AND OR NOT IS IN LIKE ILIKE BETWEEN ESCAPE CASE WHEN THEN ELSE END AS DISTINCT OVER PARTITION BY ASC DESC
            EXISTS ANY ALL SOME");

        private readonly SqlDialect _dialect;
        private List<SqlToken> _tokens;
        private int _position;
        private int _depth;

        public SafeSqlCompiler(SqlDialect dialect)
        {
            _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        }

        // ---- entry points ---------------------------------------------------------------------------------

        /// <summary>A value or a condition, e.g. a custom column, a filter field or a join condition.</summary>
        public string CompileExpression(string text)
        {
            Start(text);
            var sql = ParseExpression();
            ExpectEnd();
            return sql;
        }

        /// <summary><c>[DISTINCT] item, item, ...</c> where an item is <c>[groupby|] expression [[AS] alias]</c>, <c>*</c> or <c>alias.*</c>.</summary>
        public SafeSelectList CompileSelectList(string text)
        {
            var list = new SafeSelectList();
            if (string.IsNullOrWhiteSpace(text))
            {
                return list;
            }

            Start(text);

            if (Peek.IsWord("DISTINCT"))
            {
                Next();
                list.Distinct = true;
                if (Peek.Kind == SqlTokenKind.End)
                {
                    return list;
                }
            }

            do
            {
                list.Items.Add(ParseSelectItem());
            }
            while (Take(","));

            ExpectEnd();
            return list;
        }

        /// <summary><c>column [ASC | DESC], ...</c>, each written as <c>"column" ASC</c>.</summary>
        public IList<string> CompileOrderBy(string text)
        {
            var items = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return items;
            }

            Start(text);

            do
            {
                var column = ParseColumn();
                var direction = TakeWord("DESC") ? "DESC" : "ASC";
                if (direction == "ASC")
                {
                    TakeWord("ASC");
                }

                items.Add($"{column} {direction}");
            }
            while (Take(","));

            ExpectEnd();
            return items;
        }

        /// <summary>A column, <c>name</c> or <c>alias.name</c>, and nothing else.</summary>
        public string CompileColumn(string text)
        {
            Start(text);
            var sql = ParseColumn();
            ExpectEnd();
            return sql;
        }

        /// <summary>One name, e.g. a table alias.</summary>
        public string CompileName(string text)
        {
            Start(text);
            var token = Next();
            if (!token.IsName)
            {
                throw Unexpected(token, "A name");
            }

            ExpectEnd();
            return Quote(token);
        }

        /// <summary><c>name</c> or <c>schema.name</c>, returned as written (without quotes) for a metadata lookup.</summary>
        public SafeObjectName ParseObjectName(string text)
        {
            Start(text);
            var first = Next();
            if (!first.IsName)
            {
                throw Unexpected(first, "A table name");
            }

            var name = new SafeObjectName { ObjectName = first.Text };
            if (Take("."))
            {
                var second = Next();
                if (!second.IsName)
                {
                    throw Unexpected(second, "A table name");
                }

                name.SchemaName = first.Text;
                name.ObjectName = second.Text;
            }

            ExpectEnd();
            return name;
        }

        // ---- select list ----------------------------------------------------------------------------------

        private SafeSelectItem ParseSelectItem()
        {
            var item = new SafeSelectItem();

            // The data API marks a GROUP BY expression with the prefix `groupby|`
            if (Peek.IsWord("GROUPBY") && PeekAt(1).Is("|"))
            {
                Next();
                Next();
                item.IsGroupBy = true;
            }

            if (Peek.Is("*") || (Peek.IsName && PeekAt(1).Is(".") && PeekAt(2).Is("*")))
            {
                if (item.IsGroupBy)
                {
                    throw Error("'*' cannot be grouped by");
                }

                item.IsStar = true;
                if (Peek.Is("*"))
                {
                    Next();
                    item.Sql = "*";
                }
                else
                {
                    var alias = Next();
                    Next();
                    Next();
                    item.Sql = Quote(alias) + ".*";
                }

                return item;
            }

            item.Sql = ParseExpression();

            var hasAs = TakeWord("AS");
            if (Peek.IsName)
            {
                var alias = Next();
                item.AliasSql = _dialect.ColumnAlias(alias.Text, IsExact(alias));
            }
            else if (hasAs)
            {
                throw Unexpected(Peek, "A column name after AS");
            }

            return item;
        }

        // ---- expressions ----------------------------------------------------------------------------------

        private string ParseExpression()
        {
            if (++_depth > MaxDepth)
            {
                throw Error("The expression is nested too deeply");
            }

            var left = ParseAnd();
            while (TakeWord("OR"))
            {
                left = $"({left} OR {ParseAnd()})";
            }

            _depth--;
            return left;
        }

        private string ParseAnd()
        {
            var left = ParseNot();
            while (TakeWord("AND"))
            {
                left = $"({left} AND {ParseNot()})";
            }

            return left;
        }

        private string ParseNot()
        {
            if (!Peek.IsWord("NOT"))
            {
                return ParsePredicate();
            }

            if (++_depth > MaxDepth)
            {
                throw Error("The expression is nested too deeply");
            }

            Next();
            var operand = ParseNot();
            _depth--;
            return $"(NOT {operand})";
        }

        private string ParsePredicate()
        {
            var left = ParseSum();
            var token = Peek;

            if (token.Kind == SqlTokenKind.Symbol)
            {
                var comparison = ToComparison(token.Text);
                if (comparison == null)
                {
                    return left;
                }

                Next();
                return $"({left} {comparison} {ParseSum()})";
            }

            if (token.IsWord("IS"))
            {
                Next();
                var not = TakeWord("NOT") ? "NOT " : "";
                if (!TakeWord("NULL"))
                {
                    throw Unexpected(Peek, "NULL");
                }

                return $"({left} IS {not}NULL)";
            }

            var negation = "";
            if (token.IsWord("NOT") && (PeekAt(1).IsWord("LIKE") || PeekAt(1).IsWord("ILIKE") || PeekAt(1).IsWord("IN") || PeekAt(1).IsWord("BETWEEN")))
            {
                Next();
                negation = "NOT ";
                token = Peek;
            }

            if (token.IsWord("LIKE") || token.IsWord("ILIKE"))
            {
                Next();
                var pattern = ParseSum();
                var escape = "";
                if (TakeWord("ESCAPE"))
                {
                    var character = Next();
                    if (character.Kind != SqlTokenKind.String)
                    {
                        throw Unexpected(character, "A text value after ESCAPE");
                    }

                    escape = " ESCAPE " + _dialect.QuoteLiteral(character.Text);
                }

                return $"({left} {negation}{(token.IsWord("ILIKE") ? "ILIKE" : "LIKE")} {pattern}{escape})";
            }

            if (token.IsWord("IN"))
            {
                Next();
                Expect("(");
                var items = ParseList();
                Expect(")");
                return $"({left} {negation}IN ({items}))";
            }

            if (token.IsWord("BETWEEN"))
            {
                Next();
                var low = ParseSum();
                if (!TakeWord("AND"))
                {
                    throw Unexpected(Peek, "AND");
                }

                return $"({left} {negation}BETWEEN {low} AND {ParseSum()})";
            }

            return left;
        }

        private static string ToComparison(string symbol)
        {
            switch (symbol)
            {
                case "=":
                case "<":
                case "<=":
                case ">":
                case ">=":
                case "<>":
                    return symbol;
                case "!=":
                    return "<>";
                default:
                    return null;
            }
        }

        private string ParseSum()
        {
            var left = ParseProduct();
            while (Peek.Is("+") || Peek.Is("-") || Peek.Is("||"))
            {
                var op = Next().Text;
                left = $"({left} {op} {ParseProduct()})";
            }

            return left;
        }

        private string ParseProduct()
        {
            var left = ParseUnary();
            while (Peek.Is("*") || Peek.Is("/") || Peek.Is("%"))
            {
                var op = Next().Text;
                left = $"({left} {op} {ParseUnary()})";
            }

            return left;
        }

        private string ParseUnary()
        {
            if (Peek.Is("+") || Peek.Is("-"))
            {
                if (++_depth > MaxDepth)
                {
                    throw Error("The expression is nested too deeply");
                }

                var negative = Next().Text == "-";
                var operand = ParseUnary();
                _depth--;

                // Always in parentheses: two signs in a row must never meet as "--"
                return negative ? $"(-{operand})" : operand;
            }

            var value = ParsePrimary();
            while (Take("::"))
            {
                value = $"CAST({value} AS {ParseType()})";
            }

            return value;
        }

        private string ParsePrimary()
        {
            var token = Peek;
            switch (token.Kind)
            {
                case SqlTokenKind.Number:
                    Next();
                    return token.Text;

                case SqlTokenKind.String:
                    Next();
                    return _dialect.QuoteLiteral(token.Text, token.Flag);

                case SqlTokenKind.QuotedIdentifier:
                    return ParseColumn();

                case SqlTokenKind.Identifier:
                    return ParseWord();

                case SqlTokenKind.Symbol when token.Text == "(":
                    Next();
                    // What comes back is one value or already in parentheses
                    var inner = ParseExpression();
                    Expect(")");
                    return inner;

                default:
                    throw Unexpected(token, "A value");
            }
        }

        /// <summary>An unquoted word where a value is expected: a keyword, a function call or a column.</summary>
        private string ParseWord()
        {
            var token = Peek;

            if (token.IsWord("CASE"))
            {
                return ParseCase();
            }

            if (PeekAt(1).Is("("))
            {
                return ParseCall();
            }

            if (ValueKeywords.TryGetValue(token.Text, out var keyword))
            {
                Next();
                return keyword;
            }

            if (Reserved.Contains(token.Text))
            {
                throw Error($"'{token.Text}' at position {token.Position + 1} is not allowed here: queries inside an expression and statements are not supported. " +
                    "Write a column of that name in quotes");
            }

            return ParseColumn();
        }

        private string ParseColumn()
        {
            var first = Next();
            if (!first.IsName)
            {
                throw Unexpected(first, "A column name");
            }

            var sql = Quote(first);
            if (!Take("."))
            {
                return sql;
            }

            var second = Next();
            if (!second.IsName)
            {
                throw Unexpected(second, "A column name after '.'");
            }

            if (Peek.Is("."))
            {
                throw Error($"The name at position {first.Position + 1} has more than two parts: only 'column' and 'alias.column' are allowed");
            }

            return sql + "." + Quote(second);
        }

        private string ParseCase()
        {
            Next();
            var sql = "CASE";

            if (!Peek.IsWord("WHEN"))
            {
                sql += " " + ParseExpression();
            }

            if (!Peek.IsWord("WHEN"))
            {
                throw Unexpected(Peek, "WHEN");
            }

            while (TakeWord("WHEN"))
            {
                var condition = ParseExpression();
                if (!TakeWord("THEN"))
                {
                    throw Unexpected(Peek, "THEN");
                }

                sql += $" WHEN {condition} THEN {ParseExpression()}";
            }

            if (TakeWord("ELSE"))
            {
                sql += " ELSE " + ParseExpression();
            }

            if (!TakeWord("END"))
            {
                throw Unexpected(Peek, "END");
            }

            return $"({sql} END)";
        }

        private string ParseCall()
        {
            var nameToken = Next();
            var name = nameToken.Text.ToUpperInvariant();
            Expect("(");

            string sql;
            if (name == "CAST" || name == "TRY_CAST")
            {
                var value = ParseExpression();
                if (!TakeWord("AS"))
                {
                    throw Unexpected(Peek, "AS");
                }

                sql = $"{name}({value} AS {ParseType()})";
                Expect(")");
            }
            else if (name == "CONVERT" || name == "TRY_CONVERT")
            {
                var type = ParseType();
                Expect(",");
                sql = $"{name}({type}, {ParseExpression()}";
                if (Take(","))
                {
                    sql += ", " + ExpectInteger("A style number");
                }

                Expect(")");
                sql += ")";
            }
            else if (name == "EXTRACT")
            {
                var part = ExpectDatePart();
                if (!TakeWord("FROM"))
                {
                    throw Unexpected(Peek, "FROM");
                }

                sql = $"EXTRACT({part} FROM {ParseExpression()})";
                Expect(")");
            }
            else if (DatePartFunctions.TryGetValue(name, out var datePartFunction))
            {
                var part = ExpectDatePart();
                Expect(",");
                sql = $"{datePartFunction}({part}, {ParseList()})";
                Expect(")");
            }
            else if (!Functions.TryGetValue(name, out name))
            {
                throw Error($"The function '{nameToken.Text}' at position {nameToken.Position + 1} is not allowed");
            }
            else if (Take(")"))
            {
                sql = name + "()";
            }
            else if (Peek.Is("*"))
            {
                if (name != "COUNT" && name != "COUNT_BIG")
                {
                    throw Error($"'*' is allowed only in COUNT(*), not in {name}");
                }

                Next();
                Expect(")");
                sql = name + "(*)";
            }
            else
            {
                var distinct = TakeWord("DISTINCT") ? "DISTINCT " : "";
                sql = $"{name}({distinct}{ParseList()})";
                Expect(")");
            }

            return Peek.IsWord("OVER") ? sql + ParseOver() : sql;
        }

        /// <summary><c>OVER ( [PARTITION BY list] [ORDER BY expression [ASC | DESC], ...] )</c>, no frame clause.</summary>
        private string ParseOver()
        {
            Next();
            Expect("(");
            var parts = new List<string>();

            if (TakeWord("PARTITION"))
            {
                ExpectBy();
                parts.Add("PARTITION BY " + ParseList());
            }

            if (TakeWord("ORDER"))
            {
                ExpectBy();
                var sort = new List<string>();
                do
                {
                    var value = ParseExpression();
                    var direction = TakeWord("DESC") ? "DESC" : "ASC";
                    if (direction == "ASC")
                    {
                        TakeWord("ASC");
                    }

                    sort.Add($"{value} {direction}");
                }
                while (Take(","));

                parts.Add("ORDER BY " + string.Join(", ", sort));
            }

            Expect(")");
            return $" OVER ({string.Join(" ", parts)})";
        }

        private void ExpectBy()
        {
            if (!TakeWord("BY"))
            {
                throw Unexpected(Peek, "BY");
            }
        }

        private string ParseList()
        {
            var items = new List<string>();
            do
            {
                items.Add(ParseExpression());
            }
            while (Take(","));

            return string.Join(", ", items);
        }

        private string ParseType()
        {
            var token = Next();
            if (token.Kind != SqlTokenKind.Identifier)
            {
                throw Unexpected(token, "A type name");
            }

            string name;
            if (token.IsWord("double") && TakeWord("precision"))
            {
                name = "double precision";
            }
            else if (!Types.TryGetValue(token.Text, out name))
            {
                throw Error($"The type '{token.Text}' at position {token.Position + 1} is not allowed");
            }

            if (!Take("("))
            {
                return name;
            }

            var sizes = new List<string>();
            do
            {
                sizes.Add(TakeWord("max") ? "max" : ExpectInteger("A size"));
            }
            while (Take(","));

            Expect(")");
            if (sizes.Count > 2)
            {
                throw Error($"The type '{token.Text}' has too many sizes");
            }

            return $"{name}({string.Join(", ", sizes)})";
        }

        private string ExpectDatePart()
        {
            var token = Next();
            if (token.Kind != SqlTokenKind.Identifier || !DateParts.TryGetValue(token.Text, out var part))
            {
                throw Unexpected(token, "A date part such as year, month or day");
            }

            return part;
        }

        private string ExpectInteger(string what)
        {
            var token = Next();
            if (token.Kind != SqlTokenKind.Number || !token.Text.All(c => c >= '0' && c <= '9'))
            {
                throw Unexpected(token, what);
            }

            return token.Text;
        }

        // ---- tokens ---------------------------------------------------------------------------------------

        private void Start(string text)
        {
            _tokens = SqlTokenizer.Tokenize(text);
            _position = 0;
            _depth = 0;

            if (Peek.Kind == SqlTokenKind.End)
            {
                throw new SqlExpressionException("An expression is empty");
            }
        }

        private SqlToken Peek => _tokens[_position];

        private SqlToken PeekAt(int offset) => _tokens[Math.Min(_position + offset, _tokens.Count - 1)];

        /// <summary>The current token; the cursor moves on unless it is the end.</summary>
        private SqlToken Next()
        {
            var token = _tokens[_position];
            if (token.Kind != SqlTokenKind.End)
            {
                _position++;
            }

            return token;
        }

        private bool Take(string symbol)
        {
            if (!Peek.Is(symbol))
            {
                return false;
            }

            _position++;
            return true;
        }

        private bool TakeWord(string word)
        {
            if (!Peek.IsWord(word))
            {
                return false;
            }

            _position++;
            return true;
        }

        private void Expect(string symbol)
        {
            if (!Take(symbol))
            {
                throw Unexpected(Peek, $"'{symbol}'");
            }
        }

        private void ExpectEnd()
        {
            if (Peek.Kind != SqlTokenKind.End)
            {
                throw Unexpected(Peek, "The end of the expression");
            }
        }

        /// <summary>
        /// A name in the vendor's own quotes is taken as written. An unquoted one is folded like the server
        /// folds it, and so is a plain name in square brackets where brackets are not the vendor's quotes.
        /// </summary>
        private bool IsExact(SqlToken token)
        {
            if (token.Kind != SqlTokenKind.QuotedIdentifier)
            {
                return false;
            }

            return !(token.Flag && _dialect.BracketsAreForeign && IsPlainName(token.Text));
        }

        private static bool IsPlainName(string name)
        {
            if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_'))
            {
                return false;
            }

            return name.All(c => char.IsLetterOrDigit(c) || c == '_');
        }

        private string Quote(SqlToken token) => _dialect.QuoteIdentifier(token.Text, IsExact(token));

        private static SqlExpressionException Error(string message) => new SqlExpressionException(message);

        private static SqlExpressionException Unexpected(SqlToken token, string expected)
        {
            var found = token.Kind == SqlTokenKind.End ? "the end of the expression" : $"'{token.Text}' at position {token.Position + 1}";
            return new SqlExpressionException($"{expected} is expected, found {found}");
        }
    }
}
