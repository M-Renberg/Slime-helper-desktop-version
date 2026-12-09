using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    /// <summary>
    /// Adaptive energy + zero-crossing-rate Voice Activity Detector (VAD) in pure C# (0 dependencies, &lt;0.05 ms/frame).
    /// Tracks background noise floor dynamically, trims leading/trailing silence, and detects end-of-speech.
    /// </summary>
    public sealed class AdaptiveVoiceActivityDetector
    {
        private readonly int _sampleRate;
        private readonly double _minSpeechRms;
        private readonly int _autoStopSilenceMs;

        private double _noiseFloorRms = 0.008;
        private bool _speechDetected;
        private int _consecutiveSilenceMs;
        private int _totalSpeechMs;

        public bool SpeechDetected => _speechDetected;
        public int ConsecutiveSilenceMs => _consecutiveSilenceMs;
        public int TotalSpeechMs => _totalSpeechMs;

        public AdaptiveVoiceActivityDetector(int sampleRate = 16000, double minSpeechRms = 0.022, int autoStopSilenceMs = 1400)
        {
            _sampleRate = Math.Max(8000, sampleRate);
            _minSpeechRms = Math.Clamp(minSpeechRms, 0.005, 0.25);
            _autoStopSilenceMs = Math.Clamp(autoStopSilenceMs, 400, 10000);
        }

        public void Reset()
        {
            _noiseFloorRms = 0.008;
            _speechDetected = false;
            _consecutiveSilenceMs = 0;
            _totalSpeechMs = 0;
        }

        /// <summary>
        /// Processes a 16-bit mono PCM buffer and returns true if end-of-speech silence auto-stop should trigger.
        /// </summary>
        public bool ProcessPcm16Frame(ReadOnlySpan<byte> pcm16)
        {
            if (pcm16.Length < 4) return false;
            int sampleCount = pcm16.Length / 2;
            int frameMs = Math.Max(1, (int)(sampleCount * 1000.0 / _sampleRate));

            double rms = ComputeRms(pcm16);
            double zcr = ComputeZeroCrossingRate(pcm16);

            // Speech typically has moderate ZCR (0.01..0.45) and energy noticeably above the noise floor
            double threshold = Math.Max(_minSpeechRms, _noiseFloorRms * 2.4);
            bool isVoice = rms >= threshold && zcr <= 0.55;

            if (isVoice)
            {
                _speechDetected = true;
                _totalSpeechMs += frameMs;
                _consecutiveSilenceMs = 0;
            }
            else
            {
                // Adapt noise floor slowly during non-speech frames
                _noiseFloorRms = (_noiseFloorRms * 0.92) + (rms * 0.08);
                if (_speechDetected)
                {
                    _consecutiveSilenceMs += frameMs;
                }
            }

            return _speechDetected && _totalSpeechMs >= 250 && _consecutiveSilenceMs >= _autoStopSilenceMs;
        }

        /// <summary>
        /// Trims leading and trailing silence from 16-bit mono PCM while preserving <paramref name="paddingMs"/> around speech.
        /// </summary>
        public static byte[] TrimSilence(byte[] pcm16, int sampleRate = 16000, double rmsThreshold = 0.015, int paddingMs = 200)
        {
            if (pcm16 == null || pcm16.Length < 320) return pcm16 ?? [];

            int frameSamples = Math.Max(160, sampleRate / 50); // 20ms frames
            int frameBytes = frameSamples * 2;
            int totalFrames = pcm16.Length / frameBytes;
            if (totalFrames <= 2) return pcm16;

            int firstVoice = -1;
            int lastVoice = -1;

            for (int f = 0; f < totalFrames; f++)
            {
                double rms = ComputeRms(pcm16.AsSpan(f * frameBytes, frameBytes));
                if (rms >= rmsThreshold)
                {
                    if (firstVoice < 0) firstVoice = f;
                    lastVoice = f;
                }
            }

            if (firstVoice < 0 || lastVoice < 0)
            {
                return [];
            }

            int padFrames = Math.Max(1, paddingMs / 20);
            int startFrame = Math.Max(0, firstVoice - padFrames);
            int endFrame = Math.Min(totalFrames - 1, lastVoice + padFrames);

            int startByte = startFrame * frameBytes;
            int length = Math.Min(pcm16.Length - startByte, (endFrame - startFrame + 1) * frameBytes);
            var trimmed = new byte[length];
            Buffer.BlockCopy(pcm16, startByte, trimmed, 0, length);
            return trimmed;
        }

        public static double ComputeRms(ReadOnlySpan<byte> pcm16)
        {
            int samples = pcm16.Length / 2;
            if (samples == 0) return 0;

            double sumSq = 0;
            for (int i = 0; i < samples * 2; i += 2)
            {
                short s = (short)(pcm16[i] | (pcm16[i + 1] << 8));
                double norm = s / 32768.0;
                sumSq += norm * norm;
            }
            return Math.Sqrt(sumSq / samples);
        }

        public static float ComputeNormalizedAmplitude(ReadOnlySpan<byte> pcm16)
        {
            double rms = ComputeRms(pcm16);
            // Boost conversational RMS (~0.05..0.28) into a lively 0..1 curve for lip-sync
            double boosted = Math.Pow(Math.Clamp(rms * 4.2, 0.0, 1.0), 0.75);
            return (float)boosted;
        }

        private static double ComputeZeroCrossingRate(ReadOnlySpan<byte> pcm16)
        {
            int samples = pcm16.Length / 2;
            if (samples < 2) return 0;

            int crossings = 0;
            short prev = (short)(pcm16[0] | (pcm16[1] << 8));
            for (int i = 2; i < samples * 2; i += 2)
            {
                short cur = (short)(pcm16[i] | (pcm16[i + 1] << 8));
                if ((prev >= 0 && cur < 0) || (prev < 0 && cur >= 0)) crossings++;
                prev = cur;
            }
            return (double)crossings / (samples - 1);
        }
    }

    /// <summary>
    /// Pure C# RIFF/WAV header builder and parser for in-memory audio buffers.
    /// </summary>
    public static class WavAudioHelper
    {
        public static byte[] WrapPcm16AsWav(byte[] pcm16, int sampleRate = 16000, short channels = 1, short bitsPerSample = 16)
        {
            int byteRate = sampleRate * channels * (bitsPerSample / 8);
            short blockAlign = (short)(channels * (bitsPerSample / 8));

            using var ms = new MemoryStream(44 + pcm16.Length);
            using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + pcm16.Length);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16); // PCM fmt chunk size
            bw.Write((short)1); // PCM format
            bw.Write(channels);
            bw.Write(sampleRate);
            bw.Write(byteRate);
            bw.Write(blockAlign);
            bw.Write(bitsPerSample);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(pcm16.Length);
            bw.Write(pcm16);
            bw.Flush();
            return ms.ToArray();
        }

        public static bool TryExtractPcmFromWav(
            byte[] wavBytes,
            out byte[] pcmData,
            out int sampleRate,
            out short channels,
            out short bitsPerSample)
        {
            pcmData = [];
            sampleRate = 24000;
            channels = 1;
            bitsPerSample = 16;

            if (wavBytes == null || wavBytes.Length < 44) return false;
            if (Encoding.ASCII.GetString(wavBytes, 0, 4) != "RIFF" ||
                Encoding.ASCII.GetString(wavBytes, 8, 4) != "WAVE")
            {
                return false;
            }

            int pos = 12;
            bool foundFmt = false;
            while (pos + 8 <= wavBytes.Length)
            {
                string chunkId = Encoding.ASCII.GetString(wavBytes, pos, 4);
                int chunkSize = BitConverter.ToInt32(wavBytes, pos + 4);
                pos += 8;
                if (chunkSize < 0 || pos + chunkSize > wavBytes.Length) break;

                if (chunkId == "fmt " && chunkSize >= 16)
                {
                    short audioFormat = BitConverter.ToInt16(wavBytes, pos);
                    if (audioFormat != 1) return false; // PCM only
                    channels = BitConverter.ToInt16(wavBytes, pos + 2);
                    sampleRate = BitConverter.ToInt32(wavBytes, pos + 4);
                    bitsPerSample = BitConverter.ToInt16(wavBytes, pos + 14);
                    foundFmt = true;
                }
                else if (chunkId == "data" && foundFmt)
                {
                    pcmData = new byte[chunkSize];
                    Buffer.BlockCopy(wavBytes, pos, pcmData, 0, chunkSize);
                    return true;
                }

                pos += chunkSize + (chunkSize % 2);
            }

            return false;
        }
    }

    /// <summary>
    /// Zero-dependency Win32 winmm.dll waveIn microphone recorder (16 kHz, 16-bit mono PCM in memory, no temp files)
    /// with integrated Adaptive VAD auto-stop support.
    /// </summary>
    public sealed class WaveInRecorder : IDisposable
    {
        private const int WaveMapper = -1;
        private const int CallbackFunction = 0x00030000;
        private const int WimData = 0x3C0;
        private const int SampleRate = 16000;
        private const int BufferCount = 4;
        private const int BufferMs = 50; // 50ms chunks = 1600 bytes

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormatEx
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHdr
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr phwi, int uDeviceID, ref WaveFormatEx pwfx, WaveInProc dwCallback, IntPtr dwInstance, int fdwOpen);
        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);

        private readonly object _lock = new();
        private IntPtr _hWaveIn = IntPtr.Zero;
        private WaveInProc? _callbackDelegate;
        private readonly List<(IntPtr HeaderPtr, IntPtr BufferPtr)> _buffers = [];
        private MemoryStream? _pcmStream;
        private AdaptiveVoiceActivityDetector? _vad;
        private bool _vadAutoStopEnabled;
        private bool _autoStopFired;
        private volatile bool _isRecording;

        public bool IsRecording => _isRecording;
        public event Action? AutoStopSilenceDetected;

        public (bool Ok, string Error) Start(bool enableVadAutoStop = false, int autoStopSilenceMs = 1400)
        {
            lock (_lock)
            {
                if (_isRecording) return (true, "");
                CleanupLocked();

                _pcmStream = new MemoryStream(64 * 1024);
                _vadAutoStopEnabled = enableVadAutoStop;
                _autoStopFired = false;
                _vad = new AdaptiveVoiceActivityDetector(SampleRate, autoStopSilenceMs: autoStopSilenceMs);

                var fmt = new WaveFormatEx
                {
                    wFormatTag = 1, // PCM
                    nChannels = 1,
                    nSamplesPerSec = SampleRate,
                    wBitsPerSample = 16,
                    nBlockAlign = 2,
                    nAvgBytesPerSec = SampleRate * 2,
                    cbSize = 0
                };

                _callbackDelegate = OnWaveInCallback;
                int openErr = waveInOpen(out _hWaveIn, WaveMapper, ref fmt, _callbackDelegate, IntPtr.Zero, CallbackFunction);
                if (openErr != 0 || _hWaveIn == IntPtr.Zero)
                {
                    CleanupLocked();
                    return (false, $"Could not open microphone (waveInOpen error {openErr}).");
                }

                int bufBytes = SampleRate * 2 * BufferMs / 1000;
                int hdrSize = Marshal.SizeOf<WaveHdr>();

                for (int i = 0; i < BufferCount; i++)
                {
                    IntPtr dataPtr = Marshal.AllocHGlobal(bufBytes);
                    IntPtr hdrPtr = Marshal.AllocHGlobal(hdrSize);
                    var hdr = new WaveHdr { lpData = dataPtr, dwBufferLength = (uint)bufBytes };
                    Marshal.StructureToPtr(hdr, hdrPtr, false);

                    waveInPrepareHeader(_hWaveIn, hdrPtr, hdrSize);
                    waveInAddBuffer(_hWaveIn, hdrPtr, hdrSize);
                    _buffers.Add((hdrPtr, dataPtr));
                }

                int startErr = waveInStart(_hWaveIn);
                if (startErr != 0)
                {
                    CleanupLocked();
                    return (false, $"Could not start microphone recording (waveInStart error {startErr}).");
                }

                _isRecording = true;
                return (true, "");
            }
        }

        public (byte[]? WavBytes, string Error) StopAndGetWavBytes(bool trimSilence = true)
        {
            byte[] rawPcm;
            lock (_lock)
            {
                if (!_isRecording) return (null, "Not currently recording.");
                _isRecording = false;

                if (_hWaveIn != IntPtr.Zero)
                {
                    try { waveInStop(_hWaveIn); } catch { }
                    try { waveInReset(_hWaveIn); } catch { }
                }

                rawPcm = _pcmStream?.ToArray() ?? [];
                CleanupLocked();
            }

            if (rawPcm.Length < 1600)
            {
                return (null, "Recording was too short.");
            }

            byte[] finalPcm = trimSilence ? AdaptiveVoiceActivityDetector.TrimSilence(rawPcm, SampleRate) : rawPcm;
            if (finalPcm.Length < 800)
            {
                return (null, "No speech detected (recording was silent).");
            }

            return (WavAudioHelper.WrapPcm16AsWav(finalPcm, SampleRate), "");
        }

        private void OnWaveInCallback(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            if (uMsg != WimData || !_isRecording) return;

            try
            {
                var hdr = Marshal.PtrToStructure<WaveHdr>(dwParam1);
                int recorded = (int)hdr.dwBytesRecorded;
                if (recorded > 0 && hdr.lpData != IntPtr.Zero)
                {
                    var chunk = new byte[recorded];
                    Marshal.Copy(hdr.lpData, chunk, 0, recorded);

                    bool shouldAutoStop = false;
                    lock (_lock)
                    {
                        if (_isRecording && _pcmStream != null)
                        {
                            _pcmStream.Write(chunk, 0, recorded);
                            if (_vadAutoStopEnabled && !_autoStopFired && _vad != null && _vad.ProcessPcm16Frame(chunk))
                            {
                                _autoStopFired = true;
                                shouldAutoStop = true;
                            }
                        }
                    }

                    if (shouldAutoStop)
                    {
                        _ = Task.Run(() => AutoStopSilenceDetected?.Invoke());
                    }
                }

                if (_isRecording && _hWaveIn != IntPtr.Zero)
                {
                    waveInAddBuffer(_hWaveIn, dwParam1, Marshal.SizeOf<WaveHdr>());
                }
            }
            catch { }
        }

        private void CleanupLocked()
        {
            int hdrSize = Marshal.SizeOf<WaveHdr>();
            if (_hWaveIn != IntPtr.Zero)
            {
                foreach (var (hdrPtr, _) in _buffers)
                {
                    try { waveInUnprepareHeader(_hWaveIn, hdrPtr, hdrSize); } catch { }
                }
                try { waveInClose(_hWaveIn); } catch { }
                _hWaveIn = IntPtr.Zero;
            }

            foreach (var (hdrPtr, dataPtr) in _buffers)
            {
                if (hdrPtr != IntPtr.Zero) Marshal.FreeHGlobal(hdrPtr);
                if (dataPtr != IntPtr.Zero) Marshal.FreeHGlobal(dataPtr);
            }
            _buffers.Clear();

            try { _pcmStream?.Dispose(); } catch { }
            _pcmStream = null;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _isRecording = false;
                if (_hWaveIn != IntPtr.Zero)
                {
                    try { waveInReset(_hWaveIn); } catch { }
                }
                CleanupLocked();
            }
        }
    }

    /// <summary>
    /// Zero-dependency Win32 winmm.dll waveOut PCM player that computes live 30ms RMS amplitude
    /// synchronized with playback to drive Slime's Paper-Doll mouth animation.
    /// </summary>
    public sealed class WaveOutPcmPlayer : IDisposable
    {
        private const int WaveMapper = -1;
        private const uint WhdrDone = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormatEx
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHdr
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        private static extern int waveOutOpen(out IntPtr phwo, int uDeviceID, ref WaveFormatEx pwfx, IntPtr dwCallback, IntPtr dwInstance, int fdwOpen);
        [DllImport("winmm.dll")]
        private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveOutReset(IntPtr hwo);
        [DllImport("winmm.dll")]
        private static extern int waveOutClose(IntPtr hwo);

        private readonly object _handleLock = new();
        private IntPtr _activeHandle = IntPtr.Zero;

        public async Task PlayWavBytesAsync(byte[] wavBytes, Action<float> onAmplitude, CancellationToken ct)
        {
            if (!WavAudioHelper.TryExtractPcmFromWav(wavBytes, out byte[] pcm, out int sampleRate, out short channels, out short bitsPerSample))
            {
                return;
            }
            if (bitsPerSample != 16 || pcm.Length == 0) return;

            var fmt = new WaveFormatEx
            {
                wFormatTag = 1,
                nChannels = (ushort)channels,
                nSamplesPerSec = (uint)sampleRate,
                wBitsPerSample = (ushort)bitsPerSample,
                nBlockAlign = (ushort)(channels * 2),
                nAvgBytesPerSec = (uint)(sampleRate * channels * 2),
                cbSize = 0
            };

            IntPtr hwo;
            lock (_handleLock)
            {
                if (waveOutOpen(out hwo, WaveMapper, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0 || hwo == IntPtr.Zero)
                {
                    return;
                }
                _activeHandle = hwo;
            }

            IntPtr dataPtr = Marshal.AllocHGlobal(pcm.Length);
            int hdrSize = Marshal.SizeOf<WaveHdr>();
            IntPtr hdrPtr = Marshal.AllocHGlobal(hdrSize);

            try
            {
                Marshal.Copy(pcm, 0, dataPtr, pcm.Length);
                var hdr = new WaveHdr { lpData = dataPtr, dwBufferLength = (uint)pcm.Length };
                Marshal.StructureToPtr(hdr, hdrPtr, false);

                waveOutPrepareHeader(hwo, hdrPtr, hdrSize);
                waveOutWrite(hwo, hdrPtr, hdrSize);

                int bytesPerSecond = sampleRate * channels * 2;
                int sliceBytes = Math.Max(4, (bytesPerSecond * 30) / 1000);
                sliceBytes -= sliceBytes % (channels * 2);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                float smoothedAmp = 0f;

                while (!ct.IsCancellationRequested)
                {
                    var curHdr = Marshal.PtrToStructure<WaveHdr>(hdrPtr);
                    if ((curHdr.dwFlags & WhdrDone) != 0) break;

                    int byteOffset = (int)(sw.Elapsed.TotalSeconds * bytesPerSecond);
                    byteOffset -= byteOffset % (channels * 2);
                    if (byteOffset >= pcm.Length) break;

                    int len = Math.Min(sliceBytes, pcm.Length - byteOffset);
                    float rawAmp = AdaptiveVoiceActivityDetector.ComputeNormalizedAmplitude(pcm.AsSpan(byteOffset, len));
                    smoothedAmp = rawAmp > smoothedAmp
                        ? smoothedAmp * 0.35f + rawAmp * 0.65f
                        : smoothedAmp * 0.72f + rawAmp * 0.28f;
                    onAmplitude(smoothedAmp);

                    try { await Task.Delay(25, ct); }
                    catch (OperationCanceledException) { break; }
                }

                if (ct.IsCancellationRequested)
                {
                    try { waveOutReset(hwo); } catch { }
                }
            }
            finally
            {
                onAmplitude(0f);
                lock (_handleLock)
                {
                    try { waveOutUnprepareHeader(hwo, hdrPtr, hdrSize); } catch { }
                    try { waveOutClose(hwo); } catch { }
                    if (_activeHandle == hwo) _activeHandle = IntPtr.Zero;
                }
                Marshal.FreeHGlobal(hdrPtr);
                Marshal.FreeHGlobal(dataPtr);
            }
        }

        public void StopImmediate()
        {
            lock (_handleLock)
            {
                if (_activeHandle != IntPtr.Zero)
                {
                    try { waveOutReset(_activeHandle); } catch { }
                }
            }
        }

        public void Dispose() => StopImmediate();
    }
}
