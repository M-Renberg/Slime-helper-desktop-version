using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public sealed record SlackAuthIdentity(
        bool Ok,
        string UserId,
        string UserName,
        string TeamName,
        string TeamId,
        bool IsBotToken,
        string? Error = null);

    public sealed record SlackRawMessage(
        string UserId,
        string Text,
        string Timestamp,
        string? ThreadTimestamp,
        int ReplyCount,
        IReadOnlyList<string> ReactionUsers,
        string? Permalink = null);

    public sealed record SlackUnansweredItem(
        string Id,
        string Kind, // "mention" or "dm"
        string ChannelId,
        string ChannelName,
        string SenderId,
        string SenderName,
        string Text,
        string Timestamp,
        string? ThreadTimestamp,
        DateTimeOffset MessageTime,
        string? Permalink = null)
    {
        public int AgeMinutes => Math.Max(0, (int)(DateTimeOffset.Now - MessageTime).TotalMinutes);

        public string FormatAge(DateTimeOffset? nowOverride = null)
        {
            var now = nowOverride ?? DateTimeOffset.Now;
            var span = now - MessageTime;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}m ago";
            if (span.TotalHours < 24) return $"{(int)span.TotalHours}h ago";
            return $"{(int)span.TotalDays}d ago";
        }
    }

    public class SlackService
    {
        private readonly HttpClient _httpClient;
        private readonly ConcurrentDictionary<string, string> _userNameCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _channelNameCache = new(StringComparer.OrdinalIgnoreCase);

        public SlackService(HttpClient? httpClient = null)
        {
            if (httpClient != null)
            {
                _httpClient = httpClient;
            }
            else
            {
                _httpClient = new HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(10)
                };
                _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SlimeHelper", "4.0"));
            }
        }

        public static string? ResolveToken(string? configuredToken)
        {
            if (!string.IsNullOrWhiteSpace(configuredToken) &&
                configuredToken != "Enter your Key here!")
            {
                return configuredToken.Trim();
            }

            string? envUser = Environment.GetEnvironmentVariable("SLACK_USER_TOKEN");
            if (!string.IsNullOrWhiteSpace(envUser)) return envUser.Trim();

            string? envBot = Environment.GetEnvironmentVariable("SLACK_TOKEN")
                          ?? Environment.GetEnvironmentVariable("SLACK_BOT_TOKEN");
            if (!string.IsNullOrWhiteSpace(envBot)) return envBot.Trim();

            return null;
        }

        /// <summary>
        /// Verifies the Slack token against https://slack.com/api/auth.test and returns the authenticated user & workspace.
        /// </summary>
        public async Task<SlackAuthIdentity> TestConnectionAsync(string? token = null)
        {
            string? resolved = ResolveToken(token);
            if (string.IsNullOrWhiteSpace(resolved))
            {
                return new SlackAuthIdentity(false, "", "", "", "", false, "No Slack token configured.");
            }

            bool isBot = resolved.StartsWith("xoxb-", StringComparison.OrdinalIgnoreCase);
            try
            {
                using var doc = await CallSlackApiAsync("https://slack.com/api/auth.test", resolved);
                if (doc == null)
                {
                    return new SlackAuthIdentity(false, "", "", "", "", isBot, "No response from Slack API.");
                }

                var root = doc.RootElement;
                bool ok = root.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();
                if (!ok)
                {
                    string err = root.TryGetProperty("error", out var errProp) ? (errProp.GetString() ?? "unknown_error") : "unknown_error";
                    return new SlackAuthIdentity(false, "", "", "", "", isBot, err);
                }

                string userId = root.TryGetProperty("user_id", out var uid) ? (uid.GetString() ?? "") : "";
                string userName = root.TryGetProperty("user", out var u) ? (u.GetString() ?? "") : "";
                string teamName = root.TryGetProperty("team", out var t) ? (t.GetString() ?? "") : "";
                string teamId = root.TryGetProperty("team_id", out var tid) ? (tid.GetString() ?? "") : "";

                if (!string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(userName))
                {
                    _userNameCache[userId] = userName;
                }

                return new SlackAuthIdentity(true, userId, userName, teamName, teamId, isBot);
            }
            catch (Exception ex)
            {
                return new SlackAuthIdentity(false, "", "", "", "", isBot, ex.Message);
            }
        }

        /// <summary>
        /// Posts a message (or thread reply when <paramref name="threadTs"/> is provided) to a Slack channel
        /// via https://slack.com/api/chat.postMessage.
        /// </summary>
        public async Task<(bool Ok, string Message)> PostMessageAsync(
            string channel,
            string text,
            string? threadTs = null,
            string? token = null)
        {
            string? resolved = ResolveToken(token);
            if (string.IsNullOrWhiteSpace(resolved))
                return (false, "No Slack token configured.");

            if (string.IsNullOrWhiteSpace(channel))
                return (false, "Channel ID or name is required.");

            if (string.IsNullOrWhiteSpace(text))
                return (false, "Message text cannot be empty.");

            try
            {
                var payload = new Dictionary<string, object>
                {
                    ["channel"] = channel.Trim(),
                    ["text"] = text.Trim()
                };
                if (!string.IsNullOrWhiteSpace(threadTs))
                {
                    payload["thread_ts"] = threadTs.Trim();
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/chat.postMessage");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolved);
                request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

                using var response = await _httpClient.SendAsync(request);
                string body = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    return (false, $"Slack HTTP {(int)response.StatusCode}: {body}");
                }

                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                bool ok = root.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();
                if (!ok)
                {
                    string err = root.TryGetProperty("error", out var errProp) ? (errProp.GetString() ?? "unknown_error") : "unknown_error";
                    return (false, $"Slack API error: {err}");
                }

                string ts = root.TryGetProperty("ts", out var tsProp) ? (tsProp.GetString() ?? "") : "";
                return (true, $"Sent Slack message to {channel.Trim()}" + (!string.IsNullOrEmpty(ts) ? $" (ts: {ts})" : "") + ".");
            }
            catch (Exception ex)
            {
                return (false, $"Slack send failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Finds all @mentions and Direct Messages from the last <paramref name="lookbackHours"/> hours
        /// that the authenticated user has NOT replied to (or marked with an acknowledgment reaction).
        /// Works with both User Tokens (xoxp-...) and Bot Tokens (xoxb-...).
        /// </summary>
        public async Task<List<SlackUnansweredItem>> GetUnansweredItemsAsync(
            string? token = null,
            int lookbackHours = 72,
            int maxItems = 15,
            ISet<string>? dismissedIds = null,
            string? targetUserIdOverride = null)
        {
            var results = new Dictionary<string, SlackUnansweredItem>(StringComparer.OrdinalIgnoreCase);
            string? resolved = ResolveToken(token);
            if (string.IsNullOrWhiteSpace(resolved))
                return new List<SlackUnansweredItem>();

            var auth = await TestConnectionAsync(resolved);
            if (!auth.Ok)
                return new List<SlackUnansweredItem>();

            string myUserId = !string.IsNullOrWhiteSpace(targetUserIdOverride) ? targetUserIdOverride.Trim() : auth.UserId;
            string myUserName = auth.UserName;
            if (string.IsNullOrWhiteSpace(myUserId))
                return new List<SlackUnansweredItem>();

            var cutoff = DateTimeOffset.UtcNow.AddHours(-Math.Clamp(lookbackHours, 1, 336));
            string oldestTs = cutoff.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

            // 1. If using a User Token (xoxp-...), try search.messages for <@myUserId> across all channels
            if (!auth.IsBotToken)
            {
                await CollectUnansweredMentionsFromSearchAsync(
                    resolved,
                    myUserId,
                    cutoff,
                    dismissedIds,
                    results,
                    maxItems);
            }

            // 2. Scan active conversations (DMs, Group DMs, and joined channels)
            await CollectUnansweredFromConversationsAsync(
                resolved,
                myUserId,
                myUserName,
                oldestTs,
                cutoff,
                dismissedIds,
                results,
                maxItems);

            return results.Values
                .OrderByDescending(i => i.MessageTime)
                .Take(maxItems)
                .ToList();
        }

        private async Task CollectUnansweredMentionsFromSearchAsync(
            string token,
            string myUserId,
            DateTimeOffset cutoff,
            ISet<string>? dismissedIds,
            Dictionary<string, SlackUnansweredItem> results,
            int maxItems)
        {
            try
            {
                string query = Uri.EscapeDataString($"<@{myUserId}>");
                string url = $"https://slack.com/api/search.messages?query={query}&sort=timestamp&sort_dir=desc&count=25";
                using var doc = await CallSlackApiAsync(url, token);
                if (doc == null) return;

                var root = doc.RootElement;
                if (!root.TryGetProperty("ok", out var okProp) || !okProp.GetBoolean())
                    return;

                if (!root.TryGetProperty("messages", out var messagesObj) ||
                    !messagesObj.TryGetProperty("matches", out var matches) ||
                    matches.ValueKind != JsonValueKind.Array)
                {
                    return;
                }

                foreach (var match in matches.EnumerateArray())
                {
                    if (results.Count >= maxItems) break;

                    string ts = match.TryGetProperty("ts", out var tsProp) ? (tsProp.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(ts)) continue;

                    var msgTime = ParseSlackTimestamp(ts);
                    if (msgTime < cutoff) continue;

                    string senderId = match.TryGetProperty("user", out var uProp) ? (uProp.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(senderId) || string.Equals(senderId, myUserId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string channelId = "";
                    string channelName = "channel";
                    bool isDm = false;
                    if (match.TryGetProperty("channel", out var chObj) && chObj.ValueKind == JsonValueKind.Object)
                    {
                        channelId = chObj.TryGetProperty("id", out var cid) ? (cid.GetString() ?? "") : "";
                        channelName = chObj.TryGetProperty("name", out var cname) ? (cname.GetString() ?? "") : "";
                        isDm = chObj.TryGetProperty("is_im", out var imProp) && imProp.ValueKind == JsonValueKind.True;
                    }
                    if (string.IsNullOrWhiteSpace(channelId)) continue;

                    string itemId = $"{channelId}:{ts}";
                    if (dismissedIds != null && dismissedIds.Contains(itemId)) continue;
                    if (results.ContainsKey(itemId)) continue;

                    string text = match.TryGetProperty("text", out var txtProp) ? (txtProp.GetString() ?? "") : "";
                    string? permalink = match.TryGetProperty("permalink", out var linkProp) ? linkProp.GetString() : null;

                    // Extract thread_ts from permalink if present, or check channel history/thread
                    string? threadTs = TryExtractThreadTsFromPermalink(permalink);

                    bool answered = await HasUserRepliedInChannelOrThreadAsync(token, channelId, ts, threadTs, myUserId);
                    if (answered) continue;

                    string senderName = await ResolveUserNameAsync(token, senderId,
                        match.TryGetProperty("username", out var unameProp) ? unameProp.GetString() : null);
                    string formattedChannel = isDm ? $"DM with @{senderName}" : $"#{channelName.TrimStart('#')}";
                    string cleanText = await HumanizeSlackTextAsync(token, text);

                    results[itemId] = new SlackUnansweredItem(
                        Id: itemId,
                        Kind: isDm ? "dm" : "mention",
                        ChannelId: channelId,
                        ChannelName: formattedChannel,
                        SenderId: senderId,
                        SenderName: senderName,
                        Text: cleanText,
                        Timestamp: ts,
                        ThreadTimestamp: threadTs,
                        MessageTime: msgTime,
                        Permalink: permalink);
                }
            }
            catch
            {
                // search.messages requires search:read scope; fall back gracefully to conversations scan
            }
        }

        private async Task CollectUnansweredFromConversationsAsync(
            string token,
            string myUserId,
            string myUserName,
            string oldestTs,
            DateTimeOffset cutoff,
            ISet<string>? dismissedIds,
            Dictionary<string, SlackUnansweredItem> results,
            int maxItems)
        {
            try
            {
                string listUrl = "https://slack.com/api/conversations.list?types=im,mpim,public_channel,private_channel&exclude_archived=true&limit=45";
                using var listDoc = await CallSlackApiAsync(listUrl, token);
                if (listDoc == null) return;

                var root = listDoc.RootElement;
                if (!root.TryGetProperty("ok", out var okProp) || !okProp.GetBoolean())
                    return;

                if (!root.TryGetProperty("channels", out var channels) || channels.ValueKind != JsonValueKind.Array)
                    return;

                var conversationsToScan = new List<(string Id, string Name, bool IsIm, bool IsMpim, string? ImUserId)>();
                foreach (var ch in channels.EnumerateArray())
                {
                    string id = ch.TryGetProperty("id", out var idProp) ? (idProp.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(id)) continue;

                    bool isIm = ch.TryGetProperty("is_im", out var imProp) && imProp.ValueKind == JsonValueKind.True;
                    bool isMpim = ch.TryGetProperty("is_mpim", out var mpimProp) && mpimProp.ValueKind == JsonValueKind.True;
                    bool isMember = isIm || isMpim || (ch.TryGetProperty("is_member", out var memProp) && memProp.ValueKind == JsonValueKind.True);
                    if (!isMember) continue;

                    string name = ch.TryGetProperty("name", out var nProp) ? (nProp.GetString() ?? id) : id;
                    string? imUser = ch.TryGetProperty("user", out var uProp) ? uProp.GetString() : null;
                    _channelNameCache[id] = name;

                    conversationsToScan.Add((id, name, isIm, isMpim, imUser));
                }

                // Prioritize 1:1 DMs and Group DMs first, then channels
                foreach (var conv in conversationsToScan
                    .OrderByDescending(c => c.IsIm)
                    .ThenByDescending(c => c.IsMpim)
                    .Take(25))
                {
                    if (results.Count >= maxItems) break;

                    string histUrl = $"https://slack.com/api/conversations.history?channel={Uri.EscapeDataString(conv.Id)}&oldest={oldestTs}&limit=20";
                    using var histDoc = await CallSlackApiAsync(histUrl, token);
                    if (histDoc == null) continue;

                    var histRoot = histDoc.RootElement;
                    if (!histRoot.TryGetProperty("ok", out var hOk) || !hOk.GetBoolean())
                        continue;

                    var messages = ParseHistoryMessages(histRoot);
                    if (messages.Count == 0) continue;

                    var unansweredInConv = FindUnansweredMessagesInHistory(
                        messages,
                        myUserId,
                        myUserName,
                        isDirectMessage: conv.IsIm);

                    foreach (var raw in unansweredInConv)
                    {
                        if (results.Count >= maxItems) break;

                        var msgTime = ParseSlackTimestamp(raw.Timestamp);
                        if (msgTime < cutoff) continue;

                        string itemId = $"{conv.Id}:{raw.Timestamp}";
                        if (dismissedIds != null && dismissedIds.Contains(itemId)) continue;
                        if (results.ContainsKey(itemId)) continue;

                        // If the message has thread replies, verify whether myUserId replied inside the thread
                        if (!string.IsNullOrWhiteSpace(raw.ThreadTimestamp) || raw.ReplyCount > 0)
                        {
                            string threadRoot = !string.IsNullOrWhiteSpace(raw.ThreadTimestamp) ? raw.ThreadTimestamp : raw.Timestamp;
                            bool repliedInThread = await HasUserRepliedInThreadAsync(token, conv.Id, threadRoot, raw.Timestamp, myUserId);
                            if (repliedInThread) continue;
                        }

                        string senderName = await ResolveUserNameAsync(token, raw.UserId);
                        string channelLabel = conv.IsIm
                            ? $"DM with @{senderName}"
                            : (conv.IsMpim ? $"Group DM ({conv.Name})" : $"#{conv.Name.TrimStart('#')}");
                        string cleanText = await HumanizeSlackTextAsync(token, raw.Text);

                        results[itemId] = new SlackUnansweredItem(
                            Id: itemId,
                            Kind: conv.IsIm ? "dm" : "mention",
                            ChannelId: conv.Id,
                            ChannelName: channelLabel,
                            SenderId: raw.UserId,
                            SenderName: senderName,
                            Text: cleanText,
                            Timestamp: raw.Timestamp,
                            ThreadTimestamp: raw.ThreadTimestamp,
                            MessageTime: msgTime,
                            Permalink: raw.Permalink);
                    }
                }
            }
            catch
            {
                // Ignore transient network failures during background scan
            }
        }

        /// <summary>
        /// Pure, deterministic analyzer that inspects a chronological or reverse-chronological list of
        /// messages from a Slack channel or DM and returns those that require a reply from <paramref name="myUserId"/>.
        /// - In a 1:1 DM (<paramref name="isDirectMessage"/> = true): if the latest message from the other user has no subsequent message
        ///   from <paramref name="myUserId"/> and no acknowledgment reaction from <paramref name="myUserId"/>, it is unanswered.
        /// - In a channel/group: any message mentioning <c>&lt;@myUserId&gt;</c> (or <c>@myUserName</c>) that has no subsequent message
        ///   in the channel from <paramref name="myUserId"/> and no acknowledgment reaction from <paramref name="myUserId"/> is unanswered.
        /// </summary>
        public static List<SlackRawMessage> FindUnansweredMessagesInHistory(
            IReadOnlyList<SlackRawMessage> messages,
            string myUserId,
            string? myUserName = null,
            bool isDirectMessage = false)
        {
            var unanswered = new List<SlackRawMessage>();
            if (messages == null || messages.Count == 0 || string.IsNullOrWhiteSpace(myUserId))
                return unanswered;

            // Sort oldest -> newest by Slack timestamp
            var ordered = messages
                .Where(m => !string.IsNullOrWhiteSpace(m.Timestamp) && !string.IsNullOrWhiteSpace(m.UserId))
                .OrderBy(m => ParseSlackTimestampDouble(m.Timestamp))
                .ToList();

            if (ordered.Count == 0) return unanswered;

            if (isDirectMessage)
            {
                // Find the last message sent by the other person
                int lastOtherIdx = -1;
                for (int i = ordered.Count - 1; i >= 0; i--)
                {
                    if (!string.Equals(ordered[i].UserId, myUserId, StringComparison.OrdinalIgnoreCase))
                    {
                        lastOtherIdx = i;
                        break;
                    }
                }

                if (lastOtherIdx >= 0)
                {
                    var candidate = ordered[lastOtherIdx];
                    bool userRepliedAfter = ordered
                        .Skip(lastOtherIdx + 1)
                        .Any(m => string.Equals(m.UserId, myUserId, StringComparison.OrdinalIgnoreCase));
                    bool userReacted = candidate.ReactionUsers.Any(u => string.Equals(u, myUserId, StringComparison.OrdinalIgnoreCase));

                    if (!userRepliedAfter && !userReacted)
                    {
                        unanswered.Add(candidate);
                    }
                }

                return unanswered;
            }

            // Channel or Group DM: check every message from others that @mentions myUserId or @myUserName
            for (int i = 0; i < ordered.Count; i++)
            {
                var msg = ordered[i];
                if (string.Equals(msg.UserId, myUserId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!MessageMentionsUser(msg.Text, myUserId, myUserName))
                    continue;

                bool userReacted = msg.ReactionUsers.Any(u => string.Equals(u, myUserId, StringComparison.OrdinalIgnoreCase));
                if (userReacted) continue;

                double msgTs = ParseSlackTimestampDouble(msg.Timestamp);
                bool userRepliedInChannel = ordered
                    .Skip(i + 1)
                    .Any(later =>
                        string.Equals(later.UserId, myUserId, StringComparison.OrdinalIgnoreCase) &&
                        (string.Equals(later.ThreadTimestamp, msg.Timestamp, StringComparison.Ordinal) ||
                         ( !string.IsNullOrWhiteSpace(msg.ThreadTimestamp) && string.Equals(later.ThreadTimestamp, msg.ThreadTimestamp, StringComparison.Ordinal)) ||
                         (ParseSlackTimestampDouble(later.Timestamp) - msgTs) <= 7200)); // within 2h in same channel

                if (!userRepliedInChannel)
                {
                    unanswered.Add(msg);
                }
            }

            return unanswered;
        }

        public static bool MessageMentionsUser(string? text, string myUserId, string? myUserName = null)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(myUserId))
                return false;

            if (text.Contains($"<@{myUserId}>", StringComparison.OrdinalIgnoreCase) ||
                text.Contains($"<@{myUserId}|", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(myUserName) &&
                Regex.IsMatch(text, $@"(?:^|\W)@{Regex.Escape(myUserName)}\b", RegexOptions.IgnoreCase))
            {
                return true;
            }

            return false;
        }

        public static List<SlackRawMessage> ParseHistoryMessages(JsonElement root)
        {
            var list = new List<SlackRawMessage>();
            if (!root.TryGetProperty("messages", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var el in arr.EnumerateArray())
            {
                // Skip system subtypes like channel_join / channel_leave
                if (el.TryGetProperty("subtype", out var subProp))
                {
                    string? sub = subProp.GetString();
                    if (!string.IsNullOrWhiteSpace(sub) && sub != "thread_broadcast")
                        continue;
                }

                string user = el.TryGetProperty("user", out var uProp) ? (uProp.GetString() ?? "") : "";
                string text = el.TryGetProperty("text", out var tProp) ? (tProp.GetString() ?? "") : "";
                string ts = el.TryGetProperty("ts", out var tsProp) ? (tsProp.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(ts))
                    continue;

                string? threadTs = el.TryGetProperty("thread_ts", out var thProp) ? thProp.GetString() : null;
                int replyCount = el.TryGetProperty("reply_count", out var rcProp) && rcProp.TryGetInt32(out int rc) ? rc : 0;

                var reactionUsers = new List<string>();
                if (el.TryGetProperty("reactions", out var reacts) && reacts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in reacts.EnumerateArray())
                    {
                        if (r.TryGetProperty("users", out var usersArr) && usersArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var u in usersArr.EnumerateArray())
                            {
                                string? rUser = u.GetString();
                                if (!string.IsNullOrWhiteSpace(rUser) && !reactionUsers.Contains(rUser))
                                {
                                    reactionUsers.Add(rUser);
                                }
                            }
                        }
                    }
                }

                list.Add(new SlackRawMessage(user, text, ts, threadTs, replyCount, reactionUsers));
            }

            return list;
        }

        private async Task<bool> HasUserRepliedInChannelOrThreadAsync(
            string token,
            string channelId,
            string messageTs,
            string? threadTs,
            string myUserId)
        {
            // If the mention occurred inside an existing thread (thread_ts known from permalink), check the thread directly
            if (!string.IsNullOrWhiteSpace(threadTs))
            {
                if (await HasUserRepliedInThreadAsync(token, channelId, threadTs, messageTs, myUserId))
                    return true;
            }

            try
            {
                double targetTs = ParseSlackTimestampDouble(messageTs);
                string latestWindowTs = (targetTs + 7200).ToString("F6", CultureInfo.InvariantCulture);
                string histUrl = $"https://slack.com/api/conversations.history?channel={Uri.EscapeDataString(channelId)}&oldest={Uri.EscapeDataString(messageTs)}&latest={Uri.EscapeDataString(latestWindowTs)}&inclusive=true&limit=25";
                using var doc = await CallSlackApiAsync(histUrl, token);
                if (doc == null) return false;

                var root = doc.RootElement;
                if (!root.TryGetProperty("ok", out var okProp) || !okProp.GetBoolean())
                    return false;

                var msgs = ParseHistoryMessages(root);
                bool hasThreadOnTarget = false;
                string? discoveredThreadTs = threadTs;

                foreach (var m in msgs)
                {
                    if (string.Equals(m.Timestamp, messageTs, StringComparison.Ordinal))
                    {
                        if (m.ReactionUsers.Any(u => string.Equals(u, myUserId, StringComparison.OrdinalIgnoreCase)))
                            return true;

                        if (m.ReplyCount > 0 || !string.IsNullOrWhiteSpace(m.ThreadTimestamp))
                        {
                            hasThreadOnTarget = true;
                            discoveredThreadTs ??= !string.IsNullOrWhiteSpace(m.ThreadTimestamp) ? m.ThreadTimestamp : m.Timestamp;
                        }
                        continue;
                    }

                    double ts = ParseSlackTimestampDouble(m.Timestamp);
                    if (ts > targetTs &&
                        (ts - targetTs) <= 7200 &&
                        string.Equals(m.UserId, myUserId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                // Only call conversations.replies if we haven't checked it yet and the target message actually has a thread
                if (string.IsNullOrWhiteSpace(threadTs) && hasThreadOnTarget && !string.IsNullOrWhiteSpace(discoveredThreadTs))
                {
                    if (await HasUserRepliedInThreadAsync(token, channelId, discoveredThreadTs, messageTs, myUserId))
                        return true;
                }
            }
            catch { }

            return false;
        }

        private async Task<bool> HasUserRepliedInThreadAsync(
            string token,
            string channelId,
            string threadRootTs,
            string mentionTs,
            string myUserId)
        {
            try
            {
                string url = $"https://slack.com/api/conversations.replies?channel={Uri.EscapeDataString(channelId)}&ts={Uri.EscapeDataString(threadRootTs)}&limit=30";
                using var doc = await CallSlackApiAsync(url, token);
                if (doc == null) return false;

                var root = doc.RootElement;
                if (!root.TryGetProperty("ok", out var okProp) || !okProp.GetBoolean())
                    return false;

                var msgs = ParseHistoryMessages(root);
                double mentionTime = ParseSlackTimestampDouble(mentionTs);

                foreach (var m in msgs)
                {
                    if (string.Equals(m.Timestamp, mentionTs, StringComparison.Ordinal))
                    {
                        if (m.ReactionUsers.Any(u => string.Equals(u, myUserId, StringComparison.OrdinalIgnoreCase)))
                            return true;
                        continue;
                    }

                    if (ParseSlackTimestampDouble(m.Timestamp) > mentionTime &&
                        string.Equals(m.UserId, myUserId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private async Task<string> ResolveUserNameAsync(string token, string userId, string? fallbackName = null)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return fallbackName ?? "unknown";

            if (_userNameCache.TryGetValue(userId, out var cached))
                return cached;

            try
            {
                string url = $"https://slack.com/api/users.info?user={Uri.EscapeDataString(userId)}";
                using var doc = await CallSlackApiAsync(url, token);
                if (doc != null)
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("ok", out var okProp) && okProp.GetBoolean() &&
                        root.TryGetProperty("user", out var userObj))
                    {
                        string? name = null;
                        if (userObj.TryGetProperty("profile", out var prof))
                        {
                            if (prof.TryGetProperty("display_name", out var dn) && !string.IsNullOrWhiteSpace(dn.GetString()))
                                name = dn.GetString();
                            else if (prof.TryGetProperty("real_name", out var rn) && !string.IsNullOrWhiteSpace(rn.GetString()))
                                name = rn.GetString();
                        }

                        if (string.IsNullOrWhiteSpace(name) && userObj.TryGetProperty("name", out var un))
                        {
                            name = un.GetString();
                        }

                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            _userNameCache[userId] = name!;
                            return name!;
                        }
                    }
                }
            }
            catch { }

            string resolved = !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName : userId;
            _userNameCache[userId] = resolved;
            return resolved;
        }

        private async Task<string> HumanizeSlackTextAsync(string token, string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return "";

            var userTagMatches = Regex.Matches(rawText, @"<@(?<id>U[A-Z0-9]+)(?:\|(?<label>[^>]+))?>");
            foreach (Match m in userTagMatches)
            {
                string uid = m.Groups["id"].Value;
                if (!m.Groups["label"].Success && !_userNameCache.ContainsKey(uid))
                {
                    await ResolveUserNameAsync(token, uid);
                }
            }

            return FormatSlackMessageText(rawText, _userNameCache);
        }

        public static string FormatSlackMessageText(string? rawText, IReadOnlyDictionary<string, string>? userLookup = null)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return "";

            string text = rawText;

            // Replace <@U12345|name> or <@U12345>
            text = Regex.Replace(text, @"<@(?<id>U[A-Z0-9]+)(?:\|(?<label>[^>]+))?>", m =>
            {
                if (m.Groups["label"].Success && !string.IsNullOrWhiteSpace(m.Groups["label"].Value))
                    return "@" + m.Groups["label"].Value;

                string id = m.Groups["id"].Value;
                if (userLookup != null && userLookup.TryGetValue(id, out var knownName) && !string.IsNullOrWhiteSpace(knownName))
                    return "@" + knownName;

                return "@" + id;
            });

            // Replace <#C12345|general> -> #general
            text = Regex.Replace(text, @"<#(?<id>C[A-Z0-9]+)\|(?<name>[^>]+)>", "#${name}");

            // Replace <https://example.com|label> -> label (https://example.com) or <https://example.com> -> https://example.com
            text = Regex.Replace(text, @"<(?<url>https?://[^|>]+)\|(?<label>[^>]+)>", "${label} (${url})");
            text = Regex.Replace(text, @"<(?<url>https?://[^>]+)>", "${url}");

            text = System.Net.WebUtility.HtmlDecode(text);
            text = Regex.Replace(text, @"\s+", " ").Trim();
            return text;
        }

        public static string FormatUnansweredSummary(
            IReadOnlyList<SlackUnansweredItem> items,
            DateTimeOffset? nowOverride = null,
            Func<SlackUnansweredItem, string?>? waitingOnBadgeResolver = null)
        {
            if (items == null || items.Count == 0)
            {
                return "✅ Inga obesvarade @mentions eller DMs på Slack just nu!";
            }

            var mentions = items.Where(i => i.Kind == "mention").ToList();
            var dms = items.Where(i => i.Kind == "dm").ToList();

            var sb = new StringBuilder();
            sb.AppendLine($"💬 **Obesvarat på Slack ({items.Count} st — {mentions.Count} @mentions, {dms.Count} DMs):**");

            int idx = 1;
            foreach (var item in items)
            {
                string icon = item.Kind == "mention" ? "📣" : "✉️";
                string kindLabel = item.Kind == "mention" ? "@mention" : "DM";
                string age = item.FormatAge(nowOverride);
                string badge = waitingOnBadgeResolver?.Invoke(item) ?? "";
                string badgeSuffix = string.IsNullOrWhiteSpace(badge) ? "" : $"  ⏳ *({badge})*";

                string snippet = item.Text.Length > 180 ? item.Text[..177] + "..." : item.Text;
                sb.AppendLine($"{idx}. {icon} **[#{idx}] {item.SenderName}** i **{item.ChannelName}** ({kindLabel}, {age}){badgeSuffix}");
                sb.AppendLine($"   \"{snippet}\"");
                if (!string.IsNullOrWhiteSpace(item.Permalink))
                {
                    sb.AppendLine($"   🔗 {item.Permalink}");
                }
                idx++;
            }

            sb.AppendLine("\n💡 *Tips: Kör `/slack done <nr>` (eller `/slack done all`) för att bocka av saker som inte kräver svar.*");
            return sb.ToString().TrimEnd();
        }

        public static DateTimeOffset ParseSlackTimestamp(string? ts)
        {
            double seconds = ParseSlackTimestampDouble(ts);
            if (seconds <= 0) return DateTimeOffset.UtcNow;
            long ms = (long)(seconds * 1000.0);
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
        }

        private static double ParseSlackTimestampDouble(string? ts)
        {
            if (string.IsNullOrWhiteSpace(ts)) return 0;
            return double.TryParse(ts, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ? val : 0;
        }

        private static string? TryExtractThreadTsFromPermalink(string? permalink)
        {
            if (string.IsNullOrWhiteSpace(permalink)) return null;
            var m = Regex.Match(permalink, @"[?&]thread_ts=([0-9]+\.[0-9]+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        private async Task<JsonDocument?> CallSlackApiAsync(string url, string token)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await _httpClient.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(json))
                return null;

            return JsonDocument.Parse(json);
        }
    }
}
