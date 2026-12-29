using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SlimeHelper
{
    public partial class MainWindow
    {
        public void RecordMoodEvent(string eventType)
        {
            try
            {
                var memory = _brainManager.LoadMemory();
                memory.ApplyEvent(eventType);
                _brainManager.SaveMemory(memory);
                _currentBreathingMultiplier = memory.GetBreathingSpeedMultiplier();
                _currentMoodValue = memory.Mood;
                MoodChanged?.Invoke(memory);
            }
            catch { }
        }

        public void RequestHybridRagReindex()
        {
            _ = Task.Run(() => ReindexHybridRagAsync());
        }

        public SlimeProgression LoadProgression()
        {
            try
            {
                var mem = _brainManager.LoadMemory();
                return mem.Progression ?? new SlimeProgression();
            }
            catch
            {
                return new SlimeProgression();
            }
        }

        public SlimeThemePalette GetActiveThemePalette() =>
            SlimeProgressionService.GetActiveTheme(LoadProgression());

        public static SolidColorBrush BrushFromHex(string? hex, SolidColorBrush fallback)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                    brush.Freeze();
                    return brush;
                }
            }
            catch { }
            return fallback;
        }

        private readonly object _progressionLock = new();

        public void UpdateProgressionSelection(Action<SlimeProgression> mutate)
        {
            try
            {
                lock (_progressionLock)
                {
                    var mem = _brainManager.LoadMemory();
                    mem.Progression ??= new SlimeProgression();
                    mutate(mem.Progression);
                    _brainManager.SaveMemory(mem);
                }

                Dispatcher.InvokeAsync(() =>
                {
                    if (!_servicesDisposed) ApplyActiveProgressionVisuals();
                });
            }
            catch { }
        }

        public void OpenAvatarWindow()
        {
            if (_avatarWindow == null || !_avatarWindow.IsLoaded)
            {
                _avatarWindow = new AvatarWindow(this, _brainManager);
                _avatarWindow.Closed += (_, _) => _avatarWindow = null;
            }
            else
            {
                _avatarWindow.RefreshAll();
            }

            _avatarWindow.Show();
            if (_avatarWindow.WindowState == WindowState.Minimized)
            {
                _avatarWindow.WindowState = WindowState.Normal;
            }
            _avatarWindow.Activate();
        }

        private void OnOpenAvatarWindowClick(object sender, RoutedEventArgs e)
        {
            OpenAvatarWindow();
        }

        public void GrantProgressionXp(string eventType, int sessionMinutes = 0, bool celebrateBurst = false)
        {
            try
            {
                SlimeProgression snapshot;
                ProgressionGrantResult res;
                lock (_progressionLock)
                {
                    var mem = _brainManager.LoadMemory();
                    mem.Progression ??= new SlimeProgression();
                    res = SlimeProgressionService.RecordEvent(mem.Progression, eventType, DateTime.Now, DateTime.UtcNow, sessionMinutes);
                    _brainManager.SaveMemory(mem);
                    snapshot = mem.Progression;
                }

                Dispatcher.InvokeAsync(() =>
                {
                    if (_servicesDisposed) return;
                    RefreshHoverXpBar(snapshot);
                    _chatWindow?.RefreshProgressionBadge(snapshot);
                    _avatarWindow?.RefreshProgression(snapshot);
                    if (celebrateBurst) SpawnThemedBurst(4);
                    if (res.HasCelebration) CelebrateProgressionResult(res);
                });
            }
            catch { }
        }

        private void CelebrateProgressionResult(ProgressionGrantResult res)
        {
            if (_servicesDisposed) return;
            SpawnThemedBurst(6);
            PlaySounds("Idle.wav");

            string msg;
            if (res.LeveledUp)
            {
                string unlocks = res.NewlyUnlockedItems.Count > 0
                    ? $" Unlocked: {string.Join(", ", res.NewlyUnlockedItems)}!"
                    : "";
                msg = $"Level {res.NewLevel}! New title: {res.NewTitle}!{unlocks}";
            }
            else if (res.NewlyUnlockedAchievements.Count > 0)
            {
                var ach = res.NewlyUnlockedAchievements[0];
                msg = $"Achievement unlocked: {ach.Name} (+{ach.BonusXp} XP)!";
            }
            else
            {
                return;
            }

            if (!VoiceService.IsRecording && !_isAiBusy)
            {
                ShowTempMessage(msg, "HURRAY", 6);
            }
            _chatWindow?.AddSystemMessage($"[Progression] {msg}");
        }

        public void SpawnThemedBurst(int count = 3)
        {
            var burst = SlimeProgressionService.GetActiveBurst(LoadProgression());
            string symbol = burst.Symbols.Length > 0 ? burst.Symbols[rng.Next(burst.Symbols.Length)] : "✨";
            SpawnEmoteBurst(symbol, count, spin: false);
        }

        public void ApplyActiveProgressionVisuals()
        {
            var prog = LoadProgression();
            var theme = SlimeProgressionService.GetActiveTheme(prog);
            var aura = SlimeProgressionService.GetActiveAura(prog);

            // 1. Speech Bubble Theme
            if (SpeechBubble != null)
            {
                SpeechBubble.Background = BrushFromHex(theme.BubbleBgHex, Brushes.White);
                SpeechBubble.BorderBrush = BrushFromHex(theme.BubbleBorderHex, Brushes.Black);
            }
            if (SpeechText != null)
            {
                SpeechText.Foreground = BrushFromHex(theme.BubbleTextHex, Brushes.Black);
            }

            // 2. Subtle Static Aura (zero flying particles)
            System.Windows.Media.Effects.DropShadowEffect? auraEffect = null;
            if (!string.IsNullOrWhiteSpace(aura.GlowColorHex))
            {
                try
                {
                    auraEffect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = (Color)ColorConverter.ConvertFromString(aura.GlowColorHex),
                        ShadowDepth = 0,
                        BlurRadius = aura.BlurRadius,
                        Opacity = aura.Opacity
                    };
                }
                catch { }
            }
            if (PaperDollHost != null) PaperDollHost.Effect = auraEffect;
            if (SlimeImage != null) SlimeImage.Effect = auraEffect;
            if (ExternalAvatarHost != null) ExternalAvatarHost.Effect = auraEffect;

            // 3. Hover XP Pill Theme + live values
            if (HoverXpPill != null)
            {
                HoverXpPill.Background = BrushFromHex(theme.WindowBgHex, Brushes.Black);
                HoverXpPill.BorderBrush = BrushFromHex(theme.BorderHex, Brushes.Gray);
            }
            if (HoverXpBar != null)
            {
                HoverXpBar.Foreground = BrushFromHex(theme.AccentHex, Brushes.MediumSeaGreen);
            }
            if (HoverXpTitleText != null) HoverXpTitleText.Foreground = BrushFromHex(theme.TextPrimaryHex, Brushes.White);
            if (HoverXpStreakText != null) HoverXpStreakText.Foreground = BrushFromHex(theme.TextMutedHex, Brushes.LightGray);
            if (HoverXpValueText != null) HoverXpValueText.Foreground = BrushFromHex(theme.TextMutedHex, Brushes.LightGray);

            RefreshHoverXpBar(prog);

            // 4. Context Menu Theme
            ApplyContextMenuTheme(theme);

            // 5. Sync Unified Theme to open child windows
            _chatWindow?.ApplyTheme(theme, prog);
            _quickBarWindow?.ApplyTheme(theme);
            _avatarWindow?.ApplyTheme(theme);
        }

        private void ApplyContextMenuTheme(SlimeThemePalette theme)
        {
            if (SlimeContextMenu == null) return;

            var res = SlimeContextMenu.Resources;
            res["SlimeMenuBg"] = BrushWithAlpha(theme.WindowBgHex, 0xF4, Color.FromArgb(0xF4, 0x15, 0x18, 0x24));
            res["SlimeMenuBorder"] = BrushFromHex(theme.BorderHex, Brushes.Gray);
            res["SlimeMenuHover"] = BrushWithAlpha(theme.BorderHex, 0x66, Color.FromArgb(0x66, 0x35, 0x3D, 0x5C));
            res["SlimeMenuAccent"] = BrushFromHex(theme.AccentHex, Brushes.MediumSeaGreen);
            res["SlimeMenuSeparator"] = BrushWithAlpha(theme.BorderHex, 0x45, Color.FromArgb(0x45, 0x35, 0x3D, 0x5C));
            res["SlimeMenuText"] = BrushFromHex(theme.TextPrimaryHex, Brushes.White);
            res["SlimeMenuTextMuted"] = BrushFromHex(theme.TextMutedHex, Brushes.LightGray);
        }

        private static SolidColorBrush BrushWithAlpha(string? hex, byte alpha, Color fallback)
        {
            Color color = fallback;
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    var parsed = (Color)ColorConverter.ConvertFromString(hex);
                    color = Color.FromArgb(alpha, parsed.R, parsed.G, parsed.B);
                }
            }
            catch { }

            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void RefreshHoverXpBar(SlimeProgression? prog = null)
        {
            prog ??= LoadProgression();
            var (lvl, xpIn, xpNeed) = SlimeProgressionService.ComputeLevelState(prog.TotalXp);
            string title = SlimeProgressionService.GetTitleForLevel(lvl);

            if (HoverXpTitleText != null) HoverXpTitleText.Text = $"Lvl {lvl} · {title}";
            if (HoverXpStreakText != null) HoverXpStreakText.Text = prog.DailyStreak > 0 ? $"{prog.DailyStreak}d" : "";
            if (HoverXpBar != null)
            {
                HoverXpBar.Maximum = xpNeed;
                HoverXpBar.Value = xpIn;
            }
            if (HoverXpValueText != null) HoverXpValueText.Text = $"{xpIn} / {xpNeed} XP";
        }

        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            if (HoverXpPill != null)
            {
                RefreshHoverXpBar();
                HoverXpPill.Visibility = Visibility.Visible;
            }
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            if (HoverXpPill != null)
            {
                HoverXpPill.Visibility = Visibility.Collapsed;
            }
        }

        public SlimeMemory GetCurrentMoodMemory()
        {
            var memory = _brainManager.LoadMemory();
            _currentBreathingMultiplier = memory.GetBreathingSpeedMultiplier();
            _currentMoodValue = memory.Mood;
            return memory;
        }

    }
}
