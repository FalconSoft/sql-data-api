using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Parsers;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class FilterParserTests
    {
        private FilterParser Parser
        {
            get
            {
                return new FilterParser();
            }
        }

        [Theory]
        [InlineData("C = U")]
        [InlineData("C = 'U'")]
        public void SimpleEqualOperation(string filterString)
        {
            var filterItems = Parser.Parse(filterString);
            var item = filterItems.First();
            Assert.Single(filterItems);
            Assert.Equal("C", item.FieldName);
            Assert.Equal(FilterOperation.Equal, item.Operation);
            Assert.Equal("U", item.Value);
        }

        [Fact]
        public void SimpleOperations()
        {
            Assert.Equal(FilterOperation.Equal, Parser.Parse("C = 0").First().Operation);
            Assert.Equal(FilterOperation.NotEqual, Parser.Parse("C != 0").First().Operation);
            Assert.Equal(FilterOperation.NotEqual, Parser.Parse("C <> 0").First().Operation);

            Assert.Equal(FilterOperation.GreaterThan, Parser.Parse("C > 0").First().Operation);
            Assert.Equal(FilterOperation.GreaterThanOrEqual, Parser.Parse("C >= 0").First().Operation);
            Assert.Equal(FilterOperation.LessThan, Parser.Parse("C < 0").First().Operation);
            Assert.Equal(FilterOperation.LessThanOrEqual, Parser.Parse("C <= 0").First().Operation);

            Assert.Equal(FilterOperation.Like, Parser.Parse("C like '%some%'").First().Operation);
            Assert.Equal(FilterOperation.Like, Parser.Parse("C LIKE '%some%'").First().Operation);

            Assert.Equal(FilterOperation.In, Parser.Parse("C in ('1', '2', '3')").First().Operation);
            Assert.Equal(FilterOperation.In, Parser.Parse("C IN ('1', '2', '3')").First().Operation);
            Assert.Equal("('1', '2', '3')", Parser.Parse("C in ('1', '2', '3')").First().Value);

            Assert.Equal(FilterOperation.IsNull, Parser.Parse("C is NULL").First().Operation);
            Assert.Equal(FilterOperation.IsNull, Parser.Parse("C is null").First().Operation);

            Assert.Equal(FilterOperation.IsNotNull, Parser.Parse("C is not null").First().Operation);
            Assert.Equal(FilterOperation.IsNotNull, Parser.Parse("C is NOT NULL").First().Operation);

            Assert.Equal(FilterOperation.NotIn, Parser.Parse("C not in (1, 3, 5)").First().Operation);
            Assert.Equal("(1, 3, 5)", Parser.Parse("C not in (1, 3, 5)").First().Value);

            Assert.Equal(FilterOperation.NotLike, Parser.Parse("C not like '%str%'").First().Operation);
            Assert.Equal("%str%", Parser.Parse("C not like '%str%'").First().Value);
            Assert.Equal("%str%", Parser.Parse("C not like %str%").First().Value);
        }

        [Fact]
        public void SimpleWithParams() 
        {
            Assert.Equal("UK", Parser.Parse("C = UK").First().Value);
            Assert.Equal("UK", Parser.Parse("C = 'UK'").First().Value);
            Assert.Equal("UK", Parser.Parse("C = @country", new Dictionary<string, object>{ { "Country" , "UK" } }).First().Value);
        }

        [Fact]
        public void MultiOperations()
        {
            var items = Parser.Parse("c = 5 AND a > 25");

            Assert.Equal(2, items.Count);
            Assert.Equal("a", items[1].FieldName);
            Assert.Equal(25d, items[1].Value);
        }

        [Fact]
        public void MultiOperations1()
        {
            var items = Parser.Parse("c = 5 AND a > 25 AND a is not null AND s like '%fff'");

            Assert.Equal(4, items.Count);
            Assert.Equal("a", items[1].FieldName);
            Assert.Equal(25d, items[1].Value);

            Assert.Equal("a", items[2].FieldName);
            Assert.Equal(FilterOperation.IsNotNull, items[2].Operation);

            Assert.Equal("s", items[3].FieldName);
            Assert.Equal(FilterOperation.Like, items[3].Operation);
            Assert.Equal("%fff", items[3].Value);
        }

        [Fact]
        public void MultiOperations2()
        {
            var items = Parser.Parse("c = 5 AND a > 25 AND a is not null AND s NOT like '%fff'");

            Assert.Equal(4, items.Count);
            Assert.Equal("a", items[1].FieldName);
            Assert.Equal(25d, items[1].Value);

            Assert.Equal("a", items[2].FieldName);
            Assert.Equal(FilterOperation.IsNotNull, items[2].Operation);

            Assert.Equal("s", items[3].FieldName);
            Assert.Equal(FilterOperation.NotLike, items[3].Operation);
            Assert.Equal("%fff", items[3].Value);
        }

        [Fact]
        public void MultiOperations3()
        {
            var items = Parser.Parse("c = 5 AND a > 25 AND a is not null AND s NOT like @slike",
                new Dictionary<string, object>() {
                    { "slike", "%value%" }
                });

            Assert.Equal(4, items.Count);
            Assert.Equal("a", items[1].FieldName);
            Assert.Equal(25d, items[1].Value);

            Assert.Equal("a", items[2].FieldName);
            Assert.Equal(FilterOperation.IsNotNull, items[2].Operation);

            Assert.Equal("s", items[3].FieldName);
            Assert.Equal(FilterOperation.NotLike, items[3].Operation);
            Assert.Equal("%value%", items[3].Value);
        }

        [Fact]
        public void FilterWithFilterExpression()
        {
            var items = Parser.Parse("concat(First, ', ' Last) = 'Doe, John'");
            Assert.Single(items);
            Assert.Equal("concat(First, ', ' Last)", items[0].FieldName);
            Assert.Equal("Doe, John", items[0].Value);
        }

        [Fact]
        public void FilterWithFilterExpressionIn()
        {
            var items = Parser.Parse("concat(First, ', ' Last) in ('Doe, John')");
            Assert.Single(items);
            Assert.Equal("concat(First, ', ' Last)", items[0].FieldName);
            Assert.Equal(FilterOperation.In, items[0].Operation);
            Assert.Equal("('Doe, John')", items[0].Value);
        }

        [Fact]
        public void FilterWithFilterExpressionIn2()
        {
            var items = Parser.Parse("concat(First, ', ' Last) in ('Doe, John', 'Doe2, John2')");
            Assert.Single(items);
            Assert.Equal("concat(First, ', ' Last)", items[0].FieldName);
            Assert.Equal(FilterOperation.In, items[0].Operation);
            Assert.Equal("('Doe, John', 'Doe2, John2')", items[0].Value);
        }


        [Fact]
        public void FilterWithFilterExpressionIn3()
        {
            var items = Parser.Parse("(First + ', ' + Last) = 'Doe, John'");
            Assert.Single(items);
            Assert.Equal("(First + ', ' + Last)", items[0].FieldName);
            Assert.Equal(FilterOperation.Equal, items[0].Operation);
            Assert.Equal("Doe, John", items[0].Value);
        }

        [Fact]
        public void FilterWithFilterExpressionIn4()
        {
            var items = Parser.Parse("First + ', ' + Last = 'Doe, John'");
            Assert.Single(items);
            Assert.Equal("First + ', ' + Last", items[0].FieldName);
            Assert.Equal(FilterOperation.Equal, items[0].Operation);
            Assert.Equal("Doe, John", items[0].Value);
        }

    }
}
