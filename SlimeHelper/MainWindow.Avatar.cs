using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SlimeHelper
{
    public partial class MainWindow
    {

        private void RoamingMenuItem_Click(object sender, RoutedEventArgs e)
        {
            _allowDesktopRoaming = RoamingMenuItem.IsChecked;
            var settings = LoadFullSettings();
            settings.AllowDesktopRoaming = _allowDesktopRoaming;
            SaveFullSettings(settings);

            string msg = _allowDesktopRoaming
                ? "Desktop roaming enabled! I might hop around when I'm bored."
                : "Desktop roaming disabled. I'll stay right where you put me!";
            ShowTempMessage(msg, "CUTE", 3);
        }

        private void SleepMenuItem_Click(object sender, RoutedEventArgs e)
        {
            _isAsleep = !_isAsleep;

            if (_isAsleep)
            {
                SleepMenuItem.Header = "Wake Up";
                if (SleepMenuItem.Icon is TextBlock sleepIcon) sleepIcon.Text = "☀️";
                ShowSlimeReaction("SLEEP", "Zzz... Goodnight...");
            }
            else
            {
                SleepMenuItem.Header = "Put to Sleep";
                if (SleepMenuItem.Icon is TextBlock sleepIcon) sleepIcon.Text = "🌙";
                ShowSlimeReaction("IDLE", "I'm awake again!");
            }
        }


        //animation

        // TODO [Eye Tracking PNG Layer Split Specification]:
        // Currently, all sprite frames in Images/<Skin>/<State>/*.png are flat single-layer PNGs
        // with the eyes baked directly into the body/character bitmap.
        // To enable true pupil/iris mouse-tracking in the future, split the IDLE (and optionally other) sprites
        // into 3 transparent PNG layers exported at the exact same pixel dimensions (e.g. 1024x1024):
        //   1. <frame>_base.png    - Body, face, mouth, and empty eye sockets / sclera base (NO pupils/irises).
        //   2. <frame>_eyes.png    - ONLY the pupils/irises and eye specular highlights on a transparent canvas.
        //                            In WPF, this Image layer will be placed between base and overlay and shifted
        //                            by ±4..8 px along X/Y toward the cursor position read via GetCursorPos.
        //   3. <frame>_overlay.png - Eyelashes, upper eyelids, eyebrows, blush, and hair bangs that sit in front
        //                            of the eyes so the moving pupils clip naturally under the eyelids/hair.
        // Recommended folder structure per skin: Images/<Skin>/IDLE/Layers/01_base.png, 01_eyes.png, 01_overlay.png.

        private void StartMotionLoop()
        {
            _motionTimer?.Stop();
            _motionTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16) // ~60 fps
            };
            _motionTimer.Tick += (s, e) => UpdateMotion();
            _motionTimer.Start();
        }

        private double _lastMotionSeconds;

        private void UpdateMotion()
        {
            double t = _motionClock.Elapsed.TotalSeconds;
            double dt = _lastMotionSeconds > 0
                ? Math.Clamp(t - _lastMotionSeconds, 0.004, 0.05)
                : 0.016;
            _lastMotionSeconds = t;

            var now = DateTime.Now;
            bool sleeping = _isAsleep || _isAfkSleeping;
            bool externalActive = _externalAvatarController != null && _externalAvatarController.IsActive;

            // Adaptive tick rate: 30 FPS while peacefully asleep, 60 FPS when awake or animating
            if (_motionTimer != null)
            {
                bool canThrottle = sleeping && !_isDraggingWindow && _jumpOffsetY == 0 && _activeParticles.Count == 0 && !externalActive;
                int desiredMs = canThrottle ? 33 : 16;
                if ((int)_motionTimer.Interval.TotalMilliseconds != desiredMs)
                {
                    _motionTimer.Interval = TimeSpan.FromMilliseconds(desiredMs);
                }
            }

            // Periodic floating Zzz particles while sleeping
            if ((sleeping || _currentPlayingState == "SLEEP") && now >= _nextSleepZzzAt)
            {
                SpawnEmoteBurst("💤", 1, spin: false, isSlowFloat: true);
                _nextSleepZzzAt = now.AddSeconds(2.2);
            }

            // When WebView2 Live2D/VRM is active, skip unused 2D/Paper-Doll WPF transform math
            if (externalActive)
            {
                UpdateExternalAvatarMotion(t);
                UpdateEmoteParticles(dt);
                return;
            }

            // Continuous breathing – runs across all states, scaled by Phase 5 Mood/Energy multiplier
            double breathFreq = 1.6 * _currentBreathingMultiplier;
            double breathScale = 1.0 + Math.Sin(t * breathFreq) * 0.015;
            double breathY = Math.Sin(t * breathFreq) * 1.5;

            // Impact pulse: damped spring bouncing back toward 0
            const double stiffness = 220.0, damping = 18.0;
            double force = -stiffness * _impactOffset - damping * _impactVelocity;
            _impactVelocity += force * dt;
            _impactOffset += _impactVelocity * dt;

            // Secondary sway & drag pendulum physics (SkewTransform keeps feet anchored on ground)
            const double skewStiffness = 140.0, skewDamping = 12.5;
            double skewForce = -skewStiffness * _skewOffset - skewDamping * _skewVelocity;
            _skewVelocity += skewForce * dt;
            _skewOffset += _skewVelocity * dt;
            _skewOffset = Math.Clamp(_skewOffset, -7.5, 7.5);

            double organicIdleSway = sleeping
                ? Math.Sin(t * 0.45) * 0.25
                : Math.Sin(t * 0.75) * 0.45;

            // Gravity drop & bounce physics after drag release
            if (_jumpOffsetY < 0 || Math.Abs(_jumpVelocityY) > 0.5)
            {
                const double gravity = 520.0;
                _jumpVelocityY += gravity * dt;
                _jumpOffsetY += _jumpVelocityY * dt;

                if (_jumpOffsetY >= 0)
                {
                    _jumpOffsetY = 0;
                    if (_jumpVelocityY > 45.0)
                    {
                        // Landing impact squash + small bounce
                        TriggerImpact(Math.Min(2.2, _jumpVelocityY / 95.0));
                        _jumpVelocityY = -_jumpVelocityY * 0.28;
                    }
                    else
                    {
                        _jumpVelocityY = 0;
                    }
                }
            }

            // Talking bounce when Slime is speaking (no typewriter text)
            double talkBob = 0;
            if (now < _talkingUntil && !sleeping)
            {
                talkBob = Math.Abs(Math.Sin(t * 15.0));
            }

            // Occasional idle flavor tilt (only in IDLE, no new art required)
            if (now >= _nextIdleFlavorAt && !isInteracting && _currentPlayingState == "IDLE")
            {
                _ = PlayIdleFlavor();
                _nextIdleFlavorAt = now.AddSeconds(rng.Next(20, 45));
            }

            // Autonomous desktop roaming hops when idle and enabled (skip while doing a phone/slime-throw act)
            if (_allowDesktopRoaming && !_isRoamingHopActive && !_isDraggingWindow &&
                !isInteracting && !sleeping && _currentPlayingState == "IDLE" &&
                _idleActMode == 0 && now >= _nextRoamingHopAt)
            {
                _nextRoamingHopAt = now.AddSeconds(rng.Next(35, 70));
                _ = PerformRoamingHopAsync();
            }

            double finalScaleX = breathScale - _impactOffset * 0.4 - talkBob * 0.018;
            double finalScaleY = breathScale + _impactOffset * 0.6 + talkBob * 0.032;
            double finalY = breathY + _jumpOffsetY - talkBob * 3.0;

            double dragLagX = _skewOffset * 1.15;

            SlimeScale.ScaleX = finalScaleX;
            SlimeScale.ScaleY = finalScaleY;
            SlimeSkew.AngleX = organicIdleSway + _skewOffset;
            SlimeTranslate.Y = finalY;
            SlimeTranslate.X = _flavorX + dragLagX;
            SlimeRotate.Angle = _flavorAngle * 0.4;

            // Dynamic Ground Shadow reacts to height and squash
            if (SlimeShadow != null && ShadowScale != null && ShadowTranslate != null)
            {
                double heightLift = Math.Max(0.0, -finalY);
                double shadowWidthFactor = Math.Clamp(finalScaleX - heightLift * 0.012, 0.55, 1.35);
                ShadowScale.ScaleX = shadowWidthFactor;
                ShadowScale.ScaleY = Math.Clamp(1.0 - heightLift * 0.01, 0.6, 1.2);
                ShadowTranslate.X = _flavorX + dragLagX;
                SlimeShadow.Opacity = Math.Clamp(0.85 - heightLift * 0.018, 0.25, 0.9);
            }

            UpdatePaperDollMotion(t, dt);
            UpdateEmoteParticles(dt);
        }

        private const int AvatarDecodePixelWidth = 320; // 2x retina crispness for 150px display width, ~75% less RAM

        private static bool ShouldDownscalePng(string path)
        {
            try
            {
                // Read 24-byte PNG signature + IHDR chunk to get natural width without decoding the full image
                Span<byte> header = stackalloc byte[24];
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Read(header) < 24) return false;
                if (header[0] != 0x89 || header[1] != 0x50 || header[2] != 0x4E || header[3] != 0x47) return false;
                int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
                return width > AvatarDecodePixelWidth;
            }
            catch
            {
                return false;
            }
        }

        private static BitmapImage? LoadFrozenBitmap(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                if (ShouldDownscalePng(path))
                {
                    bitmap.DecodePixelWidth = AvatarDecodePixelWidth;
                }
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private static PaperDollProfile? LoadPaperDollLayers(string stateDir)
        {
            var paths = PaperDollResolver.ResolveLayers(stateDir);
            if (paths == null) return null;

            var baseImg = LoadFrozenBitmap(paths.Base);
            if (baseImg == null) return null;

            BitmapImage? LoadOptional(string? path) => path != null ? LoadFrozenBitmap(path) : null;

            return new PaperDollProfile
            {
                Base = baseImg,
                BackHair = LoadOptional(paths.BackHair),
                BaseLegs = LoadOptional(paths.BaseLegs),
                BaseChest = LoadOptional(paths.BaseChest),
                Head = LoadOptional(paths.Head),
                ArmLeft = LoadOptional(paths.ArmLeft),
                ArmLeftPhone = LoadOptional(paths.ArmLeftPhone),
                ArmRight = LoadOptional(paths.ArmRight),
                ArmRightThrowBackground = LoadOptional(paths.ArmRightThrowBackground),
                ArmRightThrow = LoadOptional(paths.ArmRightThrow),
                HandRightThrow = LoadOptional(paths.HandRightThrow),
                SlimeRightThrow = LoadOptional(paths.SlimeRightThrow),
                EyeWhite = LoadOptional(paths.EyeWhite),
                Eyes = LoadOptional(paths.Eyes),
                EyesBlink = LoadOptional(paths.EyesBlink),
                Nose = LoadOptional(paths.Nose),
                MouthClosed = LoadOptional(paths.MouthClosed),
                MouthOpen = LoadOptional(paths.MouthOpen),
                MouthSmile = LoadOptional(paths.MouthSmile),
                Eyebrows = LoadOptional(paths.Eyebrows),
                HairLeft = LoadOptional(paths.HairLeft),
                HairMid = LoadOptional(paths.HairMid),
                HairRight = LoadOptional(paths.HairRight),
                Overlay = LoadOptional(paths.Overlay),
                OverlayFrames = paths.OverlayFrames.Select(LoadFrozenBitmap).OfType<BitmapImage>().ToList(),
                MotionGroups = paths.MotionGroups
                    .Select(g => g.Select(LoadFrozenBitmap).OfType<BitmapImage>().ToList())
                    .Where(g => g.Count > 0)
                    .ToList(),
                CustomAnimations = paths.CustomAnimations
                    .Select(spec => new LoadedCustomAnimation
                    {
                        Spec = spec,
                        StaticLayers = spec.StaticLayers.Select(LoadFrozenBitmap).OfType<BitmapImage>().ToList(),
                        Frames = spec.Frames.Select(LoadFrozenBitmap).OfType<BitmapImage>().ToList()
                    })
                    .Where(a => a.Frames.Count > 0 || a.StaticLayers.Count > 0)
                    .ToList()
            };
        }

        private void ActivatePaperDoll(PaperDollProfile pd)
        {
            _activePaperDoll = pd;
            _isPaperDollBlinking = false;
            _lastMouthMode = -1;
            _lastOverlayFrameIdx = -1;
            Array.Fill(_lastMotionFrameIdx, -1);
            _eyeOffsetX = 0;
            _eyeOffsetY = 0;
            _headAngle = 0;
            _headOffsetX = 0;
            _headOffsetY = 0;
            _eyebrowOffsetY = 0;
            _idleActMode = 0;
            _nextIdleActAt = DateTime.Now.AddSeconds(rng.Next(5, 10));
            if (PdEyesTranslate != null)
            {
                PdEyesTranslate.X = 0;
                PdEyesTranslate.Y = 0;
            }
            if (PdHeadRotate != null) PdHeadRotate.Angle = 0;
            if (PdHeadTranslate != null) { PdHeadTranslate.X = 0; PdHeadTranslate.Y = 0; }
            if (PdEyebrowsTranslate != null) { PdEyebrowsTranslate.X = 0; PdEyebrowsTranslate.Y = 0; }
            if (PdMouthScale != null) { PdMouthScale.ScaleX = 1; PdMouthScale.ScaleY = 1; }

            if (SlimeImageBack != null)
            {
                SlimeImageBack.BeginAnimation(OpacityProperty, null);
                SlimeImageBack.Opacity = 0;
                SlimeImageBack.Source = null;
                SlimeImageBack.Visibility = Visibility.Collapsed;
            }
            SlimeImage.BeginAnimation(OpacityProperty, null);
            SlimeImage.Source = null;
            SlimeImage.Visibility = Visibility.Collapsed;

            if (PaperDollHost == null) return;
            if (PdBackHairImage != null) PdBackHairImage.Source = pd.BackHair;
            if (PdArmLeftImage != null)
            {
                PdArmLeftImage.Source = pd.ArmLeft;
                PdArmLeftImage.Visibility = pd.ArmLeft != null ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PdArmLeftPhoneImage != null)
            {
                PdArmLeftPhoneImage.Source = pd.ArmLeftPhone;
                PdArmLeftPhoneImage.Visibility = Visibility.Collapsed;
            }
            PdBaseImage.Source = pd.Base;
            if (PdBaseLegsImage != null) PdBaseLegsImage.Source = pd.BaseLegs;
            if (PdBaseChestImage != null) PdBaseChestImage.Source = pd.BaseChest;
            if (PdArmRightImage != null)
            {
                PdArmRightImage.Source = pd.ArmRight;
                PdArmRightImage.Visibility = pd.ArmRight != null ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PdArmRightThrowBackgroundImage != null)
            {
                PdArmRightThrowBackgroundImage.Source = pd.ArmRightThrowBackground;
                PdArmRightThrowBackgroundImage.Visibility = Visibility.Collapsed;
            }
            if (PdSlimeThrowImage != null)
            {
                PdSlimeThrowImage.Source = pd.SlimeRightThrow;
                PdSlimeThrowImage.Visibility = Visibility.Collapsed;
            }
            if (PdArmRightThrowImage != null)
            {
                PdArmRightThrowImage.Source = pd.ArmRightThrow;
                PdArmRightThrowImage.Visibility = Visibility.Collapsed;
            }
            if (PdHandRightThrowImage != null)
            {
                PdHandRightThrowImage.Source = pd.HandRightThrow;
                PdHandRightThrowImage.Visibility = Visibility.Collapsed;
            }
            if (PdHeadImage != null) PdHeadImage.Source = pd.Head;
            PdEyeWhiteImage.Source = pd.EyeWhite;
            PdEyesImage.Source = pd.Eyes;
            PdNoseImage.Source = pd.Nose;
            PdMouthImage.Source = pd.MouthSmile ?? pd.MouthClosed ?? pd.MouthOpen;
            PdBlinkImage.Source = pd.EyesBlink;
            PdBlinkImage.Visibility = Visibility.Collapsed;
            PdEyeWhiteImage.Visibility = Visibility.Visible;
            PdEyesImage.Visibility = Visibility.Visible;
            PdEyebrowsImage.Source = pd.Eyebrows;
            PdHairLeftImage.Source = pd.HairLeft;
            PdHairMidImage.Source = pd.HairMid;
            PdHairRightImage.Source = pd.HairRight;
            PdOverlayImage.Source = pd.Overlay;
            if (PdEffectImage != null)
            {
                PdEffectImage.Source = pd.OverlayFrames.Count > 0 ? pd.OverlayFrames[0] : null;
            }
            if (PdMotion1Image != null) PdMotion1Image.Source = pd.MotionGroups.Count > 0 ? pd.MotionGroups[0][0] : null;
            if (PdMotion2Image != null) PdMotion2Image.Source = pd.MotionGroups.Count > 1 ? pd.MotionGroups[1][0] : null;
            if (PdMotion3Image != null) PdMotion3Image.Source = pd.MotionGroups.Count > 2 ? pd.MotionGroups[2][0] : null;
            _activeCustomAnim = null;
            _lastCustomAnimName = null;
            _lastCustomAnimFrameIdx = -1;
            _customAnimStaticLoaded = false;
            if (PdCustomAnimStaticHost != null)
            {
                PdCustomAnimStaticHost.Children.Clear();
                PdCustomAnimStaticHost.Visibility = Visibility.Collapsed;
            }
            if (PdCustomAnimImage != null)
            {
                PdCustomAnimImage.Source = null;
                PdCustomAnimImage.Visibility = Visibility.Collapsed;
            }

            PaperDollHost.Visibility = Visibility.Visible;
            TriggerImpact(0.55);
        }

        private void DeactivatePaperDoll()
        {
            if (_activePaperDoll == null) return;
            _activePaperDoll = null;
            _isPaperDollBlinking = false;
            _lastMouthMode = -1;

            if (PaperDollHost != null) PaperDollHost.Visibility = Visibility.Collapsed;
            if (SlimeImageBack != null) SlimeImageBack.Visibility = Visibility.Visible;
            SlimeImage.Visibility = Visibility.Visible;
        }

        private void SetPaperDollBlink(bool blinking)
        {
            if (_activePaperDoll == null || _activePaperDoll.EyesBlink == null || PaperDollHost == null) return;
            _isPaperDollBlinking = blinking;
            PdBlinkImage.Visibility = blinking ? Visibility.Visible : Visibility.Collapsed;
            PdEyeWhiteImage.Visibility = blinking ? Visibility.Collapsed : Visibility.Visible;
            PdEyesImage.Visibility = blinking ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdatePaperDollMotion(double t, double dt)
        {
            if (_activePaperDoll == null || PaperDollHost == null || PaperDollHost.Visibility != Visibility.Visible) return;

            bool isIdleAwake = _currentPlayingState == "IDLE" && !_isAsleep && !_isAfkSleeping;
            bool voiceSpeaking = VoiceService.IsSpeaking;
            bool isTalking = (voiceSpeaking || DateTime.Now < _talkingUntil) && _currentPlayingState != "SLEEP" && !_isAsleep && !_isAfkSleeping;
            bool isModularRig = _activePaperDoll.Head != null || _activePaperDoll.BaseChest != null;

            // 1. Proximity-only Cursor Eye-Tracking (~320px radius around Slime) + 2.5D Head Parallax
            double targetEyeX = 0;
            double targetEyeY = 0;
            double targetHeadAngle = 0;
            double targetHeadX = 0;
            double targetHeadY = 0;
            bool cursorNearSlime = false;
            bool cursorVeryCloseToSlime = false;

            if (isIdleAwake && !_isPaperDollBlinking && GetCursorPos(out var cursorPt))
            {
                try
                {
                    var source = PresentationSource.FromVisual(this);
                    double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                    double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                    double eyeScreenX = (Left + Width * 0.52) * dpiX;
                    double eyeScreenY = (Top + Height * 0.42) * dpiY;

                    double dx = cursorPt.X - eyeScreenX;
                    double dy = cursorPt.Y - eyeScreenY;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    double proximityRadius = 320.0 * dpiX;
                    double interruptRadius = 145.0 * dpiX;

                    if (dist <= interruptRadius)
                    {
                        cursorVeryCloseToSlime = true;
                    }

                    if (dist <= proximityRadius && dist > 10.0)
                    {
                        cursorNearSlime = true;
                        double falloff = Math.Clamp(1.0 - (dist / proximityRadius) * 0.35, 0.35, 1.0);
                        double normX = Math.Clamp(dx / (220.0 * dpiX), -1.0, 1.0) * falloff;
                        double normY = Math.Clamp(dy / (220.0 * dpiY), -1.0, 1.0) * falloff;
                        targetEyeX = normX * 2.4;
                        targetEyeY = normY * 1.7;
                        if (isModularRig)
                        {
                            targetHeadAngle = normX * 3.4;
                            targetHeadX = normX * 1.6;
                            targetHeadY = normY * 1.1;
                        }
                    }
                }
                catch { }
            }

            // 1b. Autonomous IDLE Mini-Acts (Phone check & Slime-Throw!)
            // Start only when cursor is away, but only cancel an ongoing act if the user interacts/talks or brings the cursor very close.
            bool canStartIdleAct = isIdleAwake && !isInteracting && !isTalking && !cursorNearSlime && !_isDraggingWindow && !_isRoamingHopActive;
            bool canKeepIdleAct = isIdleAwake && !isInteracting && !isTalking && !cursorVeryCloseToSlime && !_isDraggingWindow && !_isRoamingHopActive;
            bool hasPhone = _activePaperDoll.ArmLeftPhone != null;
            bool hasThrow = _activePaperDoll.SlimeRightThrow != null && _activePaperDoll.ArmRightThrow != null;
            bool hasCustomAnims = _activePaperDoll.CustomAnimations.Count > 0;

            if (!canKeepIdleAct && _idleActMode != 0)
            {
                // User approached closely or started talking: stop idle act and perk up!
                _idleActMode = 0;
                _activeCustomAnim = null;
                _lastCustomAnimFrameIdx = -1;
                _customAnimStaticLoaded = false;
                _nextIdleActAt = DateTime.Now.AddSeconds(rng.Next(8, 15));
            }
            else if (canStartIdleAct && _idleActMode == 0 && (hasPhone || hasThrow || hasCustomAnims) && DateTime.Now >= _nextIdleActAt)
            {
                var availableModes = new List<int>();
                if (hasPhone) availableModes.Add(1);
                if (hasThrow) availableModes.Add(2);
                if (hasCustomAnims) availableModes.Add(3);

                if (availableModes.Count > 1 && availableModes.Contains(_lastIdleActMode))
                {
                    availableModes.Remove(_lastIdleActMode);
                }
                _idleActMode = availableModes[rng.Next(availableModes.Count)];
                _lastIdleActMode = _idleActMode;
                _idleActStartClock = t;

                if (_idleActMode == 3 && hasCustomAnims)
                {
                    var pool = _activePaperDoll.CustomAnimations;
                    var candidates = pool.Count > 1 && !string.IsNullOrEmpty(_lastCustomAnimName)
                        ? pool.Where(a => !string.Equals(a.Spec.Name, _lastCustomAnimName, StringComparison.OrdinalIgnoreCase)).ToList()
                        : pool;
                    _activeCustomAnim = candidates[rng.Next(candidates.Count)];
                    _lastCustomAnimName = _activeCustomAnim.Spec.Name;
                    _lastCustomAnimFrameIdx = -1;
                    _customAnimStaticLoaded = false;
                    _idleActEndsAt = DateTime.Now.AddSeconds(_activeCustomAnim.Spec.DurationSec);
                }
                else
                {
                    _activeCustomAnim = null;
                    _idleActEndsAt = DateTime.Now.AddSeconds(_idleActMode == 1 ? rng.Next(8, 16) : rng.Next(6, 10));
                }
            }
            else if (_idleActMode != 0 && DateTime.Now >= _idleActEndsAt)
            {
                _idleActMode = 0;
                _activeCustomAnim = null;
                _lastCustomAnimFrameIdx = -1;
                _customAnimStaticLoaded = false;
                _nextIdleActAt = DateTime.Now.AddSeconds(rng.Next(8, 15));
            }

            // Apply custom folder-based IDLE animation (IDLE/Layers/Animations/<name>/) + declarative motion script
            bool showCustomAnim = _idleActMode == 3 && _activeCustomAnim != null &&
                                  (_activeCustomAnim.Frames.Count > 0 || _activeCustomAnim.StaticLayers.Count > 0);
            if (PdCustomAnimStaticHost != null)
            {
                if (showCustomAnim && _activeCustomAnim!.StaticLayers.Count > 0)
                {
                    if (!_customAnimStaticLoaded)
                    {
                        _customAnimStaticLoaded = true;
                        PdCustomAnimStaticHost.Children.Clear();
                        foreach (var bmp in _activeCustomAnim.StaticLayers)
                        {
                            PdCustomAnimStaticHost.Children.Add(new Image
                            {
                                Source = bmp,
                                Stretch = Stretch.Uniform,
                                IsHitTestVisible = false
                            });
                        }
                    }
                    PdCustomAnimStaticHost.Visibility = Visibility.Visible;
                }
                else
                {
                    _customAnimStaticLoaded = false;
                    if (PdCustomAnimStaticHost.Visibility == Visibility.Visible)
                    {
                        PdCustomAnimStaticHost.Visibility = Visibility.Collapsed;
                        PdCustomAnimStaticHost.Children.Clear();
                    }
                }
            }

            if (PdCustomAnimImage != null)
            {
                if (showCustomAnim && _activeCustomAnim!.Frames.Count > 0)
                {
                    var spec = _activeCustomAnim.Spec;
                    var frames = _activeCustomAnim.Frames;
                    double elapsed = Math.Max(0, t - _idleActStartClock);

                    int frameIdx;
                    if (frames.Count == 1)
                    {
                        frameIdx = 0;
                    }
                    else if (spec.PingPong)
                    {
                        int span = (frames.Count - 1) * 2;
                        int step = (int)Math.Floor(elapsed * spec.Fps) % span;
                        frameIdx = step < frames.Count ? step : span - step;
                    }
                    else
                    {
                        frameIdx = (int)Math.Floor(elapsed * spec.Fps) % frames.Count;
                    }

                    if (frameIdx != _lastCustomAnimFrameIdx)
                    {
                        _lastCustomAnimFrameIdx = frameIdx;
                        PdCustomAnimImage.Source = frames[frameIdx];
                    }

                    var (tx, ty, angle, scale) = PaperDollResolver.EvaluateMotion(spec.Motion, elapsed);
                    if (PdCustomAnimScale != null) { PdCustomAnimScale.ScaleX = scale; PdCustomAnimScale.ScaleY = scale; }
                    if (PdCustomAnimRotate != null) PdCustomAnimRotate.Angle = angle;
                    if (PdCustomAnimTranslate != null) { PdCustomAnimTranslate.X = tx; PdCustomAnimTranslate.Y = ty; }
                    PdCustomAnimImage.Visibility = Visibility.Visible;
                }
                else
                {
                    PdCustomAnimImage.Visibility = Visibility.Collapsed;
                }
            }

            bool hideLeftArmForCustom = showCustomAnim && _activeCustomAnim!.Spec.HideLayers.Contains("arm-left");
            bool hideRightArmForCustom = showCustomAnim && _activeCustomAnim!.Spec.HideLayers.Contains("arm-right");

            // Apply left arm / phone visibility & motion
            if (PdArmLeftImage != null && PdArmLeftPhoneImage != null)
            {
                bool showPhone = _idleActMode == 1 && hasPhone;
                PdArmLeftPhoneImage.Visibility = showPhone ? Visibility.Visible : Visibility.Collapsed;
                PdArmLeftImage.Visibility = (!showPhone && !hideLeftArmForCustom && _activePaperDoll.ArmLeft != null) ? Visibility.Visible : Visibility.Collapsed;

                if (showPhone)
                {
                    if (PdArmLeftPhoneTranslate != null)
                    {
                        PdArmLeftPhoneTranslate.Y = Math.Sin((t - _idleActStartClock) * 2.2) * 1.2;
                        PdArmLeftPhoneTranslate.X = Math.Sin((t - _idleActStartClock) * 1.3) * 0.6;
                    }
                    // Look slightly down & left toward the phone
                    targetEyeX = -1.1;
                    targetEyeY = 1.4;
                    targetHeadAngle = -2.8;
                    targetHeadY = 1.2;
                }
                else if (PdArmLeftRotate != null)
                {
                    PdArmLeftRotate.Angle = Math.Sin(t * 1.5) * 1.8 - _skewOffset * 0.35;
                }
            }

            // Apply right arm / slime-throw visibility & real gravity parabola toss!
            if (PdArmRightImage != null && PdSlimeThrowImage != null && PdArmRightThrowImage != null && PdHandRightThrowImage != null)
            {
                bool showThrow = _idleActMode == 2 && hasThrow;
                if (PdArmRightThrowBackgroundImage != null)
                {
                    PdArmRightThrowBackgroundImage.Visibility = (showThrow && _activePaperDoll.ArmRightThrowBackground != null) ? Visibility.Visible : Visibility.Collapsed;
                }
                PdSlimeThrowImage.Visibility = showThrow ? Visibility.Visible : Visibility.Collapsed;
                PdArmRightThrowImage.Visibility = showThrow ? Visibility.Visible : Visibility.Collapsed;
                PdHandRightThrowImage.Visibility = (showThrow && _activePaperDoll.HandRightThrow != null) ? Visibility.Visible : Visibility.Collapsed;
                PdArmRightImage.Visibility = (!showThrow && !hideRightArmForCustom && _activePaperDoll.ArmRight != null) ? Visibility.Visible : Visibility.Collapsed;

                if (showThrow)
                {
                    double elapsed = Math.Max(0.0, t - _idleActStartClock);
                    const double tossCycle = 0.95; // seconds per toss & catch
                    double phase = (elapsed % tossCycle) / tossCycle; // 0..1

                    double slimeY = 0;
                    double slimeScaleX = 1.0;
                    double slimeScaleY = 1.0;
                    double handRecoilY = 0;
                    double armRecoilAngle = 0;

                    if (phase < 0.72)
                    {
                        // Parabolic flight up and back down into hand
                        double p = phase / 0.72;
                        slimeY = -4.0 * 32.0 * p * (1.0 - p);
                        double stretch = Math.Abs(1.0 - 2.0 * p) * 0.10;
                        slimeScaleX = 1.0 - stretch * 0.6;
                        slimeScaleY = 1.0 + stretch;
                        // Brief upward flick at launch
                        if (p < 0.18)
                        {
                            handRecoilY = -Math.Sin((p / 0.18) * Math.PI) * 3.5;
                            armRecoilAngle = -Math.Sin((p / 0.18) * Math.PI) * 4.0;
                        }
                    }
                    else
                    {
                        // Catch squash in hand!
                        double c = (phase - 0.72) / 0.28;
                        double squash = Math.Sin(c * Math.PI);
                        slimeScaleX = 1.0 + squash * 0.18;
                        slimeScaleY = 1.0 - squash * 0.16;
                        slimeY = squash * 2.2;
                        handRecoilY = squash * 2.4;
                        armRecoilAngle = squash * 2.5;
                    }

                    if (PdSlimeThrowTranslate != null) PdSlimeThrowTranslate.Y = slimeY;
                    if (PdSlimeThrowScale != null) { PdSlimeThrowScale.ScaleX = slimeScaleX; PdSlimeThrowScale.ScaleY = slimeScaleY; }
                    if (PdHandRightThrowTranslate != null) PdHandRightThrowTranslate.Y = handRecoilY;
                    if (PdArmRightThrowRotate != null) PdArmRightThrowRotate.Angle = armRecoilAngle;

                    // Eyes and head playfully follow the tossed mini-slime!
                    double heightNorm = Math.Clamp(-slimeY / 32.0, 0.0, 1.0);
                    targetEyeX = 1.3;
                    targetEyeY = 0.6 - heightNorm * 2.4;
                    targetHeadAngle = 2.2 - heightNorm * 3.5;
                    targetHeadY = -heightNorm * 1.4;
                }
                else if (PdArmRightRotate != null)
                {
                    PdArmRightRotate.Angle = -Math.Sin(t * 1.5 + 0.4) * 1.8 - _skewOffset * 0.35;
                }
            }

            // 1c. Spontaneous subtle eye saccades when cursor is away and no IDLE act is active
            if (isIdleAwake && !cursorNearSlime && _idleActMode == 0 && !isTalking)
            {
                if (DateTime.Now >= _nextSaccadeAt)
                {
                    _saccadeX = (rng.NextDouble() * 2.0 - 1.0) * 1.4;
                    _saccadeY = (rng.NextDouble() * 2.0 - 1.0) * 0.8;
                    _saccadeEndsAt = DateTime.Now.AddMilliseconds(rng.Next(900, 1800));
                    _nextSaccadeAt = DateTime.Now.AddSeconds(rng.Next(5, 11));
                }
                if (DateTime.Now < _saccadeEndsAt)
                {
                    targetEyeX = _saccadeX;
                    targetEyeY = _saccadeY;
                }
            }

            double lerp = Math.Min(1.0, dt * 10.0);
            double headLerp = Math.Min(1.0, dt * 6.5);
            _eyeOffsetX += (targetEyeX - _eyeOffsetX) * lerp;
            _eyeOffsetY += (targetEyeY - _eyeOffsetY) * lerp;
            _headAngle += (targetHeadAngle - _headAngle) * headLerp;
            _headOffsetX += (targetHeadX - _headOffsetX) * headLerp;
            _headOffsetY += (targetHeadY - _headOffsetY) * headLerp;

            // Expressive eyebrows: lift gently when talking or looking up, lower slightly when grumpy
            double targetBrowY = (isTalking ? -Math.Abs(Math.Sin(t * 6.5)) * 1.1 : 0)
                                 + Math.Min(0, _eyeOffsetY * 0.35)
                                 + (_currentMoodValue < 40 ? 0.8 : 0);
            _eyebrowOffsetY += (targetBrowY - _eyebrowOffsetY) * lerp;

            if (PdEyesTranslate != null)
            {
                PdEyesTranslate.X = _eyeOffsetX;
                PdEyesTranslate.Y = _eyeOffsetY;
            }
            if (PdHeadRotate != null) PdHeadRotate.Angle = _headAngle;
            if (PdHeadTranslate != null)
            {
                PdHeadTranslate.X = _headOffsetX;
                PdHeadTranslate.Y = _headOffsetY;
            }
            if (PdEyebrowsTranslate != null) PdEyebrowsTranslate.Y = _eyebrowOffsetY;

            // Independent chest breathing when modular base-chest layer exists
            if (_activePaperDoll.BaseChest != null && PdBaseChestTranslate != null && PdBaseChestScale != null)
            {
                double chestBreath = Math.Sin(t * 1.6 * _currentBreathingMultiplier);
                PdBaseChestTranslate.Y = chestBreath * 1.2;
                PdBaseChestScale.ScaleY = 1.0 + chestBreath * 0.014;
                PdBaseChestScale.ScaleX = 1.0 + chestBreath * 0.008;
            }

            // 2. Clean frame-swapped lip-sync while talking (never ScaleY-distort full-canvas PNG layers)
            if (PdMouthImage != null)
            {
                if (PdMouthScale != null && PdMouthScale.ScaleY != 1.0)
                {
                    PdMouthScale.ScaleY = 1.0;
                }

                int desiredMode;
                BitmapImage? desiredBmp = null;

                if (isTalking && _activePaperDoll.MouthOpen != null && (_activePaperDoll.MouthClosed != null || _activePaperDoll.MouthSmile != null))
                {
                    if (voiceSpeaking && VoiceService.HasLiveAmplitude)
                    {
                        float amp = VoiceService.CurrentSpeechAmplitude;
                        if (amp > 0.14f)
                        {
                            desiredMode = 1;
                            desiredBmp = _activePaperDoll.MouthOpen;
                        }
                        else if (amp > 0.05f && _activePaperDoll.MouthSmile != null)
                        {
                            desiredMode = 2;
                            desiredBmp = _activePaperDoll.MouthSmile;
                        }
                        else
                        {
                            desiredMode = 0;
                            desiredBmp = _activePaperDoll.MouthClosed ?? _activePaperDoll.MouthSmile;
                        }
                    }
                    else
                    {
                        double syllableWave = Math.Sin(t * 15.0) + 0.45 * Math.Sin(t * 25.0);
                        bool openPhase = syllableWave > 0.05;
                        desiredMode = openPhase ? 1 : 0;
                        desiredBmp = openPhase
                            ? _activePaperDoll.MouthOpen
                            : (_activePaperDoll.MouthClosed ?? _activePaperDoll.MouthSmile);
                    }
                }
                else if (_currentMoodValue >= 55 && _activePaperDoll.MouthSmile != null)
                {
                    desiredMode = 2;
                    desiredBmp = _activePaperDoll.MouthSmile;
                }
                else
                {
                    desiredMode = 0;
                    desiredBmp = _activePaperDoll.MouthClosed ?? _activePaperDoll.MouthSmile ?? _activePaperDoll.MouthOpen;
                }

                if (desiredMode != _lastMouthMode && desiredBmp != null)
                {
                    _lastMouthMode = desiredMode;
                    PdMouthImage.Source = desiredBmp;
                }
            }

            // 3. Secondary hair sway (front strands + delayed backhair pendulum)
            double hairBaseSway = Math.Sin(t * 1.4 - 0.5) * 1.1 + _skewOffset * 0.25 - _headAngle * 0.25;
            if (PdHairLeftRotate != null) PdHairLeftRotate.Angle = hairBaseSway;
            if (PdHairMidRotate != null) PdHairMidRotate.Angle = hairBaseSway * 0.7;
            if (PdHairRightRotate != null) PdHairRightRotate.Angle = hairBaseSway * 1.05;
            if (PdBackHairRotate != null) PdBackHairRotate.Angle = Math.Sin(t * 1.25 - 0.9) * 1.4 + _skewOffset * 0.32 - _headAngle * 0.3;

            // 4. Animated overlay frames (e.g. warning-1/2/3, screen-flicker-1/2/3, heart-1/2/3, drops-1/2)
            if (PdEffectImage != null && _activePaperDoll.OverlayFrames.Count > 1)
            {
                int frameIdx = (int)(t * 5.5) % _activePaperDoll.OverlayFrames.Count;
                if (frameIdx != _lastOverlayFrameIdx)
                {
                    _lastOverlayFrameIdx = frameIdx;
                    PdEffectImage.Source = _activePaperDoll.OverlayFrames[frameIdx];
                }
            }

            // 5. Independent slime-motion drip pairs (slimemotion-1-1/1-2, 2-1/2-2, 3-1/3-2)
            Image?[] motionTargets = [PdMotion1Image, PdMotion2Image, PdMotion3Image];
            for (int g = 0; g < Math.Min(3, _activePaperDoll.MotionGroups.Count); g++)
            {
                var group = _activePaperDoll.MotionGroups[g];
                var targetImg = motionTargets[g];
                if (targetImg == null || group.Count <= 1) continue;

                int idx = (int)((t + g * 0.45) * 1.4) % group.Count;
                if (idx != _lastMotionFrameIdx[g])
                {
                    _lastMotionFrameIdx[g] = idx;
                    targetImg.Source = group[idx];
                }
            }
        }

        private async Task PerformRoamingHopAsync()
        {
            if (_isRoamingHopActive || _isDraggingWindow || _isAsleep || _isAfkSleeping) return;
            _isRoamingHopActive = true;

            try
            {
                var workArea = SystemParameters.WorkArea;
                double minLeft = workArea.Left + 10;
                double maxLeft = Math.Max(minLeft, workArea.Right - Width - 10);

                double step = rng.Next(28, 62) * (rng.Next(0, 2) == 0 ? -1 : 1);
                double targetLeft = Left + step;

                // Reverse direction if near screen edges
                if (targetLeft < minLeft || targetLeft > maxLeft)
                {
                    step = -step;
                    targetLeft = Math.Clamp(Left + step, minLeft, maxLeft);
                }

                double startLeft = Left;
                double actualStep = targetLeft - startLeft;
                if (Math.Abs(actualStep) < 8) return;

                // Anticipation crouch before jump
                TriggerImpact(0.9);
                _skewVelocity += actualStep > 0 ? -25.0 : 25.0;
                await Task.Delay(90);

                const int jumpDurationMs = 380;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < jumpDurationMs && !_isDraggingWindow && !_isAsleep)
                {
                    double p = Math.Min(1.0, sw.ElapsedMilliseconds / (double)jumpDurationMs);
                    double easedX = 1 - Math.Pow(1 - p, 2);
                    Left = startLeft + actualStep * easedX;

                    // Parabolic jump arc
                    _jumpOffsetY = -22.0 * 4.0 * p * (1.0 - p);
                    await Task.Delay(16);
                }

                _jumpOffsetY = 0;
                TriggerImpact(1.35);
            }
            catch { }
            finally
            {
                _jumpOffsetY = 0;
                _isRoamingHopActive = false;
            }
        }

        private void SpawnEmoteBurst(string symbol, int count = 2, bool spin = false, bool isSlowFloat = false)
        {
            if (EmoteCanvas == null) return;

            // Cap active particles to keep rendering lightweight
            while (_activeParticles.Count > 18)
            {
                EmoteCanvas.Children.Remove(_activeParticles[0].Element);
                _activeParticles.RemoveAt(0);
            }

            for (int i = 0; i < count; i++)
            {
                var scale = new ScaleTransform(0.6, 0.6);
                var rotate = new RotateTransform(0);
                var translate = new TranslateTransform(0, 0);
                var transformGroup = new TransformGroup();
                transformGroup.Children.Add(scale);
                transformGroup.Children.Add(rotate);
                transformGroup.Children.Add(translate);

                var tb = new TextBlock
                {
                    Text = symbol,
                    FontSize = isSlowFloat ? 18 : rng.Next(17, 23),
                    IsHitTestVisible = false,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = transformGroup,
                    Opacity = 1.0
                };

                double startX = isSlowFloat
                    ? 115 + rng.Next(-12, 18)
                    : 85 + rng.Next(-35, 45);
                double startY = isSlowFloat
                    ? 35 + rng.Next(-8, 8)
                    : 30 + rng.Next(-15, 25);

                double vx = isSlowFloat
                    ? rng.NextDouble() * 10 - 2
                    : (rng.NextDouble() - 0.5) * 55;
                double vy = isSlowFloat
                    ? -22 - rng.NextDouble() * 8
                    : -45 - rng.NextDouble() * 35;

                translate.X = startX;
                translate.Y = startY;

                EmoteCanvas.Children.Add(tb);
                _activeParticles.Add(new EmoteParticle
                {
                    Element = tb,
                    Translate = translate,
                    Rotate = rotate,
                    Scale = scale,
                    X = startX,
                    Y = startY,
                    Vx = vx,
                    Vy = vy,
                    SpinSpeed = spin ? (rng.Next(0, 2) == 0 ? -240 : 240) : 0,
                    WavePhase = rng.NextDouble() * Math.PI * 2,
                    WaveAmplitude = isSlowFloat ? 12.0 : 5.0,
                    Age = 0,
                    Lifetime = isSlowFloat ? 2.1 : 1.15
                });
            }
        }

        private void UpdateEmoteParticles(double dt)
        {
            if (_activeParticles.Count == 0) return;

            for (int i = _activeParticles.Count - 1; i >= 0; i--)
            {
                var p = _activeParticles[i];
                p.Age += dt;

                if (p.Age >= p.Lifetime)
                {
                    EmoteCanvas.Children.Remove(p.Element);
                    _activeParticles.RemoveAt(i);
                    continue;
                }

                double progress = p.Age / p.Lifetime;
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;

                double waveOffset = Math.Sin(p.WavePhase + p.Age * 4.5) * p.WaveAmplitude;
                p.Translate.X = p.X + waveOffset;
                p.Translate.Y = p.Y;

                if (Math.Abs(p.SpinSpeed) > 0.1)
                {
                    p.Rotate.Angle += p.SpinSpeed * dt;
                }

                double scaleVal = progress < 0.2
                    ? 0.6 + (progress / 0.2) * 0.5
                    : 1.1 - ((progress - 0.2) / 0.8) * 0.25;
                p.Scale.ScaleX = scaleVal;
                p.Scale.ScaleY = scaleVal;

                p.Element.Opacity = progress < 0.65
                    ? 1.0
                    : Math.Max(0.0, 1.0 - (progress - 0.65) / 0.35);
            }
        }

        // Anropas när en ny state faktiskt börjar spelas
        private void TriggerImpact(double strength = 1.0)
        {
            _impactVelocity -= 6.0 * strength;
        }

        private async Task PlayIdleFlavor()
        {
            int variant = rng.Next(0, 2); // 0 = titta åt sidan, 1 = liten lutning tillbaka
            double angle = variant == 0 ? (rng.Next(0, 2) == 0 ? -2 : 2) : 0;
            double x = variant == 0 ? angle * 1.5 : 0;

            await AnimateFlavorTo(angle, x, 400);
            await Task.Delay(900);
            await AnimateFlavorTo(0, 0, 500);
        }

        private async Task AnimateFlavorTo(double angle, double x, int durationMs)
        {
            double startAngle = _flavorAngle, startX = _flavorX;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < durationMs)
            {
                double p = Math.Min(1.0, sw.ElapsedMilliseconds / (double)durationMs);
                double eased = 1 - Math.Pow(1 - p, 3);
                _flavorAngle = startAngle + (angle - startAngle) * eased;
                _flavorX = startX + (x - startX) * eased;
                await Task.Delay(16);
            }
            _flavorAngle = angle;
            _flavorX = x;
        }


    }
}
