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
    }
}
