using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class LivingMemoryInspectorTests
    {
        [Fact]
        public void UpsertListFilterAndDelete_WorksForNodesAndFacts()
        {
            var mem = new SlimeMemory();
            mem.Facts.Add("Prefers dark theme in VS Code");

            var (okAdd, _) = LivingMemoryInspector.UpsertEntry(
                mem,
                "fav_game",
                MemoryCategory.UserPreference,
                "Plays Elden Ring on weekends",
                "gaming, weekend",
                importance: 4);
            Assert.True(okAdd);

            // Both node and fact appear
            var all = LivingMemoryInspector.ListEntries(mem);
            Assert.Equal(2, all.Count);

            // Filter by tag or content
            var gaming = LivingMemoryInspector.ListEntries(mem, "gaming");
            Assert.Single(gaming);
            Assert.Equal("fav_game", gaming[0].Key);

            // Update existing node in place
            var (okUpd, _) = LivingMemoryInspector.UpsertEntry(
                mem,
                "fav_game",
                MemoryCategory.UserPreference,
                "Plays Elden Ring and Factorio",
                "gaming",
                importance: 5);
            Assert.True(okUpd);
            Assert.Single(mem.Nodes);
            Assert.Equal(5, mem.Nodes[0].Importance);

            // Edit existing plain fact
            var (okFactEdit, _) = LivingMemoryInspector.UpsertEntry(
                mem,
                "",
                MemoryCategory.Fact,
                "Prefers dark theme everywhere",
                "",
                3,
                previousFactText: "Prefers dark theme in VS Code");
            Assert.True(okFactEdit);
            Assert.Single(mem.Facts);
            Assert.Equal("Prefers dark theme everywhere", mem.Facts[0]);

            // Delete by key
            var (okDel, _) = LivingMemoryInspector.DeleteByKeyOrText(mem, "fav_game");
            Assert.True(okDel);
            Assert.Empty(mem.Nodes);

            // BuildChatSummary includes remaining fact
            string summary = LivingMemoryInspector.BuildChatSummary(mem);
            Assert.Contains("Prefers dark theme everywhere", summary);
        }
    }
}
