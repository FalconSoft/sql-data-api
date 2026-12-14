using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForSqlServer;
using FalconSoft.SqlData.Models;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class SqlServerIndexDdlTests
    {
        private static TableIndexDefinition Index(string name, TableIndexKind kind = TableIndexKind.Index, params string[] columns) => new TableIndexDefinition
        {
            Name = name,
            Kind = kind,
            IsUnique = kind == TableIndexKind.UniqueKey,
            Columns = columns.Select(c => new TableIndexColumn { FieldName = c }).ToList(),
        };

        private static string Create(TableIndexDefinition index) => SqlServerTableDdlBuilder.BuildCreateIndex("dbo", "Orders", index);

        [Fact]
        public void Create_plain_index()
        {
            Assert.Equal(
                "CREATE INDEX [IX_Orders] ON [dbo].[Orders] ([CustomerId], [OrderDate])",
                Create(Index("IX_Orders", columns: new[] { "CustomerId", "OrderDate" })));
        }

        [Fact]
        public void Create_unique_clustered_index_with_descending_column()
        {
            var index = Index("IX_Orders", columns: new[] { "CustomerId", "OrderDate" });
            index.IsUnique = true;
            index.IsClustered = true;
            index.Columns[1].IsDescending = true;

            Assert.Equal(
                "CREATE UNIQUE CLUSTERED INDEX [IX_Orders] ON [dbo].[Orders] ([CustomerId], [OrderDate] DESC)",
                Create(index));
        }

        [Fact]
        public void Create_index_with_included_columns_and_filter()
        {
            var index = Index("IX_Orders", columns: "CustomerId");
            index.IncludedColumns = new List<string> { "Total", "Sta]tus" };
            index.Filter = " ([Status]='A') ";

            Assert.Equal(
                "CREATE INDEX [IX_Orders] ON [dbo].[Orders] ([CustomerId]) INCLUDE ([Total], [Sta]]tus]) WHERE ([Status]='A')",
                Create(index));
        }

        [Fact]
        public void Create_unique_key_is_a_constraint()
        {
            Assert.Equal(
                "ALTER TABLE [dbo].[Orders] ADD CONSTRAINT [UQ_Orders] UNIQUE ([OrderNo])",
                Create(Index("UQ_Orders", TableIndexKind.UniqueKey, "OrderNo")));

            var clustered = Index("UQ_Orders", TableIndexKind.UniqueKey, "OrderNo");
            clustered.IsClustered = true;
            clustered.Columns[0].IsDescending = true;
            Assert.Equal(
                "ALTER TABLE [dbo].[Orders] ADD CONSTRAINT [UQ_Orders] UNIQUE CLUSTERED ([OrderNo] DESC)",
                Create(clustered));
        }

        [Fact]
        public void Create_clustered_columnstore_covers_the_whole_table()
        {
            var index = Index("CS_Orders", TableIndexKind.Columnstore);
            index.IsClustered = true;

            Assert.Equal("CREATE CLUSTERED COLUMNSTORE INDEX [CS_Orders] ON [dbo].[Orders]", Create(index));
        }

        [Fact]
        public void Create_nonclustered_columnstore_lists_the_selected_columns()
        {
            var index = Index("CS_Orders", TableIndexKind.Columnstore, "CustomerId", "Total");
            index.Filter = "[Total]>(0)";

            Assert.Equal(
                "CREATE NONCLUSTERED COLUMNSTORE INDEX [CS_Orders] ON [dbo].[Orders] ([CustomerId], [Total]) WHERE [Total]>(0)",
                Create(index));
        }

        [Fact]
        public void Columnstore_rules_are_validated()
        {
            var clusteredWithColumns = Index("CS_x", TableIndexKind.Columnstore, "A");
            clusteredWithColumns.IsClustered = true;
            var withoutColumns = Index("CS_x", TableIndexKind.Columnstore);
            var descending = Index("CS_x", TableIndexKind.Columnstore, "A");
            descending.Columns[0].IsDescending = true;

            foreach (var index in new[] { clusteredWithColumns, withoutColumns, descending })
            {
                var changes = new TableIndexesChanges { Create = new List<TableIndexDefinition> { index } };
                Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", changes));
            }

            var clustered = Index("CS_x", TableIndexKind.Columnstore);
            clustered.IsClustered = true;
            var valid = new TableIndexesChanges
            {
                Drop = new List<TableIndexDrop> { new TableIndexDrop { Name = "CS_old", Kind = TableIndexKind.Columnstore } },
                Create = new List<TableIndexDefinition> { clustered },
            };
            Assert.Equal("DROP INDEX [CS_old] ON [dbo].[Orders]", SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", valid)[0]);
        }

        [Fact]
        public void Clustered_index_with_included_columns_is_rejected()
        {
            var index = Index("IX_Orders", columns: "CustomerId");
            index.IsClustered = true;
            index.IncludedColumns = new List<string> { "Total" };

            Assert.Throws<UiFriendlyException>(() => Create(index));
        }

        [Fact]
        public void Drop_statement_depends_on_the_kind()
        {
            Assert.Equal(
                "DROP INDEX [IX_Orders] ON [dbo].[Orders]",
                SqlServerTableDdlBuilder.BuildDropIndex("dbo", "Orders", new TableIndexDrop { Name = "IX_Orders" }));
            Assert.Equal(
                "ALTER TABLE [dbo].[Orders] DROP CONSTRAINT [UQ_Orders]",
                SqlServerTableDdlBuilder.BuildDropIndex("dbo", "Orders", new TableIndexDrop { Name = "UQ_Orders", Kind = TableIndexKind.UniqueKey }));
        }

        [Fact]
        public void Changes_emit_drops_before_creates()
        {
            var changes = new TableIndexesChanges
            {
                Drop = new List<TableIndexDrop> { new TableIndexDrop { Name = "IX_old" } },
                Create = new List<TableIndexDefinition> { Index("IX_Orders", columns: "CustomerId") },
            };

            var statements = SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", changes);

            Assert.Equal(2, statements.Count);
            Assert.Equal("DROP INDEX [IX_old] ON [dbo].[Orders]", statements[0]);
            Assert.StartsWith("CREATE INDEX [IX_Orders]", statements[1]);
        }

        [Fact]
        public void Empty_changes_emit_nothing()
        {
            Assert.Empty(SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", new TableIndexesChanges()));
        }

        [Fact]
        public void Create_without_columns_is_rejected()
        {
            var changes = new TableIndexesChanges { Create = new List<TableIndexDefinition> { Index("IX_x") } };
            Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", changes));
        }

        [Fact]
        public void Column_used_as_key_and_included_is_rejected()
        {
            var index = Index("IX_x", columns: "A");
            index.IncludedColumns = new List<string> { "a" };
            var changes = new TableIndexesChanges { Create = new List<TableIndexDefinition> { index } };

            var error = Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", changes));
            Assert.Contains("more than once", error.Message);
        }

        [Fact]
        public void Primary_key_is_rejected_in_both_lists()
        {
            var create = new TableIndexesChanges { Create = new List<TableIndexDefinition> { Index("PK_x", TableIndexKind.PrimaryKey, "Id") } };
            var drop = new TableIndexesChanges { Drop = new List<TableIndexDrop> { new TableIndexDrop { Name = "PK_x", Kind = TableIndexKind.PrimaryKey } } };

            Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", create));
            Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", drop));
        }

        [Fact]
        public void Unique_key_with_filter_or_included_columns_is_rejected()
        {
            var filtered = Index("UQ_x", TableIndexKind.UniqueKey, "A");
            filtered.Filter = "A > 0";
            var including = Index("UQ_x", TableIndexKind.UniqueKey, "A");
            including.IncludedColumns = new List<string> { "B" };

            foreach (var index in new[] { filtered, including })
            {
                var changes = new TableIndexesChanges { Create = new List<TableIndexDefinition> { index } };
                Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", changes));
            }
        }

        [Fact]
        public void Drop_without_name_is_rejected()
        {
            var changes = new TableIndexesChanges { Drop = new List<TableIndexDrop> { new TableIndexDrop() } };
            Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildIndexChanges("dbo", "Orders", changes));
        }
    }
}
