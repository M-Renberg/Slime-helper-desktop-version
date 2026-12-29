using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SlimeHelper.Tests
{
    public class VoiceAndAudioTests
    {
        private static byte[] MakeSinePcm16(int sampleRate, int durationMs, double amplitude, double freqHz = 440.0)
        {
            int samples = sampleRate * durationMs / 1000;
            var bytes = new byte[samples * 2];
            for (int i = 0; i < samples; i++)
            {
                short s = (short)(Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * amplitude * 32767.0);
                bytes[i * 2] = (byte)(s & 0xFF);
                bytes[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            return bytes;
        }

        [Fact]
        public void AdaptiveVad_TrimsLeadingAndTrailingSilence_AndTriggersAutoStopAfterSpeech()
        {
            byte[] leadSilence = new byte[16000 * 2 * 400 / 1000]; // 400ms silence
            byte[] speech = MakeSinePcm16(16000, 500, amplitude: 0.35, freqHz: 300);
            byte[] trailSilence = new byte[16000 * 2 * 1500 / 1000]; // 1500ms silence

            var combined = new byte[leadSilence.Length + speech.Length + trailSilence.Length];
            Buffer.BlockCopy(leadSilence, 0, combined, 0, leadSilence.Length);
            Buffer.BlockCopy(speech, 0, combined, leadSilence.Length, speech.Length);
            Buffer.BlockCopy(trailSilence, 0, combined, leadSilence.Length + speech.Length, trailSilence.Length);

            byte[] trimmed = AdaptiveVoiceActivityDetector.TrimSilence(combined, 16000);
            Assert.True(trimmed.Length > speech.Length / 2);
            Assert.True(trimmed.Length < combined.Length);

            // Feed frames through live VAD and confirm auto-stop fires after sustained silence
            var vad = new AdaptiveVoiceActivityDetector(16000, autoStopSilenceMs: 1000);
            bool triggered = false;
            int chunkBytes = 1600; // 50ms
            for (int offset = 0; offset + chunkBytes <= combined.Length; offset += chunkBytes)
            {
                if (vad.ProcessPcm16Frame(combined.AsSpan(offset, chunkBytes)))
                {
                    triggered = true;
                    break;
                }
            }
            Assert.True(vad.SpeechDetected);
            Assert.True(triggered);
        }

        [Fact]
        public void WavAudioHelper_RoundTripsPcm16Cleanly()
        {
            byte[] pcm = MakeSinePcm16(24000, 120, 0.25);
            byte[] wav = WavAudioHelper.WrapPcm16AsWav(pcm, sampleRate: 24000, channels: 1, bitsPerSample: 16);

            bool ok = WavAudioHelper.TryExtractPcmFromWav(wav, out byte[] extracted, out int rate, out short ch, out short bits);

            Assert.True(ok);
            Assert.Equal(24000, rate);
            Assert.Equal(1, ch);
            Assert.Equal(16, bits);
            Assert.Equal(pcm, extracted);
        }

        [Fact]
        public void TtsSentenceChunker_SanitizesMarkdownSplitsSentencesAndDetectsSwedish()
        {
            var chunks = TtsSentenceChunker.SplitIntoSentences(
                "**Hej!** Kolla `main.cs` på https://example.com. ```csharp\nvar x = 1;\n``` Ditt bygge gick igenom!");

            Assert.NotEmpty(chunks);
            Assert.DoesNotContain(chunks, c => c.Contains("https://"));
            Assert.True(TtsSentenceChunker.LooksLikeSwedish("Hej! Ditt bygge gick igenom utan fel."));
            Assert.False(TtsSentenceChunker.LooksLikeSwedish("Build passed with zero errors."));
        }

        [Fact]
        public void EdgeTtsProvider_GeneratesValidSecMsGec_ResolvesAutoVoice_AndParsesWordBoundaries()
        {
            string token = EdgeTtsProvider.GenerateSecMsGecToken(new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc));
            Assert.Equal(64, token.Length);
            Assert.Equal(token, EdgeTtsProvider.GenerateSecMsGecToken(new DateTime(2026, 12, 9, 10, 2, 30, DateTimeKind.Utc)));

            Assert.Equal("sv-SE-SofieNeural", EdgeTtsProvider.ResolveVoiceName("Auto", "Hej! Hur mår du idag?"));
            Assert.Equal("en-US-AvaMultilingualNeural", EdgeTtsProvider.ResolveVoiceName("Auto", "Your build succeeded!"));

            string ssml = EdgeTtsProvider.BuildSsml("A & B < C", "en-US-AvaNeural", "+5%", "+2Hz");
            Assert.Contains("A &amp; B &lt; C", ssml);
            Assert.Contains("rate='+5%'", ssml);

            const string metaMsg =
                "Path:audio.metadata\r\n\r\n" +
                "{\"Metadata\":[{\"Type\":\"WordBoundary\",\"Data\":{\"Offset\":1000000,\"Duration\":2500000}}]}";
            var timings = new List<WordTiming>();
            EdgeTtsProvider.ParseWordBoundaries(metaMsg, timings);

            Assert.Single(timings);
            Assert.Equal(100.0, timings[0].StartMs);
            Assert.Equal(250.0, timings[0].DurationMs);
            Assert.True(VoiceService.ComputeWordBoundaryAmplitude(timings, 225.0) > 0.8f);
            Assert.True(VoiceService.ComputeWordBoundaryAmplitude(timings, 500.0) < 0.1f);
        }

        private sealed class FakeSttHttpHandler : HttpMessageHandler
        {
            private readonly string _responseJson;
            public FakeSttHttpHandler(string responseJson) => _responseJson = responseJson;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
                });
        }

        [Fact]
        public async Task SttProviders_TranscribeCleanlyForGroqAndGemini()
        {
            byte[] wav = WavAudioHelper.WrapPcm16AsWav(MakeSinePcm16(16000, 100, 0.2), 16000);

            using var groqHttp = new HttpClient(new FakeSttHttpHandler("{\"text\":\"Hej Slime, kör testerna!\"}"));
            var groq = new GroqWhisperSttProvider("gsk_test", httpClient: groqHttp);
            var (gOk, gText, _) = await groq.TranscribeAsync(wav);
            Assert.True(gOk);
            Assert.Equal("Hej Slime, kör testerna!", gText);

            using var gemHttp = new HttpClient(new FakeSttHttpHandler("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Check open pull requests\"}]}}]}"));
            var gem = new GeminiSttProvider("AIza_test", gemHttp);
            var (mOk, mText, _) = await gem.TranscribeAsync(wav);
            Assert.True(mOk);
            Assert.Equal("Check open pull requests", mText);

            var resolved = SttProviderFactory.Resolve(new SlimeSettings { GroqApiKey = "gsk_test", GeminiKey = "AIza_test" }, groqHttp);
            Assert.IsType<GroqWhisperSttProvider>(resolved);
        }

        [Fact]
        public void SpeechBubbleAndEventTtsPolicy_FollowsVoiceTtsSettingAndExcludesIdleThoughts()
        {
            // When TTS is enabled, hide the desktop speech bubble for conversational replies; when disabled, show it.
            Assert.False(VoiceService.ShouldShowChatReplyBubble(voiceTtsEnabled: true));
            Assert.True(VoiceService.ShouldShowChatReplyBubble(voiceTtsEnabled: false));

            // Event notifications (calendar, GitHub, Slack, reminders, etc.) speak when TTS is enabled.
            Assert.True(VoiceService.ShouldSpeakEventNotification(
                voiceTtsEnabled: true,
                speakIfTtsEnabled: true,
                isIdleThought: false,
                isRecording: false,
                isAiBusy: false,
                isAsleep: false,
                text: "Upcoming: Standup at 09:00"));

            // Disabled TTS or opted-out transient messages never speak.
            Assert.False(VoiceService.ShouldSpeakEventNotification(false, true, false, false, false, false, "CI passed!"));
            Assert.False(VoiceService.ShouldSpeakEventNotification(true, false, false, false, false, false, "Listening..."));

            // Slime idle thoughts never speak.
            Assert.False(VoiceService.ShouldSpeakEventNotification(true, true, isIdleThought: true, false, false, false, "I wonder what bugs taste like..."));

            // Never interrupt active recording, AI reply, ongoing speech, or sleep state, and skip blank text.
            Assert.False(VoiceService.ShouldSpeakEventNotification(true, true, false, isRecording: true, false, false, "CI failed!"));
            Assert.False(VoiceService.ShouldSpeakEventNotification(true, true, false, false, isAiBusy: true, false, "CI failed!"));
            Assert.False(VoiceService.ShouldSpeakEventNotification(true, true, false, false, false, isAsleep: true, "CI failed!"));
            Assert.False(VoiceService.ShouldSpeakEventNotification(true, true, false, false, false, false, "CI failed!", isSpeaking: true));
            Assert.False(VoiceService.ShouldSpeakEventNotification(true, true, false, false, false, false, "   "));
        }

        [Fact]
        public void AdaptiveVad_StopsOnNoSpeechTimeout_AndMaxDuration()
        {
            byte[] silentChunk = new byte[1600]; // 50ms at 16kHz mono 16-bit
            var noSpeechVad = new AdaptiveVoiceActivityDetector(16000, autoStopSilenceMs: 1000, maxNoSpeechMs: 2000, maxRecordingMs: 10000);
            bool stopped = false;
            for (int i = 0; i < 60; i++)
            {
                if (noSpeechVad.ProcessPcm16Frame(silentChunk))
                {
                    stopped = true;
                    break;
                }
            }
            Assert.True(stopped);
            Assert.False(noSpeechVad.SpeechDetected);
            Assert.Equal(VadAutoStopReason.NoSpeechTimeout, noSpeechVad.StopReason);

            byte[] speechChunk = MakeSinePcm16(16000, 50, amplitude: 0.3, freqHz: 300);
            var maxDurVad = new AdaptiveVoiceActivityDetector(16000, autoStopSilenceMs: 1000, maxNoSpeechMs: 2000, maxRecordingMs: 5000);
            bool maxStopped = false;
            for (int i = 0; i < 120; i++)
            {
                if (maxDurVad.ProcessPcm16Frame(speechChunk))
                {
                    maxStopped = true;
                    break;
                }
            }
            Assert.True(maxStopped);
            Assert.True(maxDurVad.SpeechDetected);
            Assert.Equal(VadAutoStopReason.MaxDuration, maxDurVad.StopReason);
        }

        [Fact]
        public void EdgeTtsProvider_DerivesXmlLangFromVoiceName()
        {
            string svSsml = EdgeTtsProvider.BuildSsml("Hej!", "sv-SE-SofieNeural");
            Assert.Contains("xml:lang='sv-SE'", svSsml);

            string enSsml = EdgeTtsProvider.BuildSsml("Hello!", "en-GB-SoniaNeural");
            Assert.Contains("xml:lang='en-GB'", enSsml);

            string fallbackSsml = EdgeTtsProvider.BuildSsml("Hi!", "custom");
            Assert.Contains("xml:lang='en-US'", fallbackSsml);
        }

        [Fact]
        public void SttProviderFactory_RejectsPlaceholderGeminiKey_AndPromptHandlesSilence()
        {
            var resolved = SttProviderFactory.Resolve(new SlimeSettings
            {
                VoiceSttProvider = "Gemini",
                GeminiKey = "Enter your Key here!"
            });
            Assert.Null(resolved);

            string autoPrompt = GeminiSttProvider.BuildTranscriptionPrompt("Auto");
            string enPrompt = GeminiSttProvider.BuildTranscriptionPrompt("English");
            Assert.Contains("empty string", autoPrompt, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("empty string", enPrompt, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class SequenceHttpHandler : HttpMessageHandler
        {
            private readonly Queue<HttpResponseMessage> _responses;
            public int CallCount { get; private set; }
            public SequenceHttpHandler(params HttpResponseMessage[] responses) =>
                _responses = new Queue<HttpResponseMessage>(responses);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                CallCount++;
                return Task.FromResult(_responses.Dequeue());
            }
        }

        [Fact]
        public async Task GeminiSttProvider_FallsBackOnTransient503()
        {
            byte[] wav = WavAudioHelper.WrapPcm16AsWav(MakeSinePcm16(16000, 100, 0.2), 16000);
            var handler = new SequenceHttpHandler(
                new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"UNAVAILABLE\"}}", Encoding.UTF8, "application/json")
                },
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Hello world\"}]}}]}", Encoding.UTF8, "application/json")
                });
            using var http = new HttpClient(handler);
            var stt = new GeminiSttProvider("AIza_test", http);

            var (ok, text, err) = await stt.TranscribeAsync(wav);
            Assert.True(ok, err);
            Assert.Equal("Hello world", text);
            Assert.Equal(2, handler.CallCount);
        }

        [Fact]
        public void WavAudioHelper_ScalePcm16_ScalesMutesAndClampsVolume()
        {
            byte[] pcm = [0x00, 0x40, 0x00, 0xC0]; // +16384, -16384

            byte[] muted = WavAudioHelper.ScalePcm16(pcm, 0.0);
            Assert.All(muted, b => Assert.Equal(0, b));

            byte[] half = WavAudioHelper.ScalePcm16(pcm, 0.5);
            Assert.Equal((short)8192, (short)(half[0] | (half[1] << 8)));
            Assert.Equal((short)-8192, (short)(half[2] | (half[3] << 8)));

            byte[] full = WavAudioHelper.ScalePcm16(pcm, 1.5);
            Assert.Equal(pcm, full);
        }

        [Fact]
        public void BuildGameModeVoicePrompt_IncludesWindowContextAndConciseInstruction()
        {
            string prompt = VoiceService.BuildGameModeVoicePrompt("How do I beat this boss?", "Elden Ring");
            Assert.Contains("Game & Focus Voice Mode", prompt);
            Assert.Contains("Elden Ring", prompt);
            Assert.Contains("How do I beat this boss?", prompt);
            Assert.Contains("1-3 short", prompt);

            Assert.Equal("", VoiceService.BuildGameModeVoicePrompt("   ", "Elden Ring"));
        }

        [Fact]
        public void BargeInDetector_IgnoresBriefTapsAndTriggersOnSustainedSpeech()
        {
            var detector = new BargeInDetector(rmsThreshold: 0.045, requiredConsecutiveFrames: 3);

            // Quiet room tone -> never triggers
            Assert.False(detector.ProcessChunk(0.01));
            Assert.False(detector.ProcessChunk(0.02));

            // Single brief click/tap (2 frames) followed by silence -> resets, does not trigger
            Assert.False(detector.ProcessChunk(0.08));
            Assert.False(detector.ProcessChunk(0.07));
            Assert.False(detector.ProcessChunk(0.01));

            // Sustained intentional speech (3 consecutive frames) -> triggers live barge-in!
            Assert.False(detector.ProcessChunk(0.06));
            Assert.False(detector.ProcessChunk(0.09));
            Assert.True(detector.ProcessChunk(0.08));
        }
    }
}
