using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public sealed record SlimeEvent(
        string Trigger,
        string Source,
        string Summary,
        Dictionary<string, string>? Metadata = null,
        DateTimeOffset? Timestamp = null)
    {
        public DateTimeOffset OccurredAt => Timestamp ?? DateTimeOffset.Now;
        public Dictionary<string, string> SafeMetadata => Metadata ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class SlimeAutomationRule
    {
        public string Id { get; set; } = "rule-" + Guid.NewGuid().ToString("N")[..6];
        public string Name { get; set; } = "";
        /// <summary>
        /// Normalized trigger name: ci_failed, ci_succeeded, slack_mention, meeting_soon,
        /// git_dirty, git_unpushed, high_cpu, break_due, code_streak (or "*" for any).
        /// </summary>
        public string Trigger { get; set; } = "";
        /// <summary>
        /// Optional case-insensitive substring filter matched against Summary and Metadata values (e.g. repo or channel name).
        /// </summary>
        public string Filter { get; set; } = "";
        /// <summary>
        /// Prompt template (supporting {{summary}}, {{trigger}}, {{repo}}, {{branch}}, {{sender}}, {{channel}}, etc.)
        /// or "skill:<skill-name>" to invoke an on-demand skill.
        /// </summary>
        public string PromptOrSkill { get; set; } = "";
        public string ThreadId { get; set; } = "General";
        public int CooldownMinutes { get; set; } = 20;
        public bool Enabled { get; set; } = true;
        public DateTimeOffset? LastTriggeredAt { get; set; }
        public int TriggerCount { get; set; }
    }

    public sealed record RuleExecutionPlan(
        SlimeAutomationRule Rule,
        SlimeEvent Event,
        string RenderedPrompt);

    /// <summary>
    /// Event-driven "If This Then Slime" automation engine with atomic JSON persistence,
    /// per-rule cooldowns, hourly global rate limiting, and {{placeholder}} template rendering.
    /// </summary>
    public sealed class AutomationRuleEngine
    {
        public static readonly string[] KnownTriggers =
        [
            "ci_failed",
            "ci_succeeded",
            "slack_mention",
            "meeting_soon",
            "git_dirty",
            "git_unpushed",
            "high_cpu",
            "break_due",
            "code_streak"
        ];

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private readonly string _rulesPath;
        private readonly int _maxExecutionsPerHour;
        private readonly object _lock = new();
        private readonly List<DateTimeOffset> _recentGlobalRuns = [];
        private List<SlimeAutomationRule> _rules = [];

        public string RulesPath => _rulesPath;

        public AutomationRuleEngine(string? rulesPathOverride = null, int maxExecutionsPerHour = 6)
        {
            if (!string.IsNullOrWhiteSpace(rulesPathOverride))
            {
                _rulesPath = rulesPathOverride;
            }
            else
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _rulesPath = Path.Combine(localAppData, "SlimeHelper", "SlimeBrain", "memory", "rules.json");
            }

            _maxExecutionsPerHour = Math.Max(1, maxExecutionsPerHour);
            LoadRules();
        }

        public List<SlimeAutomationRule> ListRules()
        {
            lock (_lock)
            {
                return _rules.Select(CloneRule).ToList();
            }
        }

        public (bool Ok, string Message, SlimeAutomationRule? Rule) AddRule(
            string trigger,
            string name,
            string promptOrSkill,
            string filter = "",
            string threadId = "General",
            int cooldownMinutes = 20)
        {
            string normTrigger = NormalizeTrigger(trigger);
            if (string.IsNullOrWhiteSpace(normTrigger) ||
                (normTrigger != "*" && !KnownTriggers.Contains(normTrigger, StringComparer.OrdinalIgnoreCase)))
            {
                return (false, $"Unknown trigger `{trigger}`. Known triggers: {string.Join(", ", KnownTriggers)}, *", null);
            }

            if (string.IsNullOrWhiteSpace(promptOrSkill))
                return (false, "Prompt or skill instruction cannot be empty.", null);

            var rule = new SlimeAutomationRule
            {
                Trigger = normTrigger,
                Name = string.IsNullOrWhiteSpace(name) ? $"{normTrigger} automation" : name.Trim(),
                Filter = (filter ?? "").Trim(),
                PromptOrSkill = promptOrSkill.Trim(),
                ThreadId = string.IsNullOrWhiteSpace(threadId) ? "General" : threadId.Trim(),
                CooldownMinutes = Math.Clamp(cooldownMinutes, 1, 1440),
                Enabled = true
            };

            lock (_lock)
            {
                _rules.Add(rule);
                SaveRulesLocked();
            }

            return (true, $"Created rule `{rule.Id}` (**{rule.Name}**) on trigger `{rule.Trigger}`.", CloneRule(rule));
        }

        public bool DeleteRule(string idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName)) return false;
            string needle = idOrName.Trim();
            lock (_lock)
            {
                int removed = _rules.RemoveAll(r =>
                    string.Equals(r.Id, needle, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r.Name, needle, StringComparison.OrdinalIgnoreCase));
                if (removed > 0) SaveRulesLocked();
                return removed > 0;
            }
        }

        public (bool Found, bool Enabled, SlimeAutomationRule? Rule) ToggleRule(string idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName)) return (false, false, null);
            string needle = idOrName.Trim();
            lock (_lock)
            {
                var rule = _rules.FirstOrDefault(r =>
                    string.Equals(r.Id, needle, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r.Name, needle, StringComparison.OrdinalIgnoreCase));
                if (rule == null) return (false, false, null);

                rule.Enabled = !rule.Enabled;
                SaveRulesLocked();
                return (true, rule.Enabled, CloneRule(rule));
            }
        }

        /// <summary>
        /// Evaluates an incoming <see cref="SlimeEvent"/> against all enabled rules,
        /// enforcing filter match, per-rule cooldown, and global hourly rate limit.
        /// Returns the list of rendered execution plans to dispatch to BackgroundAgentQueue.
        /// </summary>
        public List<RuleExecutionPlan> EvaluateEvent(
            SlimeEvent ev,
            DateTimeOffset? nowOverride = null,
            bool bypassCooldownAndRateLimit = false)
        {
            var plans = new List<RuleExecutionPlan>();
            if (ev == null || string.IsNullOrWhiteSpace(ev.Trigger)) return plans;

            string normTrigger = NormalizeTrigger(ev.Trigger);
            DateTimeOffset now = nowOverride ?? DateTimeOffset.Now;

            lock (_lock)
            {
                // Prune timestamps older than 1 hour from global rate-limit window
                _recentGlobalRuns.RemoveAll(ts => (now - ts).TotalMinutes >= 60);

                bool modified = false;
                foreach (var rule in _rules)
                {
                    if (!rule.Enabled) continue;

                    bool triggerMatch = rule.Trigger == "*" ||
                        string.Equals(rule.Trigger, normTrigger, StringComparison.OrdinalIgnoreCase);
                    if (!triggerMatch) continue;

                    if (!MatchesFilter(rule.Filter, ev)) continue;

                    if (!bypassCooldownAndRateLimit)
                    {
                        if (rule.LastTriggeredAt.HasValue &&
                            (now - rule.LastTriggeredAt.Value).TotalMinutes < rule.CooldownMinutes)
                        {
                            continue;
                        }

                        if (_recentGlobalRuns.Count >= _maxExecutionsPerHour)
                        {
                            break;
                        }
                    }

                    string rendered = RenderPrompt(rule, ev);
                    if (!bypassCooldownAndRateLimit)
                    {
                        rule.LastTriggeredAt = now;
                        rule.TriggerCount++;
                        _recentGlobalRuns.Add(now);
                        modified = true;
                    }

                    plans.Add(new RuleExecutionPlan(CloneRule(rule), ev, rendered));
                }

                if (modified) SaveRulesLocked();
            }

            return plans;
        }

        public static string RenderPrompt(SlimeAutomationRule rule, SlimeEvent ev)
        {
            string template = rule.PromptOrSkill ?? "";
            if (template.StartsWith("skill:", StringComparison.OrdinalIgnoreCase))
            {
                string skillName = template[6..].Trim();
                template = $"Load and follow skill `{skillName}` to handle this event:\nTrigger: {{{{trigger}}}}\nSummary: {{{{summary}}}}";
            }

            var meta = new Dictionary<string, string>(ev.SafeMetadata, StringComparer.OrdinalIgnoreCase)
            {
                ["trigger"] = ev.Trigger,
                ["source"] = ev.Source,
                ["summary"] = ev.Summary
            };

            string expanded = Regex.Replace(template, @"\{\{\s*([a-zA-Z0-9_]+)\s*\}\}", m =>
            {
                string key = m.Groups[1].Value;
                return meta.TryGetValue(key, out var val) ? val : "";
            });

            var sb = new StringBuilder();
            sb.AppendLine($"[Automation Rule: {rule.Name} (Trigger: {ev.Trigger})]");
            sb.AppendLine($"Event Summary: {ev.Summary}");
            if (ev.SafeMetadata.Count > 0)
            {
                foreach (var kv in ev.SafeMetadata.Take(6))
                {
                    if (!string.IsNullOrWhiteSpace(kv.Value))
                    {
                        string val = kv.Value.Length > 600 ? kv.Value[..597] + "..." : kv.Value;
                        sb.AppendLine($"- {kv.Key}: {val}");
                    }
                }
            }
            sb.AppendLine();
            sb.AppendLine("Instruction:");
            sb.Append(expanded);
            return sb.ToString().Trim();
        }

        public static bool MatchesFilter(string? filter, SlimeEvent ev)
        {
            if (string.IsNullOrWhiteSpace(filter)) return true;
            string f = filter.Trim();

            if (!string.IsNullOrEmpty(ev.Summary) && ev.Summary.Contains(f, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(ev.Source) && ev.Source.Contains(f, StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (var kv in ev.SafeMetadata)
            {
                if (!string.IsNullOrEmpty(kv.Value) && kv.Value.Contains(f, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        public static string NormalizeTrigger(string? trigger)
        {
            string s = Regex.Replace((trigger ?? "").Trim().ToLowerInvariant(), @"[\s\-]+", "_");
            return s;
        }

        private void LoadRules()
        {
            lock (_lock)
            {
                try
                {
                    if (File.Exists(_rulesPath))
                    {
                        _rules = JsonSerializer.Deserialize<List<SlimeAutomationRule>>(File.ReadAllText(_rulesPath)) ?? [];
                        return;
                    }
                }
                catch { }
                _rules = [];
            }
        }

        private void SaveRulesLocked()
        {
            try
            {
                string? dir = Path.GetDirectoryName(_rulesPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = _rulesPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_rules, JsonOptions), Encoding.UTF8);
                File.Move(tmp, _rulesPath, overwrite: true);
            }
            catch { }
        }

        private static SlimeAutomationRule CloneRule(SlimeAutomationRule r) => new()
        {
            Id = r.Id,
            Name = r.Name,
            Trigger = r.Trigger,
            Filter = r.Filter,
            PromptOrSkill = r.PromptOrSkill,
            ThreadId = r.ThreadId,
            CooldownMinutes = r.CooldownMinutes,
            Enabled = r.Enabled,
            LastTriggeredAt = r.LastTriggeredAt,
            TriggerCount = r.TriggerCount
        };
    }
}
