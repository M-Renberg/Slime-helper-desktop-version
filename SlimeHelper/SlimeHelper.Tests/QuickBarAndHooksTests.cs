using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class QuickBarAndHooksTests
    {
        [Fact]
        public void DesktopContextCapture_FormatsChipsAndAugmentsPrompt()
        {
            var withSelection = new DesktopCapturedContext("Code", "MainWindow.xaml.cs", "line1\nline2\nline3");
            Assert.Equal("📎 3 lines selected from Code.exe", DesktopContextCapture.FormatContextChip(withSelection));

            string augmented = DesktopContextCapture.BuildAugmentedPrompt("Explain this", withSelection);
            Assert.Contains("Explain this", augmented);
            Assert.Contains("[Context-on-Cursor]", augmented);
            Assert.Contains("Code.exe", augmented);
            Assert.Contains("line2", augmented);

            var blocked = new DesktopCapturedContext("firefox", "", "", IsSensitiveBlocked: true);
            Assert.Contains("Privacy Guard", DesktopContextCapture.FormatContextChip(blocked));
            Assert.Equal("Explain this", DesktopContextCapture.BuildAugmentedPrompt("Explain this", blocked));
        }

        [Fact]
        public void QuickBar_ParsesSlashCommands()
        {
            Assert.Equal(new QuickBarParsedCommand(QuickBarActionKind.Note, "buy milk"), QuickBarWindow.ParseInput("/note buy milk"));
            Assert.Equal(new QuickBarParsedCommand(QuickBarActionKind.Remind, "in 15m standup"), QuickBarWindow.ParseInput("/remind in 15m standup"));
            Assert.Equal(new QuickBarParsedCommand(QuickBarActionKind.Screen, "what error is this"), QuickBarWindow.ParseInput("/screen what error is this"));
            Assert.Equal(new QuickBarParsedCommand(QuickBarActionKind.Brief, ""), QuickBarWindow.ParseInput("/brief"));
            Assert.Equal(new QuickBarParsedCommand(QuickBarActionKind.Skill, "deploy"), QuickBarWindow.ParseInput("/skill deploy"));
            Assert.Equal(new QuickBarParsedCommand(QuickBarActionKind.Ask, "hello world"), QuickBarWindow.ParseInput("/ask hello world"));
            Assert.Equal(new QuickBarParsedCommand(QuickBarActionKind.Ask, "plain question"), QuickBarWindow.ParseInput("plain question"));
        }

        [Fact]
        public void GlobalHotkeyHelper_ParsesAltSpaceForQuickBar()
        {
            Assert.True(GlobalHotkeyHelper.TryParse("Alt+Space", out uint mods, out uint vk));
            Assert.Equal(GlobalHotkeyHelper.MOD_ALT, mods);
            Assert.Equal(0x20u, vk);
        }

        [Fact]
        public void AgentHookPolicy_EnforcesWhitelistAndBlocksChainedOrDestructiveCommands()
        {
            var safeReq = new AgentHookRequest { Agent = "claude", Event = "permission", Command = "git status" };
            var safeArgsReq = new AgentHookRequest { Agent = "claude", Event = "permission", Command = "dotnet test SlimeHelper.Tests" };
            var chainedReq = new AgentHookRequest { Agent = "claude", Event = "permission", Command = "git status && rm -rf /" };
            var pipeReq = new AgentHookRequest { Agent = "claude", Event = "permission", Command = "git log | sh" };
            var forcePushReq = new AgentHookRequest { Agent = "claude", Event = "permission", Command = "git push --force origin main" };

            // Disabled by default -> never auto-approves
            Assert.False(AgentHookPolicy.CanAutoApprove(safeReq, autoApproveEnabled: false, AgentHookPolicy.DefaultSafeCommandPrefixes));

            // Enabled -> allows clean whitelisted commands only
            Assert.True(AgentHookPolicy.CanAutoApprove(safeReq, autoApproveEnabled: true, AgentHookPolicy.DefaultSafeCommandPrefixes));
            Assert.True(AgentHookPolicy.CanAutoApprove(safeArgsReq, autoApproveEnabled: true, AgentHookPolicy.DefaultSafeCommandPrefixes));

            // Always rejects chained or destructive commands even when enabled
            Assert.False(AgentHookPolicy.CanAutoApprove(chainedReq, autoApproveEnabled: true, AgentHookPolicy.DefaultSafeCommandPrefixes));
            Assert.False(AgentHookPolicy.CanAutoApprove(pipeReq, autoApproveEnabled: true, AgentHookPolicy.DefaultSafeCommandPrefixes));
            Assert.False(AgentHookPolicy.CanAutoApprove(forcePushReq, autoApproveEnabled: true, AgentHookPolicy.DefaultSafeCommandPrefixes));

            var nestedShellReq = new AgentHookRequest { Agent = "claude", Event = "permission", Command = "git status cmd /c whoami" };
            Assert.False(AgentHookPolicy.CanAutoApprove(nestedShellReq, autoApproveEnabled: true, AgentHookPolicy.DefaultSafeCommandPrefixes));

            Assert.True(DesktopContextCapture.IsTerminalProcess("WindowsTerminal"));
            Assert.True(DesktopContextCapture.IsTerminalProcess("powershell"));
            Assert.False(DesktopContextCapture.IsTerminalProcess("Code"));
        }

        [Fact]
        public void AgentHookPolicy_FormatsHumanReadableSummaries()
        {
            var stopReq = new AgentHookRequest { Agent = "claude", Event = "stop", Project = "brandaboutme" };
            Assert.Equal("Claude Code finished its task in brandaboutme!", AgentHookPolicy.FormatNotificationSummary(stopReq));

            var permReq = new AgentHookRequest { Agent = "antigravity", Event = "permission", Project = "SlimeHelper", Command = "npm run build" };
            Assert.Equal("Antigravity in SlimeHelper wants to run: npm run build", AgentHookPolicy.FormatNotificationSummary(permReq));
        }
    }
}
