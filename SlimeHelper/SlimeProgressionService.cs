using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SlimeHelper
{
    public sealed class SlimeProgression
    {
        public int TotalXp { get; set; } = 0;
        public int Level { get; set; } = 1;
        public int DailyStreak { get; set; } = 0;
        public int LongestStreak { get; set; } = 0;
        public int StreakFreezes { get; set; } = 1;
        public string? LastCheckInDate { get; set; } // yyyy-MM-dd (local date)
        public string? LastDailyPokeDate { get; set; } // yyyy-MM-dd
        public DateTime? LastChatXpUtc { get; set; }
        public DateTime? LastBreakXpUtc { get; set; }
        public int HourlyCodeBonusCount { get; set; } = 0;
        public string? HourlyCodeBonusBucket { get; set; } // yyyy-MM-dd-HH

        // Counters for Achievements
        public int TotalChats { get; set; } = 0;
        public int TotalDailyPokes { get; set; } = 0;
        public int TotalNotesOrTodos { get; set; } = 0;
        public int TotalBreaksTaken { get; set; } = 0;
        public int TotalGreenBuilds { get; set; } = 0;
        public int TotalTestFilesCreated { get; set; } = 0;
        public int TotalExternalAgentStops { get; set; } = 0;
        public int MaxContinuousSessionMinutes { get; set; } = 0;

        public List<string> UnlockedAchievements { get; set; } = new();

        // Equipped cosmetic & personality unlocks (100% skin-independent)
        public string SelectedThemeId { get; set; } = "classic";
        public string SelectedBurstId { get; set; } = "drops";
        public string SelectedAuraId { get; set; } = "none";
        public string SelectedToneId { get; set; } = "classic";
    }

    public sealed record SlimeUnlockOption(
        string Id,
        string DisplayName,
        int RequiredLevel,
        string Description);

    public sealed record SlimeThemePalette(
        string Id,
        string DisplayName,
        int RequiredLevel,
        string WindowBgHex,
        string PanelBgHex,
        string BorderHex,
        string AccentHex,
        string BubbleBgHex,
        string BubbleTextHex,
        string BubbleBorderHex,
        string TextPrimaryHex,
        string TextMutedHex);

    public sealed record SlimeBurstStyle(
        string Id,
        string DisplayName,
        int RequiredLevel,
        string[] Symbols);

    public sealed record SlimeAuraStyle(
        string Id,
        string DisplayName,
        int RequiredLevel,
        string? GlowColorHex,
        double BlurRadius,
        double Opacity);

    public sealed record SlimeTonePack(
        string Id,
        string DisplayName,
        int RequiredLevel,
        string PromptInstruction);

    public sealed record SlimeAchievementDef(
        string Id,
        string Name,
        string Description,
        int BonusXp);

    public sealed class ProgressionGrantResult
    {
        public int XpAwarded { get; set; }
        public bool LeveledUp { get; set; }
        public int NewLevel { get; set; }
        public string NewTitle { get; set; } = "";
        public bool UsedStreakFreeze { get; set; }
        public bool EarnedNewFreeze { get; set; }
        public List<SlimeAchievementDef> NewlyUnlockedAchievements { get; } = new();
        public List<string> NewlyUnlockedItems { get; } = new();

        public bool HasCelebration => LeveledUp || NewlyUnlockedAchievements.Count > 0;
    }

    /// <summary>
    /// Pure, UI-free progression engine for SlimeHelper (#5 Dev-Tamagotchi):
    /// universal XP sources (office, gaming, everyday + dev bonus), soft level curve,
    /// forgiving daily streaks (Weekend Grace + automatic Streak Freezes), 11 achievements,
    /// and 100% skin-independent unlocks (Unified App Themes, Poke/Milestone Bursts, Subtle Auras, Tone Packs).
    /// </summary>
    public static class SlimeProgressionService
    {
        public const int MaxStreakFreezes = 3;

        public static readonly IReadOnlyList<SlimeThemePalette> Themes =
        [
            new("classic", "Classic Midnight", 1,
                WindowBgHex: "#151824", PanelBgHex: "#1E2235", BorderHex: "#353D5C", AccentHex: "#2E7D5B",
                BubbleBgHex: "#FFFDF5", BubbleTextHex: "#141620", BubbleBorderHex: "#2B3048",
                TextPrimaryHex: "#F2F4FF", TextMutedHex: "#9AA3C2"),
            new("sakura", "Cozy Sakura", 2,
                WindowBgHex: "#1F1622", PanelBgHex: "#2B1E30", BorderHex: "#5C3C63", AccentHex: "#D46A9E",
                BubbleBgHex: "#FFF5FA", BubbleTextHex: "#2B1624", BubbleBorderHex: "#D46A9E",
                TextPrimaryHex: "#FFF0F7", TextMutedHex: "#C9A5BA"),
            new("cyber", "Cyber Neon", 4,
                WindowBgHex: "#0E1326", PanelBgHex: "#151D38", BorderHex: "#28588A", AccentHex: "#00C8D7",
                BubbleBgHex: "#101B33", BubbleTextHex: "#DFFBFF", BubbleBorderHex: "#00C8D7",
                TextPrimaryHex: "#E6FDFF", TextMutedHex: "#7FB6CC"),
            new("matrix", "Terminal Matrix", 6,
                WindowBgHex: "#0D1510", PanelBgHex: "#132118", BorderHex: "#245435", AccentHex: "#2ECC71",
                BubbleBgHex: "#0F1D14", BubbleTextHex: "#C8FACC", BubbleBorderHex: "#2ECC71",
                TextPrimaryHex: "#DCFFDF", TextMutedHex: "#7BB588"),
            new("golden", "Golden Legend", 10,
                WindowBgHex: "#1D1912", PanelBgHex: "#2A2418", BorderHex: "#7A6230", AccentHex: "#E0A82E",
                BubbleBgHex: "#FFF9E6", BubbleTextHex: "#261E0C", BubbleBorderHex: "#D49B24",
                TextPrimaryHex: "#FFF6DB", TextMutedHex: "#C7B27C")
        ];

        public static readonly IReadOnlyList<SlimeBurstStyle> Bursts =
        [
            new("drops", "Classic Drops", 1, ["💧", "✨"]),
            new("stars", "Pixel Stars", 3, ["⭐", "✨", "🌟"]),
            new("neon", "Neon Sparks", 5, ["⚡", "💠", "✨"]),
            new("sakura", "Sakura Petals", 7, ["🌸", "💖", "✨"]),
            new("confetti", "Gold Confetti", 10, ["🎉", "👑", "⭐", "✨"])
        ];

        public static readonly IReadOnlyList<SlimeAuraStyle> Auras =
        [
            new("none", "None", 1, null, 0, 0),
            new("cyan", "Soft Cyan", 3, "#4CE3FF", 18, 0.55),
            new("sakura", "Sakura Glow", 5, "#FF7EC3", 18, 0.55),
            new("emerald", "Emerald Glow", 8, "#3EE890", 20, 0.60),
            new("gold", "Golden Aura", 12, "#FFD15C", 22, 0.68)
        ];

        public static readonly IReadOnlyList<SlimeTonePack> Tones =
        [
            new("classic", "Classic Witty", 1, ""),
            new("cozy", "Cozy & Chill", 3, "Adopt a warm, cozy, relaxed tone — calm, supportive, and encouraging."),
            new("hype", "Hype Coach", 5, "Adopt an energetic, uplifting hype-coach tone — celebrate wins and keep momentum high."),
            new("snark", "Playful Snark", 8, "Dial up playful, friendly sarcasm and witty banter while staying genuinely helpful."),
            new("zen", "Zen Minimalist", 12, "Adopt a serene, crisp, minimalist Zen tone — clear, grounded, and concise.")
        ];

        public static readonly IReadOnlyList<SlimeAchievementDef> Achievements =
        [
            // Universal achievements (office, gaming, everyday)
            new("first_hello", "First Hello", "Had your first conversation with Slime", 25),
            new("week_warrior", "Week Warrior", "Reached a 5-day streak", 75),
            new("unstoppable", "Unstoppable", "Reached a 14-day streak", 150),
            new("in_the_zone", "In the Zone", "Completed a 60-minute continuous focus session", 60),
            new("hydration_hero", "Hydration Hero", "Took 5 hourly breaks", 40),
            new("night_owl", "Night Owl", "Used Slime after 23:00", 40),
            new("best_friend", "Best Friend", "Shared 10 daily pokes with Slime", 50),
            new("organized_mind", "Organized Mind", "Saved 5 notes, todos, or reminders", 50),
            // Bonus dev achievements
            new("all_green", "All Green", "Celebrated your first passing CI build", 50),
            new("test_believer", "Test Believer", "Created 5 test files", 50),
            new("agent_commander", "Agent Commander", "Completed 10 external agent runs via /hooks", 75)
        ];

        public static bool IsDevBonusAchievement(string? achievementId) => achievementId is
            "all_green" or "test_believer" or "agent_commander";

        /// <summary>
        /// Returns (Current, Target, Unit) progress toward a given achievement.
        /// Already-unlocked achievements always report Current == Target.
        /// </summary>
        public static (int Current, int Target, string Unit) GetAchievementProgress(SlimeProgression prog, string achievementId)
        {
            bool unlocked = prog.UnlockedAchievements.Contains(achievementId, StringComparer.OrdinalIgnoreCase);
            var (raw, target, unit) = achievementId switch
            {
                "first_hello" => (prog.TotalChats, 1, ""),
                "week_warrior" => (prog.DailyStreak, 5, "d"),
                "unstoppable" => (prog.DailyStreak, 14, "d"),
                "in_the_zone" => (prog.MaxContinuousSessionMinutes, 60, "m"),
                "hydration_hero" => (prog.TotalBreaksTaken, 5, ""),
                "night_owl" => (unlocked ? 1 : 0, 1, ""),
                "best_friend" => (prog.TotalDailyPokes, 10, ""),
                "organized_mind" => (prog.TotalNotesOrTodos, 5, ""),
                "all_green" => (prog.TotalGreenBuilds, 1, ""),
                "test_believer" => (prog.TotalTestFilesCreated, 5, ""),
                "agent_commander" => (prog.TotalExternalAgentStops, 10, ""),
                _ => (0, 1, "")
            };

            return (unlocked ? target : Math.Clamp(raw, 0, target), target, unit);
        }

        /// <summary>
        /// Returns a short description of the next cosmetic/tone unlock above <paramref name="currentLevel"/>,
        /// or null if all rewards are unlocked.
        /// </summary>
        public static string? GetNextUnlockHint(int currentLevel)
        {
            var upcoming = new List<(int Level, string Label)>();
            foreach (var t in Themes.Where(x => x.RequiredLevel > currentLevel))
                upcoming.Add((t.RequiredLevel, $"{t.DisplayName} theme"));
            foreach (var b in Bursts.Where(x => x.RequiredLevel > currentLevel))
                upcoming.Add((b.RequiredLevel, $"{b.DisplayName} burst"));
            foreach (var a in Auras.Where(x => x.RequiredLevel > currentLevel))
                upcoming.Add((a.RequiredLevel, $"{a.DisplayName} aura"));
            foreach (var tn in Tones.Where(x => x.RequiredLevel > currentLevel))
                upcoming.Add((tn.RequiredLevel, $"{tn.DisplayName} tone"));

            if (upcoming.Count == 0) return null;
            int nextLvl = upcoming.Min(x => x.Level);
            var names = upcoming.Where(x => x.Level == nextLvl).Select(x => x.Label).ToList();
            return $"Next at Lvl {nextLvl}: {string.Join(", ", names)}";
        }

        /// <summary>
        /// XP required to advance from <paramref name="level"/> to <paramref name="level"/> + 1.
        /// Lvl 1->2 = 100 XP, Lvl 2->3 = 150 XP, +50 XP per level.
        /// </summary>
        public static int XpForNextLevel(int level)
        {
            int lvl = Math.Max(1, level);
            return 100 + (lvl - 1) * 50;
        }

        /// <summary>
        /// Computes (Level, CurrentXpInLevel, XpNeededForNextLevel) from cumulative TotalXp.
        /// </summary>
        public static (int Level, int XpInLevel, int XpNeeded) ComputeLevelState(int totalXp)
        {
            int xp = Math.Max(0, totalXp);
            int level = 1;
            while (true)
            {
                int needed = XpForNextLevel(level);
                if (xp < needed)
                {
                    return (level, xp, needed);
                }
                xp -= needed;
                level++;
            }
        }

        public static string GetTitleForLevel(int level) => level switch
        {
            >= 20 => "Mythic Slime",
            >= 16 => "Grand Companion",
            >= 12 => "Sidekick Legend",
            >= 8 => "Flow Master",
            >= 5 => "Focus Companion",
            >= 3 => "Desk Buddy",
            _ => "Pocket Slime"
        };

        public static SlimeThemePalette GetActiveTheme(SlimeProgression? prog)
        {
            int lvl = prog?.Level ?? 1;
            string id = prog?.SelectedThemeId ?? "classic";
            var match = Themes.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && lvl >= t.RequiredLevel);
            return match ?? Themes[0];
        }

        public static SlimeBurstStyle GetActiveBurst(SlimeProgression? prog)
        {
            int lvl = prog?.Level ?? 1;
            string id = prog?.SelectedBurstId ?? "drops";
            var match = Bursts.FirstOrDefault(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && lvl >= b.RequiredLevel);
            return match ?? Bursts[0];
        }

        public static SlimeAuraStyle GetActiveAura(SlimeProgression? prog)
        {
            int lvl = prog?.Level ?? 1;
            string id = prog?.SelectedAuraId ?? "none";
            var match = Auras.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && lvl >= a.RequiredLevel);
            return match ?? Auras[0];
        }

        public static SlimeTonePack GetActiveTone(SlimeProgression? prog)
        {
            int lvl = prog?.Level ?? 1;
            string id = prog?.SelectedToneId ?? "classic";
            var match = Tones.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && lvl >= t.RequiredLevel);
            return match ?? Tones[0];
        }

        /// <summary>
        /// Records a daily check-in at startup: awards +20 XP once per local calendar day,
        /// updates DailyStreak with Weekend Grace (Sat/Sun never break a streak) and automatic Streak Freeze.
        /// </summary>
        public static ProgressionGrantResult RecordDailyCheckIn(SlimeProgression prog, DateTime localNow)
        {
            var result = new ProgressionGrantResult { NewLevel = prog.Level, NewTitle = GetTitleForLevel(prog.Level) };
            string todayKey = localNow.ToString("yyyy-MM-dd");

            if (string.Equals(prog.LastCheckInDate, todayKey, StringComparison.Ordinal))
            {
                return result;
            }

            if (DateTime.TryParse(prog.LastCheckInDate, out DateTime lastDate))
            {
                int missedWeekdays = CountMissedWeekdays(lastDate.Date, localNow.Date);
                if (missedWeekdays == 0)
                {
                    prog.DailyStreak++;
                }
                else if (missedWeekdays <= prog.StreakFreezes)
                {
                    prog.StreakFreezes -= missedWeekdays;
                    prog.DailyStreak++;
                    result.UsedStreakFreeze = true;
                }
                else
                {
                    prog.DailyStreak = 1;
                }
            }
            else
            {
                prog.DailyStreak = 1;
            }

            if (prog.DailyStreak > prog.LongestStreak)
            {
                prog.LongestStreak = prog.DailyStreak;
            }

            // Earn 1 Streak Freeze every 7 streak days (capped at 3)
            if (prog.DailyStreak > 0 && prog.DailyStreak % 7 == 0 && prog.StreakFreezes < MaxStreakFreezes)
            {
                prog.StreakFreezes++;
                result.EarnedNewFreeze = true;
            }

            prog.LastCheckInDate = todayKey;
            ApplyXpAndCheckMilestones(prog, 20, localNow, result);
            return result;
        }

        /// <summary>
        /// Counts strictly missed weekdays (Mon–Fri) between lastDate (exclusive) and today (exclusive).
        /// Saturdays and Sundays never break a streak (Weekend Grace).
        /// </summary>
        public static int CountMissedWeekdays(DateTime lastDate, DateTime today)
        {
            if (today.Date <= lastDate.Date) return 0;
            int missed = 0;
            for (DateTime d = lastDate.Date.AddDays(1); d < today.Date; d = d.AddDays(1))
            {
                if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                {
                    missed++;
                }
            }
            return missed;
        }

        /// <summary>
        /// Awards XP for a named universal or dev event, respecting cooldowns/caps and checking achievements.
        /// Event types: "session_15m", "note_or_todo", "break_taken", "calendar_or_email", "chat_message",
        /// "daily_poke", "ci_green", "git_commit", "test_file", "agent_stop".
        /// </summary>
        public static ProgressionGrantResult RecordEvent(
            SlimeProgression prog,
            string eventType,
            DateTime localNow,
            DateTime utcNow,
            int sessionMinutes = 0)
        {
            var result = new ProgressionGrantResult { NewLevel = prog.Level, NewTitle = GetTitleForLevel(prog.Level) };
            int xp = 0;
            string ev = (eventType ?? "").Trim().ToLowerInvariant();
            string todayKey = localNow.ToString("yyyy-MM-dd");
            string hourBucket = localNow.ToString("yyyy-MM-dd-HH");

            switch (ev)
            {
                case "session_15m":
                    xp = 15;
                    if (sessionMinutes > prog.MaxContinuousSessionMinutes)
                    {
                        prog.MaxContinuousSessionMinutes = sessionMinutes;
                    }
                    break;

                case "note_or_todo":
                    xp = 10;
                    prog.TotalNotesOrTodos++;
                    break;

                case "break_taken":
                    if (prog.LastBreakXpUtc.HasValue && (utcNow - prog.LastBreakXpUtc.Value).TotalMinutes < 50)
                        return result;
                    prog.LastBreakXpUtc = utcNow;
                    prog.TotalBreaksTaken++;
                    xp = 10;
                    break;

                case "calendar_or_email":
                    xp = 10;
                    break;

                case "chat_message":
                    prog.TotalChats++;
                    if (!prog.LastChatXpUtc.HasValue || (utcNow - prog.LastChatXpUtc.Value).TotalMinutes >= 5)
                    {
                        prog.LastChatXpUtc = utcNow;
                        xp = 5;
                    }
                    break;

                case "daily_poke":
                    if (string.Equals(prog.LastDailyPokeDate, todayKey, StringComparison.Ordinal))
                        return result;
                    prog.LastDailyPokeDate = todayKey;
                    prog.TotalDailyPokes++;
                    xp = 5;
                    break;

                case "ci_green":
                    prog.TotalGreenBuilds++;
                    xp = 25;
                    break;

                case "git_commit":
                case "test_file":
                    if (ev == "test_file") prog.TotalTestFilesCreated++;
                    if (!string.Equals(prog.HourlyCodeBonusBucket, hourBucket, StringComparison.Ordinal))
                    {
                        prog.HourlyCodeBonusBucket = hourBucket;
                        prog.HourlyCodeBonusCount = 0;
                    }
                    if (prog.HourlyCodeBonusCount < 3)
                    {
                        prog.HourlyCodeBonusCount++;
                        xp = 15;
                    }
                    break;

                case "agent_stop":
                    prog.TotalExternalAgentStops++;
                    xp = 10;
                    break;

                default:
                    return result;
            }

            ApplyXpAndCheckMilestones(prog, xp, localNow, result);
            return result;
        }

        private static void ApplyXpAndCheckMilestones(
            SlimeProgression prog,
            int baseXp,
            DateTime localNow,
            ProgressionGrantResult result)
        {
            int previousLevel = Math.Max(1, prog.Level);
            if (baseXp > 0)
            {
                prog.TotalXp += baseXp;
                result.XpAwarded += baseXp;
            }

            // Evaluate achievements (may grant bonus XP)
            CheckAchievement(prog, "first_hello", prog.TotalChats >= 1, result);
            CheckAchievement(prog, "week_warrior", prog.DailyStreak >= 5, result);
            CheckAchievement(prog, "unstoppable", prog.DailyStreak >= 14, result);
            CheckAchievement(prog, "in_the_zone", prog.MaxContinuousSessionMinutes >= 60, result);
            CheckAchievement(prog, "hydration_hero", prog.TotalBreaksTaken >= 5, result);
            CheckAchievement(prog, "night_owl", localNow.Hour >= 23 || localNow.Hour < 4, result);
            CheckAchievement(prog, "best_friend", prog.TotalDailyPokes >= 10, result);
            CheckAchievement(prog, "organized_mind", prog.TotalNotesOrTodos >= 5, result);
            CheckAchievement(prog, "all_green", prog.TotalGreenBuilds >= 1, result);
            CheckAchievement(prog, "test_believer", prog.TotalTestFilesCreated >= 5, result);
            CheckAchievement(prog, "agent_commander", prog.TotalExternalAgentStops >= 10, result);

            var (newLevel, _, _) = ComputeLevelState(prog.TotalXp);
            prog.Level = newLevel;
            result.NewLevel = newLevel;
            result.NewTitle = GetTitleForLevel(newLevel);

            if (newLevel > previousLevel)
            {
                result.LeveledUp = true;
                CollectNewlyUnlockedItems(previousLevel, newLevel, result.NewlyUnlockedItems);
            }
        }

        private static void CheckAchievement(
            SlimeProgression prog,
            string id,
            bool condition,
            ProgressionGrantResult result)
        {
            if (!condition) return;
            if (prog.UnlockedAchievements.Contains(id, StringComparer.OrdinalIgnoreCase)) return;

            var def = Achievements.FirstOrDefault(a => a.Id == id);
            if (def == null) return;

            prog.UnlockedAchievements.Add(id);
            prog.TotalXp += def.BonusXp;
            result.XpAwarded += def.BonusXp;
            result.NewlyUnlockedAchievements.Add(def);
        }

        private static void CollectNewlyUnlockedItems(int oldLevel, int newLevel, List<string> target)
        {
            foreach (var t in Themes.Where(x => x.RequiredLevel > oldLevel && x.RequiredLevel <= newLevel))
                target.Add($"Theme: {t.DisplayName}");
            foreach (var b in Bursts.Where(x => x.RequiredLevel > oldLevel && x.RequiredLevel <= newLevel))
                target.Add($"Burst: {b.DisplayName}");
            foreach (var a in Auras.Where(x => x.RequiredLevel > oldLevel && x.RequiredLevel <= newLevel))
                target.Add($"Aura: {a.DisplayName}");
            foreach (var tn in Tones.Where(x => x.RequiredLevel > oldLevel && x.RequiredLevel <= newLevel))
                target.Add($"Tone: {tn.DisplayName}");
        }

        public static string BuildProgressBar(int current, int needed, int width = 12)
        {
            if (needed <= 0) needed = 100;
            double ratio = Math.Clamp((double)current / needed, 0.0, 1.0);
            int filled = (int)Math.Round(ratio * width);
            return $"[{new string('█', filled)}{new string('░', width - filled)}]";
        }

        public static string BuildStatsReport(SlimeProgression prog)
        {
            var (lvl, xpIn, xpNeed) = ComputeLevelState(prog.TotalXp);
            string title = GetTitleForLevel(lvl);
            var theme = GetActiveTheme(prog);
            var burst = GetActiveBurst(prog);
            var aura = GetActiveAura(prog);
            var tone = GetActiveTone(prog);

            var sb = new StringBuilder();
            sb.AppendLine($"**Level {lvl} — {title}**");
            sb.AppendLine($"XP: `{BuildProgressBar(xpIn, xpNeed)}` {xpIn}/{xpNeed} XP (Total: {prog.TotalXp} XP)");
            sb.AppendLine($"Streak: **{prog.DailyStreak} day(s)** (Best: {prog.LongestStreak}d · Freezes: {prog.StreakFreezes}/{MaxStreakFreezes} · Weekend Grace ON)");
            sb.AppendLine();
            sb.AppendLine("**Active Style (change in right-click → Avatar Settings):**");
            sb.AppendLine($"• Theme: **{theme.DisplayName}** ({Themes.Count(t => lvl >= t.RequiredLevel)}/{Themes.Count} unlocked)");
            sb.AppendLine($"• Burst: **{burst.DisplayName}** ({Bursts.Count(b => lvl >= b.RequiredLevel)}/{Bursts.Count} unlocked)");
            sb.AppendLine($"• Aura: **{aura.DisplayName}** ({Auras.Count(a => lvl >= a.RequiredLevel)}/{Auras.Count} unlocked)");
            sb.AppendLine($"• Tone: **{tone.DisplayName}** ({Tones.Count(t => lvl >= t.RequiredLevel)}/{Tones.Count} unlocked)");
            sb.AppendLine();
            sb.AppendLine($"**Achievements ({prog.UnlockedAchievements.Count}/{Achievements.Count}):**");
            foreach (var ach in Achievements)
            {
                bool done = prog.UnlockedAchievements.Contains(ach.Id, StringComparer.OrdinalIgnoreCase);
                sb.AppendLine(done
                    ? $"• [x] **{ach.Name}** — {ach.Description}"
                    : $"• [ ] {ach.Name} — {ach.Description}");
            }

            return sb.ToString().TrimEnd();
        }
    }
}
