using FalconSoft.SqlData.Models;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Threading.Tasks;
using System.Data;
using FalconSoft.SqlData.Common;
using System.Data.Common;
using System;
using System.ComponentModel;
using FalconSoft.SqlData.Parsers;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using FalconSoft.SqlData.SqlCommands;
using System.Threading;
using System.Diagnostics;
using System.Collections.Concurrent;
using FalconSoft.SqlData.Security;

namespace FalconSoft.SqlData
{
    public interface ISqlDataApiProvider
    {
        bool UseSquareBrackets { get; }

        Task<QueryResult> QueryData(string tableOrViewName, QueryInfoRequestObject queryUrlObject, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null);

        Task<QueryResult> QueryData(QueryInfo query, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null);

        Task<QueryResult> ExecuteSql(ExecuteDto dto, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null);
        Task<ScriptExecuteResult> ExecuteScript(string sql, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null, IDictionary<string, object> parameters = null);


        Task<SaveInfo> SaveData(string dbTableName, SaveDataDto saveDataDto, DbObjectInfo dataObject, string[] primaryKeys = null, CancellationToken? cancellationToken = null);

        Task AppendData(string dbTableName, AppendDataDto saveDataDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null);

        Task BulkInsert(string dbTableName, AppendDataDto saveDataDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null);

        Task<int?> SaveItem(string tableName, Dictionary<string, object> item, DbObjectInfo dataObject, string[] primaryKeys = null, CancellationToken? cancellationToken = null);

        Task<int> DeleteFrom(string tableName, FilterRequestObject filterDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null);

        Task<int> UpdateTable(string tableName, Dictionary<string, object> updateProperties, FilterRequestObject filterDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null);
    }

    public interface ISqlDataProvider
    {
        Task<int> ExecuteAsync(CommandType commandType, string sql, object paramsObject = null, CancellationToken? cancellationToken = null);

        Task<int> ExecuteAsync(string sql, object paramsObject = null, CancellationToken? cancellationToken = null);

        Task<IList<T>> ExecuteReaderAsync<T>(CommandType commandType,
                    string sql, Func<IDataReader, T> itemSelector, object paramsObject = null, CancellationToken? cancellationToken = null);

        Task<IList<T>> ExecuteReaderAsync<T>(string sql, Func<IDataReader, T> itemSelector,
                    object paramsObject = null, CancellationToken? cancellationToken = null);

        Task<IList<IList<object>>> ExecuteMultipleResultsReaderAsync(string sql, Func<IDataReader, int, object> itemSelector,
                    object paramsObject = null, CancellationToken? cancellationToken = null);
    }

    public abstract class SqlDataProvider : ISqlDataProvider, ISqlDataApiProvider
    {
        protected string _connectionString;

        protected abstract QueryCommandBuilder CreateQueryCommandBuilder();
        
        protected abstract IBulkInsertCommand CreateBulkInsertCommand();

        protected abstract MergeDataCommand CreateMergeDataCommand();

        protected abstract AppendDataCommand CreateAppendDataCommand();

        protected abstract DeleteRowsInTableCommand CreateDeleteRowsInTableCommand();


        public SqlDataProvider(string connectionString)
        {
            _connectionString = connectionString;
        }

        public virtual bool UseSquareBrackets => true;
        protected virtual string SelectScopeIdentity(string identityColumnName) => "SELECT SCOPE_IDENTITY()";

        protected string OpenSquareBracket => UseSquareBrackets ? "[" : "";

        protected string CloseSquareBracket => UseSquareBrackets ? "]" : "";

        /// <summary>
        /// How far the SQL fragments of a request are trusted. <see cref="SqlAccessMode.Trusted"/> (the default) is
        /// for callers who may run any SQL on the connection anyway. A host sets <see cref="SqlAccessMode.Restricted"/>
        /// for everybody else: tables are then looked up in the metadata, expressions go through the safe grammar,
        /// only stored procedures of the database can be executed, and free SQL is refused with a
        /// <see cref="SqlAccessDeniedException"/>.
        /// </summary>
        public SqlAccessMode AccessMode { get; set; } = SqlAccessMode.Trusted;

        /// <summary>How the vendor quotes names and writes literals.</summary>
        public virtual SqlDialect Dialect => SqlDialect.SqlServer;

        /// <summary>The metadata of the same connection; restricted mode checks table and procedure names against it.</summary>
        protected virtual ISqlMetadataProvider CreateMetadataProvider() => null;

        private static readonly ConcurrentDictionary<string, Tuple<DbObjectLink, DateTime>> ResolvedObjects =
            new ConcurrentDictionary<string, Tuple<DbObjectLink, DateTime>>();

        /// <summary>
        /// The table, view or procedure of that name as the metadata lists it, or null. A found object is
        /// remembered for a minute per connection, so a grid does not pay a lookup with every page.
        /// </summary>
        protected virtual async Task<DbObjectLink> ResolveDbObject(string schemaName, string objectName)
        {
            schemaName = string.IsNullOrWhiteSpace(schemaName) ? Dialect.DefaultSchema : schemaName;

            // The metadata lookup takes one `schema.name` text and splits it at the dot
            if (string.IsNullOrWhiteSpace(objectName) || schemaName.Contains('.') || objectName.Contains('.'))
            {
                return null;
            }

            var key = $"{GetType().FullName}\n{_connectionString}\n{schemaName}\n{objectName}";
            if (ResolvedObjects.TryGetValue(key, out var cached) && cached.Item2 > DateTime.UtcNow)
            {
                return cached.Item1;
            }

            var metadata = CreateMetadataProvider();
            if (metadata == null)
            {
                throw new SqlAccessDeniedException("This connection type cannot check object names, so it needs Admin access.");
            }

            var links = await metadata.GetDbObjectLinks($"{schemaName}.{objectName}");
            var link = links.FirstOrDefault(l => l.SchemaName == schemaName && l.ObjectName == objectName) ?? links.FirstOrDefault();

            if (link != null)
            {
                if (ResolvedObjects.Count > 5000)
                {
                    ResolvedObjects.Clear();
                }

                ResolvedObjects[key] = Tuple.Create(link, DateTime.UtcNow.AddSeconds(60));
            }

            return link;
        }

        private RestrictedQueryCompiler CreateRestrictedCompiler() => new RestrictedQueryCompiler(Dialect, ResolveDbObject);

        /// <summary>The raw SQL entry points are for trusted callers only.</summary>
        private void EnsureTrusted(string what)
        {
            if (AccessMode != SqlAccessMode.Trusted)
            {
                throw new SqlAccessDeniedException($"{what} needs Admin access to the connection.");
            }
        }

        protected string FormatTableName(string tableName)
        {
            var tokens = tableName.Split('.');
            var schema = tokens.Length == 2 ? tokens[0] : "dbo";
            var name = (tokens.Length == 2 ? tokens[1] : tokens[0]).Trim(']', '[');
            return $"{schema}.{(UseSquareBrackets ? "[" + name.Replace("]", "]]") + "]" : name)}";
        }

        /// <summary>
        /// The table a write goes to. A restricted caller gets the name the host loaded from the metadata
        /// (<paramref name="dataObject"/>), quoted; the name in the request is only what that object was found by.
        /// </summary>
        private string WriteTableName(string tableName, DbObjectInfo dataObject)
        {
            if (AccessMode == SqlAccessMode.Trusted)
            {
                return FormatTableName(tableName);
            }

            if (dataObject == null || string.IsNullOrWhiteSpace(dataObject.ObjectName)
                || (dataObject.ObjectType != DataObjectTypes.Table && dataObject.ObjectType != DataObjectTypes.View))
            {
                throw new SqlAccessDeniedException($"'{tableName}' is not a table or view of this connection.");
            }

            return Dialect.QuoteObjectName(
                string.IsNullOrWhiteSpace(dataObject.SchemaName) ? Dialect.DefaultSchema : dataObject.SchemaName,
                dataObject.ObjectName);
        }

        /// <summary>Key columns named by the caller must be columns of the table: they are written into the statement.</summary>
        private static void EnsureKeyColumns(string[] keyColumns, DbObjectInfo dataObject, string tableName)
        {
            foreach (var column in keyColumns ?? new string[0])
            {
                if (dataObject?.Fields == null || !dataObject.Fields.Any(f => string.Equals(f.FieldName, column, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new UiFriendlyException($"Key column '{column}' doesn't exist in table {tableName}.");
                }
            }
        }

        protected object ConvertValue(object value, FieldInfo fieldInfo)
        {
            if (value == null)
            {
                return null;
            }

            if (value is JsonElement
                && (((JsonElement)value).ValueKind == JsonValueKind.Null || ((JsonElement)value).ValueKind == JsonValueKind.Undefined)
                )
            {
                return null;
            }

            var dataTypeLowerCase = fieldInfo.DataType.ToLowerInvariant();
            // string
            if (dataTypeLowerCase.IndexOf("char") >= 0)
            {
                var str = value.ToString();
                if (fieldInfo.Size > 0 && str.Length > fieldInfo.Size)
                {
                    throw new UiFriendlyException($"Field- [{fieldInfo.FieldName}] size {str.Length} exceeds a Db field size {fieldInfo.Size}");
                }

                return str;
            }
            else if (dataTypeLowerCase == "bit" || dataTypeLowerCase == "bool")
            {
                var lowerValue = value.ToString().ToLower();
                if (value is bool)
                {
                    return ((bool)value) ? 1 : 0;
                }
                else if (bool.TryParse(value.ToString(), out var boolValue))
                {
                    return boolValue ? 1 : 0;
                }
                else if (byte.TryParse(value.ToString(), out var btValue))
                {
                    return btValue == 0 ? 0 : 1;
                }
                else if (lowerValue == "1" || lowerValue == "yes" || lowerValue == "on")
                {
                    return true;
                }
                else if (lowerValue == "0" || lowerValue == "no" || lowerValue == "off")
                {
                    return false;
                }
                else
                {
                    throw new UiFriendlyException($"Error converting '{value}' to bit, Field: [{fieldInfo.FieldName}]");
                }
            }

            else if (dataTypeLowerCase == "bigint" || dataTypeLowerCase == "int8")
            {
                return ToWholeNumber(value, fieldInfo, long.MinValue, long.MaxValue, "bigint");
            }
            else if (dataTypeLowerCase == "smallint" || dataTypeLowerCase == "int2")
            {
                return (int)ToWholeNumber(value, fieldInfo, short.MinValue, short.MaxValue, "smallint");
            }
            else if (dataTypeLowerCase == "tinyint")
            {
                return (int)ToWholeNumber(value, fieldInfo, byte.MinValue, byte.MaxValue, "tinyint");
            }
            else if (dataTypeLowerCase.StartsWith("int") && dataTypeLowerCase != "interval")
            {
                return (int)ToWholeNumber(value, fieldInfo, int.MinValue, int.MaxValue, "int");
            }
            else if (dataTypeLowerCase.StartsWith("decimal") || dataTypeLowerCase.StartsWith("numeric"))
            {
                // exact: the digits as they were sent, never by way of a binary floating-point number
                if (value is decimal)
                {
                    return (decimal)value;
                }
                else if (decimal.TryParse(ToInvariantText(value), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var numValue))
                {
                    return numValue;
                }
                else
                {
                    throw new UiFriendlyException($"Error converting '{value}' to decimal, Field: [{fieldInfo.FieldName}]");
                }
            }
            else if (dataTypeLowerCase == "float4")
            {
                // PostgreSQL's 4-byte float
                if (value is float)
                {
                    return (float)value;
                }
                else if (float.TryParse(ToInvariantText(value), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var numValue))
                {
                    return numValue;
                }
                else
                {
                    throw new UiFriendlyException($"Error converting '{value}' to float, Field: [{fieldInfo.FieldName}]");
                }
            }
            else if (dataTypeLowerCase.StartsWith("float") || dataTypeLowerCase.StartsWith("double") || dataTypeLowerCase.StartsWith("money"))
            {
                // `float` is an 8-byte number on SQL Server and Sybase (float8 on PostgreSQL): a double, not a C# float
                if (value is double)
                {
                    return (double)value;
                }
                else if (double.TryParse(ToInvariantText(value), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var numValue))
                {
                    return numValue;
                }
                else
                {
                    var typeName = dataTypeLowerCase.StartsWith("float") ? "float" : "double";
                    throw new UiFriendlyException($"Error converting '{value}' to {typeName}, Field: [{fieldInfo.FieldName}]");
                }
            }

            else if (dataTypeLowerCase.IndexOf("date") >= 0)
            {
                // read and written the same way whatever the culture of the server
                if (value is DateTime)
                {
                    return ((DateTime)value).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                }
                else if (Utils.TryParseClientDate(ToInvariantText(value), out var dt))
                {
                    return dt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                }
                else
                {
                    throw new UiFriendlyException($"Error converting '{value}' to Date , Field: [{fieldInfo.FieldName}]");
                }
            }

            return value;
        }

        /// <summary>The value as text that does not depend on the culture of the server; a JSON number is its own text.</summary>
        private static string ToInvariantText(object value)
        {
            return value is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : value.ToString();
        }

        /// <summary>
        /// The value of an integer column: <c>12</c>, <c>12.0</c> and <c>1.2e1</c> are 12. A fraction or a number
        /// outside the range of the column is an error, never a rounded or wrapped number.
        /// </summary>
        private static long ToWholeNumber(object value, FieldInfo fieldInfo, long min, long max, string typeName)
        {
            long result;
            var text = ToInvariantText(value).Trim();

            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole))
            {
                result = whole;
            }
            else if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                && number == decimal.Truncate(number) && number >= long.MinValue && number <= long.MaxValue)
            {
                result = (long)number;
            }
            else
            {
                throw new UiFriendlyException($"Error converting '{value}' to {typeName}, Field: [{fieldInfo.FieldName}]");
            }

            if (result < min || result > max)
            {
                throw new UiFriendlyException($"'{value}' is outside the range of {typeName}, Field: [{fieldInfo.FieldName}]");
            }

            return result;
        }


        protected DataTable DtoTableToTable(string dbTableName, AppendDataDto saveDataDto, DbObjectInfo dataObject)
        {
            //var allItems = new List<Dictionary<string, object>>(saveDataDto?.Items ?? new Dictionary<string, object>[0]);
            var tableFields = new Dictionary<string, FieldInfo>(dataObject.Fields.ToDictionary(r => r.FieldName, r => r), StringComparer.OrdinalIgnoreCase);

            var dataTable = new DataTable();
            if (saveDataDto.TableData == null)
            {
                return dataTable;
            }

            foreach (var fieldName in saveDataDto.TableData.FieldNames)
            {
                var fInfo = dataObject.Fields.FirstOrDefault(f => f.FieldName.ToLower() == fieldName.ToLower());
                if (fInfo == null)
                {
                    throw new UiFriendlyException($"Field {fieldName} does not exists in table {dbTableName}");
                }
                SetTempColumnType(dataTable.Columns.Add(fieldName, DbTypeToClrType(fInfo.DataType)), fInfo);
            }

            // make sure all identity fields are included
            var missingIdentityFields = dataObject.Fields
                .Where(f => f.IsIdentity && !dataTable.Columns.Cast<DataColumn>().Any(c => c.ColumnName.ToLower() == f.FieldName.ToLower()))
                .ToArray();

            foreach (var fInfo in missingIdentityFields) 
            {
                SetTempColumnType(dataTable.Columns.Add(fInfo.FieldName, DbTypeToClrType(fInfo.DataType)), fInfo);
            }
            
            if (saveDataDto.TableData != null && saveDataDto.TableData.Rows != null && saveDataDto.TableData.Rows.Count() > 0)
            {
                foreach (var row in saveDataDto.TableData.Rows)
                {
                    var tRow = dataTable.NewRow();
                    // ignore corrupted rows
                    if (row.Length != saveDataDto.TableData.FieldNames.Length) { continue; }


                    for (int i = 0; i < saveDataDto.TableData.FieldNames.Length; i++)
                    {
                        var fieldName = saveDataDto.TableData.FieldNames[i];
                        if (!tableFields.ContainsKey(fieldName))
                        {
                            throw new UiFriendlyException($"Field {fieldName} does not exists in table {dbTableName}");
                        }

                        var value = row[i];
                        tRow[fieldName] = ConvertValue(value, tableFields[fieldName]) ?? DBNull.Value;
                    }

                    dataTable.Rows.Add(tRow);
                }
            }

            return dataTable;
        }

        /// <summary>A decimal column tells the temp table of the save how wide its table column is.</summary>
        private static void SetTempColumnType(DataColumn column, FieldInfo fieldInfo)
        {
            if (column.DataType == typeof(decimal))
            {
                column.ExtendedProperties[SqlHelper.TempColumnTypeProperty] = SqlHelper.ToDecimalSqlType(fieldInfo.Size, fieldInfo.Scale);
            }
        }

        protected virtual Type DbTypeToClrType(string dataType)
        {
            dataType = dataType?.ToLowerInvariant() ?? "";
            if (dataType == "smallint" || dataType == "int" || dataType == "integer")
            {
                // smallint travels as an int: a byte, the type used before, holds 0..255 only
                return typeof(int);
            }
            if (dataType.StartsWith("decimal") || dataType.StartsWith("numeric"))
            {
                // exact; the temp table of a save gets a decimal column for it, not a float one
                return typeof(decimal);
            }
            if (dataType == "double" || dataType == "float" || dataType == "money")
            {
                return typeof(double);
            }

            return typeof(string);
        }

        private FieldItem ToFieldItem(string fieldString)
        {
            var fieldTokens = Utils.SplitText(fieldString, new[] { ' ' }, new[] { "()", "[]" });

            if (fieldTokens.Count == 1)
            {
                var first = fieldTokens[0];
                var fieldItem = new FieldItem
                {
                    isGroupByField = first.StartsWith("groupby|", StringComparison.OrdinalIgnoreCase)
                };

                if (fieldItem.isGroupByField)
                {
                    first = first.Substring(first.IndexOf('|') + 1);
                }

                if (first.IndexOf('.') > 0)
                {
                    var ss = first.Split('.');
                    fieldItem.TableAlias = ss[0];
                    first = ss[1];
                }


                fieldItem.FieldName = first.Trim('[', ']');
                fieldItem.FieldExpression = !string.IsNullOrWhiteSpace(fieldItem.TableAlias) ? fieldItem.TableAlias + "." : "";
                fieldItem.FieldExpression += $"{OpenSquareBracket}{fieldItem.FieldName}{CloseSquareBracket}";

                return fieldItem;
            }
            else if (fieldTokens.Count == 2)
            {
                var first = fieldTokens[0];
                var fieldItem = new FieldItem
                {
                    isGroupByField = first.StartsWith("groupby|", StringComparison.OrdinalIgnoreCase)
                };

                fieldItem.FieldName = fieldTokens[1];
                fieldItem.FieldExpression = ((fieldItem.isGroupByField) ? first.Substring(first.IndexOf('|') + 1) : first);

                return fieldItem;
            }
            else
            {
                var fieldItem = new FieldItem
                {
                    FieldName = fieldTokens.Last(),
                    isGroupByField = fieldTokens.First().StartsWith("groupby|", StringComparison.OrdinalIgnoreCase),
                    FieldExpression = fieldString.Substring(0, fieldString.Length - fieldTokens.Last().Length).Trim()
                };

                if (fieldItem.isGroupByField)
                {
                    fieldItem.FieldExpression = fieldItem.FieldExpression.Substring(fieldItem.FieldExpression.IndexOf('|') + 1);
                }

                return fieldItem;
            }

        }

        private IList<FieldItem> ParseFields(string fieldsString)
        {
            if (string.IsNullOrWhiteSpace(fieldsString))
            {
                return null;
            }

            var tokens = Utils.SplitText(fieldsString, new[] { ',' }, new[] { "()", "[]", "''" });



            var fields = tokens
                .Select(s => ToFieldItem(s.Trim()))
                .ToList();

            return fields;
        }

        public virtual async Task<QueryResult> QueryData(string tableOrViewName, QueryInfoRequestObject queryUrlObject,
            QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null)
        {
            queryUrlObject = queryUrlObject ?? new QueryInfoRequestObject();

            if (AccessMode == SqlAccessMode.Restricted)
            {
                var compiled = await CreateRestrictedCompiler().Compile(tableOrViewName, queryUrlObject);

                using (var connection = CreateConnection())
                {
                    connection.Open();
                    var command = connection.CreateCommand();

                    CreateQueryCommandBuilder().Build(command, compiled);

                    return await ExecuteReader(command, resultType, cancellationToken);
                }
            }

            var parts = tableOrViewName.Split('.');

            var schemaName = parts.Length == 1 ? "dbo" : parts[0];
            var objectName = parts.Length == 1 ? parts[0] : parts[1];

            var fieldsList = (queryUrlObject.Select ?? "").Trim();
            var distinct = false;
            if (fieldsList.StartsWith("distinct ", StringComparison.CurrentCultureIgnoreCase))
            {
                distinct = true;
                fieldsList = fieldsList.Substring("distinct ".Length);
            }
            var queryInfoBase = new QueryInfoBase
            {
                Distinct = distinct,
                Fields = ParseFields(fieldsList),
                Filters = new FilterParser().Parse(queryUrlObject.FilterString, queryUrlObject.FilterParameters),
                OrderBy = new OrderByParser().Parse(queryUrlObject.OrderBy),
                LimitRowsCount = queryUrlObject.Top,
                OffsetRowsCount = queryUrlObject.Skip,
                TableJoins = queryUrlObject.TablesJoin,
                MainTableAlias = queryUrlObject.MainTableAlias
            };

            var queryInfo = new QueryInfo(queryInfoBase, schemaName, objectName);

            return await QueryData(queryInfo, resultType, cancellationToken);
        }

        public virtual async Task<QueryResult> QueryData(QueryInfo query, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null)
        {
            // A QueryInfo carries SQL fragments nobody has checked
            EnsureTrusted("A query given as a QueryInfo");

            using (var connection = CreateConnection())
            {
                connection.Open();
                var command = connection.CreateCommand();

                CreateQueryCommandBuilder().Build(command, query);

                return await ExecuteReader(command, resultType, cancellationToken);
            }
        }

        public virtual async Task<QueryResult> ExecuteSql(ExecuteDto dto, QueryResult.ResultTypes resultType, CancellationToken? cancellationToken = null)
        {
            if (AccessMode == SqlAccessMode.Restricted)
            {
                dto = await ToStoredProcedureCall(dto);
            }

            using (var connection = CreateConnection())
            {
                connection.Open();
                var command = connection.CreateCommand();
                command.CommandType = dto.CommandType ?? (dto.Sql.IndexOf(' ') > 0 ? CommandType.Text : CommandType.StoredProcedure);
                command.CommandText = dto.Sql;
                // add parameters here

                if (dto.Params != null && dto.Params.Count > 0)
                {
                    foreach (var paramName in dto.Params.Keys)
                    {
                        var value = dto.Params[paramName];
                        if (value == null)
                        {
                            value = DBNull.Value;
                        }
                        if (value is JsonElement)
                        {
                            value = JsonElementParamToObject((JsonElement)value);
                        }
                        var direction = dto.ParamDirections != null
                            && dto.ParamDirections.ContainsKey(paramName)
                            && dto.ParamDirections[paramName].ToLower().IndexOf("output") >= 0
                            ? ParameterDirection.InputOutput : ParameterDirection.Input;

                        command.Parameters.Add(CreateDbParameter(paramName, value, direction));
                    }
                }

                return await ExecuteReader(command, resultType, cancellationToken);
            }

        }

        /// <summary>
        /// What a restricted caller may execute: a stored procedure of this database, called by the name the
        /// metadata gives it. SQL text is refused, and so is a procedure the metadata does not list (the server's
        /// own procedures, e.g. <c>sp_executesql</c>, are not in it).
        /// </summary>
        private async Task<ExecuteDto> ToStoredProcedureCall(ExecuteDto dto)
        {
            if (dto == null || dto.CommandType != CommandType.StoredProcedure || string.IsNullOrWhiteSpace(dto.Sql))
            {
                throw new SqlAccessDeniedException("Running SQL needs Admin access to the connection. Your access level can call stored procedures only.");
            }

            SafeObjectName name;
            try
            {
                name = new SafeSqlCompiler(Dialect).ParseObjectName(dto.Sql);
            }
            catch (SqlExpressionException ex)
            {
                throw new SqlAccessDeniedException($"The stored procedure name is not accepted: {ex.Message}.");
            }

            var link = await ResolveDbObject(name.SchemaName, name.ObjectName);
            if (link == null || link.ObjectType != DataObjectTypes.Procedure)
            {
                throw new SqlAccessDeniedException($"'{dto.Sql}' is not a stored procedure of this connection.");
            }

            return new ExecuteDto
            {
                CommandType = CommandType.StoredProcedure,
                Sql = Dialect.QuoteProcedureName(link.SchemaName, link.ObjectName),
                Params = dto.Params,
                ParamDirections = dto.ParamDirections
            };
        }

        /// <summary>
        /// Runs a script that may contain <c>GO</c> separators (see <see cref="SqlBatchSplitter"/>) on ONE
        /// connection, batch by batch, the way SSMS does: a failed batch is reported and the next one still
        /// runs; PRINT / RAISERROR / NOTICE output, per-statement row counts and every server error are
        /// collected per batch. Cancellation ends the current batch and skips the rest; what already ran is
        /// returned, not thrown away. <paramref name="parameters"/> (optional) are bound to every batch that
        /// references them by name; batches that do not are sent unchanged.
        /// </summary>
        public virtual async Task<ScriptExecuteResult> ExecuteScript(string sql, QueryResult.ResultTypes resultType = QueryResult.ResultTypes.Table, CancellationToken? cancellationToken = null, IDictionary<string, object> parameters = null)
        {
            EnsureTrusted("Running a script");

            var batches = SqlBatchSplitter.Split(sql);
            if (batches.Count == 0)
            {
                throw new UiFriendlyException("SQL is empty");
            }

            var token = cancellationToken ?? CancellationToken.None;
            var result = new ScriptExecuteResult { ResultType = resultType };
            var scriptTimer = Stopwatch.StartNew();
            var gate = new object();
            BatchExecuteResult current = null;

            // Messages are raised on the thread that reads the server stream while a batch runs; the sink
            // attaches them to that batch and turns the batch-relative line into a script line.
            void AddMessage(SqlMessage message)
            {
                if (message == null)
                {
                    return;
                }

                lock (gate)
                {
                    var target = current;
                    if (target != null)
                    {
                        message.Line = ToAbsoluteLine(target.StartLine, message.Line);
                        target.Messages.Add(message);
                    }
                    else
                    {
                        result.Messages.Add(message);
                    }
                }
            }

            using (var connection = CreateConnection())
            {
                await connection.OpenAsync(token);

                using (AttachMessageListener(connection, AddMessage))
                {
                    var skipRemaining = false;

                    for (var index = 0; index < batches.Count; index++)
                    {
                        var batch = batches[index];

                        for (var iteration = 1; iteration <= batch.RepeatCount; iteration++)
                        {
                            var batchResult = new BatchExecuteResult
                            {
                                Index = index,
                                Iteration = iteration,
                                RepeatCount = batch.RepeatCount,
                                StartLine = batch.StartLine,
                                EndLine = batch.EndLine
                            };

                            if (skipRemaining || token.IsCancellationRequested || connection.State != ConnectionState.Open)
                            {
                                batchResult.Status = BatchStatus.Skipped;
                                result.Batches.Add(batchResult);
                                continue;
                            }

                            lock (gate)
                            {
                                current = batchResult;
                            }

                            var batchTimer = Stopwatch.StartNew();
                            try
                            {
                                await ExecuteBatch(connection, batch.Sql, batchResult, resultType, AddMessage, parameters, token);
                                batchResult.Status = token.IsCancellationRequested ? BatchStatus.Cancelled : BatchStatus.Succeeded;
                            }
                            catch (Exception) when (token.IsCancellationRequested)
                            {
                                batchResult.Status = BatchStatus.Cancelled;
                            }
                            catch (Exception ex)
                            {
                                foreach (var message in MapErrorMessages(ex, batch.Sql))
                                {
                                    AddMessage(message);
                                }

                                batchResult.Status = BatchStatus.Failed;
                            }
                            finally
                            {
                                batchResult.ElapsedMs = batchTimer.ElapsedMilliseconds;
                                lock (gate)
                                {
                                    current = null;
                                }
                                result.Batches.Add(batchResult);
                            }

                            var isLast = index == batches.Count - 1 && iteration == batch.RepeatCount;

                            if (batchResult.Status == BatchStatus.Cancelled)
                            {
                                result.Cancelled = true;
                                skipRemaining = true;
                            }
                            else if (connection.State != ConnectionState.Open && !isLast)
                            {
                                // Severity >= 20 errors close the connection; nothing after it can run.
                                AddMessage(new SqlMessage
                                {
                                    Kind = SqlMessageKind.Error,
                                    Text = "The connection was closed by the server; the remaining batches were not executed."
                                });
                                skipRemaining = true;
                            }
                        }
                    }

                    if (!result.Cancelled && connection.State == ConnectionState.Open)
                    {
                        await RollbackOpenTransactions(connection, AddMessage, token);
                    }
                }
            }

            result.BatchCount = result.Batches.Count;
            result.Succeeded = result.Batches.Count(b => b.Status == BatchStatus.Succeeded);
            result.Failed = result.Batches.Count(b => b.Status == BatchStatus.Failed);
            result.ElapsedMs = scriptTimer.ElapsedMilliseconds;
            return result;
        }

        private async Task ExecuteBatch(DbConnection connection, string sql, BatchExecuteResult batchResult,
            QueryResult.ResultTypes resultType, Action<SqlMessage> addMessage, IDictionary<string, object> parameters, CancellationToken token)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandType = CommandType.Text;
                command.CommandText = sql;
                // No timeout, as in SSMS; the cancellation token of the request bounds the run instead.
                command.CommandTimeout = 0;
                AddReferencedParameters(command, sql, parameters);

                using (token.Register(() => { try { command.Cancel(); } catch { /* best effort */ } }))
                using (var statementListener = AttachStatementCompleted(command, rows => addMessage(RowsAffectedMessage(rows))))
                using (var reader = await command.ExecuteReaderAsync(token))
                {
                    do
                    {
                        if (token.IsCancellationRequested)
                        {
                            break;
                        }

                        if (reader.FieldCount > 0)
                        {
                            batchResult.ResultSets.Add(ReadResultSet(reader, resultType, token));
                        }
                    }
                    while (reader.NextResult());

                    reader.Close();

                    // Without per-statement counts fall back to the batch total (-1 for pure SELECTs).
                    if (statementListener == null && reader.RecordsAffected >= 0)
                    {
                        addMessage(RowsAffectedMessage(reader.RecordsAffected));
                    }
                }
            }
        }

        /// <summary>
        /// Binds the values of the parameters that <paramref name="batchSql"/> references (<c>@name</c>, whole
        /// word, case-insensitive). Parameters the batch does not mention are left out so the batch is sent as
        /// plain text, exactly as without parameters (SqlClient wraps parameterised batches in sp_executesql,
        /// which would scope temp tables to the batch).
        /// </summary>
        private void AddReferencedParameters(DbCommand command, string batchSql, IDictionary<string, object> parameters)
        {
            if (parameters == null || parameters.Count == 0)
            {
                return;
            }

            foreach (var pair in parameters)
            {
                var name = (pair.Key ?? "").TrimStart('@');
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var pattern = @"(?<![@\w$#])@" + Regex.Escape(name) + @"(?![\w$#])";
                if (!Regex.IsMatch(batchSql, pattern, RegexOptions.IgnoreCase))
                {
                    continue;
                }

                var value = pair.Value;
                if (value is JsonElement element)
                {
                    value = JsonElementParamToObject(element);
                }

                command.Parameters.Add(CreateDbParameter(name, value ?? DBNull.Value));
            }
        }

        /// <summary>
        /// The connection is released after the script, so a transaction the script left open would be
        /// rolled back silently by the pool; do it explicitly and tell the user.
        /// </summary>
        private async Task RollbackOpenTransactions(DbConnection connection, Action<SqlMessage> addMessage, CancellationToken token)
        {
            int open;
            try
            {
                open = await GetOpenTransactionCount(connection, token);
            }
            catch
            {
                return;
            }

            if (open <= 0)
            {
                return;
            }

            try
            {
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "ROLLBACK";
                    await command.ExecuteNonQueryAsync(token);
                }
            }
            catch
            {
                // The warning below still tells the user the transaction did not persist.
            }

            addMessage(new SqlMessage
            {
                Kind = SqlMessageKind.Warning,
                Text = $"The script left {open} open transaction{(open == 1 ? "" : "s")}; rolled back because the connection is released after the script."
            });
        }

        // ---- vendor hooks for ExecuteScript --------------------------------------------------------------

        /// <summary>Subscribes to the informational messages of the connection (PRINT, RAISERROR with low severity, NOTICE). Lines are batch-relative.</summary>
        protected virtual IDisposable? AttachMessageListener(DbConnection connection, Action<SqlMessage> onMessage) => null;

        /// <summary>Subscribes to per-statement row counts; returning null makes the runner use <see cref="DbDataReader.RecordsAffected"/> per batch.</summary>
        protected virtual IDisposable? AttachStatementCompleted(DbCommand command, Action<long> onRowsAffected) => null;

        /// <summary>Turns the exception of a failed batch into one message per server error. Lines are batch-relative.</summary>
        protected virtual IEnumerable<SqlMessage> MapErrorMessages(Exception exception, string batchSql) =>
            new[] { new SqlMessage { Kind = SqlMessageKind.Error, Text = exception.Message } };

        /// <summary>Number of transactions still open on the connection after the script (0 when unknown).</summary>
        protected virtual Task<int> GetOpenTransactionCount(DbConnection connection, CancellationToken token) => Task.FromResult(0);

        protected static SqlMessage RowsAffectedMessage(long rows) => new SqlMessage
        {
            Kind = SqlMessageKind.RowsAffected,
            Text = $"({rows} row{(rows == 1 ? "" : "s")} affected)",
            RowCount = rows
        };

        protected static int? ToAbsoluteLine(int batchStartLine, int? lineInBatch) =>
            lineInBatch > 0 ? batchStartLine + lineInBatch.Value - 1 : (int?)null;

        /// <summary>1-based line of a 1-based character offset in <paramref name="sql"/> (PostgreSQL reports positions, not lines).</summary>
        protected static int? LineFromOffset(string sql, int position)
        {
            if (string.IsNullOrEmpty(sql) || position <= 0)
            {
                return null;
            }

            var line = 1;
            var end = Math.Min(position - 1, sql.Length);
            for (var i = 0; i < end; i++)
            {
                if (sql[i] == '\n')
                {
                    line++;
                }
            }

            return line;
        }


        public virtual async Task<int> ExecuteAsync(CommandType commandType, string sql, object paramsObject = null, CancellationToken? cancellationToken = null)
        {
            EnsureTrusted("Running SQL");

            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new ApplicationException("SQL is empty");
            }

            if (!sql.Contains(" ") && !sql.Contains("\n") && commandType == CommandType.Text)
            {
                throw new ApplicationException("Incorrect SQL. It looks more as a Stored Procedure Name. Please change a Command Type parameter");
            }

            var sqlParams = (paramsObject is Dictionary<string, object>) ?
                (paramsObject as Dictionary<string, object>).ToDictionary(d => d.Key, d => Tuple.Create(d.Value, ParameterDirection.Input))
                : convertToDictionary(paramsObject);

            using (var connection = CreateConnection())
            {
                connection.Open();

                var command = connection.CreateCommand();
                command.CommandType = commandType;
                command.CommandText = sql;

                foreach (var param in sqlParams)
                {
                    var sqlParam = CreateDbParameter(param.Key, param.Value?.Item1 ?? DBNull.Value);
                    sqlParam.Direction = param.Value?.Item2 ?? ParameterDirection.Input;
                    command.Parameters.Add(sqlParam);
                }

                var result = await command.ExecuteNonQueryAsync(cancellationToken ?? new CancellationTokenSource().Token);
                // set output parameters 
                foreach (var outParam in command.Parameters.Cast<DbParameter>()
                    .Where(f => f.Direction == ParameterDirection.InputOutput || f.Direction == ParameterDirection.Output))
                {
                    SetPropertyValue(paramsObject, outParam.ParameterName.Trim('@'), outParam.Value);
                }

                return result;
            }
        }

        public virtual async Task<IList<T>> ExecuteReaderAsync<T>(string sql, Func<IDataReader, T> itemSelector,
            object paramsObject = null, CancellationToken? cancellationToken = null)
        {
            return await ExecuteReaderAsync<T>(sql.IndexOf(' ') > 0 ? CommandType.Text : CommandType.StoredProcedure, sql, itemSelector, paramsObject, cancellationToken);
        }

        public async Task<IList<IList<object>>> ExecuteMultipleResultsReaderAsync(string sql, Func<IDataReader, int, object> itemSelector, object paramsObject = null, CancellationToken? cancellationToken = null)
        {
            EnsureTrusted("Running SQL");

            var commandType = sql.IndexOf(' ') > 0 ? CommandType.Text : CommandType.StoredProcedure;
            var sqlParams = paramsObject as Dictionary<string, object> ?? convertToDictionary(paramsObject)
                .ToDictionary(r => r.Key, r => r.Value.Item1);

            var result = new List<IList<object>>();
            using (var connection = CreateConnection())
            {
                connection.Open();

                var command = connection.CreateCommand();
                command.CommandType = commandType;
                command.CommandText = sql;

                foreach (var param in sqlParams)
                {
                    command.Parameters.Add(CreateDbParameter(param.Key, param.Value ?? DBNull.Value));
                }

                using (var reader = await command.ExecuteReaderAsync(cancellationToken ?? new CancellationTokenSource().Token))
                {
                    if (!reader.HasRows)
                        return result;
                    var resultSetNumber = 0;
                    do
                    {
                        var resultSet = new List<object>();                    

                        while (reader.Read())
                        {
                            var item = itemSelector(reader, resultSetNumber);
                            resultSet.Add(item);
                        }

                        result.Add(resultSet);
                        resultSetNumber++;
                    }
                    while (reader.NextResult());
                }
            }

            return result;
        }

        public virtual async Task<IList<T>> ExecuteReaderAsync<T>(CommandType commandType,
            string sql, Func<IDataReader, T> itemSelector, object paramsObject = null, CancellationToken? cancellationToken = null)
        {
            EnsureTrusted("Running SQL");

            var sqlParams = paramsObject as Dictionary<string, object> ?? convertToDictionary(paramsObject)
                .ToDictionary(r => r.Key, r => r.Value.Item1);

            var result = new List<T>();
            using (var connection = CreateConnection())
            {
                connection.Open();

                var command = connection.CreateCommand();
                command.CommandType = commandType;
                command.CommandText = sql;

                foreach (var param in sqlParams)
                {
                    command.Parameters.Add(CreateDbParameter(param.Key, param.Value ?? DBNull.Value));
                }

                using (var reader = await command.ExecuteReaderAsync(cancellationToken ?? new CancellationTokenSource().Token))
                {
                    if (!reader.HasRows)
                        return result;

                    while (reader.Read())
                    {
                        var item = itemSelector(reader);
                        result.Add(item);
                    }
                }
            }

            return result;
        }

        public virtual async Task<SaveInfo> SaveData(string dbTableName, SaveDataDto saveDataDto, DbObjectInfo dataObject, string[] primaryKeys = null, CancellationToken? cancellationToken = null)
        {
            var requestedTableName = dbTableName;
            dbTableName = WriteTableName(dbTableName, dataObject);

            var dataTable = DtoTableToTable(dbTableName, saveDataDto, dataObject);

            if (primaryKeys != null && primaryKeys.Length > 0)
            {
                EnsureKeyColumns(primaryKeys, dataObject, requestedTableName);
            }

            primaryKeys = (primaryKeys != null && primaryKeys.Length > 0) ? primaryKeys : dataObject.PrimaryKeys
                .Select(f => f.FieldName)
                .ToArray();

            var identityFields = dataObject.Fields.Where(f => f.IsIdentity).Select(f => f.FieldName).ToArray();
            var stringFields = dataObject.Fields.Where(f => f.DataType.Contains("char", StringComparison.CurrentCultureIgnoreCase)).Select(f => f.FieldName).ToArray();

            var pKeysIntersection = dataTable.Columns
                .OfType<DataColumn>()
                .Select(c => c.ColumnName)
                .Intersect(primaryKeys)
                .Count();

            if (saveDataDto.Items?.Length > 0 && pKeysIntersection == 0 && identityFields.Length > 0)
            {
                await AppendData(requestedTableName, new AppendDataDto { Items = saveDataDto.Items, TableData = saveDataDto.TableData }, dataObject);

                return new SaveInfo { Inserted = dataTable.Rows.Count };
            }


            var deleteCount = 0;
            var changeSummary = new ChangeSummary();

            using (var dbConnection = CreateConnection())
            {
                dbConnection.Open();

                if (dataTable.Rows.Count > 0)
                {
                    changeSummary = CreateMergeDataCommand().Execute(dbConnection, dataTable, dbTableName, primaryKeys, identityFields, stringFields);
                }

                // todo: this has to be on a same pipe as other
                if (saveDataDto.ItemsToDelete != null && saveDataDto.ItemsToDelete.Length > 0)
                {
                    var deleteKeys = saveDataDto.ItemsToDelete.Select(dict =>
                    {
                        var fieldsDict = new Dictionary<string, object>(dict, StringComparer.CurrentCultureIgnoreCase);
                        var keysDict = new Dictionary<string, object>();
                        foreach (var key in primaryKeys)
                        {
                            if (!fieldsDict.ContainsKey(key))
                            {
                                throw new UiFriendlyException($@"Missing primary key '{key}'");
                            }
                            keysDict[key] = fieldsDict[key];
                        }

                        return keysDict;
                    }).ToList();

                    deleteCount = CreateDeleteRowsInTableCommand().Execute(dbConnection, deleteKeys.ToDataTable(), dbTableName, primaryKeys).Deleted;
                }
            }
            return new SaveInfo
            {
                Inserted = changeSummary.Inserted,
                Updated = changeSummary.Updated,
                Deleted = deleteCount
            };
        }

        public virtual Task AppendData(string dbTableName, AppendDataDto saveDataDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null)
        {
            dbTableName = WriteTableName(dbTableName, dataObject);
            var table = DtoTableToTable(dbTableName, saveDataDto, dataObject);
            var identityFields = dataObject.Fields.Where(f => f.IsIdentity).Select(f => f.FieldName).ToArray();

            using (var dbConnection = CreateConnection())
            {
                dbConnection.Open();

                CreateAppendDataCommand().Execute(dbConnection, table, dbTableName, identityFields);
            }

            return Task.CompletedTask;
        }

        public virtual Task BulkInsert(string dbTableName, AppendDataDto saveDataDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null)
        {
            dbTableName = WriteTableName(dbTableName, dataObject);
            var table = DtoTableToTable(dbTableName, saveDataDto, dataObject);

            using (var dbConnection = CreateConnection())
            {
                dbConnection.Open();
                CreateBulkInsertCommand().Execute(dbConnection, table, dbTableName, false);
                return Task.CompletedTask;
            }
        }

        public virtual Task<int?> SaveItem(string tableName, Dictionary<string, object> item, DbObjectInfo dataObject, string[] primaryKeys = null, CancellationToken? cancellationToken = null)
        {
            if (primaryKeys != null)
            {
                EnsureKeyColumns(primaryKeys, dataObject, tableName);
            }

            tableName = WriteTableName(tableName, dataObject);

            var identityColumnName = dataObject.Fields.FirstOrDefault(f=>f.IsIdentity)?.FieldName;

            primaryKeys = primaryKeys ?? dataObject.PrimaryKeys
                .Select(f => f.FieldName)
                .ToArray();
            var nonKeyFieldNames = dataObject.Fields
                .Where(f => !primaryKeys.Contains(f.FieldName, StringComparer.CurrentCultureIgnoreCase))
                .Select(f => f.FieldName)
                .ToArray();
            var nonIdentityFieldNames = dataObject.Fields
                .Where(f => !f.IsIdentity)
                .Select(f => f.FieldName)
                .ToArray();

            var fieldNames = item.Keys.Where(f => nonIdentityFieldNames.Contains(f, StringComparer.CurrentCultureIgnoreCase)).ToArray();

            var whereCondition = string.Join(" AND ", primaryKeys.Select(f => $" {OpenSquareBracket}{f}{CloseSquareBracket} = @{f}"));
            var updateIdSql = (primaryKeys.Length == 1 && dataObject.Fields.First(f => f.FieldName.ToLower() == primaryKeys[0].ToLower()).DataType.ToLower() == "int") ?
                $" set @_uniqueId = @{primaryKeys[0]}"
                : " set @_uniqueId = 0";


            var insertStatement = $@"
		            INSERT INTO {tableName}
			            ({string.Join(", ", fieldNames.Select(f => $"{OpenSquareBracket}{f}{CloseSquareBracket}"))})
		            VALUES
			            ({string.Join(", ", fieldNames.Select(f => $"@{f}"))})
                    
                    {SelectScopeIdentity(identityColumnName)}
            ";

            string sql = @$"
	            if (exists(select 1 from {tableName} where {whereCondition}))
	            begin 
		            UPDATE {tableName}
		            SET 
                        {string.Join(", " + Environment.NewLine, fieldNames.Select(f => $"{OpenSquareBracket}{f}{CloseSquareBracket} = @{f}"))}
		            WHERE 
			            {whereCondition}

                    {updateIdSql}

	            end else begin
                    {insertStatement}
	            end
            ";

            // if no keys provided, then we have to insert
            if (primaryKeys.Length == 1 && !item.Keys.Contains(primaryKeys[0], StringComparer.CurrentCultureIgnoreCase))
            {
                sql = insertStatement;
            }

            using (var dbConnection = CreateConnection())
            {
                dbConnection.Open();
                var cmd = dbConnection.CreateCommand();
                cmd.CommandText = sql;

                // Only columns of the table become parameters: nothing else is named in the statement
                foreach (var key in item.Keys.Where(k => dataObject.Fields.Any(f => string.Equals(f.FieldName, k, StringComparison.CurrentCultureIgnoreCase))))
                {
                    cmd.Parameters.Add(CreateDbParameter("@" + key, ToDbParameterValue(item[key])));
                }

                var obj = cmd.ExecuteScalar();
                return Task.FromResult(int.TryParse(obj.ToString(), out var iValue)? (int?)iValue : null);
            }
        }


        public async virtual Task<int> UpdateTable(string tableName, Dictionary<string, object> updateProperties, FilterRequestObject filterDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null)
        {
            filterDto = filterDto ?? new FilterRequestObject();
            var restricted = AccessMode == SqlAccessMode.Restricted;
            var filters = restricted
                ? CreateRestrictedCompiler().CompileFilters(filterDto)
                : new FilterParser().Parse(filterDto.FilterString, filterDto.FilterParameters);

            using (var connection = CreateConnection())
            {
                connection.Open();
                var command = connection.CreateCommand();

                if (restricted)
                {
                    SetUpdateTableCommand(command, WriteTableName(tableName, dataObject), updateProperties, filters, dataObject, compiledFilters: true);
                }
                else
                {
                    BuildUpdateTableCommand(command, tableName, updateProperties, filters, dataObject);
                }

                return await command.ExecuteNonQueryAsync(cancellationToken ?? CancellationToken.None);
            }
        }

        public virtual async Task<int> DeleteFrom(string tableName, FilterRequestObject filterDto, DbObjectInfo dataObject, CancellationToken? cancellationToken = null)
        {
            filterDto = filterDto ?? new FilterRequestObject();
            var restricted = AccessMode == SqlAccessMode.Restricted;
            var filters = restricted
                ? CreateRestrictedCompiler().CompileFilters(filterDto)
                : new FilterParser().Parse(filterDto.FilterString, filterDto.FilterParameters);

            using (var connection = CreateConnection())
            {
                connection.Open();
                var command = connection.CreateCommand();

                if (restricted)
                {
                    SetDeleteFromCommand(command, WriteTableName(tableName, dataObject), filters, compiledFilters: true);
                }
                else
                {
                    BuildDeleteFromCommand(command, tableName, filters);
                }

                return await command.ExecuteNonQueryAsync(cancellationToken ?? CancellationToken.None);
            }
        }

        public virtual async Task<int> ExecuteAsync(string sql, object paramsObject = null, CancellationToken? cancellationToken = null)
        {
            return await ExecuteAsync(sql.IndexOf(' ') > 0 ? CommandType.Text : CommandType.StoredProcedure, sql, paramsObject, cancellationToken);
        }

        /// <summary>
        /// Runs <paramref name="statements"/> one command at a time on a single connection inside one transaction;
        /// the first failure rolls everything back and rethrows. Separate commands (rather than one multi-statement
        /// batch) let a statement reference a column created by a previous one: SQL Server would otherwise fail
        /// compiling the batch and Npgsql parses every statement of a command up front.
        /// </summary>
        public virtual async Task ExecuteInTransactionAsync(IReadOnlyList<string> statements, CancellationToken? cancellationToken = null)
        {
            if (statements == null || statements.Count == 0)
            {
                return;
            }

            EnsureTrusted("Running SQL");

            var token = cancellationToken ?? CancellationToken.None;

            using (var connection = CreateConnection())
            {
                await connection.OpenAsync(token);

                using (var transaction = await connection.BeginTransactionAsync(token))
                {
                    try
                    {
                        foreach (var sql in statements)
                        {
                            using (var command = connection.CreateCommand())
                            {
                                command.Transaction = transaction;
                                command.CommandType = CommandType.Text;
                                command.CommandText = sql;
                                // Table rewrites (copying a column, rebuilding a key) can take a while on big tables
                                command.CommandTimeout = 300;
                                await command.ExecuteNonQueryAsync(token);
                            }
                        }

                        await transaction.CommitAsync(token);
                    }
                    catch
                    {
                        // SQL Server may already have rolled back on a batch-aborting error; a second rollback
                        // throws and would hide the real failure.
                        try { await transaction.RollbackAsync(CancellationToken.None); } catch { }
                        throw;
                    }
                }
            }
        }

        protected abstract DbConnection CreateConnection();

        protected virtual void BuildDeleteFromCommand(DbCommand command, string tableName, IList<FilterItem> filters)
        {
            SetDeleteFromCommand(command, FormatTableName(tableName), filters, compiledFilters: false);
        }

        /// <param name="tableName">The table as it is written into the statement.</param>
        /// <param name="compiledFilters">The filter fields are finished SQL (<see cref="RestrictedQueryCompiler"/>).</param>
        private void SetDeleteFromCommand(DbCommand command, string tableName, IList<FilterItem> filters, bool compiledFilters)
        {
            var whereCondition = CreateWhereCondition(command, filters, compiledFilters);
            var sql = $@"
                DELETE FROM {tableName}
                {(string.IsNullOrWhiteSpace(whereCondition) ? " " : "where ")} {whereCondition}
            ";

            command.CommandType = CommandType.Text;
            command.CommandText = sql;
        }

        /// <summary>The update of a trusted caller without table metadata. <see cref="UpdateTable"/> calls the overload that takes it.</summary>
        protected virtual void BuildUpdateTableCommand(DbCommand command, string tableName, Dictionary<string, object> updateProperties, IList<FilterItem> filters)
        {
            BuildUpdateTableCommand(command, tableName, updateProperties, filters, null);
        }

        /// <summary>The update of a trusted caller: the table name is written as given, the columns are checked against <paramref name="dataObject"/> when there is one.</summary>
        protected virtual void BuildUpdateTableCommand(DbCommand command, string tableName, Dictionary<string, object> updateProperties, IList<FilterItem> filters, DbObjectInfo dataObject)
        {
            SetUpdateTableCommand(command, tableName, updateProperties, filters, dataObject, compiledFilters: false);
        }

        /// <param name="tableName">The table as it is written into the statement.</param>
        /// <param name="dataObject">The table's metadata, when the host has it: the columns to set are checked against it.</param>
        /// <param name="compiledFilters">The filter fields are finished SQL (<see cref="RestrictedQueryCompiler"/>).</param>
        private void SetUpdateTableCommand(DbCommand command, string tableName, Dictionary<string, object> updateProperties, IList<FilterItem> filters,
            DbObjectInfo dataObject, bool compiledFilters)
        {
            if (updateProperties == null || updateProperties.Count == 0)
            {
                throw new UiFriendlyException("Nothing to update: no properties are provided.");
            }

            // The column names are written into the statement, so each one is a column of the table (when the
            // metadata is at hand) and always quoted; the values travel as parameters with generated names.
            var assignments = new List<string>();
            foreach (var property in updateProperties)
            {
                var column = (property.Key ?? "").Trim('@').Trim(']', '[');
                var exact = false;

                if (dataObject?.Fields != null && dataObject.Fields.Count > 0)
                {
                    var field = dataObject.Fields.FirstOrDefault(f => string.Equals(f.FieldName, column, StringComparison.OrdinalIgnoreCase));
                    if (field == null)
                    {
                        throw new UiFriendlyException($"Field {column} does not exists in table {tableName}");
                    }

                    column = field.FieldName;
                    exact = true;
                }
                else if (AccessMode == SqlAccessMode.Restricted)
                {
                    throw new SqlAccessDeniedException($"The columns of {tableName} are not known, so they cannot be updated.");
                }

                var parameterName = $"@Set_{assignments.Count}";
                command.Parameters.Add(CreateDbParameter(parameterName, ToDbParameterValue(property.Value)));
                assignments.Add($"{Dialect.QuoteIdentifier(column, exact)} = {parameterName}");
            }

            var whereCondition = CreateWhereCondition(command, filters, compiledFilters);
            var sql = $@"
                update {tableName}
                set
                    {string.Join(", ", assignments)}

                {(string.IsNullOrWhiteSpace(whereCondition) ? " " : "where ")} {whereCondition}
            ";

            command.CommandType = CommandType.Text;
            command.CommandText = sql;
        }

        private string CreateWhereCondition(DbCommand command, IList<FilterItem> filters, bool compiledFilters)
        {
            var builder = CreateQueryCommandBuilder();
            return compiledFilters
                ? builder.CreateCompiledWhereCondition(filters, command.Parameters)
                : builder.CreateWhereCondition(filters, command.Parameters);
        }

        protected abstract DbParameter CreateDbParameter(string name, object value, ParameterDirection direction = ParameterDirection.Input);

        protected string GetSqlOperation(FilterOperation filterOperation)
        {
            switch (filterOperation)
            {
                case FilterOperation.Equal:
                    return "=";
                case FilterOperation.NotEqual:
                    return "<>";
                case FilterOperation.GreaterThan:
                    return ">";
                case FilterOperation.GreaterThanOrEqual:
                    return ">=";
                case FilterOperation.LessThan:
                    return "<";
                case FilterOperation.LessThanOrEqual:
                    return "<=";
                case FilterOperation.Between:
                    return "BETWEEN";
                case FilterOperation.Like:
                    return "LIKE";
                case FilterOperation.NotLike:
                    return "NOT LIKE";
                case FilterOperation.In:
                    return "IN";
                case FilterOperation.NotIn:
                    return "NOT IN";
                case FilterOperation.IsNull:
                    return "IS NULL";
                case FilterOperation.IsNotNull:
                    return "IS NOT NULL";
                default:
                    throw new ApplicationException("Unknown FilterOperation");
            }
        }

        private object ToDbParameterValue(object value)
        {
            if (value == null) return DBNull.Value;

            if (value is JsonElement)
            {
                return Utils.JsonElementToObject((JsonElement)value);
            }
            else
            {
                return value;

            }
        }

        private static void SetPropertyValue(object targetObject, string propertyName, object value)
        {
            if (targetObject == null)
            {
                return;
            }

            var pInfo = targetObject.GetType().GetProperty(propertyName);

            if (pInfo.PropertyType.IsPrimitive || pInfo.PropertyType == typeof(DateTime))
            {
                // correct value if needed
                if (pInfo.PropertyType == typeof(int) && !(value is int))
                    value = int.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(uint) && !(value is uint))
                    value = uint.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(short) && !(value is short))
                    value = short.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(ushort) && !(value is ushort))
                    value = ushort.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(double) && !(value is double))
                    value = double.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(long) && !(value is long))
                    value = long.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(ulong) && !(value is ulong))
                    value = ulong.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(byte) && !(value is byte))
                    value = byte.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(float) && !(value is float))
                    value = float.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(decimal) && !(value is decimal))
                    value = decimal.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(DateTime) && !(value is DateTime))
                    value = DateTime.Parse(value.ToString());

                if (pInfo.PropertyType == typeof(bool) && !(value is bool))
                {
                    var str = value.ToString().ToLower();
                    value = str == "1" || str == "true" || str == "yes" || str == "on";
                }
            }

            pInfo.SetValue(targetObject, value);

        }

        private object JsonElementParamToObject(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.Undefined)
            {
                return DBNull.Value;
            }

            if (value.ValueKind == JsonValueKind.True)
            {
                return true;
            }
            if (value.ValueKind == JsonValueKind.False)
            {
                return false;
            }
            if (value.ValueKind == JsonValueKind.String)
            {
                var str = value.GetString();
                return (str.Length >= 10 && Utils.TryParseClientDate(str, out var dt)) ? dt : (object)str;
            }
            if (value.ValueKind == JsonValueKind.Number)
            {
                return value.TryGetInt32(out var btValue) ? (object)btValue
                    : value.TryGetDouble(out var dblValue) ? (object)dblValue
                    : value.TryGetDecimal(out var dcmValue) ? (object)dcmValue
                    : value.GetRawText();
            }

            if (value.ValueKind == JsonValueKind.Array || value.ValueKind == JsonValueKind.Object)
            {
                return JsonSerializer.Serialize(value);
            }

            return value.GetRawText();
        }

        private static Dictionary<string, Tuple<object, ParameterDirection>> convertToDictionary(object obj)
        {
            var dict = new Dictionary<string, Tuple<object, ParameterDirection>>();
            if (obj == null)
            {
                return dict;
            }

            foreach (PropertyDescriptor property in TypeDescriptor.GetProperties(obj))
            {
                var attr = property.Attributes.OfType<SqlParameterAttribute>().FirstOrDefault();
                dict[property.Name] = Tuple.Create(property.GetValue(obj), attr?.Direction ?? ParameterDirection.Input);
            }

            return dict;
        }

        private async Task<QueryResult> ExecuteReader(DbCommand command, QueryResult.ResultTypes resultType, CancellationToken? cancellationToken = null)
        {
            var token = cancellationToken ?? CancellationToken.None;
            var resultSets = new List<QueryResultSet>();
            var cancelled = false;
            var recordsAffected = -1;

            using (var reader = await command.ExecuteReaderAsync(token))
            {
                // A batch can return several result sets (e.g. two SELECTs, or a procedure with multiple SELECTs).
                // Walk all of them; statements without a result set (INSERT/UPDATE/DELETE with NOCOUNT OFF) have FieldCount == 0 and are skipped.
                do
                {
                    if (token.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }

                    if (reader.FieldCount > 0)
                    {
                        resultSets.Add(ReadResultSet(reader, resultType, token));
                    }
                }
                while (reader.NextResult());

                // Cumulative across all statements in the batch; -1 for pure SELECTs.
                recordsAffected = reader.RecordsAffected;
            }

            var result = new QueryResult { ResultType = resultType };

            var first = resultSets.FirstOrDefault() ?? CreateEmptyResultSet(resultType);
            result.Table = first.Table;
            result.Items = first.Items;
            result.Fields = first.Fields;
            result.AdditionalResultSets = resultSets.Skip(1).ToList();

            if (cancelled)
            {
                result.Message = "Query cancelled";
            }
            else if (recordsAffected > 0)
            {
                result.Message = $"{recordsAffected} record{(recordsAffected > 1 ? "s" : "")} affected.";
            }

            var outParams = command.Parameters.OfType<DbParameter>()
                .Where(p => p.Direction == ParameterDirection.Output || p.Direction == ParameterDirection.InputOutput)
                .ToArray();

            if (outParams.Length > 0)
            {
                result.OutputParameters = outParams.ToDictionary(p => p.ParameterName.Trim('@'), p => p.Value);
            }

            return result;
        }

        private static QueryResultSet CreateEmptyResultSet(QueryResult.ResultTypes resultType)
        {
            var set = new QueryResultSet { Fields = new List<QueryResult.ResultFieldInfo>() };

            if (resultType == QueryResult.ResultTypes.Table)
            {
                set.Table = new Table
                {
                    FieldNames = new string[0],
                    FieldDataTypes = new Table.ConsolidatedDataTypes[0],
                    Rows = new List<object[]>()
                };
            }
            else
            {
                set.Items = new List<Dictionary<string, object>>();
            }

            return set;
        }

        /// <summary>
        /// Reads the current result set of the reader (columns + rows) into a <see cref="QueryResultSet"/>.
        /// Does not advance to the next result set.
        /// </summary>
        private static QueryResultSet ReadResultSet(DbDataReader reader, QueryResult.ResultTypes resultType, CancellationToken token)
        {
            var set = new QueryResultSet { Fields = new List<QueryResult.ResultFieldInfo>() };

            for (int i = 0; i < reader.FieldCount; i++)
            {
                set.Fields.Add(new QueryResult.ResultFieldInfo
                {
                    FieldName = reader.GetName(i),
                    DataType = reader.GetFieldType(i).ToDataType()
                });
            }

            if (resultType == QueryResult.ResultTypes.Table)
            {
                set.Table = new Table
                {
                    FieldNames = set.Fields.Select(f => f.FieldName).ToArray(),
                    FieldDataTypes = set.Fields.Select(f => f.DataType).ToArray(),
                    Rows = new List<object[]>()
                };
            }
            else
            {
                set.Items = new List<Dictionary<string, object>>();
            }

            if (!reader.HasRows)
            {
                return set;
            }

            while (reader.Read() && !token.IsCancellationRequested)
            {
                if (resultType == QueryResult.ResultTypes.Table)
                {
                    var row = new object[reader.FieldCount];
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);

                        if (set.Table.FieldDataTypes[i] == Table.ConsolidatedDataTypes.Date
                           && row[i] is DateTime
                           && ((DateTime)row[i]).TimeOfDay.Ticks != 0
                           )
                        {
                            set.Table.FieldDataTypes[i] = Table.ConsolidatedDataTypes.DateTime;
                            set.Fields[i].DataType = Table.ConsolidatedDataTypes.DateTime;
                        }
                    }
                    set.Table.Rows.Add(row);
                }
                else
                {
                    var row = new Dictionary<string, object>(reader.FieldCount);

                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        var name = reader.GetName(i);
                        row[name] = reader.IsDBNull(i) ? null : reader.GetValue(i);

                        if (set.Fields[i].DataType == Table.ConsolidatedDataTypes.Date
                           && row[name] is DateTime
                           && ((DateTime)row[name]).TimeOfDay.Ticks != 0
                           )
                        {
                            set.Fields[i].DataType = Table.ConsolidatedDataTypes.DateTime;
                        }
                    }

                    set.Items.Add(row);
                }
            }

            return set;
        }

        protected class InItem
        {
            public object v { get; set; }
        }
    }

}
