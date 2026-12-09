using System.Linq;
using Xunit;

namespace SlimeHelper.Tests
{
    public class LineDiffEngineTests
    {
        [Fact]
        public void ComputeDiff_IdenticalText_ReturnsNoChanges()
        {
            const string code = "line 1\nline 2\nline 3";
            var diff = LineDiffEngine.ComputeDiff("Test.cs", code, code);

            Assert.False(diff.HasChanges);
            Assert.Equal(0, diff.AddedCount);
            Assert.Equal(0, diff.RemovedCount);
            Assert.Empty(diff.Lines);
        }

        [Fact]
        public void ComputeDiff_DetectsAddedRemovedAndContextLinesWithAccurateLineNumbers()
        {
            const string oldCode = "a\nb\nc\nd\ne\nf\ng\nh";
            const string newCode = "a\nb\nc\nD_MODIFIED\ne\nf\ng\nh\ni_added";

            var diff = LineDiffEngine.ComputeDiff("Sample.cs", oldCode, newCode, contextLines: 1);

            Assert.True(diff.HasChanges);
            Assert.Equal(2, diff.AddedCount);
            Assert.Equal(1, diff.RemovedCount);
            Assert.Equal("+2 / -1", diff.SummaryBadge);

            var removed = diff.Lines.Single(l => l.Kind == DiffLineKind.Removed);
            Assert.Equal("d", removed.Text);
            Assert.Equal(4, removed.OldLineNumber);
            Assert.Null(removed.NewLineNumber);

            var addedMod = diff.Lines.First(l => l.Kind == DiffLineKind.Added);
            Assert.Equal("D_MODIFIED", addedMod.Text);
            Assert.Null(addedMod.OldLineNumber);
            Assert.Equal(4, addedMod.NewLineNumber);

            Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.HunkSeparator);

            string plain = LineDiffEngine.FormatPlainDiff(diff);
            Assert.Contains("- d", plain);
            Assert.Contains("+ D_MODIFIED", plain);
            Assert.Contains("+ i_added", plain);
        }

        [Fact]
        public void ComputeDiff_NewFileCreation_MarksAllLinesAdded()
        {
            var diff = LineDiffEngine.ComputeDiff("NewFile.cs", "", "using System;\nclass Foo {}");

            Assert.True(diff.HasChanges);
            Assert.Equal(2, diff.AddedCount);
            Assert.Equal(0, diff.RemovedCount);
        }
    }
}
