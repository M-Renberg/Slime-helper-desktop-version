namespace SlimeHelper
{
    public static class SlimeResponses
    {
        private static readonly Random _rnd = new();
        private static readonly Queue<string> _recentIdleMessages = new();
        private static readonly object _recentIdleLock = new();
        private const int MaxRecentIdleHistory = 15;

        public static string PickRandom(IReadOnlyList<string> list)
        {
            if (list == null || list.Count == 0) return string.Empty;
            return list[_rnd.Next(list.Count)];
        }

        /// <summary>
        /// Picks a random item from <paramref name="list"/> while avoiding the last 15 shown idle popups.
        /// </summary>
        public static string PickNonRepeating(IReadOnlyList<string> list, Random? rng = null)
        {
            if (list == null || list.Count == 0) return string.Empty;
            var r = rng ?? _rnd;
            lock (_recentIdleLock)
            {
                var fresh = list.Where(m => !_recentIdleMessages.Contains(m)).ToList();
                string chosen = fresh.Count > 0 ? fresh[r.Next(fresh.Count)] : list[r.Next(list.Count)];
                RecordRecentIdleLocked(chosen);
                return chosen;
            }
        }

        private static void RecordRecentIdleLocked(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            _recentIdleMessages.Enqueue(message);
            while (_recentIdleMessages.Count > MaxRecentIdleHistory)
            {
                _recentIdleMessages.Dequeue();
            }
        }

        private static bool IsPlayfulMemoryCandidate(MemoryNode n)
        {
            if (string.IsNullOrWhiteSpace(n.Content)) return false;
            string c = n.Content;
            // Skip raw file paths, WSL UNC paths, URLs, and overly technical dumps so popups stay fun
            if (c.Contains(@"\\wsl", StringComparison.OrdinalIgnoreCase) ||
                c.Contains(":\\", StringComparison.Ordinal) ||
                c.Contains("http://", StringComparison.OrdinalIgnoreCase) ||
                c.Contains("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return c.Length is >= 8 and <= 120;
        }

        public static (string Status, string Message) PickIdleChatter(DateTime now, Random rng)
        {
            if (now.Hour is >= 23 or < 5 && rng.Next(0, 3) == 0)
            {
                return ("TIRED", "It's late. Slime is tired...");
            }
            if (now.DayOfWeek == DayOfWeek.Friday && now.Hour >= 15 && rng.Next(0, 3) == 0)
            {
                return ("STREAK", "It's Friday! Friday! Yey!");
            }
            if (now.DayOfWeek == DayOfWeek.Monday && now.Hour < 9 && rng.Next(0, 3) == 0)
            {
                return ("TIRED", "Monday... need coffee...");
            }
            if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday && rng.Next(0, 4) == 0)
            {
                return ("UNSURE", "Working on the weekend? Really?");
            }

            string randomThought = PickRandom(IdleThoughts);
            string[] randomReactions = { "IDLE", "CUTE", "THINKING", "HURRAY" };
            string selectedReaction = randomReactions[rng.Next(randomReactions.Length)];
            return (selectedReaction, randomThought);
        }

        /// <summary>
        /// Phase 4: Generates contextual, memory-aware, emoji-free idle thoughts based on active focus timers,
        /// time of day, open Markdown To-Do items, SlimeMemory nodes, and bound repositories.
        /// </summary>
        public static (string Status, string Message) PickContextualIdleChatter(
            DateTime now,
            Random rng,
            IReadOnlyList<string>? openTodos = null,
            IReadOnlyList<MemoryNode>? memoryNodes = null,
            IReadOnlyList<string>? boundRepoTags = null,
            (bool IsActive, int RemainingMinutes, string? TaskName)? focusStatus = null,
            (int Mood, int Energy)? moodState = null)
        {
            static string Shorten(string text, int maxLen = 65)
            {
                text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                return text.Length <= maxLen ? text : text[..(maxLen - 3)].TrimEnd() + "...";
            }

            // 1. Active Pomodoro / Focus session reminder (40% chance)
            if (focusStatus.HasValue && focusStatus.Value.IsActive && focusStatus.Value.RemainingMinutes > 0 && rng.Next(0, 5) < 2)
            {
                int mins = focusStatus.Value.RemainingMinutes;
                string? task = focusStatus.Value.TaskName;
                string msg = !string.IsNullOrWhiteSpace(task)
                    ? $"Stay locked in on '{Shorten(task, 45)}'! About {mins} min left on the timer."
                    : $"Focus mode going strong! About {mins} min left on the timer.";
                return ("NOTES", msg);
            }

            // 1b. Playful low-energy / rough-session care (33% chance)
            if (moodState.HasValue)
            {
                if (moodState.Value.Energy < 25 && rng.Next(0, 3) == 0)
                {
                    return ("TIRED", "My slime battery is at 12%... a quick stretch or coffee sounds amazing right now.");
                }
                if (moodState.Value.Mood < 35 && rng.Next(0, 3) == 0)
                {
                    return ("UNSURE", "Rough bugs today, huh? Don't worry, we'll outsmart them together!");
                }
            }

            // 2. Witty time-of-day rhythm (morning, lunch, afternoon dip, late night, Friday, weekend)
            if (now.Hour is >= 23 or < 5 && rng.Next(0, 3) == 0)
            {
                return ("TIRED", PickNonRepeating(LateNightThoughts, rng));
            }
            if (now.DayOfWeek == DayOfWeek.Friday && now.Hour >= 15 && rng.Next(0, 3) == 0)
            {
                return ("STREAK", "It's Friday afternoon! No risky deploys before the weekend, deal?");
            }
            if (now.DayOfWeek == DayOfWeek.Monday && now.Hour < 10 && rng.Next(0, 3) == 0)
            {
                return ("TIRED", "Monday morning... loading coffee.exe, please wait...");
            }
            if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday && rng.Next(0, 4) == 0)
            {
                return ("UNSURE", "Coding on the weekend? Dedication or procrastination — I respect both.");
            }
            if (now.Hour is >= 11 and <= 13 && rng.Next(0, 5) == 0)
            {
                return ("CUTE", PickNonRepeating(LunchThoughts, rng));
            }
            if (now.Hour is >= 14 and <= 16 && rng.Next(0, 5) == 0)
            {
                return ("THINKING", PickNonRepeating(AfternoonThoughts, rng));
            }

            // 3. Light contextual sprinkle (~25% total) so fun IdleThoughts stay the star of the show
            int roll = rng.Next(0, 100);

            if (roll < 12 && openTodos != null && openTodos.Count > 0)
            {
                string todo = Shorten(openTodos[rng.Next(openTodos.Count)], 55);
                string[] templates =
                {
                    $"Psst... '{todo}' is still waving at us from the To-Do list!",
                    $"Not to nag, buuut '{todo}' is still waiting for its moment to shine.",
                    $"Whenever you're ready, we could knock out '{todo}' next!"
                };
                return ("NOTES", templates[rng.Next(templates.Length)]);
            }

            if (roll is >= 12 and < 20 && memoryNodes != null && memoryNodes.Count > 0)
            {
                var candidates = memoryNodes.Where(IsPlayfulMemoryCandidate).ToList();
                if (candidates.Count > 0)
                {
                    var node = candidates[rng.Next(candidates.Count)];
                    string snippet = Shorten(node.Content, 60);
                    string msg = node.Category switch
                    {
                        MemoryCategory.UserPreference => $"Random thought — I still remember: {snippet}",
                        _ => $"Ooh, random brain spark: {snippet}"
                    };
                    return ("THINKING", msg);
                }
            }

            if (roll is >= 20 and < 26 && boundRepoTags != null && boundRepoTags.Count > 0)
            {
                string tag = boundRepoTags[rng.Next(boundRepoTags.Count)];
                string[] repoTemplates =
                {
                    $"Cheering you on in {tag}!",
                    $"How's {tag} treating you today? Any sneaky bugs?",
                    $"Just hanging out while you work your magic in {tag}."
                };
                return ("CUTE", repoTemplates[rng.Next(repoTemplates.Length)]);
            }

            // 4. Primary star: fun, non-repeating personality IdleThoughts (~74% of popups)
            string randomThought = PickNonRepeating(IdleThoughts, rng);
            string[] randomReactions = (moodState.HasValue && moodState.Value.Mood >= 80)
                ? new[] { "CUTE", "HURRAY", "IDLE", "FUNNY" }
                : new[] { "IDLE", "CUTE", "THINKING", "FUNNY" };
            string selectedReaction = randomReactions[rng.Next(randomReactions.Length)];
            return (selectedReaction, randomThought);
        }

        public static readonly string[] ConsoleResponses = new[]
        {
            "Writing in the console are we?",
            "Log, log, log...",
            "Debugging via text? Classic!",
            "Console spam incoming!",
            "I see what you are logging...",
            "To the console and beyond!"
        };

        public static readonly string[] DebugResponses = new[]
        {
            "D-D-Debugging? Let's squash it!",
            "Time to hunt some bugs!",
            "Breakpoint set — let's catch the culprit!",
            "I found what was wrong earlier, but forgot to tell you.",
            "Detective mode activated. Where is that bug hiding?",
            "Step over, step into... wait, why is that variable null?"
        };

        public static readonly string[] CoolResponses = new[]
        {
            "Oh yeah! Now we are talking!",
            "Hacker mode fully engaged!",
            "Hell yeah! Pure keyboard wizardry.",
            "Look at you flexing those dev skills!",
            "Certified 10x energy right there."
        };

        public static readonly string[] SwearResponses = new[]
        {
            "Hey! No swearing!",
            "Watch your language!",
            "My ears! (If I had any)",
            "Keep it clean, coder!",
            "I can't say words like that..."
        };

        public static readonly string[] CommentResponses = new[]
        {
            "Yeah, let's comment that out",
            "Do you think anyone will read that?",
            "Code comments, nice!"
        };

        public static readonly string[] TodoResponses = new[]
        {
            "Maybe we should just do it now?",
            "Don't put off until tomorrow...",
            "Another TODO list item?",
            "Will you really fix this?",
            "Adding to the pile..."
        };

        public static readonly string[] FunnyResponses = new[]
        {
            "I have no idea what that does.",
            "Looks like magic to me.",
            "Are you sure about that?",
            "If it works, don't touch it!",
            "Not sure what to put there?"
        };

        public static readonly string[] CopyPasteResponses = new[]
        {
            "Vibe coding detected!",
            "Did you write ANY of this yourself?",
            "StackOverflow or ChatGPT?",
            "I know where you got that code from!",
            "Copying you own code or someone else?",
            "Did an AI write that?",
            "Are we coding or assembling?"
        };

        public static readonly string[] TestFileCreatedResponses = new[]
        {
            "Writing tests? I love testing new things!",
            "Ooh, a new test file! Future-you is already grateful.",
            "Unit tests! Nothing beats that wall of green checkmarks.",
            "Testing like a pro! Let's catch those bugs before they hatch.",
            "A fresh test suite! Now that's clean engineering.",
            "Look at you writing tests first — very responsible!",
            "New test file spotted! Ready to break some edge cases?"
        };

        public static readonly string[] NewFileCreatedResponses = new[]
        {
            "Making a new file, are we?!",
            "Ooh, shiny new file! What are we building?",
            "Fresh blank canvas — let's fill it with clean code!",
            "Another file joins the repo! Keep that architecture tidy.",
            "New file detected! Hope you gave it a good name.",
            "Starting something new? I'm watching with curiosity!",
            "A wild new file appeared! Let's make it a good one."
        };

        public static readonly string[] FileDeletedResponses = new[]
        {
            "Well... we didn't need that anyway?",
            "Gone! Deleting code feels even better than writing it.",
            "Rest in peace, little file. You served us well.",
            "Poof! Good thing Git remembers everything... right?",
            "Spring cleaning in the repo! Out with the old.",
            "Another file sent to the shadow realm!",
            "Less code, fewer bugs — I approve of this deletion."
        };

        public static readonly string[] BreakResponses = new[]
        {
            "Almost an hour straight! Stretch those legs and grab some water.",
            "Hydration check! Stand up, roll your shoulders, and give your eyes a breather.",
            "Snack break! Even top-tier coders need fuel to keep shipping.",
            "Quick 5-minute walk? Your brain solves half the bugs while you're away from the keyboard.",
            "Posture and stretch break! Don't let your back turn into a curly brace.",
            "Eyes off the screen for a minute — look out a window and recharge!",
            "You've been locked in for a while! Refill your mug and come back sharp."
        };

        public static readonly string[] StreakPepTalkEarly = new[]
        {
            "You're officially in the zone! Keep that momentum rolling — you've got this!",
            "Nice rhythm! Real progress happens in stretches just like this, keep going!",
            "Flow state unlocked! One clean step at a time, you're doing great.",
            "Look at that focus! The hardest part is getting started, and you're already cruising.",
            "Solid focus streak going — your future self is going to thank you for this!"
        };

        public static readonly string[] StreakPepTalkDeep = new[]
        {
            "Deep-work mode engaged! You're crushing it — drop your shoulders, breathe, and keep going!",
            "Still locked in and staying sharp. That's seriously impressive focus!",
            "Unstoppable energy right now! Take a quick sip of water and keep shipping.",
            "This is where the real magic happens. You're making hard work look easy!",
            "You're on a serious roll — keep riding this wave, you're doing awesome!"
        };

        public static readonly string[] StreakPepTalkLegendary = new[]
        {
            "Over an hour locked in?! Absolute legend! Grab some water and stretch for 30 seconds so you stay sharp.",
            "Monster focus streak today — seriously proud of this pace! Don't forget to blink and hydrate.",
            "Peak developer mode achieved! Take a tiny breather at your next stopping point — you've earned it.",
            "Still going strong past the hour mark! You're carrying hard today, keep your energy up!"
        };

        public static string PickStreakPepTalk(int streakMinutes, Random rng)
        {
            string[] pool = streakMinutes >= 60
                ? StreakPepTalkLegendary
                : (streakMinutes >= 30 ? StreakPepTalkDeep : StreakPepTalkEarly);
            return pool[rng.Next(pool.Length)];
        }

        /// <summary>
        /// Generates a warm, dynamic startup greeting based on first-run status, day of week,
        /// time of day, and how long it has been since the user last ran SlimeHelper.
        /// </summary>
        public static (string Status, string Message) PickStartupGreeting(
            DateTime now,
            TimeSpan? awayDuration,
            string? userName = null,
            Random? rng = null,
            bool isFirstRun = false)
        {
            var r = rng ?? _rnd;
            string name = SlimeMemory.SanitizeUserName(userName);
            string nameSuffix = string.IsNullOrEmpty(name) ? "" : $", {name}";

            // 0. First launch without a known name: introduce Slime and ask for the user's name
            if (isFirstRun && string.IsNullOrEmpty(name))
            {
                string[] firstRun =
                [
                    "Hi there! I'm Slime, your desktop companion. What's your name?",
                    "Hey! Looks like it's our first time meeting — what should I call you?",
                    "Hello! I'm Slime! Before we dive in, what's your name?"
                ];
                return ("CUTE", firstRun[r.Next(firstRun.Length)]);
            }

            // 1. Long absence (7+ days)
            if (awayDuration.HasValue && awayDuration.Value.TotalDays >= 7)
            {
                int days = (int)Math.Floor(awayDuration.Value.TotalDays);
                string[] longAway =
                [
                    $"Welcome back{nameSuffix}! Whoa, it's been {days} days — I missed you! Ready to jump back in?",
                    $"Welcome back{nameSuffix}! Look who's back after {days} days — I kept your desk warm for you.",
                    $"Welcome back{nameSuffix}! {days} days without coding together — let's catch up!"
                ];
                return ("HURRAY", longAway[r.Next(longAway.Length)]);
            }

            // 2. A few days away (2-6 days)
            if (awayDuration.HasValue && awayDuration.Value.TotalDays >= 2)
            {
                int days = (int)Math.Floor(awayDuration.Value.TotalDays);
                string[] shortAway =
                [
                    $"Welcome back{nameSuffix}! It's been {days} days — what are we building today?",
                    $"Welcome back{nameSuffix}! Missed you these last couple of days — ready whenever you are.",
                    $"Welcome back{nameSuffix}! Fresh energy after {days} days away — let's make something cool."
                ];
                return ("CUTE", shortAway[r.Next(shortAway.Length)]);
            }

            // 3. Day-of-week specials
            if (now.DayOfWeek == DayOfWeek.Monday && now.Hour < 11)
            {
                string[] monday =
                [
                    $"Welcome back{nameSuffix}! New week, fresh start — let's ease into Monday together.",
                    $"Happy Monday{nameSuffix}! Grab some coffee and let's see what's on the board."
                ];
                return ("CUTE", monday[r.Next(monday.Length)]);
            }

            if (now.DayOfWeek == DayOfWeek.Friday && now.Hour >= 14)
            {
                string[] friday =
                [
                    $"Welcome back{nameSuffix}! Happy Friday afternoon — let's wrap up the week strong and skip risky deploys.",
                    $"Friday vibes{nameSuffix}! Let's ship the last bits cleanly and enjoy the weekend."
                ];
                return ("STREAK", friday[r.Next(friday.Length)]);
            }

            if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                string[] weekend =
                [
                    $"Welcome back{nameSuffix}! Weekend session? Let's keep it fun and chill today.",
                    $"Weekend coding{nameSuffix}! Cozy vibes only — what are we tinkering with?"
                ];
                return ("CUTE", weekend[r.Next(weekend.Length)]);
            }

            // 4. Time-of-day greetings
            if (now.Hour is >= 5 and < 12)
            {
                string[] morning =
                [
                    $"Welcome back{nameSuffix}! Good morning — ready to tackle today together?",
                    $"Good morning{nameSuffix}! Coffee first, then code — I'm right here whenever you need me.",
                    $"Welcome back{nameSuffix}! Fresh day, clean slate — what's first on the list?"
                ];
                return ("CUTE", morning[r.Next(morning.Length)]);
            }

            if (now.Hour is >= 12 and < 18)
            {
                string[] afternoon =
                [
                    $"Welcome back{nameSuffix}! Ready to get some good stuff shipped?",
                    $"Welcome back{nameSuffix}! Good to see you — what's on the agenda this afternoon?",
                    $"Good afternoon{nameSuffix}! Systems online and ready to help."
                ];
                return ("CUTE", afternoon[r.Next(afternoon.Length)]);
            }

            if (now.Hour is >= 18 and < 23)
            {
                string[] evening =
                [
                    $"Welcome back{nameSuffix}! Late-day coding session? I've got your back.",
                    $"Good evening{nameSuffix}! Let's get a few clean wins in before calling it a night."
                ];
                return ("CUTE", evening[r.Next(evening.Length)]);
            }

            string[] lateNight =
            [
                $"Welcome back{nameSuffix}! Midnight owl mode — let's keep it cozy, I'm awake with you.",
                $"Late-night session{nameSuffix}? Quiet hours are great for focus — just don't forget to rest!"
            ];
            return ("TIRED", lateNight[r.Next(lateNight.Length)]);
        }

        public static readonly string[] LateNightThoughts = new[]
        {
            "It's getting pretty late... even slimes need beauty sleep!",
            "Midnight coding hits different, huh? Don't stay up too late though!",
            "Yawn... my pixels are getting sleepy. One last commit?"
        };

        public static readonly string[] LunchThoughts = new[]
        {
            "Lunch check! Have you eaten, or are we running on pure caffeine?",
            "My stomach just made a dial-up noise. Time for food?",
            "Refuel time! Brain runs way better on real lunch than coffee alone."
        };

        public static readonly string[] AfternoonThoughts = new[]
        {
            "Afternoon check-in! Water, posture, deep breath — you're doing great.",
            "3 PM energy check: tea, coffee, or a 2-minute walk?",
            "Halfway through the afternoon — let's finish strong!"
        };

        public static readonly string[] IdleThoughts = new[]
        {
            "I wonder if I'm made of pixels or magic?",
            "Have you tried turning it off and on again?",
            "I saw a bug!.. Just kidding!",
            "Are we in the Matrix?",
            "So this is nice.",
            "I like it when you scroll, it's like a rollercoaster!",
            "Maybe we should commit so we have a backup?",
            "Slime is doing very important slime stuff.",
            "How about we take a short break to clear our heads?",
            "So this code goes here... and this string goes there...",
            "What if I just deleted this line of code?... Joking!",
            "Hum... hum... hum...",
            "It's all 1s and 0s down here.",
            "Light theme attracts bugs. Stay in the dark.",
            "I hope the Garbage Collector doesn't delete me...",
            "My cousin is a Minecraft slime. He's a bit square.",
            "Do I dream of electric sheep?",
            "Tabs or Spaces? Don't answer, I judge.",
            "Is Chrome eating all our RAM again?",
            "I bet you missed a semicolon somewhere. Just a feeling.",
            "It works on my machine... because I live in it.",
            "First I help you code, then I take over the world...",
            "Are you sure you saved that file? Like, really sure?",
            "I'm better than a rubber duck. I have personality.",
            "99 little bugs in the code... take one down... 127 bugs?!",
            "I tried to center a div once. I'm still traumatized.",
            "Please tell me you didn't push directly to main...",
            "It's getting warm in here. Is the CPU working hard?",
            "Posture check! Don't turn into a question mark.",
            "Recursion is cool. Recursion is cool. Recursion is...",
            "I don't read documentation. I guess and pray.",
            "There are 10 types of people. Those who know binary, and those who don't.",
            "More RGB lights equals more coding speed, right?",
            "I think your computer fan is trying to fly away.",
            "Mmm... spaghetti code. My favorite dish.",
            "Hydrate! Or you will dry out. I'm 90% water, so I know.",
            "Are we live on production? No? Phew.",
            "If it compiles on the first try, I get suspicious.",
            "Plot twist: the bug was a feature the whole time.",
            "Just vibing in the corner of your screen like a tiny supervisor.",
            "Wait... did that variable name always look like that?",
            "Remember: deleting code feels even better than writing it.",
            "Ctrl+Z is the greatest invention in human history."
        };

        public static readonly string[] UncommittedResponses = new[]
        {
            "Psst! You have uncommitted changes just sitting there...",
            "Are we ever going to commit this code, or should it stay in limbo?",
            "Lots of modified files! Time for a commit?",
            "Don't let your changes pile up too much, commit them!",
            "Hey, check your git status. Uncommitted changes detected!"
        };

        public static readonly string[] UnpushedResponses = new[]
        {
            "You have commits that aren't pushed yet! Share them with the world!",
            "Local commits waiting to be pushed... Don't keep them to yourself!",
            "Time to run git push! Let's sync up.",
            "Your code is safe locally, but how about a push?",
            "Psst, you're ahead of origin! Push those commits!"
        };

        public static readonly string[] PokeAnnoyedResponses = new[]
        {
            "Hey! Stop poking me!",
            "Cut it out! That's enough pokes!",
            "Okay, okay, I get it! Stop poking!",
            "My patience is getting squishy...",
            "Again?! Give my pixels a rest!"
        };

        public static readonly string[] PokeDizzyResponses = new[]
        {
            "Whoa, I'm getting dizzy!!",
            "Everything is spinning! Stop poking!!",
            "Too many pokes! System overload!",
            "Mercy! I'm losing my shape!"
        };

        public static readonly string[] WindowShakeResponses = new[]
        {
            "Whoa! Earthquake!!",
            "Stop shaking me! I'm gonna spill!",
            "Wheee-wait, no, too fast!!",
            "My head is spinning! Easy on the window!"
        };

        public static readonly string[] CodingWindowResponses = new[]
        {
            "Deep in the code! Let's build something cool.",
            "Focus mode activated. What are we building?",
            "Back to the editor! Let's crush some bugs.",
            "Code editor open and ready. You've got this!",
            "Fresh cursor, clean mind — let's write something your future self will love.",
            "Back in the workshop! Shipping features or hunting gremlins?"
        };

        public static readonly string[] MusicWindowResponses = new[]
        {
            "Ooh, good tunes! Music makes coding twice as fast.",
            "Picking out a good coding playlist?",
            "Turn up the volume, let's vibe and code!",
            "DJ mode! Every great commit needs a great soundtrack.",
            "Locking in the focus beats — nice choice!"
        };

        public static readonly string[] DistractionWindowResponses = new[]
        {
            "Taking a short break, or are we procrastinating?",
            "Wait a minute... this doesn't look like a code editor!",
            "Getting distracted? Don't forget what we were working on!",
            "A little break is fine, just don't fall down a rabbit hole!",
            "Aha! Caught red-handed on a side quest!",
            "Five-minute mental recharge? I'll allow it — just don't get sucked in!"
        };

        public static readonly string[] HighCpuResponses = new[]
        {
            "Whoa, heavy build! Hang in there, CPU!",
            "It's getting warm in here... the CPU is working really hard!",
            "Crunching numbers at full speed! What are we compiling?",
            "I can practically hear the fans spinning up from here!",
            "CPU is doing heavy lifting right now — stay cool, little chip!"
        };

        public static readonly string[] MeetingWindowResponses = new[]
        {
            "Meeting time! Don't forget to check if your mic is muted.",
            "Smile for the camera! I'll keep quiet while you're in the meeting.",
            "Another meeting? Could this one have been an email?",
            "In a call! Let me know if we need to take any notes.",
            "Call time! I'll behave in the corner until you're done."
        };

        public static readonly string[] EmailWindowResponses = new[]
        {
            "Checking emails? Hope it's good news and not spam!",
            "Inbox zero is a myth, but let's clear out the important ones.",
            "Reading mail! Don't click any suspicious links.",
            "Email patrol! Any exciting updates in the inbox?",
            "Clearing out the inbox — short replies, fast wins!"
        };

        public static readonly string[] ChatCommsWindowResponses = new[]
        {
            "Chatting with the team? Tell them Slime says hello!",
            "Checking messages! Any spicy memes or just work talk?",
            "Catching up on chat? Don't let the notifications overwhelm you.",
            "Unread pings! Let's see what the team is up to.",
            "Slack check! Quick reply and then back to the zone."
        };

        public static readonly string[] ApiTestingWindowResponses = new[]
        {
            "Testing endpoints! Fingers crossed for a 200 OK.",
            "Firing off API requests! Please no 500 Internal Server Error...",
            "Checking payloads and headers! Did the endpoint respond?",
            "JSON flying everywhere! Hope the response schema behaves.",
            "API pokes! If it's a 401, blame the auth token."
        };

        public static readonly string[] DatabaseWindowResponses = new[]
        {
            "Working with the database! Remember: never run DELETE without a WHERE clause.",
            "Querying data! Watch out for slow joins.",
            "Inspecting tables and schemas! Keep those migrations clean.",
            "Database dive! Always double-check if you're on dev or prod.",
            "SQL time! May your indexes be fast and your locks be short."
        };

        public static readonly string[] GitHubActionsWindowResponses = new[]
        {
            "Watching the pipeline run! Come on, all green checkmarks please...",
            "Checking GitHub Actions! Nothing beats a passing workflow.",
            "Staring at the CI build logs? I'm crossing my fingers for you!",
            "Pipeline watch! Please don't fail on a flaky test...",
            "CI roulette! Green means ship, red means coffee."
        };

        public static readonly string[] GitHubWindowResponses = new[]
        {
            "Browsing GitHub! Reviewing pull requests or hunting issues?",
            "Checking the repo on GitHub! Ready to merge?",
            "Looking at commits and branches! Keep that commit history tidy.",
            "GitHub time! Let's hope the diff is clean and the tests are green.",
            "Pull request patrol! Don't forget to check for sneaky edge cases.",
            "Back on GitHub! Ship it when it's ready, not a second before.",
            "Checking the repo! Anything waiting for your review?"
        };

        public static readonly string[] DeployCloudWindowResponses = new[]
        {
            "Checking Vercel! Are we shipping to production right now?",
            "Looking at deployments! Hope the preview build looks crisp.",
            "Cloud dashboard open! Ready to go live?",
            "Deployment check! Fingers crossed for zero rollbacks.",
            "Cloud control room! Please tell me it's not a Friday evening deploy."
        };

        public static readonly string[] TerminalWindowResponses = new[]
        {
            "Command line mode! Real hackers live in the terminal.",
            "Running shell commands! Just be careful with rm -rf.",
            "In the terminal! Scripting away at full speed.",
            "Terminal power! Clicking buttons is overrated anyway.",
            "Shell time! One clean command beats ten menus."
        };

        public static readonly string[] BrowserWindowResponses = new[]
        {
            "Researching in the browser? Let me know if you want me to look something up!",
            "Reading documentation or searching for answers? You'll find it!",
            "Surfing the web! Watch out so the browser doesn't eat all our RAM.",
            "Tab count check! How many browser tabs are we juggling today?",
            "Docs dive! Let me know if you want me to summarize something."
        };

        /// <summary>
        /// Classifies the foreground process name and window title into a context category.
        /// Specific web apps and IDE panels are matched before generic editors or browsers.
        /// </summary>
        public static string? ClassifyActiveWindow(string? processName, string? windowTitle)
        {
            string proc = (processName ?? "").Trim().ToLowerInvariant();
            string title = (windowTitle ?? "").Trim().ToLowerInvariant();

            if (proc is "slimehelper" or "slime" or "explorer" or "searchhost" or "shellexperiencehost" or "applicationframehost")
            {
                return null;
            }

            // 1. Meetings (Teams, Google Meet, Zoom)
            if (proc is "ms-teams" or "teams" or "zoom" ||
                title.Contains("google meet") || title.Contains("meet.google.com") ||
                title.Contains("microsoft teams") || title.Contains("zoom meeting"))
            {
                return "MEETING";
            }

            // 2. Email (Gmail, Outlook, Thunderbird)
            if (proc is "olk" or "outlook" or "thunderbird" ||
                title.Contains("gmail") || title.Contains("inbox -") || title.Contains("outlook"))
            {
                return "EMAIL";
            }

            // 3. Team & Community Chat (Slack, Discord)
            if (proc is "slack" or "discord" ||
                title.Contains("slack") || title.Contains("discord"))
            {
                return "CHAT_COMMS";
            }

            // 4. API Testing (Postman, Thunder Client, Insomnia, Bruno) - checked before CODING so Thunder Client inside VS Code matches here
            if (proc is "postman" or "insomnia" or "bruno" ||
                title.Contains("postman") || title.Contains("thunder client") ||
                title.Contains("thunderclient") || title.Contains("insomnia"))
            {
                return "API_TESTING";
            }

            // 5. Database tools (DBeaver, MySQL, pgAdmin, SSMS, DataGrip)
            if (proc is "dbeaver" or "mysql" or "mysqlworkbench" or "ssms" or "datagrip64" or "pgadmin4" ||
                title.Contains("dbeaver") || title.Contains("mysql") ||
                title.Contains("postgresql") || title.Contains("pgadmin"))
            {
                return "DATABASE";
            }

            // 6. GitHub Actions / CI Pipelines (checked before generic GitHub)
            if (title.Contains("github actions") || title.Contains("actions ·") ||
                title.Contains("workflow runs") || (title.Contains("github") && title.Contains("actions")))
            {
                return "GITHUB_ACTIONS";
            }

            // 7. GitHub (Repos, PRs, Issues, GitHub Desktop)
            if (proc is "githubdesktop" ||
                title.Contains("github") || title.Contains("pull request") || title.Contains("pull requests"))
            {
                return "GITHUB";
            }

            // 8. Cloud & Deployments (Vercel, Netlify, Railway, Cloudflare)
            if (title.Contains("vercel") || title.Contains("netlify") ||
                title.Contains("railway") || title.Contains("cloudflare"))
            {
                return "DEPLOY_CLOUD";
            }

            // 9. Terminals & Shells (Bash, Windows Terminal, PowerShell, CMD, etc.)
            if (proc is "windowsterminal" or "wt" or "powershell" or "pwsh" or "cmd" or "bash" or "sh" or "zsh" or "mintty" or "alacritty" or "wezterm-gui" ||
                title.Contains("git bash") || title.Contains("mingw64") ||
                title.Contains("windows powershell") || title.Contains("command prompt"))
            {
                return "TERMINAL";
            }

            // 10. Music apps and music tabs (checked before YouTube distraction so YouTube Music counts as music)
            if (proc is "spotify" or "musicbee" or "foobar2000" or "itunes" or "tidal" or "aimp" ||
                title.Contains("youtube music") || title.Contains("spotify"))
            {
                return "MUSIC";
            }

            // 11. Distraction / entertainment apps and sites
            if (proc is "steam" or "epicgameslauncher" or "battle.net" ||
                title.Contains("youtube") || title.Contains("reddit") || title.Contains("twitch") ||
                title.Contains("netflix") || title.Contains("tiktok") || title.Contains("9gag"))
            {
                return "DISTRACTION";
            }

            // 12. Coding editors and IDEs
            if (proc is "code" or "devenv" or "rider64" or "idea64" or "pycharm64" or "webstorm64" or "clion64" or "cursor" or "windsurf" or "nvim" or "vim" ||
                title.Contains("visual studio code") || title.Contains("microsoft visual studio") || title.Contains("jetbrains rider"))
            {
                return "CODING";
            }

            // 13. Web Browsers (Chrome, Firefox, Brave, Edge, etc. when not matching a specific web app above)
            if (proc is "chrome" or "firefox" or "brave" or "msedge" or "opera" or "vivaldi" or "arc")
            {
                return "BROWSER";
            }

            return null;
        }

        /// <summary>
        /// Returns an emoji-free status and spoken reaction for a given context category,
        /// avoiding repeating <paramref name="excludeMessage"/> when alternatives exist.
        /// </summary>
        public static (string Status, string Message)? GetContextReaction(string? category, Random rng, string? excludeMessage = null)
        {
            if (string.IsNullOrWhiteSpace(category)) return null;

            static string PickFrom(string[] pool, Random r, string? exclude)
            {
                if (pool.Length == 0) return "";
                if (pool.Length == 1 || string.IsNullOrEmpty(exclude))
                {
                    return pool[r.Next(pool.Length)];
                }

                var candidates = pool.Where(p => !string.Equals(p, exclude, StringComparison.Ordinal)).ToArray();
                return candidates.Length > 0 ? candidates[r.Next(candidates.Length)] : pool[r.Next(pool.Length)];
            }

            return category.ToUpperInvariant() switch
            {
                "CODING" => ("NOTES", PickFrom(CodingWindowResponses, rng, excludeMessage)),
                "MUSIC" => ("CUTE", PickFrom(MusicWindowResponses, rng, excludeMessage)),
                "DISTRACTION" => ("FUNNY", PickFrom(DistractionWindowResponses, rng, excludeMessage)),
                "HIGH_CPU" => ("TIRED", PickFrom(HighCpuResponses, rng, excludeMessage)),
                "MEETING" => ("CUTE", PickFrom(MeetingWindowResponses, rng, excludeMessage)),
                "EMAIL" => ("NOTES", PickFrom(EmailWindowResponses, rng, excludeMessage)),
                "CHAT_COMMS" => ("FUNNY", PickFrom(ChatCommsWindowResponses, rng, excludeMessage)),
                "API_TESTING" => ("THINKING", PickFrom(ApiTestingWindowResponses, rng, excludeMessage)),
                "DATABASE" => ("WARNING", PickFrom(DatabaseWindowResponses, rng, excludeMessage)),
                "GITHUB_ACTIONS" => ("STREAK", PickFrom(GitHubActionsWindowResponses, rng, excludeMessage)),
                "GITHUB" => ("NOTES", PickFrom(GitHubWindowResponses, rng, excludeMessage)),
                "DEPLOY_CLOUD" => ("HURRAY", PickFrom(DeployCloudWindowResponses, rng, excludeMessage)),
                "TERMINAL" => ("STREAK", PickFrom(TerminalWindowResponses, rng, excludeMessage)),
                "BROWSER" => ("THINKING", PickFrom(BrowserWindowResponses, rng, excludeMessage)),
                _ => null
            };
        }

        public static string[] GetBasePokePhrases(string skin) => skin switch
        {
            "Green" =>
            [
                "Don't poke me!", "You'll get green goo on your cursor", "Wobble, Wobble",
                "Do I look like a jelly shot?", "I'm melting! I'm melting!", "Maybe we should go back to coding?",
                "Remember to drink water!", "JS or TS? That the question...", "POKE-E-MON", "Slime!", "Why are you poking me?!?!"
            ],
            "Pink" =>
            [
                "Fluffy!", "Pink and cute", "Wanna take a break?", "Flowers and butterflies",
                "Don't poke me so hard!", "My antennas", "Bubble, Bubble", "I'm just chilling here!",
                "Your code is beautiful!", "Did we fix that bug?", "We should use a pink theme!"
            ],
            "Girl" =>
            [
                "Don't poke me!", "Cute and Squishy", "Wanna take a break?", "Hey, cut it out!",
                "You make me wooble", "I'm gonna melt into the CPU", "Be nice mister", "I'm just chilling here!",
                "Your code is beautiful!", "Did we fix that bug?", "Maybe try to get some work done?"
            ],
            _ =>
            [
                "Don't poke me!", "Get back to coding!", "Careful! I'm squishy...", "Is it time for a break?",
                "You should focus on your code", "Hey! Don't do that!", "I want cake...", "Squish!",
                "Maybe just one more poke?", "Have you saved and commited your code?", "Slime is doing slime stuff"
            ]
        };

        /// <summary>
        /// Evaluates consecutive pokes and returns the appropriate emotion state, phrase, impact strength, and particle symbol.
        /// </summary>
        public static (string Status, string Message, double Impact, string Emote) GetPokeComboReaction(int pokeStreak, string skin, Random rng)
        {
            if (pokeStreak >= 5)
            {
                string msg = PickNonRepeating(PokeDizzyResponses, rng);
                return ("SCARED", msg, 2.8, "💫");
            }
            if (pokeStreak >= 3)
            {
                string msg = PickNonRepeating(PokeAnnoyedResponses, rng);
                return ("ANNOYED", msg, 2.1, "💢");
            }

            string[] basePhrases = GetBasePokePhrases(skin);
            string baseMsg = PickNonRepeating(basePhrases, rng);
            string emote = skin == "Pink" ? "💖" : "💧";
            return ("POKE", baseMsg, 1.6, emote);
        }

        /// <summary>
        /// Builds a tiny, token-efficient prompt for a spontaneous AI one-liner reaction
        /// (window context switch or break reminder). Always respects system language and avoids emojis.
        /// </summary>
        public static (string SystemPrompt, string UserPrompt) BuildDynamicQuipPrompt(
            string triggerKind,
            string? category,
            string? safeWindowTitle,
            string? responseLanguage,
            DateTime now)
        {
            string lang = string.IsNullOrWhiteSpace(responseLanguage) ||
                          responseLanguage.Equals("Auto", StringComparison.OrdinalIgnoreCase)
                ? "English"
                : responseLanguage.Trim();

            string system =
                $"You are Slime, a witty, playful desktop coding companion. " +
                $"Write ONE short, natural, funny spoken one-liner (max 18 words, 1 sentence) in {lang}. " +
                $"No emojis, no quotes around the whole reply, no markdown, no prefixes like 'Slime:'.";

            string timeOfDay = now.Hour switch
            {
                >= 5 and < 12 => "morning",
                >= 12 and < 18 => "afternoon",
                >= 18 and < 23 => "evening",
                _ => "late night"
            };

            string user = triggerKind.Equals("BREAK", StringComparison.OrdinalIgnoreCase)
                ? $"The developer has been coding continuously for almost an hour ({now.DayOfWeek} {timeOfDay}, {now:HH:mm}). " +
                  $"Give a playful, encouraging reminder to take a short break, stretch, or hydrate."
                : !string.IsNullOrWhiteSpace(safeWindowTitle)
                    ? $"The developer just switched to a {category ?? "desktop"} window titled \"{safeWindowTitle}\" ({now.DayOfWeek} {timeOfDay}). " +
                      $"React with a clever, lighthearted one-liner."
                    : $"The developer just switched to a {category ?? "desktop"} app ({now.DayOfWeek} {timeOfDay}). " +
                      $"React with a clever, lighthearted one-liner.";

            return (system, user);
        }

        /// <summary>
        /// Cleans an AI-generated one-liner for speech bubble & TTS playback,
        /// returning null if empty, error-like, or too long so the caller falls back to a local phrase.
        /// </summary>
        public static string? SanitizeQuipOutput(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string cleaned = raw.Trim();

            // Keep only the first non-empty line, then strip prefixes and surrounding quotes
            int nl = cleaned.IndexOfAny(['\r', '\n']);
            if (nl > 0) cleaned = cleaned[..nl].Trim();

            if (cleaned.StartsWith("Slime:", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned["Slime:".Length..].Trim();
            cleaned = cleaned.Trim('"', '\'', '`', '*', ' ', '\r', '\n');

            if (cleaned.Length < 4 || cleaned.Length > 180) return null;
            if (cleaned.StartsWith("Ugh, my brain", StringComparison.OrdinalIgnoreCase) ||
                cleaned.StartsWith("My brain is empty", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return cleaned;
        }

        public static readonly Dictionary<string, (string Error, string Semicolon, string Warning, string Idle)> SkinPhrases = new()
        {
            {
                "Pink",
                (
                    "Eww! My antennas feel {n} gross bug(s)!",
                    "Missing ; on line {line}! My bubbles are shaking!",
                    "Warning! {n} thing(s) are not very fabulous...",
                    "Just being pink and pretty!"
                )
            },
            {
                "Green",
                (
                    "Acid leak! {n} error(s) making me unstable...",
                    "I'm melting... Missing ; on line {line}!",
                    "Warning... {n} alert(s) detected...",
                    "Staying gooey..."
                )
            },
            {
                "Girl",
                (
                    "We have {n} problem(s), mister!",
                    "We missed a ; on line {line}!",
                    "Something's wrong here! {n} warning(s)",
                    "No problem! We got this!"
                )
            },
            {
                "Default",
                (
                    "You have {n} error(s) in your code!",
                    "Missing ; on line {line}!",
                    "You have {n} warning(s)!",
                    "Coding along with you!"
                )
            }
        };
    }
}