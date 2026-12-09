using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class GlobalHotkeyHelperTests
    {
        [Fact]
        public void TryParse_ParsesDefaultWinAltV_AndAlternativeCombos()
        {
            Assert.True(GlobalHotkeyHelper.TryParse("Win+Alt+V", out uint mods, out uint vk));
            Assert.Equal(GlobalHotkeyHelper.MOD_WIN | GlobalHotkeyHelper.MOD_ALT, mods);
            Assert.Equal((uint)'V', vk);

            Assert.True(GlobalHotkeyHelper.TryParse("Win+Shift+Z", out uint mods2, out uint vk2));
            Assert.Equal(GlobalHotkeyHelper.MOD_WIN | GlobalHotkeyHelper.MOD_SHIFT, mods2);
            Assert.Equal((uint)'Z', vk2);

            Assert.True(GlobalHotkeyHelper.TryParse("F13", out uint mods3, out uint vk3));
            Assert.Equal(0u, mods3);
            Assert.Equal(0x7Cu, vk3); // VK_F13
        }

        [Fact]
        public void TryParse_RejectsInvalidSpecs()
        {
            Assert.False(GlobalHotkeyHelper.TryParse("Win+Alt", out _, out _));
            Assert.False(GlobalHotkeyHelper.TryParse("Win+A+B", out _, out _));
            Assert.False(GlobalHotkeyHelper.TryParse("NotAKey", out _, out _));
            // Bare normal keys without modifiers must be rejected to avoid hijacking typing across Windows
            Assert.False(GlobalHotkeyHelper.TryParse("V", out _, out _));
            Assert.False(GlobalHotkeyHelper.TryParse("Space", out _, out _));
            Assert.False(GlobalHotkeyHelper.TryParse("F9", out _, out _));
        }

        [Fact]
        public void GlobalMousePttWatcher_ParsesAndMatchesForwardAndBackSideButtons()
        {
            Assert.Equal(GlobalMousePttWatcher.XButton2Forward, GlobalMousePttWatcher.ParseMouseButton("Mouse5"));
            Assert.Equal(GlobalMousePttWatcher.XButton1Back, GlobalMousePttWatcher.ParseMouseButton("Mouse4"));
            Assert.Equal(GlobalMousePttWatcher.XButtonNone, GlobalMousePttWatcher.ParseMouseButton("None"));

            // Win32 MSLLHOOKSTRUCT.mouseData stores XBUTTON1 (1) / XBUTTON2 (2) in the high 16 bits
            uint forwardData = 2u << 16;
            uint backData = 1u << 16;

            Assert.True(GlobalMousePttWatcher.MatchesXButton(forwardData, GlobalMousePttWatcher.XButton2Forward));
            Assert.False(GlobalMousePttWatcher.MatchesXButton(backData, GlobalMousePttWatcher.XButton2Forward));
            Assert.True(GlobalMousePttWatcher.MatchesXButton(backData, GlobalMousePttWatcher.XButton1Back));
            Assert.False(GlobalMousePttWatcher.MatchesXButton(forwardData, GlobalMousePttWatcher.XButtonNone));
        }
    }
}
