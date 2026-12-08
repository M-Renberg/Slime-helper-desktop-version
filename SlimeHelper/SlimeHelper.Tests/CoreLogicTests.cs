using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace SlimeHelper.Tests
{
    public class CoreLogicTests
    {
        [Theory]
        [InlineData("git push origin main")]
        [InlineData("git push --force")]
        [InlineData("rm -rf /")]
        [InlineData("Remove-Item -Recurse -Force C:\\Users")]
        [InlineData("Remove-Item -Recurse -Force \"C:\\Users\"")]
        [InlineData("Remove-Item C:\\Users -Recurse -Force")]
        [InlineData("ri 'C:\\Windows' -Recurse")]
        [InlineData("shutdown /s /t 0")]
        public void IsForbiddenShellCommand_BlocksDangerousCommands(string cmd)
        {
            bool blocked = SlimeToolManager.IsForbiddenShellCommand(cmd, out string reason);
            Assert.True(blocked, $"Expected '{cmd}' to be blocked.");
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }

        [Theory]
        [InlineData("git status")]
        [InlineData("dotnet test")]
        [InlineData("dotnet build SlimeHelper.csproj")]
        [InlineData("Get-ChildItem")]
        public void IsForbiddenShellCommand_AllowsSafeDeveloperCommands(string cmd)
        {
            bool blocked = SlimeToolManager.IsForbiddenShellCommand(cmd, out _);
            Assert.False(blocked, $"Expected '{cmd}' to be allowed.");
        }

        [Fact]
        public void SlimeMemory_SearchNodes_RanksRelevantNodesAndIncludesGraphNeighbors()
        {
            var mem = new SlimeMemory();
            mem.Nodes.Add(new MemoryNode
            {
                Key = "auth_dpapi",
                Category = MemoryCategory.Architecture,
                Content = "API keys are encrypted with Windows DPAPI CryptProtectData.",
                Tags = ["security", "dpapi"],
                Importance = 5,
                Relations = [new MemoryRelation { TargetKey = "settings_path", RelationType = "relates_to" }]
            });
            mem.Nodes.Add(new MemoryNode
            {
                Key = "settings_path",
                Category = MemoryCategory.Fact,
                Content = "Primary settings live in LocalAppData SlimeHelper folder.",
                Tags = ["settings"],
                Importance = 4
            });
            mem.Nodes.Add(new MemoryNode
            {
                Key = "coffee_pref",
                Category = MemoryCategory.UserPreference,
                Content = "User likes dark roast espresso in the morning.",
                Tags = ["coffee"],
                Importance = 2
            });

            var results = mem.SearchNodes("how are API keys encrypted with DPAPI?", limit: 3);

            Assert.NotEmpty(results);
            Assert.Equal("auth_dpapi", results[0].Key);
            Assert.Contains(results, n => n.Key == "settings_path");
        }

        [Fact]
        public void SlimeBrainManager_AddScheduledTask_ParsesNaturalAndCronSchedules()
        {
            string tempBrain = Path.Combine(Path.GetTempPath(), "SlimeBrainTests_" + Guid.NewGuid().ToString("N"));
            try
            {
                var brain = new SlimeBrainManager(brainRootOverride: tempBrain);

                var (okNatural, _, taskNatural) = brain.AddScheduledTask(
                    "weekdays 08:30",
                    "Morning Briefing",
                    "Check calendar and PRs",
                    "General");
                Assert.True(okNatural);
                Assert.NotNull(taskNatural);
                Assert.True(taskNatural!.NextRunAt > DateTimeOffset.Now.AddMinutes(-1));

                var (okCron, _, taskCron) = brain.AddScheduledTask(
                    "30 9 * * 1-5",
                    "Standup Prep",
                    "Summarize yesterday",
                    "General");
                Assert.True(okCron);
                Assert.NotNull(taskCron);

                var all = brain.GetScheduledTasks();
                Assert.Equal(2, all.Count);
            }
            finally
            {
                try { Directory.Delete(tempBrain, recursive: true); } catch { }
            }
        }
    }
}
