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
            GitHubTokenBox.Text = s.GitHubToken ?? "";
            SlackTokenBox.Text = s.SlackToken ?? "";

            DiscordEnabledCheck.IsChecked = s.DiscordBridgeEnabled;
            DiscordTokenBox.Text = s.DiscordBotToken ?? "";
            DiscordUserIdBox.Text = s.DiscordAllowedUserId ?? "";

            VoiceTtsCheck.IsChecked = s.VoiceTtsEnabled;
            ApprovalGateCheck.IsChecked = s.RequireApprovalForSensitiveActions;
            RoamingCheck.IsChecked = s.AllowDesktopRoaming;
            AutoStartCheck.IsChecked = s.AutoStartWithWindows;

            _mcpServers.Clear();
            if (s.McpServers != null)
            {
                foreach (var srv in s.McpServers)
                {
                    _mcpServers.Add(new McpServerConfig
                    {
                        Name = srv.Name,
                        Command = srv.Command,
                        Arguments = srv.Arguments,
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
                .Select(s => $"{s.Name} — {s.Command} {s.Arguments}".Trim())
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
            string cmd = McpCmdBox.Text.Trim();
            string args = McpArgsBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(cmd))
            {
                MessageBox.Show(this, "Please provide both a server name and a command (e.g. 'npx').", "MCP Server", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _mcpServers.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            _mcpServers.Add(new McpServerConfig { Name = name, Command = cmd, Arguments = args, Enabled = true });
            McpNameBox.Clear();
            McpCmdBox.Clear();
            McpArgsBox.Clear();
            RefreshMcpList();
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
            s.ResponseLanguage = (LanguageCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Auto";

            string oldVault = s.ObsidianVaultPath;
            s.ObsidianVaultPath = ObsidianPathBox.Text.Trim();
            s.ReposRootPath = ReposPathBox.Text.Trim();
            s.GitHubToken = GitHubTokenBox.Text.Trim();
            s.SlackToken = SlackTokenBox.Text.Trim();

            s.DiscordBridgeEnabled = DiscordEnabledCheck.IsChecked == true;
            s.DiscordBotToken = DiscordTokenBox.Text.Trim();
            s.DiscordAllowedUserId = DiscordUserIdBox.Text.Trim();

            s.VoiceTtsEnabled = VoiceTtsCheck.IsChecked == true;
            s.RequireApprovalForSensitiveActions = ApprovalGateCheck.IsChecked == true;
            s.AllowDesktopRoaming = RoamingCheck.IsChecked == true;
            s.AutoStartWithWindows = AutoStartCheck.IsChecked == true;
            s.McpServers = _mcpServers.ToList();

            _mainWindow.SaveFullSettings(s);

            if (!string.IsNullOrWhiteSpace(s.ObsidianVaultPath) &&
                !string.Equals(oldVault, s.ObsidianVaultPath, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(s.ObsidianVaultPath))
            {
                _brainManager.RelocateToObsidian(s.ObsidianVaultPath);
            }

            if (!s.VoiceTtsEnabled)
            {
                _mainWindow.VoiceService.StopSpeaking();
            }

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
    }
}
