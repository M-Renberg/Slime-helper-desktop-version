using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace SlimeHelper.Tests
{
    public class ExternalAvatarServiceTests : IDisposable
    {
        private readonly string _tempRoot;

        public ExternalAvatarServiceTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), $"slime_ext_avatar_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempRoot))
                {
                    Directory.Delete(_tempRoot, recursive: true);
                }
            }
            catch { }
        }

        [Fact]
        public void DiscoverModels_FindsVrmAndLive2DAndSkipsRuntimeFolder()
        {
            string avatarsDir = Path.Combine(_tempRoot, "Avatars");
            Directory.CreateDirectory(avatarsDir);

            // Runtime folder must be ignored during model discovery
            string runtimeDir = Path.Combine(avatarsDir, "runtime");
            Directory.CreateDirectory(runtimeDir);
            File.WriteAllText(Path.Combine(runtimeDir, "live2dcubismcore.min.js"), new string('a', 2048));

            // Standalone .vrm
            File.WriteAllBytes(Path.Combine(avatarsDir, "Slime Mascot.vrm"), new byte[] { 1, 2, 3, 4 });

            // Live2D Cubism 4 (.model3.json)
            string haruDir = Path.Combine(avatarsDir, "Haru_Live2D");
            Directory.CreateDirectory(haruDir);
            File.WriteAllText(Path.Combine(haruDir, "haru.model3.json"), "{}");

            // Legacy Live2D Cubism 2 (.model.json)
            string legacyDir = Path.Combine(avatarsDir, "LegacyModel");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "shizuku.model.json"), "{}");

            var models = ExternalAvatarService.DiscoverModels(avatarsDir);

            Assert.Equal(3, models.Count);

            var vrm = models.Single(m => m.Kind == ExternalAvatarKind.Vrm);
            Assert.Equal("Slime-Mascot", vrm.Id);
            Assert.False(vrm.RequiresCubismCore);
            Assert.Equal("https://avatars.local/Slime%20Mascot.vrm", vrm.RelativeUrl);

            var haru = models.Single(m => m.Id == "Haru_Live2D");
            Assert.Equal(ExternalAvatarKind.Live2D, haru.Kind);
            Assert.True(haru.RequiresCubismCore);
            Assert.Equal("https://avatars.local/Haru_Live2D/haru.model3.json", haru.RelativeUrl);

            var legacy = models.Single(m => m.Id == "LegacyModel");
            Assert.Equal(ExternalAvatarKind.Live2D, legacy.Kind);
            Assert.False(legacy.RequiresCubismCore);
        }

        [Fact]
        public void ImportModel_VrmFile_CopiesAndDiscoversCleanly()
        {
            string avatarsDir = Path.Combine(_tempRoot, "Avatars");
            string srcVrm = Path.Combine(_tempRoot, "My Cool Avatar.vrm");
            File.WriteAllBytes(srcVrm, new byte[] { 0x67, 0x6C, 0x54, 0x46, 0x02, 0x00 });

            var (ok, _, model) = ExternalAvatarService.ImportModel(srcVrm, avatarsDir);

            Assert.True(ok);
            Assert.NotNull(model);
            Assert.Equal(ExternalAvatarKind.Vrm, model!.Kind);
            Assert.Equal("My-Cool-Avatar", model.Id);
            Assert.True(File.Exists(model.EntryFilePath));
        }

        [Fact]
        public void ImportModel_Live2DZip_UnwrapsSingleRootFolder()
        {
            string avatarsDir = Path.Combine(_tempRoot, "Avatars");
            string zipPath = Path.Combine(_tempRoot, "HiyoriPack.zip");

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("Hiyori/hiyori.model3.json");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("{\"Version\":3}");
            }

            var (ok, _, model) = ExternalAvatarService.ImportModel(zipPath, avatarsDir);

            Assert.True(ok);
            Assert.NotNull(model);
            Assert.Equal(ExternalAvatarKind.Live2D, model!.Kind);
            Assert.True(model.RequiresCubismCore);
            Assert.Equal("HiyoriPack", model.Id);
            Assert.EndsWith("hiyori.model3.json", model.EntryFilePath, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void ImportModel_ZipSlipTraversal_IsBlocked()
        {
            string avatarsDir = Path.Combine(_tempRoot, "Avatars");
            string zipPath = Path.Combine(_tempRoot, "evil.zip");

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("../../escaped.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("pwned");
            }

            var (ok, msg, model) = ExternalAvatarService.ImportModel(zipPath, avatarsDir);

            Assert.False(ok);
            Assert.Null(model);
            Assert.Contains("Zip-Slip", msg, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(Path.Combine(_tempRoot, "escaped.txt")));
        }

        [Fact]
        public void InstallCubismCore_ValidatesAndCopiesLocally()
        {
            string avatarsDir = Path.Combine(_tempRoot, "Avatars");
            Assert.False(ExternalAvatarService.IsCubismCoreInstalled(avatarsDir));

            string tooSmall = Path.Combine(_tempRoot, "tiny.js");
            File.WriteAllText(tooSmall, "console.log(1);");
            var (smallOk, _) = ExternalAvatarService.InstallCubismCore(tooSmall, avatarsDir);
            Assert.False(smallOk);

            string validCore = Path.Combine(_tempRoot, "live2dcubismcore.min.js");
            File.WriteAllText(validCore, "// Live2D Cubism Core stub\n" + new string('x', 2048));
            var (ok, _) = ExternalAvatarService.InstallCubismCore(validCore, avatarsDir);

            Assert.True(ok);
            Assert.True(ExternalAvatarService.IsCubismCoreInstalled(avatarsDir));
        }

        [Fact]
        public void DeleteModel_RemovesModelWithoutTouchingRuntime()
        {
            string avatarsDir = Path.Combine(_tempRoot, "Avatars");
            string srcVrm = Path.Combine(_tempRoot, "TempBot.vrm");
            File.WriteAllBytes(srcVrm, new byte[] { 1, 2, 3, 4 });

            var (imported, _, model) = ExternalAvatarService.ImportModel(srcVrm, avatarsDir);
            Assert.True(imported);
            Assert.NotNull(model);

            var (deleted, _) = ExternalAvatarService.DeleteModel(model!.Id, avatarsDir);
            Assert.True(deleted);
            Assert.Empty(ExternalAvatarService.DiscoverModels(avatarsDir));
        }

        [Fact]
        public void MapEmotionCue_And_BridgeMessages_ClampAndSerializeCleanly()
        {
            var hurray = ExternalAvatarService.MapEmotionCue("HURRAY");
            Assert.Equal("happy", hurray.VrmExpression);
            Assert.True(hurray.VrmWeight > 0.8);

            var sleep = ExternalAvatarService.MapEmotionCue("SLEEP");
            Assert.Equal("relaxed", sleep.VrmExpression);

            string lipJson = ExternalAvatarService.BuildLipSyncMessage(2.5);
            using (var doc = JsonDocument.Parse(lipJson))
            {
                Assert.Equal("setLipSync", doc.RootElement.GetProperty("type").GetString());
                Assert.Equal(1.0, doc.RootElement.GetProperty("amplitude").GetDouble(), 3);
            }

            string lookJson = ExternalAvatarService.BuildLookAtMessage(-3.0, 4.0);
            using (var doc = JsonDocument.Parse(lookJson))
            {
                Assert.Equal("setLookAt", doc.RootElement.GetProperty("type").GetString());
                Assert.Equal(-1.0, doc.RootElement.GetProperty("x").GetDouble(), 3);
                Assert.Equal(1.0, doc.RootElement.GetProperty("y").GetDouble(), 3);
            }

            string scaleJson = ExternalAvatarService.BuildScaleMessage(0.1);
            using (var doc = JsonDocument.Parse(scaleJson))
            {
                Assert.Equal("setScale", doc.RootElement.GetProperty("type").GetString());
                Assert.Equal(0.5, doc.RootElement.GetProperty("scale").GetDouble(), 2);
            }
        }
    }
}
