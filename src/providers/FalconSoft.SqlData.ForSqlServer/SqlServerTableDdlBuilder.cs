using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FalconSoft.SqlData.ForSqlServer
{
    /// <summary>
    /// Builds the T-SQL for <see cref="SqlServerMetadataProvider.SaveDbObject"/>: one CREATE TABLE statement for a new
    /// table, or the list of statements that turns an existing table into the requested one. Pure string building so
    /// it can be unit-tested without a database.
    /// </summary>
    public static class SqlServerTableDdlBuilder
    {
        private static readonly HashSet<string> LengthTypes = new(StringComparer.OrdinalIgnoreCase)
            { "char", "varchar", "nchar", "nvarchar", "binary", "varbinary" };

        private static readonly HashSet<string> PrecisionTypes = new(StringComparer.OrdinalIgnoreCase)
            { "datetime2", "datetimeoffset", "time" };

        private static readonly HashSet<string> PrecisionScaleTypes = new(StringComparer.OrdinalIgnoreCase)
            { "decimal", "numeric" };

        private static readonly HashSet<string> IdentityTypes = new(StringComparer.OrdinalIgnoreCase)
            { "tinyint", "smallint", "int", "bigint", "decimal", "numeric" };

        public static TypeSizeKind GetSizeKind(string dataType)
        {
            var type = (dataType ?? "").Trim();
            if (LengthTypes.Contains(type)) return TypeSizeKind.Length;
            if (PrecisionTypes.Contains(type)) return TypeSizeKind.Precision;
            if (PrecisionScaleTypes.Contains(type)) return TypeSizeKind.PrecisionScale;
            return TypeSizeKind.None;
        }

        /// <summary>
        /// The full type as SQL Server would report it, defaults filled in (<c>varchar</c> → <c>varchar(1)</c>,
        /// <c>decimal</c> → <c>decimal(18,0)</c>, <c>datetime2</c> → <c>datetime2(7)</c>), lower case. Used both to emit
        /// DDL and to decide whether a column actually changed.
        /// </summary>
        public static string NormalizeType(string dataType, int? size, int? scale)
        {
            var type = (dataType ?? "").Trim().ToLowerInvariant();
            switch (GetSizeKind(type))
            {
                case TypeSizeKind.Length:
                    if (size == null || size == 0) return $"{type}(1)";
                    return size < 0 ? $"{type}(max)" : $"{type}({size})";
                case TypeSizeKind.Precision:
                    return $"{type}({size ?? 7})";
                case TypeSizeKind.PrecisionScale:
                    return $"{type}({size ?? 18},{scale ?? 0})";
                default:
                    return type;
            }
        }

        public static string NormalizeType(FieldInfo field) => NormalizeType(field.DataType, field.Size, field.Scale);

        public static string BuildCreate(string schemaName, string tableName, DbObjectInfo table)
        {
            var fields = table.Fields ?? new List<FieldInfo>();
            if (fields.Count == 0)
            {
                throw new UiFriendlyException("A table needs at least one column");
            }

            var primaryKeys = table.PrimaryKeys ?? new List<PrimaryKeyInfo>();
            var keys = primaryKeys.Select(k => k.FieldName).ToList();
            ValidateIdentityTypes(fields);

            var columns = fields.Select(f =>
                $"\t{Q(f.FieldName)} {NormalizeType(f)}{(f.IsIdentity ? " IDENTITY(1,1)" : "")} {NullClause(IsNullable(f, keys))}");

            // Clustered is what the server assumes; NONCLUSTERED leaves room for another clustered index
            // (a clustered columnstore one) on the new table
            var nonClustered = primaryKeys.Any(k => string.Equals(k.IndexType, "NONCLUSTERED", StringComparison.OrdinalIgnoreCase));
            var pk = keys.Count > 0
                ? $",\n\tCONSTRAINT {Q(PkName(schemaName, tableName))} PRIMARY KEY {(nonClustered ? "NONCLUSTERED " : "")}({string.Join(", ", keys.Select(Q))})"
                : "";

            return $"CREATE TABLE {Q(schemaName)}.{Q(tableName)}\n(\n{string.Join(",\n", columns)}{pk}\n)";
        }

        /// <summary>
        /// Statements that alter <paramref name="existing"/> (as read from the database) into <paramref name="desired"/>.
        /// Field names in <paramref name="desired"/> are the current names; renames travel in <see cref="FieldInfo.NewFieldName"/>
        /// and the primary key lists current names too. Run the result in one transaction.
        /// </summary>
        public static IReadOnlyList<string> BuildAlter(string schemaName, string currentName, string newName, DbObjectInfo existing, DbObjectInfo desired)
        {
            var desiredFields = desired.Fields ?? new List<FieldInfo>();
            if (desiredFields.Count == 0)
            {
                throw new UiFriendlyException("A table needs at least one column");
            }

            var existingFields = existing.Fields ?? new List<FieldInfo>();
            var existingKeys = (existing.PrimaryKeys ?? new List<PrimaryKeyInfo>()).ToList();
            var desiredKeys = (desired.PrimaryKeys ?? new List<PrimaryKeyInfo>()).Select(k => k.FieldName).ToList();
            var cmp = StringComparer.OrdinalIgnoreCase;

            // ---- validation ----
            var finalNames = desiredFields.Select(FinalName).ToList();
            var duplicate = finalNames.GroupBy(n => n, cmp).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null)
            {
                throw new UiFriendlyException($"Column name \"{duplicate.Key}\" is used more than once");
            }
            foreach (var key in desiredKeys)
            {
                if (!desiredFields.Any(f => cmp.Equals(f.FieldName, key)))
                {
                    throw new UiFriendlyException($"Primary key column \"{key}\" is not a column of the table");
                }
            }
            ValidateIdentityTypes(desiredFields);

            // ---- classify ----
            var toDrop = new List<FieldInfo>();
            var toAdd = new List<FieldInfo>();
            var toAlter = new List<FieldInfo>();
            var toRename = new List<FieldInfo>();
            var identityToRemove = new List<FieldInfo>();
            var touched = new HashSet<string>(cmp); // existing columns whose definition changes

            foreach (var field in desiredFields)
            {
                var dbField = existingFields.FirstOrDefault(f => cmp.Equals(f.FieldName, field.FieldName));
                if (dbField == null)
                {
                    toAdd.Add(field);
                    continue;
                }

                if (field.IsIdentity && !dbField.IsIdentity)
                {
                    throw new UiFriendlyException($"Identity cannot be added to the existing column \"{field.FieldName}\" on SQL Server. Add a new identity column instead.");
                }

                if (!string.IsNullOrWhiteSpace(field.NewFieldName) && !string.Equals(field.FieldName, field.NewFieldName, StringComparison.Ordinal))
                {
                    toRename.Add(field);
                }

                var nullable = IsNullable(field, desiredKeys);
                if (dbField.IsIdentity && !field.IsIdentity)
                {
                    identityToRemove.Add(field);
                    touched.Add(field.FieldName);
                }
                else if (!string.Equals(NormalizeType(dbField), NormalizeType(field), StringComparison.OrdinalIgnoreCase)
                    || dbField.IsNullable != nullable)
                {
                    toAlter.Add(field);
                    touched.Add(field.FieldName);
                }
            }

            foreach (var dbField in existingFields)
            {
                if (!desiredFields.Any(f => cmp.Equals(f.FieldName, dbField.FieldName)))
                {
                    toDrop.Add(dbField);
                    touched.Add(dbField.FieldName);
                }
            }

            var existingKeyNames = existingKeys.Select(k => k.FieldName).ToList();
            var needPkRebuild = !SameSet(existingKeyNames, desiredKeyNames: desiredKeys)
                || existingKeyNames.Any(touched.Contains);
            var existingPkName = existingKeys.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k.Name))?.Name;

            // ---- emit ----
            var statements = new List<string>();
            var table = $"{Q(schemaName)}.{Q(newName)}";

            if (!string.Equals(currentName, newName, StringComparison.Ordinal))
            {
                statements.Add($"EXEC sp_rename {L($"{Q(schemaName)}.{Q(currentName)}")}, {L(newName)}");

                if (!needPkRebuild && existingPkName != null && cmp.Equals(existingPkName, PkName(schemaName, currentName)))
                {
                    statements.Add($"EXEC sp_rename {L($"{Q(schemaName)}.{Q(existingPkName)}")}, {L(PkName(schemaName, newName))}, N'OBJECT'");
                }
            }

            if (needPkRebuild && existingPkName != null)
            {
                statements.Add($"ALTER TABLE {table} DROP CONSTRAINT {Q(existingPkName)}");
            }

            foreach (var field in toDrop)
            {
                statements.Add($"ALTER TABLE {table} DROP COLUMN {Q(field.FieldName)}");
            }

            foreach (var field in toAdd)
            {
                statements.Add($"ALTER TABLE {table} ADD {Q(field.FieldName)} {NormalizeType(field)}{(field.IsIdentity ? " IDENTITY(1,1)" : "")} {NullClause(IsNullable(field, desiredKeys))}");
            }

            foreach (var field in toAlter)
            {
                statements.Add($"ALTER TABLE {table} ALTER COLUMN {Q(field.FieldName)} {NormalizeType(field)} {NullClause(IsNullable(field, desiredKeys))}");
            }

            // SQL Server cannot switch IDENTITY off in place: copy the values into a new column and swap them.
            // The column keeps its name but ends up last in the column order.
            var takenNames = new HashSet<string>(existingFields.Select(f => f.FieldName).Concat(finalNames).Concat(desiredFields.Select(f => f.FieldName)), cmp);
            foreach (var field in identityToRemove)
            {
                var temp = TempName(field.FieldName, takenNames);
                var type = NormalizeType(field);
                statements.Add($"ALTER TABLE {table} ADD {Q(temp)} {type} NULL");
                statements.Add($"UPDATE {table} SET {Q(temp)} = {Q(field.FieldName)}");
                if (!IsNullable(field, desiredKeys))
                {
                    statements.Add($"ALTER TABLE {table} ALTER COLUMN {Q(temp)} {type} NOT NULL");
                }
                statements.Add($"ALTER TABLE {table} DROP COLUMN {Q(field.FieldName)}");
                statements.Add($"EXEC sp_rename {L($"{Q(schemaName)}.{Q(newName)}.{Q(temp)}")}, {L(field.FieldName)}, N'COLUMN'");
            }

            if (needPkRebuild && desiredKeys.Count > 0)
            {
                statements.Add($"ALTER TABLE {table} ADD CONSTRAINT {Q(PkName(schemaName, newName))} PRIMARY KEY ({string.Join(", ", desiredKeys.Select(Q))})");
            }

            // Last, so every statement above could use the current names
            foreach (var field in toRename)
            {
                statements.Add($"EXEC sp_rename {L($"{Q(schemaName)}.{Q(newName)}.{Q(field.FieldName)}")}, {L(field.NewFieldName)}, N'COLUMN'");
            }

            return statements;
        }

        // ---- foreign keys ----

        /// <summary>
        /// Statements for <see cref="SqlServerMetadataProvider.SaveTableRelationships"/>: drops first, then creates, so a
        /// changed constraint can keep its name. Run the result in one transaction.
        /// </summary>
        public static IReadOnlyList<string> BuildRelationshipChanges(TableRelationshipsChanges changes)
        {
            TableRelationships.Validate(changes);

            var statements = new List<string>();
            foreach (var drop in changes.Drop ?? new List<TableRelationshipDrop>())
            {
                statements.Add(BuildDropForeignKey(drop.ForeignTableName, drop.Name));
            }
            foreach (var fk in changes.Create ?? new List<TableRelationshipInfo>())
            {
                statements.Add(BuildCreateForeignKey(fk));
            }
            return statements;
        }

        public static string BuildDropForeignKey(string foreignTableName, string constraintName)
        {
            var (schema, table) = TableRelationships.SplitName(foreignTableName, "dbo");
            return $"ALTER TABLE {Q(schema)}.{Q(table)} DROP CONSTRAINT {Q(constraintName)}";
        }

        public static string BuildCreateForeignKey(TableRelationshipInfo fk)
        {
            var (foreignSchema, foreignTable) = TableRelationships.SplitName(fk.ForeignTableName, "dbo");
            var (primarySchema, primaryTable) = TableRelationships.SplitName(fk.PrimaryTableName, "dbo");
            var foreignColumns = string.Join(", ", fk.Columns.Select(c => Q(c.ForeignFieldName)));
            var primaryColumns = string.Join(", ", fk.Columns.Select(c => Q(c.PrimaryFieldName)));

            return $"ALTER TABLE {Q(foreignSchema)}.{Q(foreignTable)} ADD CONSTRAINT {Q(fk.Name)} " +
                $"FOREIGN KEY ({foreignColumns}) REFERENCES {Q(primarySchema)}.{Q(primaryTable)} ({primaryColumns})" +
                RuleClause("ON DELETE", fk.DeleteRule, fk.Name) +
                RuleClause("ON UPDATE", fk.UpdateRule, fk.Name);
        }

        /// <summary>Maps <c>sys.foreign_keys.*_referential_action_desc</c> (<c>SET_NULL</c>...) to a rule.</summary>
        public static ForeignKeyRule ParseRule(string actionDescription)
        {
            switch ((actionDescription ?? "").Trim().ToUpperInvariant())
            {
                case "CASCADE": return ForeignKeyRule.Cascade;
                case "SET_NULL": return ForeignKeyRule.SetNull;
                case "SET_DEFAULT": return ForeignKeyRule.SetDefault;
                default: return ForeignKeyRule.NoAction;
            }
        }

        /// <summary>Only non-default rules are emitted; NO ACTION is what the server assumes.</summary>
        private static string RuleClause(string keyword, ForeignKeyRule rule, string fkName)
        {
            switch (rule)
            {
                case ForeignKeyRule.NoAction: return "";
                case ForeignKeyRule.Cascade: return $" {keyword} CASCADE";
                case ForeignKeyRule.SetNull: return $" {keyword} SET NULL";
                case ForeignKeyRule.SetDefault: return $" {keyword} SET DEFAULT";
                case ForeignKeyRule.Restrict:
                    throw new UiFriendlyException($"Foreign key \"{fkName}\": RESTRICT is not supported on SQL Server, use NO ACTION");
                default:
                    throw new UiFriendlyException($"Foreign key \"{fkName}\": unknown rule {rule}");
            }
        }

        // ---- indexes and unique keys ----

        /// <summary>
        /// Statements for <see cref="SqlServerMetadataProvider.SaveTableIndexes"/>: drops first, then creates, so a
        /// changed index can keep its name. Run the result in one transaction.
        /// </summary>
        public static IReadOnlyList<string> BuildIndexChanges(string schemaName, string tableName, TableIndexesChanges changes)
        {
            TableIndexes.Validate(changes);

            var statements = new List<string>();
            foreach (var drop in changes.Drop ?? new List<TableIndexDrop>())
            {
                statements.Add(BuildDropIndex(schemaName, tableName, drop));
            }
            foreach (var index in changes.Create ?? new List<TableIndexDefinition>())
            {
                statements.Add(BuildCreateIndex(schemaName, tableName, index));
            }
            return statements;
        }

        public static string BuildDropIndex(string schemaName, string tableName, TableIndexDrop drop)
        {
            var table = $"{Q(schemaName)}.{Q(tableName)}";
            return drop.Kind == TableIndexKind.Index || drop.Kind == TableIndexKind.Columnstore
                ? $"DROP INDEX {Q(drop.Name)} ON {table}"
                : $"ALTER TABLE {table} DROP CONSTRAINT {Q(drop.Name)}";
        }

        /// <summary>Only non-default options are emitted: NONCLUSTERED and ASC are what the server assumes.</summary>
        public static string BuildCreateIndex(string schemaName, string tableName, TableIndexDefinition index)
        {
            var table = $"{Q(schemaName)}.{Q(tableName)}";

            if (index.Kind == TableIndexKind.Columnstore)
            {
                // Clustered = the whole table, no column list; nonclustered = the listed columns
                if (index.IsClustered)
                {
                    return $"CREATE CLUSTERED COLUMNSTORE INDEX {Q(index.Name)} ON {table}";
                }
                return $"CREATE NONCLUSTERED COLUMNSTORE INDEX {Q(index.Name)} ON {table} ({string.Join(", ", index.Columns.Select(c => Q(c.FieldName)))})" +
                    (TableIndexes.HasFilter(index) ? $" WHERE {index.Filter.Trim()}" : "");
            }

            var columns = string.Join(", ", index.Columns.Select(c => Q(c.FieldName) + (c.IsDescending ? " DESC" : "")));
            var clustered = index.IsClustered ? "CLUSTERED " : "";

            if (index.Kind == TableIndexKind.UniqueKey)
            {
                return $"ALTER TABLE {table} ADD CONSTRAINT {Q(index.Name)} UNIQUE {clustered}({columns})";
            }

            if (index.IsClustered && (TableIndexes.HasIncludedColumns(index) || TableIndexes.HasFilter(index)))
            {
                throw new UiFriendlyException($"Clustered index \"{index.Name}\" cannot have included columns or a filter");
            }

            var include = TableIndexes.HasIncludedColumns(index)
                ? $" INCLUDE ({string.Join(", ", index.IncludedColumns.Select(Q))})"
                : "";
            var filter = TableIndexes.HasFilter(index) ? $" WHERE {index.Filter.Trim()}" : "";

            return $"CREATE {(index.IsUnique ? "UNIQUE " : "")}{clustered}INDEX {Q(index.Name)} ON {table} ({columns}){include}{filter}";
        }

        public static string PkName(string schemaName, string tableName) => $"PK_{schemaName}_{tableName}";

        /// <summary>Quotes an identifier: <c>[name]</c>, doubling any closing bracket.</summary>
        public static string Q(string name) => $"[{(name ?? "").Replace("]", "]]")}]";

        /// <summary>Unicode string literal: <c>N'text'</c>, doubling any quote.</summary>
        public static string L(string text) => $"N'{(text ?? "").Replace("'", "''")}'";

        private static string FinalName(FieldInfo field) =>
            string.IsNullOrWhiteSpace(field.NewFieldName) ? field.FieldName : field.NewFieldName;

        /// <summary>Key and identity columns are never nullable, whatever the payload says.</summary>
        private static bool IsNullable(FieldInfo field, IList<string> keyNames) =>
            field.IsNullable && !field.IsIdentity && !keyNames.Any(k => string.Equals(k, field.FieldName, StringComparison.OrdinalIgnoreCase));

        private static string NullClause(bool nullable) => nullable ? "NULL" : "NOT NULL";

        private static bool SameSet(IList<string> existingKeyNames, IList<string> desiredKeyNames) =>
            new HashSet<string>(existingKeyNames, StringComparer.OrdinalIgnoreCase).SetEquals(desiredKeyNames);

        private static string TempName(string name, HashSet<string> taken)
        {
            var candidate = $"{name}__tmp";
            for (var i = 2; taken.Contains(candidate); i++)
            {
                candidate = $"{name}__tmp{i}";
            }
            taken.Add(candidate);
            return candidate;
        }

        private static void ValidateIdentityTypes(IEnumerable<FieldInfo> fields)
        {
            var bad = fields.FirstOrDefault(f => f.IsIdentity && !IdentityTypes.Contains((f.DataType ?? "").Trim()));
            if (bad != null)
            {
                throw new UiFriendlyException($"Column \"{bad.FieldName}\": identity needs an integer or decimal type, not {bad.DataType}");
            }
        }
    }
}
