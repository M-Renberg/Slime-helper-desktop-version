using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SlimeHelper
{
    public partial class SettingsWindow : Window
    {
        private readonly MainWindow _mainWindow;
        private readonly SlimeBrainManager _brainManager;
        private readonly List<McpServerConfig> _mcpServers = [];

        public SettingsWindow(MainWindow mainWindow, SlimeBrainManager brainManager)
        {
            InitializeComponent();
            _mainWindow = mainWindow;
            _brainManager = brainManager;
            LoadFromSettings(_mainWindow.LoadFullSettings());
        }

        private void LoadFromSettings(SlimeSettings s)
        {
            string prov = string.IsNullOrWhiteSpace(s.SelectedProvider) ? "Gemini" : s.SelectedProvider;
            foreach (ComboBoxItem item in ProviderCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), prov, StringComparison.OrdinalIgnoreCase))
                {
                    ProviderCombo.SelectedItem = item;
                    break;
                }
            }
            if (ProviderCombo.SelectedItem == null) ProviderCombo.SelectedIndex = 0;

            GeminiKeyBox.Text = s.GeminiKey ?? "";
            ClaudeKeyBox.Text = s.ClaudeKey ?? "";
            OpenAiBaseUrlBox.Text = string.IsNullOrWhiteSpace(s.OpenAiCompatibleBaseUrl) ? "https://api.openai.com/v1" : s.OpenAiCompatibleBaseUrl;
            OpenAiModelBox.Text = string.IsNullOrWhiteSpace(s.OpenAiCompatibleModel) ? "gpt-4o-mini" : s.OpenAiCompatibleModel;
            OpenAiKeyBox.Text = s.OpenAiCompatibleApiKey ?? "";

            HybridRoutingCheck.IsChecked = s.HybridRoutingEnabled;
            string fastProv = s.FastProvider ?? "";
            FastProviderCombo.SelectedIndex = 0;
            foreach (ComboBoxItem item in FastProviderCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), fastProv, StringComparison.OrdinalIgnoreCase))
                {
                    FastProviderCombo.SelectedItem = item;
                    break;
                }
            }
            FastBaseUrlBox.Text = string.IsNullOrWhiteSpace(s.FastBaseUrl) ? "http://localhost:11434/v1" : s.FastBaseUrl;
            FastModelBox.Text = string.IsNullOrWhiteSpace(s.FastModel) ? "qwen3.5:4b" : s.FastModel;
            FastApiKeyBox.Text = s.FastApiKey ?? "";

            string lang = string.IsNullOrWhiteSpace(s.ResponseLanguage) ? "Auto" : s.ResponseLanguage;
            foreach (ComboBoxItem item in LanguageCombo.Items)
            {
                if (string.Equals(item.Content?.ToString(), lang, StringComparison.OrdinalIgnoreCase))
                {
                    LanguageCombo.SelectedItem = item;
                    break;
                }
            }
            if (LanguageCombo.SelectedItem == null) LanguageCombo.SelectedIndex = 0;

            ObsidianPathBox.Text = s.ObsidianVaultPath ?? "";
            ReposPathBox.Text = s.ReposRootPath ?? "";
            WslReposPathBox.Text = s.WslReposRootPath ?? "";
            GitHubTokenBox.Text = s.GitHubToken ?? "";
            SlackTokenBox.Text = s.SlackToken ?? "";
            GmailEnabledCheck.IsChecked = s.GmailEnabled;

            DiscordEnabledCheck.IsChecked = s.DiscordBridgeEnabled;
            DiscordTokenBox.Text = s.DiscordBotToken ?? "";
            DiscordUserIdBox.Text = s.DiscordAllowedUserId ?? "";

            VoiceTtsCheck.IsChecked = s.VoiceTtsEnabled;
            SelectComboByTag(TtsEngineCombo, string.IsNullOrWhiteSpace(s.VoiceTtsEngine) ? "Auto" : s.VoiceTtsEngine);
            KittenModelCombo.Text = string.IsNullOrWhiteSpace(s.KittenTtsModel) ? "KittenML/kitten-tts-2-nano" : s.KittenTtsModel;
            KittenVoiceBox.Text = string.IsNullOrWhiteSpace(s.KittenTtsVoice) ? "Serena" : s.KittenTtsVoice;
            KittenSpeedBox.Text = (s.KittenTtsSpeed <= 0 ? 1.0 : s.KittenTtsSpeed).ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
            EdgeVoiceCombo.Text = string.IsNullOrWhiteSpace(s.EdgeTtsVoice) ? "en-US-AvaMultilingualNeural" : s.EdgeTtsVoice;
            EdgeRateBox.Text = string.IsNullOrWhiteSpace(s.EdgeTtsRate) ? "+0%" : s.EdgeTtsRate;
            EdgePitchBox.Text = string.IsNullOrWhiteSpace(s.EdgeTtsPitch) ? "+0Hz" : s.EdgeTtsPitch;

            VadAutoStopCheck.IsChecked = s.VoiceVadAutoStopEnabled;
            VoiceScreenAwareCheck.IsChecked = s.VoiceScreenAwareModeEnabled;
            VoiceHandsFreeCheck.IsChecked = s.VoiceHandsFreeCallModeEnabled;
            PttHotkeyCombo.Text = string.IsNullOrWhiteSpace(s.VoicePttHotkey) ? GlobalHotkeyHelper.DefaultPttHotkey : s.VoicePttHotkey;
            SelectComboByTag(PttMouseCombo, string.IsNullOrWhiteSpace(s.VoicePttMouseButton) ? "Mouse5" : s.VoicePttMouseButton);
            SelectComboByTag(SttProviderCombo, string.IsNullOrWhiteSpace(s.VoiceSttProvider) ? "Auto" : s.VoiceSttProvider);
            GroqKeyBox.Text = s.GroqApiKey ?? "";
            WhisperCliPathBox.Text = s.WhisperCliPath ?? "";
            WhisperModelPathBox.Text = s.WhisperModelPath ?? "";

            ApprovalGateCheck.IsChecked = s.RequireApprovalForSensitiveActions;
            TimelineEnabledCheck.IsChecked = s.ActivityTimelineEnabled;
            TimelineOcrCheck.IsChecked = s.ActivityTimelineOcrEnabled;
            TimelineExcludedBox.Text = s.ActivityTimelineExcludedPatterns ?? "";
            AiDynamicReactionsCheck.IsChecked = s.AiDynamicReactionsEnabled;
            QuickBarEnabledCheck.IsChecked = s.QuickBarEnabled;
            QuickBarHotkeyBox.Text = string.IsNullOrWhiteSpace(s.QuickBarHotkey) ? "Alt+Space" : s.QuickBarHotkey;
            RoamingCheck.IsChecked = s.AllowDesktopRoaming;
            AutoStartCheck.IsChecked = s.AutoStartWithWindows;
            AgentHookHubEnabledCheck.IsChecked = s.AgentHookHubEnabled;
            AgentHookAutoApproveCheck.IsChecked = s.AgentHookAutoApproveSafeCommands;
            AgentHookPrefixesBox.Text = string.IsNullOrWhiteSpace(s.AgentHookSafeCommandPrefixes)
                ? AgentHookPolicy.DefaultSafeCommandPrefixes
                : s.AgentHookSafeCommandPrefixes;
            ApplyActiveTheme();
            InitMemoryInspector();

            _mcpServers.Clear();
            if (s.McpServers != null)
            {
                foreach (var srv in s.McpServers)
                {
                    _mcpServers.Add(new McpServerConfig
                    {
                        Name = srv.Name,
                        Transport = srv.Transport,
                        Command = srv.Command,
                        Arguments = srv.Arguments,
                        Url = srv.Url,
                        Env = srv.Env != null
                            ? new Dictionary<string, string>(srv.Env, StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        Headers = srv.Headers != null
                            ? new Dictionary<string, string>(srv.Headers, StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        Enabled = srv.Enabled
                    });
                }
            }
            RefreshMcpList();
        }

        private void RefreshMcpList()
        {
            McpListBox.ItemsSource = null;
            McpListBox.ItemsSource = _mcpServers
                .Select(s =>
                {
                    if (s.IsHttpTransport)
                    {
                        string hdrBadge = s.Headers?.Count > 0 ? $" [{s.Headers.Count} header(s)]" : "";
                        return $"[HTTP] {s.Name} — {s.Url}{hdrBadge}";
                    }
                    string envBadge = s.Env?.Count > 0 ? $" [{s.Env.Count} env]" : "";
                    return $"[STDIO] {s.Name} — {s.Command} {s.Arguments}".Trim() + envBadge;
                })
                .ToList();
        }

        private void PresetOpenAi_Click(object sender, RoutedEventArgs e)
        {
            OpenAiBaseUrlBox.Text = "https://api.openai.com/v1";
            OpenAiModelBox.Text = "gpt-4o-mini";
        }

        private void PresetOpenRouter_Click(object sender, RoutedEventArgs e)
        {
            OpenAiBaseUrlBox.Text = "https://openrouter.ai/api/v1";
            OpenAiModelBox.Text = "openai/gpt-4o-mini";
        }

        private void PresetDeepSeek_Click(object sender, RoutedEventArgs e)
        {
            OpenAiBaseUrlBox.Text = "https://api.deepseek.com/v1";
            OpenAiModelBox.Text = "deepseek-chat";
        }

        private void PresetOllama_Click(object sender, RoutedEventArgs e)
        {
            OpenAiBaseUrlBox.Text = "http://localhost:11434/v1";
            OpenAiModelBox.Text = "qwen3.5:4b";
        }

        private void PresetFastOllama_Click(object sender, RoutedEventArgs e)
        {
            HybridRoutingCheck.IsChecked = true;
            FastProviderCombo.SelectedIndex = 1; // Ollama (Local)
            FastBaseUrlBox.Text = "http://localhost:11434/v1";
            FastModelBox.Text = "qwen3.5:4b";
        }

        private void PresetFastGemini_Click(object sender, RoutedEventArgs e)
        {
            HybridRoutingCheck.IsChecked = true;
            FastProviderCombo.SelectedIndex = 2; // Gemini
            FastModelBox.Text = GeminiProvider.DefaultModel;
        }

        private void AddPresetContext7_Click(object sender, RoutedEventArgs e)
        {
            _mcpServers.RemoveAll(s => string.Equals(s.Name, "context7", StringComparison.OrdinalIgnoreCase));
            _mcpServers.Add(new McpServerConfig
            {
                Name = "context7",
                Command = "npx.cmd",
                Arguments = "-y @upstash/context7-mcp",
                Enabled = true
            });
            RefreshMcpList();
        }

        private void AddPresetPlaywright_Click(object sender, RoutedEventArgs e)
        {
            _mcpServers.RemoveAll(s => string.Equals(s.Name, "playwright", StringComparison.OrdinalIgnoreCase));
            _mcpServers.Add(new McpServerConfig
            {
                Name = "playwright",
                Command = "npx.cmd",
                Arguments = "-y @playwright/mcp@latest",
                Enabled = true
            });
            RefreshMcpList();
        }

        private void AddMcpServer_Click(object sender, RoutedEventArgs e)
        {
            string name = McpNameBox.Text.Trim();
            string cmdOrUrl = McpCmdBox.Text.Trim();
            string args = McpArgsBox.Text.Trim();
            string envRaw = McpEnvBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(cmdOrUrl))
            {
                MessageBox.Show(this, "Please provide both a server name and a command (e.g. 'npx') or Streamable HTTP URL (https://...).", "MCP Server", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var pairs = ParseKeyValuePairs(envRaw);
            bool isHttp = cmdOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          cmdOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (isHttp && !McpClientService.IsValidHttpUrl(cmdOrUrl))
            {
                MessageBox.Show(this, "Please provide a valid absolute http:// or https:// URL for Streamable HTTP MCP.", "MCP Server", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var cfg = isHttp
                ? new McpServerConfig
                {
                    Name = name,
                    Transport = "http",
                    Url = cmdOrUrl,
                    Headers = pairs,
                    Enabled = true
                }
                : new McpServerConfig
                {
                    Name = name,
                    Transport = "stdio",
                    Command = cmdOrUrl,
                    Arguments = args,
                    Env = pairs,
                    Enabled = true
                };

            _mcpServers.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            _mcpServers.Add(cfg);
            McpNameBox.Clear();
            McpCmdBox.Clear();
            McpArgsBox.Clear();
            McpEnvBox.Clear();
            RefreshMcpList();
        }

        private static Dictionary<string, string> ParseKeyValuePairs(string raw)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return dict;

            foreach (string segment in raw.Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = segment.IndexOf('=');
                if (eq <= 0) continue;
                string key = segment[..eq].Trim();
                string val = segment[(eq + 1)..].Trim();
                if (!string.IsNullOrEmpty(key))
                {
                    dict[key] = val;
                }
            }
            return dict;
        }

        private void RemoveMcpServer_Click(object sender, RoutedEventArgs e)
        {
            int idx = McpListBox.SelectedIndex;
            if (idx >= 0 && idx < _mcpServers.Count)
            {
                _mcpServers.RemoveAt(idx);
                RefreshMcpList();
            }
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            combo.SelectedIndex = 0;
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
        }

        private void TestVoice_Click(object sender, RoutedEventArgs e)
        {
            var previewSettings = _mainWindow.LoadFullSettings();
            ApplyVoiceControlsToSettings(previewSettings);
            _mainWindow.VoiceService.ResetTtsCooldowns();
            _mainWindow.VoiceService.SpeakAsync(
                "Hey! Your build passed with zero errors, and you have a meeting in fifteen minutes.",
                previewSettings);
        }

        private void StopVoice_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.VoiceService.StopSpeaking();
        }

        private void ApplyVoiceControlsToSettings(SlimeSettings s)
        {
            s.VoiceTtsEnabled = VoiceTtsCheck.IsChecked == true;
            s.VoiceTtsEngine = (TtsEngineCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Auto";
            s.KittenTtsModel = KittenModelCombo.Text.Trim();
            s.KittenTtsVoice = string.IsNullOrWhiteSpace(KittenVoiceBox.Text) ? "Serena" : KittenVoiceBox.Text.Trim();
            if (double.TryParse(KittenSpeedBox.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double spd))
                s.KittenTtsSpeed = Math.Clamp(spd, 0.7, 1.5);
            s.EdgeTtsVoice = string.IsNullOrWhiteSpace(EdgeVoiceCombo.Text) ? "en-US-AvaMultilingualNeural" : EdgeVoiceCombo.Text.Trim();
            s.EdgeTtsRate = string.IsNullOrWhiteSpace(EdgeRateBox.Text) ? "+0%" : EdgeRateBox.Text.Trim();
            s.EdgeTtsPitch = string.IsNullOrWhiteSpace(EdgePitchBox.Text) ? "+0Hz" : EdgePitchBox.Text.Trim();

            s.VoiceVadAutoStopEnabled = VadAutoStopCheck.IsChecked == true;
            s.VoiceScreenAwareModeEnabled = VoiceScreenAwareCheck.IsChecked == true;
            s.VoiceHandsFreeCallModeEnabled = VoiceHandsFreeCheck.IsChecked == true;
            s.VoicePttHotkey = string.IsNullOrWhiteSpace(PttHotkeyCombo.Text) ? GlobalHotkeyHelper.DefaultPttHotkey : PttHotkeyCombo.Text.Trim();
            s.VoicePttMouseButton = (PttMouseCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Mouse5";
            s.VoiceSttProvider = (SttProviderCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Auto";
            s.GroqApiKey = GroqKeyBox.Text.Trim();
            s.WhisperCliPath = WhisperCliPathBox.Text.Trim();
            s.WhisperModelPath = WhisperModelPathBox.Text.Trim();
        }

        private void OpenSkillsFolder_Click(object sender, RoutedEventArgs e)
        {
            string folder = _brainManager.SkillsFolderPath;
            if (!string.IsNullOrWhiteSpace(folder))
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
            }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var s = _mainWindow.LoadFullSettings();
            s.SelectedProvider = (ProviderCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Gemini";
            s.GeminiKey = GeminiKeyBox.Text.Trim();
            s.ClaudeKey = ClaudeKeyBox.Text.Trim();
            s.OpenAiCompatibleBaseUrl = OpenAiBaseUrlBox.Text.Trim();
            s.OpenAiCompatibleModel = OpenAiModelBox.Text.Trim();
            s.OpenAiCompatibleApiKey = OpenAiKeyBox.Text.Trim();
            s.HybridRoutingEnabled = HybridRoutingCheck.IsChecked == true;
            s.FastProvider = (FastProviderCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
            s.FastBaseUrl = FastBaseUrlBox.Text.Trim();
            s.FastModel = FastModelBox.Text.Trim();
            s.FastApiKey = FastApiKeyBox.Text.Trim();
            s.ResponseLanguage = (LanguageCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Auto";

            string oldVault = s.ObsidianVaultPath;
            s.ObsidianVaultPath = ObsidianPathBox.Text.Trim();
            s.ReposRootPath = ReposPathBox.Text.Trim();
            s.WslReposRootPath = WslReposPathBox.Text.Trim();
            s.GitHubToken = GitHubTokenBox.Text.Trim();
            s.SlackToken = SlackTokenBox.Text.Trim();
            s.GmailEnabled = GmailEnabledCheck.IsChecked == true;

            s.DiscordBridgeEnabled = DiscordEnabledCheck.IsChecked == true;
            s.DiscordBotToken = DiscordTokenBox.Text.Trim();
            s.DiscordAllowedUserId = DiscordUserIdBox.Text.Trim();

            ApplyVoiceControlsToSettings(s);
            s.ActivityTimelineEnabled = TimelineEnabledCheck.IsChecked == true;
            s.ActivityTimelineOcrEnabled = TimelineOcrCheck.IsChecked == true;
            s.ActivityTimelineExcludedPatterns = TimelineExcludedBox.Text.Trim();
            s.RequireApprovalForSensitiveActions = ApprovalGateCheck.IsChecked == true;
            s.AiDynamicReactionsEnabled = AiDynamicReactionsCheck.IsChecked == true;
            s.QuickBarEnabled = QuickBarEnabledCheck.IsChecked == true;
            s.QuickBarHotkey = string.IsNullOrWhiteSpace(QuickBarHotkeyBox.Text) ? "Alt+Space" : QuickBarHotkeyBox.Text.Trim();
            s.AllowDesktopRoaming = RoamingCheck.IsChecked == true;
            s.AutoStartWithWindows = AutoStartCheck.IsChecked == true;
            s.AgentHookHubEnabled = AgentHookHubEnabledCheck.IsChecked == true;
            s.AgentHookAutoApproveSafeCommands = AgentHookAutoApproveCheck.IsChecked == true;
            s.AgentHookSafeCommandPrefixes = string.IsNullOrWhiteSpace(AgentHookPrefixesBox.Text)
                ? AgentHookPolicy.DefaultSafeCommandPrefixes
                : AgentHookPrefixesBox.Text.Trim();
            s.McpServers = _mcpServers.ToList();

            _mainWindow.SaveFullSettings(s);

            if (!string.IsNullOrWhiteSpace(s.ObsidianVaultPath) &&
                !string.Equals(oldVault, s.ObsidianVaultPath, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(s.ObsidianVaultPath))
            {
                _brainManager.RelocateToObsidian(s.ObsidianVaultPath);
            }

            _mainWindow.VoiceService.ResetTtsCooldowns();
            if (!s.VoiceTtsEnabled)
            {
                _mainWindow.VoiceService.StopSpeaking();
            }

            if (!_mainWindow.RegisterPttHotkey(s.VoicePttHotkey))
            {
                MessageBox.Show(
                    this,
                    $"Could not register global Push-to-Talk hotkey '{s.VoicePttHotkey}'. Another app may already be using it — try 'Win+Shift+Z' or 'Ctrl+Shift+Alt+V'.",
                    "Push-to-Talk Hotkey",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            _mainWindow.ConfigureMousePttButton(s.VoicePttMouseButton);
            _mainWindow.SetHandsFreeCallMode(s.VoiceHandsFreeCallModeEnabled);
            if (s.QuickBarEnabled)
            {
                if (!_mainWindow.RegisterQuickBarHotkey(s.QuickBarHotkey))
                {
                    MessageBox.Show(
                        this,
                        $"Could not register Quick Command Bar hotkey '{s.QuickBarHotkey}'. Another app (like PowerToys Run or Raycast) may already be using it — try 'Win+Shift+Space' or 'Ctrl+Alt+Space'.",
                        "Quick Command Bar Hotkey",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            else
            {
                _mainWindow.UnregisterQuickBarHotkey();
            }

            if (s.AgentHookHubEnabled) _mainWindow.StartAgentHookHub();
            else _mainWindow.StopAgentHookHub();

            _mainWindow.ApplyActiveProgressionVisuals();

            _mainWindow.StartDiscordBridgeIfConfigured();
            _mainWindow.RefreshPhase5MenuChecks();

            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void ApplyActiveTheme()
        {
            var activeTheme = _mainWindow.GetActiveThemePalette();
            Background = MainWindow.BrushFromHex(activeTheme.WindowBgHex, System.Windows.Media.Brushes.Black);
            Foreground = MainWindow.BrushFromHex(activeTheme.TextPrimaryHex, System.Windows.Media.Brushes.White);
        }

        private void OpenAvatarSettings_Click(object sender, RoutedEventArgs e)
        {
            // SettingsWindow is shown modally, so open AvatarWindow modally from here to avoid input lock and preserve unsaved edits.
            var dlg = new AvatarWindow(_mainWindow, _brainManager) { Owner = this };
            dlg.ShowDialog();
            ApplyActiveTheme();
        }

        private string? _editingFactText;

        private void InitMemoryInspector()
        {
            MemoryCategoryCombo.ItemsSource = Enum.GetValues(typeof(MemoryCategory));
            MemoryCategoryCombo.SelectedItem = MemoryCategory.Fact;
            RefreshMemoryList();
        }

        private void RefreshMemoryList()
        {
            var mem = _brainManager.LoadMemory();
            var entries = LivingMemoryInspector.ListEntries(mem, MemorySearchBox.Text);
            MemoryListBox.ItemsSource = entries;
            MemoryStatusText.Text = $"Showing {entries.Count} memory item(s). Changes sync to local Hybrid RAG.";
        }

        private void MemorySearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshMemoryList();

        private void ClearMemorySearch_Click(object sender, RoutedEventArgs e)
        {
            MemorySearchBox.Text = "";
            RefreshMemoryList();
        }

        private void MemoryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (MemoryListBox.SelectedItem is not MemoryInspectorEntry entry) return;
            _editingFactText = entry.IsFact ? entry.Content : null;
            MemoryKeyBox.Text = entry.IsFact ? "" : entry.Key;
            MemoryCategoryCombo.SelectedItem = entry.Category;
            MemoryContentBox.Text = entry.Content;
            MemoryTagsBox.Text = entry.TagsCsv;
            MemoryImportanceCombo.SelectedIndex = Math.Clamp(entry.Importance - 1, 0, 4);
        }

        private void NewMemoryEntry_Click(object sender, RoutedEventArgs e)
        {
            _editingFactText = null;
            MemoryListBox.SelectedItem = null;
            MemoryKeyBox.Text = "";
            MemoryCategoryCombo.SelectedItem = MemoryCategory.Fact;
            MemoryContentBox.Text = "";
            MemoryTagsBox.Text = "";
            MemoryImportanceCombo.SelectedIndex = 2;
            MemoryContentBox.Focus();
        }

        private void SaveMemoryEntry_Click(object sender, RoutedEventArgs e)
        {
            var mem = _brainManager.LoadMemory();
            var cat = MemoryCategoryCombo.SelectedItem is MemoryCategory c ? c : MemoryCategory.Fact;
            int imp = Math.Clamp(MemoryImportanceCombo.SelectedIndex + 1, 1, 5);

            var (ok, msg) = LivingMemoryInspector.UpsertEntry(
                mem,
                MemoryKeyBox.Text,
                cat,
                MemoryContentBox.Text,
                MemoryTagsBox.Text,
                imp,
                _editingFactText);

            if (ok)
            {
                _brainManager.SaveMemory(mem);
                _mainWindow.RequestHybridRagReindex();
                _editingFactText = null;
                RefreshMemoryList();
            }
            MemoryStatusText.Text = ok ? $"✅ {msg}" : $"⚠️ {msg}";
        }

        private void DeleteMemoryEntry_Click(object sender, RoutedEventArgs e)
        {
            if (MemoryListBox.SelectedItem is not MemoryInspectorEntry entry)
            {
                MemoryStatusText.Text = "Select a memory item from the list to delete.";
                return;
            }

            var mem = _brainManager.LoadMemory();
            var (ok, msg) = LivingMemoryInspector.DeleteEntry(mem, entry);
            if (ok)
            {
                _brainManager.SaveMemory(mem);
                _mainWindow.RequestHybridRagReindex();
                NewMemoryEntry_Click(sender, e);
                RefreshMemoryList();
            }
            MemoryStatusText.Text = ok ? $"✅ {msg}" : $"⚠️ {msg}";
        }
    }
}
