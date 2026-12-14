using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForSqlServer;
using FalconSoft.SqlData.Models;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class SqlServerTableDdlBuilderTests
    {
        private static FieldInfo Field(string name, string type, int? size = null, int? scale = null, bool nullable = true, bool identity = false, string newName = null) =>
            new FieldInfo { FieldName = name, NewFieldName = newName, DataType = type, Size = size, Scale = scale, IsNullable = nullable, IsIdentity = identity };

        private static DbObjectInfo Table(IEnumerable<FieldInfo> fields, params string[] keys) => new DbObjectInfo
        {
            SchemaName = "dbo",
            ObjectName = "Orders",
            ObjectType = DataObjectTypes.Table,
            Fields = fields.ToList(),
            PrimaryKeys = keys.Select(k => new PrimaryKeyInfo { Name = "PK_dbo_Orders", FieldName = k }).ToList(),
        };

        /// <summary>The table as the metadata reader returns it: Id identity PK, Amount decimal(10,2), Notes text, Name nvarchar(50).</summary>
        private static DbObjectInfo Existing() => Table(new[]
        {
            Field("Id", "int", nullable: false, identity: true),
            Field("Amount", "decimal", 10, 2),
            Field("Notes", "text"),
            Field("Name", "nvarchar", 50),
        }, "Id");

        private static IReadOnlyList<string> Alter(DbObjectInfo desired, string newName = "Orders") =>
            SqlServerTableDdlBuilder.BuildAlter("dbo", "Orders", newName, Existing(), desired);

        [Fact]
        public void NormalizeType_fills_defaults_and_max()
        {
            Assert.Equal("nvarchar(50)", SqlServerTableDdlBuilder.NormalizeType("nvarchar", 50, null));
            Assert.Equal("varchar(max)", SqlServerTableDdlBuilder.NormalizeType("varchar", -1, null));
            Assert.Equal("varchar(1)", SqlServerTableDdlBuilder.NormalizeType("varchar", null, null));
            Assert.Equal("decimal(18,0)", SqlServerTableDdlBuilder.NormalizeType("decimal", null, null));
            Assert.Equal("decimal(10,2)", SqlServerTableDdlBuilder.NormalizeType("Decimal", 10, 2));
            Assert.Equal("datetime2(7)", SqlServerTableDdlBuilder.NormalizeType("datetime2", null, null));
            Assert.Equal("datetime2(3)", SqlServerTableDdlBuilder.NormalizeType("datetime2", 3, null));
            Assert.Equal("int", SqlServerTableDdlBuilder.NormalizeType("int", 10, null));
            Assert.Equal("text", SqlServerTableDdlBuilder.NormalizeType("text", 2147483647, null));
        }

        [Fact]
        public void No_change_emits_nothing()
        {
            Assert.Empty(Alter(Existing()));
        }

        [Fact]
        public void Text_column_without_size_does_not_alter()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "Notes").Size = null;
            Assert.Empty(Alter(desired));
        }

        [Fact]
        public void Case_only_rename_is_emitted()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "Name").NewFieldName = "name";

            Assert.Equal(new[] { "EXEC sp_rename N'[dbo].[Orders].[Name]', N'name', N'COLUMN'" }, Alter(desired));
        }

        [Fact]
        public void Rename_and_type_change_use_the_old_name_for_alter()
        {
            var desired = Existing();
            var name = desired.Fields.Single(f => f.FieldName == "Name");
            name.NewFieldName = "FullName";
            name.DataType = "varchar";
            name.Size = 100;

            Assert.Equal(new[]
            {
                "ALTER TABLE [dbo].[Orders] ALTER COLUMN [Name] varchar(100) NULL",
                "EXEC sp_rename N'[dbo].[Orders].[Name]', N'FullName', N'COLUMN'",
            }, Alter(desired));
        }

        [Fact]
        public void Nullability_change_keeps_decimal_precision_and_scale()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "Amount").IsNullable = false;

            Assert.Equal(new[] { "ALTER TABLE [dbo].[Orders] ALTER COLUMN [Amount] decimal(10,2) NOT NULL" }, Alter(desired));
        }

        [Fact]
        public void Type_change_of_key_column_drops_and_recreates_the_key()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "Id").DataType = "bigint";

            Assert.Equal(new[]
            {
                "ALTER TABLE [dbo].[Orders] DROP CONSTRAINT [PK_dbo_Orders]",
                "ALTER TABLE [dbo].[Orders] ALTER COLUMN [Id] bigint NOT NULL",
                "ALTER TABLE [dbo].[Orders] ADD CONSTRAINT [PK_dbo_Orders] PRIMARY KEY ([Id])",
            }, Alter(desired));
        }

        [Fact]
        public void Moving_the_key_to_another_column_makes_it_not_null_first()
        {
            var desired = Existing();
            desired.PrimaryKeys = new List<PrimaryKeyInfo> { new PrimaryKeyInfo { FieldName = "Name" } };

            Assert.Equal(new[]
            {
                "ALTER TABLE [dbo].[Orders] DROP CONSTRAINT [PK_dbo_Orders]",
                "ALTER TABLE [dbo].[Orders] ALTER COLUMN [Name] nvarchar(50) NOT NULL",
                "ALTER TABLE [dbo].[Orders] ADD CONSTRAINT [PK_dbo_Orders] PRIMARY KEY ([Name])",
            }, Alter(desired));
        }

        [Fact]
        public void Removing_the_key_only_drops_it()
        {
            var desired = Existing();
            desired.PrimaryKeys = null;

            Assert.Equal(new[] { "ALTER TABLE [dbo].[Orders] DROP CONSTRAINT [PK_dbo_Orders]" }, Alter(desired));
        }

        [Fact]
        public void Adding_a_key_to_a_table_without_one()
        {
            var existing = Existing();
            existing.PrimaryKeys = null;
            var desired = Existing();

            var statements = SqlServerTableDdlBuilder.BuildAlter("dbo", "Orders", "Orders", existing, desired);

            Assert.Equal(new[] { "ALTER TABLE [dbo].[Orders] ADD CONSTRAINT [PK_dbo_Orders] PRIMARY KEY ([Id])" }, statements);
        }

        [Fact]
        public void Removing_identity_swaps_the_column_and_rebuilds_the_key()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "Id").IsIdentity = false;

            Assert.Equal(new[]
            {
                "ALTER TABLE [dbo].[Orders] DROP CONSTRAINT [PK_dbo_Orders]",
                "ALTER TABLE [dbo].[Orders] ADD [Id__tmp] int NULL",
                "UPDATE [dbo].[Orders] SET [Id__tmp] = [Id]",
                "ALTER TABLE [dbo].[Orders] ALTER COLUMN [Id__tmp] int NOT NULL",
                "ALTER TABLE [dbo].[Orders] DROP COLUMN [Id]",
                "EXEC sp_rename N'[dbo].[Orders].[Id__tmp]', N'Id', N'COLUMN'",
                "ALTER TABLE [dbo].[Orders] ADD CONSTRAINT [PK_dbo_Orders] PRIMARY KEY ([Id])",
            }, Alter(desired));
        }

        [Fact]
        public void Removing_identity_and_changing_type_uses_the_new_type_in_the_swap()
        {
            var desired = Existing();
            var id = desired.Fields.Single(f => f.FieldName == "Id");
            id.IsIdentity = false;
            id.DataType = "bigint";
            id.IsNullable = true;
            desired.PrimaryKeys = null;

            Assert.Equal(new[]
            {
                "ALTER TABLE [dbo].[Orders] DROP CONSTRAINT [PK_dbo_Orders]",
                "ALTER TABLE [dbo].[Orders] ADD [Id__tmp] bigint NULL",
                "UPDATE [dbo].[Orders] SET [Id__tmp] = [Id]",
                "ALTER TABLE [dbo].[Orders] DROP COLUMN [Id]",
                "EXEC sp_rename N'[dbo].[Orders].[Id__tmp]', N'Id', N'COLUMN'",
            }, Alter(desired));
        }

        [Fact]
        public void Adding_identity_to_an_existing_column_is_rejected()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "Amount").IsIdentity = true;
            desired.Fields.Single(f => f.FieldName == "Amount").DataType = "int";

            var error = Assert.Throws<UiFriendlyException>(() => Alter(desired));
            Assert.Contains("Amount", error.Message);
        }

        [Fact]
        public void New_identity_column_is_allowed_and_not_null()
        {
            var desired = Existing();
            desired.Fields.Add(Field("Seq", "bigint", identity: true, nullable: true));

            Assert.Equal(new[] { "ALTER TABLE [dbo].[Orders] ADD [Seq] bigint IDENTITY(1,1) NOT NULL" }, Alter(desired));
        }

        [Fact]
        public void Dropped_columns_and_added_columns()
        {
            var desired = Existing();
            desired.Fields.Remove(desired.Fields.Single(f => f.FieldName == "Notes"));
            desired.Fields.Add(Field("CreatedAt", "datetime2", 3, nullable: false));

            Assert.Equal(new[]
            {
                "ALTER TABLE [dbo].[Orders] DROP COLUMN [Notes]",
                "ALTER TABLE [dbo].[Orders] ADD [CreatedAt] datetime2(3) NOT NULL",
            }, Alter(desired));
        }

        [Fact]
        public void Dropping_a_key_column_drops_the_key_first()
        {
            var desired = Existing();
            desired.Fields.Remove(desired.Fields.Single(f => f.FieldName == "Id"));
            desired.PrimaryKeys = null;

            Assert.Equal(new[]
            {
                "ALTER TABLE [dbo].[Orders] DROP CONSTRAINT [PK_dbo_Orders]",
                "ALTER TABLE [dbo].[Orders] DROP COLUMN [Id]",
            }, Alter(desired));
        }

        [Fact]
        public void Renaming_the_table_renames_a_conventionally_named_key()
        {
            var desired = Existing();

            Assert.Equal(new[]
            {
                "EXEC sp_rename N'[dbo].[Orders]', N'Sales'",
                "EXEC sp_rename N'[dbo].[PK_dbo_Orders]', N'PK_dbo_Sales', N'OBJECT'",
            }, Alter(desired, newName: "Sales"));
        }

        [Fact]
        public void Renaming_the_table_leaves_a_custom_key_name_alone()
        {
            var existing = Existing();
            existing.PrimaryKeys[0].Name = "MyKey";
            var desired = Existing();

            var statements = SqlServerTableDdlBuilder.BuildAlter("dbo", "Orders", "Sales", existing, desired);

            Assert.Equal(new[] { "EXEC sp_rename N'[dbo].[Orders]', N'Sales'" }, statements);
        }

        [Fact]
        public void Rename_collision_is_rejected()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "Name").NewFieldName = "notes";

            Assert.Throws<UiFriendlyException>(() => Alter(desired));
        }

        [Fact]
        public void Key_on_unknown_column_is_rejected()
        {
            var desired = Existing();
            desired.PrimaryKeys = new List<PrimaryKeyInfo> { new PrimaryKeyInfo { FieldName = "Nope" } };

            Assert.Throws<UiFriendlyException>(() => Alter(desired));
        }

        [Fact]
        public void Create_quotes_names_and_forces_key_and_identity_not_null()
        {
            var sql = SqlServerTableDdlBuilder.BuildCreate("dbo", "Orders", Table(new[]
            {
                Field("Id", "int", identity: true),
                Field("Amount", "decimal", 10, 2),
                Field("Name", "nvarchar", -1, nullable: false),
            }, "Id"));

            Assert.Equal(
                "CREATE TABLE [dbo].[Orders]\n(\n" +
                "\t[Id] int IDENTITY(1,1) NOT NULL,\n" +
                "\t[Amount] decimal(10,2) NULL,\n" +
                "\t[Name] nvarchar(max) NOT NULL,\n" +
                "\tCONSTRAINT [PK_dbo_Orders] PRIMARY KEY ([Id])\n)", sql);
        }

        [Fact]
        public void Create_with_nonclustered_key_leaves_room_for_a_clustered_index()
        {
            var table = Table(new[] { Field("Id", "int") }, "Id");
            table.PrimaryKeys[0].IndexType = "NonClustered";

            var sql = SqlServerTableDdlBuilder.BuildCreate("dbo", "Orders", table);

            Assert.Contains("CONSTRAINT [PK_dbo_Orders] PRIMARY KEY NONCLUSTERED ([Id])", sql);
        }

        [Fact]
        public void Create_without_keys_does_not_fail()
        {
            var table = Table(new[] { Field("Name", "nvarchar", 50) });
            table.PrimaryKeys = null;

            var sql = SqlServerTableDdlBuilder.BuildCreate("dbo", "Orders", table);

            Assert.DoesNotContain("PRIMARY KEY", sql);
        }
    }
}
