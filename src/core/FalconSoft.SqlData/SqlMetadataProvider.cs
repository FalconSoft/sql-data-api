using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace FalconSoft.SqlData
{
    public interface ISqlMetadataProvider
    {
        Task<IList<DbObjectLink>> SearchDbObjectLinks(string searchText);

        Task<IList<DbObjectLink>> GetDbObjectLinks(string dbObjectName = null);

        Task<DbObjectInfo?> GetDbObject(string dbObjectName, IList<TableLoadingOptions> loadingOptions);

        Task SaveDbObject(string dbObjectName, DbObjectInfo sqlTable);

        Task DeleteDbObject(string dbObjectName);

        /// <summary>Every foreign key that references or is referenced by the table <paramref name="dbObjectName"/> (<c>schema.table</c>).</summary>
        Task<IList<TableRelationshipInfo>> GetTableRelationships(string dbObjectName);

        /// <summary>
        /// Drops then creates foreign keys in one transaction. <paramref name="dbObjectName"/> is the foreign key table of
        /// every created key that does not name one.
        /// </summary>
        Task SaveTableRelationships(string dbObjectName, TableRelationshipsChanges changes);

        /// <summary>The primary key, unique keys and indexes of the table <paramref name="dbObjectName"/> (<c>schema.table</c>).</summary>
        Task<IList<TableIndexDefinition>> GetTableIndexes(string dbObjectName);

        /// <summary>Drops then creates indexes and unique keys of the table in one transaction. The primary key is not changed here.</summary>
        Task SaveTableIndexes(string dbObjectName, TableIndexesChanges changes);
    }
}
