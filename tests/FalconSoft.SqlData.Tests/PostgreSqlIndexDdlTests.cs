using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForPostgreSql;
using FalconSoft.SqlData.Models;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class PostgreSqlIndexDdlTests
    {
        private static TableIndexDefinition Index(string name, TableIndexKind kind = TableIndexKind.Index, params string[] columns) => new TableIndexDefinition
        {
            Name = name,
            Kind = kind,
            IsUnique = kind == TableIndexKind.UniqueKey,
            Columns = columns.Select(c => new TableIndexColumn { FieldName = c }).ToList(),
        };

        private static string Create(TableIndexDefinition index) => PostgreSqlTableDdlBuilder.BuildCreateIndex("public", "orders", index);

        [Fact]
        public void Create_plain_index()
        {
            Assert.Equal(
                "CREATE INDEX \"ix_orders\" ON \"public\".\"orders\" (\"customer_id\", \"order_date\")",
                Create(Index("ix_orders", columns: new[] { "customer_id", "order_date" })));
        }

        [Fact]
        public void Create_unique_index_with_descending_included_and_filter()
        {
            var index = Index("ix_orders", columns: new[] { "customer_id", "order_date" });
            index.IsUnique = true;
            index.Columns[1].IsDescending = true;
            index.IncludedColumns = new List<string> { "total" };
            index.Filter = "(status = 'A'::text)";

            Assert.Equal(
                "CREATE UNIQUE INDEX \"ix_orders\" ON \"public\".\"orders\" (\"customer_id\", \"order_date\" DESC) INCLUDE (\"total\") WHERE (status = 'A'::text)",
                Create(index));
        }

        [Fact]
        public void Create_unique_key_is_a_constraint()
        {
            Assert.Equal(
                "ALTER TABLE \"public\".\"orders\" ADD CONSTRAINT \"uq_orders\" UNIQUE (\"order_no\")",
                Create(Index("uq_orders", TableIndexKind.UniqueKey, "order_no")));
        }

        [Fact]
        public void Unique_key_with_descending_column_is_rejected()
        {
            var index = Index("uq_orders", TableIndexKind.UniqueKey, "order_no");
            index.Columns[0].IsDescending = true;

            Assert.Throws<UiFriendlyException>(() => Create(index));
        }

        [Fact]
        public void Clustered_is_rejected()
        {
            var index = Index("ix_orders", columns: "customer_id");
            index.IsClustered = true;

            var error = Assert.Throws<UiFriendlyException>(() => Create(index));
            Assert.Contains("clustered", error.Message);
        }

        [Fact]
        public void Columnstore_is_rejected()
        {
            Assert.Throws<UiFriendlyException>(() => Create(Index("cs_orders", TableIndexKind.Columnstore, "customer_id")));
        }

        [Fact]
        public void Drop_statement_depends_on_the_kind()
        {
            Assert.Equal(
                "DROP INDEX \"public\".\"ix_orders\"",
                PostgreSqlTableDdlBuilder.BuildDropIndex("public", "orders", new TableIndexDrop { Name = "ix_orders" }));
            Assert.Equal(
                "ALTER TABLE \"public\".\"orders\" DROP CONSTRAINT \"uq_orders\"",
                PostgreSqlTableDdlBuilder.BuildDropIndex("public", "orders", new TableIndexDrop { Name = "uq_orders", Kind = TableIndexKind.UniqueKey }));
        }

        [Fact]
        public void Changes_emit_drops_before_creates()
        {
            var changes = new TableIndexesChanges
            {
                Drop = new List<TableIndexDrop> { new TableIndexDrop { Name = "ix_old" } },
                Create = new List<TableIndexDefinition> { Index("ix_orders", columns: "customer_id") },
            };

            var statements = PostgreSqlTableDdlBuilder.BuildIndexChanges("public", "orders", changes);

            Assert.Equal(2, statements.Count);
            Assert.Equal("DROP INDEX \"public\".\"ix_old\"", statements[0]);
            Assert.StartsWith("CREATE INDEX \"ix_orders\"", statements[1]);
        }

        [Fact]
        public void Primary_key_is_rejected()
        {
            var changes = new TableIndexesChanges { Create = new List<TableIndexDefinition> { Index("pk_x", TableIndexKind.PrimaryKey, "id") } };
            Assert.Throws<UiFriendlyException>(() => PostgreSqlTableDdlBuilder.BuildIndexChanges("public", "orders", changes));
        }
    }
}
