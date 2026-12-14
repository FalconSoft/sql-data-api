using FalconSoft.SqlData.ForPostgreSql.SqlCommands;
using FalconSoft.SqlData.ForSqlServer.SqlCommands;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Parsers;
using Microsoft.Data.SqlClient;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    /// <summary>
    /// A filter string all the way to SQL: how <c>and</c> / <c>or</c> and parentheses are applied, the bounds
    /// of <c>between</c>, and how <c>$top</c> / <c>$skip</c> are written per database.
    /// </summary>
    public class FilterQueryTests
    {
        private static FilterParser Parser => new FilterParser();

        private static string Normalize(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

        private static string Where(string filter, Dictionary<string, object> parameters = null)
        {
            var command = new SqlCommand();
            return Normalize(new SqlServerQueryCommandBuilder().CreateWhereCondition(Parser.Parse(filter, parameters), command.Parameters));
        }

        private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

        // ---- and / or --------------------------------------------------------------------------------------

        [Fact]
        public void AConnectorJoinsAConditionToTheOneBeforeIt()
        {
            var items = Parser.Parse("a = 1 or b = 2 and c = 3");

            Assert.Equal(3, items.Count);
            Assert.Null(items[0].AndOr);
            Assert.Equal(AndOr.Or, items[1].AndOr);
            Assert.Equal(AndOr.And, items[2].AndOr);
        }

        [Theory]
        [InlineData("a = 1 or b = 2", "[a] = @Value_0 OR [b] = @Value_1")]
        [InlineData("a = 1 OR b = 2 AND c = 3", "[a] = @Value_0 OR [b] = @Value_1 AND [c] = @Value_2")]
        [InlineData("a = 1 and b = 2 or c = 3", "[a] = @Value_0 AND [b] = @Value_1 OR [c] = @Value_2")]
        [InlineData("a = 1 and b is null or c = 3", "[a] = @Value_0 AND [b] IS NULL OR [c] = @Value_2")]
        public void ConditionsAreJoinedAsWritten(string filter, string expected)
        {
            Assert.Equal(expected, Where(filter));
        }

        [Theory]
        [InlineData("a = 1 and (b = 2 or c = 3)", "[a] = @Value_0 AND ([b] = @Value_1 OR [c] = @Value_2)")]
        [InlineData("(a = 1 or b = 2) and c = 3", "([a] = @Value_0 OR [b] = @Value_1) AND [c] = @Value_2")]
        [InlineData("(a = 1)", "([a] = @Value_0)")]
        [InlineData("((a = 1 or b = 2) and c = 3) or d = 4", "(([a] = @Value_0 OR [b] = @Value_1) AND [c] = @Value_2) OR [d] = @Value_3")]
        [InlineData("a = 1 and (b = 2 or (c = 3 and d = 4))", "[a] = @Value_0 AND ([b] = @Value_1 OR ([c] = @Value_2 AND [d] = @Value_3))")]
        [InlineData("(a = 1 or b = 2) and (c = 3 or d = 4)", "([a] = @Value_0 OR [b] = @Value_1) AND ([c] = @Value_2 OR [d] = @Value_3)")]
        public void ParenthesesGroupConditions(string filter, string expected)
        {
            Assert.Equal(expected, Where(filter));
        }

        [Fact]
        public void AParenthesisInsideAQuotedValueOrABracketedNameIsNotOne()
        {
            // what the grid sends for a saved filter next to a column filter: `(saved filter) AND column = value`
            var items = Parser.Parse("(name = 'a)' or code = '(') AND y = 2");

            Assert.Equal(3, items.Count);
            Assert.Equal("a)", items[0].Value);
            Assert.Equal("(", items[1].Value);
            Assert.Equal(1, items[1].CloseGroups);
            Assert.Equal("y", items[2].FieldName);

            Assert.Equal("(t.[It's (old)] = @Value_0) AND [y] = @Value_1", Where("(t.[It's (old)] = 1) and y = 2"));

            var inList = Where("(name in ('a)', 'b')) and y = 2");
            Assert.Contains("[name] IN (SELECT", inList);
            Assert.EndsWith(") AND [y] = @Value_1", inList);
        }

        [Fact]
        public void AGroupKeepsItsCountsOnItsFirstAndLastCondition()
        {
            var items = Parser.Parse("a = 1 and (b = 2 or c = 3)");

            Assert.Equal(0, items[0].OpenGroups);
            Assert.Equal(1, items[1].OpenGroups);
            Assert.Equal(AndOr.And, items[1].AndOr);
            Assert.Equal(AndOr.Or, items[2].AndOr);
            Assert.Equal(1, items[2].CloseGroups);
        }

        [Fact]
        public void ParenthesesBeforeAnOperatorAreStillAFieldExpression()
        {
            var items = Parser.Parse("(First + ', ' + Last) = 'Doe, John' or (a + b) * 2 > 5");

            Assert.Equal(2, items.Count);
            Assert.Equal("(First + ', ' + Last)", items[0].FieldName);
            Assert.Equal(0, items[0].OpenGroups);
            Assert.Equal("(a + b) * 2", items[1].FieldName);
            Assert.Equal(AndOr.Or, items[1].AndOr);
        }

        [Fact]
        public void LineBreaksSeparateConditions()
        {
            Assert.Equal("[a] = @Value_0 AND ([b] = @Value_1 OR [c] = @Value_2)", Where("a = 1\r\nand (b = 2\n\tor c = 3)"));
        }

        [Theory]
        [InlineData("a = 1 b = 2")]                 // no and / or between two conditions
        [InlineData("name = John Smith")]           // a text with a space needs quotes
        [InlineData("a =")]                         // no value
        [InlineData("a")]                           // no operator
        [InlineData("a = 1 and ()")]                // an empty group
        [InlineData("a is maybe")]
        public void RefusesAFilterItCannotRead(string filter)
        {
            Assert.Throws<FormatException>(() => Parser.Parse(filter));
        }

        [Fact]
        public void RefusesGroupsThatDoNotMatch()
        {
            var filters = new List<FilterItem>
            {
                new FilterItem { FieldName = "a", Operation = FilterOperation.Equal, Value = 1, OpenGroups = 1 }
            };

            Assert.Throws<FormatException>(() => new SqlServerQueryCommandBuilder().CreateWhereCondition(filters, new SqlCommand().Parameters));
        }

        // ---- between ---------------------------------------------------------------------------------------

        [Fact]
        public void BetweenIncludesBothBoundsOfANumberRange()
        {
            var items = Parser.Parse("quantity between [2, 10]");

            Assert.Equal(2, items.Count);
            Assert.Equal(FilterOperation.GreaterThanOrEqual, items[0].Operation);
            Assert.Equal(2d, items[0].Value);
            Assert.Equal(FilterOperation.LessThanOrEqual, items[1].Operation);
            Assert.Equal(10d, items[1].Value);
            Assert.Equal(AndOr.And, items[1].AndOr);
        }

        [Fact]
        public void BetweenExcludesTheUpperBoundOfADateRange()
        {
            var items = Parser.Parse("day between ['2026-01-01', '2026-02-01']");

            Assert.Equal(FilterOperation.GreaterThanOrEqual, items[0].Operation);
            Assert.Equal("2026-01-01", items[0].Value);
            Assert.Equal(FilterOperation.LessThan, items[1].Operation);
            Assert.Equal("2026-02-01", items[1].Value);
        }

        [Fact]
        public void BetweenDecidesByTheValueOfAParameter()
        {
            var numbers = Parser.Parse("q between [@p1, @p2]", new Dictionary<string, object> { ["p1"] = Json("1.5"), ["p2"] = Json("5") });
            var dates = Parser.Parse("d between [@p1, @p2]", new Dictionary<string, object> { ["p1"] = Json("\"2026-01-01\""), ["p2"] = Json("\"2026-02-01\"") });

            Assert.Equal(FilterOperation.LessThanOrEqual, numbers[1].Operation);
            Assert.Equal(FilterOperation.LessThan, dates[1].Operation);
        }

        [Fact]
        public void BetweenWithOneBoundFollowsTheSameRule()
        {
            var upToNumber = Parser.Parse("q between [@p1, @p2]", new Dictionary<string, object> { ["p1"] = null, ["p2"] = 10 });
            var upToDate = Parser.Parse("d between [@p1, @p2]", new Dictionary<string, object> { ["p1"] = null, ["p2"] = "2026-02-01" });
            var from = Parser.Parse("q between [@p1, @p2]", new Dictionary<string, object> { ["p1"] = 2, ["p2"] = null });

            Assert.Equal(FilterOperation.LessThanOrEqual, Assert.Single(upToNumber).Operation);
            Assert.Equal(FilterOperation.LessThan, Assert.Single(upToDate).Operation);
            Assert.Equal(FilterOperation.GreaterThanOrEqual, Assert.Single(from).Operation);
        }

        [Fact]
        public void BetweenKeepsTheConnectorOfItsCondition()
        {
            Assert.Equal(
                "[a] = @Value_0 OR [q] >= @Value_1 AND [q] <= @Value_2 OR [b] = @Value_3",
                Where("a = 1 or q between [2, 10] or b = 3"));
        }

        [Fact]
        public void BetweenNeedsAValue()
        {
            Assert.Throws<FormatException>(() => Parser.Parse("q between [@p1, @p2]", new Dictionary<string, object> { ["p1"] = null, ["p2"] = "" }));
        }

        // ---- $top / $skip ----------------------------------------------------------------------------------

        private static QueryInfo Query(int? top, int? skip, bool sorted = true, bool distinct = false)
        {
            return new QueryInfo
            {
                SchemaName = "dbo",
                TableOrViewName = "Orders",
                LimitRowsCount = top,
                OffsetRowsCount = skip,
                Distinct = distinct,
                OrderBy = sorted ? new List<SortItem> { new SortItem { FieldName = "Id" } } : null
            };
        }

        private static string SqlServer(QueryInfo query)
        {
            var command = new SqlCommand();
            new SqlServerQueryCommandBuilder().Build(command, query);
            return Normalize(command.CommandText);
        }

        private static string PostgreSql(QueryInfo query)
        {
            var command = new NpgsqlCommand();
            new PostgreSqlQueryCommandBuilder().Build(command, query);
            return Normalize(command.CommandText);
        }

        [Fact]
        public void SqlServerKeepsTopWhileNothingIsSkipped()
        {
            var sql = SqlServer(Query(top: 10, skip: null));

            Assert.StartsWith("select TOP 10 * from dbo.[Orders]", sql);
            Assert.DoesNotContain("OFFSET", sql);
            Assert.Equal(sql, SqlServer(Query(top: 10, skip: 0)));
        }

        [Fact]
        public void SqlServerSkipsRowsWithOffsetAndFetch()
        {
            var sql = SqlServer(Query(top: 10, skip: 20));

            Assert.DoesNotContain("TOP", sql);
            Assert.EndsWith("order by [Id] ASC OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY", sql);
            Assert.EndsWith("order by [Id] ASC OFFSET 20 ROWS", SqlServer(Query(top: null, skip: 20)));
        }

        [Fact]
        public void SqlServerGivesAnUnsortedQueryASortOrderToSkipRows()
        {
            Assert.EndsWith("order by (SELECT NULL) OFFSET 5 ROWS FETCH NEXT 10 ROWS ONLY", SqlServer(Query(top: 10, skip: 5, sorted: false)));
            Assert.EndsWith("order by 1 OFFSET 5 ROWS", SqlServer(Query(top: null, skip: 5, sorted: false, distinct: true)));
        }

        [Fact]
        public void PostgreSqlWritesLimitAndOffset()
        {
            Assert.EndsWith("LIMIT 10 OFFSET 20", PostgreSql(Query(top: 10, skip: 20)));
            Assert.EndsWith("ASC OFFSET 20", PostgreSql(Query(top: null, skip: 20)));
            Assert.EndsWith("LIMIT 10", PostgreSql(Query(top: 10, skip: null)));
            Assert.EndsWith("from dbo.Orders", PostgreSql(Query(top: null, skip: null, sorted: false)));
        }
    }
}
