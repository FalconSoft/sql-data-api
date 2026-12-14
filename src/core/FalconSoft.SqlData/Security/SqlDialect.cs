using System;
using System.Globalization;
using System.Text;

namespace FalconSoft.SqlData.Security
{
    /// <summary>
    /// How one database vendor writes names and literals. Everything a request names goes through
    /// <see cref="QuoteIdentifier"/> and every inlined value through <see cref="QuoteLiteral"/>, so neither can
    /// end its own token.
    /// </summary>
    public abstract class SqlDialect
    {
        public static readonly SqlDialect SqlServer = new SqlServerDialect();
        public static readonly SqlDialect PostgreSql = new PostgreSqlDialect();
        public static readonly SqlDialect SybaseAse = new SybaseAseDialect();

        /// <summary>Schema of an object named without one.</summary>
        public abstract string DefaultSchema { get; }

        /// <summary>
        /// True where <c>[name]</c> is not the vendor's own quoting: the web app still writes it, and a plain name
        /// in brackets is then read as if it were written without them.
        /// </summary>
        public virtual bool BracketsAreForeign => false;

        /// <summary>
        /// Quotes a name. <paramref name="exact"/> is false for a name the caller wrote without quotes, which is
        /// folded the way the server would fold it.
        /// </summary>
        public abstract string QuoteIdentifier(string name, bool exact = true);

        /// <summary>A string literal. <paramref name="unicode"/> keeps an <c>N'...'</c> prefix where the vendor has one.</summary>
        public abstract string QuoteLiteral(string text, bool unicode = false);

        /// <summary>The alias part of a select item, with its leading space.</summary>
        public virtual string ColumnAlias(string name, bool exact = true) => " AS " + QuoteIdentifier(name, exact);

        public virtual string FormatBoolean(bool value) => value ? "1" : "0";

        /// <summary><c>schema.name</c>, both quoted exactly as given.</summary>
        public string QuoteObjectName(string schemaName, string objectName) =>
            string.IsNullOrWhiteSpace(schemaName)
                ? QuoteIdentifier(objectName)
                : $"{QuoteIdentifier(schemaName)}.{QuoteIdentifier(objectName)}";

        /// <summary>The name a stored procedure is called by (the command text of a procedure call).</summary>
        public virtual string QuoteProcedureName(string schemaName, string objectName) => QuoteObjectName(schemaName, objectName);

        /// <summary>Letters, digits and underscores only, not starting with a digit: a name that needs no quotes.</summary>
        protected static bool IsPlainName(string name)
        {
            if (string.IsNullOrEmpty(name) || !(IsAsciiLetter(name[0]) || name[0] == '_'))
            {
                return false;
            }

            foreach (var c in name)
            {
                if (!(IsAsciiLetter(c) || (c >= '0' && c <= '9') || c == '_'))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        /// <summary>A value written into the statement (the <c>IN</c> lists of the vendors without a list parameter).</summary>
        public string FormatLiteral(object value)
        {
            switch (value)
            {
                case null:
                    return "NULL";
                case string text:
                    return QuoteLiteral(text);
                case bool flag:
                    return FormatBoolean(flag);
                case DateTime date:
                    return QuoteLiteral(date.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
                case double number when double.IsNaN(number) || double.IsInfinity(number):
                    throw new SqlExpressionException("A value in the list is not a number");
                case float single when float.IsNaN(single) || float.IsInfinity(single):
                    throw new SqlExpressionException("A value in the list is not a number");
                case sbyte _:
                case byte _:
                case short _:
                case ushort _:
                case int _:
                case uint _:
                case long _:
                case ulong _:
                case float _:
                case double _:
                case decimal _:
                    return ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);
                default:
                    return QuoteLiteral(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
            }
        }

        protected static void ValidateIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new SqlExpressionException("A name is empty");
            }

            if (name.Length > 128)
            {
                throw new SqlExpressionException("A name is longer than 128 characters");
            }

            foreach (var c in name)
            {
                if (char.IsControl(c))
                {
                    throw new SqlExpressionException("A name contains a control character");
                }
            }
        }

        protected static void ValidateLiteral(string text)
        {
            if (text != null && text.IndexOf('\0') >= 0)
            {
                throw new SqlExpressionException("A text value contains a NUL character");
            }
        }

        private sealed class SqlServerDialect : SqlDialect
        {
            public override string DefaultSchema => "dbo";

            public override string QuoteIdentifier(string name, bool exact = true)
            {
                ValidateIdentifier(name);
                return "[" + name.Replace("]", "]]") + "]";
            }

            public override string QuoteLiteral(string text, bool unicode = false)
            {
                ValidateLiteral(text);
                return (unicode ? "N'" : "'") + (text ?? "").Replace("'", "''") + "'";
            }
        }

        private sealed class PostgreSqlDialect : SqlDialect
        {
            public override string DefaultSchema => "public";

            public override bool BracketsAreForeign => true;

            public override string QuoteIdentifier(string name, bool exact = true)
            {
                ValidateIdentifier(name);
                return "\"" + (exact ? name : FoldAscii(name)).Replace("\"", "\"\"") + "\"";
            }

            public override string QuoteLiteral(string text, bool unicode = false)
            {
                ValidateLiteral(text);
                text = text ?? "";

                // A backslash is an escape character when standard_conforming_strings is off. The E'' form
                // means the same under either setting, so the literal cannot be ended early.
                return text.IndexOf('\\') >= 0
                    ? "E'" + text.Replace("\\", "\\\\").Replace("'", "''") + "'"
                    : "'" + text.Replace("'", "''") + "'";
            }

            public override string FormatBoolean(bool value) => value ? "TRUE" : "FALSE";

            /// <summary>The server folds only A-Z of an unquoted name in a UTF-8 database.</summary>
            private static string FoldAscii(string name)
            {
                var folded = new StringBuilder(name.Length);
                foreach (var c in name)
                {
                    folded.Append(c >= 'A' && c <= 'Z' ? (char)(c + 32) : c);
                }

                return folded.ToString();
            }
        }

        private sealed class SybaseAseDialect : SqlDialect
        {
            public override string DefaultSchema => "dbo";

            public override string QuoteIdentifier(string name, bool exact = true)
            {
                ValidateIdentifier(name);

                // A bracketed name has no documented escape for its own delimiters, so they are refused
                if (name.IndexOfAny(new[] { '[', ']', '"', '\'' }) >= 0)
                {
                    throw new SqlExpressionException($"The name '{name}' contains a character that cannot be quoted");
                }

                return "[" + name + "]";
            }

            public override string QuoteLiteral(string text, bool unicode = false)
            {
                ValidateLiteral(text);
                return "'" + (text ?? "").Replace("'", "''") + "'";
            }

            /// <summary>
            /// A procedure call is sent by name, not as SQL text, so a plain name (which the metadata gave us)
            /// goes without brackets, as it always has.
            /// </summary>
            public override string QuoteProcedureName(string schemaName, string objectName) =>
                IsPlainName(schemaName) && IsPlainName(objectName)
                    ? $"{schemaName}.{objectName}"
                    : base.QuoteProcedureName(schemaName, objectName);

            /// <summary>The column heading form the provider has always used: <c>expression 'heading'</c>.</summary>
            public override string ColumnAlias(string name, bool exact = true)
            {
                ValidateIdentifier(name);
                return " " + QuoteLiteral(name);
            }
        }
    }
}
