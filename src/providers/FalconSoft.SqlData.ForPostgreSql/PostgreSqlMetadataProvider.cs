using FalconSoft.SqlData.Security;
using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FalconSoft.SqlData.Common;
using System.Linq;
using System.Text;
using System.Data;

namespace FalconSoft.SqlData.ForPostgreSql
{
    public class PostgreSqlMetadataProvider : ISqlMetadataProvider

    {
        private readonly string _connectionString;

        public PostgreSqlMetadataProvider(string connectionString)
        {
            _connectionString = connectionString;
        }

        public async Task DeleteDbObject(string dbObjectName)
        {
            var parts = dbObjectName.Split('.');

            if (parts.Length < 2) 
            {
                throw new ApplicationException("Please specify schemaName and tableName 'public.tableName'");
            }

            // trim ][
            dbObjectName = $"{dbObjectName.Substring(0, dbObjectName.IndexOf('.')).Trim(']', '[')}.{dbObjectName.Substring(dbObjectName.IndexOf('.')+1).Trim(']', '[')}";

            var objectInfo = await GetDbObject(dbObjectName, new TableLoadingOptions[0]);
            var sqlApi = new PostgreSqlDataProvider(_connectionString);

            if (objectInfo != null)
            {
                await sqlApi.ExecuteAsync($"DROP {objectInfo.ObjectType.ToString().ToUpper()} {dbObjectName}");
            }

        }

        public async Task<DbObjectInfo> GetDbObject(string dbObjectName, IList<TableLoadingOptions> loadingOptions)
        {
            var parts = dbObjectName.Split('.').Select(r=>r.Trim(']','[')).ToArray();

            string ownerName = parts.Length == 1 ? "public" : parts[0];
            string objectName = parts.Length == 1 ? parts[0] : parts[1];

            var link = (await GetDbObjectLinks($"{ownerName}.{objectName}")).FirstOrDefault();

            if (link == null) { return null; }

            var dataObject = new DbObjectInfo
            {
                ObjectName = link.ObjectName,
                SchemaName = link.SchemaName,
                ObjectType = link.ObjectType,
            };

            var fieldsSql = @"
                SELECT 
                    c.IS_IDENTITY IsIdentity,
                    c.TABLE_SCHEMA OwnerName, 
                    c.TABLE_NAME TableName, 
                    c.COLUMN_NAME FieldName, 
                    c.DATA_TYPE DataType2, 
                    c.UDT_NAME DataType,
                    c.ORDINAL_POSITION OrdinalPosition,
                    CAST(case when c.IS_NULLABLE='YES' then 1 else 0 end as Boolean) IsNullable,
                    c.CHARACTER_MAXIMUM_LENGTH Size,
                    c.NUMERIC_PRECISION NumericPrecision,
                    c.NUMERIC_PRECISION_RADIX NumericPrecisionRadix,
                    c.NUMERIC_SCALE NumericScale,
                    c.DATETIME_PRECISION DateTimePrecision
                FROM
                    information_schema.columns c
                WHERE lower(c.TABLE_SCHEMA) = lower(@ownerName) AND lower(c.TABLE_NAME) = lower(@tableName)
                ORDER BY c.ORDINAL_POSITION ASC
            ";

            var primaryKeysSql = @"

				SELECT 
					Col.CONSTRAINT_NAME ConstraintName,
					Col.COLUMN_NAME FieldName
				from  INFORMATION_SCHEMA.TABLE_CONSTRAINTS Tab 
					inner join INFORMATION_SCHEMA.CONSTRAINT_COLUMN_USAGE Col 
						on Col.Constraint_Name = Tab.Constraint_Name AND Col.Table_Schema = Tab.Table_Schema AND Col.Table_Name = Tab.Table_Name
                WHERE 
	                Tab.Constraint_Type = 'PRIMARY KEY' AND lower(Col.Table_Schema) = lower(@ownerName) AND lower(Col.Table_Name) = lower(@tableName)
            ";

            var parametersSql = @"
                SELECT                                                                                       
                    parameters.parameter_name as ParameterName,
                    parameters.data_type as DataType,
                    parameters.character_maximum_length as Size,
                    case 
		                when parameters.parameter_mode='IN' then 'Input'
		                when parameters.parameter_mode='OUT' then 'Output'
		                when parameters.parameter_mode='INOUT' then 'InputOutput'
		                when parameters.parameter_mode='RETVAL' then 'ReturnValue'
		                else parameters.parameter_mode
	                END as ParameterDirection
                FROM
                    information_schema.routines
                JOIN information_schema.parameters 
                    ON routines.specific_name = parameters.specific_name
                WHERE
                    routines.specific_schema = lower(@ownerName)
                        and routines.routine_name = lower(@objectName)
                ORDER BY
                    routines.routine_name,
                    parameters.ordinal_position;";

            var sqlApi = new PostgreSqlDataProvider(_connectionString);

            if (loadingOptions.Contains(TableLoadingOptions.Fields))
            {
                var items = await sqlApi
                    .ExecuteReaderAsync(fieldsSql,
                    r =>
                    {
                        var dataType = r.GetValue<string>("DataType");
                        // Only the part of the type the designer can edit. int4 reports a binary precision of 32
                        // and unconstrained numeric reports none; neither must turn into a type change on save.
                        int? size = null, scale = null;
                        switch (PostgreSqlTableDdlBuilder.GetSizeKind(dataType))
                        {
                            case TypeSizeKind.Length:
                                size = r.GetValue<int?>("Size");
                                break;
                            case TypeSizeKind.Precision:
                                size = r.GetValue<int?>("DateTimePrecision");
                                break;
                            case TypeSizeKind.PrecisionScale:
                                if (r.GetValue<int?>("NumericPrecisionRadix") == 10)
                                {
                                    size = r.GetValue<int?>("NumericPrecision");
                                    scale = r.GetValue<int?>("NumericScale");
                                }
                                break;
                        }

                        return new FieldInfo
                        {
                            DataType = dataType,
                            FieldName = r.GetValue<string>("FieldName"),
                            IsNullable = r.GetValue<bool>("IsNullable"),
                            IsIdentity = r.GetValue<string>("IsIdentity") == "YES",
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

            if (loadingOptions.Contains(TableLoadingOptions.SqlText))
            {

                var sqlCommand = "";
                var sqlText = new StringBuilder();
                if (dataObject.ObjectType == DataObjectTypes.Procedure)
                {
                    sqlCommand = dataObject.ObjectType == DataObjectTypes.Procedure ? $"SELECT pg_get_functiondef((SELECT oid FROM pg_proc WHERE proname = {SqlDialect.PostgreSql.QuoteLiteral(dataObject.ObjectName)})) " : "";
                }
                if (dataObject.ObjectType == DataObjectTypes.Function)
                {
                    sqlCommand = dataObject.ObjectType == DataObjectTypes.Function ? $"select pg_get_functiondef(oid) from pg_proc where proname = {SqlDialect.PostgreSql.QuoteLiteral(dataObject.ObjectName)} " : "";
                }

                await sqlApi.ExecuteReaderAsync(sqlCommand, r => sqlText.Append(r.GetString(0)));

                if (sqlText.Length > 0)
                {
                    dataObject.SqlText = sqlText.ToString();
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

        private string GetDbObjectSqlString
        {
            get
            {
                return @"
                with objects_cte as 
                (
                select
                    table_schema SchemaName,
                    table_name ObjectName,
                    case 
                        when table_type = 'BASE TABLE' THEN 'Table'
                        WHEN table_type = 'VIEW' THEN 'View'
                        ELSE table_type END ObjectType,
                    concat(table_schema, '.', table_name) FullDbName
                from information_schema.tables
                where table_schema not in ('pg_catalog', 'information_schema')

                UNION ALL

                SELECT
                    ROUTINE_SCHEMA SchemaName,
                    ROUTINE_NAME ObjectName,
                    'Procedure' ObjectType,
                    concat(ROUTINE_SCHEMA, '.', ROUTINE_NAME) FullDbName
                FROM INFORMATION_SCHEMA.ROUTINES
                WHERE ROUTINE_TYPE = 'PROCEDURE'

                UNION ALL

                SELECT
                    ROUTINE_SCHEMA SchemaName,
                    ROUTINE_NAME ObjectName,
                    'Function' ObjectType,
                    concat(ROUTINE_SCHEMA, '.', ROUTINE_NAME) FullDbName
                FROM INFORMATION_SCHEMA.ROUTINES
                WHERE ROUTINE_TYPE = 'FUNCTION' AND ROUTINE_SCHEMA not in ('pg_catalog', 'information_schema')
                )

                select * from objects_cte 
            "; 
            }
        }

        public async Task<IList<DbObjectLink>> GetDbObjectLinks(string dbObjectName = null)
        {
            var sql = GetDbObjectSqlString;

            var paramsDict = new Dictionary<string, object>();

            if (!string.IsNullOrWhiteSpace(dbObjectName))
            {
                var nameParts = dbObjectName?.Split('.') ?? new string[0];

                paramsDict.Add("@schemaName", (nameParts.Length == 1 ? "public" : nameParts[0]).Trim(']', '['));
                paramsDict.Add("@objectName", (nameParts.Length == 1 ? nameParts[0] : nameParts[1]).Trim(']', '['));

                sql += " where lower(SchemaName) = lower(@schemaName) AND lower(ObjectName) = lower(@objectName)";
            }
            else
            {
                sql += " ORDER BY SchemaName, ObjectName";
            }

            var links = await new PostgreSqlDataProvider(_connectionString)
                .ExecuteReaderAsync(sql,
                r => new DbObjectLink
                {
                    ObjectName = r.GetValue<string>("ObjectName"),
                    SchemaName = r.GetValue<string>("SchemaName"),
                    ObjectType = r.GetEnumValue<DataObjectTypes>("ObjectType")
                }, paramsDict);

            return links;
        }

        public async Task SaveDbObject(string dbObjectName, DbObjectInfo sqlTable)
        {
            var parts = dbObjectName.Split('.');

            // The route names the object as it exists now; the body may ask to rename it.
            string schemaName = (parts.Length == 1 ? sqlTable.SchemaName : parts[0])?.Trim('[', ']');
            if (string.IsNullOrWhiteSpace(schemaName)) { schemaName = "public"; }
            string objectName = (parts.Length == 1 ? parts[0] : parts[1]).Trim('[', ']');
            string newObjectName = string.IsNullOrWhiteSpace(sqlTable.NewObjectName)
                ? objectName
                : sqlTable.NewObjectName.Trim('[', ']');

            var sqlApi = new PostgreSqlDataProvider(_connectionString);

            if (sqlTable.ObjectType != DataObjectTypes.Table)
            {
                await sqlApi.ExecuteAsync(sqlTable.SqlText);
                return;
            }

            var existingTable = await GetDbObject($"{schemaName}.{objectName}", new[] { TableLoadingOptions.Fields, TableLoadingOptions.PrimaryKeys });

            if (existingTable == null)
            {
                await sqlApi.ExecuteAsync(PostgreSqlTableDdlBuilder.BuildCreate(schemaName, newObjectName, sqlTable));
            }
            else
            {
                // Exact names from the catalog: the builder quotes identifiers, and the lookup above is case-insensitive
                var statements = PostgreSqlTableDdlBuilder.BuildAlter(
                    existingTable.SchemaName, existingTable.ObjectName, newObjectName, existingTable, sqlTable);
                await sqlApi.ExecuteInTransactionAsync(statements);
            }
        }

        public async Task<IList<TableRelationshipInfo>> GetTableRelationships(string dbObjectName)
        {
            var (schema, name) = TableRelationships.SplitName(dbObjectName, "public");
            return await ReadRelationships(new PostgreSqlDataProvider(_connectionString), RelationshipsSql(bothSides: true), schema, name);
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

            var statements = PostgreSqlTableDdlBuilder.BuildRelationshipChanges(changes);
            await new PostgreSqlDataProvider(_connectionString).ExecuteInTransactionAsync(statements);
        }

        /// <summary>
        /// Foreign keys from pg_constraint, one row per column pair. With <paramref name="bothSides"/> the keys that
        /// reference the table are included as well as the ones it declares. Casts matter: "char" and name columns
        /// come back as text and the ordinality as int so the reader's hard casts succeed.
        /// </summary>
        private static string RelationshipsSql(bool bothSides) => $@"
            SELECT
                c.conname::text     AS ConstraintName,
                fn.nspname::text    AS ForeignSchema,
                ft.relname::text    AS ForeignTable,
                pn.nspname::text    AS PrimarySchema,
                pt.relname::text    AS PrimaryTable,
                k.ord::int          AS Ordinal,
                fa.attname::text    AS ForeignColumn,
                pa.attname::text    AS PrimaryColumn,
                c.confdeltype::text AS DeleteRule,
                c.confupdtype::text AS UpdateRule
            FROM pg_constraint c
                JOIN pg_class ft ON ft.oid = c.conrelid
                JOIN pg_namespace fn ON fn.oid = ft.relnamespace
                JOIN pg_class pt ON pt.oid = c.confrelid
                JOIN pg_namespace pn ON pn.oid = pt.relnamespace
                CROSS JOIN LATERAL unnest(c.conkey, c.confkey) WITH ORDINALITY AS k(fattnum, pattnum, ord)
                JOIN pg_attribute fa ON fa.attrelid = c.conrelid AND fa.attnum = k.fattnum
                JOIN pg_attribute pa ON pa.attrelid = c.confrelid AND pa.attnum = k.pattnum
            WHERE c.contype = 'f'
                AND ((lower(fn.nspname) = lower(@ownerName) AND lower(ft.relname) = lower(@tableName))
                    {(bothSides ? "OR (lower(pn.nspname) = lower(@ownerName) AND lower(pt.relname) = lower(@tableName))" : "")})
            ORDER BY fn.nspname, ft.relname, c.conname, k.ord";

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

        private static async Task<IList<TableRelationshipInfo>> ReadRelationships(PostgreSqlDataProvider sqlApi, string sql, string ownerName, string tableName)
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

            // Group the column pairs of each constraint (a constraint name is unique per table)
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
                        DeleteRule = PostgreSqlTableDdlBuilder.ParseRule(row.DeleteRule),
                        UpdateRule = PostgreSqlTableDdlBuilder.ParseRule(row.UpdateRule),
                    };
                    result.Add(current);
                }
                current.Columns.Add(new RelationshipColumn { ForeignFieldName = row.ForeignColumn, PrimaryFieldName = row.PrimaryColumn });
            }
            return result;
        }

        public async Task<IList<TableIndexDefinition>> GetTableIndexes(string dbObjectName)
        {
            var (schema, name) = TableRelationships.SplitName(dbObjectName, "public");
            var rows = await new PostgreSqlDataProvider(_connectionString).ExecuteReaderAsync(IndexesSql,
                r => new IndexRow
                {
                    IndexName = r.GetValue<string>("IndexName"),
                    ConstraintType = r.GetValue<string>("ConstraintType"),
                    IsUnique = r.GetValue<bool>("IsUnique"),
                    Filter = r.GetValue<string>("FilterDefinition"),
                    Ordinal = r.GetValue<int>("Ordinal"),
                    IsIncluded = r.GetValue<bool>("IsIncluded"),
                    IsDescending = r.GetValue<bool>("IsDescending"),
                    ColumnName = r.GetValue<string>("ColumnName"),
                },
                new { ownerName = schema, tableName = name });

            // Group the columns of each index (an index name is unique per schema)
            var result = new List<TableIndexDefinition>();
            TableIndexDefinition current = null;
            foreach (var row in rows.OrderBy(x => x.IndexName).ThenBy(x => x.Ordinal))
            {
                if (current == null || current.Name != row.IndexName)
                {
                    current = new TableIndexDefinition
                    {
                        Name = row.IndexName,
                        Kind = row.ConstraintType == "p" ? TableIndexKind.PrimaryKey
                            : row.ConstraintType == "u" ? TableIndexKind.UniqueKey
                            : TableIndexKind.Index,
                        IsUnique = row.IsUnique,
                        Filter = string.IsNullOrWhiteSpace(row.Filter) ? null : row.Filter,
                    };
                    result.Add(current);
                }

                if (row.IsIncluded)
                {
                    current.IncludedColumns.Add(row.ColumnName);
                }
                else
                {
                    current.Columns.Add(new TableIndexColumn { FieldName = row.ColumnName, IsDescending = row.IsDescending });
                }
            }
            return result;
        }

        public async Task SaveTableIndexes(string dbObjectName, TableIndexesChanges changes)
        {
            var (schema, name) = TableRelationships.SplitName(dbObjectName, "public");
            var statements = PostgreSqlTableDdlBuilder.BuildIndexChanges(schema, name, changes);
            await new PostgreSqlDataProvider(_connectionString).ExecuteInTransactionAsync(statements);
        }

        /// <summary>
        /// B-tree indexes from pg_index, one row per index column: the first <c>indnkeyatts</c> are key columns, the
        /// rest are INCLUDE columns. Indexes over an expression (attribute number 0) and other access methods are
        /// left out, as the index dialog cannot express them. Casts as in <see cref="RelationshipsSql"/>.
        /// </summary>
        private const string IndexesSql = @"
            SELECT
                i.relname::text                       AS IndexName,
                COALESCE(con.contype::text, '')       AS ConstraintType,
                ix.indisunique                        AS IsUnique,
                pg_get_expr(ix.indpred, ix.indrelid)  AS FilterDefinition,
                k.ord::int                            AS Ordinal,
                (k.ord > ix.indnkeyatts)              AS IsIncluded,
                (k.ord <= ix.indnkeyatts AND (ix.indoption[(k.ord - 1)::int] & 1) = 1) AS IsDescending,
                a.attname::text                       AS ColumnName
            FROM pg_index ix
                JOIN pg_class i ON i.oid = ix.indexrelid
                JOIN pg_class t ON t.oid = ix.indrelid
                JOIN pg_namespace n ON n.oid = t.relnamespace
                JOIN pg_am am ON am.oid = i.relam
                LEFT JOIN pg_constraint con ON con.conindid = ix.indexrelid AND con.contype IN ('p', 'u')
                CROSS JOIN LATERAL unnest(ix.indkey) WITH ORDINALITY AS k(attnum, ord)
                JOIN pg_attribute a ON a.attrelid = ix.indrelid AND a.attnum = k.attnum
            WHERE lower(n.nspname) = lower(@ownerName) AND lower(t.relname) = lower(@tableName)
                AND am.amname = 'btree'
                AND NOT (0 = ANY(ix.indkey))
            ORDER BY i.relname, k.ord";

        private sealed class IndexRow
        {
            public string IndexName;
            public string ConstraintType;
            public bool IsUnique;
            public string Filter;
            public int Ordinal;
            public bool IsIncluded;
            public bool IsDescending;
            public string ColumnName;
        }

        public async Task<IList<DbObjectLink>> SearchDbObjectLinks(string searchText)
        {
            var sql = GetDbObjectSqlString;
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

            var links = await new PostgreSqlDataProvider(_connectionString)
                .ExecuteReaderAsync(sql,
                r => new DbObjectLink
                {
                    ObjectName = r.GetValue<string>("ObjectName"),
                    SchemaName = r.GetValue<string>("SchemaName"),
                    ObjectType = r.GetEnumValue<DataObjectTypes>("ObjectType")
                }, paramsDict);

            return links;
        }
    }
}
