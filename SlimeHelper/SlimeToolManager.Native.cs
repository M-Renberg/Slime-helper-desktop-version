using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public static partial class SlimeToolManager
    {
        // --- Native Function Calling (Tool Declarations, Conversion & Execution) ---

        public static AutomationRuleEngine? CurrentRuleEngine { get; set; }
        public static ActivityTimelineService? CurrentTimelineService { get; set; }
        public static GmailService? CurrentGmailService { get; set; }

        private static readonly HashSet<string> ReadOnlyToolNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "recall_memory",
            "get_calendar",
            "get_calendar_events",
            "list_reminders",
            "list_scheduled_tasks",
            "list_rules",
            "query_activity_timeline",
            "search_emails",
            "read_email",
            "list_skills",
            "load_skill",
            "find_on_pc",
            "capture_screen",
            "get_github_failure",
            "get_open_prs",
            "get_slack_unanswered",
            "get_slack_mentions",
            "search_web",
            "fetch_url",
            "list_waiting_on",
            "meeting_prep",
            "get_todos",
            "get_daily_note",
            "search_notes",
            "get_dirty_repos",
            "read_file",
            "list_files",
            "search_files",
            "git_status",
            "git_diff",
            "git_log"
        };

        /// <summary>
        /// Returns true when <paramref name="toolName"/> is a side-effect-free read-only tool
        /// that can safely execute concurrently with other read-only tools.
        /// </summary>
        public static bool IsReadOnlyTool(string? toolName)
        {
            if (string.IsNullOrWhiteSpace(toolName)) return false;
            string clean = toolName.Trim();
            if (ReadOnlyToolNames.Contains(clean)) return true;
            if (McpClientService.IsMcpToolName(clean) && clean.EndsWith("__read_resource", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static readonly Regex StreamingTagStripRegex = new(
            @"\[(?:SAVE_NOTE|SAVE_SKILL|REMEMBER|EDIT_FILE|WRITE_CODE|WRITE_DOC|CREATE_FILE):[\s\S]*?(?:\[/(?:SAVE_NOTE|SAVE_SKILL|REMEMBER|EDIT_FILE|WRITE_CODE|WRITE_DOC|CREATE_FILE)\]|$)|\[(?:CONNECT_MEMORY|RECALL_MEMORY|FORGET_MEMORY|ADD_CALENDAR|MOVE_CALENDAR|DELETE_CALENDAR|GET_CALENDAR|REMIND_ME|LIST_REMINDERS|SCHEDULE_TASK|LIST_SCHEDULED_TASKS|DELETE_SCHEDULED_TASK|LIST_SKILLS|LOAD_SKILL|FIND_ON_PC|CAPTURE_SCREEN|GET_GH_FAILURE|GET_OPEN_PRS|COMMENT_GH_PR|GET_SLACK_UNANSWERED|GET_SLACK_MENTIONS|SEND_SLACK|RUN_COMMAND_B64|RUN_COMMAND|WRITE_LOCAL_FILE|SEARCH_WEB|FETCH_URL|ADD_WAITING|LIST_WAITING|RESOLVE_WAITING|MEETING_PREP|GET_TODOS|GET_DAILY_NOTE|SEARCH_NOTES|GET_DIRTY_REPOS|READ_FILE|LIST_FILES|SEARCH_FILES|RUN_CHECK|GIT_STATUS|GIT_DIFF|GIT_LOG|GIT_COMMIT)[^\]]*(?:\]|$)",
            RegexOptions.IgnoreCase);

        /// <summary>
        /// Cleans partial or complete tool blocks and status lines from a live streaming text buffer
        /// so that UI speech and chat bubbles only show Slime's natural spoken prose as it streams.
        /// </summary>
        public static string SanitizeStreamingPreview(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return "";
            string cleaned = StripHallucinatedTurns(rawText);
            cleaned = StreamingTagStripRegex.Replace(cleaned, "");
            cleaned = RemoveStatusLines(cleaned);
            return cleaned.Trim();
        }

        /// <summary>
        /// Returns structured native tool declarations (for Gemini function_declarations and Claude tools)
        /// appropriate for the active thread and bound repository.
        /// </summary>
        public static List<AiToolDefinition> GetNativeTools(string activeThread, string targetRepoPath)
        {
            var tools = new List<AiToolDefinition>
            {
                new(
                    "remember",
                    "Save a structured fact, user preference, project decision, or rule in SlimeBrain's memory network.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["key"] = new("string", "Unique snake_case key (use 'user_name' for the user's name)."),
                        ["category"] = new("string", "Memory category.", ["Fact", "UserPreference", "ProjectDecision", "Architecture", "Concept", "Rule"]),
                        ["tags"] = new("string", "Comma-separated hashtags, e.g. '#csharp, #style'."),
                        ["content"] = new("string", "The fact or rule content to store.")
                    },
                    ["key", "content"]),

                new(
                    "connect_memory",
                    "Create a directed relation edge between two memory keys in SlimeBrain.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["source_key"] = new("string", "Source memory key."),
                        ["relation"] = new("string", "Relation type (e.g. relates_to, depends_on, part_of)."),
                        ["target_key"] = new("string", "Target memory key.")
                    },
                    ["source_key", "relation", "target_key"]),

                new(
                    "recall_memory",
                    "Search SlimeBrain's memory network by keyword or #tag.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["query"] = new("string", "Search query or #tag.")
                    },
                    ["query"]),

                new(
                    "forget_memory",
                    "Remove an outdated memory node from SlimeBrain by key.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["key"] = new("string", "Memory key to remove.")
                    },
                    ["key"]),

                new(
                    "save_note",
                    "Save a markdown note or To-Do list into SlimeBrain / Obsidian memory.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["filename"] = new("string", "Relative markdown filename (e.g. 'notes/ideas.md')."),
                        ["content"] = new("string", "Markdown content to save.")
                    },
                    ["filename", "content"]),

                new(
                    "add_calendar",
                    "Schedule an event in the user's Google Calendar. Always resolve 'today', 'tomorrow', or weekdays using [Current Date & Time Reference] without asking the user for the date.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["title"] = new("string", "Event title."),
                        ["start_time"] = new("string", "Start date and time in 'yyyy-MM-dd HH:mm' format (or relative like 'today 16:00', 'tomorrow 10:00', 'friday 14:00')."),
                        ["duration_minutes"] = new("string", "Duration in minutes (default '60')."),
                        ["description"] = new("string", "Optional event description.")
                    },
                    ["title", "start_time"]),

                new(
                    "move_calendar_event",
                    "Move or reschedule an existing event in the user's Google Calendar to a new start time. Always resolve 'today', 'tomorrow', or weekdays using [Current Date & Time Reference] without asking the user for the date.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["title"] = new("string", "Existing event title or keyword (e.g. 'BAM')."),
                        ["new_start_time"] = new("string", "New start date and time in 'yyyy-MM-dd HH:mm' format (or relative like 'today 16:00', 'tomorrow 10:00')."),
                        ["old_start_time"] = new("string", "Optional original start date/time if the user mentioned it (e.g. 'today 10:00' or '10.00') to disambiguate multiple events."),
                        ["duration_minutes"] = new("string", "Optional new duration in minutes.")
                    },
                    ["title", "new_start_time"]),

                new(
                    "delete_calendar_event",
                    "Cancel or delete an existing event from the user's Google Calendar.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["title"] = new("string", "Existing event title or keyword to cancel/remove (e.g. 'BAM')."),
                        ["date_or_time"] = new("string", "Optional date or start time of the event to delete (e.g. 'today 10:00', 'tomorrow').")
                    },
                    ["title"]),

                new(
                    "get_calendar_events",
                    "Read upcoming events from the user's Google Calendar.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["days"] = new("string", "Number of upcoming days to look ahead (1 to 60, default '14').")
                    },
                    []),

                new(
                    "set_reminder",
                    "Set a persistent reminder or timer that pops up on the user's desktop when due. If the user does not specify a message, still set the reminder with the default message 'Reminder'.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["when"] = new("string", "When to trigger the reminder: relative duration (e.g. '20m', '1h 30m', '45 min') or time/date (e.g. '14:30', 'today 16:00', 'tomorrow 09:00')."),
                        ["message"] = new("string", "Optional reminder text (defaults to 'Reminder' if omitted).")
                    },
                    ["when"]),

                new(
                    "list_reminders",
                    "List all active upcoming reminders scheduled for the user.",
                    new Dictionary<string, AiToolParameter>(),
                    []),

                new(
                    "schedule_task",
                    "Schedule a recurring autonomous task or briefing (cron/heartbeat) that Slime runs automatically on schedule (e.g. a weekday morning briefing checking calendar, open PRs, Slack, and today's daily note).",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["schedule"] = new("string", "Recurring schedule: e.g. 'weekdays 08:30', 'daily 09:00', 'fridays 15:00', 'every 2h', or 5-field cron like '30 8 * * 1-5'."),
                        ["prompt"] = new("string", "The exact instruction/prompt Slime should execute autonomously when the schedule fires."),
                        ["name"] = new("string", "Optional short human-readable task name (e.g. 'Morning Briefing').")
                    },
                    ["schedule", "prompt"]),

                new(
                    "list_scheduled_tasks",
                    "List all recurring scheduled tasks (crons/briefings) configured in SlimeBrain.",
                    new Dictionary<string, AiToolParameter>(),
                    []),

                new(
                    "delete_scheduled_task",
                    "Delete a recurring scheduled task by its ID or name keyword.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["target"] = new("string", "Task ID or keyword matching the task name/prompt.")
                    },
                    ["target"]),

                new(
                    "create_rule",
                    "Create an event-driven automation rule ('If This Then Slime') that triggers automatically on watcher events (ci_failed, ci_succeeded, slack_mention, meeting_soon, git_dirty, git_unpushed, high_cpu, break_due, code_streak).",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["trigger"] = new("string", "Event trigger name.", AutomationRuleEngine.KnownTriggers),
                        ["name"] = new("string", "Short descriptive name for the rule."),
                        ["prompt"] = new("string", "Action prompt (can use {{summary}}, {{repo}}, {{branch}}, {{sender}}) or 'skill:<name>'."),
                        ["filter"] = new("string", "Optional case-insensitive filter (e.g. repo or channel name)."),
                        ["cooldown_minutes"] = new("string", "Minimum minutes between runs (default 20).")
                    },
                    ["trigger", "name", "prompt"]),

                new(
                    "list_rules",
                    "List all configured event-driven automation rules and their trigger counts.",
                    new Dictionary<string, AiToolParameter>(),
                    []),

                new(
                    "delete_rule",
                    "Delete an event-driven automation rule by ID or name.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["target"] = new("string", "Rule ID (e.g. rule-abc123) or exact rule name.")
                    },
                    ["target"]),

                new(
                    "query_activity_timeline",
                    "Query the user's local SQLite activity timeline (window usage, time per app, and optional local OCR text) for standups, time summaries, or finding what they were looking at.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["from"] = new("string", "Start period: 'today', 'yesterday', 'week', or ISO date (YYYY-MM-DD). Defaults to 'today'."),
                        ["to"] = new("string", "Optional end ISO date/time (defaults to now)."),
                        ["query"] = new("string", "Optional keyword or phrase to search window titles and local OCR text via FTS5.")
                    },
                    []),

                new(
                    "search_emails",
                    "Search the user's Gmail inbox using standard Gmail search syntax (e.g. 'is:unread', 'from:alice', 'newer_than:2d invoice'). Read-only.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["query"] = new("string", "Gmail search query (leave empty for latest emails)."),
                        ["max_results"] = new("string", "Max emails to return (1-20, default 8).")
                    },
                    []),

                new(
                    "read_email",
                    "Read the full headers and body text of a specific Gmail message by its message ID (from search_emails). Read-only.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["message_id"] = new("string", "Gmail message ID returned by search_emails.")
                    },
                    ["message_id"]),

                new(
                    "create_email_draft",
                    "Create a Gmail draft in the user's Drafts folder (never sends automatically; requires explicit Human-in-the-Loop approval).",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["to"] = new("string", "Recipient email address."),
                        ["subject"] = new("string", "Email subject line."),
                        ["body"] = new("string", "Plain text body of the draft."),
                        ["thread_id"] = new("string", "Optional Gmail thread ID when drafting a reply.")
                    },
                    ["to", "subject", "body"]),

                new(
                    "capture_screen",
                    "Capture a screenshot of the user's active external window or full desktop screen on demand so you can visually inspect errors, UI, or whatever is currently on screen.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["target"] = new("string", "What to capture: 'active_window' (default) or 'full_screen'.", ["active_window", "full_screen"])
                    },
                    []),

                new(
                    "find_on_pc",
                    "Search the user's Windows PC AND installed WSL Linux distributions (\\\\wsl.localhost\\<distro>\\home\\...) for folders or files by name (across Repos, WSL home dirs, Documents, Desktop, Downloads, or an explicit Windows/Linux path). Safe read-only search that skips system and secret folders.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["query"] = new("string", "Folder or file name substring to search for (case-insensitive, e.g. 'brandaboutme', 'slime-girl', or 'invoice')."),
                        ["kind"] = new("string", "What to match: 'all' (default), 'folder', or 'file'.", ["all", "folder", "file"]),
                        ["root"] = new("string", "Optional search root: 'auto' (default: Windows + WSL), 'wsl' (WSL Linux home dirs only), 'repos', 'documents', 'desktop', 'downloads', or an explicit Windows/Linux path.")
                    },
                    ["query"]),

                new(
                    "write_local_file",
                    "Create or overwrite a text/Markdown/code file at an explicit Windows or WSL path (inside Repos, WSL home dirs, Obsidian, Documents, or Desktop) with a single diff-approval dialog. ALWAYS prefer this over run_command when creating or writing files!",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["path"] = new("string", "Full target file path (e.g. 'C:\\Users\\...\\docs\\updates.md' or '/home/user/repos/app/notes.md')."),
                        ["content"] = new("string", "Complete UTF-8 text content to write to the file.")
                    },
                    ["path", "content"]),

                new(
                    "list_skills",
                    "List all reusable Markdown skills stored in SlimeBrain/skills/.",
                    new Dictionary<string, AiToolParameter>(),
                    []),

                new(
                    "load_skill",
                    "Load the full Markdown instructions of an on-demand skill from SlimeBrain/skills/ when a task matches that skill.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["name"] = new("string", "The skill name to load.")
                    },
                    ["name"]),

                new(
                    "save_skill",
                    "Create or update a reusable Markdown skill in SlimeBrain/skills/ so Slime can load those instructions on demand in future conversations.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["name"] = new("string", "Short skill name (e.g. 'pr-review' or 'morning-briefing')."),
                        ["description"] = new("string", "One-sentence description of when to use this skill."),
                        ["instructions"] = new("string", "Detailed Markdown instructions for the skill.")
                    },
                    ["name", "instructions"]),

                new(
                    "get_github_failure_logs",
                    "Fetch the latest failed GitHub Actions CI workflow run and its failure log tail (works for both Windows and WSL repos).",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["run_id"] = new("string", "Optional specific workflow run ID. Leave empty to inspect the most recent failed run."),
                        ["repo"] = new("string", "Optional repo: 'owner/repo', short folder name (e.g. 'brandaboutme'), Windows path, or WSL path ('\\\\wsl.localhost\\Ubuntu\\home\\...' or '/home/...').")
                    },
                    []),

                new(
                    "get_open_prs",
                    "List open GitHub Pull Requests for the active repo OR any specified Windows/WSL repository.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["repo"] = new("string", "Optional repo: 'owner/repo', short folder name (e.g. 'brandaboutme'), Windows path, or WSL path ('\\\\wsl.localhost\\Ubuntu\\home\\...' or '/home/...').")
                    },
                    []),

                new(
                    "comment_github_pr",
                    "Post a comment on a GitHub Pull Request (supports Windows and WSL repos). Always prompts the user for explicit Human-in-the-Loop approval before posting.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["pr_number"] = new("string", "Pull Request number (e.g. '42')."),
                        ["body"] = new("string", "The comment text to post on the Pull Request."),
                        ["repo"] = new("string", "Optional repo: 'owner/repo', short name (e.g. 'brandaboutme'), Windows path, or WSL path.")
                    },
                    ["pr_number", "body"]),

                new(
                    "get_slack_unanswered",
                    "Check Slack for @mentions and Direct Messages (DMs) that the user has NOT replied to yet.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["hours"] = new("string", "Lookback window in hours (1 to 336, default '72').")
                    },
                    []),

                new(
                    "send_slack_message",
                    "Send a message or thread reply to a Slack channel or DM. Always prompts the user for explicit Human-in-the-Loop approval before sending.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["channel"] = new("string", "Target Slack channel ID (e.g. 'C01234567' or DM channel 'D01234567')."),
                        ["text"] = new("string", "Message text to send."),
                        ["thread_ts"] = new("string", "Optional parent message timestamp ('ts') to reply inside a thread.")
                    },
                    ["channel", "text"]),

                new(
                    "run_command",
                    "Run a PowerShell command locally in the bound repository (or workspace). Always prompts the user for explicit Human-in-the-Loop approval before executing; destructive commands and git push are blocked.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["command"] = new("string", "The exact PowerShell command to run."),
                        ["reason"] = new("string", "Brief explanation of why this command is needed.")
                    },
                    ["command"]),

                new(
                    "search_web",
                    "Search the web for current information, documentation, libraries, or answers not present in local notes.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["query"] = new("string", "Search query keywords.")
                    },
                    ["query"]),

                new(
                    "fetch_url",
                    "Fetch and read the text content of a public web URL or documentation link provided by the user or found via search_web.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["url"] = new("string", "Full http:// or https:// URL to read.")
                    },
                    ["url"]),

                new(
                    "add_waiting_on",
                    "Track an item, deliverable, or reply the user is waiting on from another person, team, or project.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["who_or_project"] = new("string", "Person, team, or project name (e.g. 'BAM', 'Anna', 'Backend Team')."),
                        ["description"] = new("string", "What the user is waiting for (e.g. 'API key and design approval').")
                    },
                    ["who_or_project", "description"]),

                new(
                    "list_waiting_on",
                    "List all active 'Waiting On' items and how many days the user has been waiting.",
                    new Dictionary<string, AiToolParameter>(),
                    []),

                new(
                    "resolve_waiting_on",
                    "Mark a 'Waiting On' item as resolved/received by ID or keyword.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["target"] = new("string", "Waiting-On ID or person/topic keyword to resolve.")
                    },
                    ["target"]),

                new(
                    "get_meeting_prep",
                    "Compile a pre-meeting cheat sheet (related notes, memory bank facts, open To-Dos, and Waiting-On items) for a meeting topic or participant.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["topic"] = new("string", "Meeting title, participant, or project name (e.g. 'BAM').")
                    },
                    ["topic"]),

                new(
                    "get_todos",
                    "Fetch all open '- [ ]' To-Do items across slime_notes.md and Obsidian.",
                    new Dictionary<string, AiToolParameter>(),
                    []),

                new(
                    "get_daily_note",
                    "Read today's daily note from the connected Obsidian vault.",
                    new Dictionary<string, AiToolParameter>(),
                    []),

                new(
                    "search_notes",
                    "Search Obsidian vault and SlimeBrain markdown notes by keyword.",
                    new Dictionary<string, AiToolParameter>
                    {
                        ["query"] = new("string", "Keywords to search for in notes.")
                    },
                    ["query"]),

                new(
                    "get_dirty_repos",
                    "Check which repositories have uncommitted Git changes.",
                    new Dictionary<string, AiToolParameter>(),
                    [])
            };

            if (!string.IsNullOrWhiteSpace(targetRepoPath))
            {
                tools.AddRange(
                [
                    new(
                        "read_file",
                        "Read an existing file from the bound workspace before editing or answering questions about it.",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["path"] = new("string", "Relative file path from workspace root."),
                            ["line_range"] = new("string", "Optional 1-based line range 'start-end' (max 400 lines), e.g. '100-200'.")
                        },
                        ["path"]),

                    new(
                        "list_files",
                        "List the directory and file structure of the workspace or a subfolder.",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["path"] = new("string", "Relative directory path (use '.' for workspace root).")
                        },
                        ["path"]),

                    new(
                        "search_files",
                        "Search workspace file names and file contents for a text query.",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["query"] = new("string", "Text to search for across file names and contents.")
                        },
                        ["query"]),

                    new(
                        "edit_file",
                        "Modify part of an existing workspace file using exact FIND and REPLACE blocks (file must be read with read_file first).",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["path"] = new("string", "Relative file path to edit."),
                            ["find"] = new("string", "Exact existing lines copied from the file (must be unique)."),
                            ["replace"] = new("string", "Replacement lines.")
                        },
                        ["path", "find", "replace"]),

                    new(
                        "write_code",
                        "Create a new source code file or overwrite a small previously-read file in the workspace.",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["path"] = new("string", "Relative file path."),
                            ["content"] = new("string", "Full source code content.")
                        },
                        ["path", "content"]),

                    new(
                        "write_doc",
                        "Create or update a markdown documentation file in the workspace.",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["path"] = new("string", "Relative markdown file path."),
                            ["content"] = new("string", "Full markdown content.")
                        },
                        ["path", "content"]),

                    new(
                        "run_check",
                        "Compile, test, or lint the workspace project to verify changes.",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["kind"] = new("string", "Check type to run.", ["build", "test", "lint"]),
                            ["target"] = new("string", "Optional relative path to specific project/solution/folder when the repo has multiple targets.")
                        },
                        ["kind"]),

                    new(
                        "git_status",
                        "Run a read-only 'git status' in the bound workspace to inspect current branch and changed files.",
                        new Dictionary<string, AiToolParameter>(),
                        []),

                    new(
                        "git_diff",
                        "Run a read-only 'git diff' in the bound workspace (optionally scoped to a specific relative file path).",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["path"] = new("string", "Optional relative file path to diff.")
                        },
                        []),

                    new(
                        "git_log",
                        "Run a read-only 'git log' in the bound workspace to see recent commits.",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["count"] = new("string", "Number of recent commits to show (1 to 30, default '10').")
                        },
                        []),

                    new(
                        "git_commit",
                        "Stage modified workspace files (automatically excluding protected secret files) and create a LOCAL git commit after user confirmation. NEVER pushes to remote.",
                        new Dictionary<string, AiToolParameter>
                        {
                            ["message"] = new("string", "Clear, concise git commit message.")
                        },
                        ["message"])
                ]);
            }

            return tools;
        }

        /// <summary>
        /// Translates structured native tool calls (Gemini functionCall / Claude tool_use) into
        /// canonical SlimeToolManager blocks so that all safety guards, read-before-edit checks,
        /// C# class placement checks, brace balance validation, backups, and activity trails run through one pipeline.
        /// </summary>
        public static string ConvertNativeToolCallsToTags(IEnumerable<AiToolCall>? toolCalls)
        {
            if (toolCalls == null) return "";
            var sb = new System.Text.StringBuilder();

            static string Arg(AiToolCall call, params string[] keys)
            {
                foreach (var k in keys)
                {
                    if (call.Arguments.TryGetValue(k, out var val) && val != null)
                        return val;
                }
                return "";
            }

            foreach (var call in toolCalls)
            {
                string name = (call.Name ?? "").Trim().ToLowerInvariant();
                switch (name)
                {
                    case "save_note":
                        sb.AppendLine($"[SAVE_NOTE: {Arg(call, "filename", "path")}]\n{Arg(call, "content")}\n[/SAVE_NOTE]");
                        break;
                    case "remember":
                    {
                        string key = Arg(call, "key");
                        string cat = Arg(call, "category");
                        if (string.IsNullOrWhiteSpace(cat)) cat = "Fact";
                        string tags = Arg(call, "tags");
                        string header = string.IsNullOrWhiteSpace(tags) ? $"{key} | {cat}" : $"{key} | {cat} | {tags}";
                        sb.AppendLine($"[REMEMBER: {header}]\n{Arg(call, "content")}\n[/REMEMBER]");
                        break;
                    }
                    case "connect_memory":
                        sb.AppendLine($"[CONNECT_MEMORY: {Arg(call, "source_key", "from")} -> {Arg(call, "relation", "relation_type")} -> {Arg(call, "target_key", "to")}]");
                        break;
                    case "recall_memory":
                        sb.AppendLine($"[RECALL_MEMORY: {Arg(call, "query")}]");
                        break;
                    case "forget_memory":
                        sb.AppendLine($"[FORGET_MEMORY: {Arg(call, "key")}]");
                        break;
                    case "add_calendar":
                    {
                        string title = Arg(call, "title");
                        string start = Arg(call, "start_time", "start");
                        string dur = Arg(call, "duration_minutes", "duration");
                        if (string.IsNullOrWhiteSpace(dur)) dur = "60";
                        string desc = Arg(call, "description");
                        if (string.IsNullOrWhiteSpace(desc))
                            sb.AppendLine($"[ADD_CALENDAR: {title} | {start} | {dur}]");
                        else
                            sb.AppendLine($"[ADD_CALENDAR: {title} | {start} | {dur}]\n{desc}\n[/ADD_CALENDAR]");
                        break;
                    }
                    case "move_calendar_event":
                    case "move_calendar":
                    {
                        string title = Arg(call, "title");
                        string start = Arg(call, "new_start_time", "start_time", "start");
                        string dur = Arg(call, "duration_minutes", "duration");
                        if (string.IsNullOrWhiteSpace(dur)) dur = "60";
                        string oldStart = Arg(call, "old_start_time", "old_start");
                        if (string.IsNullOrWhiteSpace(oldStart))
                            sb.AppendLine($"[MOVE_CALENDAR: {title} | {start} | {dur}]");
                        else
                            sb.AppendLine($"[MOVE_CALENDAR: {title} | {start} | {dur} | {oldStart}]");
                        break;
                    }
                    case "delete_calendar_event":
                    case "delete_calendar":
                    case "cancel_calendar_event":
                    {
                        string title = Arg(call, "title");
                        string when = Arg(call, "date_or_time", "start_time", "when");
                        sb.AppendLine(string.IsNullOrWhiteSpace(when)
                            ? $"[DELETE_CALENDAR: {title}]"
                            : $"[DELETE_CALENDAR: {title} | {when}]");
                        break;
                    }
                    case "get_calendar_events":
                    case "get_calendar":
                    {
                        string days = Arg(call, "days");
                        sb.AppendLine(string.IsNullOrWhiteSpace(days) ? "[GET_CALENDAR]" : $"[GET_CALENDAR: {days}]");
                        break;
                    }
                    case "set_reminder":
                    case "remind_me":
                    {
                        string when = Arg(call, "when", "time", "duration");
                        string msg = Arg(call, "message", "text");
                        if (string.IsNullOrWhiteSpace(msg)) msg = "Reminder";
                        sb.AppendLine($"[REMIND_ME: {when} | {msg}]");
                        break;
                    }
                    case "list_reminders":
                        sb.AppendLine("[LIST_REMINDERS]");
                        break;
                    case "schedule_task":
                    case "add_scheduled_task":
                    case "create_cron":
                    {
                        string schedule = Arg(call, "schedule", "cron", "when");
                        string taskName = Arg(call, "name", "title");
                        string taskPrompt = Arg(call, "prompt", "instruction", "task");
                        sb.AppendLine($"[SCHEDULE_TASK: {schedule} | {taskName} | {taskPrompt}]");
                        break;
                    }
                    case "list_scheduled_tasks":
                    case "list_crons":
                        sb.AppendLine("[LIST_SCHEDULED_TASKS]");
                        break;
                    case "delete_scheduled_task":
                    case "remove_scheduled_task":
                    case "delete_cron":
                        sb.AppendLine($"[DELETE_SCHEDULED_TASK: {Arg(call, "target", "id", "name")}]");
                        break;
                    case "create_rule":
                    case "add_rule":
                    {
                        string trigger = Arg(call, "trigger").Replace("|", "").Replace("]", "");
                        string filter = Arg(call, "filter").Replace("|", "").Replace("]", "");
                        string ruleName = Arg(call, "name").Replace("|", "").Replace("]", "");
                        string promptTxt = Arg(call, "prompt", "action", "skill").Replace("]", ")").Replace("\r", " ").Replace("\n", " ");
                        string cd = Arg(call, "cooldown_minutes", "cooldown").Replace("|", "").Replace("]", "");
                        sb.AppendLine($"[CREATE_RULE: {trigger} | {filter} | {ruleName} | {cd} | {promptTxt}]");
                        break;
                    }
                    case "list_rules":
                        sb.AppendLine("[LIST_RULES]");
                        break;
                    case "delete_rule":
                    case "remove_rule":
                        sb.AppendLine($"[DELETE_RULE: {Arg(call, "target", "id", "name")}]");
                        break;
                    case "query_activity_timeline":
                    case "activity_timeline":
                    case "search_timeline":
                    {
                        string fromSpec = Arg(call, "from", "start", "period").Replace("|", "").Replace("]", "");
                        string toSpec = Arg(call, "to", "end").Replace("|", "").Replace("]", "");
                        string q = Arg(call, "query", "search").Replace("]", ")").Replace("\r", " ").Replace("\n", " ");
                        sb.AppendLine($"[QUERY_TIMELINE: {fromSpec} | {toSpec} | {q}]");
                        break;
                    }
                    case "search_emails":
                    case "list_emails":
                    case "search_gmail":
                    {
                        string q = Arg(call, "query", "q").Replace("|", " ").Replace("]", ")");
                        string maxRes = Arg(call, "max_results", "limit").Replace("|", "").Replace("]", "");
                        sb.AppendLine($"[SEARCH_EMAILS: {maxRes} | {q}]");
                        break;
                    }
                    case "read_email":
                    case "get_email":
                    {
                        string msgId = Arg(call, "message_id", "id").Replace("]", "");
                        sb.AppendLine($"[READ_EMAIL: {msgId}]");
                        break;
                    }
                    case "create_email_draft":
                    case "draft_email":
                    {
                        string to = Arg(call, "to", "recipient").Replace("|", "").Replace("]", "");
                        string subj = Arg(call, "subject").Replace("|", " ").Replace("]", ")");
                        string tid = Arg(call, "thread_id").Replace("|", "").Replace("]", "");
                        string body = Arg(call, "body", "text", "content");
                        string bodyB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(body));
                        sb.AppendLine($"[CREATE_EMAIL_DRAFT: {to} | {subj} | {tid} | {bodyB64}]");
                        break;
                    }
                    case "capture_screen":
                    case "inspect_screen":
                    case "take_screenshot":
                    {
                        string target = Arg(call, "target", "mode");
                        sb.AppendLine(string.IsNullOrWhiteSpace(target)
                            ? "[CAPTURE_SCREEN: active_window]"
                            : $"[CAPTURE_SCREEN: {target}]");
                        break;
                    }
                    case "find_on_pc":
                    case "search_computer":
                    case "find_folder":
                    {
                        string q = Arg(call, "query", "name", "pattern");
                        string kind = Arg(call, "kind", "type");
                        if (string.IsNullOrWhiteSpace(kind)) kind = "all";
                        string root = Arg(call, "root", "path", "folder");
                        sb.AppendLine(string.IsNullOrWhiteSpace(root)
                            ? $"[FIND_ON_PC: {q} | {kind}]"
                            : $"[FIND_ON_PC: {q} | {kind} | {root}]");
                        break;
                    }
                    case "list_skills":
                        sb.AppendLine("[LIST_SKILLS]");
                        break;
                    case "load_skill":
                    case "read_skill":
                        sb.AppendLine($"[LOAD_SKILL: {Arg(call, "name", "skill")}]");
                        break;
                    case "save_skill":
                    case "create_skill":
                    {
                        string sName = Arg(call, "name", "skill");
                        string sDesc = Arg(call, "description");
                        string sBody = Arg(call, "instructions", "content");
                        sb.AppendLine($"[SAVE_SKILL: {sName} | {sDesc}]\n{sBody}\n[/SAVE_SKILL]");
                        break;
                    }
                    case "get_github_failure_logs":
                    case "get_gh_failure":
                    {
                        string runId = Arg(call, "run_id", "id").Replace("|", "").Replace("]", "");
                        string repoHint = Arg(call, "repo", "repository", "path").Replace("]", "");
                        if (string.IsNullOrWhiteSpace(runId) && string.IsNullOrWhiteSpace(repoHint))
                            sb.AppendLine("[GET_GH_FAILURE]");
                        else if (string.IsNullOrWhiteSpace(repoHint))
                            sb.AppendLine($"[GET_GH_FAILURE: {runId}]");
                        else
                            sb.AppendLine($"[GET_GH_FAILURE: {runId} | {repoHint}]");
                        break;
                    }
                    case "get_open_prs":
                    case "list_open_prs":
                    {
                        string repoHint = Arg(call, "repo", "repository", "path").Replace("]", "");
                        sb.AppendLine(string.IsNullOrWhiteSpace(repoHint) ? "[GET_OPEN_PRS]" : $"[GET_OPEN_PRS: {repoHint}]");
                        break;
                    }
                    case "comment_github_pr":
                    case "comment_pr":
                    {
                        string prNum = Arg(call, "pr_number", "number", "pr").TrimStart('#').Replace("|", "").Replace("@", "");
                        string repoHint = Arg(call, "repo", "repository", "path").Replace("|", "").Replace("]", "");
                        string prBody = Arg(call, "body", "comment", "text").Replace("\r", "").Replace("\n", "\\n");
                        string prTarget = string.IsNullOrWhiteSpace(repoHint) ? prNum : $"{prNum}@{repoHint}";
                        sb.AppendLine($"[COMMENT_GH_PR: {prTarget} | {prBody}]");
                        break;
                    }
                    case "get_slack_unanswered":
                    case "get_slack_mentions":
                    case "check_slack":
                    {
                        string hours = Arg(call, "hours", "lookback_hours");
                        sb.AppendLine(string.IsNullOrWhiteSpace(hours) ? "[GET_SLACK_UNANSWERED]" : $"[GET_SLACK_UNANSWERED: {hours}]");
                        break;
                    }
                    case "send_slack_message":
                    case "send_slack":
                    case "reply_slack":
                    {
                        string channel = Arg(call, "channel", "channel_id");
                        string threadTs = Arg(call, "thread_ts", "ts");
                        string msgText = Arg(call, "text", "message", "body").Replace("\r", "").Replace("\n", "\\n");
                        sb.AppendLine(string.IsNullOrWhiteSpace(threadTs)
                            ? $"[SEND_SLACK: {channel} | {msgText}]"
                            : $"[SEND_SLACK: {channel} | {threadTs} | {msgText}]");
                        break;
                    }
                    case "write_local_file":
                    {
                        string pathB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Arg(call, "path", "file_path", "file")));
                        string contentB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Arg(call, "content", "text", "body")));
                        sb.AppendLine($"[WRITE_LOCAL_FILE: {pathB64} | {contentB64}]");
                        break;
                    }
                    case "run_command":
                    case "run_shell":
                    case "execute_command":
                    {
                        string cmd = Arg(call, "command", "cmd");
                        string reason = Arg(call, "reason", "description");
                        string cmdB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(cmd));
                        string reasonB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(reason));
                        sb.AppendLine($"[RUN_COMMAND_B64: {cmdB64} | {reasonB64}]");
                        break;
                    }
                    case "search_web":
                    case "web_search":
                        sb.AppendLine($"[SEARCH_WEB: {Arg(call, "query", "q")}]");
                        break;
                    case "fetch_url":
                    case "read_url":
                        sb.AppendLine($"[FETCH_URL: {Arg(call, "url", "href")}]");
                        break;
                    case "add_waiting_on":
                    case "add_waiting":
                    case "track_waiting_on":
                    {
                        string who = Arg(call, "who_or_project", "who", "project", "person");
                        string desc = Arg(call, "description", "what", "item");
                        sb.AppendLine($"[ADD_WAITING: {who} | {desc}]");
                        break;
                    }
                    case "list_waiting_on":
                    case "list_waiting":
                        sb.AppendLine("[LIST_WAITING]");
                        break;
                    case "resolve_waiting_on":
                    case "resolve_waiting":
                        sb.AppendLine($"[RESOLVE_WAITING: {Arg(call, "target", "id", "keyword")}]");
                        break;
                    case "get_meeting_prep":
                    case "meeting_prep":
                        sb.AppendLine($"[MEETING_PREP: {Arg(call, "topic", "title", "person")}]");
                        break;
                    case "get_todos":
                        sb.AppendLine("[GET_TODOS]");
                        break;
                    case "get_daily_note":
                        sb.AppendLine("[GET_DAILY_NOTE]");
                        break;
                    case "search_notes":
                        sb.AppendLine($"[SEARCH_NOTES: {Arg(call, "query")}]");
                        break;
                    case "get_dirty_repos":
                        sb.AppendLine("[GET_DIRTY_REPOS]");
                        break;
                    case "read_file":
                    {
                        string path = Arg(call, "path", "filename");
                        string range = Arg(call, "line_range", "range");
                        sb.AppendLine(string.IsNullOrWhiteSpace(range) ? $"[READ_FILE: {path}]" : $"[READ_FILE: {path} | {range}]");
                        break;
                    }
                    case "list_files":
                    {
                        string path = Arg(call, "path", "directory");
                        if (string.IsNullOrWhiteSpace(path)) path = ".";
                        sb.AppendLine($"[LIST_FILES: {path}]");
                        break;
                    }
                    case "search_files":
                        sb.AppendLine($"[SEARCH_FILES: {Arg(call, "query", "text")}]");
                        break;
                    case "edit_file":
                        sb.AppendLine($"[EDIT_FILE: {Arg(call, "path", "filename")}]\n[FIND]\n{Arg(call, "find")}\n[/FIND]\n[REPLACE]\n{Arg(call, "replace")}\n[/REPLACE]\n[/EDIT_FILE]");
                        break;
                    case "write_code":
                        sb.AppendLine($"[WRITE_CODE: {Arg(call, "path", "filename")}]\n{Arg(call, "content")}\n[/WRITE_CODE]");
                        break;
                    case "write_doc":
                        sb.AppendLine($"[WRITE_DOC: {Arg(call, "path", "filename")}]\n{Arg(call, "content")}\n[/WRITE_DOC]");
                        break;
                    case "run_check":
                    {
                        string kind = Arg(call, "kind", "check");
                        string target = Arg(call, "target");
                        sb.AppendLine(string.IsNullOrWhiteSpace(target) ? $"[RUN_CHECK: {kind}]" : $"[RUN_CHECK: {kind} | {target}]");
                        break;
                    }
                    case "git_status":
                        sb.AppendLine("[GIT_STATUS]");
                        break;
                    case "git_diff":
                    {
                        string path = Arg(call, "path", "filename");
                        sb.AppendLine(string.IsNullOrWhiteSpace(path) ? "[GIT_DIFF]" : $"[GIT_DIFF: {path}]");
                        break;
                    }
                    case "git_log":
                    {
                        string count = Arg(call, "count");
                        sb.AppendLine(string.IsNullOrWhiteSpace(count) ? "[GIT_LOG]" : $"[GIT_LOG: {count}]");
                        break;
                    }
                    case "git_commit":
                    {
                        string msg = Arg(call, "message", "commit_message");
                        sb.AppendLine($"[GIT_COMMIT: {msg}]");
                        break;
                    }
                }
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Processes an AiAgentResponse containing spoken text and/or native function calls,
        /// executing all tools through ProcessResponse and producing structured AiToolResult items
        /// for multi-turn functionResponse / tool_result feedback.
        /// </summary>
        public static string ProcessAgentResponse(
            AiAgentResponse agentResponse,
            string activeThread,
            string targetRepoPath,
            SlimeBrainManager brainManager,
            out string followUpPrompt,
            out List<CheckRequest> checks,
            out List<AiToolResult> toolResults)
        {
            string baseText = StripHallucinatedTurns(agentResponse.Text ?? "");
            string synthesizedTags = ConvertNativeToolCallsToTags(agentResponse.ToolCalls);
            string combined = string.IsNullOrEmpty(synthesizedTags)
                ? baseText
                : (string.IsNullOrEmpty(baseText) ? synthesizedTags : $"{baseText}\n{synthesizedTags}");

            string cleanResponse = ProcessResponse(combined, activeThread, targetRepoPath, brainManager, out followUpPrompt, out checks);

            toolResults = new List<AiToolResult>();
            if (agentResponse.ToolCalls.Count > 0)
            {
                string resultPayload = !string.IsNullOrWhiteSpace(followUpPrompt)
                    ? followUpPrompt.Trim()
                    : cleanResponse;
                foreach (var call in agentResponse.ToolCalls)
                {
                    toolResults.Add(new AiToolResult(call.Id, call.Name, resultPayload));
                }
            }

            return cleanResponse;
        }
    }
}
