using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForSqlServer;
using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text.Json;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    /// <summary>
    /// The values of a save on their way to the database: nothing is rounded or wrapped, and the result is the
    /// same whatever the culture of the server.
    /// </summary>
    public class SaveConversionTests
    {
        private sealed class Provider : SqlServerDataProvider
        {
            public Provider() : base("") { }

            public object Convert(object value, string dataType)
            {
                return ConvertValue(value, new FieldInfo { FieldName = "F", DataType = dataType });
            }

            public Type ClrType(string dataType) => DbTypeToClrType(dataType);

            public DataTable ToTable(AppendDataDto data, DbObjectInfo table) => DtoTableToTable("dbo.T", data, table);
        }

        private static readonly Provider Sql = new Provider();

        private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

        /// <summary>Runs the action as a server of that culture would.</summary>
        private static void InCulture(string name, Action action)
        {
            var before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo(name);
            try
            {
                action();
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        [Fact]
        public void AFloatColumnKeepsTheDigitsOfADouble()
        {
            // a C# float, the type used before, would give 0.10000000149011612 and 123456792
            Assert.Equal(0.1d, Sql.Convert(Json("0.1"), "float"));
            Assert.Equal(123456789.123456789d, Sql.Convert(Json("123456789.123456789"), "float"));
            Assert.Equal(1.5e300d, Sql.Convert(Json("1.5e300"), "float"));
            Assert.Equal(typeof(double), Sql.ClrType("float"));
        }

        [Fact]
        public void APostgreSqlFloat4StaysAFloat()
        {
            Assert.Equal(0.1f, Sql.Convert(Json("0.1"), "float4"));
        }

        [Theory]
        [InlineData("decimal")]
        [InlineData("numeric")]
        public void ADecimalColumnIsExact(string dataType)
        {
            Assert.Equal(12.5m, Sql.Convert(Json("12.50"), dataType));
            Assert.Equal(0.1m, Sql.Convert(Json("0.1"), dataType));
            Assert.Equal(0.0000001m, Sql.Convert(Json("1e-7"), dataType));
            Assert.Equal(-3m, Sql.Convert(Json("-3"), dataType));

            // more digits than a double holds, as a JSON number and as the text the import sends
            Assert.Equal(12345678901234567.1234567890m, Sql.Convert(Json("12345678901234567.1234567890"), dataType));
            Assert.Equal(12345678901234567.1234567890m, Sql.Convert(Json("\"12345678901234567.1234567890\""), dataType));

            Assert.Equal(typeof(decimal), Sql.ClrType(dataType));
            Assert.Throws<UiFriendlyException>(() => Sql.Convert(Json("\"abc\""), dataType));
        }

        [Fact]
        public void ASmallintColumnTakesItsWholeRange()
        {
            Assert.Equal(-300, Sql.Convert(Json("-300"), "smallint"));
            Assert.Equal(32767, Sql.Convert(Json("32767"), "smallint"));
            Assert.Equal(typeof(int), Sql.ClrType("smallint"));

            Assert.Throws<UiFriendlyException>(() => Sql.Convert(Json("40000"), "smallint"));
            Assert.Throws<UiFriendlyException>(() => Sql.Convert(Json("256"), "tinyint"));
            Assert.Throws<UiFriendlyException>(() => Sql.Convert(Json("-1"), "tinyint"));
        }

        [Fact]
        public void AnIntegerColumnTakesWholeNumbersOnly()
        {
            Assert.Equal(12, Sql.Convert(Json("12"), "int"));
            Assert.Equal(12, Sql.Convert(Json("12.0"), "int"));
            Assert.Equal(12, Sql.Convert(Json("\" 12 \""), "int"));
            Assert.Equal(1200, Sql.Convert(Json("1.2e3"), "int"));
            Assert.Equal(7, Sql.Convert(7, "int"));

            Assert.Throws<UiFriendlyException>(() => Sql.Convert(Json("12.5"), "int"));
            Assert.Throws<UiFriendlyException>(() => Sql.Convert(Json("3000000000"), "int"));
            Assert.Throws<UiFriendlyException>(() => Sql.Convert(Json("\"x\""), "int"));
        }

        [Theory]
        [InlineData("bigint")]
        [InlineData("int8")]
        public void ABigintColumnIsA64BitInteger(string dataType)
        {
            Assert.Equal(9007199254740993L, Sql.Convert(Json("9007199254740993"), dataType));
            Assert.Equal(3000000000L, Sql.Convert(Json("\"3000000000\""), dataType));
            Assert.Throws<UiFriendlyException>(() => Sql.Convert(Json("99999999999999999999"), dataType));
        }

        [Theory]
        [InlineData("de-DE")]       // decimal comma
        [InlineData("fi-FI")]       // decimal comma, and a dot between hours and minutes
        [InlineData("tr-TR")]       // "INT".ToLower() is not "int"
        public void TheCultureOfTheServerChangesNothing(string culture)
        {
            InCulture(culture, () =>
            {
                Assert.Equal(1.5m, Sql.Convert(Json("\"1.5\""), "decimal"));
                Assert.Equal(1.5m, Sql.Convert(1.5d, "numeric"));
                Assert.Equal(1.5d, Sql.Convert(Json("\"1.5\""), "float"));
                Assert.Equal(1.5d, Sql.Convert(1.5m, "float"));
                Assert.Equal(5, Sql.Convert(Json("5"), "INT"));
                Assert.Equal("2026-03-04T10:20:30", Sql.Convert(Json("\"2026-03-04T10:20:30\""), "datetime"));
                Assert.Equal("2026-03-04T10:20:30", Sql.Convert(new DateTime(2026, 3, 4, 10, 20, 30), "datetime"));
                // month first, as the invariant culture reads it, on every server
                Assert.Equal("2026-03-04T00:00:00", Sql.Convert(Json("\"03/04/2026\""), "date"));
            });
        }

        [Fact]
        public void TheTempTableOfASaveKeepsDecimalsExact()
        {
            Assert.Equal("decimal(38, 18)", typeof(decimal).ToSqlType());
            Assert.Equal("decimal(38, 18)", typeof(decimal).ToSybaseType());
            Assert.Equal("numeric", typeof(decimal).ToPostreSqlType());
            Assert.Equal("float", typeof(double).ToSqlType());

            // every digit the column holds, and as many more decimals as fit
            Assert.Equal("decimal(38, 18)", SqlHelper.ToDecimalSqlType(18, 4));
            Assert.Equal("decimal(38, 10)", SqlHelper.ToDecimalSqlType(38, 10));
            Assert.Equal("decimal(38, 0)", SqlHelper.ToDecimalSqlType(38, 0));
            Assert.Equal("decimal(38, 20)", SqlHelper.ToDecimalSqlType(28, 20));
            Assert.Equal("decimal(38, 18)", SqlHelper.ToDecimalSqlType(null, null));
        }

        [Fact]
        public void BuildsTheRowsOfASaveWithoutLosingAnything()
        {
            var table = new DbObjectInfo
            {
                SchemaName = "dbo",
                ObjectName = "T",
                Fields = new List<FieldInfo>
                {
                    new FieldInfo { FieldName = "Small", DataType = "smallint" },
                    new FieldInfo { FieldName = "Price", DataType = "numeric", Size = 38, Scale = 10 },
                    new FieldInfo { FieldName = "Ratio", DataType = "float" },
                }
            };
            var data = new AppendDataDto
            {
                TableData = new Table
                {
                    FieldNames = new[] { "Small", "Price", "Ratio" },
                    Rows = new List<object[]>
                    {
                        new object[] { Json("-300"), Json("12345678901234567.1234567890"), Json("0.1") },
                        new object[] { Json("null"), null, Json("null") },
                    }
                }
            };

            var rows = Sql.ToTable(data, table);

            Assert.Equal(typeof(int), rows.Columns["Small"].DataType);
            Assert.Equal(typeof(decimal), rows.Columns["Price"].DataType);
            Assert.Equal("decimal(38, 10)", rows.Columns["Price"].ExtendedProperties[SqlHelper.TempColumnTypeProperty]);
            Assert.Null(rows.Columns["Ratio"].ExtendedProperties[SqlHelper.TempColumnTypeProperty]);

            Assert.Equal(-300, rows.Rows[0]["Small"]);
            Assert.Equal(12345678901234567.1234567890m, rows.Rows[0]["Price"]);
            Assert.Equal(0.1d, rows.Rows[0]["Ratio"]);
            Assert.Equal(DBNull.Value, rows.Rows[1]["Small"]);
            Assert.Equal(DBNull.Value, rows.Rows[1]["Price"]);
        }
    }
}
