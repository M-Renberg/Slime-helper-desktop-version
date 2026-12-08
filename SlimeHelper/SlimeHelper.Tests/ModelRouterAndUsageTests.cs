using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace SlimeHelper.Tests
{
    public class ModelRouterAndUsageTests
    {
        [Fact]
        public void DecideTier_RoutesCorrectlyByIntentAndOverrides()
        {
            Assert.Equal(ModelTier.Fast, ModelRouterService.DecideTier("Hi Slime, remind me at 15:00").Tier);
            Assert.Equal(ModelTier.Fast, ModelRouterService.DecideTier("complex refactor", isBackgroundMaintenance: true).Tier);
            Assert.Equal(ModelTier.Smart, ModelRouterService.DecideTier("describe this", hasImages: true).Tier);
            Assert.Equal(ModelTier.Smart, ModelRouterService.DecideTier("check status", hasBoundRepo: true).Tier);
            Assert.Equal(ModelTier.Smart, ModelRouterService.DecideTier("Please refactor the SQL migration and fix bug").Tier);

            // Explicit overrides always win
            Assert.Equal(ModelTier.Fast, ModelRouterService.DecideTier("refactor everything", hasImages: true, hasBoundRepo: true, forcedOverride: ModelTier.Fast).Tier);
            Assert.Equal(ModelTier.Smart, ModelRouterService.DecideTier("hi", forcedOverride: ModelTier.Smart).Tier);
        }

        [Fact]
        public void ResolveRoute_UsesLocalOllamaForFastTier_AndPrimaryForSmartTier()
        {
            var settings = new SlimeSettings
            {
                SelectedProvider = "Claude",
                ClaudeKey = "sk-ant-test",
                HybridRoutingEnabled = true,
                FastProvider = "Ollama",
                FastBaseUrl = "http://localhost:11434/v1",
                FastModel = "qwen3.5:4b"
            };

            var fastRoute = ModelRouterService.ResolveRoute(settings, "What is on my calendar today?");
            Assert.Equal(ModelTier.Fast, fastRoute.Tier);
            Assert.Equal("Ollama", fastRoute.ProviderName);
            Assert.Equal("qwen3.5:4b", fastRoute.ModelLabel);
            Assert.True(fastRoute.IsLocalFastModel);

            var smartRoute = ModelRouterService.ResolveRoute(settings, "Analyze this screenshot", hasImages: true);
            Assert.Equal(ModelTier.Smart, smartRoute.Tier);
            Assert.Equal("Claude", smartRoute.ProviderName);
            Assert.False(smartRoute.IsLocalFastModel);
        }

        [Fact]
        public void FilterToolsForFastLocalModel_ExcludesHeavyCodeAndShellTools()
        {
            var allTools = SlimeToolManager.GetNativeTools("#slime", "C:\\fake\\repo");
            var filtered = ModelRouterService.FilterToolsForFastLocalModel(allTools);

            Assert.NotEmpty(filtered);
            Assert.True(filtered.Count < allTools.Count);
            Assert.Contains(filtered, t => t.Name == "remember");
            Assert.Contains(filtered, t => t.Name == "get_calendar_events");
            Assert.DoesNotContain(filtered, t => t.Name == "edit_file");
            Assert.DoesNotContain(filtered, t => t.Name == "run_command");
        }

        [Fact]
        public void UsageTracker_RecordsAndAggregatesTodayAndMonthWithAccurateCostEstimates()
        {
            Assert.Equal(0.0, UsageTrackerService.EstimateCostUsd("qwen3.5:4b", 5000, 1000, isLocal: true));
            double flashCost = UsageTrackerService.EstimateCostUsd("gemini-3.8-flash", 10_000, 2_000);
            double sonnetCost = UsageTrackerService.EstimateCostUsd("claude-3-7-sonnet-latest", 10_000, 2_000);
            Assert.True(flashCost > 0 && sonnetCost > flashCost);

            string tempFile = Path.Combine(Path.GetTempPath(), $"slime_usage_{Guid.NewGuid():N}.jsonl");
            try
            {
                var tracker = new UsageTrackerService(tempFile);
                var now = new DateTimeOffset(2026, 12, 8, 13, 0, 0, TimeSpan.FromHours(1));

                tracker.Record("Ollama", "qwen3.5:4b", ModelTier.Fast, "Compaction", 2000, 400, isLocal: true, timestampOverride: now);
                tracker.Record("Claude", "claude-3-7-sonnet-latest", ModelTier.Smart, "ChatWindow", 4000, 1000, isLocal: false, timestampOverride: now);
                tracker.Record("Gemini", "gemini-3.8-flash", ModelTier.Fast, "Background", 3000, 500, isLocal: false, timestampOverride: now.AddDays(-2));

                var summary = tracker.GetSummary(nowOverride: now);

                Assert.Equal(2, summary.Today.Calls);
                Assert.Equal(1, summary.Today.FastCalls);
                Assert.Equal(1, summary.Today.SmartCalls);
                Assert.Equal(7400, summary.Today.TotalTokens);

                Assert.Equal(3, summary.ThisMonth.Calls);
                Assert.Equal(2, summary.ThisMonth.FastCalls);
                Assert.Equal(1, summary.ThisMonth.SmartCalls);
                Assert.Equal(10900, summary.ThisMonth.TotalTokens);
                Assert.Equal(3, summary.ByModelThisMonth.Count);

                string md = UsageTrackerService.FormatSummaryMarkdown(summary);
                Assert.Contains("Today:", md);
                Assert.Contains("This Month:", md);
                Assert.Contains("claude-3-7-sonnet-latest", md);
            }
            finally
            {
                try { File.Delete(tempFile); } catch { }
            }
        }
    }
}
