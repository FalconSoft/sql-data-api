using FalconSoft.SqlData.Security;
using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FalconSoft.SqlData.ForSybaseAse
{
    public class SybaseAseMetadataProvider : ISqlMetadataProvider
    {
        private readonly string _connectionString;

        public SybaseAseMetadataProvider(string connectionString)
        {
            _connectionString = connectionString;
        }

        private string DbObjectsSql
        {
            get
            {
                return $@"
                    SELECT 
                        u.name SchemaName, 
                        o.name ObjectName, 
                        CASE 
                            WHEN o.type = 'U' THEN 'Table' 
                            WHEN o.type = 'V' THEN 'View' 
                            WHEN o.type = 'P' THEN 'Procedure' 
                        END ObjectType
                    FROM sysobjects o 
                        INNER JOIN sysusers u ON o.uid = u.uid
                    WHERE (o.type = 'U' OR o.type = 'V' OR o.type = 'P') 
                ";
            }
        }

        public async Task<IList<DbObjectLink>> SearchDbObjectLinks(string searchText = "")
        {
            var sql = DbObjectsSql;
            var paramsDict = new Dictionary<string, object>();

            if (string.IsNullOrWhiteSpace(searchText) || searchText.Trim('\'', '%', '*').Length == 0)
            {
                return new List<DbObjectLink>();
            }

            if ((searchText.StartsWith('\'') && searchText.EndsWith('\'')) || (searchText.StartsWith('"') && searchText.EndsWith('"')))
            {
                paramsDict.Add("@objectName", searchText.Trim('\'', '"').ToLower());
                sql += " AND LOWER(u.name + '.' + o.name) = @objectName";
            }
            else
            {
                if (searchText.Contains('*'))
                {
                    searchText = searchText.Replace("*", "%");
                }

                if (!searchText.Contains('%'))
                {
                    searchText = $"%{searchText}%";
                }

                paramsDict.Add("@objectName", searchText.Trim('\'', '"').ToLower());
                sql += " AND LOWER(u.name + '.' + o.name) like @objectName";
            }

            var links = await new SybaseAseDataProvider(_connectionString)
                .ExecuteReaderAsync(sql,
                r => new DbObjectLink
                {
                    ObjectName = r.GetValue<string>("ObjectName"),
                    SchemaName = r.GetValue<string>("SchemaName"),
                    ObjectType = r.GetEnumValue<DataObjectTypes>("ObjectType")
                }, paramsDict);

            return links;
        }

        public async Task<IList<DbObjectLink>> GetDbObjectLinks(string? dbObjectName = null)
        {

            var sql = DbObjectsSql;

            var paramsDict = new Dictionary<string, object>();

            if (!string.IsNullOrWhiteSpace(dbObjectName))
            {
                var nameParts = dbObjectName?.Split('.') ?? new string[0];

                paramsDict.Add("@schemaName", nameParts.Length == 1 ? "dbo" : nameParts[0].Trim(']', '['));
                paramsDict.Add("@objectName", nameParts.Length == 1 ? nameParts[0].Trim(']', '[') : nameParts[1].Trim(']', '['));

                sql += " AND u.name = @schemaName AND o.name = @objectName";
            }
            else
            {
                sql += " ";
            }

            var links = await new SybaseAseDataProvider(_connectionString)
                .ExecuteReaderAsync(sql,
                r => new DbObjectLink
                {
                    ObjectName = r.GetValue<string>("ObjectName"),
                    SchemaName = r.GetValue<string>("SchemaName"),
                    ObjectType = r.GetEnumValue<DataObjectTypes>("ObjectType")
                }, paramsDict);

            return links;
        }

        public async Task<DbObjectInfo?> GetDbObject(string dbObjectName, IList<TableLoadingOptions> loadingOptions)
        {
            var parts = dbObjectName.Split('.');

            string ownerName = parts.Length == 1 ? "dbo" : parts[0].Trim(']', '[');
            string objectName = parts.Length == 1 ? parts[0].Trim(']', '[') : parts[1].Trim(']', '[');

            var link = (await GetDbObjectLinks(dbObjectName)).FirstOrDefault();

            if (link == null) { return null; }

            var dataObject = new DbObjectInfo
            {
                ObjectName = link.ObjectName,
                SchemaName = link.SchemaName,
                ObjectType = link.ObjectType,
            };

            var fieldsSql = @$"
                exec sp_columns {SqlDialect.SybaseAse.QuoteLiteral(objectName)}, {SqlDialect.SybaseAse.QuoteLiteral(ownerName)}
            ";

            var primaryKeysSql = @$"
                exec sp_pkeys {SqlDialect.SybaseAse.QuoteLiteral(objectName)}, {SqlDialect.SybaseAse.QuoteLiteral(ownerName)}
            ";

            var parametersSql = @"
                SELECT 
	                'Input' as ParameterDirection,
	                col.name AS ParameterName, 
	                ty.name AS DataType, 
	                col.length AS Size
                FROM sysobjects t 
	                INNER JOIN sysusers u ON t.uid = u.uid
	                INNER JOIN syscolumns col ON t.id=col.id 
	                INNER JOIN systypes ty ON ty.usertype=col.usertype
                WHERE t.type = 'P' AND u.name = @ownerName AND t.name = @objectName
            ";

            var sqlApi = new SybaseAseDataProvider(_connectionString);

            if (loadingOptions.Contains(TableLoadingOptions.Fields))
            {
                var items = await sqlApi
                    .ExecuteReaderAsync(fieldsSql,
                    r => new FieldInfo
                    {
                        DataType = r.GetValue<string>("type_name"),
                        FieldName = r.GetValue<string>("column_name"),
                        IsNullable = r.GetValue<object>("nullable").ToString() == "1",
                        IsIdentity = r.GetValue<string>("type_name").ToLower().EndsWith("identity"),
                        OrdinalPosition = Convert.ToInt32(r.GetValue<object>("colid")),
                        Size = r.GetValue<int?>("length")
                    }
                );

                dataObject.Fields = items;
            }

            if (loadingOptions.Contains(TableLoadingOptions.PrimaryKeys))
            {
                var items = await sqlApi
                    .ExecuteReaderAsync(primaryKeysSql,
                        r => new PrimaryKeyInfo
                        {
                            FieldName = r.GetValue<string>("column_name")
                        }
                    );

                if (items.Count > 0)
                {
                    dataObject.PrimaryKeys = items;
                }
            }

            if (loadingOptions.Contains(TableLoadingOptions.SqlText))
            {

                var sqlText = new StringBuilder();

                await sqlApi.ExecuteMultipleResultsReaderAsync(
                    $"sp_helptext {SqlDialect.SybaseAse.QuoteLiteral($"{ownerName}.{objectName}")}",
                    (r, resultSetIndex) =>
                    {
                        if (resultSetIndex == 1)
                        {
                            sqlText.Append(r.GetString(0));
                        }
                        return sqlText;
                    }
                    );

                if (sqlText.Length > 0)
                {
                    dataObject.SqlText = sqlText.ToString().Trim()
                        .Replace("create view ", "CREATE OR REPLACE VIEW ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create proc ", "CREATE OR REPLACE PROCEDURE ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create procedure ", "CREATE OR REPLACE PROCEDURE ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create  procedure ", "CREATE OR REPLACE PROCEDURE ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create   procedure ", "CREATE OR REPLACE PROCEDURE ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create    procedure ", "CREATE OR REPLACE PROCEDURE ", StringComparison.OrdinalIgnoreCase)
                        + "\n";
                }
            }

            if (loadingOptions.Contains(TableLoadingOptions.Params))
            {
                var items = await sqlApi.ExecuteReaderAsync(
                    parametersSql, reader => new ParameterInfo
                    {
                        ParameterName = reader.GetValue<string>("ParameterName"),
                        DataType = reader.GetValue<string>("DataType"),
                        Size = reader.GetValue<int?>("Size", null),
                        ParameterDirection = reader.GetEnumValue<ParameterDirection>("ParameterDirection")
                    },
                    new
                    {
                        ownerName = ownerName,
                        objectName = objectName
                    });

                if (items.Count > 0)
                    dataObject.Parameters = items;

            }

            return dataObject;
        }

        public async Task SaveDbObject(string dbObjectName, DbObjectInfo sqlTable)
        {
            var parts = dbObjectName.Split('.');

            string schemaName = parts.Length == 1 ? "dbo" : parts[0];
            string newTableName = parts.Length == 1 ? parts[0] : parts[1];
            string objectName = sqlTable.NewObjectName ?? sqlTable.ObjectName;

            var sqlApi = new SybaseAseDataProvider(_connectionString);

            if (sqlTable.ObjectType != DataObjectTypes.Table)
            {
                await sqlApi.ExecuteAsync(sqlTable.SqlText);
                return;
            }

            string formatDataType(string dataType, int? size)
            {
                int length = size ?? 0;
                return (length == 0) ? dataType : (length > 0) ? $"{dataType}({length})" : $"{dataType}(MAX)";
            }

            async Task createDataObject(DbObjectInfo dataObject)
            {
                Func<FieldInfo, bool> isNullable = (FieldInfo fInfo) => fInfo.IsNullable
                        && dataObject.PrimaryKeys.FirstOrDefault(pk => pk.FieldName.ToLower() == fInfo.FieldName.ToLower()) == null;

                var fieldsSql = string.Join(",\n",
                    dataObject.Fields
                        .Select(f => $"\t[{f.FieldName}] {formatDataType(f.DataType, f.Size)} {(f.IsIdentity ? "identity" : "")} {(isNullable(f) ? "NULL" : "NOT NULL")}"));

                var keyFields = string.Join(",", dataObject.PrimaryKeys.Select(f => $"[{f.FieldName}]"));

                var createSchemaSql = $@"
            create table {schemaName}.{objectName} 
            (
                {fieldsSql}                
            )";

                await sqlApi.ExecuteAsync(createSchemaSql);

                await sqlApi.ExecuteAsync(
                    $"alter table {schemaName}.{objectName} ADD PRIMARY KEY ({keyFields})"
                    );

            }

            var existingTable = await GetDbObject($"{schemaName}.{objectName}", new[] { TableLoadingOptions.Fields, TableLoadingOptions.PrimaryKeys });

            if (existingTable == null)
            {
                await createDataObject(sqlTable);
            }
            else
            {
                throw new UiFriendlyException("Altering existing table is not allowed yet.");
            }
        }

        public async Task DeleteDbObject(string dbObjectName)
        {
            var objectInfo = await GetDbObject(dbObjectName, new TableLoadingOptions[0]);
            var sqlApi = new SybaseAseDataProvider(_connectionString);

            if (objectInfo != null)
            {
                await sqlApi.ExecuteAsync($"DROP {objectInfo.ObjectType.ToString().ToUpper()} {dbObjectName}");
            }
        }

        public Task<IList<TableRelationshipInfo>> GetTableRelationships(string dbObjectName) =>
            throw new NotSupportedException("Foreign key relationships are not supported for Sybase ASE connections");

        public Task SaveTableRelationships(string dbObjectName, TableRelationshipsChanges changes) =>
            throw new NotSupportedException("Foreign key relationships are not supported for Sybase ASE connections");

        public Task<IList<TableIndexDefinition>> GetTableIndexes(string dbObjectName) =>
            throw new NotSupportedException("Indexes and keys are not supported for Sybase ASE connections");

        public Task SaveTableIndexes(string dbObjectName, TableIndexesChanges changes) =>
            throw new NotSupportedException("Indexes and keys are not supported for Sybase ASE connections");
    }
}
