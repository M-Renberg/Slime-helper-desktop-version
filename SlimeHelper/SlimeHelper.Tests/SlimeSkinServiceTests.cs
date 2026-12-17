using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class SlimeSkinServiceTests : IDisposable
    {
        private readonly string _tempRoot;

        public SlimeSkinServiceTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), $"slime_skin_tests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }

        [Fact]
        public void ImportDiscoverExportAndDelete_RoundTripsPortableSlimeskin()
        {
            string pkgPath = Path.Combine(_tempRoot, "cyber-slime.slimeskin");
            string userSkins = Path.Combine(_tempRoot, "UserSkins");
            string fakeAppBase = Path.Combine(_tempRoot, "AppBase");
            Directory.CreateDirectory(fakeAppBase);

            using (var zip = ZipFile.Open(pkgPath, ZipArchiveMode.Create))
            {
                var manifest = new SlimeSkinManifest
                {
                    Id = "cyber-slime",
                    Name = "Cyber Slime",
                    Author = "Mikko",
                    Version = "1.2.0",
                    Greeting = "Neon systems online!",
                    PersonaPrompt = "Speak with subtle cyberpunk flair."
                };
                using (var sw = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                    sw.Write(JsonSerializer.Serialize(manifest));

                using (var s = zip.CreateEntry("IDLE/Layers/base.png").Open())
                    s.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47 });

                using (var s = zip.CreateEntry("Sounds/Idle.wav").Open())
                    s.Write(new byte[] { 0x52, 0x49, 0x46, 0x46 });

                // Disallowed executable must be ignored
                using (var s = zip.CreateEntry("payload.ps1").Open())
                    s.Write(new byte[] { 0x41, 0x42 });
            }

            var (ok, msg, imported) = SlimeSkinService.ImportPackage(pkgPath, userSkins);
            Assert.True(ok, msg);
            Assert.NotNull(imported);
            Assert.Equal("cyber-slime", imported!.Id);
            Assert.Equal("Cyber Slime", imported.DisplayName);
            Assert.False(File.Exists(Path.Combine(imported.DirectoryPath, "payload.ps1")));

            var discovered = SlimeSkinService.DiscoverSkins(fakeAppBase, userSkins);
            Assert.Single(discovered);
            Assert.Equal("Cyber Slime", discovered[0].DisplayName);

            string? soundPath = SlimeSkinService.ResolveSoundPath(imported, "Idle.wav", fakeAppBase);
            Assert.NotNull(soundPath);
            Assert.EndsWith("Idle.wav", soundPath!, StringComparison.OrdinalIgnoreCase);

            // Export should produce a clean .slimeskin archive
            string exportedPath = Path.Combine(_tempRoot, "exported.slimeskin");
            var (expOk, expMsg) = SlimeSkinService.ExportPackage(imported, exportedPath);
            Assert.True(expOk, expMsg);
            Assert.True(File.Exists(exportedPath));

            // Delete custom skin
            var (delOk, delMsg) = SlimeSkinService.DeleteUserSkin("cyber-slime", userSkins);
            Assert.True(delOk, delMsg);
            Assert.Empty(SlimeSkinService.DiscoverSkins(fakeAppBase, userSkins));
        }

        [Fact]
        public void ImportPackage_BlocksZipSlipPathTraversal()
        {
            string evilPkg = Path.Combine(_tempRoot, "evil.slimeskin");
            string userSkins = Path.Combine(_tempRoot, "UserSkins");

            using (var zip = ZipFile.Open(evilPkg, ZipArchiveMode.Create))
            {
                using (var s = zip.CreateEntry("../../escaped.png").Open())
                    s.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            }

            var (ok, msg, skin) = SlimeSkinService.ImportPackage(evilPkg, userSkins);
            Assert.False(ok);
            Assert.Null(skin);
            Assert.Contains("path traversal", msg, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(Path.Combine(_tempRoot, "escaped.png")));
        }

        [Fact]
        public void ImportPackage_RejectsArchiveWithoutValidStatePngs()
        {
            string emptyPkg = Path.Combine(_tempRoot, "empty.slimeskin");
            string userSkins = Path.Combine(_tempRoot, "UserSkins");

            using (var zip = ZipFile.Open(emptyPkg, ZipArchiveMode.Create))
            {
                using (var sw = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                    sw.Write("{\"name\":\"Empty\"}");
            }

            var (ok, _, skin) = SlimeSkinService.ImportPackage(emptyPkg, userSkins);
            Assert.False(ok);
            Assert.Null(skin);
        }

        [Fact]
        public void ImportPackage_FailedUpdatePreservesExistingInstalledSkin()
        {
            string userSkins = Path.Combine(_tempRoot, "UserSkins");
            string validPkg = Path.Combine(_tempRoot, "v1.slimeskin");
            string brokenUpdate = Path.Combine(_tempRoot, "v2-broken.slimeskin");

            using (var zip = ZipFile.Open(validPkg, ZipArchiveMode.Create))
            {
                using (var sw = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                    sw.Write("{\"id\":\"safe-skin\",\"name\":\"Safe Skin\",\"version\":\"1.0.0\",}"); // trailing comma OK
                using (var s = zip.CreateEntry("IDLE/01.png").Open())
                    s.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            }

            using (var zip = ZipFile.Open(brokenUpdate, ZipArchiveMode.Create))
            {
                using (var sw = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                    sw.Write("{\"id\":\"safe-skin\",\"name\":\"Safe Skin\",\"version\":\"2.0.0\"}");
                // Missing any PNGs -> must fail without wiping v1
            }

            var (ok1, _, v1) = SlimeSkinService.ImportPackage(validPkg, userSkins);
            Assert.True(ok1);
            Assert.NotNull(v1);

            var (ok2, _, v2) = SlimeSkinService.ImportPackage(brokenUpdate, userSkins);
            Assert.False(ok2);
            Assert.Null(v2);

            // Original v1 skin must still be intact
            Assert.True(File.Exists(Path.Combine(userSkins, "safe-skin", "IDLE", "01.png")));
        }

        [Fact]
        public void PaperDollResolver_DiscoversCustomAnimationsAndEvaluatesDeclarativeMotion()
        {
            string stateDir = Path.Combine(_tempRoot, "CustomSkin", "IDLE");
            string layersDir = Path.Combine(stateDir, "Layers");
            string coffeeDir = Path.Combine(layersDir, "Animations", "coffee");
            Directory.CreateDirectory(coffeeDir);

            File.WriteAllBytes(Path.Combine(layersDir, "base.png"), [0x89, 0x50, 0x4E, 0x47]);
            File.WriteAllBytes(Path.Combine(coffeeDir, "01.png"), [0x89, 0x50, 0x4E, 0x47]);
            File.WriteAllBytes(Path.Combine(coffeeDir, "02.png"), [0x89, 0x50, 0x4E, 0x47]);
            File.WriteAllText(Path.Combine(coffeeDir, "animation.json"), """
            {
              "fps": 8,
              "pingPong": false,
              "durationSec": 7,
              "hideLayers": ["arm-right"],
              "motion": { "type": "toss", "amplitudeY": 24, "rotationDeg": 15, "speed": 1.6 }
            }
            """);

            var resolved = PaperDollResolver.ResolveLayers(stateDir);
            Assert.NotNull(resolved);
            Assert.Single(resolved!.CustomAnimations);

            var anim = resolved.CustomAnimations[0];
            Assert.Equal("coffee", anim.Name);
            Assert.Equal(2, anim.Frames.Count);
            Assert.Equal(8.0, anim.Fps);
            Assert.False(anim.PingPong);
            Assert.Contains("arm-right", anim.HideLayers);
            Assert.Equal("toss", anim.Motion.Type);

            // At mid-arc (t = 0.5s with cyclePeriod = 1.0s), toss peaks at -amplitudeY (-24)
            var (_, ty, _, _) = PaperDollResolver.EvaluateMotion(anim.Motion, 0.5);
            Assert.True(ty < -20.0, $"Expected parabolic arc lift near -24, got {ty}");

            var (_, _, _, pulseScale) = PaperDollResolver.EvaluateMotion(
                new PaperDollAnimationMotion { Type = "pulse", ScaleAmount = 0.1, Speed = 1.0 },
                0.5);
            Assert.True(pulseScale > 1.05);

            // Verify all 14 motion presets evaluate cleanly without NaN/Infinity
            string[] allTypes = ["none", "bob", "float", "sway", "toss", "tilt", "pulse", "orbit", "spin", "shake", "bounce", "slide", "wave", "nod"];
            foreach (string type in allTypes)
            {
                var (mx, my, mAngle, mScale) = PaperDollResolver.EvaluateMotion(
                    new PaperDollAnimationMotion { Type = type, AmplitudeX = 10, AmplitudeY = 16, RotationDeg = 15, ScaleAmount = 0.08, Speed = 1.5 },
                    0.35);
                Assert.False(double.IsNaN(mx) || double.IsInfinity(mx), type);
                Assert.False(double.IsNaN(my) || double.IsInfinity(my), type);
                Assert.False(double.IsNaN(mAngle) || double.IsInfinity(mAngle), type);
                Assert.True(mScale > 0.5 && mScale < 1.5, type);
            }
        }

        [Fact]
        public void PaperDollResolver_SeparatesStaticLayersFromAnimatedFrames()
        {
            string stateDir = Path.Combine(_tempRoot, "ThrowSkin", "IDLE");
            string layersDir = Path.Combine(stateDir, "Layers");
            string throwDir = Path.Combine(layersDir, "Animations", "slime-throw");
            Directory.CreateDirectory(throwDir);

            File.WriteAllBytes(Path.Combine(layersDir, "base.png"), [0x89, 0x50, 0x4E, 0x47]);
            File.WriteAllBytes(Path.Combine(throwDir, "arm-right-throw.png"), [0x89, 0x50, 0x4E, 0x47]);
            File.WriteAllBytes(Path.Combine(throwDir, "hand-right-throw.png"), [0x89, 0x50, 0x4E, 0x47]);
            File.WriteAllBytes(Path.Combine(throwDir, "slime-right-throw.png"), [0x89, 0x50, 0x4E, 0x47]);
            File.WriteAllText(Path.Combine(throwDir, "animation.json"), """
            {
              "hideLayers": ["arm-right"],
              "staticLayers": ["arm-right-throw.png", "hand-right-throw.png"],
              "motion": { "type": "toss", "amplitudeY": 24, "speed": 1.5 }
            }
            """);

            var resolved = PaperDollResolver.ResolveLayers(stateDir);
            Assert.NotNull(resolved);
            var anim = Assert.Single(resolved!.CustomAnimations);
            Assert.Equal(2, anim.StaticLayers.Count);
            Assert.Single(anim.Frames);
            Assert.EndsWith("slime-right-throw.png", anim.Frames[0], StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void BuiltInSkins_AllFourFollowNewFormatAndRoundTripCleanly()
        {
            string appBase = AppContext.BaseDirectory;
            string emptyUserSkins = Path.Combine(_tempRoot, "EmptyUserSkins");
            Directory.CreateDirectory(emptyUserSkins);

            var skins = SlimeSkinService.DiscoverSkins(appBase, emptyUserSkins);
            string[] expectedIds = ["Default", "Green", "Pink", "Girl"];

            foreach (string id in expectedIds)
            {
                var skin = Assert.Single(skins, s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                Assert.True(skin.IsBuiltIn);
                Assert.Equal("SlimeHelper", skin.Manifest.Author);
                Assert.False(string.IsNullOrWhiteSpace(skin.Manifest.Greeting));
                Assert.False(string.IsNullOrWhiteSpace(skin.Manifest.Description));

                // Every built-in skin must resolve IDLE Paper-Doll layers cleanly
                string idleDir = Path.Combine(skin.DirectoryPath, "IDLE");
                var idleLayers = PaperDollResolver.ResolveLayers(idleDir);
                Assert.NotNull(idleLayers);
                Assert.True(File.Exists(idleLayers!.Base));

                // Sound fallback must resolve Idle.wav
                string? idleSound = SlimeSkinService.ResolveSoundPath(skin, "Idle.wav", appBase);
                Assert.NotNull(idleSound);
                Assert.True(File.Exists(idleSound!));

                // Girl must expose both migrated Animations (phone + slime-throw)
                if (id == "Girl")
                {
                    Assert.Equal(2, idleLayers.CustomAnimations.Count);

                    var phone = Assert.Single(idleLayers.CustomAnimations, a => a.Name == "phone");
                    Assert.Contains("arm-left", phone.HideLayers);
                    Assert.Single(phone.Frames);
                    Assert.Equal("tilt", phone.Motion.Type);

                    var toss = Assert.Single(idleLayers.CustomAnimations, a => a.Name == "slime-throw");
                    Assert.Contains("arm-right", toss.HideLayers);
                    Assert.Equal(3, toss.StaticLayers.Count);
                    Assert.Single(toss.Frames);
                    Assert.Equal("toss", toss.Motion.Type);
                }

                // Full .slimeskin Export -> Import round-trip for every single built-in skin
                string exportedPkg = Path.Combine(_tempRoot, $"{id}.slimeskin");
                var (expOk, expMsg) = SlimeSkinService.ExportPackage(skin, exportedPkg);
                Assert.True(expOk, $"{id} export failed: {expMsg}");

                string reimportRoot = Path.Combine(_tempRoot, $"Reimport_{id}");
                var (impOk, impMsg, reimported) = SlimeSkinService.ImportPackage(exportedPkg, reimportRoot);
                Assert.True(impOk, $"{id} re-import failed: {impMsg}");
                Assert.NotNull(reimported);
                Assert.Equal(skin.DisplayName, reimported!.DisplayName);

                // Verify zero *.PNG~ backup files leaked into re-imported skin
                Assert.Empty(Directory.GetFiles(reimported.DirectoryPath, "*.png~", SearchOption.AllDirectories));

                if (id == "Girl")
                {
                    var reimportedIdle = PaperDollResolver.ResolveLayers(Path.Combine(reimported.DirectoryPath, "IDLE"));
                    Assert.NotNull(reimportedIdle);
                    Assert.Equal(2, reimportedIdle!.CustomAnimations.Count);
                }
            }
        }
    }
}
