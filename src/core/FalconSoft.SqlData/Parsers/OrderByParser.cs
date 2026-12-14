using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("FalconSoft.SqlData.Tests")]
namespace FalconSoft.SqlData.Parsers
{
    internal class OrderByParser
    {
        public IList<SortItem> Parse(string orderByString) 
        {
            var items = new List<SortItem>();

            if (string.IsNullOrWhiteSpace(orderByString)) 
            {
                return items;
            }

            var strItems = Utils.SplitText(orderByString, new[] { ',' });

            foreach (var strItem in strItems) 
            {
                var tokens = Utils.SplitText(strItem, new[] { ' ' }, new[] { "[]" });
                if (tokens.Count == 0)
                {
                    continue;
                }

                if (tokens.Count > 2)
                {
                    throw new FormatException($"Incorrect sort item '{strItem.Trim()}'. Expected: column [asc|desc]");
                }

                var item = new SortItem
                {
                    // The name is checked and quoted where the query is built
                    FieldName = tokens[0],
                    Direction = tokens.Count > 1 ? ToDirection(tokens[1]) : SortDirection.ASC
                };

                items.Add(item);
            }

            return items;
        }

        /// <summary>Only the two words: <c>Enum.Parse</c> would also take a number.</summary>
        private static SortDirection ToDirection(string text)
        {
            if (string.Equals(text, "asc", StringComparison.OrdinalIgnoreCase))
            {
                return SortDirection.ASC;
            }

            if (string.Equals(text, "desc", StringComparison.OrdinalIgnoreCase))
            {
                return SortDirection.DESC;
            }

            throw new FormatException($"Incorrect sort direction '{text}'. Expected: asc or desc");
        }
    }
}
