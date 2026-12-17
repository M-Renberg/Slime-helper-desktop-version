using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public class SlimeMemoryMessage
    {
        public string Role { get; set; } = "";
        public string Content { get; set; } = "";
    }

    public class SlimeReminder
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Message { get; set; } = "";
        public DateTimeOffset DueAt { get; set; }
        public string ThreadId { get; set; } = "General";
        public bool Fired { get; set; } = false;
    }

    public class WaitingOnItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..6];
        public string WhoOrProject { get; set; } = "";
        public string Description { get; set; } = "";
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
        public string ThreadId { get; set; } = "General";
        public bool Resolved { get; set; } = false;
    }

    public class SlimeScheduledTask
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Name { get; set; } = "";
        public string Schedule { get; set; } = "";
        public string Prompt { get; set; } = "";
        public string ThreadId { get; set; } = "General";
        public DateTimeOffset NextRunAt { get; set; }
        public DateTimeOffset? LastRunAt { get; set; }
        public bool Enabled { get; set; } = true;
    }

    public sealed record SlimeSkillSummary(
        string Name,
        string Description,
        string FilePath);

    public class SlimeBrainManager
    {
        private string _brainRootPath = "";
        private string _userFolder = "";
        private string _reposFolder = "";
        private string _memoryFolder = "";
        private string _subjectsFolder = ""; // FIX 1: Lade till variabeln här!
        private string _skillsFolder = "";
        private string _profilePath = "";
        private string _historyPath = "";
        private string _threadSummariesPath = "";
        private string _memoryBankPath = "";
        private string _remindersPath = "";
        private string _waitingOnPath = "";
        private string _scheduledTasksPath = "";

        public const int MaxHistoryMessagesPerThread = 24;

        /// <summary>
        /// Raised when older messages are evicted past MaxHistoryMessagesPerThread so a background
        /// LLM compaction/memory-extraction service can summarize and extract durable facts.
        /// </summary>
        public event Action<string, List<SlimeMemoryMessage>>? MessagesEvicted;

        private Dictionary<string, List<SlimeMemoryMessage>> _chatHistory = new();
        private Dictionary<string, string> _threadSummaries = new(StringComparer.OrdinalIgnoreCase);

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private readonly object _fileIoLock = new();

        private void WriteFileAtomically(string path, string content)
        {
            if (string.IsNullOrEmpty(path)) return;
            lock (_fileIoLock)
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, content);
                File.Move(tmp, path, overwrite: true);
            }
        }

        // Tål kommentarer och trailing commas (gamla repo_map.json hade en //-kommentar)
        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private string RepoMapPath => Path.Combine(_reposFolder, "repo_map.json");
        public string SkillsFolderPath => _skillsFolder;

        // Används av testerna (SlimeHelper.Checks): lägger hela hjärnan i en egen mapp så att
        // tester aldrig rör den riktiga hjärnan eller Obsidian-valvet.
        private readonly string? _brainRootOverride;

        public SlimeBrainManager(string? brainRootOverride = null)
        {
            _brainRootOverride = brainRootOverride;

            string obsidianPath = "";
            if (_brainRootOverride == null)
            {
                string settingsPath = SlimeSettings.ResolveSettingsPath();
                try
                {
                    if (File.Exists(settingsPath))
                    {
                        var jsonDoc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                        if (jsonDoc.RootElement.TryGetProperty("ObsidianVaultPath", out var obsProp))
                        {
                            obsidianPath = obsProp.GetString() ?? "";
                        }
                    }
                }
                catch { }
            }

            SetupPaths(obsidianPath);
            InitializeBrain();
            LoadHistory();
        }

        public void RelocateToObsidian(string vaultPath)
        {
            // Preserve repo bindings, memory bank nodes, and active reminders when relocating SlimeBrain
            var oldMap = LoadRepoMap();
            var oldMemory = LoadMemory();
            var oldReminders = LoadReminders();
            var oldWaiting = LoadWaitingOnItems();
            var oldScheduledTasks = LoadScheduledTasks();
            string oldSkillsFolder = _skillsFolder;

            SetupPaths(vaultPath);
            InitializeBrain();

            if (oldMap.Count > 0)
            {
                var newMap = LoadRepoMap();
                foreach (var kv in oldMap)
                {
                    if (!newMap.ContainsKey(kv.Key)) newMap[kv.Key] = kv.Value;
                }
                SaveRepoMap(newMap);
            }

            if (oldMemory.Nodes.Count > 0 || oldMemory.Facts.Count > 0 || !string.IsNullOrWhiteSpace(oldMemory.UserName))
            {
                var newMemory = LoadMemory();
                if ((string.IsNullOrWhiteSpace(newMemory.UserName) || newMemory.UserName == "Master") &&
                    !string.IsNullOrWhiteSpace(oldMemory.UserName))
                {
                    newMemory.UserName = oldMemory.UserName;
                }
                foreach (var node in oldMemory.Nodes)
                {
                    if (!newMemory.Nodes.Any(n => string.Equals(n.Key, node.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        newMemory.Nodes.Add(node);
                    }
                }
                foreach (var fact in oldMemory.Facts)
                {
                    if (!newMemory.Facts.Contains(fact))
                    {
                        newMemory.Facts.Add(fact);
                    }
                }
                SaveMemory(newMemory);
            }

            if (oldReminders.Count > 0)
            {
                var newReminders = LoadReminders();
                foreach (var rem in oldReminders.Where(r => !r.Fired))
                {
                    if (!newReminders.Any(r => r.Id == rem.Id))
                    {
                        newReminders.Add(rem);
                    }
                }
                SaveReminders(newReminders);
            }

            if (oldWaiting.Count > 0)
            {
                var newWaiting = LoadWaitingOnItems();
                foreach (var w in oldWaiting.Where(x => !x.Resolved))
                {
                    if (!newWaiting.Any(x => x.Id == w.Id))
                    {
                        newWaiting.Add(w);
                    }
                }
                SaveWaitingOnItems(newWaiting);
            }

            if (oldScheduledTasks.Count > 0)
            {
                var newTasks = LoadScheduledTasks();
                foreach (var t in oldScheduledTasks)
                {
                    if (!newTasks.Any(x => x.Id == t.Id))
                    {
                        newTasks.Add(t);
                    }
                }
                SaveScheduledTasks(newTasks);
            }

            if (!string.IsNullOrWhiteSpace(oldSkillsFolder) &&
                Directory.Exists(oldSkillsFolder) &&
                !string.Equals(oldSkillsFolder, _skillsFolder, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Directory.CreateDirectory(_skillsFolder);
                    foreach (var file in Directory.GetFiles(oldSkillsFolder, "*.md", SearchOption.TopDirectoryOnly))
                    {
                        string dest = Path.Combine(_skillsFolder, Path.GetFileName(file));
                        if (!File.Exists(dest)) File.Copy(file, dest);
                    }
                    foreach (var dir in Directory.GetDirectories(oldSkillsFolder))
                    {
                        string srcSkill = Path.Combine(dir, "SKILL.md");
                        if (!File.Exists(srcSkill)) continue;
                        string destDir = Path.Combine(_skillsFolder, Path.GetFileName(dir));
                        Directory.CreateDirectory(destDir);
                        string destSkill = Path.Combine(destDir, "SKILL.md");
                        if (!File.Exists(destSkill)) File.Copy(srcSkill, destSkill);
                    }
                }
                catch { }
            }

            LoadHistory();
        }

        private void SetupPaths(string obsidianVaultPath)
        {
            if (_brainRootOverride != null)
            {
                _brainRootPath = _brainRootOverride;
            }
            else if (!string.IsNullOrWhiteSpace(obsidianVaultPath) && Directory.Exists(obsidianVaultPath))
            {
                _brainRootPath = Path.Combine(obsidianVaultPath, "SlimeBrain");
            }
            else
            {
                string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _brainRootPath = Path.Combine(baseDir, "SlimeHelper", "SlimeBrain");
            }

            _userFolder = Path.Combine(_brainRootPath, "user");
            _reposFolder = Path.Combine(_brainRootPath, "repos");
            _memoryFolder = Path.Combine(_brainRootPath, "memory");
            _subjectsFolder = Path.Combine(_brainRootPath, "Subjects");
            _skillsFolder = Path.Combine(_brainRootPath, "skills");

            _profilePath = Path.Combine(_userFolder, "profile.json");
            _historyPath = Path.Combine(_memoryFolder, "chat_history.json");
            _threadSummariesPath = Path.Combine(_memoryFolder, "thread_summaries.json");
            _memoryBankPath = Path.Combine(_memoryFolder, "memory_bank.json");
            _remindersPath = Path.Combine(_memoryFolder, "reminders.json");
            _waitingOnPath = Path.Combine(_memoryFolder, "waiting_on.json");
            _scheduledTasksPath = Path.Combine(_memoryFolder, "scheduled_tasks.json");
        }

        private void InitializeBrain()
        {
            Directory.CreateDirectory(_userFolder);
            Directory.CreateDirectory(_reposFolder);
            Directory.CreateDirectory(_memoryFolder);
            Directory.CreateDirectory(_subjectsFolder);
            Directory.CreateDirectory(_skillsFolder);

            SeedDefaultSkillsIfEmpty();

            if (!File.Exists(RepoMapPath))
            {
                File.WriteAllText(RepoMapPath, "{}");
            }

            if (!File.Exists(_memoryBankPath) && !File.Exists(_profilePath))
            {
                SaveMemory(new SlimeMemory());
            }
            else if (!File.Exists(_memoryBankPath) && File.Exists(_profilePath))
            {
                // Migrate profile.json to memory_bank.json
                var mem = LoadMemory();
                SaveMemory(mem);
            }
        }

        // --- HISTORIK-HANTERING (Korttidsminne) ---

        private void LoadHistory()
        {
            try
            {
                if (File.Exists(_historyPath))
                {
                    string json = File.ReadAllText(_historyPath);
                    _chatHistory = JsonSerializer.Deserialize<Dictionary<string, List<SlimeMemoryMessage>>>(json) ?? new();
                }
                else
                {
                    _chatHistory = new();
                }
            }
            catch { _chatHistory = new(); }

            try
            {
                if (!string.IsNullOrEmpty(_threadSummariesPath) && File.Exists(_threadSummariesPath))
                {
                    string sumJson = File.ReadAllText(_threadSummariesPath);
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(sumJson);
                    _threadSummaries = loaded != null
                        ? new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                else
                {
                    _threadSummaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
            }
            catch { _threadSummaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); }
        }

        private void AppendToThreadSummary(string threadId, SlimeMemoryMessage evicted)
        {
            if (evicted.Role.Equals("System", StringComparison.OrdinalIgnoreCase)) return;
            string clean = evicted.Role == "Slime"
                ? SlimeToolManager.RemoveStatusLines(evicted.Content)
                : evicted.Content;
            if (string.IsNullOrWhiteSpace(clean)) return;

            string oneLine = clean.Replace("\r", " ").Replace("\n", " ").Trim();
            if (oneLine.Length > 180) oneLine = oneLine[..177] + "...";
            string entry = $"- {evicted.Role}: {oneLine}";

            if (_threadSummaries.TryGetValue(threadId, out var existing) && !string.IsNullOrWhiteSpace(existing))
            {
                string combined = existing.TrimEnd() + "\n" + entry;
                if (combined.Length > 1800)
                {
                    // Trim whole oldest lines rather than slicing mid-sentence
                    var lines = combined.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
                    while (lines.Count > 3 && string.Join("\n", lines).Length > 1800)
                    {
                        lines.RemoveAt(0);
                    }
                    combined = string.Join("\n", lines);
                }
                _threadSummaries[threadId] = combined;
            }
            else
            {
                _threadSummaries[threadId] = entry;
            }
        }

        public void SetThreadSummary(string threadId, string compactedSummary)
        {
            if (string.IsNullOrWhiteSpace(threadId) || string.IsNullOrWhiteSpace(compactedSummary)) return;
            _threadSummaries[threadId] = compactedSummary.Trim();
            SaveThreadSummaries();
        }

        private void SaveThreadSummaries()
        {
            try
            {
                WriteFileAtomically(_threadSummariesPath, JsonSerializer.Serialize(_threadSummaries, JsonOptions));
            }
            catch { }
        }

        public string GetThreadSummary(string threadId)
        {
            return _threadSummaries.TryGetValue(threadId, out var sum) ? sum : "";
        }

        /// <summary>
        /// Compacts older messages in the thread into the rolling thread summary, keeping only the most recent keepRecent messages.
        /// </summary>
        public string CompactThreadHistory(string threadId, int keepRecent = 6) =>
            CompactThreadHistoryWithRolled(threadId, keepRecent).Summary;

        /// <summary>
        /// Compacts older messages in the thread and also returns the rolled messages for optional LLM summarization.
        /// </summary>
        public (string Summary, List<SlimeMemoryMessage> RolledMessages) CompactThreadHistoryWithRolled(string threadId, int keepRecent = 6)
        {
            var rolled = new List<SlimeMemoryMessage>();
            if (!_chatHistory.TryGetValue(threadId, out var list) || list.Count <= keepRecent)
            {
                return (GetThreadSummary(threadId), rolled);
            }

            int toRoll = list.Count - Math.Max(2, keepRecent);
            for (int i = 0; i < toRoll; i++)
            {
                var msg = list[0];
                rolled.Add(msg);
                AppendToThreadSummary(threadId, msg);
                list.RemoveAt(0);
            }

            try
            {
                WriteFileAtomically(_historyPath, JsonSerializer.Serialize(_chatHistory, JsonOptions));
                SaveThreadSummaries();
            }
            catch { }

            return (GetThreadSummary(threadId), rolled);
        }

        public void SaveMessage(string threadId, string role, string content)
        {
            try
            {
                // Appens statusrader ("I edited X ✏️") sparas aldrig i hennes historik, annars härmar hon dem
                if (role == "Slime")
                {
                    content = SlimeToolManager.RemoveStatusLines(content);
                    if (string.IsNullOrWhiteSpace(content)) return;
                }

                if (!_chatHistory.ContainsKey(threadId))
                {
                    _chatHistory[threadId] = new List<SlimeMemoryMessage>();
                }

                _chatHistory[threadId].Add(new SlimeMemoryMessage { Role = role, Content = content });

                var evictedBatch = new List<SlimeMemoryMessage>();
                while (_chatHistory[threadId].Count > MaxHistoryMessagesPerThread)
                {
                    var evicted = _chatHistory[threadId][0];
                    _chatHistory[threadId].RemoveAt(0);
                    AppendToThreadSummary(threadId, evicted);
                    if (!evicted.Role.Equals("System", StringComparison.OrdinalIgnoreCase))
                    {
                        evictedBatch.Add(evicted);
                    }
                }

                WriteFileAtomically(_historyPath, JsonSerializer.Serialize(_chatHistory, JsonOptions));
                if (evictedBatch.Count > 0)
                {
                    SaveThreadSummaries();
                    try { MessagesEvicted?.Invoke(threadId, evictedBatch); } catch { }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save history: {ex.Message}");
            }
        }

        public string GetHistoryContext(string threadId, int maxMessages = 14)
        {
            var sb = new System.Text.StringBuilder();
            if (_threadSummaries.TryGetValue(threadId, out var summary) && !string.IsNullOrWhiteSpace(summary))
            {
                sb.AppendLine($"[Earlier Conversation Summary: {summary}]");
            }

            if (_chatHistory.ContainsKey(threadId) && _chatHistory[threadId].Count > 0)
            {
                var messages = _chatHistory[threadId].TakeLast(maxMessages);
                foreach (var msg in messages)
                {
                    // Städar även gammal historik som redan innehåller statusrader
                    string text = msg.Role == "Slime" ? SlimeToolManager.RemoveStatusLines(msg.Content) : msg.Content;
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    sb.AppendLine($"{msg.Role}: {text}");
                }
            }

            return sb.ToString().Trim();
        }

        public IReadOnlyList<SlimeMemoryMessage> GetHistoryMessages(string threadId)
        {
            if (_chatHistory.TryGetValue(threadId, out var list))
            {
                return list.ToList();
            }
            return Array.Empty<SlimeMemoryMessage>();
        }

        public Dictionary<string, string> GetBoundRepos() => LoadRepoMap();

        public List<string> GetAllThreads()
        {
            var threads = new HashSet<string>(_chatHistory.Keys, StringComparer.OrdinalIgnoreCase);
            threads.Add("General");
            foreach (var tag in LoadRepoMap().Keys)
            {
                threads.Add(tag);
            }
            return threads.OrderBy(t => t.Equals("General", StringComparison.OrdinalIgnoreCase) ? "0" : t).ToList();
        }

        // --- REPO & FAKTA-HANTERING ---

        /// <summary>Gör om "Test", "#Test" och " #test " till "#test".</summary>
        public static string NormalizeTag(string tag)
        {
            tag = (tag ?? "").Trim().ToLowerInvariant();
            if (!tag.StartsWith("#")) tag = "#" + tag;
            return tag;
        }

        private Dictionary<string, string> LoadRepoMap()
        {
            try
            {
                if (File.Exists(RepoMapPath))
                {
                    string json = File.ReadAllText(RepoMapPath);
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json, ReadOptions);
                    if (loaded != null)
                    {
                        // Skiftlägesokänslig + normaliserade nycklar
                        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var kv in loaded) map[NormalizeTag(kv.Key)] = kv.Value;
                        return map;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read repo_map.json: {ex.Message}");
            }
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private void SaveRepoMap(Dictionary<string, string> map)
        {
            WriteFileAtomically(RepoMapPath, JsonSerializer.Serialize(map, JsonOptions));
        }

        /// <summary>
        /// Hittar bundna repos som nämns i prompten, med eller utan inledande #
        /// ("#testrepo" och "testrepo" matchar båda). Returnerar tagg (t.ex. "#testrepo") + sökväg.
        /// </summary>
        public List<(string Tag, string Path)> GetBoundReposFromPrompt(string prompt)
        {
            var result = new List<(string Tag, string Path)>();
            if (string.IsNullOrWhiteSpace(prompt)) return result;

            var map = LoadRepoMap();
            if (map.Count == 0) return result;

            var words = prompt.Split(new[] { ' ', '\n', '\r', '\t', ',', '.', '?', '!', ':', ';', '(', ')', '"', '\'', '/', '\\' },
                                     StringSplitOptions.RemoveEmptyEntries);

            foreach (var word in words)
            {
                string tag = NormalizeTag(word); // lägger till # om det saknas, gemener

                if (map.TryGetValue(tag, out string? mappedPath)
                    && !string.IsNullOrEmpty(mappedPath)
                    && Directory.Exists(mappedPath)
                    && !result.Any(r => r.Path == mappedPath))
                {
                    result.Add((tag, mappedPath));
                }
            }
            return result;
        }

        public List<string> GetBoundPathsFromPrompt(string prompt)
        {
            return GetBoundReposFromPrompt(prompt).Select(r => r.Path).ToList();
        }

        /// <summary>
        /// Hittar det bundna repo som angiven mapp är roten för, eller ligger i. Längsta matchande sökväg vinner.
        /// Används av CLI:t: står du i en bunden mapp (eller en undermapp) vet Slime vilket repo du menar.
        /// </summary>
        public (string Tag, string Path)? FindBoundRepoForDirectory(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return null;

            char[] seps = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            string dirFull;
            try { dirFull = Path.GetFullPath(directory.Trim().Trim('"')).TrimEnd(seps); }
            catch { return null; }

            (string Tag, string Path)? best = null;

            foreach (var kv in LoadRepoMap())
            {
                if (string.IsNullOrWhiteSpace(kv.Value) || !Directory.Exists(kv.Value)) continue;

                string repoFull;
                try { repoFull = Path.GetFullPath(kv.Value).TrimEnd(seps); }
                catch { continue; }

                bool isSame = dirFull.Equals(repoFull, StringComparison.OrdinalIgnoreCase);
                bool isInside = dirFull.StartsWith(repoFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

                if ((isSame || isInside) && (best == null || repoFull.Length > best.Value.Path.Length))
                {
                    best = (kv.Key, repoFull);
                }
            }

            return best;
        }

        /// <summary>Binder en #tagg till en mapp. Returnerar Success=false med orsak om det misslyckas.</summary>
        public (bool Success, string Message) BindRepo(string tag, string path)
        {
            try
            {
                tag = NormalizeTag(tag);
                path = (path ?? "").Trim().Trim('"');

                if (tag == "#") return (false, "Empty tag");
                if (string.IsNullOrWhiteSpace(path)) return (false, "Empty path");

                string fullPath = Path.GetFullPath(path);
                if (!Directory.Exists(fullPath)) return (false, $"Folder not found: {fullPath}");

                // 1. Uppdatera repo_map.json
                var map = LoadRepoMap();
                map[tag] = fullPath;
                SaveRepoMap(map);

                // 2. Skapa en dedikerad mapp för repot inuti hjärnan
                string cleanFolderName = tag.Replace("#", "").Trim();
                string newRepoDir = Path.Combine(_reposFolder, cleanFolderName);

                if (!Directory.Exists(newRepoDir))
                {
                    Directory.CreateDirectory(newRepoDir);

                    string initialNote = $"# Slime Notes for {tag}\nLinked path: {fullPath}\n\n- [ ] Initialized the project in brain.";
                    File.WriteAllText(Path.Combine(newRepoDir, "notes.md"), initialNote);
                }

                return (true, tag);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to bind repo: {ex.Message}");
                return (false, ex.Message);
            }
        }

        // FIX 2: Hanterar @Subjects, General, repos OCH undermappar!
        // Returnerar true bara om anteckningen faktiskt sparades (så att appen inte påstår något falskt)
        public bool SaveRepoNote(string tag, string filename, string content)
        {
            try
            {
                string baseDir;
                if (tag.StartsWith("@"))
                {
                    // Ämnen/Subjects hamnar i "Subjects/ämnetsnamn/"
                    string cleanSubject = tag.Replace("@", "").Trim();
                    baseDir = Path.Combine(_subjectsFolder, cleanSubject);
                }
                else if (tag.Equals("General", StringComparison.OrdinalIgnoreCase))
                {
                    baseDir = Path.Combine(_brainRootPath, "Notes");
                }
                else
                {
                    string cleanFolderName = tag.Replace("#", "").Trim();
                    baseDir = Path.Combine(_reposFolder, cleanFolderName);
                }

                // Tillåt AI:n att skapa undermappar via filnamnet (t.ex. "settings/info.md")
                // Strip redundant leading tag folder prefix (e.g. "@BAM/file.md" or "bam/file.md" when already saving in Subjects/bam/)
                string cleanRelativePath = filename.Replace('\\', '/').TrimStart('/');
                if (!tag.Equals("General", StringComparison.OrdinalIgnoreCase))
                {
                    string rawTag = tag.Trim();
                    string bareTag = rawTag.TrimStart('@', '#').Trim();
                    if (!string.IsNullOrEmpty(rawTag) && cleanRelativePath.StartsWith(rawTag + "/", StringComparison.OrdinalIgnoreCase))
                        cleanRelativePath = cleanRelativePath[(rawTag.Length + 1)..];
                    else if (!string.IsNullOrEmpty(bareTag) && cleanRelativePath.StartsWith(bareTag + "/", StringComparison.OrdinalIgnoreCase))
                        cleanRelativePath = cleanRelativePath[(bareTag.Length + 1)..];
                }
                string fullPath = Path.GetFullPath(Path.Combine(baseDir, cleanRelativePath));

                // Säkerhet: Hoppa inte ur minnesmappen med ../
                // Jämförs med avslutande snedstreck, annars släpps syskonmappar med samma namnbörjan igenom ("pr" -> "pr2").
                string baseFull = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                  + Path.DirectorySeparatorChar;
                if (!fullPath.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase)) return false;

                if (!fullPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    fullPath += ".md";
                }

                Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? baseDir);
                File.WriteAllText(fullPath, content.Trim());
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save repo note: {ex.Message}");
                return false;
            }
        }

        // FIX 3: Hämtar rätt hjärn-sökväg beroende på om det är ett @Subject eller #Repo
        public string GetRepoBrainPath(string tag)
        {
            string dir = "";
            if (tag.StartsWith("@"))
            {
                string cleanSubject = tag.Replace("@", "").Trim();
                dir = Path.Combine(_subjectsFolder, cleanSubject);
            }
            else
            {
                string cleanFolderName = tag.Replace("#", "").Trim();
                dir = Path.Combine(_reposFolder, cleanFolderName);
            }
            return Directory.Exists(dir) ? dir : "";
        }

        /// <summary>
        /// Returns the General Notes folder inside SlimeBrain (located in the Obsidian vault if linked, or LocalAppData otherwise).
        /// </summary>
        public string GetGeneralNotesFolder()
        {
            string dir = Path.Combine(_brainRootPath, "Notes");
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>
        /// Resolves the target directory where slime_notes.md should be read/written for a given thread.
        /// Bound #repos write to their repository root; @subjects write to their subject folder; General writes to SlimeBrain/Notes.
        /// </summary>
        public string ResolveTodoFolder(string? activeThread = null)
        {
            if (!string.IsNullOrWhiteSpace(activeThread))
            {
                if (activeThread.StartsWith("@"))
                {
                    string cleanSubject = activeThread.Replace("@", "").Trim();
                    string subjectDir = Path.Combine(_subjectsFolder, cleanSubject);
                    Directory.CreateDirectory(subjectDir);
                    return subjectDir;
                }

                if (!activeThread.Equals("General", StringComparison.OrdinalIgnoreCase))
                {
                    var repoMap = LoadRepoMap();
                    string normTag = NormalizeTag(activeThread);
                    if (repoMap.TryGetValue(normTag, out var repoPath) && Directory.Exists(repoPath))
                    {
                        return repoPath;
                    }
                }
            }

            return GetGeneralNotesFolder();
        }

        /// <summary>
        /// Returns all candidate directories to scan for open "- [ ] " To-Do items for the current thread.
        /// </summary>
        public string[] GetTodoScanFolders(string? activeThread = null, string? obsidianVaultPath = null)
        {
            var folders = new List<string>();
            string primary = ResolveTodoFolder(activeThread);
            if (!string.IsNullOrWhiteSpace(primary)) folders.Add(primary);

            string generalNotes = GetGeneralNotesFolder();
            if (!folders.Contains(generalNotes, StringComparer.OrdinalIgnoreCase))
            {
                folders.Add(generalNotes);
            }

            if (!string.IsNullOrWhiteSpace(activeThread) && !activeThread.Equals("General", StringComparison.OrdinalIgnoreCase))
            {
                string brainRepo = GetRepoBrainPath(activeThread);
                if (!string.IsNullOrWhiteSpace(brainRepo) && !folders.Contains(brainRepo, StringComparer.OrdinalIgnoreCase))
                {
                    folders.Add(brainRepo);
                }
            }

            foreach (var repoPath in LoadRepoMap().Values)
            {
                if (!string.IsNullOrWhiteSpace(repoPath) && Directory.Exists(repoPath) && !folders.Contains(repoPath, StringComparer.OrdinalIgnoreCase))
                {
                    folders.Add(repoPath);
                }
            }

            if (!string.IsNullOrWhiteSpace(obsidianVaultPath) && Directory.Exists(obsidianVaultPath) && !folders.Contains(obsidianVaultPath, StringComparer.OrdinalIgnoreCase))
            {
                folders.Add(obsidianVaultPath);
            }

            return folders.ToArray();
        }

        /// <summary>
        /// Sparar en säkerhetskopia av en fil i hjärnan innan Slime ändrar eller skriver över den.
        /// Kopiorna får ändelsen .bak så att de inte hamnar i anteckningssökningen. De 50 senaste per repo sparas.
        /// Returnerar false om kopian inte kunde skapas (då ska filen inte röras).
        /// </summary>
        public bool BackupFile(string tag, string basePath, string fullPath)
        {
            try
            {
                string cleanTag = tag.Replace("#", "").Trim();
                string dir = Path.Combine(_reposFolder, cleanTag, "backups");
                Directory.CreateDirectory(dir);

                string rel = Path.GetRelativePath(basePath, fullPath).Replace('\\', '_').Replace('/', '_');
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");

                string target;
                int n = 0;
                do
                {
                    target = Path.Combine(dir, $"{stamp}{(n == 0 ? "" : "-" + n)}_{rel}.bak");
                    n++;
                } while (File.Exists(target));

                File.Copy(fullPath, target, false);
                try
                {
                    string relOriginal = Path.GetRelativePath(basePath, fullPath).Replace('\\', '/');
                    File.WriteAllText(target + ".meta", $"{fullPath}\n{relOriginal}");
                }
                catch { }

                var old = new DirectoryInfo(dir).GetFiles("*.bak")
                    .OrderByDescending(f => f.CreationTimeUtc)
                    .Skip(50);
                foreach (var f in old)
                {
                    try
                    {
                        f.Delete();
                        if (File.Exists(f.FullName + ".meta")) File.Delete(f.FullName + ".meta");
                    }
                    catch { }
                }

                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to back up file: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Restores the most recently backed-up file for the given repository tag and removes the consumed backup.
        /// </summary>
        public (bool Success, string RestoredRelativePath, string Message) UndoLastFileChange(string tag, string? repoBasePath = null)
        {
            try
            {
                string cleanTag = (tag ?? "").Replace("#", "").Trim();
                if (string.IsNullOrWhiteSpace(cleanTag) || cleanTag.Equals("General", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "", "Switch to a bound #repo thread to undo code changes.");
                }

                string dir = Path.Combine(_reposFolder, cleanTag, "backups");
                if (!Directory.Exists(dir))
                {
                    return (false, "", $"No backups found for #{cleanTag}.");
                }

                var latestBak = new DirectoryInfo(dir).GetFiles("*.bak")
                    .OrderByDescending(f => f.CreationTimeUtc)
                    .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

                if (latestBak == null)
                {
                    return (false, "", $"No backups available to undo in #{cleanTag}.");
                }

                string metaFile = latestBak.FullName + ".meta";
                string? targetFullPath = null;
                string restoredRel = "";

                if (File.Exists(metaFile))
                {
                    string[] lines = File.ReadAllLines(metaFile);
                    if (lines.Length > 0 && !string.IsNullOrWhiteSpace(lines[0]))
                    {
                        targetFullPath = lines[0].Trim();
                    }
                    if (lines.Length > 1 && !string.IsNullOrWhiteSpace(lines[1]))
                    {
                        restoredRel = lines[1].Trim();
                    }
                }

                if (string.IsNullOrWhiteSpace(targetFullPath))
                {
                    string? basePath = repoBasePath;
                    if (string.IsNullOrWhiteSpace(basePath))
                    {
                        var map = LoadRepoMap();
                        map.TryGetValue(NormalizeTag(cleanTag), out basePath);
                    }

                    if (string.IsNullOrWhiteSpace(basePath) || !Directory.Exists(basePath))
                    {
                        return (false, "", $"Could not resolve workspace path for #{cleanTag}.");
                    }

                    string stem = Path.GetFileNameWithoutExtension(latestBak.Name);
                    int underscore = stem.IndexOf('_');
                    string flatRel = underscore >= 0 ? stem[(underscore + 1)..] : stem;
                    restoredRel = flatRel;
                    targetFullPath = Path.Combine(basePath, flatRel);
                }

                if (string.IsNullOrWhiteSpace(restoredRel))
                {
                    restoredRel = Path.GetFileName(targetFullPath);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetFullPath)!);
                File.Copy(latestBak.FullName, targetFullPath, overwrite: true);

                try { latestBak.Delete(); } catch { }
                try { if (File.Exists(metaFile)) File.Delete(metaFile); } catch { }

                return (true, restoredRel, $"Restored '{restoredRel}' from backup.");
            }
            catch (Exception ex)
            {
                return (false, "", $"Undo failed: {ex.Message}");
            }
        }

        public SlimeMemory LoadMemory()
        {
            SlimeMemory? loaded = null;
            try
            {
                if (File.Exists(_memoryBankPath))
                {
                    string json = File.ReadAllText(_memoryBankPath);
                    loaded = JsonSerializer.Deserialize<SlimeMemory>(json, ReadOptions);
                }
                else if (File.Exists(_profilePath))
                {
                    string json = File.ReadAllText(_profilePath);
                    loaded = JsonSerializer.Deserialize<SlimeMemory>(json, ReadOptions);
                }
                else
                {
                    // Check temp memory if migration needed
                    string tempMem = Path.Combine(Path.GetTempPath(), "slime_memory.json");
                    if (File.Exists(tempMem))
                    {
                        string json = File.ReadAllText(tempMem);
                        loaded = JsonSerializer.Deserialize<SlimeMemory>(json, ReadOptions);
                    }
                }
            }
            catch { }

            var memory = loaded ?? new SlimeMemory();
            string sanitized = SlimeMemory.SanitizeUserName(memory.UserName);
            if (!string.IsNullOrEmpty(sanitized))
            {
                memory.UserName = sanitized;
            }
            else if (!string.Equals(memory.UserName, "Master", StringComparison.Ordinal))
            {
                memory.UserName = "Master";
            }
            return memory;
        }

        public void SaveMemory(SlimeMemory memory)
        {
            try
            {
                string json = JsonSerializer.Serialize(memory, JsonOptions);
                WriteFileAtomically(_memoryBankPath, json);
                WriteFileAtomically(_profilePath, json);
            }
            catch { }
        }

        /// <summary>
        /// Saves or updates a memory node in Slime's memory network.
        /// </summary>
        public (bool Success, string Message, MemoryNode? Node) RememberFact(
            string key,
            string content,
            MemoryCategory category = MemoryCategory.Fact,
            List<string>? tags = null,
            string? repoTag = null,
            int importance = 3)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content))
                {
                    return (false, "Key and content cannot be empty", null);
                }

                var memory = LoadMemory();
                var node = new MemoryNode
                {
                    Key = key.Trim(),
                    Content = content.Trim(),
                    Category = category,
                    Tags = tags ?? new List<string>(),
                    RelatedRepoOrTag = string.IsNullOrWhiteSpace(repoTag) ? null : NormalizeTag(repoTag),
                    Importance = Math.Clamp(importance, 1, 5)
                };

                var saved = memory.AddOrUpdateNode(node);

                // Keep profile UserName in sync when saving a user_name / name fact
                if (key.Trim().ToLowerInvariant() is "user_name" or "username" or "name" or "owner_name")
                {
                    string candidate = SlimeMemory.SanitizeUserName(content);
                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        memory.UserName = candidate;
                    }
                }

                SaveMemory(memory);
                return (true, $"Remembered '{saved.Key}'", saved);
            }
            catch (Exception ex)
            {
                return (false, ex.Message, null);
            }
        }

        /// <summary>
        /// Connects two memory nodes with a directed relation edge.
        /// </summary>
        public (bool Success, string Message) ConnectMemories(string fromKey, string toKey, string relationType = "relates_to")
        {
            try
            {
                var memory = LoadMemory();
                bool ok = memory.ConnectNodes(fromKey, toKey, relationType);
                if (ok)
                {
                    SaveMemory(memory);
                    return (true, $"Connected {fromKey} -> {relationType} -> {toKey}");
                }
                return (false, $"Could not connect nodes (one or both keys may not exist: '{fromKey}', '{toKey}')");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        /// <summary>
        /// Forgets/removes a memory node from the memory network.
        /// </summary>
        public (bool Success, string Message) ForgetMemory(string key)
        {
            try
            {
                var memory = LoadMemory();
                bool ok = memory.RemoveNode(key);
                if (ok)
                {
                    SaveMemory(memory);
                    return (true, $"Forgot memory '{key}'");
                }
                return (false, $"Memory '{key}' was not found");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        /// <summary>
        /// Searches the memory network for relevant nodes.
        /// </summary>
        public List<MemoryNode> FindMemories(string query, string? repoTag = null, int limit = 5)
        {
            var memory = LoadMemory();
            return memory.SearchNodes(query, repoTag, limit);
        }

        /// <summary>
        /// Generates a structured context block representing relevant memories and their network connections for a prompt.
        /// </summary>
        public string GetMemoryNetworkContext(string prompt, string? activeThread = null, int limit = 5)
        {
            var memory = LoadMemory();
            if (memory.Nodes.Count == 0 && memory.Facts.Count == 0) return "";

            string? repoTag = !string.IsNullOrWhiteSpace(activeThread) && activeThread.StartsWith("#") ? activeThread : null;
            var relevantNodes = memory.SearchNodes(prompt, repoTag, limit);

            if (relevantNodes.Count == 0)
            {
                relevantNodes = memory.Nodes
                    .Where(n => n.Importance >= 4 || (repoTag != null && string.Equals(n.RelatedRepoOrTag, NormalizeTag(repoTag), StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(n => n.Importance)
                    .Take(3)
                    .ToList();
            }

            if (relevantNodes.Count == 0 && memory.Facts.Count == 0) return "";

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[Slime Memory Bank]");

            if (!string.IsNullOrWhiteSpace(memory.UserName) && memory.UserName != "Master")
            {
                sb.AppendLine($"User Name: {memory.UserName}");
            }

            var printedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var node in relevantNodes)
            {
                printedKeys.Add(node.Key);
                string tagStr = node.Tags.Count > 0 ? $" (Tags: {string.Join(", ", node.Tags)})" : "";
                string repoStr = !string.IsNullOrEmpty(node.RelatedRepoOrTag) ? $" [{node.RelatedRepoOrTag}]" : "";
                sb.AppendLine($"- [{node.Category}]{repoStr} {node.Key}: {node.Content}{tagStr}");

                foreach (var rel in node.Relations)
                {
                    var target = memory.Nodes.FirstOrDefault(n => string.Equals(n.Key, rel.TargetKey, StringComparison.OrdinalIgnoreCase));
                    if (target != null)
                    {
                        sb.AppendLine($"  ↳ {rel.RelationType} -> {target.Key}: {target.Content}");
                        printedKeys.Add(target.Key);
                    }
                    else
                    {
                        sb.AppendLine($"  ↳ {rel.RelationType} -> {rel.TargetKey}");
                    }
                }
            }

            var remainingFacts = memory.Facts.Where(f => !relevantNodes.Any(n => n.Content == f)).Take(3).ToList();
            if (remainingFacts.Count > 0)
            {
                foreach (var f in remainingFacts)
                {
                    sb.AppendLine($"- [Fact] {f}");
                }
            }

            return sb.ToString().TrimEnd();
        }

        // --- PERSISTENT REMINDERS & TIMERS ---

        public List<SlimeReminder> LoadReminders()
        {
            try
            {
                if (!string.IsNullOrEmpty(_remindersPath) && File.Exists(_remindersPath))
                {
                    string json = File.ReadAllText(_remindersPath);
                    return JsonSerializer.Deserialize<List<SlimeReminder>>(json, ReadOptions) ?? new List<SlimeReminder>();
                }
            }
            catch { }
            return new List<SlimeReminder>();
        }

        public void SaveReminders(List<SlimeReminder> reminders)
        {
            try
            {
                WriteFileAtomically(_remindersPath, JsonSerializer.Serialize(reminders, JsonOptions));
            }
            catch { }
        }

        /// <summary>
        /// Parses a relative duration ("in 20m", "20 min", "om 15 minuter", "1h 30m", "2 hours", "45s")
        /// or flexible date/time ("14:30", "today 16.00", "imorgon kl 09:00", "friday 14:00").
        /// </summary>
        public static bool TryParseReminderDueTime(string whenText, out DateTimeOffset dueAt, DateTimeOffset? nowOverride = null)
        {
            var now = nowOverride ?? DateTimeOffset.Now;
            dueAt = now;
            if (string.IsNullOrWhiteSpace(whenText)) return false;

            string cleaned = whenText.Trim();

            // 1. Check relative duration expressions: e.g. "20m", "in 20 minutes", "om 15 min", "1h 30m", "2 timmar"
            var durMatches = Regex.Matches(
                cleaned,
                @"(?<val>\d+)\s*(?<unit>h|hr|hrs|hour|hours|tim|timme|timmar|m|min|mins|minute|minutes|minut|minuter|s|sec|secs|second|seconds|sek|sekund|sekunder)\b",
                RegexOptions.IgnoreCase);

            bool looksLikeClockTime = Regex.IsMatch(cleaned, @"\b\d{1,2}[:.]\d{2}\b");
            if (durMatches.Count > 0 && !looksLikeClockTime)
            {
                TimeSpan total = TimeSpan.Zero;
                foreach (Match dm in durMatches)
                {
                    if (!int.TryParse(dm.Groups["val"].Value, out int amount) || amount <= 0) continue;
                    string u = dm.Groups["unit"].Value.ToLowerInvariant();
                    if (u.StartsWith("h") || u.StartsWith("tim"))
                        total += TimeSpan.FromHours(amount);
                    else if (u.StartsWith("m"))
                        total += TimeSpan.FromMinutes(amount);
                    else if (u.StartsWith("s"))
                        total += TimeSpan.FromSeconds(amount);
                }

                if (total > TimeSpan.Zero)
                {
                    dueAt = now.Add(total);
                    return true;
                }
            }

            // 2. Plain integer minutes e.g. "25"
            if (int.TryParse(cleaned, out int plainMinutes) && plainMinutes is >= 1 and <= 24 * 60)
            {
                dueAt = now.AddMinutes(plainMinutes);
                return true;
            }

            // 3. Fall back to TryParseFlexibleDateTime (supports "14:30", "tomorrow 10:00", "imorgon kl 09.00", etc.)
            if (SlimeToolManager.TryParseFlexibleDateTime(cleaned, out var parsedDate, now))
            {
                // If bare time was given and is already in the past today, roll to tomorrow
                if (parsedDate <= now && Regex.IsMatch(cleaned, @"^(?:kl\.?\s*)?\d{1,2}[:.]\d{2}$", RegexOptions.IgnoreCase))
                {
                    parsedDate = parsedDate.AddDays(1);
                }
                dueAt = parsedDate;
                return true;
            }

            return false;
        }

        public static (string WhenPart, string MessagePart) SplitReminderCommand(string remainder)
        {
            if (string.IsNullOrWhiteSpace(remainder)) return ("", "");
            string text = remainder.Trim();

            if (text.Contains('|'))
            {
                var split = text.Split('|', 2, StringSplitOptions.TrimEntries);
                return (split[0], split.Length > 1 ? split[1] : "");
            }

            // Match multi-word time prefixes:
            // e.g. "in 20m ...", "om 15 minuter ...", "1h 30m ...", "tomorrow 14:00 ...", "imorgon kl 09.30 ...", "today at 16:00 ...", "14:30 ..."
            var prefixMatch = Regex.Match(
                text,
                @"^(?<when>(?:(?:in|om)\s+)?(?:\d+\s*(?:h|hr|hrs|hour|hours|tim|timme|timmar|m|min|mins|minute|minutes|minut|minuter|s|sec|secs|second|seconds|sek|sekund|sekunder)\s*)+|(?:(?:today|idag|tomorrow|imorgon|i\s+morgon|övermorgon|monday|tuesday|wednesday|thursday|friday|saturday|sunday|måndag|tisdag|onsdag|torsdag|fredag|lördag|söndag)\s+)?(?:(?:at|kl\.?)\s*)?\d{1,2}[:.]\d{2}(?:\s*(?:am|pm))?|\d+)\s+(?<msg>.+)$",
                RegexOptions.IgnoreCase);

            if (prefixMatch.Success)
            {
                return (prefixMatch.Groups["when"].Value.Trim(), prefixMatch.Groups["msg"].Value.Trim());
            }

            var fallback = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            return (fallback[0], fallback.Length > 1 ? fallback[1].Trim() : "");
        }

        public (bool Success, string Message, SlimeReminder? Reminder) AddReminder(
            string whenText,
            string? reminderText,
            string threadId = "General",
            DateTimeOffset? nowOverride = null)
        {
            string cleanMessage = string.IsNullOrWhiteSpace(reminderText)
                ? "Reminder"
                : reminderText.Trim();

            if (!TryParseReminderDueTime(whenText, out var dueAt, nowOverride))
                return (false, $"Could not parse reminder time '{whenText}'. Use e.g. '20m', '1h 30m', '14:30', or 'tomorrow 09:00'.", null);

            var list = LoadReminders().Where(r => !r.Fired).ToList();
            var reminder = new SlimeReminder
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Message = cleanMessage,
                DueAt = dueAt,
                ThreadId = string.IsNullOrWhiteSpace(threadId) ? "General" : threadId,
                Fired = false
            };

            list.Add(reminder);
            SaveReminders(list);
            return (true, $"Reminder set for {dueAt:yyyy-MM-dd HH:mm}: \"{reminder.Message}\"", reminder);
        }

        public List<SlimeReminder> GetActiveReminders()
        {
            return LoadReminders()
                .Where(r => !r.Fired)
                .OrderBy(r => r.DueAt)
                .ToList();
        }

        public List<SlimeReminder> PopDueReminders(DateTimeOffset? nowOverride = null)
        {
            var now = nowOverride ?? DateTimeOffset.Now;
            var all = LoadReminders();
            var due = all.Where(r => !r.Fired && r.DueAt <= now).OrderBy(r => r.DueAt).ToList();
            if (due.Count == 0) return [];

            foreach (var r in due)
            {
                r.Fired = true;
            }

            // Keep only unfired reminders on disk so file stays clean
            SaveReminders(all.Where(r => !r.Fired).ToList());
            return due;
        }

        // --- PERSISTENT SCHEDULED TASKS (CRONS & BRIEFINGS) ---

        public List<SlimeScheduledTask> LoadScheduledTasks()
        {
            try
            {
                if (!string.IsNullOrEmpty(_scheduledTasksPath) && File.Exists(_scheduledTasksPath))
                {
                    string json = File.ReadAllText(_scheduledTasksPath);
                    return JsonSerializer.Deserialize<List<SlimeScheduledTask>>(json, ReadOptions) ?? new List<SlimeScheduledTask>();
                }
            }
            catch { }
            return new List<SlimeScheduledTask>();
        }

        public void SaveScheduledTasks(List<SlimeScheduledTask> tasks)
        {
            try
            {
                WriteFileAtomically(_scheduledTasksPath, JsonSerializer.Serialize(tasks, JsonOptions));
            }
            catch { }
        }

        /// <summary>
        /// Parses recurring schedule expressions in English, Swedish, or basic 5-field cron syntax
        /// and returns a normalized schedule string along with the next future occurrence.
        /// </summary>
        public static bool TryParseTaskSchedule(
            string scheduleText,
            out string normalizedSchedule,
            out DateTimeOffset nextRunAt,
            DateTimeOffset? nowOverride = null)
        {
            var now = nowOverride ?? DateTimeOffset.Now;
            normalizedSchedule = "";
            nextRunAt = now;
            if (string.IsNullOrWhiteSpace(scheduleText)) return false;

            string raw = scheduleText.Trim();
            string lower = raw.ToLowerInvariant();

            // 1. Interval schedules: "hourly", "every 30m", "every 2h", "varje 30 min", "var 2 timmar"
            if (lower is "hourly" or "every hour" or "varje timme" or "var timme")
            {
                normalizedSchedule = "every 1h";
                nextRunAt = now.AddHours(1);
                return true;
            }

            var intervalMatch = Regex.Match(
                lower,
                @"^(?:every|varje|var)\s+(?<val>\d+)\s*(?<unit>h|hr|hrs|hour|hours|tim|timme|timmar|m|min|mins|minute|minutes|minut|minuter)$",
                RegexOptions.IgnoreCase);
            if (intervalMatch.Success && int.TryParse(intervalMatch.Groups["val"].Value, out int intervalVal) && intervalVal > 0)
            {
                string unit = intervalMatch.Groups["unit"].Value;
                bool isHours = unit.StartsWith("h") || unit.StartsWith("tim");
                int totalMinutes = isHours ? intervalVal * 60 : intervalVal;
                if (totalMinutes < 5) totalMinutes = 5; // Guard against runaway spam
                normalizedSchedule = isHours ? $"every {intervalVal}h" : $"every {totalMinutes}m";
                nextRunAt = now.AddMinutes(totalMinutes);
                return true;
            }

            // 2. Basic 5-field cron: "M H * * DOW" (e.g. "30 8 * * 1-5", "0 9 * * *", "0 15 * * 5")
            var cronParts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cronParts.Length == 5 &&
                int.TryParse(cronParts[0], out int cronMin) && cronMin is >= 0 and <= 59 &&
                int.TryParse(cronParts[1], out int cronHour) && cronHour is >= 0 and <= 23 &&
                cronParts[2] == "*" && cronParts[3] == "*")
            {
                string dow = cronParts[4];
                if (dow == "*")
                {
                    normalizedSchedule = $"daily {cronHour:D2}:{cronMin:D2}";
                    nextRunAt = NextOccurrenceForDays(now, cronHour, cronMin, AllDays);
                    return true;
                }
                if (dow is "1-5" or "MON-FRI" or "mon-fri")
                {
                    normalizedSchedule = $"weekdays {cronHour:D2}:{cronMin:D2}";
                    nextRunAt = NextOccurrenceForDays(now, cronHour, cronMin, WeekdayDays);
                    return true;
                }
                if (dow is "0,6" or "6,0" or "6,7" or "SAT,SUN" or "sat,sun")
                {
                    normalizedSchedule = $"weekends {cronHour:D2}:{cronMin:D2}";
                    nextRunAt = NextOccurrenceForDays(now, cronHour, cronMin, WeekendDays);
                    return true;
                }
                if (int.TryParse(dow, out int dowNum) && dowNum is >= 0 and <= 7)
                {
                    DayOfWeek targetDay = (DayOfWeek)(dowNum % 7);
                    normalizedSchedule = $"{targetDay.ToString().ToLowerInvariant()}s {cronHour:D2}:{cronMin:D2}";
                    nextRunAt = NextOccurrenceForDays(now, cronHour, cronMin, [targetDay]);
                    return true;
                }
            }

            // 3. Natural language recurring schedules with HH:mm (or HH.mm)
            var timeMatch = Regex.Match(lower, @"\b(?:kl\.?\s*|at\s+)?(?<h>\d{1,2})[:.](?<m>\d{2})\b");
            if (!timeMatch.Success) return false;

            if (!int.TryParse(timeMatch.Groups["h"].Value, out int hour) || hour is < 0 or > 23 ||
                !int.TryParse(timeMatch.Groups["m"].Value, out int minute) || minute is < 0 or > 59)
            {
                return false;
            }

            if (Regex.IsMatch(lower, @"\b(weekdays?|vardag(ar)?|mån-fre|mon-fri)\b"))
            {
                normalizedSchedule = $"weekdays {hour:D2}:{minute:D2}";
                nextRunAt = NextOccurrenceForDays(now, hour, minute, WeekdayDays);
                return true;
            }

            if (Regex.IsMatch(lower, @"\b(weekends?|helg(er)?|lör-sön|sat-sun)\b"))
            {
                normalizedSchedule = $"weekends {hour:D2}:{minute:D2}";
                nextRunAt = NextOccurrenceForDays(now, hour, minute, WeekendDays);
                return true;
            }

            if (Regex.IsMatch(lower, @"\b(daily|every\s+day|dagligen|varje\s+dag)\b"))
            {
                normalizedSchedule = $"daily {hour:D2}:{minute:D2}";
                nextRunAt = NextOccurrenceForDays(now, hour, minute, AllDays);
                return true;
            }

            DayOfWeek? specificDay = ParseDayOfWeekToken(lower);
            if (specificDay.HasValue)
            {
                normalizedSchedule = $"{specificDay.Value.ToString().ToLowerInvariant()}s {hour:D2}:{minute:D2}";
                nextRunAt = NextOccurrenceForDays(now, hour, minute, [specificDay.Value]);
                return true;
            }

            return false;
        }

        private static readonly DayOfWeek[] AllDays =
        [
            DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday,
            DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday
        ];

        private static readonly DayOfWeek[] WeekdayDays =
        [
            DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday
        ];

        private static readonly DayOfWeek[] WeekendDays =
        [
            DayOfWeek.Saturday, DayOfWeek.Sunday
        ];

        private static DayOfWeek? ParseDayOfWeekToken(string lower)
        {
            if (Regex.IsMatch(lower, @"\b(mondays?|måndag(ar)?)\b")) return DayOfWeek.Monday;
            if (Regex.IsMatch(lower, @"\b(tuesdays?|tisdag(ar)?)\b")) return DayOfWeek.Tuesday;
            if (Regex.IsMatch(lower, @"\b(wednesdays?|onsdag(ar)?)\b")) return DayOfWeek.Wednesday;
            if (Regex.IsMatch(lower, @"\b(thursdays?|torsdag(ar)?)\b")) return DayOfWeek.Thursday;
            if (Regex.IsMatch(lower, @"\b(fridays?|fredag(ar)?)\b")) return DayOfWeek.Friday;
            if (Regex.IsMatch(lower, @"\b(saturdays?|lördag(ar)?)\b")) return DayOfWeek.Saturday;
            if (Regex.IsMatch(lower, @"\b(sundays?|söndag(ar)?)\b")) return DayOfWeek.Sunday;
            return null;
        }

        private static DateTimeOffset NextOccurrenceForDays(DateTimeOffset now, int hour, int minute, DayOfWeek[] allowedDays)
        {
            for (int dayOffset = 0; dayOffset <= 7; dayOffset++)
            {
                var date = now.Date.AddDays(dayOffset);
                if (!allowedDays.Contains(date.DayOfWeek)) continue;

                var candidate = new DateTimeOffset(date.Year, date.Month, date.Day, hour, minute, 0, now.Offset);
                if (candidate > now)
                {
                    return candidate;
                }
            }

            return now.AddDays(1);
        }

        public (bool Success, string Message, SlimeScheduledTask? Task) AddScheduledTask(
            string scheduleText,
            string prompt,
            string? name = null,
            string threadId = "General",
            DateTimeOffset? nowOverride = null)
        {
            if (string.IsNullOrWhiteSpace(prompt))
                return (false, "Scheduled task prompt cannot be empty.", null);

            if (!TryParseTaskSchedule(scheduleText, out string normalized, out var nextRunAt, nowOverride))
                return (false, $"Could not parse schedule '{scheduleText}'. Use e.g. 'weekdays 08:30', 'daily 09:00', 'fridays 15:00', 'every 2h', or '30 8 * * 1-5'.", null);

            string cleanPrompt = prompt.Trim();
            string cleanName = string.IsNullOrWhiteSpace(name)
                ? (cleanPrompt.Length > 40 ? cleanPrompt[..37].TrimEnd() + "..." : cleanPrompt)
                : name.Trim();

            var tasks = LoadScheduledTasks();
            var task = new SlimeScheduledTask
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Name = cleanName,
                Schedule = normalized,
                Prompt = cleanPrompt,
                ThreadId = string.IsNullOrWhiteSpace(threadId) ? "General" : threadId,
                NextRunAt = nextRunAt,
                Enabled = true
            };

            tasks.Add(task);
            SaveScheduledTasks(tasks);
            return (true, $"Scheduled '{task.Name}' ({task.Schedule}, next run {task.NextRunAt:yyyy-MM-dd HH:mm}).", task);
        }

        public List<SlimeScheduledTask> GetScheduledTasks()
        {
            return LoadScheduledTasks()
                .OrderBy(t => t.NextRunAt)
                .ToList();
        }

        public (bool Success, string Message) DeleteScheduledTask(string target)
        {
            if (string.IsNullOrWhiteSpace(target))
                return (false, "Specify a scheduled task ID or name keyword to delete.");

            string needle = target.Trim();
            var tasks = LoadScheduledTasks();
            var match = tasks.FirstOrDefault(t => string.Equals(t.Id, needle, StringComparison.OrdinalIgnoreCase))
                        ?? tasks.FirstOrDefault(t =>
                            t.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                            t.Prompt.Contains(needle, StringComparison.OrdinalIgnoreCase));

            if (match == null)
                return (false, $"No scheduled task matched '{needle}'.");

            tasks.Remove(match);
            SaveScheduledTasks(tasks);
            return (true, $"Deleted scheduled task '{match.Name}' ({match.Id}).");
        }

        public List<SlimeScheduledTask> PopDueScheduledTasks(DateTimeOffset? nowOverride = null, int maxToPop = 1)
        {
            var now = nowOverride ?? DateTimeOffset.Now;
            var all = LoadScheduledTasks();
            var due = all
                .Where(t => t.Enabled && t.NextRunAt <= now)
                .OrderBy(t => t.NextRunAt)
                .Take(Math.Max(1, maxToPop))
                .ToList();

            if (due.Count == 0) return [];

            foreach (var task in due)
            {
                task.LastRunAt = now;
                if (TryParseTaskSchedule(task.Schedule, out _, out var nextRun, now))
                {
                    task.NextRunAt = nextRun;
                }
                else
                {
                    task.Enabled = false;
                }
            }

            SaveScheduledTasks(all);
            return due;
        }

        // --- ON-DEMAND MARKDOWN SKILLS (SlimeBrain/skills/) ---

        private void SeedDefaultSkillsIfEmpty()
        {
            if (string.IsNullOrWhiteSpace(_skillsFolder) || !Directory.Exists(_skillsFolder)) return;
            try
            {
                if (Directory.GetFiles(_skillsFolder, "*.md", SearchOption.AllDirectories).Length > 0)
                    return;

                SaveSkill(
                    "morning-briefing",
                    "Compile a concise weekday morning briefing covering calendar, open PRs, unanswered Slack messages, and today's daily note.",
                    "# Morning Briefing Skill\n\n" +
                    "When asked for a morning briefing:\n" +
                    "1. Call `get_calendar_events` (days: 1) to check today's meetings.\n" +
                    "2. Call `get_open_prs` and `get_slack_unanswered` (hours: 24) for pending team items.\n" +
                    "3. Call `get_daily_note` and `get_todos` to surface top priorities.\n" +
                    "4. Present a scannable bullet-point summary with the 3 most important actions first.");

                SaveSkill(
                    "pr-review",
                    "Structured code review checklist for inspecting diffs, risks, and missing tests in a repository.",
                    "# PR Review Skill\n\n" +
                    "When asked to review changes or a PR:\n" +
                    "1. Run `git_status` and `git_diff` to inspect modified files.\n" +
                    "2. Check for concurrency/thread-safety bugs, unhandled errors, security/path issues, and resource leaks.\n" +
                    "3. Group findings by severity (High / Medium / Low) with exact file names and concrete fixes.");
            }
            catch { }
        }

        public List<SlimeSkillSummary> ListSkills()
        {
            var results = new List<SlimeSkillSummary>();
            if (string.IsNullOrWhiteSpace(_skillsFolder) || !Directory.Exists(_skillsFolder))
                return results;

            var files = new List<string>();
            try
            {
                files.AddRange(Directory.GetFiles(_skillsFolder, "*.md", SearchOption.TopDirectoryOnly));
                foreach (var dir in Directory.GetDirectories(_skillsFolder))
                {
                    string skillMd = Path.Combine(dir, "SKILL.md");
                    if (File.Exists(skillMd)) files.Add(skillMd);
                }
            }
            catch { }

            foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    string content = File.ReadAllText(file);
                    string fallbackName = Path.GetFileName(file).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetFileName(Path.GetDirectoryName(file) ?? "skill")
                        : Path.GetFileNameWithoutExtension(file);

                    var (name, desc) = ParseSkillMetadata(content, fallbackName);
                    results.Add(new SlimeSkillSummary(name, desc, file));
                }
                catch { }
            }

            return results.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static (string Name, string Description) ParseSkillMetadata(string content, string fallbackName)
        {
            string name = fallbackName;
            string description = "";

            if (content.StartsWith("---"))
            {
                int endIdx = content.IndexOf("\n---", 3, StringComparison.Ordinal);
                if (endIdx > 3)
                {
                    string fm = content[3..endIdx];
                    var nameMatch = Regex.Match(fm, @"^name:\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                    var descMatch = Regex.Match(fm, @"^description:\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                    if (nameMatch.Success) name = nameMatch.Groups[1].Value.Trim().Trim('"', '\'');
                    if (descMatch.Success) description = descMatch.Groups[1].Value.Trim().Trim('"', '\'');
                }
            }

            if (string.IsNullOrWhiteSpace(description))
            {
                foreach (var rawLine in content.Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("---") || line.StartsWith("#")) continue;
                    description = line.Length > 140 ? line[..137] + "..." : line;
                    break;
                }
            }

            return (name, string.IsNullOrWhiteSpace(description) ? "Custom Slime skill" : description);
        }

        public (bool Found, string Name, string Content) LoadSkill(string skillName)
        {
            if (string.IsNullOrWhiteSpace(skillName))
                return (false, "", "Specify a skill name to load.");

            string needle = skillName.Trim();
            var skills = ListSkills();
            var match = skills.FirstOrDefault(s => string.Equals(s.Name, needle, StringComparison.OrdinalIgnoreCase))
                        ?? skills.FirstOrDefault(s => s.Name.Contains(needle, StringComparison.OrdinalIgnoreCase));

            if (match == null || !File.Exists(match.FilePath))
                return (false, needle, $"No skill named '{needle}' was found in SlimeBrain/skills/.");

            try
            {
                string content = File.ReadAllText(match.FilePath);
                if (content.Length > 12000) content = content[..12000] + "\n... [truncated]";
                return (true, match.Name, content);
            }
            catch (Exception ex)
            {
                return (false, match.Name, $"Failed to read skill '{match.Name}': {ex.Message}");
            }
        }

        public (bool Success, string Message) SaveSkill(string skillName, string description, string instructions)
        {
            if (string.IsNullOrWhiteSpace(skillName) || string.IsNullOrWhiteSpace(instructions))
                return (false, "Both skill name and instructions are required.");

            string slug = Regex.Replace(skillName.Trim().ToLowerInvariant(), @"[^a-z0-9_-]+", "-").Trim('-');
            if (string.IsNullOrWhiteSpace(slug))
                return (false, "Skill name must contain letters or digits.");

            try
            {
                Directory.CreateDirectory(_skillsFolder);
                string filePath = Path.Combine(_skillsFolder, $"{slug}.md");
                string cleanDesc = string.IsNullOrWhiteSpace(description) ? $"Instructions for {skillName.Trim()}" : description.Trim();
                string doc =
                    $"---\nname: {slug}\ndescription: {cleanDesc}\n---\n\n" +
                    instructions.Trim() + "\n";

                File.WriteAllText(filePath, doc);
                return (true, $"Saved skill '{slug}' to SlimeBrain/skills/{slug}.md.");
            }
            catch (Exception ex)
            {
                return (false, $"Failed to save skill: {ex.Message}");
            }
        }

        public string BuildSkillsCatalogSummary()
        {
            var skills = ListSkills();
            if (skills.Count == 0) return "";

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[Available On-Demand Skills (call load_skill to read full instructions when relevant)]");
            foreach (var s in skills)
            {
                sb.AppendLine($"- {s.Name}: {s.Description}");
            }
            return sb.ToString().TrimEnd();
        }

        // --- AUTOMATIC BACKGROUND MEMORY EXTRACTION (Auto-Memory) ---

        private static readonly (Regex Pattern, MemoryCategory Category, string KeyPrefix)[] AutoMemoryPatterns =
        [
            // English & Swedish coding/workflow rules ("always use ...", "never use ...", "använd alltid ...", "kör aldrig ...")
            (new Regex(@"\b(?<rule>(?:always|never)\s+(?:use|run|prefer|write|include|commit|push|format|build|test)\s+[^.!?\r\n]{4,90})", RegexOptions.IgnoreCase),
             MemoryCategory.Rule, "auto_rule"),
            (new Regex(@"\b(?<rule>(?:använd|kör|skriv)\s+(?:alltid|aldrig)\s+[^.!?\r\n]{4,90})", RegexOptions.IgnoreCase),
             MemoryCategory.Rule, "auto_rule"),
            (new Regex(@"\b(?<rule>(?:alltid|aldrig)\s+(?:använda|köra|skriva)\s+[^.!?\r\n]{4,90})", RegexOptions.IgnoreCase),
             MemoryCategory.Rule, "auto_rule"),

            // Explicit user preferences ("I prefer ...", "my favorite ... is ...", "jag föredrar ...")
            (new Regex(@"\b(?<rule>(?:I\s+prefer|jag\s+föredrar)\s+[^.!?\r\n]{4,90})", RegexOptions.IgnoreCase),
             MemoryCategory.UserPreference, "auto_pref"),

            // Explicit "remember that ..." / "kom ihåg att ..."
            (new Regex(@"\b(?:remember\s+that|kom\s+ihåg\s+att|notera\s+att)\s+(?<rule>[^.!?\r\n]{5,110})", RegexOptions.IgnoreCase),
             MemoryCategory.Fact, "auto_fact")
        ];

        /// <summary>
        /// Inspects a user prompt for high-signal rules, preferences, or explicit "remember that..." statements
        /// and automatically stores them in memory_bank.json without requiring an extra LLM round-trip.
        /// </summary>
        public List<MemoryNode> TryExtractAutoMemoriesFromPrompt(string? prompt, string? activeThread = null)
        {
            var extracted = new List<MemoryNode>();
            if (string.IsNullOrWhiteSpace(prompt)) return extracted;

            // Skip slash commands or questions
            string trimmed = prompt.Trim();
            if (trimmed.StartsWith("/") || trimmed.EndsWith("?")) return extracted;

            string? repoTag = !string.IsNullOrWhiteSpace(activeThread) && activeThread.StartsWith("#") ? NormalizeTag(activeThread) : null;

            foreach (var (pattern, category, prefix) in AutoMemoryPatterns)
            {
                var match = pattern.Match(trimmed);
                if (!match.Success) continue;

                string ruleText = match.Groups["rule"].Value.Trim().TrimEnd('.', ',', ';', '!');
                if (ruleText.Length < 6) continue;

                // Build a deterministic snake_case key from the first significant words
                var slugWords = Regex.Matches(ruleText.ToLowerInvariant(), @"[a-z0-9åäö]{2,}")
                    .Select(m => m.Value
                        .Replace("å", "a")
                        .Replace("ä", "a")
                        .Replace("ö", "o"))
                    .Take(4)
                    .ToList();
                if (slugWords.Count == 0) continue;

                string key = $"{prefix}_{string.Join("_", slugWords)}";
                var tags = new List<string> { "#auto" };
                if (repoTag != null) tags.Add(repoTag);

                var (ok, _, node) = RememberFact(key, ruleText, category, tags, repoTag, importance: 4);
                if (ok && node != null)
                {
                    extracted.Add(node);
                }
            }

            return extracted;
        }

        // --- PROJECT & "WAITING ON" TRACKER + MEETING PREP ---

        public List<WaitingOnItem> LoadWaitingOnItems()
        {
            try
            {
                if (!string.IsNullOrEmpty(_waitingOnPath) && File.Exists(_waitingOnPath))
                {
                    string json = File.ReadAllText(_waitingOnPath);
                    return JsonSerializer.Deserialize<List<WaitingOnItem>>(json, ReadOptions) ?? new List<WaitingOnItem>();
                }
            }
            catch { }
            return new List<WaitingOnItem>();
        }

        public void SaveWaitingOnItems(List<WaitingOnItem> items)
        {
            try
            {
                if (!string.IsNullOrEmpty(_waitingOnPath))
                {
                    WriteFileAtomically(_waitingOnPath, JsonSerializer.Serialize(items, JsonOptions));
                }
            }
            catch { }
        }

        public (bool Success, string Message, WaitingOnItem? Item) AddWaitingOn(
            string whoOrProject,
            string description,
            string threadId = "General",
            DateTimeOffset? nowOverride = null)
        {
            if (string.IsNullOrWhiteSpace(whoOrProject) || string.IsNullOrWhiteSpace(description))
                return (false, "Both who/project and description are required.", null);

            var list = LoadWaitingOnItems().Where(w => !w.Resolved).ToList();
            var item = new WaitingOnItem
            {
                Id = Guid.NewGuid().ToString("N")[..6],
                WhoOrProject = whoOrProject.Trim(),
                Description = description.Trim(),
                CreatedAt = nowOverride ?? DateTimeOffset.Now,
                ThreadId = string.IsNullOrWhiteSpace(threadId) ? "General" : threadId,
                Resolved = false
            };

            list.Add(item);
            SaveWaitingOnItems(list);
            return (true, $"Tracking Waiting-On #{item.Id} ({item.WhoOrProject}): \"{item.Description}\"", item);
        }

        public List<WaitingOnItem> GetActiveWaitingOn()
        {
            return LoadWaitingOnItems()
                .Where(w => !w.Resolved)
                .OrderBy(w => w.CreatedAt)
                .ToList();
        }

        public (bool Success, string Message) ResolveWaitingOn(string idOrKeyword)
        {
            if (string.IsNullOrWhiteSpace(idOrKeyword))
                return (false, "Provide a Waiting-On ID or keyword to resolve.");

            string needle = idOrKeyword.Trim().TrimStart('#');
            var all = LoadWaitingOnItems();
            var match = all.FirstOrDefault(w => !w.Resolved && string.Equals(w.Id, needle, StringComparison.OrdinalIgnoreCase))
                        ?? all.FirstOrDefault(w => !w.Resolved &&
                            (w.WhoOrProject.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                             w.Description.Contains(needle, StringComparison.OrdinalIgnoreCase)));

            if (match == null)
                return (false, $"No active Waiting-On item matching '{idOrKeyword}' was found.");

            match.Resolved = true;
            SaveWaitingOnItems(all.Where(w => !w.Resolved).ToList());
            return (true, $"Resolved Waiting-On #{match.Id} ({match.WhoOrProject}): \"{match.Description}\"");
        }

        /// <summary>
        /// Compiles a pre-meeting cheat sheet for a given meeting title or participant (e.g. "BAM")
        /// by searching Obsidian notes, SlimeBrain notes, memory bank nodes, open To-Dos, and active Waiting-On items.
        /// </summary>
        public string BuildMeetingPrepSummary(string meetingTopic, string? obsidianVaultPath = null, string activeThread = "General")
        {
            if (string.IsNullOrWhiteSpace(meetingTopic))
                return "Meeting topic cannot be empty.";

            string topic = meetingTopic.Trim();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"📋 Pre-Meeting Cheat Sheet for \"{topic}\":");

            bool foundAnything = false;

            // 1. Waiting-On items mentioning this topic/person
            var waiting = GetActiveWaitingOn()
                .Where(w => w.WhoOrProject.Contains(topic, StringComparison.OrdinalIgnoreCase) ||
                            w.Description.Contains(topic, StringComparison.OrdinalIgnoreCase) ||
                            topic.Contains(w.WhoOrProject, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (waiting.Count > 0)
            {
                foundAnything = true;
                sb.AppendLine("\n⏳ Waiting On / Follow-Ups:");
                foreach (var w in waiting)
                {
                    int days = Math.Max(0, (int)(DateTimeOffset.Now - w.CreatedAt).TotalDays);
                    string age = days == 0 ? "today" : $"{days}d ago";
                    sb.AppendLine($"- [#{w.Id}] {w.WhoOrProject}: {w.Description} ({age})");
                }
            }

            // 2. Open To-Dos mentioning this topic/person
            string[] todoFolders = GetTodoScanFolders(activeThread, obsidianVaultPath ?? "");
            var todos = NotesManager.ListUnfinishedTodos(todoFolders)
                .Where(t => t.Text.Contains(topic, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (todos.Count > 0)
            {
                foundAnything = true;
                sb.AppendLine("\n📝 Related Open To-Dos:");
                foreach (var t in todos.Take(6))
                {
                    sb.AppendLine($"- #{t.Index} [ ] {t.Text}");
                }
            }

            // 3. Memory Bank nodes mentioning this topic/person
            var memories = FindMemories(topic, activeThread.StartsWith("#") ? activeThread : null, limit: 5);
            if (memories.Count > 0)
            {
                foundAnything = true;
                sb.AppendLine("\n🧠 Memory Bank Facts & Decisions:");
                foreach (var m in memories)
                {
                    sb.AppendLine($"- [{m.Category}] {m.Key}: {m.Content}");
                }
            }

            // 4. Obsidian & SlimeBrain notes mentioning this topic
            var notes = new List<string>();
            if (!string.IsNullOrWhiteSpace(obsidianVaultPath) && Directory.Exists(obsidianVaultPath))
            {
                notes.AddRange(ObsidianService.SearchVaultContent(obsidianVaultPath, topic, 3));
            }
            string generalNotes = GetGeneralNotesFolder();
            if (Directory.Exists(generalNotes))
            {
                foreach (var hit in ObsidianService.SearchVaultContent(generalNotes, topic, 3))
                {
                    if (!notes.Contains(hit)) notes.Add(hit);
                }
            }
            if (Directory.Exists(_subjectsFolder))
            {
                foreach (var hit in ObsidianService.SearchVaultContent(_subjectsFolder, topic, 3))
                {
                    if (!notes.Contains(hit)) notes.Add(hit);
                }
            }

            if (notes.Count > 0)
            {
                foundAnything = true;
                sb.AppendLine("\n📖 Related Notes:");
                foreach (var n in notes.Take(5))
                {
                    sb.AppendLine($"- {n}");
                }
            }

            if (!foundAnything)
            {
                sb.AppendLine($"\nNo prior notes, open To-Dos, or Waiting-On items found for \"{topic}\".");
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Checks for overdue reminders (that expired while the app was closed) and stale "Waiting On"
        /// items older than <paramref name="staleWaitingDaysThreshold"/> days at startup.
        /// Returns an empty string if there are no startup alerts.
        /// </summary>
        public string BuildStartupAlertsSummary(int staleWaitingDaysThreshold = 3, DateTimeOffset? nowOverride = null)
        {
            var now = nowOverride ?? DateTimeOffset.Now;
            var dueReminders = PopDueReminders(now);
            var staleWaiting = GetActiveWaitingOn()
                .Select(w => (Item: w, Days: Math.Max(0, (int)(now - w.CreatedAt).TotalDays)))
                .Where(x => x.Days >= Math.Max(1, staleWaitingDaysThreshold))
                .ToList();

            if (dueReminders.Count == 0 && staleWaiting.Count == 0)
            {
                return "";
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("🔔 **Startup Check-In:**");

            if (dueReminders.Count > 0)
            {
                sb.AppendLine($"\n⏰ **Overdue / Due Reminders ({dueReminders.Count}):**");
                foreach (var r in dueReminders)
                {
                    sb.AppendLine($"• [{r.DueAt:yyyy-MM-dd HH:mm}] {r.Message}");
                }
            }

            if (staleWaiting.Count > 0)
            {
                sb.AppendLine($"\n⏳ **Waiting-On Items Needing Follow-Up ({staleWaiting.Count}):**");
                foreach (var (w, days) in staleWaiting)
                {
                    sb.AppendLine($"• [#{w.Id}] {w.WhoOrProject}: {w.Description} (waiting {days}d)");
                }
            }

            return sb.ToString().TrimEnd();
        }
    }
}