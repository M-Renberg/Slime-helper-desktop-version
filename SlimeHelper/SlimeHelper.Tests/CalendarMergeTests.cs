using System;
using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class CalendarMergeTests
    {
        private static readonly CalendarRef Primary = new("primary", "Primary", true);

        [Fact]
        public void PickNextEvent_SameDayOnly_SkipsFutureDayEvents()
        {
            var now = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.FromHours(1)); // Friday
            var mondayMeeting = new CalendarItem(
                Primary,
                "Monday Standup",
                new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(1)),
                AllDay: false,
                ICalUid: "uid-mon");

            Assert.Null(CalendarMerge.PickNextEvent(new[] { mondayMeeting }, now, sameDayOnly: true));
            Assert.Equal("Monday Standup", CalendarMerge.PickNextEvent(new[] { mondayMeeting }, now, sameDayOnly: false)?.Summary);
        }

        [Fact]
        public void PickNextEvent_SameDayOnly_ReturnsEarliestMeetingToday()
        {
            var now = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.FromHours(1)); // Friday
            var todayAllDay = new CalendarItem(
                Primary,
                "Focus Day",
                new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.FromHours(1)),
                AllDay: true,
                ICalUid: "uid-allday");
            var todayTimed = new CalendarItem(
                Primary,
                "Design Sync",
                new DateTimeOffset(2026, 12, 11, 14, 30, 0, TimeSpan.FromHours(1)),
                AllDay: false,
                ICalUid: "uid-sync");
            var mondayMeeting = new CalendarItem(
                Primary,
                "Monday Standup",
                new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(1)),
                AllDay: false,
                ICalUid: "uid-mon");

            var picked = CalendarMerge.PickNextEvent(new[] { mondayMeeting, todayAllDay, todayTimed }, now, sameDayOnly: true);

            Assert.NotNull(picked);
            Assert.Equal("Design Sync", picked!.Summary);
        }
    }
}
