using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace SlimeHelper
{
    public partial class AvatarWindow : Window
    {
        private readonly MainWindow _mainWindow;
        private readonly SlimeBrainManager _brainManager;
        private SlimeSkinDescriptor? _activeSkin;

        private static readonly (int Level, string Title)[] TitleMilestones =
        [
            (1, "Pocket Slime"),
            (3, "Desk Buddy"),
            (5, "Focus Companion"),
            (8, "Flow Master"),
            (12, "Sidekick Legend"),
            (16, "Grand Companion"),
            (20, "Mythic Slime")
        ];

        public AvatarWindow(MainWindow mainWindow, SlimeBrainManager brainManager)
        {
            InitializeComponent();
            _mainWindow = mainWindow;
            _brainManager = brainManager;
            RefreshAll();
        }

        public void RefreshAll()
        {
            var mem = LoadMemorySafe();
            var prog = mem.Progression ?? new SlimeProgression();
            var theme = SlimeProgressionService.GetActiveTheme(prog);
            ApplyTheme(theme);
            RefreshProgression(prog, mem);
            RefreshSkins();
        }

        public void RefreshProgression(SlimeProgression? prog = null, SlimeMemory? memory = null)
        {
            memory ??= LoadMemorySafe();
            prog ??= memory.Progression ?? new SlimeProgression();

            var (lvl, xpIn, xpNeed) = SlimeProgressionService.ComputeLevelState(prog.TotalXp);
            string title = SlimeProgressionService.GetTitleForLevel(lvl);
            var activeAura = SlimeProgressionService.GetActiveAura(prog);

            HeroLevelText.Text = $"LVL {lvl}";
            HeroTitleText.Text = title;
            HeroTotalXpText.Text = $"{prog.TotalXp} XP total";
            HeroXpBar.Maximum = Math.Max(1, xpNeed);
            HeroXpBar.Value = xpIn;
            HeroXpDetailText.Text = $"{xpIn} / {xpNeed} XP to Lvl {lvl + 1}";
            HeroNextUnlockText.Text = SlimeProgressionService.GetNextUnlockHint(lvl) ?? "All level rewards unlocked!";

            HeroMoodText.Text = $"😊 Mood {memory.Mood}%";
            HeroMoodBar.Value = memory.Mood;
            HeroEnergyText.Text = $"⚡ Energy {memory.Energy}%";
            HeroEnergyBar.Value = memory.Energy;

            HeroStreakText.Text = $"{prog.DailyStreak}d";
            HeroStreakSubText.Text = $"Best {prog.LongestStreak}d · Grace ON";
            HeroFreezesText.Text = $"{prog.StreakFreezes} / {SlimeProgressionService.MaxStreakFreezes}";

            ApplyHeroAura(activeAura);
            BuildThemesGrid(prog, lvl);
            BuildBurstsGrid(prog, lvl);
            BuildAurasGrid(prog, lvl);
            BuildTonesGrid(prog, lvl);
            BuildAchievementsAndStats(prog, lvl);
        }

        public void ApplyTheme(SlimeThemePalette theme)
        {
            Resources["AvatarBg"] = MainWindow.BrushFromHex(theme.WindowBgHex, Brushes.Black);
            Resources["AvatarPanel"] = MainWindow.BrushFromHex(theme.PanelBgHex, Brushes.DarkSlateGray);
            Resources["AvatarCard"] = BrushWithAlpha(theme.WindowBgHex, 0xCC, Color.FromArgb(0xCC, 0x15, 0x18, 0x24));
            Resources["AvatarBorder"] = MainWindow.BrushFromHex(theme.BorderHex, Brushes.Gray);
            Resources["AvatarAccent"] = MainWindow.BrushFromHex(theme.AccentHex, Brushes.MediumSeaGreen);
            Resources["AvatarAccentSoft"] = BrushWithAlpha(theme.AccentHex, 0x30, Color.FromArgb(0x30, 0x2E, 0x7D, 0x5B));
            Resources["AvatarText"] = MainWindow.BrushFromHex(theme.TextPrimaryHex, Brushes.White);
            Resources["AvatarTextMuted"] = MainWindow.BrushFromHex(theme.TextMutedHex, Brushes.LightGray);
            Resources["AvatarTrack"] = BrushWithAlpha(theme.BorderHex, 0x55, Color.FromArgb(0x55, 0x35, 0x3D, 0x5C));
            Resources["AvatarHover"] = BrushWithAlpha(theme.BorderHex, 0x55, Color.FromArgb(0x55, 0x35, 0x3D, 0x5C));
        }

        public void RefreshSkins()
        {
            var skins = SlimeSkinService.DiscoverSkins(AppDomain.CurrentDomain.BaseDirectory);
            string currentSkinId = _mainWindow.LoadFullSettings().CurrentSkin ?? "Default";
            _activeSkin = skins.FirstOrDefault(s => s.Id.Equals(currentSkinId, StringComparison.OrdinalIgnoreCase))
                          ?? skins.FirstOrDefault();

            HeroPortraitImage.Source = _activeSkin != null ? LoadSkinThumbnail(_activeSkin.DirectoryPath, 160) : null;
            ExportSkinButton.IsEnabled = _activeSkin != null;
            DeleteSkinButton.IsEnabled = _activeSkin != null && !_activeSkin.IsBuiltIn;

            SkinsPanel.Children.Clear();
            foreach (var skin in skins)
            {
                bool isActive = _activeSkin != null && skin.Id.Equals(_activeSkin.Id, StringComparison.OrdinalIgnoreCase);
                SkinsPanel.Children.Add(CreateSkinCard(skin, isActive));
            }
        }

        private void ApplyHeroAura(SlimeAuraStyle aura)
        {
            if (string.IsNullOrWhiteSpace(aura.GlowColorHex))
            {
                HeroPortraitImage.Effect = null;
                return;
            }

            try
            {
                HeroPortraitImage.Effect = new DropShadowEffect
                {
                    Color = (Color)ColorConverter.ConvertFromString(aura.GlowColorHex),
                    ShadowDepth = 0,
                    BlurRadius = Math.Min(16, aura.BlurRadius),
                    Opacity = aura.Opacity
                };
            }
            catch
            {
                HeroPortraitImage.Effect = null;
            }
        }

        private void BuildThemesGrid(SlimeProgression prog, int level)
        {
            var active = SlimeProgressionService.GetActiveTheme(prog);
            ThemeCountText.Text = $"{SlimeProgressionService.Themes.Count(t => level >= t.RequiredLevel)}/{SlimeProgressionService.Themes.Count} unlocked";
            ThemesPanel.Children.Clear();

            foreach (var theme in SlimeProgressionService.Themes)
            {
                bool unlocked = level >= theme.RequiredLevel;
                bool selected = active.Id.Equals(theme.Id, StringComparison.OrdinalIgnoreCase);

                var swatches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
                swatches.Children.Add(CreateSwatch(theme.WindowBgHex, 24, 16, new CornerRadius(4, 0, 0, 4)));
                swatches.Children.Add(CreateSwatch(theme.PanelBgHex, 24, 16, new CornerRadius(0)));
                swatches.Children.Add(CreateSwatch(theme.AccentHex, 24, 16, new CornerRadius(0, 4, 4, 0)));

                var bubbleDot = new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = MainWindow.BrushFromHex(theme.BubbleBgHex, Brushes.White),
                    Stroke = MainWindow.BrushFromHex(theme.BubbleBorderHex, Brushes.Gray),
                    StrokeThickness = 1,
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                swatches.Children.Add(bubbleDot);

                var content = new StackPanel();
                content.Children.Add(swatches);
                content.Children.Add(new TextBlock
                {
                    Text = theme.DisplayName,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12.5,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                content.Children.Add(CreateStatusBadge(unlocked, selected, theme.RequiredLevel));

                var card = CreateSelectableCard(content, width: 140, unlocked, selected, () =>
                {
                    _mainWindow.UpdateProgressionSelection(p => p.SelectedThemeId = theme.Id);
                    RefreshAll();
                });
                ThemesPanel.Children.Add(card);
            }
        }

        private void BuildBurstsGrid(SlimeProgression prog, int level)
        {
            var active = SlimeProgressionService.GetActiveBurst(prog);
            BurstCountText.Text = $"{SlimeProgressionService.Bursts.Count(b => level >= b.RequiredLevel)}/{SlimeProgressionService.Bursts.Count} unlocked";
            BurstsPanel.Children.Clear();

            foreach (var burst in SlimeProgressionService.Bursts)
            {
                bool unlocked = level >= burst.RequiredLevel;
                bool selected = active.Id.Equals(burst.Id, StringComparison.OrdinalIgnoreCase);

                var content = new StackPanel();
                content.Children.Add(new TextBlock
                {
                    Text = string.Join(" ", burst.Symbols),
                    FontSize = 17,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                content.Children.Add(new TextBlock
                {
                    Text = burst.DisplayName,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12.5,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                content.Children.Add(CreateStatusBadge(unlocked, selected, burst.RequiredLevel));

                var card = CreateSelectableCard(content, width: 140, unlocked, selected, () =>
                {
                    _mainWindow.UpdateProgressionSelection(p => p.SelectedBurstId = burst.Id);
                    _mainWindow.SpawnThemedBurst(6);
                    RefreshProgression();
                });
                BurstsPanel.Children.Add(card);
            }
        }

        private void BuildAurasGrid(SlimeProgression prog, int level)
        {
            var active = SlimeProgressionService.GetActiveAura(prog);
            AuraCountText.Text = $"{SlimeProgressionService.Auras.Count(a => level >= a.RequiredLevel)}/{SlimeProgressionService.Auras.Count} unlocked";
            AurasPanel.Children.Clear();

            foreach (var aura in SlimeProgressionService.Auras)
            {
                bool unlocked = level >= aura.RequiredLevel;
                bool selected = active.Id.Equals(aura.Id, StringComparison.OrdinalIgnoreCase);

                var orbHost = new Grid { Height = 26, Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
                var orb = new Ellipse { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
                if (string.IsNullOrWhiteSpace(aura.GlowColorHex))
                {
                    orb.Fill = Brushes.Transparent;
                    orb.SetResourceReference(Shape.StrokeProperty, "AvatarBorder");
                    orb.StrokeThickness = 1.5;
                    orb.StrokeDashArray = new DoubleCollection { 2, 2 };
                }
                else
                {
                    orb.Fill = MainWindow.BrushFromHex(aura.GlowColorHex, Brushes.Cyan);
                    try
                    {
                        orb.Effect = new DropShadowEffect
                        {
                            Color = (Color)ColorConverter.ConvertFromString(aura.GlowColorHex),
                            ShadowDepth = 0,
                            BlurRadius = 10,
                            Opacity = 0.85
                        };
                    }
                    catch { }
                }
                orbHost.Children.Add(orb);

                var content = new StackPanel();
                content.Children.Add(orbHost);
                content.Children.Add(new TextBlock
                {
                    Text = aura.DisplayName,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12.5,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                content.Children.Add(CreateStatusBadge(unlocked, selected, aura.RequiredLevel));

                var card = CreateSelectableCard(content, width: 140, unlocked, selected, () =>
                {
                    _mainWindow.UpdateProgressionSelection(p => p.SelectedAuraId = aura.Id);
                    RefreshProgression();
                });
                AurasPanel.Children.Add(card);
            }
        }

        private void BuildTonesGrid(SlimeProgression prog, int level)
        {
            var active = SlimeProgressionService.GetActiveTone(prog);
            ToneCountText.Text = $"{SlimeProgressionService.Tones.Count(t => level >= t.RequiredLevel)}/{SlimeProgressionService.Tones.Count} unlocked";
            TonesPanel.Children.Clear();

            foreach (var tone in SlimeProgressionService.Tones)
            {
                bool unlocked = level >= tone.RequiredLevel;
                bool selected = active.Id.Equals(tone.Id, StringComparison.OrdinalIgnoreCase);

                var headerRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                headerRow.Children.Add(new TextBlock
                {
                    Text = tone.DisplayName,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Left
                });
                var badge = CreateStatusBadge(unlocked, selected, tone.RequiredLevel);
                badge.HorizontalAlignment = HorizontalAlignment.Right;
                badge.Margin = new Thickness(0);
                headerRow.Children.Add(badge);

                var desc = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(tone.PromptInstruction)
                        ? "Balanced, friendly, and playfully witty default tone."
                        : tone.PromptInstruction,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap
                };
                desc.SetResourceReference(TextBlock.ForegroundProperty, "AvatarTextMuted");

                var content = new StackPanel();
                content.Children.Add(headerRow);
                content.Children.Add(desc);

                var card = CreateSelectableCard(content, width: double.NaN, unlocked, selected, () =>
                {
                    _mainWindow.UpdateProgressionSelection(p => p.SelectedToneId = tone.Id);
                    RefreshProgression();
                });
                TonesPanel.Children.Add(card);
            }
        }

        private Border CreateSkinCard(SlimeSkinDescriptor skin, bool isActive)
        {
            var content = new StackPanel();

            var previewBox = new Border
            {
                Height = 112,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6),
                Margin = new Thickness(0, 0, 0, 8)
            };
            previewBox.SetResourceReference(Border.BackgroundProperty, "AvatarBg");
            var img = new Image
            {
                Source = LoadSkinThumbnail(skin.DirectoryPath, 180),
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            previewBox.Child = img;
            content.Children.Add(previewBox);

            content.Children.Add(new TextBlock
            {
                Text = skin.DisplayName,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string meta = skin.IsBuiltIn
                ? "Built-in"
                : $"Custom · v{skin.Manifest.Version} · {skin.Manifest.Author}";
            var metaText = new TextBlock
            {
                Text = meta,
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            };
            metaText.SetResourceReference(TextBlock.ForegroundProperty, "AvatarTextMuted");
            content.Children.Add(metaText);

            var status = new TextBlock
            {
                Text = isActive ? "✓ Active" : "Click to equip",
                FontSize = 10.5,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(0, 5, 0, 0)
            };
            status.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "AvatarAccent" : "AvatarTextMuted");
            content.Children.Add(status);

            return CreateSelectableCard(content, width: 170, unlocked: true, selected: isActive, () =>
            {
                _mainWindow.ApplySkin(skin.Id);
                SkinStatusText.Text = $"Active skin: {skin.DisplayName} (v{skin.Manifest.Version} by {skin.Manifest.Author}).";
                RefreshSkins();
            });
        }

        private void BuildAchievementsAndStats(SlimeProgression prog, int level)
        {
            int unlockedCount = SlimeProgressionService.Achievements.Count(a =>
                prog.UnlockedAchievements.Contains(a.Id, StringComparer.OrdinalIgnoreCase));
            int totalCount = SlimeProgressionService.Achievements.Count;
            AchievementCountText.Text = $"{unlockedCount} / {totalCount} unlocked";
            AchievementProgressBar.Maximum = Math.Max(1, totalCount);
            AchievementProgressBar.Value = unlockedCount;

            StatsGrid.Children.Clear();
            AddStatTile("CHATS", prog.TotalChats.ToString());
            AddStatTile("POKES", prog.TotalDailyPokes.ToString());
            AddStatTile("NOTES", prog.TotalNotesOrTodos.ToString());
            AddStatTile("BREAKS", prog.TotalBreaksTaken.ToString());
            AddStatTile("BEST FOCUS", $"{prog.MaxContinuousSessionMinutes}m");
            AddStatTile("GREEN CI", prog.TotalGreenBuilds.ToString());

            UniversalAchievementsPanel.Children.Clear();
            DevAchievementsPanel.Children.Clear();
            foreach (var ach in SlimeProgressionService.Achievements)
            {
                bool unlocked = prog.UnlockedAchievements.Contains(ach.Id, StringComparer.OrdinalIgnoreCase);
                var (current, target, unit) = SlimeProgressionService.GetAchievementProgress(prog, ach.Id);
                var card = CreateAchievementCard(ach, unlocked, current, target, unit);

                if (SlimeProgressionService.IsDevBonusAchievement(ach.Id))
                    DevAchievementsPanel.Children.Add(card);
                else
                    UniversalAchievementsPanel.Children.Add(card);
            }

            TitlesPanel.Children.Clear();
            foreach (var (reqLvl, title) in TitleMilestones)
            {
                bool reached = level >= reqLvl;
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 0, 6, 6),
                    Opacity = reached ? 1.0 : 0.48
                };
                pill.SetResourceReference(Border.BackgroundProperty, reached ? "AvatarAccentSoft" : "AvatarCard");
                pill.SetResourceReference(Border.BorderBrushProperty, reached ? "AvatarAccent" : "AvatarBorder");
                pill.Child = new TextBlock
                {
                    Text = $"Lvl {reqLvl} · {title}",
                    FontSize = 11.5,
                    FontWeight = reached ? FontWeights.SemiBold : FontWeights.Normal
                };
                TitlesPanel.Children.Add(pill);
            }
        }

        private void AddStatTile(string label, string value)
        {
            var tile = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 6, 0)
            };
            tile.SetResourceReference(Border.BackgroundProperty, "AvatarCard");
            tile.SetResourceReference(Border.BorderBrushProperty, "AvatarBorder");

            var stack = new StackPanel();
            var lbl = new TextBlock { Text = label, FontSize = 9.5, FontWeight = FontWeights.SemiBold };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "AvatarTextMuted");
            stack.Children.Add(lbl);
            stack.Children.Add(new TextBlock { Text = value, FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 0) });

            tile.Child = stack;
            StatsGrid.Children.Add(tile);
        }

        private Border CreateAchievementCard(SlimeAchievementDef ach, bool unlocked, int current, int target, string unit)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 8, 8),
                Opacity = unlocked ? 1.0 : 0.72
            };
            card.SetResourceReference(Border.BackgroundProperty, unlocked ? "AvatarAccentSoft" : "AvatarCard");
            card.SetResourceReference(Border.BorderBrushProperty, unlocked ? "AvatarAccent" : "AvatarBorder");

            var stack = new StackPanel();

            var top = new Grid();
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock
            {
                Text = unlocked ? "🏆" : "🔒",
                FontSize = 13,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            left.Children.Add(new TextBlock
            {
                Text = ach.Name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            });
            top.Children.Add(left);

            var xpPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 6, 1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            xpPill.SetResourceReference(Border.BackgroundProperty, unlocked ? "AvatarAccent" : "AvatarPanel");
            var xpText = new TextBlock
            {
                Text = $"+{ach.BonusXp} XP",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            };
            if (unlocked)
                xpText.Foreground = Brushes.White;
            else
                xpText.SetResourceReference(TextBlock.ForegroundProperty, "AvatarTextMuted");
            xpPill.Child = xpText;
            top.Children.Add(xpPill);
            stack.Children.Add(top);

            var desc = new TextBlock
            {
                Text = ach.Description,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 6)
            };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "AvatarTextMuted");
            stack.Children.Add(desc);

            var progRow = new Grid();
            progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var bar = new ProgressBar
            {
                Style = (Style)FindResource("RoundedProgressBar"),
                Height = 5,
                Minimum = 0,
                Maximum = Math.Max(1, target),
                Value = current,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(bar, 0);
            progRow.Children.Add(bar);

            var countLbl = new TextBlock
            {
                Text = unlocked ? "Done" : $"{current}{unit} / {target}{unit}",
                FontSize = 10.5,
                FontWeight = unlocked ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            countLbl.SetResourceReference(TextBlock.ForegroundProperty, unlocked ? "AvatarAccent" : "AvatarTextMuted");
            Grid.SetColumn(countLbl, 1);
            progRow.Children.Add(countLbl);

            stack.Children.Add(progRow);
            card.Child = stack;
            return card;
        }

        private Border CreateSelectableCard(UIElement content, double width, bool unlocked, bool selected, Action onClick)
        {
            var card = new Border
            {
                Width = width,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(selected ? 1.5 : 1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = unlocked ? Cursors.Hand : Cursors.Arrow,
                Opacity = unlocked ? 1.0 : 0.48,
                Child = content
            };
            card.SetResourceReference(Border.BackgroundProperty, selected ? "AvatarAccentSoft" : "AvatarCard");
            card.SetResourceReference(Border.BorderBrushProperty, selected ? "AvatarAccent" : "AvatarBorder");

            if (unlocked)
            {
                card.MouseEnter += (_, _) =>
                {
                    if (!selected) card.SetResourceReference(Border.BackgroundProperty, "AvatarHover");
                };
                card.MouseLeave += (_, _) =>
                {
                    if (!selected) card.SetResourceReference(Border.BackgroundProperty, "AvatarCard");
                };
                card.MouseLeftButtonUp += (_, _) => onClick();
            }

            return card;
        }

        private static TextBlock CreateStatusBadge(bool unlocked, bool selected, int requiredLevel)
        {
            var tb = new TextBlock
            {
                FontSize = 10.5,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(0, 4, 0, 0),
                Text = !unlocked
                    ? $"🔒 Lvl {requiredLevel}"
                    : selected ? "✓ Equipped" : "Unlocked"
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, selected ? "AvatarAccent" : "AvatarTextMuted");
            return tb;
        }

        private static Border CreateSwatch(string hex, double width, double height, CornerRadius radius)
        {
            var border = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = radius,
                Background = MainWindow.BrushFromHex(hex, Brushes.Gray),
                BorderThickness = new Thickness(0.5)
            };
            border.SetResourceReference(Border.BorderBrushProperty, "AvatarBorder");
            return border;
        }

        private static BitmapImage? LoadSkinThumbnail(string skinDir, int decodeHeight)
        {
            if (string.IsNullOrWhiteSpace(skinDir) || !Directory.Exists(skinDir)) return null;

            string? candidate = FindPreviewImagePath(skinDir);
            if (candidate == null) return null;

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelHeight = decodeHeight;
                bmp.UriSource = new Uri(candidate, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static string? FindPreviewImagePath(string skinDir)
        {
            string idle01 = Path.Combine(skinDir, "IDLE", "01.png");
            if (File.Exists(idle01)) return idle01;

            string idleDir = Path.Combine(skinDir, "IDLE");
            if (Directory.Exists(idleDir))
            {
                string? firstIdle = Directory.GetFiles(idleDir, "*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (firstIdle != null) return firstIdle;

                string baseLayer = Path.Combine(idleDir, "Layers", "base.png");
                if (File.Exists(baseLayer)) return baseLayer;
            }

            return Directory.GetFiles(skinDir, "*.png", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }

        private SlimeMemory LoadMemorySafe()
        {
            try
            {
                return _brainManager.LoadMemory() ?? new SlimeMemory();
            }
            catch
            {
                return new SlimeMemory();
            }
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

        private void TestBurst_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.SpawnThemedBurst(6);
        }

        private void ImportSkin_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import Portable Slime Skin (.slimeskin)",
                Filter = "Slime Skin Package (*.slimeskin;*.zip)|*.slimeskin;*.zip|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;

            var (ok, msg) = _mainWindow.ImportSkinPackageAndApply(dlg.FileName);
            SkinStatusText.Text = msg;
            if (ok) RefreshSkins();
        }

        private void ExportSkin_Click(object sender, RoutedEventArgs e)
        {
            if (_activeSkin == null) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = $"Export '{_activeSkin.DisplayName}' as .slimeskin",
                FileName = $"{SlimeSkinService.SanitizeSkinId(_activeSkin.Id)}.slimeskin",
                Filter = "Slime Skin Package (*.slimeskin)|*.slimeskin"
            };
            if (dlg.ShowDialog(this) != true) return;

            var (ok, msg) = SlimeSkinService.ExportPackage(_activeSkin, dlg.FileName);
            SkinStatusText.Text = ok ? $"✅ {msg}" : $"⚠️ {msg}";
        }

        private void DeleteCustomSkin_Click(object sender, RoutedEventArgs e)
        {
            if (_activeSkin == null || _activeSkin.IsBuiltIn)
            {
                SkinStatusText.Text = "⚠️ Built-in skins cannot be deleted.";
                return;
            }

            var confirm = MessageBox.Show(
                this,
                $"Delete custom skin '{_activeSkin.DisplayName}'?",
                "Delete Skin",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            string deletedId = _activeSkin.Id;
            var (ok, msg) = SlimeSkinService.DeleteUserSkin(deletedId);
            SkinStatusText.Text = ok ? $"✅ {msg}" : $"⚠️ {msg}";
            if (ok)
            {
                _mainWindow.ApplySkin("Default");
                RefreshSkins();
            }
        }

        private void OpenSkinsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string folder = SlimeSkinService.GetUserSkinsRoot();
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                SkinStatusText.Text = $"⚠️ Could not open skins folder: {ex.Message}";
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }
    }
}
