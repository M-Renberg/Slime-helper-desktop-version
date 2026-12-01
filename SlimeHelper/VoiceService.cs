using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SlimeHelper
{
    /// <summary>
    /// Zero-dependency Windows voice service:
    /// - Push-to-Talk microphone recording via Win32 winmm.dll (WAV bytes for multimodal AI input)
    /// - Native Windows SAPI Text-to-Speech (COM SAPI.SpVoice) synced with Slime's speech
    /// </summary>
    public sealed class VoiceService : IDisposable
    {
        private const string RecordAlias = "slime_ptt_rec";
        private string? _recordingTempPath;
        private bool _isRecording;
        private readonly object _ttsLock = new();
        private dynamic? _sapiVoice;

        public bool IsRecording => _isRecording;

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern int mciSendString(string command, StringBuilder? returnValue, int returnLength, IntPtr winHandle);

        public (bool Ok, string Error) StartRecording()
        {
            if (_isRecording) return (true, "");

            try
            {
                mciSendString($"close {RecordAlias}", null, 0, IntPtr.Zero);
                int openErr = mciSendString($"open new type waveaudio alias {RecordAlias}", null, 0, IntPtr.Zero);
                if (openErr != 0)
                    return (false, $"Could not open microphone (MCI error {openErr}).");

                mciSendString($"set {RecordAlias} time format ms bitspersample 16 channels 1 samplespersec 16000", null, 0, IntPtr.Zero);
                int recErr = mciSendString($"record {RecordAlias}", null, 0, IntPtr.Zero);
                if (recErr != 0)
                {
                    mciSendString($"close {RecordAlias}", null, 0, IntPtr.Zero);
                    return (false, $"Could not start recording (MCI error {recErr}).");
                }

                _recordingTempPath = Path.Combine(Path.GetTempPath(), $"slime_ptt_{Guid.NewGuid():N}.wav");
                _isRecording = true;
                return (true, "");
            }
            catch (Exception ex)
            {
                _isRecording = false;
                return (false, ex.Message);
            }
        }

        public (byte[]? WavBytes, string Error) StopRecordingAndGetWavBytes()
        {
            if (!_isRecording) return (null, "Not currently recording.");
            _isRecording = false;

            string? path = _recordingTempPath;
            _recordingTempPath = null;

            try
            {
                mciSendString($"stop {RecordAlias}", null, 0, IntPtr.Zero);
                if (!string.IsNullOrEmpty(path))
                {
                    int saveErr = mciSendString($"save {RecordAlias} \"{path}\"", null, 0, IntPtr.Zero);
                    mciSendString($"close {RecordAlias}", null, 0, IntPtr.Zero);

                    if (saveErr != 0 || !File.Exists(path))
                        return (null, $"Could not save recorded audio (MCI error {saveErr}).");

                    byte[] bytes = File.ReadAllBytes(path);
                    try { File.Delete(path); } catch { }
                    return bytes.Length > 44 ? (bytes, "") : (null, "Recording was too short or silent.");
                }

                mciSendString($"close {RecordAlias}", null, 0, IntPtr.Zero);
                return (null, "No recording path available.");
            }
            catch (Exception ex)
            {
                try { mciSendString($"close {RecordAlias}", null, 0, IntPtr.Zero); } catch { }
                if (!string.IsNullOrEmpty(path)) { try { File.Delete(path); } catch { } }
                return (null, ex.Message);
            }
        }

        public void SpeakAsync(string rawText)
        {
            string clean = SanitizeForSpeech(rawText);
            if (string.IsNullOrWhiteSpace(clean)) return;

            Task.Run(() =>
            {
                lock (_ttsLock)
                {
                    try
                    {
                        if (_sapiVoice == null)
                        {
                            Type? sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                            if (sapiType == null) return;
                            _sapiVoice = Activator.CreateInstance(sapiType);
                        }

                        // SVSFlagsAsync (1) | SVSFPurgeBeforeSpeak (2) = 3
                        _sapiVoice?.Speak(clean, 3);
                    }
                    catch { }
                }
            });
        }

        public void StopSpeaking()
        {
            lock (_ttsLock)
            {
                try { _sapiVoice?.Speak("", 3); } catch { }
            }
        }

        private static string SanitizeForSpeech(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string s = Regex.Replace(text, @"```[\s\S]*?```", " code block omitted. ");
            s = Regex.Replace(s, @"`([^`]+)`", "$1");
            s = Regex.Replace(s, @"\[([^\]]+)\]\([^\)]+\)", "$1");
            s = Regex.Replace(s, @"[*_#~>|]", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length > 500) s = s[..500];
            return s;
        }

        public void Dispose()
        {
            if (_isRecording)
            {
                try { mciSendString($"close {RecordAlias}", null, 0, IntPtr.Zero); } catch { }
                _isRecording = false;
            }
            StopSpeaking();
        }
    }
}
