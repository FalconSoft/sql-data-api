using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForSqlServer;
using FalconSoft.SqlData.Models;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class SqlServerForeignKeyDdlTests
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

        private static TableRelationshipInfo OrderLinesToOrders() =>
            Fk("FK_OrderLines_Orders", "dbo.OrderLines", "dbo.Orders", columns: ("OrderId", "Id"));

        [Fact]
        public void Create_single_column_without_rules()
        {
            Assert.Equal(
                "ALTER TABLE [dbo].[OrderLines] ADD CONSTRAINT [FK_OrderLines_Orders] FOREIGN KEY ([OrderId]) REFERENCES [dbo].[Orders] ([Id])",
                SqlServerTableDdlBuilder.BuildCreateForeignKey(OrderLinesToOrders()));
        }

        [Fact]
        public void Create_composite_key_keeps_column_order()
        {
            var fk = Fk("FK_OrderLines_Orders", "dbo.OrderLines", "dbo.Orders", columns: new[] { ("OrderId", "Id"), ("OrderNo", "No") });

            Assert.Equal(
                "ALTER TABLE [dbo].[OrderLines] ADD CONSTRAINT [FK_OrderLines_Orders] FOREIGN KEY ([OrderId], [OrderNo]) REFERENCES [dbo].[Orders] ([Id], [No])",
                SqlServerTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Create_emits_delete_and_update_rules()
        {
            var fk = Fk("FK_OrderLines_Orders", "dbo.OrderLines", "dbo.Orders", ForeignKeyRule.Cascade, ForeignKeyRule.SetNull, ("OrderId", "Id"));
            Assert.EndsWith("([Id]) ON DELETE CASCADE ON UPDATE SET NULL", SqlServerTableDdlBuilder.BuildCreateForeignKey(fk));

            fk.DeleteRule = ForeignKeyRule.SetDefault;
            fk.UpdateRule = ForeignKeyRule.NoAction;
            Assert.EndsWith("([Id]) ON DELETE SET DEFAULT", SqlServerTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Create_quotes_names_with_brackets()
        {
            var fk = Fk("FK_x", "sales.Order]Lines", "sales.Orders", columns: ("A]B", "Id"));

            Assert.Equal(
                "ALTER TABLE [sales].[Order]]Lines] ADD CONSTRAINT [FK_x] FOREIGN KEY ([A]]B]) REFERENCES [sales].[Orders] ([Id])",
                SqlServerTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Bare_or_bracketed_table_names_are_normalised()
        {
            var fk = Fk("FK_OrderLines_Orders", "OrderLines", "[dbo].[Orders]", columns: ("OrderId", "Id"));

            Assert.StartsWith("ALTER TABLE [dbo].[OrderLines] ADD CONSTRAINT", SqlServerTableDdlBuilder.BuildCreateForeignKey(fk));
            Assert.Contains("REFERENCES [dbo].[Orders] ([Id])", SqlServerTableDdlBuilder.BuildCreateForeignKey(fk));
        }

        [Fact]
        public void Restrict_is_rejected_on_sql_server()
        {
            var fk = Fk("FK_OrderLines_Orders", "dbo.OrderLines", "dbo.Orders", ForeignKeyRule.Restrict, columns: ("OrderId", "Id"));

            var error = Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildCreateForeignKey(fk));
            Assert.Contains("RESTRICT", error.Message);
        }

        [Fact]
        public void Drop_statement()
        {
            Assert.Equal(
                "ALTER TABLE [dbo].[OrderLines] DROP CONSTRAINT [FK_OrderLines_Orders]",
                SqlServerTableDdlBuilder.BuildDropForeignKey("dbo.OrderLines", "FK_OrderLines_Orders"));
        }

        [Fact]
        public void Changes_emit_drops_before_creates()
        {
            var changes = new TableRelationshipsChanges
            {
                Drop = new List<TableRelationshipDrop> { new TableRelationshipDrop { ForeignTableName = "dbo.OrderLines", Name = "FK_old" } },
                Create = new List<TableRelationshipInfo> { OrderLinesToOrders() },
            };

            var statements = SqlServerTableDdlBuilder.BuildRelationshipChanges(changes);

            Assert.Equal(2, statements.Count);
            Assert.Equal("ALTER TABLE [dbo].[OrderLines] DROP CONSTRAINT [FK_old]", statements[0]);
            Assert.StartsWith("ALTER TABLE [dbo].[OrderLines] ADD CONSTRAINT [FK_OrderLines_Orders]", statements[1]);
        }

        [Fact]
        public void Empty_changes_emit_nothing()
        {
            Assert.Empty(SqlServerTableDdlBuilder.BuildRelationshipChanges(new TableRelationshipsChanges()));
        }

        [Fact]
        public void Create_without_columns_is_rejected()
        {
            var changes = new TableRelationshipsChanges { Create = new List<TableRelationshipInfo> { Fk("FK_x", "dbo.A", "dbo.B") } };
            Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildRelationshipChanges(changes));
        }

        [Fact]
        public void Create_with_blank_primary_column_is_rejected()
        {
            var changes = new TableRelationshipsChanges { Create = new List<TableRelationshipInfo> { Fk("FK_x", "dbo.A", "dbo.B", columns: ("A", "")) } };
            Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildRelationshipChanges(changes));
        }

        [Fact]
        public void Create_with_duplicate_foreign_column_is_rejected()
        {
            var changes = new TableRelationshipsChanges
            {
                Create = new List<TableRelationshipInfo> { Fk("FK_x", "dbo.A", "dbo.B", columns: new[] { ("A", "Id"), ("a", "No") }) },
            };
            var error = Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildRelationshipChanges(changes));
            Assert.Contains("more than once", error.Message);
        }

        [Fact]
        public void Drop_without_name_is_rejected()
        {
            var changes = new TableRelationshipsChanges { Drop = new List<TableRelationshipDrop> { new TableRelationshipDrop { ForeignTableName = "dbo.A" } } };
            Assert.Throws<UiFriendlyException>(() => SqlServerTableDdlBuilder.BuildRelationshipChanges(changes));
        }

        [Fact]
        public void ParseRule_maps_catalog_descriptions()
        {
            Assert.Equal(ForeignKeyRule.Cascade, SqlServerTableDdlBuilder.ParseRule("CASCADE"));
            Assert.Equal(ForeignKeyRule.SetNull, SqlServerTableDdlBuilder.ParseRule("SET_NULL"));
            Assert.Equal(ForeignKeyRule.SetDefault, SqlServerTableDdlBuilder.ParseRule("set_default"));
            Assert.Equal(ForeignKeyRule.NoAction, SqlServerTableDdlBuilder.ParseRule("NO_ACTION"));
            Assert.Equal(ForeignKeyRule.NoAction, SqlServerTableDdlBuilder.ParseRule(null));
        }

        [Fact]
        public void SplitName_handles_quotes_and_missing_schema()
        {
            Assert.Equal(("dbo", "Orders"), TableRelationships.SplitName("Orders", "dbo"));
            Assert.Equal(("sales", "Orders"), TableRelationships.SplitName("[sales].[Orders]", "dbo"));
            Assert.Equal(("sales", "Orders"), TableRelationships.SplitName("\"sales\".\"Orders\"", "public"));
            Assert.Throws<UiFriendlyException>(() => TableRelationships.SplitName("", "dbo"));
        }
    }
}
