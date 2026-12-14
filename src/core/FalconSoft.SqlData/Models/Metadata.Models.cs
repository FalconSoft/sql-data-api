using System;
using System.Collections.Generic;
using System.Data;
using System.Text;
using System.Text.Json.Serialization;

namespace FalconSoft.SqlData.Models
{

    public enum TableLoadingOptions
    {
        Fields,
        Params,
        PrimaryKeys,
        ForeignKeys,
        Indexes,
        Constraints,
        SqlText
    }

    public class DbObjectLink
    {
        public string SchemaName { get; set; }

        public string ObjectName { get; set; }
        public string NewObjectName { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public DataObjectTypes ObjectType { get; set; }
    }

    public class SqlConnectionObjectLink : DbObjectLink
    {
        public string ConnectionName { get; set; }
    }

    public class DbObjectInfo : DbObjectLink
    {
        public IList<ParameterInfo> Parameters { get; set; }

        public IList<FieldInfo> Fields { get; set; }

        public IList<PrimaryKeyInfo> PrimaryKeys { get; set; }

        public IList<ForeignKeyInfo> ForeignKeys { get; set; }

        public IList<TableIndexInfo> Indexes { get; set; }

        public string SqlText { get; set; }

    }

    public class ConstraintInfo
    {
        public string Name { get; set; }
        public string FieldName { get; set; }
    }

    public class ForeignKeyInfo : ConstraintInfo
    {
        public string PrimaryTableName { get; set; }

        public string PrimaryFieldName { get; set; }
    }

    /// <summary>Referential action of a foreign key. <see cref="Restrict"/> exists on PostgreSQL only.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ForeignKeyRule
    {
        NoAction,
        Cascade,
        SetNull,
        SetDefault,
        Restrict,
    }

    /// <summary>One column pair of a foreign key, in constraint order.</summary>
    public class RelationshipColumn
    {
        public string ForeignFieldName { get; set; }

        public string PrimaryFieldName { get; set; }
    }

    /// <summary>
    /// A foreign key constraint as a whole: the referencing (foreign) table, the referenced (primary) table,
    /// the ordered column pairs and the referential actions. Table names are <c>schema.table</c>.
    /// </summary>
    public class TableRelationshipInfo
    {
        public string Name { get; set; }

        public string ForeignTableName { get; set; }

        public string PrimaryTableName { get; set; }

        public IList<RelationshipColumn> Columns { get; set; } = new List<RelationshipColumn>();

        public ForeignKeyRule DeleteRule { get; set; } = ForeignKeyRule.NoAction;

        public ForeignKeyRule UpdateRule { get; set; } = ForeignKeyRule.NoAction;
    }

    /// <summary>Identifies a foreign key to drop; constraints belong to their foreign-side table.</summary>
    public class TableRelationshipDrop
    {
        public string ForeignTableName { get; set; }

        public string Name { get; set; }
    }

    /// <summary>Body of <c>POST metadata/{dbObject}/relationships</c>: drops run before creates, all in one transaction.</summary>
    public class TableRelationshipsChanges
    {
        public IList<TableRelationshipDrop> Drop { get; set; }

        public IList<TableRelationshipInfo> Create { get; set; }
    }

    /// <summary>What an entry of the Indexes/Keys list is. Keys are constraints, backed by an index of the same name.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum TableIndexKind
    {
        Index,
        UniqueKey,
        PrimaryKey,
        /// <summary>
        /// SQL Server columnstore index: clustered (<see cref="TableIndexDefinition.IsClustered"/>, every column, no
        /// column list) or nonclustered over the listed columns.
        /// </summary>
        Columnstore,
    }

    /// <summary>One key column of an index, in index order.</summary>
    public class TableIndexColumn
    {
        public string FieldName { get; set; }

        public bool IsDescending { get; set; }
    }

    /// <summary>
    /// An index, unique key or primary key of a table as a whole: ordered key columns with their sort order, the
    /// included (non-key) columns and the filter predicate. <see cref="IsClustered"/> is SQL Server only.
    /// </summary>
    public class TableIndexDefinition
    {
        public string Name { get; set; }

        public TableIndexKind Kind { get; set; } = TableIndexKind.Index;

        public bool IsUnique { get; set; }

        public bool IsClustered { get; set; }

        public IList<TableIndexColumn> Columns { get; set; } = new List<TableIndexColumn>();

        public IList<string> IncludedColumns { get; set; } = new List<string>();

        /// <summary>Predicate of a filtered (partial) index, without the <c>WHERE</c> keyword; <c>null</c> when there is none.</summary>
        public string Filter { get; set; }
    }

    /// <summary>Identifies an index or unique key to drop; the kind decides between DROP INDEX and DROP CONSTRAINT.</summary>
    public class TableIndexDrop
    {
        public string Name { get; set; }

        public TableIndexKind Kind { get; set; } = TableIndexKind.Index;
    }

    /// <summary>Body of <c>POST metadata/{dbObject}/indexes</c>: drops run before creates, all in one transaction.</summary>
    public class TableIndexesChanges
    {
        public IList<TableIndexDrop> Drop { get; set; }

        public IList<TableIndexDefinition> Create { get; set; }
    }

    public class TableIndexInfo : ConstraintInfo
    {
        public string IndexType { get; set; } = "CLUSTERED";

        public string SortOrder { get; set; } = "ASC";
    }

    public class PrimaryKeyInfo : TableIndexInfo
    {
    }

    /// <summary>What the parenthesised part of a column type means, e.g. <c>varchar(50)</c> vs <c>decimal(18,2)</c>.</summary>
    public enum TypeSizeKind
    {
        None,
        /// <summary>Character / binary length; <c>-1</c> = MAX.</summary>
        Length,
        /// <summary>Fractional-seconds precision (datetime2, time, ...).</summary>
        Precision,
        /// <summary>Precision and scale (decimal / numeric).</summary>
        PrecisionScale,
    }

    public class FieldInfo
    {
        public string FieldName { get; set; }

        public string NewFieldName { get; set; }

        public string DataType { get; set; }

        /// <summary>
        /// Character / binary length (<c>-1</c> = MAX) for string and binary types, precision for
        /// decimal / numeric and fractional-seconds types (datetime2, time, datetimeoffset; PostgreSQL:
        /// numeric, time, timestamp, timestamptz, interval). <c>null</c> for every other type.
        /// </summary>
        public int? Size { get; set; }

        /// <summary>Scale of decimal / numeric columns; <c>null</c> for every other type.</summary>
        public int? Scale { get; set; }

        public bool IsNullable { get; set; } = true;

        public bool IsIdentity { get; set; } = false;

        public int OrdinalPosition { get; set; }

    }

    public class ParameterInfo
    {
        public string ParameterName { get; set; }

        public string DataType { get; set; }

        public int? Size { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public ParameterDirection ParameterDirection { get; set; }

        public bool IsNullable { get; set; } = true;
    }
}
