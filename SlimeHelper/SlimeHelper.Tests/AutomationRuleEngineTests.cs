using System;
using System.Collections.Generic;
using System.IO;
using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class AutomationRuleEngineTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly string _rulesPath;

        public AutomationRuleEngineTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SlimeRuleTests_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_tempDir);
            _rulesPath = Path.Combine(_tempDir, "rules.json");
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        [Fact]
        public void AddListToggleDelete_PersistsAtomicallyAcrossReload()
        {
            var engine = new AutomationRuleEngine(_rulesPath);
            var (ok, _, rule) = engine.AddRule(
                trigger: "CI-Failed",
                name: "CI Triage",
                promptOrSkill: "Summarize failure in {{repo}}: {{summary}}",
                filter: "SlimeHelper",
                threadId: "Dev",
                cooldownMinutes: 15);

            Assert.True(ok);
            Assert.NotNull(rule);
            Assert.Equal("ci_failed", rule!.Trigger);
            Assert.True(File.Exists(_rulesPath));

            // Reload from disk with a new engine instance
            var reloaded = new AutomationRuleEngine(_rulesPath);
            var rules = reloaded.ListRules();
            Assert.Single(rules);
            Assert.Equal(rule.Id, rules[0].Id);
            Assert.Equal("CI Triage", rules[0].Name);
            Assert.Equal("SlimeHelper", rules[0].Filter);
            Assert.Equal("Dev", rules[0].ThreadId);
            Assert.Equal(15, rules[0].CooldownMinutes);
            Assert.True(rules[0].Enabled);

            // Toggle off and verify persistence
            var (found, enabled, _) = reloaded.ToggleRule(rule.Id);
            Assert.True(found);
            Assert.False(enabled);

            var reloadedAfterToggle = new AutomationRuleEngine(_rulesPath);
            Assert.False(reloadedAfterToggle.ListRules()[0].Enabled);

            // Delete by name and verify persistence
            Assert.True(reloadedAfterToggle.DeleteRule("CI Triage"));
            var reloadedAfterDelete = new AutomationRuleEngine(_rulesPath);
            Assert.Empty(reloadedAfterDelete.ListRules());
        }

        [Fact]
        public void EvaluateEvent_MatchesTriggerFilterAndRendersPlaceholdersAndSkill()
        {
            var engine = new AutomationRuleEngine(_rulesPath);
            engine.AddRule(
                trigger: "ci_failed",
                name: "Slime CI",
                promptOrSkill: "Investigate {{repo}} on branch {{branch}}: {{summary}}",
                filter: "slimehelper");
            engine.AddRule(
                trigger: "ci_failed",
                name: "Other Repo",
                promptOrSkill: "Should not match",
                filter: "other-repo");
            engine.AddRule(
                trigger: "*",
                name: "Skill Handler",
                promptOrSkill: "skill:ci-triage");

            var ev = new SlimeEvent(
                Trigger: "ci_failed",
                Source: "GitHubWatcher",
                Summary: "Build failed on main",
                Metadata: new Dictionary<string, string>
                {
                    ["repo"] = "user/SlimeHelper",
                    ["branch"] = "main"
                });

            var plans = engine.EvaluateEvent(ev, nowOverride: DateTimeOffset.Parse("2026-12-09T10:00:00Z"));

            Assert.Equal(2, plans.Count);
            Assert.Contains(plans, p => p.Rule.Name == "Slime CI" &&
                p.RenderedPrompt.Contains("Investigate user/SlimeHelper on branch main: Build failed on main"));
            Assert.Contains(plans, p => p.Rule.Name == "Skill Handler" &&
                p.RenderedPrompt.Contains("Load and follow skill `ci-triage`") &&
                p.RenderedPrompt.Contains("Build failed on main"));
        }

        [Fact]
        public void EvaluateEvent_EnforcesPerRuleCooldown_AndAllowsBypassForTesting()
        {
            var engine = new AutomationRuleEngine(_rulesPath);
            engine.AddRule("slack_mention", "Slack Ping", "Draft reply to {{sender}}", cooldownMinutes: 20);

            var ev = new SlimeEvent("slack_mention", "SlackWatcher", "Ping from Alice",
                new Dictionary<string, string> { ["sender"] = "Alice" });
            var t0 = DateTimeOffset.Parse("2026-12-09T10:00:00Z");

            // First trigger fires
            var first = engine.EvaluateEvent(ev, nowOverride: t0);
            Assert.Single(first);
            Assert.Equal(1, engine.ListRules()[0].TriggerCount);

            // Within cooldown (10 min later) -> blocked
            var blocked = engine.EvaluateEvent(ev, nowOverride: t0.AddMinutes(10));
            Assert.Empty(blocked);

            // Test bypass fires without incrementing TriggerCount
            var testRun = engine.EvaluateEvent(ev, nowOverride: t0.AddMinutes(10), bypassCooldownAndRateLimit: true);
            Assert.Single(testRun);
            Assert.Equal(1, engine.ListRules()[0].TriggerCount);

            // After cooldown expires (21 min later) -> fires again
            var afterCooldown = engine.EvaluateEvent(ev, nowOverride: t0.AddMinutes(21));
            Assert.Single(afterCooldown);
            Assert.Equal(2, engine.ListRules()[0].TriggerCount);
        }

        [Fact]
        public void EvaluateEvent_EnforcesHourlyGlobalRateLimit()
        {
            var engine = new AutomationRuleEngine(_rulesPath, maxExecutionsPerHour: 2);
            engine.AddRule("git_dirty", "Rule 1", "Check diff 1", cooldownMinutes: 1);
            engine.AddRule("git_dirty", "Rule 2", "Check diff 2", cooldownMinutes: 1);
            engine.AddRule("git_dirty", "Rule 3", "Check diff 3", cooldownMinutes: 1);

            var ev = new SlimeEvent("git_dirty", "CodeWatcher", "Uncommitted changes");
            var t0 = DateTimeOffset.Parse("2026-12-09T10:00:00Z");

            // Only 2 of 3 rules can fire within the same hour
            var plans = engine.EvaluateEvent(ev, nowOverride: t0);
            Assert.Equal(2, plans.Count);

            // Still rate-limited 30 min later
            var blocked = engine.EvaluateEvent(ev, nowOverride: t0.AddMinutes(30));
            Assert.Empty(blocked);

            // Rolling 1-hour window clears after 61 min
            var cleared = engine.EvaluateEvent(ev, nowOverride: t0.AddMinutes(61));
            Assert.Equal(2, cleared.Count);
        }

        [Fact]
        public void AddRule_RejectsUnknownTrigger()
        {
            var engine = new AutomationRuleEngine(_rulesPath);
            var (ok, msg, rule) = engine.AddRule("nonexistent_trigger", "Bad Rule", "Do something");
            Assert.False(ok);
            Assert.Null(rule);
            Assert.Contains("Known triggers", msg);
            Assert.Empty(engine.ListRules());
        }

        [Fact]
        public void NativeToolClassification_ListRulesIsReadOnly_MutationsAreNot()
        {
            Assert.True(SlimeToolManager.IsReadOnlyTool("list_rules"));
            Assert.False(SlimeToolManager.IsReadOnlyTool("create_rule"));
            Assert.False(SlimeToolManager.IsReadOnlyTool("delete_rule"));
        }
    }
}
