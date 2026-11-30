using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public class SlackWatcher : IDisposable
    {
        private readonly SlackService _service;
        private readonly System.Timers.Timer _timer;
        private readonly SemaphoreSlim _pollLock = new(1, 1);
        private readonly HashSet<string> _notifiedIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dismissedIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _stateLock = new();
        private readonly string? _dismissedStorePath;
        private List<SlackUnansweredItem> _latestUnanswered = new();
        private bool _isFirstPoll = true;
        private bool _disposed;

        public event Action<SlackUnansweredItem, WaitingOnItem?>? OnNewUnansweredItem;
        public event Action<IReadOnlyList<SlackUnansweredItem>>? OnInitialUnansweredSummary;

        public SlackService Service => _service;
        public string? SlackToken { get; set; }
        public Func<IReadOnlyList<WaitingOnItem>>? ActiveWaitingOnProvider { get; set; }
        public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(90);

        public IReadOnlyList<SlackUnansweredItem> LatestUnansweredItems
        {
            get
            {
                lock (_stateLock)
                {
                    return _latestUnanswered.ToList();
                }
            }
        }

        public SlackWatcher(SlackService? service = null, string? dismissedStorePath = null)
        {
            _service = service ?? new SlackService();
            _dismissedStorePath = dismissedStorePath ?? GetDefaultDismissedStorePath();
            LoadDismissedIds();

            _timer = new System.Timers.Timer
            {
                AutoReset = false,
                Interval = PollInterval.TotalMilliseconds
            };
            _timer.Elapsed += async (s, e) => await PollAsync();
        }

        private static string GetDefaultDismissedStorePath()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string dir = Path.Combine(docs, "SlimeBrain", "Memory");
            return Path.Combine(dir, "slack_dismissed.json");
        }

        public void Start(string? token = null)
        {
            if (token != null)
            {
                if (!string.Equals(SlackToken, token, StringComparison.Ordinal))
                {
                    lock (_stateLock)
                    {
                        _isFirstPoll = true;
                        _notifiedIds.Clear();
                    }
                }
                SlackToken = token;
            }

            _timer.Stop();
            _ = Task.Run(PollAsync);
        }

        public void Stop()
        {
            _timer.Stop();
        }

        public HashSet<string> GetDismissedIdsSnapshot()
        {
            lock (_stateLock)
            {
                return new HashSet<string>(_dismissedIds, StringComparer.OrdinalIgnoreCase);
            }
        }

        public async Task<List<SlackUnansweredItem>> RefreshUnansweredAsync(int lookbackHours = 72, int maxItems = 15)
        {
            var dismissed = GetDismissedIdsSnapshot();
            var items = await _service.GetUnansweredItemsAsync(SlackToken, lookbackHours, maxItems, dismissed);
            lock (_stateLock)
            {
                _latestUnanswered = items;
            }
            return items;
        }

        /// <summary>
        /// Dismisses one or all unanswered Slack items by 1-based index (from `/slack`), item ID, or sender/channel keyword.
        /// </summary>
        public (bool Success, string Message) DismissByIndexOrKeyword(string? target)
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                return (false, "Specify an item number (e.g. `/slack done 1`), sender name, or `all`.");
            }

            string clean = target.Trim().TrimStart('#');
            lock (_stateLock)
            {
                if (_latestUnanswered.Count == 0)
                {
                    return (false, "Inga obesvarade Slack-meddelanden att bocka av.");
                }

                if (clean.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                    clean.Equals("alla", StringComparison.OrdinalIgnoreCase))
                {
                    int count = _latestUnanswered.Count;
                    foreach (var item in _latestUnanswered)
                    {
                        _dismissedIds.Add(item.Id);
                    }
                    _latestUnanswered.Clear();
                    SaveDismissedIds();
                    return (true, $"Bockade av alla ({count} st) obesvarade Slack-meddelanden.");
                }

                SlackUnansweredItem? matched = null;
                if (int.TryParse(clean, out int idx) && idx >= 1 && idx <= _latestUnanswered.Count)
                {
                    matched = _latestUnanswered[idx - 1];
                }
                else
                {
                    matched = _latestUnanswered.FirstOrDefault(i =>
                        i.Id.Equals(clean, StringComparison.OrdinalIgnoreCase) ||
                        i.SenderName.Contains(clean, StringComparison.OrdinalIgnoreCase) ||
                        i.ChannelName.Contains(clean, StringComparison.OrdinalIgnoreCase) ||
                        i.Text.Contains(clean, StringComparison.OrdinalIgnoreCase));
                }

                if (matched == null)
                {
                    return (false, $"Hittade inget obesvarat Slack-meddelande som matchar '{target}'.");
                }

                _dismissedIds.Add(matched.Id);
                _latestUnanswered.Remove(matched);
                SaveDismissedIds();
                return (true, $"Bockade av Slack-meddelandet från {matched.SenderName} i {matched.ChannelName}.");
            }
        }

        public static WaitingOnItem? FindMatchingWaitingOn(SlackUnansweredItem item, IReadOnlyList<WaitingOnItem>? activeWaitingOn)
        {
            if (item == null || activeWaitingOn == null || activeWaitingOn.Count == 0)
                return null;

            foreach (var w in activeWaitingOn)
            {
                if (string.IsNullOrWhiteSpace(w.WhoOrProject)) continue;

                if (item.SenderName.Contains(w.WhoOrProject, StringComparison.OrdinalIgnoreCase) ||
                    w.WhoOrProject.Contains(item.SenderName, StringComparison.OrdinalIgnoreCase) ||
                    item.ChannelName.Contains(w.WhoOrProject, StringComparison.OrdinalIgnoreCase) ||
                    item.Text.Contains(w.WhoOrProject, StringComparison.OrdinalIgnoreCase))
                {
                    return w;
                }
            }

            return null;
        }

        private async Task PollAsync()
        {
            if (_disposed) return;

            if (!await _pollLock.WaitAsync(0))
                return;

            try
            {
                string? resolved = SlackService.ResolveToken(SlackToken);
                if (string.IsNullOrWhiteSpace(resolved))
                    return;

                var items = await RefreshUnansweredAsync();
                var waitingList = ActiveWaitingOnProvider?.Invoke();

                if (_isFirstPoll)
                {
                    _isFirstPoll = false;
                    lock (_stateLock)
                    {
                        foreach (var item in items)
                        {
                            _notifiedIds.Add(item.Id);
                        }
                    }

                    if (items.Count > 0)
                    {
                        OnInitialUnansweredSummary?.Invoke(items);
                    }
                    return;
                }

                foreach (var item in items)
                {
                    bool isNew;
                    lock (_stateLock)
                    {
                        isNew = _notifiedIds.Add(item.Id);
                    }

                    if (isNew)
                    {
                        var matchedWaiting = FindMatchingWaitingOn(item, waitingList);
                        OnNewUnansweredItem?.Invoke(item, matchedWaiting);
                    }
                }
            }
            catch
            {
                // Ignore transient polling failures
            }
            finally
            {
                _pollLock.Release();
                if (!_disposed)
                {
                    _timer.Interval = PollInterval.TotalMilliseconds;
                    _timer.Start();
                }
            }
        }

        private void LoadDismissedIds()
        {
            if (string.IsNullOrWhiteSpace(_dismissedStorePath) || !File.Exists(_dismissedStorePath))
                return;

            try
            {
                string json = File.ReadAllText(_dismissedStorePath);
                var list = JsonSerializer.Deserialize<List<string>>(json);
                if (list != null)
                {
                    lock (_stateLock)
                    {
                        foreach (var id in list.TakeLast(400))
                        {
                            if (!string.IsNullOrWhiteSpace(id))
                                _dismissedIds.Add(id);
                        }
                    }
                }
            }
            catch { }
        }

        private void SaveDismissedIds()
        {
            if (string.IsNullOrWhiteSpace(_dismissedStorePath))
                return;

            try
            {
                string? dir = Path.GetDirectoryName(_dismissedStorePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                List<string> snapshot;
                lock (_stateLock)
                {
                    snapshot = _dismissedIds.TakeLast(400).ToList();
                }
                string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_dismissedStorePath, json);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Stop();
            _timer.Dispose();
            _pollLock.Dispose();
        }
    }
}
