using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FalconSoft.SqlData.Common
{
    /// <summary>Vendor-neutral pieces of the foreign key (relationship) endpoints shared by the DDL builders.</summary>
    public static class TableRelationships
    {
        /// <summary>
        /// Splits <c>schema.table</c> into its parts; brackets and double quotes around either part are tolerated and a
        /// bare name gets <paramref name="defaultSchema"/>.
        /// </summary>
        public static (string Schema, string Name) SplitName(string fullName, string defaultSchema)
        {
            var text = (fullName ?? "").Trim();
            var dot = text.IndexOf('.');
            var schema = (dot < 0 ? defaultSchema : text.Substring(0, dot)).Trim('[', ']', '"', ' ');
            var name = (dot < 0 ? text : text.Substring(dot + 1)).Trim('[', ']', '"', ' ');

            if (string.IsNullOrWhiteSpace(schema))
            {
                schema = defaultSchema;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new UiFriendlyException("Table name is not provided");
            }
            return (schema, name);
        }

        /// <summary>
        /// Structural checks every vendor needs: names and tables present, at least one complete column pair, no column
        /// used twice. Vendor rules (RESTRICT on SQL Server...) are checked by the builders.
        /// </summary>
        public static void Validate(TableRelationshipsChanges changes)
        {
            if (changes == null)
            {
                throw new UiFriendlyException("Request body is not provided");
            }

            foreach (var drop in changes.Drop ?? new List<TableRelationshipDrop>())
            {
                if (drop == null || string.IsNullOrWhiteSpace(drop.Name))
                {
                    throw new UiFriendlyException("Foreign key name to drop is not provided");
                }
                if (string.IsNullOrWhiteSpace(drop.ForeignTableName))
                {
                    throw new UiFriendlyException($"Foreign key \"{drop.Name}\": table is not provided");
                }
            }

            foreach (var fk in changes.Create ?? new List<TableRelationshipInfo>())
            {
                if (fk == null || string.IsNullOrWhiteSpace(fk.Name))
                {
                    throw new UiFriendlyException("Foreign key name is not provided");
                }
                if (string.IsNullOrWhiteSpace(fk.ForeignTableName))
                {
                    throw new UiFriendlyException($"Foreign key \"{fk.Name}\": foreign key table is not provided");
                }
                if (string.IsNullOrWhiteSpace(fk.PrimaryTableName))
                {
                    throw new UiFriendlyException($"Foreign key \"{fk.Name}\": primary key table is not provided");
                }
                if (fk.Columns == null || fk.Columns.Count == 0)
                {
                    throw new UiFriendlyException($"Foreign key \"{fk.Name}\" needs at least one column pair");
                }
                if (fk.Columns.Any(c => c == null || string.IsNullOrWhiteSpace(c.ForeignFieldName) || string.IsNullOrWhiteSpace(c.PrimaryFieldName)))
                {
                    throw new UiFriendlyException($"Foreign key \"{fk.Name}\": every column pair needs a foreign key and a primary key column");
                }

                var duplicate = fk.Columns
                    .GroupBy(c => c.ForeignFieldName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(g => g.Count() > 1);
                if (duplicate != null)
                {
                    throw new UiFriendlyException($"Foreign key \"{fk.Name}\": column \"{duplicate.Key}\" is used more than once");
                }
            }
        }
    }
}
