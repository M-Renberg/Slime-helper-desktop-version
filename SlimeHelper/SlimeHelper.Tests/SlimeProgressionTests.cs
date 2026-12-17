using System;
using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class SlimeProgressionTests
    {
        [Fact]
        public void ComputeLevelState_FollowsSoftCurveAndUniversalTitles()
        {
            Assert.Equal((1, 0, 100), SlimeProgressionService.ComputeLevelState(0));
            Assert.Equal((2, 0, 150), SlimeProgressionService.ComputeLevelState(100));
            Assert.Equal((3, 0, 200), SlimeProgressionService.ComputeLevelState(250));

            Assert.Equal("Pocket Slime", SlimeProgressionService.GetTitleForLevel(1));
            Assert.Equal("Desk Buddy", SlimeProgressionService.GetTitleForLevel(3));
            Assert.Equal("Focus Companion", SlimeProgressionService.GetTitleForLevel(5));
            Assert.Equal("Flow Master", SlimeProgressionService.GetTitleForLevel(8));
            Assert.Equal("Sidekick Legend", SlimeProgressionService.GetTitleForLevel(12));
            Assert.Equal("Grand Companion", SlimeProgressionService.GetTitleForLevel(16));
            Assert.Equal("Mythic Slime", SlimeProgressionService.GetTitleForLevel(20));
        }

        [Fact]
        public void DailyCheckIn_WeekendGraceAndStreakFreezeProtectStreak()
        {
            var prog = new SlimeProgression();

            // Friday check-in
            var fri = new DateTime(2026, 12, 11, 9, 0, 0); // Friday
            var r1 = SlimeProgressionService.RecordDailyCheckIn(prog, fri);
            Assert.Equal(20, r1.XpAwarded);
            Assert.Equal(1, prog.DailyStreak);
            Assert.Equal(1, prog.StreakFreezes);

            // Same day again -> no duplicate XP or streak bump
            var rDup = SlimeProgressionService.RecordDailyCheckIn(prog, fri.AddHours(3));
            Assert.Equal(0, rDup.XpAwarded);
            Assert.Equal(1, prog.DailyStreak);

            // Skip Saturday & Sunday -> Monday check-in (Weekend Grace: 0 missed weekdays!)
            var mon = new DateTime(2026, 12, 14, 9, 0, 0); // Monday
            var r2 = SlimeProgressionService.RecordDailyCheckIn(prog, mon);
            Assert.Equal(2, prog.DailyStreak);
            Assert.False(r2.UsedStreakFreeze);
            Assert.Equal(1, prog.StreakFreezes);

            // Miss Tuesday -> Wednesday check-in (1 missed weekday -> auto uses 1 Streak Freeze!)
            var wed = new DateTime(2026, 12, 16, 9, 0, 0); // Wednesday
            var r3 = SlimeProgressionService.RecordDailyCheckIn(prog, wed);
            Assert.Equal(3, prog.DailyStreak);
            Assert.True(r3.UsedStreakFreeze);
            Assert.Equal(0, prog.StreakFreezes);
        }

        [Fact]
        public void RecordEvent_EnforcesCooldownsUnlocksAchievementsAndLevelUps()
        {
            var prog = new SlimeProgression();
            var local = new DateTime(2026, 12, 17, 23, 15, 0); // Late night -> triggers Night Owl too
            var utc = local.ToUniversalTime();

            // First chat unlocks First Hello (+25) + Night Owl (+40) + 5 chat XP = 70 XP
            var r1 = SlimeProgressionService.RecordEvent(prog, "chat_message", local, utc);
            Assert.Equal(70, r1.XpAwarded);
            Assert.Contains(r1.NewlyUnlockedAchievements, a => a.Id == "first_hello");
            Assert.Contains(r1.NewlyUnlockedAchievements, a => a.Id == "night_owl");

            // Immediate second chat (within 5 min cooldown) -> 0 XP
            var r2 = SlimeProgressionService.RecordEvent(prog, "chat_message", local.AddMinutes(1), utc.AddMinutes(1));
            Assert.Equal(0, r2.XpAwarded);

            // Green CI build (+25) + All Green achievement (+50) -> crosses 100 XP -> Level 2 + Cozy Sakura Theme!
            var r3 = SlimeProgressionService.RecordEvent(prog, "ci_green", local.AddMinutes(10), utc.AddMinutes(10));
            Assert.True(r3.LeveledUp);
            Assert.Equal(2, r3.NewLevel);
            Assert.Contains("Theme: Cozy Sakura", r3.NewlyUnlockedItems);
        }

        [Fact]
        public void UnlockGating_RespectsRequiredLevelAndFormatsStatsReport()
        {
            var prog = new SlimeProgression
            {
                TotalXp = 0,
                Level = 1,
                SelectedThemeId = "golden", // requires Lvl 10
                SelectedAuraId = "gold"     // requires Lvl 12
            };

            // Locked items fall back to Level 1 defaults
            Assert.Equal("classic", SlimeProgressionService.GetActiveTheme(prog).Id);
            Assert.Equal("none", SlimeProgressionService.GetActiveAura(prog).Id);

            // At Level 12, both unlock
            prog.Level = 12;
            Assert.Equal("golden", SlimeProgressionService.GetActiveTheme(prog).Id);
            Assert.Equal("gold", SlimeProgressionService.GetActiveAura(prog).Id);

            string report = SlimeProgressionService.BuildStatsReport(prog);
            Assert.Contains("Pocket Slime", report); // TotalXp=0 computes level 1 in report
            Assert.Contains("Weekend Grace ON", report);
        }

        [Fact]
        public void AchievementProgressAndNextUnlockHint_ReflectCurrentState()
        {
            var prog = new SlimeProgression
            {
                DailyStreak = 3,
                MaxContinuousSessionMinutes = 45,
                TotalNotesOrTodos = 8,
                UnlockedAchievements = ["week_warrior", "night_owl"]
            };

            Assert.Equal((5, 5, "d"), SlimeProgressionService.GetAchievementProgress(prog, "week_warrior"));
            Assert.Equal((3, 14, "d"), SlimeProgressionService.GetAchievementProgress(prog, "unstoppable"));
            Assert.Equal((45, 60, "m"), SlimeProgressionService.GetAchievementProgress(prog, "in_the_zone"));
            Assert.Equal((5, 5, ""), SlimeProgressionService.GetAchievementProgress(prog, "organized_mind"));
            Assert.Equal((1, 1, ""), SlimeProgressionService.GetAchievementProgress(prog, "night_owl"));

            Assert.True(SlimeProgressionService.IsDevBonusAchievement("all_green"));
            Assert.False(SlimeProgressionService.IsDevBonusAchievement("first_hello"));

            string? hintLvl1 = SlimeProgressionService.GetNextUnlockHint(1);
            Assert.NotNull(hintLvl1);
            Assert.Contains("Lvl 2", hintLvl1);
            Assert.Contains("Cozy Sakura", hintLvl1);

            Assert.Null(SlimeProgressionService.GetNextUnlockHint(12));
        }
    }
}
