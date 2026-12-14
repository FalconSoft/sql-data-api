using System;
using System.Globalization;
using System.Text.Json;
using FalconSoft.SqlData.Common;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    /// <summary>
    /// Dates are wall-clock values on the wire: what a client sends is what is stored,
    /// independent of the server's time zone and culture.
    /// </summary>
    public class ClientDateTests
    {
        [Theory]
        [InlineData("2024-01-15T10:30:00")]
        [InlineData("2024-01-15T10:30:00.000")]
        [InlineData("2024-01-15T10:30:00.000Z")]
        [InlineData("2024-01-15 10:30:00")]
        [InlineData("2024-01-15T12:30:00+02:00")]
        public void ParsesTheWallClockValue(string text)
        {
            var value = Utils.ParseClientDate(text);

            Assert.Equal(new DateTime(2024, 1, 15, 10, 30, 0), value);
            Assert.Equal(DateTimeKind.Unspecified, value.Kind);
        }

        [Fact]
        public void DateOnly_IsMidnight()
        {
            Assert.Equal(new DateTime(2024, 7, 1), Utils.ParseClientDate("2024-07-01"));
        }

        [Fact]
        public void DoesNotDependOnTheCultureOfTheServer()
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("en-GB");
                Assert.Equal(new DateTime(2024, 3, 4), Utils.ParseClientDate("2024-03-04"));
                Assert.Equal(new DateTime(2024, 3, 4), Utils.ParseClientDate("03/04/2024"));
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }

        [Fact]
        public void TextThatIsNotADate_IsRefused()
        {
            Assert.False(Utils.TryParseClientDate("not a date", out _));
            Assert.Throws<FormatException>(() => Utils.ParseClientDate("not a date"));
        }

        [Fact]
        public void DtMarker_IsReadAsAWallClockDate()
        {
            using var json = JsonDocument.Parse("{\"d\":\"dt(2024-01-15T10:30:00.000Z)\"}");

            var value = Utils.JsonElementToObject(json.RootElement.GetProperty("d"));

            Assert.Equal(new DateTime(2024, 1, 15, 10, 30, 0), value);
        }
    }
}
