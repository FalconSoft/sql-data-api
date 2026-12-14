using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FalconSoft.SqlData.ForPostgreSql
{
    /// <summary>
    /// Builds the SQL for <see cref="PostgreSqlMetadataProvider.SaveDbObject"/>: one CREATE TABLE statement for a new
    /// table, or the list of statements that turns an existing table into the requested one. Identifiers are always
    /// double-quoted with the exact names read from <c>information_schema</c>, so mixed-case tables created elsewhere
    /// can be altered too. Pure string building so it can be unit-tested without a database.
    /// </summary>
    public static class PostgreSqlTableDdlBuilder
    {
        /// <summary>Friendly / SQL-standard names mapped to the <c>udt_name</c> the metadata reader reports.</summary>
        private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["integer"] = "int4", ["int"] = "int4",
            ["bigint"] = "int8",
            ["smallint"] = "int2",
            ["boolean"] = "bool",
            ["character varying"] = "varchar",
            ["character"] = "bpchar", ["char"] = "bpchar",
            ["double precision"] = "float8",
            ["real"] = "float4",
            ["decimal"] = "numeric",
            ["timestamp without time zone"] = "timestamp",
            ["timestamp with time zone"] = "timestamptz",
            ["time without time zone"] = "time",
            ["time with time zone"] = "timetz",
            ["bit varying"] = "varbit",
        };

        private static readonly HashSet<string> LengthTypes = new(StringComparer.OrdinalIgnoreCase)
            { "varchar", "bpchar", "bit", "varbit" };

        private static readonly HashSet<string> PrecisionTypes = new(StringComparer.OrdinalIgnoreCase)
            { "time", "timetz", "timestamp", "timestamptz", "interval" };

        private static readonly HashSet<string> PrecisionScaleTypes = new(StringComparer.OrdinalIgnoreCase)
            { "numeric" };

        private static readonly HashSet<string> IdentityTypes = new(StringComparer.OrdinalIgnoreCase)
            { "int2", "int4", "int8" };

        public static string BaseType(string dataType) =>
            Aliases.TryGetValue((dataType ?? "").Trim(), out var udt) ? udt : (dataType ?? "").Trim().ToLowerInvariant();

        public static TypeSizeKind GetSizeKind(string dataType)
        {
            var type = BaseType(dataType);
            if (LengthTypes.Contains(type)) return TypeSizeKind.Length;
            if (PrecisionTypes.Contains(type)) return TypeSizeKind.Precision;
            if (PrecisionScaleTypes.Contains(type)) return TypeSizeKind.PrecisionScale;
            return TypeSizeKind.None;
        }

        /// <summary>
        /// The type as <c>udt_name</c> plus modifiers, with PostgreSQL defaults folded away (<c>timestamp(6)</c> →
        /// <c>timestamp</c>, unbounded <c>varchar</c> stays bare, <c>numeric(p)</c> → <c>numeric(p,0)</c>). Used both to
        /// emit DDL and to decide whether a column actually changed.
        /// </summary>
        public static string NormalizeType(string dataType, int? size, int? scale)
        {
            var type = BaseType(dataType);
            switch (GetSizeKind(type))
            {
                case TypeSizeKind.Length:
                    return size == null || size <= 0 ? type : $"{type}({size})";
                case TypeSizeKind.Precision:
                    return size == null || size == 6 ? type : $"{type}({size})";
                case TypeSizeKind.PrecisionScale:
                    return size == null || size <= 0 ? type : $"{type}({size},{scale ?? 0})";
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

            var keys = (table.PrimaryKeys ?? new List<PrimaryKeyInfo>()).Select(k => k.FieldName).ToList();
            ValidateIdentityTypes(fields);

            var columns = fields.Select(f =>
                $"\t{Q(f.FieldName)} {NormalizeType(f)}{(f.IsIdentity ? " GENERATED ALWAYS AS IDENTITY" : "")} {NullClause(IsNullable(f, keys))}");

            var pk = keys.Count > 0
                ? $",\n\tCONSTRAINT {Q(PkName(schemaName, tableName))} PRIMARY KEY ({string.Join(", ", keys.Select(Q))})"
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
            var toAlter = new List<(FieldInfo field, bool typeChanged, bool baseTypeChanged, bool nullChanged)>();
            var toRename = new List<FieldInfo>();
            var identityToRemove = new List<FieldInfo>();
            var identityToAdd = new List<FieldInfo>();
            var touched = new HashSet<string>(cmp);

            foreach (var field in desiredFields)
            {
                var dbField = existingFields.FirstOrDefault(f => cmp.Equals(f.FieldName, field.FieldName));
                if (dbField == null)
                {
                    toAdd.Add(field);
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(field.NewFieldName) && !string.Equals(field.FieldName, field.NewFieldName, StringComparison.Ordinal))
                {
                    toRename.Add(field);
                }

                var nullable = IsNullable(field, desiredKeys);
                var typeChanged = !string.Equals(NormalizeType(dbField), NormalizeType(field), StringComparison.OrdinalIgnoreCase);
                var baseTypeChanged = !string.Equals(BaseType(dbField.DataType), BaseType(field.DataType), StringComparison.OrdinalIgnoreCase);
                var nullChanged = dbField.IsNullable != nullable;
                if (typeChanged || nullChanged)
                {
                    toAlter.Add((field, typeChanged, baseTypeChanged, nullChanged));
                    touched.Add(field.FieldName);
                }

                if (dbField.IsIdentity && !field.IsIdentity)
                {
                    identityToRemove.Add(field);
                    touched.Add(field.FieldName);
                }
                else if (!dbField.IsIdentity && field.IsIdentity)
                {
                    identityToAdd.Add(field);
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
            var needPkRebuild = !new HashSet<string>(existingKeyNames, cmp).SetEquals(desiredKeys)
                || existingKeyNames.Any(touched.Contains);
            var existingPkName = existingKeys.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k.Name))?.Name;

            // ---- emit ----
            var statements = new List<string>();
            var table = $"{Q(schemaName)}.{Q(newName)}";

            if (!string.Equals(currentName, newName, StringComparison.Ordinal))
            {
                statements.Add($"ALTER TABLE {Q(schemaName)}.{Q(currentName)} RENAME TO {Q(newName)}");

                if (!needPkRebuild && existingPkName != null && cmp.Equals(existingPkName, PkName(schemaName, currentName)))
                {
                    statements.Add($"ALTER TABLE {table} RENAME CONSTRAINT {Q(existingPkName)} TO {Q(PkName(schemaName, newName))}");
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
                statements.Add($"ALTER TABLE {table} ADD COLUMN {Q(field.FieldName)} {NormalizeType(field)}{(field.IsIdentity ? " GENERATED ALWAYS AS IDENTITY" : "")} {NullClause(IsNullable(field, desiredKeys))}");
            }

            foreach (var (field, typeChanged, baseTypeChanged, nullChanged) in toAlter)
            {
                var clauses = new List<string>();
                if (typeChanged)
                {
                    var type = NormalizeType(field);
                    // An explicit cast to varchar(n) would silently truncate, so only cast when the base type changes;
                    // a size-only narrowing then fails loudly instead of losing data.
                    var cast = baseTypeChanged ? $" USING CAST({Q(field.FieldName)} AS {type})" : "";
                    clauses.Add($"ALTER COLUMN {Q(field.FieldName)} TYPE {type}{cast}");
                }
                if (nullChanged)
                {
                    clauses.Add($"ALTER COLUMN {Q(field.FieldName)} {(IsNullable(field, desiredKeys) ? "DROP NOT NULL" : "SET NOT NULL")}");
                }
                statements.Add($"ALTER TABLE {table} {string.Join(", ", clauses)}");
            }

            foreach (var field in identityToRemove)
            {
                statements.Add($"ALTER TABLE {table} ALTER COLUMN {Q(field.FieldName)} DROP IDENTITY IF EXISTS");
            }

            // After the NOT NULL / type changes above, which ADD GENERATED requires
            foreach (var field in identityToAdd)
            {
                statements.Add($"ALTER TABLE {table} ALTER COLUMN {Q(field.FieldName)} ADD GENERATED ALWAYS AS IDENTITY");
                // Continue numbering after the existing values instead of restarting at 1
                statements.Add($"SELECT setval(pg_get_serial_sequence({L(table)}, {L(field.FieldName)}), COALESCE((SELECT MAX({Q(field.FieldName)}) FROM {table}), 0) + 1, false)");
            }

            if (needPkRebuild && desiredKeys.Count > 0)
            {
                statements.Add($"ALTER TABLE {table} ADD CONSTRAINT {Q(PkName(schemaName, newName))} PRIMARY KEY ({string.Join(", ", desiredKeys.Select(Q))})");
            }

            // Last, so every statement above could use the current names
            foreach (var field in toRename)
            {
                statements.Add($"ALTER TABLE {table} RENAME COLUMN {Q(field.FieldName)} TO {Q(field.NewFieldName)}");
            }

            return statements;
        }

        // ---- foreign keys ----

        /// <summary>
        /// Statements for <see cref="PostgreSqlMetadataProvider.SaveTableRelationships"/>: drops first, then creates, so a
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
            var (schema, table) = TableRelationships.SplitName(foreignTableName, "public");
            return $"ALTER TABLE {Q(schema)}.{Q(table)} DROP CONSTRAINT {Q(constraintName)}";
        }

        public static string BuildCreateForeignKey(TableRelationshipInfo fk)
        {
            var (foreignSchema, foreignTable) = TableRelationships.SplitName(fk.ForeignTableName, "public");
            var (primarySchema, primaryTable) = TableRelationships.SplitName(fk.PrimaryTableName, "public");
            var foreignColumns = string.Join(", ", fk.Columns.Select(c => Q(c.ForeignFieldName)));
            var primaryColumns = string.Join(", ", fk.Columns.Select(c => Q(c.PrimaryFieldName)));

            return $"ALTER TABLE {Q(foreignSchema)}.{Q(foreignTable)} ADD CONSTRAINT {Q(fk.Name)} " +
                $"FOREIGN KEY ({foreignColumns}) REFERENCES {Q(primarySchema)}.{Q(primaryTable)} ({primaryColumns})" +
                RuleClause("ON DELETE", fk.DeleteRule, fk.Name) +
                RuleClause("ON UPDATE", fk.UpdateRule, fk.Name);
        }

        /// <summary>Maps <c>pg_constraint.confdeltype</c> / <c>confupdtype</c> (<c>a</c>, <c>c</c>, <c>n</c>, <c>d</c>, <c>r</c>) to a rule.</summary>
        public static ForeignKeyRule ParseRule(string code)
        {
            switch ((code ?? "").Trim().ToLowerInvariant())
            {
                case "c": return ForeignKeyRule.Cascade;
                case "n": return ForeignKeyRule.SetNull;
                case "d": return ForeignKeyRule.SetDefault;
                case "r": return ForeignKeyRule.Restrict;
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
                case ForeignKeyRule.Restrict: return $" {keyword} RESTRICT";
                default:
                    throw new UiFriendlyException($"Foreign key \"{fkName}\": unknown rule {rule}");
            }
        }

        // ---- indexes and unique keys ----

        /// <summary>
        /// Statements for <see cref="PostgreSqlMetadataProvider.SaveTableIndexes"/>: drops first, then creates, so a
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

        /// <summary>An index lives in the schema of its table and is dropped by its own name.</summary>
        public static string BuildDropIndex(string schemaName, string tableName, TableIndexDrop drop) =>
            drop.Kind == TableIndexKind.Index
                ? $"DROP INDEX {Q(schemaName)}.{Q(drop.Name)}"
                : $"ALTER TABLE {Q(schemaName)}.{Q(tableName)} DROP CONSTRAINT {Q(drop.Name)}";

        public static string BuildCreateIndex(string schemaName, string tableName, TableIndexDefinition index)
        {
            if (index.Kind == TableIndexKind.Columnstore)
            {
                throw new UiFriendlyException($"\"{index.Name}\": columnstore indexes are not supported on PostgreSQL");
            }
            if (index.IsClustered)
            {
                throw new UiFriendlyException($"\"{index.Name}\": clustered indexes are not supported on PostgreSQL");
            }

            var table = $"{Q(schemaName)}.{Q(tableName)}";

            if (index.Kind == TableIndexKind.UniqueKey)
            {
                if (index.Columns.Any(c => c.IsDescending))
                {
                    throw new UiFriendlyException($"Unique key \"{index.Name}\" cannot have a descending column, use a unique index");
                }
                return $"ALTER TABLE {table} ADD CONSTRAINT {Q(index.Name)} UNIQUE ({string.Join(", ", index.Columns.Select(c => Q(c.FieldName)))})";
            }

            var columns = string.Join(", ", index.Columns.Select(c => Q(c.FieldName) + (c.IsDescending ? " DESC" : "")));
            var include = TableIndexes.HasIncludedColumns(index)
                ? $" INCLUDE ({string.Join(", ", index.IncludedColumns.Select(Q))})"
                : "";
            var filter = TableIndexes.HasFilter(index) ? $" WHERE {index.Filter.Trim()}" : "";

            return $"CREATE {(index.IsUnique ? "UNIQUE " : "")}INDEX {Q(index.Name)} ON {table} ({columns}){include}{filter}";
        }

        /// <summary>Lower case: the unquoted <c>PK_...</c> the create path used to emit was folded by the server.</summary>
        public static string PkName(string schemaName, string tableName) => $"pk_{schemaName}_{tableName}".ToLowerInvariant();

        /// <summary>Quotes an identifier: <c>"name"</c>, doubling any embedded quote.</summary>
        public static string Q(string name) => $"\"{(name ?? "").Replace("\"", "\"\"")}\"";

        /// <summary>String literal: <c>'text'</c>, doubling any quote.</summary>
        public static string L(string text) => $"'{(text ?? "").Replace("'", "''")}'";

        private static string FinalName(FieldInfo field) =>
            string.IsNullOrWhiteSpace(field.NewFieldName) ? field.FieldName : field.NewFieldName;

        /// <summary>Key and identity columns are never nullable, whatever the payload says.</summary>
        private static bool IsNullable(FieldInfo field, IList<string> keyNames) =>
            field.IsNullable && !field.IsIdentity && !keyNames.Any(k => string.Equals(k, field.FieldName, StringComparison.OrdinalIgnoreCase));

        private static string NullClause(bool nullable) => nullable ? "NULL" : "NOT NULL";

        private static void ValidateIdentityTypes(IEnumerable<FieldInfo> fields)
        {
            var bad = fields.FirstOrDefault(f => f.IsIdentity && !IdentityTypes.Contains(BaseType(f.DataType)));
            if (bad != null)
            {
                throw new UiFriendlyException($"Column \"{bad.FieldName}\": identity needs an integer type (int2, int4, int8), not {bad.DataType}");
            }
        }
    }
}
