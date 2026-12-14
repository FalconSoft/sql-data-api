using FalconSoft.SqlData.Common;
using System;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class SplitterTests
    {
        [Theory]
        [InlineData("Country eq Ukraine")]
        [InlineData(" Country  eq  Ukraine ")]
        [InlineData(@" Country  
            eq  
            Ukraine 
        ")]
        public void SimpleSplit(string text)
        {
            var parts = Utils.SplitText(text, new[] { ' ' });

            Assert.NotNull(parts);
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("Ukraine", parts[2]);
        }

        [Fact]
        public void SplitWithQuotes()
        {
            var parts = Utils.SplitText("Country eq 'United Kingdom'", new[] { ' ' });
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("'United Kingdom'", parts[2]);
        }

        [Fact]
        public void SplitWithQuotesAndComma()
        {
            var parts = Utils.SplitText("F + ',' + L Name", new[] { ',' });
            Assert.Single(parts);
            Assert.Equal("F + ',' + L Name", parts[0]);
        }

        [Fact]
        public void SplitNonTrimmedText()
        {
            var parts = Utils.SplitText("Country eq ' United Kingdom '", new[] { ' ' });
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("' United Kingdom '", parts[2]);
        }

        [Fact]
        public void SplitQuoted()
        {
            var parts = Utils.SplitText("Country eq 'United '' ''Kingdom'", new[] { ' ' });
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("'United '' ''Kingdom'", parts[2]);
        }

        [Fact]
        public void SplitSingleQuote()
        {
            var parts = Utils.SplitText("Country eq 'United''s'", new[] { ' ' });
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("'United''s'", parts[2]);
        }

        [Fact]
        public void SplitSingleDoudleQuote()
        {
            var parts = Utils.SplitText("Country eq 'United''''s'", new[] { ' ' });
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("'United''''s'", parts[2]);
        }

        [Theory]
        [InlineData("Country eq ''")]
        [InlineData("Country eq '' ")]
        [InlineData(" Country eq '' ")]
        public void SplitQuotedEmptyText(string text)
        {
            var parts = Utils.SplitText(text, new[] { ' ' });
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("''", parts[2]);
        }

        [Fact]
        public void SplitWithOpenClosedBrackets()
        {
            var parts = Utils.SplitText("Country eq start(@p1, 'st')", new[] { ' ' }, new[] { "()" });
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("start(@p1, 'st')", parts[2]);
        }

        [Fact]
        public void SplitWithOpenClosedDoudbleBrackets()
        {
            var parts = Utils.SplitText("Country eq start(toLower(@p1), 'st')", new[] { ' ' }, new[] { "()" });
            Assert.Equal(3, parts.Count);
            Assert.Equal("Country", parts[0]);
            Assert.Equal("eq", parts[1]);
            Assert.Equal("start(toLower(@p1), 'st')", parts[2]);
        }

        [Fact]
        public void SplitWithOpenClosedDoudbleBrackets2()
        {
            var parts = Utils.SplitText("[FirstName] + ' ' + concat([LastName], [anotherfield], '%') 'Name'", new[] { ' ' }, new[] { "[]", "()" });
            Assert.Equal(6, parts.Count);
        }

        [Fact]
        public void SplitWithOpenClosedDoudbleBrackets3()
        {
            var parts = Utils.SplitText("[FirstName] + ' ' + concat([LastName], [anotherfield], '%') 'Name', [f2], f3,f4", new[] { ',' }, new[] { "[]", "()" });
            Assert.Equal(4, parts.Count);
        }

        [Fact]
        public void SplitWithOpenClosedDoudbleBrackets4()
        {
            var parts = Utils.SplitText("CustomerCountry + '0' + CustomerCity [CustomerLocation], Count(1) Count, round(sum(ShippingCost + UnitPrice), 0) TotalPrice",
                new[] { ',' }, new[] { "[]", "()" });
            Assert.Equal(3, parts.Count);
        }

        // CustomerCountry, Count(1) Count, round(sum(ShippingCost + UnitPrice), 0)
    }
}
