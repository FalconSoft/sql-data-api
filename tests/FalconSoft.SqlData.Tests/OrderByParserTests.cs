using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Parsers;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class OrderByParserTests
    {
        private OrderByParser Parser
        {
            get
            {
                return new OrderByParser();
            }
        }

        [Fact]
        public void SimpleOperations()
        {
            Assert.True(Parser.Parse("C").Count == 1);
            Assert.True(Parser.Parse("C").First().FieldName == "C");
            Assert.True(Parser.Parse("C").First().Direction ==  SortDirection.ASC);
            Assert.True(Parser.Parse("C desc").First().Direction == SortDirection.DESC);
        }

        [Theory]
        [InlineData("C asc, b desc")]
        [InlineData("C, b desc")]
        public void MulticolumnOperations(string value)
        {
            var items = Parser.Parse(value);

            Assert.Equal(2, items.Count);

            Assert.Equal("C", items[0].FieldName);
            Assert.Equal(SortDirection.ASC, items[0].Direction);

            Assert.Equal("b", items[1].FieldName);
            Assert.Equal(SortDirection.DESC, items[1].Direction);
        }

    }
}
