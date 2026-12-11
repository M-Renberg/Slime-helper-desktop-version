using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class WslBridgeTests
    {
        [Fact]
        public void TryParseWslUncPath_HandlesWslLocalhostAndLegacyDollarShare()
        {
            Assert.True(WslBridgeService.IsWslUncPath(@"\\wsl.localhost\Ubuntu\home\mikko\brandaboutme"));
            Assert.True(WslBridgeService.IsWslUncPath(@"\\wsl$\Debian\srv\app"));
            Assert.False(WslBridgeService.IsWslUncPath(@"C:\Users\Mikae\repos\slime-girl"));

            Assert.True(WslBridgeService.TryParseWslUncPath(@"\\wsl.localhost\Ubuntu\home\mikko\brandaboutme", out string distro, out string linuxPath));
            Assert.Equal("Ubuntu", distro);
            Assert.Equal("/home/mikko/brandaboutme", linuxPath);

            Assert.True(WslBridgeService.TryParseWslUncPath(@"\\wsl$\Ubuntu-24.04", out string distro2, out string linuxPath2));
            Assert.Equal("Ubuntu-24.04", distro2);
            Assert.Equal("/", linuxPath2);
        }

        [Fact]
        public void ToWslUncPath_AndResolveConfiguredWslRoot_ConvertLinuxPathsCleanly()
        {
            Assert.Equal(@"\\wsl.localhost\Ubuntu\home\mikko\repos", WslBridgeService.ToWslUncPath("Ubuntu", "/home/mikko/repos"));
            Assert.Equal(@"\\wsl.localhost\Ubuntu\home\mikko\repos", WslBridgeService.ResolveConfiguredWslRoot("/home/mikko/repos", "Ubuntu"));
            Assert.Equal(@"\\wsl.localhost\Ubuntu\home\mikko", WslBridgeService.ResolveConfiguredWslRoot(@"\\wsl.localhost\Ubuntu\home\mikko"));
        }

        [Fact]
        public void ParseDistroListOutput_CleansNullBytesBomAndSkipsDockerDesktop()
        {
            string raw = "\uFEFFU\0b\0u\0n\0t\0u\0\r\n\0d\0o\0c\0k\0e\0r\0-\0d\0e\0s\0k\0t\0o\0p\0\r\nDebian\r\nubuntu\r\n";
            var distros = WslBridgeService.ParseDistroListOutput(raw);

            Assert.Equal(2, distros.Count);
            Assert.Contains("Ubuntu", distros);
            Assert.Contains("Debian", distros);
        }

        [Fact]
        public void BuildWslExecStartInfo_BuildsSafeArgumentListWithoutShellInjection()
        {
            var psi = WslBridgeService.BuildWslExecStartInfo("Ubuntu", "/home/mikko/brandaboutme", "git", ["status", "--short"]);
            Assert.Equal("wsl.exe", psi.FileName);
            Assert.Equal(["-d", "Ubuntu", "--cd", "/home/mikko/brandaboutme", "--", "git", "status", "--short"], psi.ArgumentList);
        }

        [Fact]
        public void GitHubResolveRepoInfo_SupportsOwnerRepoAndUrlHints()
        {
            var direct = GitHubService.ResolveRepoInfo("brandaboutme/brandaboutme");
            Assert.NotNull(direct);
            Assert.Equal(("brandaboutme", "brandaboutme"), direct!.Value);

            var fromUrl = GitHubService.ResolveRepoInfo("https://github.com/my-org/my-wsl-repo.git");
            Assert.NotNull(fromUrl);
            Assert.Equal(("my-org", "my-wsl-repo"), fromUrl!.Value);

            // Explicit unknown hint must return null rather than silently falling back to another repo
            var missing = GitHubService.ResolveRepoInfo("definitely-nonexistent-repo-xyz-999", fallbackWorkingDir: System.IO.Directory.GetCurrentDirectory());
            Assert.Null(missing);
        }

        [Fact]
        public void WriteLocalFilePathGuard_BlocksSecretsAndOutsideFolders_AllowsDocsAndRepos()
        {
            string prevRepos = SlimeToolManager.CurrentReposRootPath;
            try
            {
                string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SlimeSafeWriteTest");
                SlimeToolManager.CurrentReposRootPath = tempRoot;

                Assert.True(SlimeToolManager.IsSafeAllowedLocalWritePath(
                    System.IO.Path.Combine(tempRoot, "SlimeHelper", "docs", "updates.md"),
                    out _, out _));

                // Secrets and .git are always blocked even inside allowed root
                Assert.False(SlimeToolManager.IsSafeAllowedLocalWritePath(
                    System.IO.Path.Combine(tempRoot, "SlimeHelper", ".env"),
                    out _, out _));
                Assert.False(SlimeToolManager.IsSafeAllowedLocalWritePath(
                    System.IO.Path.Combine(tempRoot, "SlimeHelper", ".git", "config"),
                    out _, out _));

                // System folders outside allowed roots are blocked
                Assert.False(SlimeToolManager.IsSafeAllowedLocalWritePath(
                    @"C:\Windows\System32\evil.txt",
                    out _, out _));
            }
            finally
            {
                SlimeToolManager.CurrentReposRootPath = prevRepos;
            }
        }
    }
}
