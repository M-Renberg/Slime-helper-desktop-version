using System.Text.Json.Serialization;

namespace SlimeHelper
{
    public enum MemoryCategory
    {
        Fact,
        UserPreference,
        ProjectDecision,
        Architecture,
        Concept,
        Rule
    }

    /// <summary>
    /// Represents a directed edge/connection between two memory nodes in the memory network.
    /// </summary>
    public class MemoryRelation
    {
        public string TargetKey { get; set; } = "";
        public string RelationType { get; set; } = "relates_to"; // relates_to, depends_on, replaces, part_of, decided_for
    }

    /// <summary>
    /// Represents an individual knowledge node inside Slime's memory network.
    /// </summary>
    public class MemoryNode
    {
        public string Key { get; set; } = "";
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public MemoryCategory Category { get; set; } = MemoryCategory.Fact;
        public string Content { get; set; } = "";
        public List<string> Tags { get; set; } = new();
        public string? RelatedRepoOrTag { get; set; }
        public int Importance { get; set; } = 3; // 1 (minor note) to 5 (critical core fact/rule)
        public List<MemoryRelation> Relations { get; set; } = new();
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public int AccessCount { get; set; } = 0;
    }

    public class SlimeMemory
    {
        private static readonly string[] UserNamePrefixes =
        [
            "the user's name is ",
            "user's name is ",
            "users name is ",
            "user name is ",
            "username is ",
            "the user is called ",
            "user is called ",
            "the user is named ",
            "user is named ",
            "the user is ",
            "user is ",
            "user:",
            "name is ",
            "name:",
            "my name is ",
            "i am ",
            "i'm ",
            "called ",
            "named ",
            "användarens namn är ",
            "användaren heter ",
            "användaren är ",
            "mitt namn är ",
            "jag heter ",
            "namn:"
        ];

        private static readonly HashSet<string> PlaceholderUserNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Master",
            "User",
            "Unknown",
            "None",
            "N/A",
            "Null",
            "Användare"
        };

        public string UserName { get; set; } = "Master";
        public string CurrentProject { get; set; } = "Unknown";
        public int Mood { get; set; } = 80;
        public int Energy { get; set; } = 85;
        public DateTime? LastSeenAtUtc { get; set; }
        public SlimeProgression Progression { get; set; } = new();
        public List<string> Facts { get; set; } = new();
        public List<MemoryNode> Nodes { get; set; } = new();

        /// <summary>
        /// Extracts a clean display name from raw memory text (e.g., strips prefixes like "User is \"Mikael\""
        /// and rejects default placeholders like "Master" or "User"). Returns empty string if no real name exists.
        /// </summary>
        public static string SanitizeUserName(string? rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return "";

            string cleaned = rawName.Trim().Split('\n')[0].Trim();
            cleaned = cleaned.Trim('"', '\'', '`', ' ');

            bool strippedPrefix;
            do
            {
                strippedPrefix = false;
                foreach (string prefix in UserNamePrefixes)
                {
                    if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        cleaned = cleaned[prefix.Length..].Trim();
                        cleaned = cleaned.Trim('"', '\'', '`', ' ');
                        strippedPrefix = true;
                        break;
                    }
                }
            }
            while (strippedPrefix && cleaned.Length > 0);

            cleaned = cleaned.TrimEnd('.', '!', '?', ',', ';', ':').Trim('"', '\'', '`', ' ');

            if (string.IsNullOrWhiteSpace(cleaned) || PlaceholderUserNames.Contains(cleaned))
            {
                return "";
            }

            // Reject long sentence-like strings that are not a real name
            if (cleaned.Length > 40 || cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 4)
            {
                return "";
            }

            return cleaned;
        }

        /// <summary>
        /// Phase 5: Adjusts Slime's Mood and Energy within [0..100].
        /// </summary>
        public void AdjustMoodAndEnergy(int moodDelta, int energyDelta)
        {
            Mood = Math.Clamp(Mood + moodDelta, 0, 100);
            Energy = Math.Clamp(Energy + energyDelta, 0, 100);
        }

        /// <summary>
        /// Phase 5: Applies a named interaction or workspace event to Slime's Mood and Energy.
        /// </summary>
        public void ApplyEvent(string eventType)
        {
            switch ((eventType ?? "").Trim().ToUpperInvariant())
            {
                case "TODO_DONE":
                    AdjustMoodAndEnergy(+10, +4);
                    break;
                case "CI_SUCCESS":
                    AdjustMoodAndEnergy(+12, +5);
                    break;
                case "CI_FAILURE":
                    AdjustMoodAndEnergy(-10, -4);
                    break;
                case "STREAK":
                    AdjustMoodAndEnergy(+6, -3);
                    break;
                case "CHAT":
                    AdjustMoodAndEnergy(+4, -1);
                    break;
                case "POKE_GENTLE":
                    AdjustMoodAndEnergy(+2, 0);
                    break;
                case "POKE_SPAM":
                    AdjustMoodAndEnergy(-8, -5);
                    break;
                case "SWEAR":
                    AdjustMoodAndEnergy(-5, -1);
                    break;
                case "REST":
                case "SLEEP":
                case "BREAK":
                    AdjustMoodAndEnergy(+4, +15);
                    break;
                case "HIGH_CPU":
                case "LATE_NIGHT":
                    AdjustMoodAndEnergy(-2, -6);
                    break;
            }
        }

        public string GetMoodLabel()
        {
            if (Energy < 25) return "Sleepy";
            if (Mood >= 80) return "Happy";
            if (Mood >= 55) return "Content";
            if (Mood >= 35) return "Grumpy";
            return "Stressed";
        }

        public double GetBreathingSpeedMultiplier()
        {
            if (Energy < 30) return 0.72;
            if (Mood >= 80 && Energy >= 50) return 1.22;
            return 1.0;
        }

        public string GetStatusSummary() =>
            $"Mood: {GetMoodLabel()} ({Mood}%) | Energy: {Energy}%";

        /// <summary>
        /// Adds or updates a memory node by key (case-insensitive).
        /// </summary>
        public MemoryNode AddOrUpdateNode(MemoryNode node)
        {
            if (string.IsNullOrWhiteSpace(node.Key))
            {
                node.Key = "node_" + Guid.NewGuid().ToString("N")[..8];
            }
            node.Key = NormalizeKey(node.Key);

            var existing = Nodes.FirstOrDefault(n => NormalizeKey(n.Key) == node.Key);
            if (existing != null)
            {
                if (Facts.Contains(existing.Content))
                {
                    Facts.Remove(existing.Content);
                }
                existing.Content = node.Content;
                if (!Facts.Contains(node.Content))
                {
                    Facts.Add(node.Content);
                }
                existing.Category = node.Category;
                existing.Importance = node.Importance;
                existing.RelatedRepoOrTag = node.RelatedRepoOrTag;
                existing.UpdatedAt = DateTime.UtcNow;

                // Merge tags
                foreach (var tag in node.Tags)
                {
                    string normalizedTag = NormalizeTag(tag);
                    if (!existing.Tags.Any(t => NormalizeTag(t) == normalizedTag))
                    {
                        existing.Tags.Add(normalizedTag);
                    }
                }

                // Merge relations
                foreach (var rel in node.Relations)
                {
                    string targetKey = NormalizeKey(rel.TargetKey);
                    var existingRel = existing.Relations.FirstOrDefault(r => NormalizeKey(r.TargetKey) == targetKey);
                    if (existingRel == null)
                    {
                        existing.Relations.Add(new MemoryRelation { TargetKey = targetKey, RelationType = rel.RelationType });
                    }
                    else
                    {
                        existingRel.RelationType = rel.RelationType;
                    }
                }

                return existing;
            }

            node.Tags = node.Tags.Select(NormalizeTag).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            node.CreatedAt = DateTime.UtcNow;
            node.UpdatedAt = DateTime.UtcNow;
            Nodes.Add(node);

            // Keep Facts list in sync for backwards compatibility
            if (!Facts.Contains(node.Content))
            {
                Facts.Add(node.Content);
            }

            return node;
        }

        /// <summary>
        /// Removes a memory node and any relations pointing to it.
        /// </summary>
        public bool RemoveNode(string key)
        {
            string norm = NormalizeKey(key);
            var node = Nodes.FirstOrDefault(n => NormalizeKey(n.Key) == norm);
            if (node == null) return false;

            Nodes.Remove(node);
            Facts.Remove(node.Content);

            // Clean up relations pointing to this node
            foreach (var remaining in Nodes)
            {
                remaining.Relations.RemoveAll(r => NormalizeKey(r.TargetKey) == norm);
            }

            return true;
        }

        public MemoryNode? GetNode(string key)
        {
            string norm = NormalizeKey(key);
            var node = Nodes.FirstOrDefault(n => NormalizeKey(n.Key) == norm);
            if (node != null)
            {
                node.AccessCount++;
            }
            return node;
        }

        /// <summary>
        /// Connects two memory nodes with a directed relation edge.
        /// </summary>
        public bool ConnectNodes(string sourceKey, string targetKey, string relationType = "relates_to")
        {
            string srcNorm = NormalizeKey(sourceKey);
            string tgtNorm = NormalizeKey(targetKey);

            var source = Nodes.FirstOrDefault(n => NormalizeKey(n.Key) == srcNorm);
            var target = Nodes.FirstOrDefault(n => NormalizeKey(n.Key) == tgtNorm);

            if (source == null || target == null) return false;

            var existingRel = source.Relations.FirstOrDefault(r => NormalizeKey(r.TargetKey) == tgtNorm);
            if (existingRel != null)
            {
                existingRel.RelationType = relationType;
            }
            else
            {
                source.Relations.Add(new MemoryRelation
                {
                    TargetKey = tgtNorm,
                    RelationType = string.IsNullOrWhiteSpace(relationType) ? "relates_to" : relationType.Trim().ToLowerInvariant()
                });
            }

            source.UpdatedAt = DateTime.UtcNow;
            return true;
        }

        /// <summary>
        /// Searches memory nodes using IDF-weighted token matching, prefix/stem matching,
        /// and character trigram similarity so related memories surface even with inflections or minor typos.
        /// </summary>
        public List<MemoryNode> SearchNodes(string query, string? repoTag = null, int limit = 5)
        {
            if (Nodes.Count == 0) return new List<MemoryNode>();

            var tokens = (query ?? "").Split(new[] { ' ', ',', ';', '.', '!', '?', ':', '/', '-', '_' }, StringSplitOptions.RemoveEmptyEntries)
                                     .Where(t => t.Length > 2)
                                     .Select(t => t.ToLowerInvariant())
                                     .Distinct()
                                     .ToList();

            string? normRepo = !string.IsNullOrWhiteSpace(repoTag) ? NormalizeTag(repoTag) : null;
            var queryTrigrams = BuildTrigrams((query ?? "").ToLowerInvariant());

            // Precompute document frequencies for IDF weighting
            int docCount = Math.Max(1, Nodes.Count);
            var docFreq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in tokens)
            {
                int df = 0;
                foreach (var n in Nodes)
                {
                    if (n.Key.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                        n.Content.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                        n.Tags.Any(t => t.Contains(token, StringComparison.OrdinalIgnoreCase)))
                    {
                        df++;
                    }
                }
                docFreq[token] = df;
            }

            var scored = new List<(MemoryNode Node, double Score)>();

            foreach (var node in Nodes)
            {
                // If repo filter is supplied, prefer or require matching repo (allow global nodes where RelatedRepoOrTag is null)
                if (normRepo != null && !string.IsNullOrEmpty(node.RelatedRepoOrTag)
                    && !string.Equals(NormalizeTag(node.RelatedRepoOrTag), normRepo, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                double relevance = 0;
                string contentLower = node.Content.ToLowerInvariant();
                string keyLower = node.Key.ToLowerInvariant();
                string combinedLower = $"{keyLower} {string.Join(" ", node.Tags).ToLowerInvariant()} {contentLower}";

                foreach (var token in tokens)
                {
                    double idf = Math.Log(1.0 + (double)docCount / (1.0 + docFreq[token]));
                    if (keyLower.Contains(token)) relevance += 4.0 * idf;
                    if (node.Tags.Any(t => t.ToLowerInvariant().Contains(token))) relevance += 3.0 * idf;
                    if (contentLower.Contains(token)) relevance += 2.0 * idf;
                    else if (token.Length >= 5 && combinedLower.Contains(token[..Math.Min(token.Length - 1, 5)]))
                    {
                        // Light stem/prefix fallback (e.g. "databas" <-> "databaser", "deploy" <-> "deployment")
                        relevance += 1.0 * idf;
                    }
                }

                // Trigram Dice similarity captures fuzzy/morphological overlap even when exact substrings miss
                if (queryTrigrams.Count >= 3)
                {
                    double trigramSim = TrigramDiceSimilarity(queryTrigrams, BuildTrigrams(combinedLower));
                    if (trigramSim >= 0.16)
                    {
                        relevance += trigramSim * 6.0;
                    }
                }

                if (tokens.Count > 0 && relevance <= 0.01)
                {
                    continue;
                }

                double score = relevance + Math.Clamp(node.Importance, 1, 5) * 0.6;

                if (!string.IsNullOrEmpty(normRepo) && !string.IsNullOrEmpty(node.RelatedRepoOrTag)
                    && string.Equals(NormalizeTag(node.RelatedRepoOrTag), normRepo, StringComparison.OrdinalIgnoreCase))
                {
                    score += 3.5;
                }

                scored.Add((node, score));
            }

            // Boost 1-hop connected neighbors of high-scoring matched nodes so related context surfaces naturally
            var directKeys = new HashSet<string>(scored.Select(s => NormalizeKey(s.Node.Key)), StringComparer.OrdinalIgnoreCase);
            var neighborAdditions = new List<(MemoryNode Node, double Score)>();

            foreach (var (matchedNode, matchedScore) in scored.ToList())
            {
                foreach (var rel in matchedNode.Relations)
                {
                    string tgtKey = NormalizeKey(rel.TargetKey);
                    if (directKeys.Contains(tgtKey)) continue;

                    var targetNode = Nodes.FirstOrDefault(n => NormalizeKey(n.Key) == tgtKey);
                    if (targetNode != null)
                    {
                        directKeys.Add(tgtKey);
                        neighborAdditions.Add((targetNode, Math.Max(0.5, matchedScore * 0.5)));
                    }
                }
            }

            scored.AddRange(neighborAdditions);

            return scored.OrderByDescending(s => s.Score)
                         .Select(s => s.Node)
                         .Take(limit)
                         .ToList();
        }

        private static HashSet<string> BuildTrigrams(string text)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(text)) return set;
            string norm = " " + text.Trim() + " ";
            if (norm.Length < 3) return set;
            int cap = Math.Min(norm.Length - 2, 400);
            for (int i = 0; i < cap; i++)
            {
                set.Add(norm.Substring(i, 3));
            }
            return set;
        }

        private static double TrigramDiceSimilarity(HashSet<string> a, HashSet<string> b)
        {
            if (a.Count == 0 || b.Count == 0) return 0;
            int overlap = 0;
            foreach (var gram in a)
            {
                if (b.Contains(gram)) overlap++;
            }
            return (2.0 * overlap) / (a.Count + b.Count);
        }

        /// <summary>
        /// Returns a node along with all connected nodes in the memory network up to the specified depth.
        /// </summary>
        public List<MemoryNode> GetNetworkSubgraph(string rootKey, int depth = 1)
        {
            var result = new List<MemoryNode>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<(string Key, int CurrentDepth)>();

            string start = NormalizeKey(rootKey);
            queue.Enqueue((start, 0));
            visited.Add(start);

            while (queue.Count > 0)
            {
                var (currentKey, currentDepth) = queue.Dequeue();
                var node = Nodes.FirstOrDefault(n => NormalizeKey(n.Key) == currentKey);
                if (node == null) continue;

                result.Add(node);

                if (currentDepth < depth)
                {
                    foreach (var rel in node.Relations)
                    {
                        string tgt = NormalizeKey(rel.TargetKey);
                        if (!visited.Contains(tgt))
                        {
                            visited.Add(tgt);
                            queue.Enqueue((tgt, currentDepth + 1));
                        }
                    }

                    // Also include reverse connections (nodes pointing to this node)
                    foreach (var other in Nodes)
                    {
                        if (other.Relations.Any(r => NormalizeKey(r.TargetKey) == currentKey))
                        {
                            string otherKey = NormalizeKey(other.Key);
                            if (!visited.Contains(otherKey))
                            {
                                visited.Add(otherKey);
                                queue.Enqueue((otherKey, currentDepth + 1));
                            }
                        }
                    }
                }
            }

            return result;
        }

        public static string NormalizeKey(string key)
        {
            return (key ?? "").Trim().ToLowerInvariant().Replace(' ', '_');
        }

        public static string NormalizeTag(string tag)
        {
            tag = (tag ?? "").Trim().ToLowerInvariant();
            if (!tag.StartsWith("#")) tag = "#" + tag;
            return tag;
        }
    }

    public sealed record MemoryInspectorEntry(
        bool IsFact,
        string Key,
        MemoryCategory Category,
        string Content,
        string TagsCsv,
        int Importance)
    {
        public string DisplayLine => IsFact
            ? $"[Fact] {Content}"
            : $"[{Category} · ★{Importance}] {Key} — {Content}" + (string.IsNullOrWhiteSpace(TagsCsv) ? "" : $" ({TagsCsv})");

        public override string ToString() => DisplayLine;
    }

    /// <summary>
    /// Pure helper for the visual Living Memory Inspector (#24) and /memory chat command.
    /// Lists, filters, edits, adds, and deletes both Facts and structured MemoryNodes.
    /// </summary>
    public static class LivingMemoryInspector
    {
        public static List<MemoryInspectorEntry> ListEntries(SlimeMemory? mem, string? searchQuery = null)
        {
            var entries = new List<MemoryInspectorEntry>();
            if (mem == null) return entries;

            string q = (searchQuery ?? "").Trim();

            foreach (var node in (mem.Nodes ?? [])
                .OrderByDescending(n => n.Importance)
                .ThenByDescending(n => n.UpdatedAt))
            {
                string tagsCsv = node.Tags != null && node.Tags.Count > 0 ? string.Join(", ", node.Tags) : "";
                if (!MatchesQuery(q, node.Key, node.Content, node.Category.ToString(), tagsCsv)) continue;
                entries.Add(new MemoryInspectorEntry(false, node.Key, node.Category, node.Content, tagsCsv, node.Importance));
            }

            foreach (string fact in mem.Facts ?? [])
            {
                if (string.IsNullOrWhiteSpace(fact)) continue;
                if (!MatchesQuery(q, "fact", fact, "Fact", "")) continue;
                entries.Add(new MemoryInspectorEntry(true, fact, MemoryCategory.Fact, fact, "", 3));
            }

            return entries;
        }

        private static bool MatchesQuery(string q, string key, string content, string category, string tags)
        {
            if (string.IsNullOrWhiteSpace(q)) return true;
            return key.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                   content.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                   category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                   tags.Contains(q, StringComparison.OrdinalIgnoreCase);
        }

        public static (bool Success, string Message) UpsertEntry(
            SlimeMemory mem,
            string? key,
            MemoryCategory category,
            string? content,
            string? tagsCsv,
            int importance = 3,
            string? previousFactText = null)
        {
            string trimmedContent = (content ?? "").Trim();
            if (string.IsNullOrWhiteSpace(trimmedContent))
                return (false, "Memory content cannot be empty.");

            string trimmedKey = (key ?? "").Trim();

            // If editing an existing plain Fact and no structured key was provided
            if (!string.IsNullOrWhiteSpace(previousFactText) && string.IsNullOrWhiteSpace(trimmedKey))
            {
                mem.Facts ??= new List<string>();
                int idx = mem.Facts.FindIndex(f => string.Equals(f, previousFactText, StringComparison.Ordinal));
                if (idx >= 0) mem.Facts[idx] = trimmedContent;
                else mem.Facts.Add(trimmedContent);
                return (true, "Updated saved fact.");
            }

            if (string.IsNullOrWhiteSpace(trimmedKey))
            {
                // Auto-generate a clean key from the first few words
                var words = trimmedContent.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Take(4);
                trimmedKey = SlimeMemory.NormalizeKey(string.Join("_", words));
                if (string.IsNullOrWhiteSpace(trimmedKey)) trimmedKey = $"note_{DateTime.UtcNow:yyyyMMddHHmmss}";
            }

            var tags = (tagsCsv ?? "")
                .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(SlimeMemory.NormalizeTag)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            string normKey = SlimeMemory.NormalizeKey(trimmedKey);
            mem.Nodes ??= new List<MemoryNode>();
            var existing = mem.Nodes.FirstOrDefault(n => SlimeMemory.NormalizeKey(n.Key) == normKey);
            if (existing != null)
            {
                existing.Category = category;
                existing.Content = trimmedContent;
                existing.Tags = tags;
                existing.Importance = Math.Clamp(importance, 1, 5);
                existing.UpdatedAt = DateTime.UtcNow;
                return (true, $"Updated memory '{existing.Key}'.");
            }

            mem.Nodes.Add(new MemoryNode
            {
                Key = normKey,
                Category = category,
                Content = trimmedContent,
                Tags = tags,
                Importance = Math.Clamp(importance, 1, 5),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            return (true, $"Saved new memory '{normKey}'.");
        }

        public static (bool Success, string Message) DeleteEntry(SlimeMemory mem, MemoryInspectorEntry entry)
        {
            if (entry.IsFact)
            {
                int removed = mem.Facts?.RemoveAll(f => string.Equals(f, entry.Content, StringComparison.Ordinal)) ?? 0;
                return removed > 0 ? (true, "Deleted fact.") : (false, "Fact not found.");
            }

            string norm = SlimeMemory.NormalizeKey(entry.Key);
            int removedNodes = mem.Nodes?.RemoveAll(n => SlimeMemory.NormalizeKey(n.Key) == norm) ?? 0;
            return removedNodes > 0 ? (true, $"Deleted memory '{entry.Key}'.") : (false, $"Memory '{entry.Key}' not found.");
        }

        public static (bool Success, string Message) DeleteByKeyOrText(SlimeMemory mem, string keyOrQuery)
        {
            string needle = (keyOrQuery ?? "").Trim();
            if (string.IsNullOrWhiteSpace(needle)) return (false, "Specify a memory key or fact text to delete.");

            string norm = SlimeMemory.NormalizeKey(needle);
            int removedNodes = mem.Nodes?.RemoveAll(n => SlimeMemory.NormalizeKey(n.Key) == norm) ?? 0;
            if (removedNodes > 0) return (true, $"Deleted memory node '{norm}'.");

            int removedFacts = mem.Facts?.RemoveAll(f => string.Equals(f, needle, StringComparison.OrdinalIgnoreCase)) ?? 0;
            if (removedFacts > 0) return (true, $"Deleted fact '{needle}'.");

            return (false, $"No memory matching '{needle}' was found.");
        }

        public static string BuildChatSummary(SlimeMemory? mem, string? searchQuery = null, int maxItems = 20)
        {
            var entries = ListEntries(mem, searchQuery);
            var sb = new System.Text.StringBuilder();
            string header = string.IsNullOrWhiteSpace(searchQuery)
                ? $"🧠 **Living Memory ({entries.Count} total):**"
                : $"🧠 **Living Memory matching \"{searchQuery}\" ({entries.Count} found):**";
            sb.AppendLine(header);

            if (entries.Count == 0)
            {
                sb.AppendLine("• (No matching memories stored yet.)");
            }
            else
            {
                foreach (var e in entries.Take(maxItems))
                {
                    sb.AppendLine($"• {e.DisplayLine}");
                }
                if (entries.Count > maxItems)
                {
                    sb.AppendLine($"…and {entries.Count - maxItems} more (open `/settings` → **Memory** to browse & edit all).");
                }
            }

            sb.AppendLine("\nCommands: `/memory`, `/memory search <query>`, `/memory delete <key>` — or edit visually in `/settings` → **Memory**.");
            return sb.ToString().TrimEnd();
        }
    }
}

