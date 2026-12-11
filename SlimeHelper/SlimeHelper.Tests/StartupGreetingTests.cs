using System;
using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class StartupGreetingTests
    {
        [Fact]
        public void PickStartupGreeting_RecognizesLongAbsence()
        {
            var rng = new Random(42);
            var (status, msg) = SlimeResponses.PickStartupGreeting(
                new DateTime(2026, 12, 11, 10, 0, 0),
                TimeSpan.FromDays(10),
                "Mikko",
                rng);

            Assert.Equal("HURRAY", status);
            Assert.Contains("10 days", msg);
            Assert.Contains("Mikko", msg);
        }

        [Fact]
        public void PickStartupGreeting_RecognizesShortAbsenceAndDayTimeSpecials()
        {
            var rng = new Random(7);

            var (awayStatus, awayMsg) = SlimeResponses.PickStartupGreeting(
                new DateTime(2026, 12, 11, 10, 0, 0),
                TimeSpan.FromDays(3),
                "Mikko",
                rng);
            Assert.Equal("CUTE", awayStatus);
            Assert.Contains("Mikko", awayMsg);

            // Friday afternoon
            var (friStatus, friMsg) = SlimeResponses.PickStartupGreeting(
                new DateTime(2026, 12, 11, 15, 30, 0), // Friday
                TimeSpan.FromHours(4),
                "Mikko",
                rng);
            Assert.Equal("STREAK", friStatus);
            Assert.Contains("Friday", friMsg, StringComparison.OrdinalIgnoreCase);

            // Late night
            var (nightStatus, _) = SlimeResponses.PickStartupGreeting(
                new DateTime(2026, 12, 10, 23, 30, 0),
                TimeSpan.FromHours(2),
                "Mikko",
                rng);
            Assert.Equal("TIRED", nightStatus);
        }

        [Fact]
        public void PickNonRepeating_AvoidsImmediateRepeats()
        {
            var pool = new[] { "Joke A", "Joke B", "Joke C" };
            var rng = new Random(1);

            string first = SlimeResponses.PickNonRepeating(pool, rng);
            string second = SlimeResponses.PickNonRepeating(pool, rng);
            string third = SlimeResponses.PickNonRepeating(pool, rng);

            Assert.NotEqual(first, second);
            Assert.NotEqual(second, third);
            Assert.NotEqual(first, third);
        }

        [Fact]
        public void GetContextReaction_NeverRepeatsExcludedMessageBackToBack()
        {
            var rng = new Random(123);
            string? previous = null;

            for (int i = 0; i < 20; i++)
            {
                var reaction = SlimeResponses.GetContextReaction("GITHUB", rng, previous);
                Assert.NotNull(reaction);
                Assert.NotEqual(previous, reaction!.Value.Message);
                previous = reaction.Value.Message;
            }
        }
    }
}
