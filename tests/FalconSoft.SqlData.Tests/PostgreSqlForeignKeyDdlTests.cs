using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForPostgreSql;
using FalconSoft.SqlData.Models;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class PostgreSqlForeignKeyDdlTests
    {
        private static TableRelationshipInfo Fk(
            string name,
            string foreignTable,
            string primaryTable,
            ForeignKeyRule delete = ForeignKeyRule.NoAction,
            ForeignKeyRule update = ForeignKeyRule.NoAction,
            params (string Foreign, string Primary)[] columns) => new TableRelationshipInfo
        {
            Name = name,
            ForeignTableName = foreignTable,
            PrimaryTableName = primaryTable,
            DeleteRule = delete,
            UpdateRule = update,
            Columns = columns.Select(c => new RelationshipColumn { ForeignFieldName = c.Foreign, PrimaryFieldName = c.Primary }).ToList(),
        };

        [Fact]
        public void Create_single_column_without_rules()
        {
            var fk = Fk("fk_order_lines_orders", "public.order_lines", "public.orders", columns: ("order_id", "id"));

            Assert.Equal(
                "ALTER TABLE \"public\".\"order_lines\" ADD CONSTRAINT \"fk_order_lines_orders\" FOREIGN KEY (\"order_id\") REFERENCES \"public\".\"orders\" (\"id\")",
                PostgreSqlTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Create_composite_key_keeps_column_order()
        {
            var fk = Fk("fk_x", "public.order_lines", "public.orders", columns: new[] { ("order_id", "id"), ("order_no", "no") });

            Assert.Contains("FOREIGN KEY (\"order_id\", \"order_no\") REFERENCES \"public\".\"orders\" (\"id\", \"no\")", PostgreSqlTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Create_emits_rules_including_restrict()
        {
            var fk = Fk("fk_x", "public.order_lines", "public.orders", ForeignKeyRule.Cascade, ForeignKeyRule.Restrict, ("order_id", "id"));
            Assert.EndsWith("(\"id\") ON DELETE CASCADE ON UPDATE RESTRICT", PostgreSqlTableDdlBuilder.BuildCreateForeignKey(fk));

            fk.DeleteRule = ForeignKeyRule.SetNull;
            fk.UpdateRule = ForeignKeyRule.SetDefault;
            Assert.EndsWith("(\"id\") ON DELETE SET NULL ON UPDATE SET DEFAULT", PostgreSqlTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Create_quotes_names_with_double_quotes()
        {
            var fk = Fk("fk\"x", "Sales.Order\"Lines", "Sales.Orders", columns: ("a\"b", "Id"));

            Assert.Equal(
                "ALTER TABLE \"Sales\".\"Order\"\"Lines\" ADD CONSTRAINT \"fk\"\"x\" FOREIGN KEY (\"a\"\"b\") REFERENCES \"Sales\".\"Orders\" (\"Id\")",
                PostgreSqlTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Bare_table_name_defaults_to_public()
        {
            var fk = Fk("fk_x", "order_lines", "orders", columns: ("order_id", "id"));

            Assert.StartsWith("ALTER TABLE \"public\".\"order_lines\"", PostgreSqlTableDdlBuilder.BuildCreateForeignKey(fk));
            Assert.Contains("REFERENCES \"public\".\"orders\"", PostgreSqlTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Drop_statement()
        {
            Assert.Equal(
                "ALTER TABLE \"public\".\"order_lines\" DROP CONSTRAINT \"fk_order_lines_orders\"",
                PostgreSqlTableDdlBuilder.BuildDropForeignKey("public.order_lines", "fk_order_lines_orders"));
        }

        [Fact]
        public void Changes_emit_drops_before_creates()
        {
            var changes = new TableRelationshipsChanges
            {
                Drop = new List<TableRelationshipDrop> { new TableRelationshipDrop { ForeignTableName = "public.order_lines", Name = "fk_old" } },
                Create = new List<TableRelationshipInfo> { Fk("fk_new", "public.order_lines", "public.orders", columns: ("order_id", "id")) },
            };

            var statements = PostgreSqlTableDdlBuilder.BuildRelationshipChanges(changes);

            Assert.Equal(2, statements.Count);
            Assert.Equal("ALTER TABLE \"public\".\"order_lines\" DROP CONSTRAINT \"fk_old\"", statements[0]);
            Assert.StartsWith("ALTER TABLE \"public\".\"order_lines\" ADD CONSTRAINT \"fk_new\"", statements[1]);
        }

        [Fact]
        public void Empty_changes_emit_nothing()
        {
            Assert.Empty(PostgreSqlTableDdlBuilder.BuildRelationshipChanges(new TableRelationshipsChanges()));
        }

        [Fact]
        public void Create_without_primary_table_is_rejected()
        {
            var changes = new TableRelationshipsChanges { Create = new List<TableRelationshipInfo> { Fk("fk_x", "public.a", "", columns: ("a", "id")) } };
            Assert.Throws<UiFriendlyException>(() => PostgreSqlTableDdlBuilder.BuildRelationshipChanges(changes));
        }

        [Fact]
        public void ParseRule_maps_pg_codes()
        {
            Assert.Equal(ForeignKeyRule.Cascade, PostgreSqlTableDdlBuilder.ParseRule("c"));
            Assert.Equal(ForeignKeyRule.SetNull, PostgreSqlTableDdlBuilder.ParseRule("n"));
            Assert.Equal(ForeignKeyRule.SetDefault, PostgreSqlTableDdlBuilder.ParseRule("d"));
            Assert.Equal(ForeignKeyRule.Restrict, PostgreSqlTableDdlBuilder.ParseRule("r"));
            Assert.Equal(ForeignKeyRule.NoAction, PostgreSqlTableDdlBuilder.ParseRule("a"));
            Assert.Equal(ForeignKeyRule.NoAction, PostgreSqlTableDdlBuilder.ParseRule(null));
        }
    }
}
