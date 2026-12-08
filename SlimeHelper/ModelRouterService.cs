using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public enum ModelTier
    {
        Auto,
        Fast,
        Smart
    }

    public sealed record ModelRouteDecision(
        ModelTier Tier,
        string ProviderName,
        string ModelLabel,
        IAiProvider Provider,
        string ApiKey,
        string Reason,
        bool IsLocalFastModel);

    /// <summary>
    /// Routes requests between a Smart primary model (coding, vision, complex reasoning)
    /// and an optional Fast/Local model (compaction, simple Q&amp;A, reminders, lightweight background tasks).
    /// </summary>
    public static class ModelRouterService
    {
        private static readonly Regex ComplexTaskRegex = new(
            @"\b(refactor|debug|stacktrace|exception|implement|architecture|migration|regex|edit_file|write_code|pr\s+review|code\s+review|pull\s+request|fix\s+bug|compile|build\s+error|sql\s+query|optimize|benchmark|unit\s+test|security\s+audit|analy[sz]e\s+code)\b",
            RegexOptions.IgnoreCase);

        private static readonly HashSet<string> FastLocalAllowedTools = new(StringComparer.OrdinalIgnoreCase)
        {
            "remember",
            "recall_memory",
            "save_note",
            "set_reminder",
            "list_reminders",
            "get_calendar",
            "get_calendar_events",
            "get_todos",
            "get_daily_note",
            "search_notes",
            "list_waiting_on",
            "add_waiting_on"
        };

        /// <summary>
        /// Decides whether a request should use the Fast or Smart model tier.
        /// </summary>
        public static (ModelTier Tier, string Reason) DecideTier(
            string prompt,
            bool hasImages = false,
            bool hasBoundRepo = false,
            bool isBackgroundMaintenance = false,
            ModelTier forcedOverride = ModelTier.Auto)
        {
            if (forcedOverride == ModelTier.Fast)
                return (ModelTier.Fast, "Explicit /fast override");
            if (forcedOverride == ModelTier.Smart)
                return (ModelTier.Smart, "Explicit /smart override");

            if (isBackgroundMaintenance)
                return (ModelTier.Fast, "Background maintenance (compaction/extraction)");

            if (hasImages)
                return (ModelTier.Smart, "Multimodal image attachment requires Smart model");

            if (hasBoundRepo)
                return (ModelTier.Smart, "Bound code repository context");

            string text = prompt ?? "";
            if (text.Length > 600 || text.Contains("```", StringComparison.Ordinal))
                return (ModelTier.Smart, "Long or code-block prompt");

            if (ComplexTaskRegex.IsMatch(text))
                return (ModelTier.Smart, "Complex coding/analysis intent");

            return (ModelTier.Fast, "Lightweight query suitable for Fast model");
        }

        /// <summary>
        /// Resolves the concrete provider, model label, and API key for a request based on settings and tier.
        /// </summary>
        public static ModelRouteDecision ResolveRoute(
            SlimeSettings settings,
            string prompt,
            bool hasImages = false,
            bool hasBoundRepo = false,
            bool isBackgroundMaintenance = false,
            ModelTier forcedOverride = ModelTier.Auto)
        {
            var (tier, reason) = DecideTier(prompt, hasImages, hasBoundRepo, isBackgroundMaintenance, forcedOverride);

            bool fastConfigured = settings.HybridRoutingEnabled && !string.IsNullOrWhiteSpace(settings.FastProvider);
            if (tier == ModelTier.Fast && fastConfigured)
            {
                string fastProv = settings.FastProvider.Trim();
                var (provider, modelLabel, apiKey, isLocal) = CreateFastProvider(fastProv, settings);
                if (provider != null)
                {
                    return new ModelRouteDecision(ModelTier.Fast, fastProv, modelLabel, provider, apiKey, reason, isLocal);
                }
            }

            // Default / Smart route uses the primary configured provider
            string primaryName = string.IsNullOrWhiteSpace(settings.SelectedProvider) ? "Gemini" : settings.SelectedProvider.Trim();
            IAiProvider primaryProvider = CreatePrimaryProvider(primaryName, settings);
            string primaryKey = ResolveKeyForProvider(primaryName, settings);
            string primaryModel = ResolvePrimaryModelLabel(primaryName, settings);
            bool primaryLocal = primaryProvider is OpenAiCompatibleProvider oai && oai.IsLocalEndpoint;

            return new ModelRouteDecision(ModelTier.Smart, primaryName, primaryModel, primaryProvider, primaryKey, reason, primaryLocal);
        }

        /// <summary>
        /// Trims the full 35+ tool list down to lightweight essentials when running against a small local model (e.g. Ollama 4B).
        /// </summary>
        public static List<AiToolDefinition> FilterToolsForFastLocalModel(IReadOnlyList<AiToolDefinition> allTools)
        {
            if (allTools == null || allTools.Count == 0) return [];
            return allTools.Where(t => FastLocalAllowedTools.Contains(t.Name)).ToList();
        }

        private static (IAiProvider? Provider, string ModelLabel, string ApiKey, bool IsLocal) CreateFastProvider(string fastProvider, SlimeSettings settings)
        {
            string lower = fastProvider.ToLowerInvariant();
            switch (lower)
            {
                case "ollama":
                case "openai":
                case "custom":
                {
                    string baseUrl = string.IsNullOrWhiteSpace(settings.FastBaseUrl)
                        ? (lower == "ollama" ? "http://localhost:11434/v1" : settings.OpenAiCompatibleBaseUrl)
                        : settings.FastBaseUrl.Trim();
                    string model = string.IsNullOrWhiteSpace(settings.FastModel)
                        ? (lower == "ollama" ? "qwen3.5:4b" : "gpt-4o-mini")
                        : settings.FastModel.Trim();
                    var prov = new OpenAiCompatibleProvider(baseUrl, model);
                    string key = !string.IsNullOrWhiteSpace(settings.FastApiKey)
                        ? settings.FastApiKey
                        : settings.OpenAiCompatibleApiKey;
                    if (!prov.IsLocalEndpoint && string.IsNullOrWhiteSpace(key))
                    {
                        return (null, "", "", false);
                    }
                    return (prov, model, key ?? "", prov.IsLocalEndpoint);
                }
                case "gemini":
                {
                    string key = !string.IsNullOrWhiteSpace(settings.FastApiKey) ? settings.FastApiKey : settings.GeminiKey;
                    if (string.IsNullOrWhiteSpace(key)) return (null, "", "", false);
                    return (new GeminiProvider(), GeminiProvider.DefaultModel, key, false);
                }
                case "claude":
                {
                    string key = !string.IsNullOrWhiteSpace(settings.FastApiKey) ? settings.FastApiKey : settings.ClaudeKey;
                    if (string.IsNullOrWhiteSpace(key)) return (null, "", "", false);
                    return (new ClaudeProvider(), ClaudeProvider.DefaultModel, key, false);
                }
                default:
                    return (null, "", "", false);
            }
        }

        private static IAiProvider CreatePrimaryProvider(string providerName, SlimeSettings settings) =>
            providerName.ToLowerInvariant() switch
            {
                "claude" => new ClaudeProvider(),
                "openai" or "custom" or "ollama" => new OpenAiCompatibleProvider(
                    settings.OpenAiCompatibleBaseUrl,
                    settings.OpenAiCompatibleModel),
                _ => new GeminiProvider()
            };

        private static string ResolveKeyForProvider(string providerName, SlimeSettings settings) =>
            providerName.ToLowerInvariant() switch
            {
                "claude" => settings.ClaudeKey ?? "",
                "openai" or "custom" or "ollama" => settings.OpenAiCompatibleApiKey ?? "",
                _ => settings.GeminiKey ?? ""
            };

        private static string ResolvePrimaryModelLabel(string providerName, SlimeSettings settings) =>
            providerName.ToLowerInvariant() switch
            {
                "claude" => ClaudeProvider.DefaultModel,
                "openai" or "custom" or "ollama" => string.IsNullOrWhiteSpace(settings.OpenAiCompatibleModel) ? "gpt-4o-mini" : settings.OpenAiCompatibleModel,
                _ => GeminiProvider.DefaultModel
            };
    }
}
