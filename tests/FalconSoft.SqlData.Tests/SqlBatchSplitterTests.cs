using FalconSoft.SqlData.Parsers;
using Xunit;

namespace FalconSoft.SqlData.Tests
{
    public class SqlBatchSplitterTests
    {
        [Fact]
        public void NoGo_IsSingleBatch()
        {
            var batches = SqlBatchSplitter.Split("SELECT 1\nSELECT 2");

            Assert.Single(batches);
            Assert.Equal("SELECT 1\nSELECT 2", batches[0].Sql);
            Assert.Equal(1, batches[0].StartLine);
            Assert.Equal(2, batches[0].EndLine);
            Assert.Equal(1, batches[0].RepeatCount);
        }

        [Fact]
        public void Go_SplitsAndKeepsLineNumbers()
        {
            var batches = SqlBatchSplitter.Split("SELECT 1\nGO\n\nSELECT 2\nSELECT 3");

            Assert.Equal(2, batches.Count);
            Assert.Equal("SELECT 1", batches[0].Sql);
            Assert.Equal(1, batches[0].StartLine);
            Assert.Equal(1, batches[0].EndLine);
            // Leading blank line stays in the batch so server line numbers map back to the script.
            Assert.Equal("\nSELECT 2\nSELECT 3", batches[1].Sql);
            Assert.Equal(3, batches[1].StartLine);
            Assert.Equal(5, batches[1].EndLine);
        }

        [Theory]
        [InlineData("go")]
        [InlineData("  Go  ")]
        [InlineData("GO -- next batch")]
        [InlineData("GO\t")]
        public void Go_IsCaseInsensitiveAndAllowsComment(string separator)
        {
            var batches = SqlBatchSplitter.Split($"SELECT 1\n{separator}\nSELECT 2");

            Assert.Equal(2, batches.Count);
            Assert.Equal(1, batches[0].RepeatCount);
        }

        [Fact]
        public void GoWithCount_SetsRepeatCount()
        {
            var batches = SqlBatchSplitter.Split("SELECT 1\nGO 3\nSELECT 2\nGO 0");

            Assert.Equal(2, batches.Count);
            Assert.Equal(3, batches[0].RepeatCount);
            Assert.Equal(1, batches[1].RepeatCount);
        }

        [Fact]
        public void Go_InsideBlockComment_IsIgnored()
        {
            var batches = SqlBatchSplitter.Split("SELECT 1 /* start\nGO\nend */\nGO\nSELECT 2");

            Assert.Equal(2, batches.Count);
            Assert.Equal("SELECT 1 /* start\nGO\nend */", batches[0].Sql);
            Assert.Equal("SELECT 2", batches[1].Sql);
            Assert.Equal(5, batches[1].StartLine);
        }

        [Fact]
        public void BlockComment_OpenedAndClosedOnOneLine_DoesNotHideGo()
        {
            var batches = SqlBatchSplitter.Split("SELECT 1 /* a */\nGO\nSELECT 2");

            Assert.Equal(2, batches.Count);
        }

        [Fact]
        public void CommentStart_InsideStringOrLineComment_IsIgnored()
        {
            var quote = (char)39;
            var batches = SqlBatchSplitter.Split($"SELECT {quote}/*{quote} -- /*\nGO\nSELECT 2");

            Assert.Equal(2, batches.Count);
        }

        [Fact]
        public void WindowsLineEndings_AreHandled()
        {
            var batches = SqlBatchSplitter.Split("SELECT 1\r\nGO\r\nSELECT 2\r\n");

            Assert.Equal(2, batches.Count);
            Assert.Equal("SELECT 1", batches[0].Sql);
            Assert.Equal("SELECT 2", batches[1].Sql.Trim());
            Assert.Equal(3, batches[1].StartLine);
        }

        [Theory]
        [InlineData("SELECT 1\nGO")]
        [InlineData("SELECT 1\nGO\n\n  \n")]
        [InlineData("\nGO\nSELECT 1")]
        public void EmptyBatches_AreDropped(string script)
        {
            var batches = SqlBatchSplitter.Split(script);

            Assert.Single(batches);
            Assert.Equal("SELECT 1", batches[0].Sql.Trim());
        }

        [Theory]
        [InlineData("GOTO label")]
        [InlineData("SELECT 1 GO")]
        [InlineData("-- GO")]
        [InlineData("GO;")]
        public void NotAGoLine_DoesNotSplit(string line)
        {
            var batches = SqlBatchSplitter.Split($"SELECT 1\n{line}\nSELECT 2");

            Assert.Single(batches);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   \n  ")]
        public void EmptyScript_HasNoBatches(string? script)
        {
            Assert.Empty(SqlBatchSplitter.Split(script));
        }
    }
}
