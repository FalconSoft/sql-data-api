using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Parsers;
using FalconSoft.SqlData.SqlCommands;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace FalconSoft.SqlData.Tests
{

    public class FieldItemsParserTests
    {
        private class TestProvider : SqlDataProvider
        {
            public TestProvider() : base("") { }

            public QueryInfo TestQueryInfo { get; private set; }


            public override Task AppendData(string dbTableName, AppendDataDto saveDataDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null)
            {
                throw new NotImplementedException();
            }

            public override Task BulkInsert(string dbTableName, AppendDataDto saveDataDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null)
            {
                throw new NotImplementedException();
            }

            public override Task<int> DeleteFrom(string tableName, FilterRequestObject filterDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null)
            {
                throw new NotImplementedException();
            }

            public override bool Equals(object obj)
            {
                return base.Equals(obj);
            }

            public override Task<int> ExecuteAsync(CommandType commandType, string sql, object paramsObject = null, CancellationToken? cancellationToken = null)
            {
                return base.ExecuteAsync(commandType, sql, paramsObject, cancellationToken);
            }

            public override Task<int> ExecuteAsync(string sql, object paramsObject = null, CancellationToken? cancellationToken = null)
            {
                return base.ExecuteAsync(sql, paramsObject, cancellationToken);
            }

            public override Task<IList<T>> ExecuteReaderAsync<T>(string sql, Func<IDataReader, T> itemSelector, object paramsObject = null, CancellationToken? cancellationToken = null)
            {
                return base.ExecuteReaderAsync(sql, itemSelector, paramsObject, cancellationToken);
            }

            public override Task<IList<T>> ExecuteReaderAsync<T>(CommandType commandType, string sql, Func<IDataReader, T> itemSelector, object paramsObject = null, CancellationToken? cancellationToken = null)
            {
                return base.ExecuteReaderAsync(commandType, sql, itemSelector, paramsObject, cancellationToken);
            }

            public override Task<QueryResult> ExecuteSql(ExecuteDto dto, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null)
            {
                return base.ExecuteSql(dto, resultType);
            }

            public override int GetHashCode()
            {
                return base.GetHashCode();
            }

            public override Task<QueryResult> QueryData(QueryInfo query, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null)
            {
                TestQueryInfo = query;
                return Task.FromResult(new QueryResult());
            }

            public override Task<QueryResult> QueryData(string tableOrViewName, QueryInfoRequestObject queryUrlObject, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null)
            {
                return base.QueryData(tableOrViewName, queryUrlObject, resultType);
            }

            public override Task<SaveInfo> SaveData(string dbTableName, SaveDataDto saveDataDto, DbObjectInfo dataObject, string[] primaryKeys = null, CancellationToken? cancellationToken = null)
            {
                throw new NotImplementedException();
            }

            public override Task<int?> SaveItem(string tableName, Dictionary<string, object> item, DbObjectInfo dataObject, string[] primaryKeys = null, CancellationToken? cancellationToken = null)
            {
                throw new NotImplementedException();
            }

            public override string ToString()
            {
                return base.ToString();
            }

            protected override void BuildDeleteFromCommand(DbCommand command, string tableName, IList<FilterItem> filters)
            {
                throw new NotImplementedException();
            }

            protected override void BuildUpdateTableCommand(DbCommand command, string tableName, Dictionary<string, object> updateProperties, IList<FilterItem> filters)
            {
                throw new NotImplementedException();
            }

            protected override AppendDataCommand CreateAppendDataCommand()
            {
                throw new NotImplementedException();
            }

            protected override IBulkInsertCommand CreateBulkInsertCommand()
            {
                throw new NotImplementedException();
            }

            protected override DbConnection CreateConnection()
            {
                throw new NotImplementedException();
            }

            protected override DbParameter CreateDbParameter(string name, object value, ParameterDirection direction = ParameterDirection.Input)
            {
                throw new NotImplementedException();
            }

            protected override DeleteRowsInTableCommand CreateDeleteRowsInTableCommand()
            {
                throw new NotImplementedException();
            }

            protected override MergeDataCommand CreateMergeDataCommand()
            {
                throw new NotImplementedException();
            }

            protected override QueryCommandBuilder CreateQueryCommandBuilder()
            {
                throw new NotImplementedException();
            }
        }

        [Fact]
        public async Task SimpleSelect()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "f1, f2, [f3]" });

            Assert.True(provider.TestQueryInfo.Fields != null);
            Assert.True(provider.TestQueryInfo.Fields.Count == 3);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "f1");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "[f1]");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == false);

            Assert.True(provider.TestQueryInfo.Fields[2].FieldName == "f3");
            Assert.True(provider.TestQueryInfo.Fields[2].FieldExpression == "[f3]");
            Assert.True(provider.TestQueryInfo.Fields[2].isGroupByField == false);
        }

        [Fact]
        public async Task GroupBySelect()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "GroupBy|Country, sum(Profit) TotalProfit" });

            Assert.True(provider.TestQueryInfo.Fields != null);
            Assert.True(provider.TestQueryInfo.Fields.Count == 2);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "Country");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "[Country]");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == true);

            Assert.True(provider.TestQueryInfo.Fields[1].FieldName == "TotalProfit");
            Assert.True(provider.TestQueryInfo.Fields[1].FieldExpression == "sum(Profit)");
            Assert.True(provider.TestQueryInfo.Fields[1].isGroupByField == false);
        }

        [Fact]
        public async Task GroupBySelectWithFieldName()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "GroupBy|Country CountryBreakdown, sum(Profit) TotalProfit" });

            Assert.True(provider.TestQueryInfo.Fields != null);
            Assert.True(provider.TestQueryInfo.Fields.Count == 2);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "CountryBreakdown");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "Country");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == true);

            Assert.True(provider.TestQueryInfo.Fields[1].FieldName == "TotalProfit");
            Assert.True(provider.TestQueryInfo.Fields[1].FieldExpression == "sum(Profit)");
            Assert.True(provider.TestQueryInfo.Fields[1].isGroupByField == false);
        }

        [Fact]
        public async Task GroupByWithCompositeKey()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "GroupBy|concat(Country, ' ', City) CountryAndCity, sum(Profit) TotalProfit" });

            Assert.True(provider.TestQueryInfo.Fields != null);
            Assert.True(provider.TestQueryInfo.Fields.Count == 2);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "CountryAndCity");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "concat(Country, ' ', City)");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == true);

            Assert.True(provider.TestQueryInfo.Fields[1].FieldName == "TotalProfit");
            Assert.True(provider.TestQueryInfo.Fields[1].FieldExpression == "sum(Profit)");
            Assert.True(provider.TestQueryInfo.Fields[1].isGroupByField == false);
        }

        [Fact]
        public async Task GroupByWithCompositeKeyWithBrackets()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "GroupBy|concat([Country], ' ', [City]) CountryAndCity, sum([Profit]) TotalProfit" });

            Assert.True(provider.TestQueryInfo.Fields != null);
            Assert.True(provider.TestQueryInfo.Fields.Count == 2);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "CountryAndCity");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "concat([Country], ' ', [City])");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == true);

            Assert.True(provider.TestQueryInfo.Fields[1].FieldName == "TotalProfit");
            Assert.True(provider.TestQueryInfo.Fields[1].FieldExpression == "sum([Profit])");
            Assert.True(provider.TestQueryInfo.Fields[1].isGroupByField == false);
        }

        [Fact]
        public async Task SelectCompositeKeyWithBrackets()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "concat([Country], ' ', [City]) CountryAndCity, sum([Profit]) TotalProfit" });

            Assert.True(provider.TestQueryInfo.Fields != null);
            Assert.True(provider.TestQueryInfo.Fields.Count == 2);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "CountryAndCity");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "concat([Country], ' ', [City])");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == false);

            Assert.True(provider.TestQueryInfo.Fields[1].FieldName == "TotalProfit");
            Assert.True(provider.TestQueryInfo.Fields[1].FieldExpression == "sum([Profit])");
            Assert.True(provider.TestQueryInfo.Fields[1].isGroupByField == false);
        }

        [Fact]
        public async Task SimpleSelectWithAlias()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "a.f1, a.f2, a.[f3]" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 3);

            Assert.True(provider.TestQueryInfo.Fields[0].TableAlias == "a");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "f1");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "a.[f1]");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == false);

            Assert.True(provider.TestQueryInfo.Fields[2].TableAlias == "a");
            Assert.True(provider.TestQueryInfo.Fields[2].FieldName == "f3");
            Assert.True(provider.TestQueryInfo.Fields[2].FieldExpression == "a.[f3]");
            Assert.True(provider.TestQueryInfo.Fields[2].isGroupByField == false);
        }

        [Fact]
        public async Task GroupBySelectWithAlias()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "GroupBy|a.f1, a.f2, a.[f3]" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 3);

            Assert.True(provider.TestQueryInfo.Fields[0].TableAlias == "a");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "f1");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "a.[f1]");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == true);

            Assert.True(provider.TestQueryInfo.Fields[2].TableAlias == "a");
            Assert.True(provider.TestQueryInfo.Fields[2].FieldName == "f3");
            Assert.True(provider.TestQueryInfo.Fields[2].FieldExpression == "a.[f3]");
            Assert.True(provider.TestQueryInfo.Fields[2].isGroupByField == false);
        }

        [Fact]
        public async Task GroupBySelectWithAliasAndName()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "GroupBy|a.f1, sum(a.f2) Total" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 2);

            Assert.True(provider.TestQueryInfo.Fields[0].TableAlias == "a");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "f1");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "a.[f1]");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == true);

            Assert.True( string.IsNullOrEmpty(provider.TestQueryInfo.Fields[1].TableAlias));
            Assert.True(provider.TestQueryInfo.Fields[1].FieldName == "Total");
            Assert.True(provider.TestQueryInfo.Fields[1].FieldExpression == "sum(a.f2)");
            Assert.True(provider.TestQueryInfo.Fields[1].isGroupByField == false);
        }

        [Fact]
        public async Task FieldOperations()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "FirstName + LastName Name" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 1);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "Name");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "FirstName + LastName");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == false);
        }

        [Fact]
        public async Task FieldOperations2()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "Revenue - Expense Profit" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 1);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "Profit");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "Revenue - Expense");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == false);
        }

        [Fact]
        public async Task FieldOperationsWithGroupBy()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "GroupBy|FirstName + LastName Name" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 1);

            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "Name");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "FirstName + LastName");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == true);
        }

        [Fact]
        public async Task FieldOperationsWithGroupByWithQuote()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "GroupBy|FirstName + ' ' + LastName Name" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 1);
            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "Name");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "FirstName + ' ' + LastName");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == true);
        }

        [Fact]
        public async Task FieldOperationsWithWithQuote()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "FirstName + ' ' + LastName Name" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 1);
            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "Name");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "FirstName + ' ' + LastName");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == false);
        }

        [Fact]
        public async Task FieldOperationsWithWithQuoteAndComma()
        {
            var provider = new TestProvider();
            await provider.QueryData("table", new QueryInfoRequestObject { Select = "FirstName + ',' + LastName Name" });

            Assert.True(provider.TestQueryInfo.Fields?.Count == 1);
            Assert.True(provider.TestQueryInfo.Fields[0].FieldName == "Name");
            Assert.True(provider.TestQueryInfo.Fields[0].FieldExpression == "FirstName + ',' + LastName");
            Assert.True(provider.TestQueryInfo.Fields[0].isGroupByField == false);
        }

    }
}
