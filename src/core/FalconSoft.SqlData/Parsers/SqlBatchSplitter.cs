using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace FalconSoft.SqlData.Parsers
{
    /// <summary>One batch of a script: the text between two <c>GO</c> separators.</summary>
    public sealed class SqlBatch
    {
        public string Sql { get; set; }

        /// <summary>1-based line of the script where the batch starts (blank leading lines included).</summary>
        public int StartLine { get; set; }

        /// <summary>1-based line of the script where the batch ends (inclusive).</summary>
        public int EndLine { get; set; }

        /// <summary>How many times to run the batch (<c>GO n</c>); 1 by default.</summary>
        public int RepeatCount { get; set; } = 1;
    }

    /// <summary>
    /// Splits a script into batches on <c>GO</c> lines the way SSMS / sqlcmd do: <c>GO</c> must be alone on
    /// its line, optionally followed by a repeat count and a <c>--</c> comment, and is ignored inside
    /// <c>/* */</c> block comments. Whitespace-only batches are dropped; line numbers are preserved so that
    /// a line reported by the server for a batch can be mapped back to the script.
    /// </summary>
    public static class SqlBatchSplitter
    {
        private static readonly Regex GoLine = new Regex(@"^\s*GO(?:\s+(\d+))?\s*(?:--.*)?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static IList<SqlBatch> Split(string script)
        {
            var batches = new List<SqlBatch>();
            if (string.IsNullOrEmpty(script))
            {
                return batches;
            }

            var lines = script.Split('\n');
            var buffer = new StringBuilder();
            var bufferedLines = 0;
            var startLine = 1;
            var commentDepth = 0;

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                var lineNumber = i + 1;

                if (commentDepth == 0)
                {
                    var go = GoLine.Match(line);
                    if (go.Success)
                    {
                        AddBatch(batches, buffer, startLine, lineNumber - 1, ParseRepeatCount(go.Groups[1].Value));
                        buffer.Clear();
                        bufferedLines = 0;
                        startLine = lineNumber + 1;
                        continue;
                    }
                }

                if (bufferedLines > 0)
                {
                    buffer.Append('\n');
                }

                buffer.Append(line);
                bufferedLines++;
                commentDepth = UpdateCommentDepth(line, commentDepth);
            }

            AddBatch(batches, buffer, startLine, lines.Length, 1);
            return batches;
        }

        private static void AddBatch(ICollection<SqlBatch> batches, StringBuilder buffer, int startLine, int endLine, int repeatCount)
        {
            var sql = buffer.ToString();
            if (string.IsNullOrWhiteSpace(sql))
            {
                return;
            }

            batches.Add(new SqlBatch { Sql = sql, StartLine = startLine, EndLine = endLine, RepeatCount = repeatCount });
        }

        private static int ParseRepeatCount(string value) =>
            int.TryParse(value, out var count) && count > 1 ? count : 1;

        /// <summary>
        /// Tracks nested <c>/* */</c> comments across lines. Outside a block comment, <c>--</c> ends the
        /// scan of the line and single-quoted strings are skipped so a <c>/*</c> inside a literal does not
        /// open a comment. Strings spanning lines are not tracked.
        /// </summary>
        private static int UpdateCommentDepth(string line, int depth)
        {
            var inString = false;
            const char quote = (char)39;

            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                var next = i + 1 < line.Length ? line[i + 1] : (char)0;

                if (depth == 0)
                {
                    if (inString)
                    {
                        if (c == quote)
                        {
                            inString = false;
                        }
                        continue;
                    }

                    if (c == quote)
                    {
                        inString = true;
                        continue;
                    }

                    if (c == '-' && next == '-')
                    {
                        break;
                    }
                }

                if (c == '/' && next == '*')
                {
                    depth++;
                    i++;
                }
                else if (c == '*' && next == '/' && depth > 0)
                {
                    depth--;
                    i++;
                }
            }

            return depth;
        }
    }
}
