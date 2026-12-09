using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public interface IScreenOcrProvider
    {
        Task<string?> ExtractTextFromPngAsync(byte[] pngBytes, CancellationToken ct = default);
    }

    /// <summary>
    /// Zero-dependency local OCR provider invoking Windows' built-in WinRT
    /// <c>Windows.Media.Ocr.OcrEngine</c> via Windows PowerShell 5.1.
    /// Runs 100% locally with zero cloud calls and zero extra NuGet packages.
    /// </summary>
    public sealed class WindowsOcrService : IScreenOcrProvider
    {
        private const int MaxExtractedChars = 1200;
        private const int TimeoutMs = 10_000;

        private const string PsOcrScript = @"
param([string]$ImgPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
[void][Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime]
[void][Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
[void][Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime]
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
})[0]
function Await-WinRT($op, $resultType) {
    $t = $asTaskGeneric.MakeGenericMethod($resultType).Invoke($null, @($op))
    $t.Wait()
    return $t.Result
}
$file = Await-WinRT ([Windows.Storage.StorageFile]::GetFileFromPathAsync($ImgPath)) ([Windows.Storage.StorageFile])
$stream = Await-WinRT ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
$decoder = Await-WinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
$bitmap = Await-WinRT ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
if ($null -eq $engine) { exit 0 }
$result = Await-WinRT ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::Write($result.Text)
";

        public async Task<string?> ExtractTextFromPngAsync(byte[] pngBytes, CancellationToken ct = default)
        {
            if (pngBytes == null || pngBytes.Length < 64) return null;

            string tempPath = Path.Combine(Path.GetTempPath(), $"slime_ocr_{Guid.NewGuid():N}.png");
            try
            {
                await File.WriteAllBytesAsync(tempPath, pngBytes, ct);
                string encodedCmd = Convert.ToBase64String(Encoding.Unicode.GetBytes(
                    $"& {{ {PsOcrScript} }} -ImgPath '{tempPath.Replace("'", "''")}'"));

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encodedCmd}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using var proc = Process.Start(psi);
                if (proc == null) return null;

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeoutMs);

                var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

                try
                {
                    await proc.WaitForExitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return null;
                }

                string raw = await stdoutTask;
                _ = await stderrTask;
                return NormalizeOcrText(raw);
            }
            catch
            {
                return null;
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        public static string? NormalizeOcrText(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string compact = Regex.Replace(raw, @"\s+", " ").Trim();
            if (compact.Length < 4) return null;
            return compact.Length > MaxExtractedChars ? compact[..MaxExtractedChars].TrimEnd() : compact;
        }
    }
}
