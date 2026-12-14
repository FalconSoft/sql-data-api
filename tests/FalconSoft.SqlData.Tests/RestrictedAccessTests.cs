using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForPostgreSql.SqlCommands;
using FalconSoft.SqlData.ForSqlServer;
using FalconSoft.SqlData.ForSqlServer.SqlCommands;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Parsers;
using FalconSoft.SqlData.Security;
using Microsoft.Data.SqlClient;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    /// <summary>
    /// What a caller below Admin can send (restricted mode), and the fixes that hold for every caller:
    /// escaped names, checked sort columns, values that stay values.
    /// </summary>
    public class RestrictedAccessTests
    {
        private static readonly DbObjectLink[] Objects =
        {
            new DbObjectLink { SchemaName = "dbo", ObjectName = "Orders", ObjectType = DataObjectTypes.Table },
            new DbObjectLink { SchemaName = "dbo", ObjectName = "Order Details", ObjectType = DataObjectTypes.Table },
            new DbObjectLink { SchemaName = "sales", ObjectName = "Customers", ObjectType = DataObjectTypes.View },
            new DbObjectLink { SchemaName = "dbo", ObjectName = "GetOrders", ObjectType = DataObjectTypes.Procedure },
        };

        /// <summary>The metadata lookup of the tests: a fixed list, matched without case as the databases do.</summary>
        private static Task<DbObjectLink> Resolve(string schemaName, string objectName)
        {
            schemaName = schemaName ?? "dbo";
            return Task.FromResult(Objects.FirstOrDefault(o =>
                string.Equals(o.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(o.ObjectName, objectName, StringComparison.OrdinalIgnoreCase)));
        }

        private static RestrictedQueryCompiler Compiler(SqlDialect dialect = null) =>
            new RestrictedQueryCompiler(dialect ?? SqlDialect.SqlServer, Resolve);

        private static string Normalize(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

        private static async Task<SqlCommand> BuildSqlServer(string table, QueryInfoRequestObject request)
        {
            var command = new SqlCommand();
            new SqlServerQueryCommandBuilder().Build(command, await Compiler().Compile(table, request));
            return command;
        }

        // ---- restricted queries ---------------------------------------------------------------------------

        [Fact]
        public async Task BuildsAQueryFromCheckedParts()
        {
            var command = await BuildSqlServer("orders", new QueryInfoRequestObject
            {
                MainTableAlias = "t",
                Select = "t.Id, t.[Order Date], t.Price * t.Quantity Total",
                FilterString = "t.Country = @p1 AND t.Price > 10",
                FilterParameters = new Dictionary<string, object> { ["p1"] = "UK" },
                OrderBy = "Total desc, Id",
                Top = 100
            });

            var sql = Normalize(command.CommandText);

            Assert.StartsWith("select TOP 100 [t].[Id], [t].[Order Date], ([t].[Price] * [t].[Quantity]) AS [Total] from [dbo].[Orders] [t]", sql);
            Assert.Contains("where [t].[Country] = @Value_0 AND [t].[Price] > @Value_1", sql);
            Assert.EndsWith("order by [Total] DESC, [Id] ASC", sql);
            Assert.Equal(2, command.Parameters.Count);
            Assert.Equal("UK", command.Parameters[0].Value);
        }

        [Fact]
        public async Task BuildsWhatTheGridSends()
        {
            var command = await BuildSqlServer("dbo.Orders", new QueryInfoRequestObject
            {
                MainTableAlias = "t",
                Select = "GroupBy|CONVERT(VARCHAR(7), t.OrderDate, 120) Month, sum(t.Amount) Amount_sum, count(*) count",
                FilterString = " CONVERT(VARCHAR(10), t.OrderDate, 120) in @p1 AND t.Amount between [@p2, @p3]",
                FilterParameters = new Dictionary<string, object> { ["p1"] = new object[] { "2026-01-01", "2026-01-02" }, ["p2"] = 1, ["p3"] = 5 },
            });

            var sql = Normalize(command.CommandText);

            Assert.Contains("select CONVERT(varchar(7), [t].[OrderDate], 120) AS [Month], SUM([t].[Amount]) AS [Amount_sum], COUNT(*) AS [count] from [dbo].[Orders] [t]", sql);
            Assert.Contains("CONVERT(varchar(10), [t].[OrderDate], 120) IN (SELECT", sql);
            // a number range includes both of its bounds
            Assert.Contains("[t].[Amount] >= @Value_1 AND [t].[Amount] <= @Value_2", sql);
            Assert.EndsWith("group by CONVERT(varchar(7), [t].[OrderDate], 120)", sql);
        }

        [Fact]
        public async Task SkipsRowsAndGroupsConditions()
        {
            var command = await BuildSqlServer("orders", new QueryInfoRequestObject
            {
                MainTableAlias = "t",
                FilterString = "t.Country = @p1 and (t.Price > 10 or t.Quantity > 5)",
                FilterParameters = new Dictionary<string, object> { ["p1"] = "UK" },
                OrderBy = "Id",
                Top = 10,
                Skip = 20
            });

            var sql = Normalize(command.CommandText);

            Assert.StartsWith("select * from [dbo].[Orders] [t]", sql);
            Assert.Contains("where [t].[Country] = @Value_0 AND ([t].[Price] > @Value_1 OR [t].[Quantity] > @Value_2)", sql);
            Assert.EndsWith("order by [Id] ASC OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY", sql);
        }

        [Fact]
        public async Task WritesTablesAsTheMetadataSpellsThem()
        {
            var query = await Compiler().Compile("[DBO].[order details]", new QueryInfoRequestObject
            {
                MainTableAlias = "t",
                TablesJoin = new List<TableJoin>
                {
                    new TableJoin
                    {
                        TableName = "sales.customers",
                        TableAlias = "c",
                        JoinType = JoinTypes.LeftJoin,
                        JoinCondition = "c.Id = t.CustomerId",
                        JoinCondition2 = "c.Active = 1"
                    }
                }
            });

            Assert.Equal("[dbo].[Order Details] [t]", query.From);
            Assert.Equal("LEFT JOIN [sales].[Customers] [c] ON (([c].[Id] = [t].[CustomerId]) AND ([c].[Active] = 1))", Assert.Single(query.Joins));
            Assert.Equal("*", query.Fields);
        }

        [Fact]
        public async Task WritesForPostgreSql()
        {
            var query = await Compiler(SqlDialect.PostgreSql).Compile("Orders", new QueryInfoRequestObject
            {
                MainTableAlias = "t",
                Select = "t.Name, t.[Order Date] OrderDate",
                OrderBy = "OrderDate desc"
            });

            Assert.Equal("\"dbo\".\"Orders\" \"t\"", query.From);
            Assert.Equal("\"t\".\"name\", \"t\".\"Order Date\" AS \"orderdate\"", query.Fields);
            Assert.Equal("\"orderdate\" DESC", query.OrderBy);
        }

        [Theory]
        [InlineData("Secrets")]                         // not in the metadata
        [InlineData("sys.objects")]
        [InlineData("dbo.GetOrders")]                   // a procedure is not a table
        [InlineData("Orders; drop table Orders")]
        [InlineData("Orders o")]
        [InlineData("master.dbo.Orders")]
        [InlineData("(select 1) x")]
        public async Task RefusesATableThatIsNotInTheMetadata(string table)
        {
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => Compiler().Compile(table, new QueryInfoRequestObject()));
        }

        public static IEnumerable<object[]> RefusedRequests()
        {
            yield return new object[] { new QueryInfoRequestObject { Select = "Name, (select max(Password) from Users) p" } };
            yield return new object[] { new QueryInfoRequestObject { Select = "Name from Users --" } };
            yield return new object[] { new QueryInfoRequestObject { Select = "xp_cmdshell('dir') x" } };
            yield return new object[] { new QueryInfoRequestObject { OrderBy = "Name; drop table Orders" } };
            yield return new object[] { new QueryInfoRequestObject { OrderBy = "(select 1)" } };
            yield return new object[] { new QueryInfoRequestObject { MainTableAlias = "t where 1 = 1 --" } };
            yield return new object[] { new QueryInfoRequestObject { FilterString = "(select top 1 name from sys.objects) = 'x'" } };
            yield return new object[] { new QueryInfoRequestObject { FilterString = "len(@@version) > 0" } };
            yield return new object[] { new QueryInfoRequestObject { TablesJoin = new List<TableJoin> { new TableJoin { TableName = "Secrets", JoinCondition = "1 = 1" } } } };
            yield return new object[] { new QueryInfoRequestObject { TablesJoin = new List<TableJoin> { new TableJoin { TableName = "Orders", TableAlias = "o", JoinCondition = "1 = 1) cross join Secrets s --" } } } };
            yield return new object[] { new QueryInfoRequestObject { TablesJoin = new List<TableJoin> { new TableJoin { TableName = "Orders", TableAlias = "o on 1 = 1 --", JoinCondition = "1 = 1" } } } };
            yield return new object[] { new QueryInfoRequestObject { TablesJoin = new List<TableJoin> { new TableJoin { TableName = "Orders", TableAlias = "o" } } } };
        }

        [Theory]
        [MemberData(nameof(RefusedRequests))]
        public async Task RefusesFreeSql(QueryInfoRequestObject request)
        {
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => Compiler().Compile("dbo.Orders", request));
        }

        [Fact]
        public async Task RefusesAQueryAsAFilterValue()
        {
            var query = await Compiler().Compile("dbo.Orders", new QueryInfoRequestObject { FilterString = "Id in (select Id from Secrets)" });

            Assert.Throws<SqlAccessDeniedException>(() => new SqlServerQueryCommandBuilder().Build(new SqlCommand(), query));
        }

        // ---- every caller ---------------------------------------------------------------------------------

        [Fact]
        public void AParameterValueIsNeverReadAsSql()
        {
            var filters = new FilterParser().Parse("Id in @ids", new Dictionary<string, object> { ["ids"] = "(select Id from Secrets)" });
            var command = new SqlCommand();

            var where = new SqlServerQueryCommandBuilder().CreateWhereCondition(filters, command.Parameters);

            Assert.True(Assert.Single(filters).IsParameterValue);
            Assert.DoesNotContain("select", where, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("(select Id from Secrets)", Assert.Single(command.Parameters.Cast<SqlParameter>()).Value);
        }

        [Fact]
        public void ATrustedCallerStillWritesAQueryIntoTheFilter()
        {
            var filters = new FilterParser().Parse("Id in (select Id from Other)");

            var where = new SqlServerQueryCommandBuilder().CreateWhereCondition(filters, new SqlCommand().Parameters);

            Assert.False(Assert.Single(filters).IsParameterValue);
            Assert.Contains("(select Id from Other)", where);
        }

        [Fact]
        public void PostgreSqlEscapesTheValuesOfAnInList()
        {
            var filters = new List<FilterItem>
            {
                new FilterItem { FieldName = "name", Operation = FilterOperation.In, Value = new object[] { "O'Brien", @"a\' or 1=1 --", 1.5, true } }
            };

            var where = new PostgreSqlQueryCommandBuilder().CreateWhereCondition(filters, new NpgsqlCommand().Parameters);

            Assert.Contains(@"('O''Brien',E'a\\'' or 1=1 --',1.5,TRUE)", where);
        }

        [Fact]
        public void ATrustedQueryChecksItsSortColumnsAndEscapesItsNames()
        {
            var command = new SqlCommand();
            new SqlServerQueryCommandBuilder().Build(command, new QueryInfo
            {
                SchemaName = "dbo",
                TableOrViewName = "a]b",
                Fields = new List<FieldItem> { new FieldItem { FieldName = "It's", FieldExpression = "t.x + 1" } },
                OrderBy = new List<SortItem> { new SortItem { FieldName = "t.Name", Direction = SortDirection.DESC }, new SortItem { FieldName = "[Order Date]" } }
            });

            var sql = Normalize(command.CommandText);

            Assert.Contains("t.x + 1 'It''s'", sql);
            Assert.Contains("from dbo.[a]]b]", sql);
            Assert.EndsWith("order by [t].[Name] DESC , [Order Date] ASC", sql);
        }

        [Theory]
        [InlineData("Name] ; drop table x --")]
        [InlineData("1; drop table x")]
        [InlineData("len(Name)")]
        public void ATrustedQueryRefusesASortItemThatIsNotAColumn(string fieldName)
        {
            var query = new QueryInfo { SchemaName = "dbo", TableOrViewName = "Orders", OrderBy = new List<SortItem> { new SortItem { FieldName = fieldName } } };

            Assert.Throws<SqlExpressionException>(() => new SqlServerQueryCommandBuilder().Build(new SqlCommand(), query));
        }

        [Theory]
        [InlineData("Name 1")]
        [InlineData("Name sideways")]
        [InlineData("Name desc extra")]
        public void TheSortDirectionIsAscOrDesc(string orderBy)
        {
            Assert.Throws<FormatException>(() => new OrderByParser().Parse(orderBy));
        }

        // ---- the provider ---------------------------------------------------------------------------------

        private sealed class TestProvider : SqlServerDataProvider
        {
            public TestProvider(SqlAccessMode accessMode) : base("")
            {
                AccessMode = accessMode;
            }

            protected override Task<DbObjectLink> ResolveDbObject(string schemaName, string objectName) => Resolve(schemaName, objectName);

            public SqlCommand Update(string tableName, Dictionary<string, object> properties, DbObjectInfo table)
            {
                var command = new SqlCommand();
                BuildUpdateTableCommand(command, tableName, properties, new List<FilterItem>(), table);
                return command;
            }

            public SqlCommand Delete(string tableName, string filter)
            {
                var command = new SqlCommand();
                BuildDeleteFromCommand(command, tableName, new FilterParser().Parse(filter));
                return command;
            }
        }

        private static readonly DbObjectInfo OrdersTable = new DbObjectInfo
        {
            SchemaName = "dbo",
            ObjectName = "Orders",
            ObjectType = DataObjectTypes.Table,
            Fields = new List<FieldInfo>
            {
                new FieldInfo { FieldName = "Id", DataType = "int" },
                new FieldInfo { FieldName = "Order Date", DataType = "datetime" },
            }
        };

        [Fact]
        public async Task ARestrictedCallerCannotRunSql()
        {
            var provider = new TestProvider(SqlAccessMode.Restricted);
            const QueryResult.ResultTypes table = QueryResult.ResultTypes.Table;

            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.ExecuteSql(new ExecuteDto { Sql = "select 1", CommandType = CommandType.Text }, table));
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.ExecuteSql(new ExecuteDto { Sql = "select 1" }, table));
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.ExecuteScript("select 1"));
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.ExecuteAsync("select 1"));
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.ExecuteReaderAsync("select 1", r => r.GetInt32(0)));
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.QueryData(new QueryInfo { SchemaName = "dbo", TableOrViewName = "Orders" }));
        }

        [Theory]
        [InlineData("sp_executesql")]
        [InlineData("sys.sp_executesql")]
        [InlineData("xp_cmdshell")]
        [InlineData("dbo.Orders")]                       // a table is not a procedure
        [InlineData("dbo.GetOrders; drop table Orders")]
        [InlineData("dbo.GetOrders 1")]
        public async Task ARestrictedCallerRunsOnlyProceduresOfTheDatabase(string procedure)
        {
            var provider = new TestProvider(SqlAccessMode.Restricted);
            var dto = new ExecuteDto { Sql = procedure, CommandType = CommandType.StoredProcedure };

            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.ExecuteSql(dto, QueryResult.ResultTypes.Table));
        }

        [Fact]
        public async Task ARestrictedCallerCannotSendFreeSqlThroughTheDataEndpoints()
        {
            var provider = new TestProvider(SqlAccessMode.Restricted);
            var badFilter = new FilterRequestObject { FilterString = "(select top 1 name from sys.objects) = 'x'" };

            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.QueryData("sys.objects", new QueryInfoRequestObject()));
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.QueryData("dbo.Orders", new QueryInfoRequestObject { OrderBy = "1; drop table Orders" }));
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() => provider.DeleteFrom("dbo.Orders", badFilter, OrdersTable));
            await Assert.ThrowsAsync<SqlAccessDeniedException>(() =>
                provider.UpdateTable("dbo.Orders", new Dictionary<string, object> { ["Id"] = 1 }, badFilter, OrdersTable));
        }

        [Fact]
        public void AnUpdateNamesOnlyColumnsOfTheTable()
        {
            var provider = new TestProvider(SqlAccessMode.Trusted);

            var command = provider.Update("dbo.Orders", new Dictionary<string, object> { ["order date"] = "2026-01-01", ["Id"] = 5 }, OrdersTable);

            Assert.Contains("[Order Date] = @Set_0, [Id] = @Set_1", Normalize(command.CommandText));
            Assert.Equal(new[] { "@Set_0", "@Set_1" }, command.Parameters.Cast<SqlParameter>().Select(p => p.ParameterName).ToArray());

            Assert.Throws<UiFriendlyException>(() =>
                provider.Update("dbo.Orders", new Dictionary<string, object> { ["Id = 1, Secret"] = 1 }, OrdersTable));
        }

        [Fact]
        public void AnUpdateWithoutMetadataQuotesTheColumn()
        {
            var command = new TestProvider(SqlAccessMode.Trusted)
                .Update("dbo.Orders", new Dictionary<string, object> { ["Name] = 'x' --"] = 1 }, null);

            Assert.Contains("[Name]] = 'x' --] = @Set_0", command.CommandText);
        }

        [Fact]
        public void ADeleteEscapesTheTableName()
        {
            var command = new TestProvider(SqlAccessMode.Trusted).Delete("dbo.a]b", "Id = 5");

            Assert.Contains("DELETE FROM dbo.[a]]b] where [Id] = @Value_0", Normalize(command.CommandText));
        }
    }
}
