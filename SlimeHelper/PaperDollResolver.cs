using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public sealed class PaperDollAnimationMotion
    {
        /// <summary>
        /// Declarative motion preset: "none", "bob", "sway", "toss", "tilt", or "pulse".
        /// </summary>
        public string Type { get; set; } = "none";
        public double AmplitudeX { get; set; } = 0.0;
        public double AmplitudeY { get; set; } = 12.0;
        public double RotationDeg { get; set; } = 8.0;
        public double ScaleAmount { get; set; } = 0.05;
        public double Speed { get; set; } = 1.5;
    }

    public sealed class PaperDollAnimationConfig
    {
        public double Fps { get; set; } = 6.0;
        public bool PingPong { get; set; } = true;
        public double DurationSec { get; set; } = 6.0;
        public List<string>? HideLayers { get; set; }
        public List<string>? StaticLayers { get; set; }
        public PaperDollAnimationMotion? Motion { get; set; }
    }

    public sealed class PaperDollAnimationSpec
    {
        public required string Name { get; init; }
        public List<string> StaticLayers { get; init; } = [];
        public List<string> Frames { get; init; } = [];
        public double Fps { get; init; } = 6.0;
        public bool PingPong { get; init; } = true;
        public double DurationSec { get; init; } = 6.0;
        public HashSet<string> HideLayers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public PaperDollAnimationMotion Motion { get; init; } = new();
    }

    public sealed class PaperDollLayerPaths
    {
        public required string Base { get; init; }
        public string? BackHair { get; init; }
        public string? BaseLegs { get; init; }
        public string? BaseChest { get; init; }
        public string? Head { get; init; }
        public string? ArmLeft { get; init; }
        public string? ArmLeftPhone { get; init; }
        public string? ArmRight { get; init; }
        public string? ArmRightThrowBackground { get; init; }
        public string? ArmRightThrow { get; init; }
        public string? HandRightThrow { get; init; }
        public string? SlimeRightThrow { get; init; }
        public string? EyeWhite { get; init; }
        public string? Eyes { get; init; }
        public string? EyesBlink { get; init; }
        public string? Nose { get; init; }
        public string? MouthClosed { get; init; }
        public string? MouthOpen { get; init; }
        public string? MouthSmile { get; init; }
        public string? Eyebrows { get; init; }
        public string? HairLeft { get; init; }
        public string? HairMid { get; init; }
        public string? HairRight { get; init; }
        public string? Overlay { get; init; }
        public List<string> OverlayFrames { get; init; } = [];
        public List<List<string>> MotionGroups { get; init; } = [];
        public List<PaperDollAnimationSpec> CustomAnimations { get; init; } = [];
    }

    /// <summary>
    /// Resolves Paper-Doll layer PNG file paths inside a &lt;State&gt;/Layers directory.
    /// Pure filesystem/string logic separated from WPF so it can be unit-tested in SlimeHelper.Checks.
    /// </summary>
    public static class PaperDollResolver
    {
        public static int ExtractTrailingNumber(string path)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            var m = Regex.Match(stem, @"(\d+)$");
            return m.Success && int.TryParse(m.Groups[1].Value, out int n) ? n : int.MaxValue;
        }

        public static List<string> OrderPathsNaturally(IEnumerable<string> paths) =>
            paths.OrderBy(ExtractTrailingNumber)
                 .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                 .ToList();

        public static PaperDollLayerPaths? ResolveLayers(string stateDir)
        {
            if (string.IsNullOrWhiteSpace(stateDir)) return null;

            string layersDir = Path.Combine(stateDir, "Layers");
            if (!Directory.Exists(layersDir)) return null;

            var pngFiles = Directory.GetFiles(layersDir, "*.*")
                .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (pngFiles.Count == 0) return null;

            string? FindLayer(params string[] candidateNames)
            {
                foreach (var name in candidateNames)
                {
                    var match = pngFiles.FirstOrDefault(f =>
                    {
                        string stem = Path.GetFileNameWithoutExtension(f);
                        return string.Equals(stem, name, StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(stem, "01_" + name, StringComparison.OrdinalIgnoreCase);
                    });
                    if (match != null) return match;
                }
                return null;
            }

            string? basePath = FindLayer("base", "base-body", "base_body", "background merged", "background_merged");
            if (basePath == null) return null;

            var motionGroups = pngFiles
                .Select(f => new
                {
                    Path = f,
                    Match = Regex.Match(Path.GetFileNameWithoutExtension(f).ToLowerInvariant(), @"^slimemotion[-_](\d+)[-_](\d+)$")
                })
                .Where(x => x.Match.Success)
                .GroupBy(x => int.Parse(x.Match.Groups[1].Value))
                .OrderBy(g => g.Key)
                .Select(g => g.OrderBy(x => int.Parse(x.Match.Groups[2].Value))
                              .Select(x => x.Path)
                              .ToList())
                .Where(list => list.Count > 0)
                .ToList();

            var numberedEffects = pngFiles
                .Select(f => new
                {
                    Path = f,
                    Match = Regex.Match(Path.GetFileNameWithoutExtension(f).ToLowerInvariant(), @"^(?!\d+_|slimemotion[-_])([a-z][a-z0-9_-]*?)[-_](\d+)$")
                })
                .Where(x => x.Match.Success)
                .GroupBy(x => x.Match.Groups[1].Value)
                .ToList();

            // Pick the primary multi-frame animated effect sequence (sorted numerically) so unrelated prefixes don't mix
            var primaryAnimatedGroup = numberedEffects
                .Where(g => g.Count() > 1)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            var overlayFrames = primaryAnimatedGroup != null
                ? primaryAnimatedGroup
                    .OrderBy(x => int.Parse(x.Match.Groups[2].Value))
                    .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(x => x.Path)
                    .ToList()
                : new List<string>();

            var staticNumberedOverlay = numberedEffects
                .Where(g => g.Count() == 1)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First().Path)
                .FirstOrDefault();

            return new PaperDollLayerPaths
            {
                Base = basePath,
                BackHair = FindLayer("backhair", "back-hair", "back_hair"),
                BaseLegs = FindLayer("base-legs", "base_legs", "legs"),
                BaseChest = FindLayer("base-chest", "base_chest", "chest"),
                Head = FindLayer("head"),
                ArmLeft = FindLayer("arm-left", "arm_left"),
                ArmLeftPhone = FindLayer("arm-left-phone", "arm_left_phone"),
                ArmRight = FindLayer("arm-right", "arm_right"),
                ArmRightThrowBackground = FindLayer("arm-right-throw-background", "arm_right_throw_background"),
                ArmRightThrow = FindLayer("arm-right-throw", "arm_right_throw"),
                HandRightThrow = FindLayer("hand-right-throw", "hand_right_throw"),
                SlimeRightThrow = FindLayer("slime-right-throw", "slime_right_throw"),
                EyeWhite = FindLayer("eye-white", "eyewhite", "sclera"),
                Eyes = FindLayer("eyes", "eyes-open", "eyes_open", "eyes-closed", "eyes_closed", "pupils"),
                EyesBlink = FindLayer("eyes-blink", "blink"),
                Nose = FindLayer("nose"),
                MouthClosed = FindLayer("mouth-closed", "mouth_closed", "moth-closed", "mouth"),
                MouthOpen = FindLayer("mouth-open", "mouth_open", "moth-open"),
                MouthSmile = FindLayer("mouth-smile", "mouth_smile"),
                Eyebrows = FindLayer("eyebrows"),
                HairLeft = FindLayer("hair-left", "hair_left"),
                HairMid = FindLayer("hair-mid", "hair_mid"),
                HairRight = FindLayer("hair-right", "hair_right"),
                Overlay = FindLayer("overlay") ?? staticNumberedOverlay,
                OverlayFrames = overlayFrames,
                MotionGroups = motionGroups,
                CustomAnimations = ResolveCustomAnimations(layersDir)
            };
        }

        private static readonly JsonSerializerOptions AnimJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };

        /// <summary>
        /// Discovers self-contained custom animations under &lt;State&gt;/Layers/Animations/&lt;name&gt;/
        /// (or singular Animation/&lt;name&gt;/), reading numbered PNG frames and an optional declarative animation.json.
        /// </summary>
        public static List<PaperDollAnimationSpec> ResolveCustomAnimations(string layersDir)
        {
            var results = new List<PaperDollAnimationSpec>();
            if (string.IsNullOrWhiteSpace(layersDir) || !Directory.Exists(layersDir)) return results;

            string[] candidateRoots =
            [
                Path.Combine(layersDir, "Animations"),
                Path.Combine(layersDir, "Animation")
            ];

            foreach (string animRoot in candidateRoots)
            {
                if (!Directory.Exists(animRoot)) continue;

                foreach (string animDir in Directory.GetDirectories(animRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var pngs = OrderPathsNaturally(
                        Directory.GetFiles(animDir, "*.*")
                            .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)));
                    if (pngs.Count == 0) continue;

                    PaperDollAnimationConfig cfg = new();
                    string cfgPath = Path.Combine(animDir, "animation.json");
                    if (File.Exists(cfgPath))
                    {
                        try
                        {
                            cfg = JsonSerializer.Deserialize<PaperDollAnimationConfig>(File.ReadAllText(cfgPath), AnimJsonOptions)
                                  ?? new PaperDollAnimationConfig();
                        }
                        catch { }
                    }

                    var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (cfg.HideLayers != null)
                    {
                        foreach (string h in cfg.HideLayers)
                        {
                            if (!string.IsNullOrWhiteSpace(h)) hidden.Add(h.Trim());
                        }
                    }

                    var staticLayerPaths = new List<string>();
                    var staticNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (cfg.StaticLayers != null)
                    {
                        foreach (string sName in cfg.StaticLayers)
                        {
                            if (string.IsNullOrWhiteSpace(sName)) continue;
                            string trimmed = sName.Trim();
                            var match = pngs.FirstOrDefault(p =>
                                Path.GetFileName(p).Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                                Path.GetFileNameWithoutExtension(p).Equals(trimmed, StringComparison.OrdinalIgnoreCase));
                            if (match != null && staticNames.Add(Path.GetFileName(match)))
                            {
                                staticLayerPaths.Add(match);
                            }
                        }
                    }

                    var animatedFrames = pngs
                        .Where(p => !staticNames.Contains(Path.GetFileName(p)))
                        .ToList();
                    if (animatedFrames.Count == 0 && staticLayerPaths.Count == 0) continue;

                    results.Add(new PaperDollAnimationSpec
                    {
                        Name = Path.GetFileName(animDir),
                        StaticLayers = staticLayerPaths,
                        Frames = animatedFrames,
                        Fps = Math.Clamp(cfg.Fps <= 0 ? 6.0 : cfg.Fps, 1.0, 30.0),
                        PingPong = cfg.PingPong,
                        DurationSec = Math.Clamp(cfg.DurationSec <= 0 ? 6.0 : cfg.DurationSec, 1.5, 30.0),
                        HideLayers = hidden,
                        Motion = cfg.Motion ?? new PaperDollAnimationMotion()
                    });
                }
            }

            return results;
        }

        /// <summary>
        /// Evaluates a safe declarative animation motion preset at elapsedSec, returning (tx, ty, angleDeg, scale).
        /// Supported types (14): none, bob, float, sway, toss, tilt, pulse, orbit, spin, shake, bounce, slide, wave, nod.
        /// </summary>
        public static (double Tx, double Ty, double AngleDeg, double Scale) EvaluateMotion(
            PaperDollAnimationMotion? motion,
            double elapsedSec)
        {
            if (motion == null || string.IsNullOrWhiteSpace(motion.Type))
                return (0, 0, 0, 1.0);

            double speed = Math.Clamp(motion.Speed <= 0 ? 1.5 : motion.Speed, 0.1, 10.0);
            double phase = elapsedSec * speed * Math.PI * 2.0;
            double scaleAmt = Math.Clamp(motion.ScaleAmount, 0.0, 0.25);

            return motion.Type.Trim().ToLowerInvariant() switch
            {
                "bob" => (
                    Math.Sin(phase * 0.5) * motion.AmplitudeX,
                    -Math.Abs(Math.Sin(phase * 0.5)) * motion.AmplitudeY,
                    0,
                    1.0),
                "float" => (
                    Math.Sin(phase * 0.5) * (motion.AmplitudeX != 0 ? motion.AmplitudeX : 6.0),
                    Math.Sin(phase) * motion.AmplitudeY * 0.5,
                    Math.Sin(phase * 0.5) * motion.RotationDeg * 0.4,
                    1.0),
                "sway" => (
                    Math.Sin(phase * 0.5) * motion.AmplitudeX,
                    0,
                    Math.Sin(phase * 0.5) * motion.RotationDeg,
                    1.0),
                "toss" => EvaluateToss(motion, elapsedSec, speed),
                "tilt" => (
                    0,
                    Math.Sin(phase * 0.35) * Math.Min(4.0, motion.AmplitudeY * 0.25),
                    Math.Sin(phase * 0.35) * motion.RotationDeg,
                    1.0),
                "pulse" => (
                    0,
                    0,
                    0,
                    1.0 + Math.Sin(phase * 0.5) * scaleAmt),
                "orbit" => (
                    Math.Cos(phase * 0.5) * (motion.AmplitudeX != 0 ? motion.AmplitudeX : motion.AmplitudeY),
                    Math.Sin(phase * 0.5) * motion.AmplitudeY,
                    Math.Sin(phase * 0.5) * motion.RotationDeg,
                    1.0),
                "spin" => (
                    0,
                    0,
                    ((elapsedSec * speed * (motion.RotationDeg < 0 ? -180.0 : 180.0)) % 360.0),
                    1.0),
                "shake" => (
                    Math.Sin(phase * 4.0) * (motion.AmplitudeX != 0 ? motion.AmplitudeX : 3.5),
                    Math.Cos(phase * 5.0) * Math.Min(3.0, motion.AmplitudeY * 0.25),
                    Math.Sin(phase * 4.5) * Math.Min(6.0, motion.RotationDeg * 0.5),
                    1.0),
                "bounce" => EvaluateBounce(motion, elapsedSec, speed, scaleAmt),
                "slide" => (
                    Math.Sin(phase * 0.5) * (motion.AmplitudeX != 0 ? motion.AmplitudeX : 14.0),
                    0,
                    0,
                    1.0),
                "wave" => EvaluateWave(motion, elapsedSec, speed),
                "nod" => EvaluateNod(motion, elapsedSec, speed),
                _ => (0, 0, 0, 1.0)
            };
        }

        private static (double Tx, double Ty, double AngleDeg, double Scale) EvaluateBounce(
            PaperDollAnimationMotion motion,
            double elapsedSec,
            double speed,
            double scaleAmt)
        {
            double cyclePeriod = Math.Max(0.4, 1.2 / speed);
            double u = (elapsedSec % cyclePeriod) / cyclePeriod;
            double lift = Math.Sin(u * Math.PI);
            double ty = -lift * lift * motion.AmplitudeY;
            double squash = u < 0.15 || u > 0.85 ? 1.0 - scaleAmt : 1.0 + scaleAmt * 0.5 * lift;
            return (0, ty, 0, squash);
        }

        private static (double Tx, double Ty, double AngleDeg, double Scale) EvaluateWave(
            PaperDollAnimationMotion motion,
            double elapsedSec,
            double speed)
        {
            // Friendly double-wave with a brief resting beat
            double cyclePeriod = Math.Max(1.0, 2.4 / speed);
            double u = (elapsedSec % cyclePeriod) / cyclePeriod;
            double envelope = u < 0.72 ? Math.Sin((u / 0.72) * Math.PI) : 0.0;
            double angle = Math.Sin(u * Math.PI * 6.0) * motion.RotationDeg * envelope;
            double tx = Math.Sin(u * Math.PI * 6.0) * motion.AmplitudeX * envelope;
            return (tx, 0, angle, 1.0);
        }

        private static (double Tx, double Ty, double AngleDeg, double Scale) EvaluateNod(
            PaperDollAnimationMotion motion,
            double elapsedSec,
            double speed)
        {
            // Rhythmic beat-nod (quick dip down, smooth return)
            double cyclePeriod = Math.Max(0.35, 0.9 / speed);
            double u = (elapsedSec % cyclePeriod) / cyclePeriod;
            double dip = Math.Pow(Math.Sin(u * Math.PI), 3.0);
            double ty = dip * Math.Min(10.0, Math.Max(3.0, motion.AmplitudeY * 0.5));
            double angle = dip * motion.RotationDeg;
            return (0, ty, angle, 1.0);
        }

        private static (double Tx, double Ty, double AngleDeg, double Scale) EvaluateToss(
            PaperDollAnimationMotion motion,
            double elapsedSec,
            double speed)
        {
            // Parabolic arc: u in [0, 1), peak at u = 0.5
            double cyclePeriod = Math.Max(0.45, 1.6 / speed);
            double u = (elapsedSec % cyclePeriod) / cyclePeriod;
            double arc = 4.0 * u * (1.0 - u); // 0 -> 1 -> 0
            double ty = -arc * motion.AmplitudeY;
            double tx = Math.Sin(u * Math.PI) * motion.AmplitudeX;
            double angle = (u * 360.0) * (motion.RotationDeg / 360.0);
            return (tx, ty, angle, 1.0);
        }
    }
}
