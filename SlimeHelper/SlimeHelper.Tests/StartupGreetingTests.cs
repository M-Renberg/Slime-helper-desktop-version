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

        [Fact]
        public void BuildDynamicQuipPrompt_RespectsLanguageAndWindowContext()
        {
            var now = new DateTime(2026, 12, 11, 14, 15, 0);
            var (sys, user) = SlimeResponses.BuildDynamicQuipPrompt(
                "WINDOW_CONTEXT",
                "GITHUB",
                "Pull requests · brandaboutme",
                "Swedish",
                now);

            Assert.Contains("Swedish", sys);
            Assert.Contains("GITHUB", user);
            Assert.Contains("Pull requests · brandaboutme", user);

            var (_, breakUser) = SlimeResponses.BuildDynamicQuipPrompt(
                "BREAK",
                null,
                null,
                "Auto",
                now);
            Assert.Contains("break", breakUser, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void SanitizeQuipOutput_StripsPrefixesQuotesAndRejectsErrors()
        {
            Assert.Equal("Ready to merge that PR?", SlimeResponses.SanitizeQuipOutput("Slime: \"Ready to merge that PR?\"\nSecond line ignored"));
            Assert.Null(SlimeResponses.SanitizeQuipOutput("Ugh, my brain hurts... (Error: 429)"));
            Assert.Null(SlimeResponses.SanitizeQuipOutput("My brain is empty! Please set my API Key"));
            Assert.Null(SlimeResponses.SanitizeQuipOutput("   "));
        }

        [Fact]
        public void SanitizeUserName_StripsSentencePrefixesQuotesAndPlaceholders()
        {
            Assert.Equal("Mikael", SlimeMemory.SanitizeUserName("User is \"Mikael\""));
            Assert.Equal("Mikael", SlimeMemory.SanitizeUserName("user is Mikael."));
            Assert.Equal("Mikael", SlimeMemory.SanitizeUserName("The user's name is Mikael!"));
            Assert.Equal("Mikael", SlimeMemory.SanitizeUserName("Användaren heter Mikael"));
            Assert.Equal("Mikael", SlimeMemory.SanitizeUserName("  \"Mikael\"  "));
            Assert.Equal("", SlimeMemory.SanitizeUserName("Master"));
            Assert.Equal("", SlimeMemory.SanitizeUserName("User"));
            Assert.Equal("", SlimeMemory.SanitizeUserName("   "));
            Assert.Equal("", SlimeMemory.SanitizeUserName("This is a very long sentence that definitely is not just a user name"));
        }

        [Fact]
        public void PickStartupGreeting_StripsDirtyPrefixAndSkipsMissingName()
        {
            var rng = new Random(5);
            var now = new DateTime(2026, 12, 10, 14, 0, 0);

            var (_, dirtyMsg) = SlimeResponses.PickStartupGreeting(now, TimeSpan.FromHours(3), "User is \"Mikael\"", rng);
            Assert.Contains("Mikael", dirtyMsg);
            Assert.DoesNotContain("User is", dirtyMsg, StringComparison.OrdinalIgnoreCase);

            var (_, noNameMsg) = SlimeResponses.PickStartupGreeting(now, TimeSpan.FromHours(3), "Master", rng);
            Assert.DoesNotContain("Master", noNameMsg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(", !", noNameMsg);
        }

        [Fact]
        public void PickStartupGreeting_AsksForNameOnFirstRunWhenUnknown()
        {
            var rng = new Random(3);
            var now = new DateTime(2026, 12, 10, 14, 0, 0);

            var (status, msg) = SlimeResponses.PickStartupGreeting(now, null, "Master", rng, isFirstRun: true);
            Assert.Equal("CUTE", status);
            Assert.Contains("?", msg);
            Assert.True(
                msg.Contains("name", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("call you", StringComparison.OrdinalIgnoreCase));

            // If a real name is already known, greet normally instead of asking
            var (_, knownMsg) = SlimeResponses.PickStartupGreeting(now, null, "Mikael", rng, isFirstRun: true);
            Assert.Contains("Mikael", knownMsg);
        }
    }
}
