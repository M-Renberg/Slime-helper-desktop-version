using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public class McpServerConfig
    {
        public string Name { get; set; } = "";
        /// <summary>
        /// Transport mode: "stdio" (default local process) or "http" (MCP Streamable HTTP / SSE).
        /// </summary>
        public string Transport { get; set; } = "stdio";
        public string Command { get; set; } = "";
        public string Arguments { get; set; } = "";
        /// <summary>
        /// Remote endpoint URL when Transport is "http" (e.g. https://mcp.example.com/mcp).
        /// </summary>
        public string Url { get; set; } = "";
        /// <summary>
        /// Environment variables injected into stdio MCP processes (DPAPI-encrypted at rest).
        /// </summary>
        public Dictionary<string, string> Env { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// HTTP headers sent on Streamable HTTP MCP requests (DPAPI-encrypted at rest).
        /// </summary>
        public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Enabled { get; set; } = true;

        public bool IsHttpTransport =>
            string.Equals(Transport, "http", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Transport, "sse", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(Url) && string.IsNullOrWhiteSpace(Command));
    }

    public class SlimeSettings
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private static readonly object SettingsCacheLock = new();
        private static string? _cachedSettingsPath;
        private static DateTime _cachedSettingsWriteUtc;
        private static string? _cachedUnprotectedJson;

        public string CurrentSkin { get; set; } = "Default";
        /// <summary>
        /// Avatar renderer engine: "PaperDoll" (default, 0 MB WebView2 overhead) or "WebView2" (Live2D / 3D VRM).
        /// </summary>
        public string AvatarRendererMode { get; set; } = "PaperDoll";
        /// <summary>
        /// Selected external Live2D or 3D VRM model ID under %LOCALAPPDATA%\SlimeHelper\Avatars\.
        /// </summary>
        public string ExternalAvatarModelId { get; set; } = "";
        /// <summary>
        /// Display scale multiplier for Live2D / 3D VRM models (0.5 - 2.0).
        /// </summary>
        public double ExternalAvatarScale { get; set; } = 1.0;
        public string SelectedProvider { get; set; } = "Gemini";
        public string GeminiKey { get; set; } = "";
        public string ClaudeKey { get; set; } = "";
        public string OpenAiCompatibleBaseUrl { get; set; } = "https://api.openai.com/v1";
        public string OpenAiCompatibleModel { get; set; } = "gpt-4o-mini";
        public string OpenAiCompatibleApiKey { get; set; } = "";
        public bool HybridRoutingEnabled { get; set; } = false;
        public string FastProvider { get; set; } = "";
        public string FastBaseUrl { get; set; } = "http://localhost:11434/v1";
        public string FastModel { get; set; } = "qwen3.5:4b";
        public string FastApiKey { get; set; } = "";
        public string GitHubToken { get; set; } = "";
        public string SlackToken { get; set; } = "";
        public string ObsidianVaultPath { get; set; } = "";
        public string ReposRootPath { get; set; } = "";
        public string WslReposRootPath { get; set; } = "";
        public string ResponseLanguage { get; set; } = "Auto";
        public bool AiDynamicReactionsEnabled { get; set; } = true;
        public bool QuickBarEnabled { get; set; } = true;
        public string QuickBarHotkey { get; set; } = "Alt+Space";
        public bool AgentHookHubEnabled { get; set; } = true;
        public bool AgentHookAutoApproveSafeCommands { get; set; } = false;
        public string AgentHookSafeCommandPrefixes { get; set; } = AgentHookPolicy.DefaultSafeCommandPrefixes;
        public bool AutoStartWithWindows { get; set; } = false;
        public bool AllowDesktopRoaming { get; set; } = true;
        public bool RequireApprovalForSensitiveActions { get; set; } = true;
        public bool DiscordBridgeEnabled { get; set; } = false;
        public string DiscordBotToken { get; set; } = "";
        public string DiscordAllowedUserId { get; set; } = "";
        public bool VoiceTtsEnabled { get; set; } = false;
        /// <summary>
        /// TTS engine mode: "Auto" (KittenTTS -> Edge Neural -> SAPI), "KittenTTS", "EdgeNeural", or "WindowsSapi".
        /// </summary>
        public string VoiceTtsEngine { get; set; } = "Auto";
        public string KittenTtsModel { get; set; } = "KittenML/kitten-tts-2-nano";
        public string KittenTtsVoice { get; set; } = "Serena";
        public double KittenTtsSpeed { get; set; } = 1.0;
        public string KittenPythonPath { get; set; } = "python";
        public string EdgeTtsVoice { get; set; } = "en-US-AvaMultilingualNeural";
        public string EdgeTtsRate { get; set; } = "+0%";
        public string EdgeTtsPitch { get; set; } = "+0Hz";
        /// <summary>
        /// STT engine mode: "Auto" (WhisperCli -> Groq -> Gemini), "Gemini", "Groq", or "WhisperCli".
        /// </summary>
        public string VoiceSttProvider { get; set; } = "Auto";
        public string GroqApiKey { get; set; } = "";
        public string WhisperCliPath { get; set; } = "";
        public string WhisperModelPath { get; set; } = "";
        public bool VoiceVadAutoStopEnabled { get; set; } = true;
        public bool VoiceScreenAwareModeEnabled { get; set; } = false;
        public bool VoiceHandsFreeCallModeEnabled { get; set; } = false;
        public string VoicePttHotkey { get; set; } = GlobalHotkeyHelper.DefaultPttHotkey;
        public string VoicePttMouseButton { get; set; } = "Mouse5";
        public bool ActivityTimelineEnabled { get; set; } = true;
        public bool ActivityTimelineOcrEnabled { get; set; } = false;
        public int ActivityTimelineRetentionDays { get; set; } = 30;
        public string ActivityTimelineExcludedPatterns { get; set; } = "";
        public bool GmailEnabled { get; set; } = false;
        public List<McpServerConfig> McpServers { get; set; } = new();

        public static string GetPrimarySettingsPath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Path.GetTempPath();
            }
            return Path.Combine(localAppData, "SlimeHelper", "slime_settings.json");
        }

        public static string GetLegacyTempSettingsPath() =>
            Path.Combine(Path.GetTempPath(), "slime_settings.json");

        /// <summary>
        /// Resolves the active settings file path, automatically migrating from %TEMP%\slime_settings.json
        /// to %LOCALAPPDATA%\SlimeHelper\slime_settings.json if only the legacy temp file exists.
        /// </summary>
        public static string ResolveSettingsPath(string? primaryOverride = null, string? legacyOverride = null)
        {
            string primary = primaryOverride ?? GetPrimarySettingsPath();
            string legacy = legacyOverride ?? GetLegacyTempSettingsPath();

            if (File.Exists(primary))
            {
                return primary;
            }

            if (File.Exists(legacy))
            {
                try
                {
                    string? dir = Path.GetDirectoryName(primary);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.Copy(legacy, primary, overwrite: true);
                    return primary;
                }
                catch
                {
                    return legacy;
                }
            }

            return primary;
        }

        public static SlimeSettings Load(string? primaryOverride = null, string? legacyOverride = null)
        {
            try
            {
                bool useCache = primaryOverride == null && legacyOverride == null;
                string primary = primaryOverride ?? GetPrimarySettingsPath();
                string legacy = legacyOverride ?? GetLegacyTempSettingsPath();
                string path = ResolveSettingsPath(primary, legacy);
                if (File.Exists(path))
                {
                    DateTime writeUtc = File.GetLastWriteTimeUtc(path);
                    if (useCache)
                    {
                        lock (SettingsCacheLock)
                        {
                            if (_cachedUnprotectedJson != null &&
                                string.Equals(_cachedSettingsPath, path, StringComparison.OrdinalIgnoreCase) &&
                                _cachedSettingsWriteUtc == writeUtc)
                            {
                                return JsonSerializer.Deserialize<SlimeSettings>(_cachedUnprotectedJson) ?? new SlimeSettings();
                            }
                        }
                    }

                    string json = File.ReadAllText(path);
                    var settings = JsonSerializer.Deserialize<SlimeSettings>(json) ?? new SlimeSettings();
                    SecureSettingsCrypto.UnprotectInPlace(settings, out bool hadPlaintextSecrets);

                    bool legacyStillExists = !string.Equals(primary, legacy, StringComparison.OrdinalIgnoreCase) && File.Exists(legacy);
                    if (hadPlaintextSecrets || legacyStillExists)
                    {
                        // Auto-migrate plaintext secrets to DPAPI and remove legacy %TEMP% copy
                        Save(settings, primary, legacy);
                    }
                    else if (useCache)
                    {
                        string unprotectedJson = JsonSerializer.Serialize(settings);
                        lock (SettingsCacheLock)
                        {
                            _cachedSettingsPath = path;
                            _cachedSettingsWriteUtc = writeUtc;
                            _cachedUnprotectedJson = unprotectedJson;
                        }
                    }

                    return settings;
                }
                else if (useCache)
                {
                    lock (SettingsCacheLock)
                    {
                        _cachedUnprotectedJson = null;
                        _cachedSettingsPath = null;
                    }
                }
            }
            catch { }
            return new SlimeSettings();
        }

        public static void Save(SlimeSettings settings, string? primaryOverride = null, string? legacyOverride = null)
        {
            bool useCache = primaryOverride == null && legacyOverride == null;
            string primary = primaryOverride ?? GetPrimarySettingsPath();
            string legacy = legacyOverride ?? GetLegacyTempSettingsPath();

            SlimeSettings protectedCopy = SecureSettingsCrypto.CreateProtectedCopy(settings);
            string json = JsonSerializer.Serialize(protectedCopy, JsonOptions);

            try
            {
                string? dir = Path.GetDirectoryName(primary);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tempPath = primary + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, primary, overwrite: true);

                if (useCache)
                {
                    DateTime writeUtc = File.GetLastWriteTimeUtc(primary);
                    string unprotectedJson = JsonSerializer.Serialize(settings);
                    lock (SettingsCacheLock)
                    {
                        _cachedSettingsPath = primary;
                        _cachedSettingsWriteUtc = writeUtc;
                        _cachedUnprotectedJson = unprotectedJson;
                    }
                }
            }
            catch
            {
                if (useCache)
                {
                    lock (SettingsCacheLock)
                    {
                        _cachedUnprotectedJson = null;
                    }
                }
            }

            // Security: Never mirror secrets to %TEMP%; delete any leftover legacy temp file
            try
            {
                if (!string.Equals(primary, legacy, StringComparison.OrdinalIgnoreCase) && File.Exists(legacy))
                {
                    File.Delete(legacy);
                }
            }
            catch { }
        }
    }

    public static class ContextManager
    {
        private static readonly Regex TodoIntentRegex = new(
            @"\b(todo|todos|to-do|task|tasks|uppdrag|uppgift|uppgifter|att\s+göra|lista|backlog|plan)\b",
            RegexOptions.IgnoreCase);

        private static readonly Regex DailyNoteIntentRegex = new(
            @"\b(daily|today|idag|dagbok|dagens|anteckning|journal|morning|briefing)\b",
            RegexOptions.IgnoreCase);

        private static readonly Regex VaultSearchIntentRegex = new(
            @"\b(obsidian|vault|note|notes|anteckningar|minne|brain|remember|wrote\s+about|skrev\s+om)\b",
            RegexOptions.IgnoreCase);

        private static readonly Regex GitDirtyIntentRegex = new(
            @"\b(dirty|uncommitted|ocommittade|repos|repositories|git\s+status|changes\s+across)\b",
            RegexOptions.IgnoreCase);

        public static int EstimateTokens(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return (text.Length + 3) / 4;
        }

        /// <summary>
        /// Builds an explicit date/time reference block including today, tomorrow, yesterday, and a 7-day
        /// upcoming weekday table so the model never needs to ask the user what date "today", "tomorrow",
        /// or a weekday ("on Friday") refers to.
        /// </summary>
        public static string BuildDateTimeReference(DateTimeOffset? nowOverride = null)
        {
            var now = nowOverride ?? DateTimeOffset.Now;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var today = now.Date;
            int isoWeek = System.Globalization.ISOWeek.GetWeekOfYear(today);

            var sb = new StringBuilder();
            sb.AppendLine("[Current Date & Time Reference]");
            sb.AppendLine($"- Now: {now.ToString("yyyy-MM-dd (dddd) HH:mm", inv)} (UTC{now:zzz}, ISO Week {isoWeek})");
            sb.AppendLine($"- Today (idag): {today.ToString("yyyy-MM-dd (dddd)", inv)}");
            sb.AppendLine($"- Tomorrow (imorgon): {today.AddDays(1).ToString("yyyy-MM-dd (dddd)", inv)}");
            sb.AppendLine($"- Day after tomorrow (i övermorgon): {today.AddDays(2).ToString("yyyy-MM-dd (dddd)", inv)}");
            sb.AppendLine($"- Yesterday (igår): {today.AddDays(-1).ToString("yyyy-MM-dd (dddd)", inv)}");

            var upcomingDays = new List<string>(7);
            for (int i = 0; i < 7; i++)
            {
                var d = today.AddDays(i);
                upcomingDays.Add($"{d.ToString("dddd", inv)}={d:yyyy-MM-dd}");
            }
            sb.AppendLine($"- Upcoming 7 days: {string.Join(", ", upcomingDays)}");
            sb.AppendLine("- RULE: You ALREADY know the exact date for 'today', 'tomorrow', and every weekday above. NEVER ask the user what date 'today' or a weekday is — resolve it directly from this table and call the calendar tool immediately.");
            return sb.ToString().TrimEnd();
        }

        private static readonly string[] ProjectRuleFileNames =
        [
            "SLIME.md",
            "AGENTS.md",
            "CLAUDE.md",
            ".cursorrules"
        ];

        /// <summary>
        /// Automatically loads project guidelines/architecture rules (SLIME.md, AGENTS.md, CLAUDE.md, or .cursorrules)
        /// from the bound repository root so Slime immediately knows the project's conventions without being told.
        /// </summary>
        public static string LoadProjectRulesContext(string? repoPath, int maxChars = 2500)
        {
            if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
                return "";

            var sb = new StringBuilder();
            foreach (var fileName in ProjectRuleFileNames)
            {
                try
                {
                    string fullPath = Path.Combine(repoPath, fileName);
                    if (!File.Exists(fullPath)) continue;

                    string content = File.ReadAllText(fullPath).Trim();
                    if (string.IsNullOrWhiteSpace(content)) continue;

                    if (content.Length > maxChars)
                    {
                        content = content.Substring(0, maxChars) + "\n... [truncated]";
                    }

                    sb.AppendLine($"[Project Guidelines ({fileName})]");
                    sb.AppendLine(content);
                    break; // Prefer the highest-priority rule file present
                }
                catch { }
            }

            return sb.ToString().TrimEnd();
        }

        public static string BuildLanguageRule(SlimeSettings? settings = null, string? userPrompt = null)
        {
            string mode = settings?.ResponseLanguage?.Trim() ?? "English";
            if (mode.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            {
                return "[Language Rule]\nYou are Slime, a desktop AI companion. Match the language the user writes in (e.g. reply in Swedish if the user writes in Swedish, or English if they write in English), and never use emojis in what you say.\n";
            }
            if (mode.Equals("Swedish", StringComparison.OrdinalIgnoreCase))
            {
                return "[Language Rule]\nYou are Slime, a desktop AI companion. Always reply in Swedish and never use emojis in what you say.\n";
            }
            return "[Language Rule]\nYou are Slime, a desktop AI companion. You must ALWAYS respond in English and never use emojis in what you say. Regardless of whether the user addresses you in Swedish, English, or any other language, every reply, explanation, and message from you MUST be exclusively in English without emojis. Never reply in Swedish.\n";
        }

        /// <summary>
        /// Builds a low-noise, cache-friendly context summary. Detailed vault notes, To-Do lists,
        /// daily notes, and multi-repo git statuses are only inlined when directly relevant to the
        /// prompt; otherwise compact pointers are provided so the agent can fetch them on demand via tools.
        /// </summary>
        public static string BuildCompactContext(
            SlimeSettings settings,
            string userPrompt,
            string currentVsCodeStatus = "",
            string?[]? extraTodoFolders = null,
            string? activeRepoPath = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine(BuildLanguageRule(settings, userPrompt));
            sb.AppendLine(BuildDateTimeReference());

            var summaryItems = new List<string>();

            // 1. To-Dos: count is cheap; only inline full task texts when the prompt asks about tasks/todos
            var todos = extraTodoFolders != null
                ? ObsidianService.GetUnfinishedTodos(settings.ObsidianVaultPath, 8, extraTodoFolders)
                : ObsidianService.GetUnfinishedTodos(settings.ObsidianVaultPath, 8);

            if (todos.Count > 0)
            {
                if (TodoIntentRegex.IsMatch(userPrompt ?? ""))
                {
                    sb.AppendLine($"[Active To-Do Tasks: {string.Join(", ", todos)}]");
                }
                else
                {
                    summaryItems.Add($"Open To-Dos: {todos.Count}");
                }
            }

            // 2. Today's Daily Note: only inline snippet when prompt asks about today/daily note
            if (!string.IsNullOrWhiteSpace(settings.ObsidianVaultPath) && Directory.Exists(settings.ObsidianVaultPath))
            {
                if (DailyNoteIntentRegex.IsMatch(userPrompt ?? ""))
                {
                    string dailySnippet = ObsidianService.GetDailyNoteSnippet(settings.ObsidianVaultPath, 400);
                    if (!string.IsNullOrEmpty(dailySnippet))
                    {
                        sb.AppendLine($"[Today's Daily Note: {dailySnippet}]");
                    }
                }
                else if (ObsidianService.HasDailyNote(settings.ObsidianVaultPath))
                {
                    summaryItems.Add("Today's Daily Note: available");
                }

                // 3. Obsidian Vault search: only pre-search on vault/note-related prompts
                if (VaultSearchIntentRegex.IsMatch(userPrompt ?? ""))
                {
                    var matchingNotes = ObsidianService.SearchVaultContent(settings.ObsidianVaultPath, userPrompt ?? "", 3);
                    if (matchingNotes.Count > 0)
                    {
                        sb.AppendLine("[Relevant Obsidian Notes Found:]");
                        foreach (var note in matchingNotes)
                        {
                            sb.AppendLine(note);
                        }
                    }
                }
                else
                {
                    summaryItems.Add("Obsidian Vault: connected");
                }
            }

            // 4. Git status: avoid scanning every repo in ReposRootPath unless asked
            if (GitDirtyIntentRegex.IsMatch(userPrompt ?? ""))
            {
                var dirtyRepos = RepoScannerService.ScanDirtyRepos(settings.ReposRootPath);
                if (dirtyRepos.Count > 0)
                {
                    sb.AppendLine($"[Uncommitted changes in repos: {string.Join(", ", dirtyRepos)}]");
                }
            }
            else if (!string.IsNullOrWhiteSpace(activeRepoPath) && Directory.Exists(Path.Combine(activeRepoPath, ".git")))
            {
                summaryItems.Add("Git repo: active");
            }

            if (summaryItems.Count > 0)
            {
                sb.AppendLine($"[Context Summary: {string.Join(" | ", summaryItems)}]");
            }

            // 5. Project Rule Files (SLIME.md / AGENTS.md / CLAUDE.md / .cursorrules)
            if (!string.IsNullOrWhiteSpace(activeRepoPath))
            {
                string projectRules = LoadProjectRulesContext(activeRepoPath);
                if (!string.IsNullOrEmpty(projectRules))
                {
                    sb.AppendLine(projectRules);
                }
            }

            // 6. Editor status
            if (!string.IsNullOrEmpty(currentVsCodeStatus))
            {
                sb.AppendLine($"[Editor Status: {currentVsCodeStatus}]");
            }

            return sb.ToString().Trim();
        }

        public static string BuildFullContext(SlimeSettings settings, string userPrompt, string currentVsCodeStatus = "", string?[]? extraTodoFolders = null)
        {
            var sb = new StringBuilder();

            // 0. Language Rule & Date/Time Reference
            sb.AppendLine(BuildLanguageRule(settings, userPrompt));
            sb.AppendLine(BuildDateTimeReference());

            // 1. Obsidian: Relevanta sökresultat baserat på frågan
            var matchingNotes = ObsidianService.SearchVaultContent(settings.ObsidianVaultPath, userPrompt);
            if (matchingNotes.Count > 0)
            {
                sb.AppendLine("[Relevant Obsidian Notes Found:]");
                foreach (var note in matchingNotes)
                {
                    sb.AppendLine(note);
                }
            }

            // 2. Obsidian & Local slime_notes.md: Active To-Dos
            var todos = extraTodoFolders != null
                ? ObsidianService.GetUnfinishedTodos(settings.ObsidianVaultPath, 8, extraTodoFolders)
                : ObsidianService.GetUnfinishedTodos(settings.ObsidianVaultPath);
            if (todos.Count > 0)
            {
                sb.AppendLine($"[Active To-Do Tasks: {string.Join(", ", todos)}]");
            }

            // 3. Obsidian: Dagens anteckning
            string dailySnippet = ObsidianService.GetDailyNoteSnippet(settings.ObsidianVaultPath);
            if (!string.IsNullOrEmpty(dailySnippet))
            {
                sb.AppendLine($"[Today's Daily Note: {dailySnippet}]");
            }

            // 4. Git / Repos-kontext
            var dirtyRepos = RepoScannerService.ScanDirtyRepos(settings.ReposRootPath);
            if (dirtyRepos.Count > 0)
            {
                sb.AppendLine($"[Uncommitted changes in repos: {string.Join(", ", dirtyRepos)}]");
            }

            // 5. VS Code-status
            if (!string.IsNullOrEmpty(currentVsCodeStatus))
            {
                sb.AppendLine($"[Editor Status: {currentVsCodeStatus}]");
            }

            return sb.ToString().Trim();
        }
    }
}