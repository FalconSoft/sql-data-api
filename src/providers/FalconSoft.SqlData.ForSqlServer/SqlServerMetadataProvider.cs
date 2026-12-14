using FalconSoft.SqlData.Security;
using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FalconSoft.SqlData.ForSqlServer
{
    public class SqlServerMetadataProvider : ISqlMetadataProvider
    {
        private readonly string _connectionString;

        public SqlServerMetadataProvider(string connectionString)
        {
            _connectionString = connectionString;
        }

        private string DbObjectsSql
        {
            get
            {
                return $@"
             with objects_cte as 
            (
                select 
	                TABLE_SCHEMA SchemaName,
	                TABLE_NAME ObjectName,
	                case 
                        when TABLE_TYPE = 'BASE TABLE' THEN 'Table' 
                        WHEN TABLE_TYPE = 'VIEW' THEN 'View' 
                        ELSE TABLE_TYPE 
                    END 'ObjectType',
	                case 
                        when TABLE_TYPE = 'BASE TABLE' THEN 1 
                        WHEN TABLE_TYPE = 'VIEW' THEN 2 
                        ELSE 0 
                    END 'ObjectTypeOrder',
                    
                    TABLE_SCHEMA + '.' + TABLE_NAME FullDbName
                from INFORMATION_SCHEMA.TABLES
                
                UNION ALL

                SELECT 
	                ROUTINE_SCHEMA SchemaName, 
	                ROUTINE_NAME ObjectName,
	                'Procedure' ObjectType,
                    3 ObjectTypeOrder,
                    ROUTINE_SCHEMA + '.' + ROUTINE_NAME FullDbName
                FROM INFORMATION_SCHEMA.ROUTINES
                WHERE ROUTINE_TYPE = 'PROCEDURE'

                UNION ALL

                SELECT 
	                ROUTINE_SCHEMA SchemaName, 
	                ROUTINE_NAME ObjectName,
	                'Function' ObjectType,
                    3 ObjectTypeOrder,
                    ROUTINE_SCHEMA + '.' + ROUTINE_NAME FullDbName
                FROM INFORMATION_SCHEMA.ROUTINES
                WHERE ROUTINE_TYPE = 'FUNCTION'
             )
                
             select * from objects_cte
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
                sql += " WHERE LOWER(FullDbName) = @objectName";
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
                sql += " WHERE LOWER(FullDbName) like @objectName";
            }

            var links = await new SqlServerDataProvider(_connectionString)
                .ExecuteReaderAsync(sql,
                r => new DbObjectLink
                {
                    ObjectName = r.GetValue<string>("ObjectName"),
                    SchemaName = r.GetValue<string>("SchemaName"),
                    ObjectType = r.GetEnumValue<DataObjectTypes>("ObjectType")
                }, paramsDict);

            return links;
        }

        public async Task<IList<DbObjectLink>> GetDbObjectLinks(string dbObjectName = null)
        {

            var sql = DbObjectsSql;

            var paramsDict = new Dictionary<string, object>();

            if (!string.IsNullOrWhiteSpace(dbObjectName))
            {
                var nameParts = dbObjectName?.Split('.') ?? new string[0];

                paramsDict.Add("@schemaName", nameParts.Length == 1 ? "dbo" : nameParts[0].Trim(']','['));
                paramsDict.Add("@objectName", nameParts.Length == 1 ? nameParts[0].Trim(']', '[') : nameParts[1].Trim(']', '['));

                sql += " where SchemaName = @schemaName AND ObjectName = @objectName";
            }
            else
            {
                sql += " ORDER BY ObjectTypeOrder, SchemaName, ObjectName";
            }

            var links = await new SqlServerDataProvider(_connectionString)
                .ExecuteReaderAsync(sql,
                r => new DbObjectLink
                {
                    ObjectName = r.GetValue<string>("ObjectName"),
                    SchemaName = r.GetValue<string>("SchemaName"),
                    ObjectType = r.GetEnumValue<DataObjectTypes>("ObjectType")
                }, paramsDict);

            return links;
        }

        public async Task<DbObjectInfo> GetDbObject(string dbObjectName, IList<TableLoadingOptions> loadingOptions)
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

            var fieldsSql = @"
                SELECT 
                    COLUMNPROPERTY(object_id(c.TABLE_SCHEMA + '.' + c.TABLE_NAME), c.COLUMN_NAME, 'IsIdentity') 'IsIdentity',
	                c.TABLE_SCHEMA 'OwnerName', c.TABLE_NAME 'TableName', 
                    c.COLUMN_NAME 'FieldName', 
	                c.DATA_TYPE 'DataType', 
                    c.ORDINAL_POSITION 'OrdinalPosition',
                    CAST(case when c.IS_NULLABLE='YES' then 1 else 0 end as bit) 'IsNullable',
                    c.CHARACTER_MAXIMUM_LENGTH 'Size',
                    CAST(c.NUMERIC_PRECISION as int) 'NumericPrecision',
                    CAST(c.NUMERIC_SCALE as int) 'NumericScale',
                    CAST(c.DATETIME_PRECISION as int) 'DateTimePrecision'
                FROM INFORMATION_SCHEMA.COLUMNS c
                WHERE c.TABLE_SCHEMA = @ownerName AND  c.TABLE_NAME = @tableName
                ORDER BY c.ORDINAL_POSITION ASC
            ";

            var primaryKeysSql = @"
				SELECT 
					Col.CONSTRAINT_NAME 'ConstraintName',
					Col.COLUMN_NAME 'FieldName'
				from  INFORMATION_SCHEMA.TABLE_CONSTRAINTS Tab 
					inner join INFORMATION_SCHEMA.CONSTRAINT_COLUMN_USAGE Col 
						on Col.Constraint_Name = Tab.Constraint_Name AND Col.Table_Schema = Tab.Table_Schema AND Col.Table_Name = Tab.Table_Name
                WHERE 
	                Constraint_Type = 'PRIMARY KEY' AND Col.Table_Schema = @ownerName AND Col.Table_Name = @tableName
            ";

            var parametersSql = @"
                SELECT 
	                case 
		                when PARAMETER_MODE='IN' then 'Input'
		                when PARAMETER_MODE='OUT' then 'Output'
		                when PARAMETER_MODE='INOUT' then 'InputOutput'
		                when PARAMETER_MODE='RETVAL' then 'ReturnValue'
		                else PARAMETER_MODE
	                END
	                as	ParameterDirection,
	                PARAMETER_NAME ParameterName,
	                DATA_TYPE DataType,
	                CHARACTER_MAXIMUM_LENGTH 'Size'
                FROM INFORMATION_SCHEMA.PARAMETERS 
                where 
	                SPECIFIC_SCHEMA = @ownerName AND SPECIFIC_NAME = @objectName
            ";

            var sqlApi = new SqlServerDataProvider(_connectionString);

            if (loadingOptions.Contains(TableLoadingOptions.Fields))
            {
                var items = await sqlApi
                    .ExecuteReaderAsync(fieldsSql,
                    r =>
                    {
                        var dataType = r.GetValue<string>("DataType");
                        // Only the part of the type the designer can edit: length for strings, precision / scale
                        // for decimals and fractional seconds. int reports precision 10 and text a huge length,
                        // which must not turn into a type change on save.
                        int? size = null, scale = null;
                        switch (SqlServerTableDdlBuilder.GetSizeKind(dataType))
                        {
                            case TypeSizeKind.Length:
                                size = r.GetValue<int?>("Size");
                                break;
                            case TypeSizeKind.Precision:
                                size = r.GetValue<int?>("DateTimePrecision");
                                break;
                            case TypeSizeKind.PrecisionScale:
                                size = r.GetValue<int?>("NumericPrecision");
                                scale = r.GetValue<int?>("NumericScale");
                                break;
                        }

                        return new FieldInfo
                        {
                            DataType = dataType,
                            FieldName = r.GetValue<string>("FieldName"),
                            IsNullable = r.GetValue<bool>("IsNullable"),
                            IsIdentity = r.GetValue<int>("IsIdentity") == 1,
                            OrdinalPosition = r.GetValue<int>("OrdinalPosition"),
                            Size = size,
                            Scale = scale,
                        };
                    },
                    new { ownerName = ownerName, tableName = objectName }
                );

                dataObject.Fields = items;
            }

            if (loadingOptions.Contains(TableLoadingOptions.PrimaryKeys))
            {
                var items = await sqlApi
                    .ExecuteReaderAsync(primaryKeysSql,
                        r => new PrimaryKeyInfo
                        {
                            Name = r.GetValue<string>("ConstraintName"),
                            FieldName = r.GetValue<string>("FieldName")
                        },
                        new { ownerName = ownerName, tableName = objectName }
                    );

                if (items.Count > 0)
                {
                    dataObject.PrimaryKeys = items;
                }
            }

            if (loadingOptions.Contains(TableLoadingOptions.SqlText))
            {

                var sqlText = new StringBuilder();

                await sqlApi.ExecuteReaderAsync(
                    $"sp_helptext {SqlDialect.SqlServer.QuoteLiteral($"{dataObject.SchemaName}.{dataObject.ObjectName}", unicode: true)}",
                    r => sqlText.Append(r.GetString(0))
                    );

                if (sqlText.Length > 0)
                {
                    dataObject.SqlText = sqlText.ToString()
                        .Replace("create view ", "CREATE OR ALTER VIEW ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create procedure ", "CREATE OR ALTER PROCEDURE ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create  procedure ", "CREATE OR ALTER PROCEDURE ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create   procedure ", "CREATE OR ALTER PROCEDURE ", StringComparison.OrdinalIgnoreCase)
                        .Replace("create    procedure ", "CREATE OR ALTER PROCEDURE ", StringComparison.OrdinalIgnoreCase);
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

            if (loadingOptions.Contains(TableLoadingOptions.ForeignKeys))
            {
                // Keys this table declares, one row per column pair in constraint order
                var relationships = await ReadRelationships(sqlApi, RelationshipsSql(bothSides: false), ownerName, objectName);
                var items = relationships
                    .SelectMany(fk => fk.Columns.Select(c => new ForeignKeyInfo
                    {
                        Name = fk.Name,
                        FieldName = c.ForeignFieldName,
                        PrimaryTableName = fk.PrimaryTableName,
                        PrimaryFieldName = c.PrimaryFieldName,
                    }))
                    .ToList();

                if (items.Count > 0)
                {
                    dataObject.ForeignKeys = items;
                }
            }

            return dataObject;
        }

        public async Task<IList<TableRelationshipInfo>> GetTableRelationships(string dbObjectName)
        {
            var (schema, name) = TableRelationships.SplitName(dbObjectName, "dbo");
            return await ReadRelationships(new SqlServerDataProvider(_connectionString), RelationshipsSql(bothSides: true), schema, name);
        }

        public async Task SaveTableRelationships(string dbObjectName, TableRelationshipsChanges changes)
        {
            foreach (var fk in changes?.Create ?? new List<TableRelationshipInfo>())
            {
                if (fk != null && string.IsNullOrWhiteSpace(fk.ForeignTableName))
                {
                    fk.ForeignTableName = dbObjectName;
                }
            }

            var statements = SqlServerTableDdlBuilder.BuildRelationshipChanges(changes);
            await new SqlServerDataProvider(_connectionString).ExecuteInTransactionAsync(statements);
        }

        /// <summary>
        /// Foreign keys from the catalog views, one row per column pair. With <paramref name="bothSides"/> the keys that
        /// reference the table are included as well as the ones it declares.
        /// </summary>
        private static string RelationshipsSql(bool bothSides) => $@"
            SELECT
                fk.name                           AS ConstraintName,
                SCHEMA_NAME(ft.schema_id)         AS ForeignSchema,
                ft.name                           AS ForeignTable,
                SCHEMA_NAME(pt.schema_id)         AS PrimarySchema,
                pt.name                           AS PrimaryTable,
                fkc.constraint_column_id          AS Ordinal,
                fc.name                           AS ForeignColumn,
                pc.name                           AS PrimaryColumn,
                fk.delete_referential_action_desc AS DeleteRule,
                fk.update_referential_action_desc AS UpdateRule
            FROM sys.foreign_keys fk
                INNER JOIN sys.tables ft ON ft.object_id = fk.parent_object_id
                INNER JOIN sys.tables pt ON pt.object_id = fk.referenced_object_id
                INNER JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
                INNER JOIN sys.columns fc ON fc.object_id = fkc.parent_object_id AND fc.column_id = fkc.parent_column_id
                INNER JOIN sys.columns pc ON pc.object_id = fkc.referenced_object_id AND pc.column_id = fkc.referenced_column_id
            WHERE (ft.schema_id = SCHEMA_ID(@ownerName) AND ft.name = @tableName)
                {(bothSides ? "OR (pt.schema_id = SCHEMA_ID(@ownerName) AND pt.name = @tableName)" : "")}
            ORDER BY SCHEMA_NAME(ft.schema_id), ft.name, fk.name, fkc.constraint_column_id";

        private sealed class RelationshipRow
        {
            public string ConstraintName;
            public string ForeignSchema;
            public string ForeignTable;
            public string PrimarySchema;
            public string PrimaryTable;
            public int Ordinal;
            public string ForeignColumn;
            public string PrimaryColumn;
            public string DeleteRule;
            public string UpdateRule;
        }

        private static async Task<IList<TableRelationshipInfo>> ReadRelationships(SqlServerDataProvider sqlApi, string sql, string ownerName, string tableName)
        {
            var rows = await sqlApi.ExecuteReaderAsync(sql,
                r => new RelationshipRow
                {
                    ConstraintName = r.GetValue<string>("ConstraintName"),
                    ForeignSchema = r.GetValue<string>("ForeignSchema"),
                    ForeignTable = r.GetValue<string>("ForeignTable"),
                    PrimarySchema = r.GetValue<string>("PrimarySchema"),
                    PrimaryTable = r.GetValue<string>("PrimaryTable"),
                    Ordinal = r.GetValue<int>("Ordinal"),
                    ForeignColumn = r.GetValue<string>("ForeignColumn"),
                    PrimaryColumn = r.GetValue<string>("PrimaryColumn"),
                    DeleteRule = r.GetValue<string>("DeleteRule"),
                    UpdateRule = r.GetValue<string>("UpdateRule"),
                },
                new { ownerName = ownerName, tableName = tableName });

            // Group the column pairs of each constraint (a constraint name is unique per schema)
            var result = new List<TableRelationshipInfo>();
            TableRelationshipInfo current = null;
            foreach (var row in rows.OrderBy(x => x.ForeignSchema).ThenBy(x => x.ForeignTable).ThenBy(x => x.ConstraintName).ThenBy(x => x.Ordinal))
            {
                var foreignTableName = $"{row.ForeignSchema}.{row.ForeignTable}";
                if (current == null || current.Name != row.ConstraintName || current.ForeignTableName != foreignTableName)
                {
                    current = new TableRelationshipInfo
                    {
                        Name = row.ConstraintName,
                        ForeignTableName = foreignTableName,
                        PrimaryTableName = $"{row.PrimarySchema}.{row.PrimaryTable}",
                        DeleteRule = SqlServerTableDdlBuilder.ParseRule(row.DeleteRule),
                        UpdateRule = SqlServerTableDdlBuilder.ParseRule(row.UpdateRule),
                    };
                    result.Add(current);
                }
                current.Columns.Add(new RelationshipColumn { ForeignFieldName = row.ForeignColumn, PrimaryFieldName = row.PrimaryColumn });
            }
            return result;
        }

        public async Task<IList<TableIndexDefinition>> GetTableIndexes(string dbObjectName)
        {
            var (schema, name) = TableRelationships.SplitName(dbObjectName, "dbo");
            var rows = await new SqlServerDataProvider(_connectionString).ExecuteReaderAsync(IndexesSql,
                r => new IndexRow
                {
                    IndexName = r.GetValue<string>("IndexName"),
                    IsPrimaryKey = r.GetValue<bool>("IsPrimaryKey"),
                    IsUniqueConstraint = r.GetValue<bool>("IsUniqueConstraint"),
                    IsUnique = r.GetValue<bool>("IsUnique"),
                    IsClustered = r.GetValue<bool>("IsClustered"),
                    IsColumnstore = r.GetValue<bool>("IsColumnstore"),
                    Filter = r.GetValue<string>("FilterDefinition"),
                    KeyOrdinal = r.GetValue<int>("KeyOrdinal"),
                    ColumnOrdinal = r.GetValue<int>("ColumnOrdinal"),
                    IsDescending = r.GetValue<bool>("IsDescending"),
                    IsIncluded = r.GetValue<bool>("IsIncluded"),
                    ColumnName = r.GetValue<string>("ColumnName"),
                },
                new { ownerName = schema, tableName = name });

            // Group the columns of each index (an index name is unique per table)
            var result = new List<TableIndexDefinition>();
            TableIndexDefinition current = null;
            foreach (var row in rows.OrderBy(x => x.IndexName).ThenBy(x => x.IsIncluded).ThenBy(x => x.KeyOrdinal).ThenBy(x => x.ColumnOrdinal))
            {
                if (current == null || current.Name != row.IndexName)
                {
                    current = new TableIndexDefinition
                    {
                        Name = row.IndexName,
                        Kind = row.IsColumnstore ? TableIndexKind.Columnstore
                            : row.IsPrimaryKey ? TableIndexKind.PrimaryKey
                            : row.IsUniqueConstraint ? TableIndexKind.UniqueKey
                            : TableIndexKind.Index,
                        IsUnique = row.IsUnique,
                        IsClustered = row.IsClustered,
                        Filter = string.IsNullOrWhiteSpace(row.Filter) ? null : row.Filter,
                    };
                    result.Add(current);
                }

                if (row.IsColumnstore)
                {
                    // The catalog lists every column of a columnstore index as included; a clustered one
                    // holds the whole table and has no column list of its own
                    if (!row.IsClustered)
                    {
                        current.Columns.Add(new TableIndexColumn { FieldName = row.ColumnName });
                    }
                }
                else if (row.IsIncluded)
                {
                    current.IncludedColumns.Add(row.ColumnName);
                }
                else if (row.KeyOrdinal > 0)
                {
                    // Ordinal 0 without the included flag is a partitioning column, not part of the definition
                    current.Columns.Add(new TableIndexColumn { FieldName = row.ColumnName, IsDescending = row.IsDescending });
                }
            }
            return result;
        }

        public async Task SaveTableIndexes(string dbObjectName, TableIndexesChanges changes)
        {
            var (schema, name) = TableRelationships.SplitName(dbObjectName, "dbo");
            var statements = SqlServerTableDdlBuilder.BuildIndexChanges(schema, name, changes);
            await new SqlServerDataProvider(_connectionString).ExecuteInTransactionAsync(statements);
        }

        /// <summary>
        /// Rowstore (types 1, 2) and columnstore (5 clustered, 6 nonclustered) indexes from the catalog views, one row
        /// per index column. Heaps, XML, spatial and hypothetical indexes are left out.
        /// </summary>
        private const string IndexesSql = @"
            SELECT
                i.name                                               AS IndexName,
                CAST(i.is_primary_key AS bit)                        AS IsPrimaryKey,
                CAST(i.is_unique_constraint AS bit)                  AS IsUniqueConstraint,
                CAST(i.is_unique AS bit)                             AS IsUnique,
                CAST(CASE WHEN i.type IN (1, 5) THEN 1 ELSE 0 END AS bit) AS IsClustered,
                CAST(CASE WHEN i.type IN (5, 6) THEN 1 ELSE 0 END AS bit) AS IsColumnstore,
                i.filter_definition                                  AS FilterDefinition,
                CAST(ic.key_ordinal AS int)                          AS KeyOrdinal,
                CAST(ic.index_column_id AS int)                      AS ColumnOrdinal,
                CAST(ic.is_descending_key AS bit)                    AS IsDescending,
                CAST(ic.is_included_column AS bit)                   AS IsIncluded,
                c.name                                               AS ColumnName
            FROM sys.indexes i
                INNER JOIN sys.tables t ON t.object_id = i.object_id
                INNER JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                INNER JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE t.schema_id = SCHEMA_ID(@ownerName) AND t.name = @tableName
                AND i.type IN (1, 2, 5, 6) AND i.is_hypothetical = 0
            ORDER BY i.name, ic.is_included_column, ic.key_ordinal, ic.index_column_id";

        private sealed class IndexRow
        {
            public string IndexName;
            public bool IsPrimaryKey;
            public bool IsUniqueConstraint;
            public bool IsUnique;
            public bool IsClustered;
            public bool IsColumnstore;
            public string Filter;
            public int KeyOrdinal;
            public int ColumnOrdinal;
            public bool IsDescending;
            public bool IsIncluded;
            public string ColumnName;
        }

        public async Task SaveDbObject(string dbObjectName, DbObjectInfo sqlTable)
        {
            var parts = dbObjectName.Split('.');

            // The route names the object as it exists now; the body may ask to rename it.
            string schemaName = (parts.Length == 1 ? sqlTable.SchemaName : parts[0])?.Trim('[', ']');
            if (string.IsNullOrWhiteSpace(schemaName)) { schemaName = "dbo"; }
            string objectName = (parts.Length == 1 ? parts[0] : parts[1]).Trim('[', ']');
            string newObjectName = string.IsNullOrWhiteSpace(sqlTable.NewObjectName)
                ? objectName
                : sqlTable.NewObjectName.Trim('[', ']');

            var sqlApi = new SqlServerDataProvider(_connectionString);

            if (sqlTable.ObjectType != DataObjectTypes.Table)
            {
                await sqlApi.ExecuteAsync(sqlTable.SqlText);
                return;
            }

            var existingTable = await GetDbObject($"{schemaName}.{objectName}", new[] { TableLoadingOptions.Fields, TableLoadingOptions.PrimaryKeys });

            if (existingTable == null)
            {
                await sqlApi.ExecuteAsync(SqlServerTableDdlBuilder.BuildCreate(schemaName, newObjectName, sqlTable));
            }
            else
            {
                // Exact names from the catalog, so the identifiers match whatever case the route used
                var statements = SqlServerTableDdlBuilder.BuildAlter(
                    existingTable.SchemaName, existingTable.ObjectName, newObjectName, existingTable, sqlTable);
                await sqlApi.ExecuteInTransactionAsync(statements);
            }
        }

        public async Task DeleteDbObject(string dbObjectName)
        {
            var objectInfo = await GetDbObject(dbObjectName, new TableLoadingOptions[0]);
            var sqlApi = new SqlServerDataProvider(_connectionString);

            if (objectInfo != null)
            {
                await sqlApi.ExecuteAsync($"DROP {objectInfo.ObjectType.ToString().ToUpper()} {dbObjectName}");
            }
        }
    }
}
