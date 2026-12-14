using FalconSoft.SqlData.Security;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    /// <summary>The safe expression grammar: what it accepts is written again, what it does not know is an error.</summary>
    public class SafeSqlCompilerTests
    {
        private static SafeSqlCompiler SqlServer => new SafeSqlCompiler(SqlDialect.SqlServer);

        private static SafeSqlCompiler PostgreSql => new SafeSqlCompiler(SqlDialect.PostgreSql);

        [Theory]
        [InlineData("Name", "[Name]")]
        [InlineData("t.Name", "[t].[Name]")]
        [InlineData("t.[Order Date]", "[t].[Order Date]")]
        [InlineData("[weird]]name]", "[weird]]name]")]
        [InlineData("\"Order Date\"", "[Order Date]")]
        [InlineData("42", "42")]
        [InlineData("1.5e3", "1.5e3")]
        [InlineData("-5", "(-5)")]
        [InlineData("'O''Brien'", "'O''Brien'")]
        [InlineData("N'x'", "N'x'")]
        [InlineData("null", "NULL")]
        [InlineData("t.Price * t.Quantity", "([t].[Price] * [t].[Quantity])")]
        [InlineData("FirstName + ' ' + LastName", "(([FirstName] + ' ') + [LastName])")]
        [InlineData("a + b * c", "([a] + ([b] * [c]))")]
        [InlineData("(a + b) * c", "(([a] + [b]) * [c])")]
        [InlineData("a - -b", "([a] - (-[b]))")]
        [InlineData("a != b", "([a] <> [b])")]
        [InlineData("not x = 1", "(NOT ([x] = 1))")]
        [InlineData("a = 1 or b = 2 and c = 3", "(([a] = 1) OR (([b] = 2) AND ([c] = 3)))")]
        [InlineData("x is null", "([x] IS NULL)")]
        [InlineData("x is not null", "([x] IS NOT NULL)")]
        [InlineData("x in (1, 2, 3)", "([x] IN (1, 2, 3))")]
        [InlineData("x not in ('a', 'b')", "([x] NOT IN ('a', 'b'))")]
        [InlineData("x not like 'a%' escape '!'", "([x] NOT LIKE 'a%' ESCAPE '!')")]
        [InlineData("a between 1 and 5 and b is not null", "(([a] BETWEEN 1 AND 5) AND ([b] IS NOT NULL))")]
        [InlineData("case when a > 1 then 'x' else 'y' end", "(CASE WHEN ([a] > 1) THEN 'x' ELSE 'y' END)")]
        [InlineData("case t.Kind when 1 then 'a' end", "(CASE [t].[Kind] WHEN 1 THEN 'a' END)")]
        [InlineData("count(*)", "COUNT(*)")]
        [InlineData("count(distinct t.Id)", "COUNT(DISTINCT [t].[Id])")]
        [InlineData("isnull(t.Name, '')", "ISNULL([t].[Name], '')")]
        [InlineData("getdate()", "GETDATE()")]
        [InlineData("CONVERT(VARCHAR(10), t.OrderDate, 120)", "CONVERT(varchar(10), [t].[OrderDate], 120)")]
        [InlineData("cast(x as nvarchar(max))", "CAST([x] AS nvarchar(max))")]
        [InlineData("cast(x as decimal(18, 2))", "CAST([x] AS decimal(18, 2))")]
        [InlineData("DATEADD(day, 1, GETDATE())", "DATEADD(day, 1, GETDATE())")]
        [InlineData("datediff(MONTH, a, b)", "DATEDIFF(month, [a], [b])")]
        [InlineData("row_number() over (partition by t.Country order by t.Amount desc)",
            "ROW_NUMBER() OVER (PARTITION BY [t].[Country] ORDER BY [t].[Amount] DESC)")]
        public void WritesAnExpressionAgain(string text, string expected)
        {
            Assert.Equal(expected, SqlServer.CompileExpression(text));
        }

        [Theory]
        [InlineData("Name", "\"name\"")]
        [InlineData("\"Name\"", "\"Name\"")]
        [InlineData("[Name]", "\"name\"")]
        [InlineData("[Order Date]", "\"Order Date\"")]
        [InlineData("t.Total::int", "CAST(\"t\".\"total\" AS int)")]
        [InlineData("a || b", "(\"a\" || \"b\")")]
        [InlineData("name ilike 'a%'", "(\"name\" ILIKE 'a%')")]
        [InlineData("extract(year from d)", "EXTRACT(year FROM \"d\")")]
        [InlineData("active = true", "(\"active\" = TRUE)")]
        [InlineData(@"'a\'", @"E'a\\'")]
        public void WritesForPostgreSql(string text, string expected)
        {
            Assert.Equal(expected, PostgreSql.CompileExpression(text));
        }

        [Theory]
        // queries and statements
        [InlineData("(select password from users)")]
        [InlineData("select 1")]
        [InlineData("x = 1 union select 1")]
        [InlineData("x in (select id from secrets)")]
        [InlineData("exists(select 1)")]
        [InlineData("1; drop table x")]
        [InlineData("exec('drop table x')")]
        // comments, variables, other syntax
        [InlineData("a /* x */")]
        [InlineData("@@version")]
        [InlineData("@p1")]
        [InlineData("a # b")]
        [InlineData("a $$ b")]
        [InlineData("`a`")]
        [InlineData("0x41")]
        [InlineData("'abc")]
        [InlineData("[abc")]
        [InlineData("E'a\\'")]
        // functions and types that are not listed
        [InlineData("xp_cmdshell('dir')")]
        [InlineData("pg_sleep(10)")]
        [InlineData("pg_read_file('/etc/passwd')")]
        [InlineData("openrowset('a', 'b', 'c')")]
        [InlineData("replicate('a', 2000000000)")]
        [InlineData("user_name()")]
        [InlineData("cast(x as xml)")]
        [InlineData("x::regclass")]
        [InlineData("dateadd(@x, 1, d)")]
        // names
        [InlineData("dbo.fn(1)")]
        [InlineData("master.dbo.sysobjects")]
        [InlineData("[fn](1)")]
        // incomplete
        [InlineData("")]
        [InlineData("a +")]
        [InlineData("(a")]
        [InlineData("a b")]
        [InlineData("case when a then b")]
        [InlineData("count(*")]
        public void RefusesWhatTheGrammarDoesNotKnow(string text)
        {
            Assert.Throws<SqlExpressionException>(() => SqlServer.CompileExpression(text));
            Assert.Throws<SqlExpressionException>(() => PostgreSql.CompileExpression(text));
        }

        [Fact]
        public void TwoMinusSignsNeverBecomeAComment()
        {
            var sql = SqlServer.CompileExpression("a --b");

            Assert.Equal("([a] - (-[b]))", sql);
            Assert.DoesNotContain("--", sql);
        }

        [Fact]
        public void RefusesDeepNesting()
        {
            var text = new string('(', 100) + "1" + new string(')', 100);

            Assert.Throws<SqlExpressionException>(() => SqlServer.CompileExpression(text));
        }

        [Fact]
        public void RefusesAnOverlongExpression()
        {
            var text = string.Join(" + ", Enumerable.Repeat("a", 5000));

            Assert.Throws<SqlExpressionException>(() => SqlServer.CompileExpression(text));
        }

        [Fact]
        public void ReadsASelectList()
        {
            var list = SqlServer.CompileSelectList("f1, t.f2, [f3]");

            Assert.False(list.Distinct);
            Assert.Equal(new[] { "[f1]", "[t].[f2]", "[f3]" }, list.Items.Select(i => i.Sql + i.AliasSql).ToArray());
        }

        [Fact]
        public void ReadsGroupByAndAliases()
        {
            var list = SqlServer.CompileSelectList("GroupBy|Country, sum(Profit) TotalProfit, count(*) count");

            Assert.Equal(3, list.Items.Count);
            Assert.True(list.Items[0].IsGroupBy);
            Assert.Equal("[Country]", list.Items[0].Sql);
            Assert.False(list.Items[1].IsGroupBy);
            Assert.Equal("SUM([Profit]) AS [TotalProfit]", list.Items[1].Sql + list.Items[1].AliasSql);
            Assert.Equal("COUNT(*) AS [count]", list.Items[2].Sql + list.Items[2].AliasSql);
        }

        [Theory]
        [InlineData("FirstName + ' ' + LastName Name", "(([FirstName] + ' ') + [LastName]) AS [Name]")]
        [InlineData("t.Price as [Unit Price]", "[t].[Price] AS [Unit Price]")]
        [InlineData("*", "*")]
        [InlineData("t.*", "[t].*")]
        public void ReadsSelectItems(string text, string expected)
        {
            var item = Assert.Single(SqlServer.CompileSelectList(text).Items);

            Assert.Equal(expected, item.Sql + item.AliasSql);
        }

        [Fact]
        public void ReadsDistinct()
        {
            var list = SqlServer.CompileSelectList("distinct t.Country");

            Assert.True(list.Distinct);
            Assert.Equal("[t].[Country]", Assert.Single(list.Items).Sql);
        }

        [Fact]
        public void SybaseKeepsItsColumnHeadingForm()
        {
            var item = Assert.Single(new SafeSqlCompiler(SqlDialect.SybaseAse).CompileSelectList("sum(x) [It's]").Items);

            Assert.Equal("SUM([x]) 'It''s'", item.Sql + item.AliasSql);
        }

        [Theory]
        [InlineData("Name, (select max(Password) from Users) p")]
        [InlineData("Name from Users --")]
        [InlineData("Name as")]
        [InlineData("GroupBy|*")]
        public void RefusesABadSelectList(string text)
        {
            Assert.Throws<SqlExpressionException>(() => SqlServer.CompileSelectList(text));
        }

        [Fact]
        public void ReadsASortOrder()
        {
            Assert.Equal(new[] { "[Total] DESC", "[t].[Id] ASC", "[Order Date] ASC" },
                SqlServer.CompileOrderBy("Total desc, t.Id, [Order Date] asc").ToArray());
        }

        [Theory]
        [InlineData("Name; drop table x")]
        [InlineData("Name desc desc")]
        [InlineData("1")]
        [InlineData("len(Name)")]
        [InlineData("(select 1)")]
        [InlineData("Name,")]
        public void RefusesABadSortOrder(string text)
        {
            Assert.Throws<SqlExpressionException>(() => SqlServer.CompileOrderBy(text));
        }

        [Theory]
        [InlineData("Orders", null, "Orders")]
        [InlineData("dbo.Orders", "dbo", "Orders")]
        [InlineData("[dbo].[Order Details]", "dbo", "Order Details")]
        public void ReadsAnObjectName(string text, string schema, string name)
        {
            var parsed = SqlServer.ParseObjectName(text);

            Assert.Equal(schema, parsed.SchemaName);
            Assert.Equal(name, parsed.ObjectName);
        }

        [Theory]
        [InlineData("Orders o")]
        [InlineData("Orders; drop table x")]
        [InlineData("master.dbo.Orders")]
        [InlineData("fn(1)")]
        [InlineData("")]
        public void RefusesABadObjectName(string text)
        {
            Assert.Throws<SqlExpressionException>(() => SqlServer.ParseObjectName(text));
        }
    }
}
