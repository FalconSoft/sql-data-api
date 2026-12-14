using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForPostgreSql;
using FalconSoft.SqlData.Models;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class PostgreSqlTableDdlBuilderTests
    {
        private static FieldInfo Field(string name, string type, int? size = null, int? scale = null, bool nullable = true, bool identity = false, string newName = null) =>
            new FieldInfo { FieldName = name, NewFieldName = newName, DataType = type, Size = size, Scale = scale, IsNullable = nullable, IsIdentity = identity };

        private static DbObjectInfo Table(IEnumerable<FieldInfo> fields, params string[] keys) => new DbObjectInfo
        {
            SchemaName = "public",
            ObjectName = "orders",
            ObjectType = DataObjectTypes.Table,
            Fields = fields.ToList(),
            PrimaryKeys = keys.Select(k => new PrimaryKeyInfo { Name = "pk_public_orders", FieldName = k }).ToList(),
        };

        /// <summary>The table as the metadata reader returns it (udt names): id identity PK, amount numeric(10,2), notes text, name varchar(50).</summary>
        private static DbObjectInfo Existing() => Table(new[]
        {
            Field("id", "int4", nullable: false, identity: true),
            Field("amount", "numeric", 10, 2),
            Field("notes", "text"),
            Field("name", "varchar", 50),
        }, "id");

        private static IReadOnlyList<string> Alter(DbObjectInfo desired, string newName = "orders") =>
            PostgreSqlTableDdlBuilder.BuildAlter("public", "orders", newName, Existing(), desired);

        [Fact]
        public void NormalizeType_maps_aliases_and_folds_defaults()
        {
            Assert.Equal("int4", PostgreSqlTableDdlBuilder.NormalizeType("integer", 32, null));
            Assert.Equal("int8", PostgreSqlTableDdlBuilder.NormalizeType("bigint", null, null));
            Assert.Equal("varchar", PostgreSqlTableDdlBuilder.NormalizeType("character varying", null, null));
            Assert.Equal("varchar(50)", PostgreSqlTableDdlBuilder.NormalizeType("varchar", 50, null));
            Assert.Equal("numeric", PostgreSqlTableDdlBuilder.NormalizeType("decimal", null, null));
            Assert.Equal("numeric(10,2)", PostgreSqlTableDdlBuilder.NormalizeType("numeric", 10, 2));
            Assert.Equal("numeric(10,0)", PostgreSqlTableDdlBuilder.NormalizeType("numeric", 10, null));
            Assert.Equal("timestamp", PostgreSqlTableDdlBuilder.NormalizeType("timestamp without time zone", 6, null));
            Assert.Equal("timestamptz(3)", PostgreSqlTableDdlBuilder.NormalizeType("timestamptz", 3, null));
        }

        [Fact]
        public void No_change_emits_nothing()
        {
            Assert.Empty(Alter(Existing()));
        }

        [Fact]
        public void Alias_in_payload_does_not_count_as_a_change()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "id").DataType = "integer";
            desired.Fields.Single(f => f.FieldName == "amount").DataType = "decimal";

            Assert.Empty(Alter(desired));
        }

        [Fact]
        public void Case_only_rename_is_emitted()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "name").NewFieldName = "Name";

            Assert.Equal(new[] { "ALTER TABLE \"public\".\"orders\" RENAME COLUMN \"name\" TO \"Name\"" }, Alter(desired));
        }

        [Fact]
        public void Base_type_change_casts_and_size_only_change_does_not()
        {
            var desired = Existing();
            var name = desired.Fields.Single(f => f.FieldName == "name");
            name.Size = 20;
            var notes = desired.Fields.Single(f => f.FieldName == "notes");
            notes.DataType = "varchar";
            notes.Size = 200;

            Assert.Equal(new[]
            {
                "ALTER TABLE \"public\".\"orders\" ALTER COLUMN \"notes\" TYPE varchar(200) USING CAST(\"notes\" AS varchar(200))",
                "ALTER TABLE \"public\".\"orders\" ALTER COLUMN \"name\" TYPE varchar(20)",
            }, Alter(desired));
        }

        [Fact]
        public void Nullability_change_keeps_numeric_precision_and_is_one_statement_with_a_type_change()
        {
            var desired = Existing();
            var amount = desired.Fields.Single(f => f.FieldName == "amount");
            amount.IsNullable = false;
            amount.Size = 12;

            Assert.Equal(new[]
            {
                "ALTER TABLE \"public\".\"orders\" ALTER COLUMN \"amount\" TYPE numeric(12,2), ALTER COLUMN \"amount\" SET NOT NULL",
            }, Alter(desired));
        }

        [Fact]
        public void Type_change_of_key_column_drops_and_recreates_the_key()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "id").DataType = "int8";

            Assert.Equal(new[]
            {
                "ALTER TABLE \"public\".\"orders\" DROP CONSTRAINT \"pk_public_orders\"",
                "ALTER TABLE \"public\".\"orders\" ALTER COLUMN \"id\" TYPE int8 USING CAST(\"id\" AS int8)",
                "ALTER TABLE \"public\".\"orders\" ADD CONSTRAINT \"pk_public_orders\" PRIMARY KEY (\"id\")",
            }, Alter(desired));
        }

        [Fact]
        public void Moving_the_key_makes_the_new_column_not_null_first()
        {
            var desired = Existing();
            desired.PrimaryKeys = new List<PrimaryKeyInfo> { new PrimaryKeyInfo { FieldName = "name" } };

            Assert.Equal(new[]
            {
                "ALTER TABLE \"public\".\"orders\" DROP CONSTRAINT \"pk_public_orders\"",
                "ALTER TABLE \"public\".\"orders\" ALTER COLUMN \"name\" SET NOT NULL",
                "ALTER TABLE \"public\".\"orders\" ADD CONSTRAINT \"pk_public_orders\" PRIMARY KEY (\"name\")",
            }, Alter(desired));
        }

        [Fact]
        public void Removing_identity_is_in_place()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "id").IsIdentity = false;

            Assert.Equal(new[]
            {
                "ALTER TABLE \"public\".\"orders\" DROP CONSTRAINT \"pk_public_orders\"",
                "ALTER TABLE \"public\".\"orders\" ALTER COLUMN \"id\" DROP IDENTITY IF EXISTS",
                "ALTER TABLE \"public\".\"orders\" ADD CONSTRAINT \"pk_public_orders\" PRIMARY KEY (\"id\")",
            }, Alter(desired));
        }

        [Fact]
        public void Adding_identity_sets_not_null_first_and_continues_the_sequence()
        {
            var desired = Existing();
            desired.Fields.Add(Field("seq", "int4"));
            var existing = Existing();
            existing.Fields.Add(Field("seq", "int4"));
            desired.Fields.Single(f => f.FieldName == "seq").IsIdentity = true;

            var statements = PostgreSqlTableDdlBuilder.BuildAlter("public", "orders", "orders", existing, desired);

            Assert.Equal(new[]
            {
                "ALTER TABLE \"public\".\"orders\" ALTER COLUMN \"seq\" SET NOT NULL",
                "ALTER TABLE \"public\".\"orders\" ALTER COLUMN \"seq\" ADD GENERATED ALWAYS AS IDENTITY",
                "SELECT setval(pg_get_serial_sequence('\"public\".\"orders\"', 'seq'), COALESCE((SELECT MAX(\"seq\") FROM \"public\".\"orders\"), 0) + 1, false)",
            }, statements);
        }

        [Fact]
        public void Identity_on_non_integer_type_is_rejected()
        {
            var desired = Existing();
            desired.Fields.Single(f => f.FieldName == "amount").IsIdentity = true;

            Assert.Throws<UiFriendlyException>(() => Alter(desired));
        }

        [Fact]
        public void Renaming_the_table_renames_a_conventionally_named_key()
        {
            Assert.Equal(new[]
            {
                "ALTER TABLE \"public\".\"orders\" RENAME TO \"sales\"",
                "ALTER TABLE \"public\".\"sales\" RENAME CONSTRAINT \"pk_public_orders\" TO \"pk_public_sales\"",
            }, Alter(Existing(), newName: "sales"));
        }

        [Fact]
        public void Dropped_and_added_columns()
        {
            var desired = Existing();
            desired.Fields.Remove(desired.Fields.Single(f => f.FieldName == "notes"));
            desired.Fields.Add(Field("created_at", "timestamptz", nullable: false));

            Assert.Equal(new[]
            {
                "ALTER TABLE \"public\".\"orders\" DROP COLUMN \"notes\"",
                "ALTER TABLE \"public\".\"orders\" ADD COLUMN \"created_at\" timestamptz NOT NULL",
            }, Alter(desired));
        }

        [Fact]
        public void Create_quotes_names_and_forces_key_and_identity_not_null()
        {
            var sql = PostgreSqlTableDdlBuilder.BuildCreate("public", "Orders", Table(new[]
            {
                Field("id", "integer", identity: true),
                Field("amount", "numeric", 10, 2),
                Field("name", "varchar", 50, nullable: false),
            }, "id"));

            Assert.Equal(
                "CREATE TABLE \"public\".\"Orders\"\n(\n" +
                "\t\"id\" int4 GENERATED ALWAYS AS IDENTITY NOT NULL,\n" +
                "\t\"amount\" numeric(10,2) NULL,\n" +
                "\t\"name\" varchar(50) NOT NULL,\n" +
                "\tCONSTRAINT \"pk_public_orders\" PRIMARY KEY (\"id\")\n)", sql);
        }
    }
}
