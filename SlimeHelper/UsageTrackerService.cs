using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace SlimeHelper
{
    public sealed class UsageRecord
    {
        public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
        public string Provider { get; set; } = "";
        public string Model { get; set; } = "";
        public string Tier { get; set; } = "Smart";
        public string Source { get; set; } = "App";
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public double EstimatedCostUsd { get; set; }
    }

    public sealed class UsageBucket
    {
        public int Calls { get; set; }
        public int FastCalls { get; set; }
        public int SmartCalls { get; set; }
        public long PromptTokens { get; set; }
        public long CompletionTokens { get; set; }
        public long TotalTokens => PromptTokens + CompletionTokens;
        public double EstimatedCostUsd { get; set; }
    }

    public sealed class UsageSummary
    {
        public UsageBucket Today { get; init; } = new();
        public UsageBucket ThisMonth { get; init; } = new();
        public Dictionary<string, (int Calls, long Tokens, double CostUsd)> ByModelThisMonth { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Lightweight append-only JSONL token and cost tracker for all AI calls.
    /// </summary>
    public sealed class UsageTrackerService
    {
        private readonly string _logPath;
        private readonly object _fileLock = new();

        public UsageTrackerService(string? logPathOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(logPathOverride))
            {
                _logPath = logPathOverride;
            }
            else
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _logPath = Path.Combine(localAppData, "SlimeHelper", "SlimeBrain", "memory", "usage_log.jsonl");
            }
        }

        public string LogPath => _logPath;

        /// <summary>
        /// Estimates USD cost per request from model name and token counts.
        /// Local models (Ollama/localhost) always cost $0.00.
        /// </summary>
        public static double EstimateCostUsd(string? modelOrProvider, int promptTokens, int completionTokens, bool isLocal = false)
        {
            if (isLocal || (promptTokens <= 0 && completionTokens <= 0)) return 0.0;

            string m = (modelOrProvider ?? "").Trim().ToLowerInvariant();
            if (m.Contains("ollama") || m.Contains("qwen") || m.Contains("llama") || m.Contains("localhost"))
            {
                return 0.0;
            }

            // (inputPerMillionUsd, outputPerMillionUsd)
            (double inPerM, double outPerM) = m switch
            {
                _ when m.Contains("flash-lite") => (0.075, 0.30),
                _ when m.Contains("flash") => (0.15, 0.60),
                _ when m.Contains("gemini") && m.Contains("pro") => (1.25, 5.00),
                _ when m.Contains("gemini") => (0.15, 0.60),
                _ when m.Contains("haiku") => (0.80, 4.00),
                _ when m.Contains("sonnet") => (3.00, 15.00),
                _ when m.Contains("opus") => (15.00, 75.00),
                _ when m.Contains("claude") => (3.00, 15.00),
                _ when m.Contains("gpt-4o-mini") => (0.15, 0.60),
                _ when m.Contains("gpt-4o") => (2.50, 10.00),
                _ when m.Contains("deepseek") => (0.27, 1.10),
                _ => (0.50, 1.50)
            };

            double cost = (promptTokens / 1_000_000.0 * inPerM) + (completionTokens / 1_000_000.0 * outPerM);
            return Math.Round(cost, 6);
        }

        public UsageRecord Record(
            string provider,
            string model,
            ModelTier tier,
            string source,
            int promptTokens,
            int completionTokens,
            bool isLocal = false,
            DateTimeOffset? timestampOverride = null)
        {
            var rec = new UsageRecord
            {
                Timestamp = timestampOverride ?? DateTimeOffset.UtcNow,
                Provider = provider ?? "",
                Model = model ?? "",
                Tier = tier.ToString(),
                Source = string.IsNullOrWhiteSpace(source) ? "App" : source,
                PromptTokens = Math.Max(0, promptTokens),
                CompletionTokens = Math.Max(0, completionTokens),
                EstimatedCostUsd = EstimateCostUsd(model, Math.Max(0, promptTokens), Math.Max(0, completionTokens), isLocal)
            };

            try
            {
                lock (_fileLock)
                {
                    string? dir = Path.GetDirectoryName(_logPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.AppendAllText(_logPath, JsonSerializer.Serialize(rec) + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }

            return rec;
        }

        public UsageSummary GetSummary(DateTimeOffset? nowOverride = null)
        {
            var summary = new UsageSummary();
            var nowLocal = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
            var todayDate = nowLocal.Date;

            List<string> lines;
            lock (_fileLock)
            {
                if (!File.Exists(_logPath)) return summary;
                try { lines = File.ReadAllLines(_logPath).ToList(); }
                catch { return summary; }
            }

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                UsageRecord? rec;
                try { rec = JsonSerializer.Deserialize<UsageRecord>(line); }
                catch { continue; }
                if (rec == null) continue;

                var localTs = rec.Timestamp.ToLocalTime();
                if (localTs.Year == todayDate.Year && localTs.Month == todayDate.Month)
                {
                    AddToBucket(summary.ThisMonth, rec);

                    string modelKey = string.IsNullOrWhiteSpace(rec.Model) ? rec.Provider : rec.Model;
                    if (summary.ByModelThisMonth.TryGetValue(modelKey, out var agg))
                    {
                        summary.ByModelThisMonth[modelKey] = (agg.Calls + 1, agg.Tokens + rec.PromptTokens + rec.CompletionTokens, agg.CostUsd + rec.EstimatedCostUsd);
                    }
                    else
                    {
                        summary.ByModelThisMonth[modelKey] = (1, rec.PromptTokens + rec.CompletionTokens, rec.EstimatedCostUsd);
                    }

                    if (localTs.Date == todayDate)
                    {
                        AddToBucket(summary.Today, rec);
                    }
                }
            }

            return summary;
        }

        public static string FormatSummaryMarkdown(UsageSummary s)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder("📊 **AI Usage & Cost Summary**\n\n");
            sb.AppendLine($"• **Today:** {s.Today.Calls} call(s) ({s.Today.FastCalls} Fast / {s.Today.SmartCalls} Smart) — {s.Today.TotalTokens:N0} tokens — ~${s.Today.EstimatedCostUsd.ToString("0.0000", inv)}");
            sb.AppendLine($"• **This Month:** {s.ThisMonth.Calls} call(s) ({s.ThisMonth.FastCalls} Fast / {s.ThisMonth.SmartCalls} Smart) — {s.ThisMonth.TotalTokens:N0} tokens — ~${s.ThisMonth.EstimatedCostUsd.ToString("0.0000", inv)}");

            if (s.ByModelThisMonth.Count > 0)
            {
                sb.AppendLine("\n**By Model (This Month):**");
                foreach (var kv in s.ByModelThisMonth.OrderByDescending(x => x.Value.Tokens).Take(6))
                {
                    sb.AppendLine($"• `{kv.Key}`: {kv.Value.Calls} call(s), {kv.Value.Tokens:N0} tokens (~${kv.Value.CostUsd.ToString("0.0000", inv)})");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static void AddToBucket(UsageBucket bucket, UsageRecord rec)
        {
            bucket.Calls++;
            if (string.Equals(rec.Tier, nameof(ModelTier.Fast), StringComparison.OrdinalIgnoreCase))
                bucket.FastCalls++;
            else
                bucket.SmartCalls++;
            bucket.PromptTokens += rec.PromptTokens;
            bucket.CompletionTokens += rec.CompletionTokens;
            bucket.EstimatedCostUsd += rec.EstimatedCostUsd;
        }
    }
}
