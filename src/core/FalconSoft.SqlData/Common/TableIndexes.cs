using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FalconSoft.SqlData.Common
{
    /// <summary>Vendor-neutral pieces of the index / unique key endpoints shared by the DDL builders.</summary>
    public static class TableIndexes
    {
        /// <summary>
        /// Structural checks every vendor needs: names present, at least one key column, no column used twice, and
        /// nothing that touches the primary key (it belongs to the table definition). Vendor rules (clustered on
        /// PostgreSQL...) are checked by the builders.
        /// </summary>
        public static void Validate(TableIndexesChanges changes)
        {
            if (changes == null)
            {
                throw new UiFriendlyException("Request body is not provided");
            }

            foreach (var drop in changes.Drop ?? new List<TableIndexDrop>())
            {
                if (drop == null || string.IsNullOrWhiteSpace(drop.Name))
                {
                    throw new UiFriendlyException("Index name to drop is not provided");
                }
                if (drop.Kind == TableIndexKind.PrimaryKey)
                {
                    throw new UiFriendlyException($"\"{drop.Name}\": the primary key is changed with the table, not here");
                }
            }

            foreach (var index in changes.Create ?? new List<TableIndexDefinition>())
            {
                if (index == null || string.IsNullOrWhiteSpace(index.Name))
                {
                    throw new UiFriendlyException("Index name is not provided");
                }
                if (index.Kind == TableIndexKind.PrimaryKey)
                {
                    throw new UiFriendlyException($"\"{index.Name}\": the primary key is changed with the table, not here");
                }
                index.Columns ??= new List<TableIndexColumn>();
                if (IsClusteredColumnstore(index))
                {
                    // Stores the whole table: there is nothing to list
                    if (index.Columns.Count > 0 || HasIncludedColumns(index) || HasFilter(index))
                    {
                        throw new UiFriendlyException($"Clustered columnstore index \"{index.Name}\" covers every column and cannot have a column list or a filter");
                    }
                    continue;
                }
                if (index.Columns.Count == 0)
                {
                    throw new UiFriendlyException($"\"{index.Name}\" needs at least one column");
                }
                if (index.Kind == TableIndexKind.Columnstore && (HasIncludedColumns(index) || index.Columns.Any(c => c != null && c.IsDescending)))
                {
                    throw new UiFriendlyException($"Columnstore index \"{index.Name}\" cannot have included or descending columns");
                }
                if (index.Columns.Any(c => c == null || string.IsNullOrWhiteSpace(c.FieldName))
                    || (index.IncludedColumns ?? new List<string>()).Any(string.IsNullOrWhiteSpace))
                {
                    throw new UiFriendlyException($"\"{index.Name}\": a column is not provided");
                }

                var duplicate = index.Columns.Select(c => c.FieldName)
                    .Concat(index.IncludedColumns ?? new List<string>())
                    .GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(g => g.Count() > 1);
                if (duplicate != null)
                {
                    throw new UiFriendlyException($"\"{index.Name}\": column \"{duplicate.Key}\" is used more than once");
                }

                if (index.Kind == TableIndexKind.UniqueKey && (HasFilter(index) || HasIncludedColumns(index)))
                {
                    throw new UiFriendlyException($"Unique key \"{index.Name}\" cannot have a filter or included columns, use a unique index");
                }
            }
        }

        public static bool IsClusteredColumnstore(TableIndexDefinition index) => index.Kind == TableIndexKind.Columnstore && index.IsClustered;

        public static bool HasFilter(TableIndexDefinition index) => !string.IsNullOrWhiteSpace(index.Filter);

        public static bool HasIncludedColumns(TableIndexDefinition index) => index.IncludedColumns != null && index.IncludedColumns.Count > 0;
    }
}
