using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public enum ExternalAvatarKind
    {
        Vrm,
        Live2D
    }

    public sealed class ExternalAvatarDescriptor
    {
        public string Id { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public ExternalAvatarKind Kind { get; init; }
        public string EntryFilePath { get; init; } = "";
        public string RelativeUrl { get; init; } = "";
        public string DirectoryPath { get; init; } = "";
        public bool RequiresCubismCore { get; init; }
        public long SizeBytes { get; init; }

        public string KindLabel => Kind == ExternalAvatarKind.Vrm ? "3D VRM" : "Live2D";
    }

    public sealed record ExternalAvatarEmotionCue(
        string Status,
        string VrmExpression,
        double VrmWeight,
        string Live2DExpressionHint,
        string Live2DMotionGroup,
        double HeadTiltDeg);

    /// <summary>
    /// Manages local Live2D (.model3.json / .model.json) and 3D VRM (.vrm) avatars stored under
    /// %LOCALAPPDATA%\SlimeHelper\Avatars\, plus safe archive import, optional Cubism Core detection,
    /// emotion mapping, and C#-to-WebView2 JSON bridge messages.
    /// </summary>
    public static class ExternalAvatarService
    {
        public const string RendererPaperDoll = "PaperDoll";
        public const string RendererWebView2 = "WebView2";
        public const string HostVirtualDomain = "slime.local";
        public const string AvatarsVirtualDomain = "avatars.local";
        public const string RuntimeFolderName = "runtime";
        public const string CubismCoreFileName = "live2dcubismcore.min.js";

        public const long MaxImportUncompressedBytes = 300L * 1024L * 1024L;
        public const int MaxImportEntries = 1500;

        private static readonly JsonSerializerOptions BridgeJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        public static string GetAvatarsRoot(string? rootOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(rootOverride))
            {
                return rootOverride;
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Path.GetTempPath();
            }

            return Path.Combine(localAppData, "SlimeHelper", "Avatars");
        }

        public static string GetRuntimeDirectory(string? rootOverride = null) =>
            Path.Combine(GetAvatarsRoot(rootOverride), RuntimeFolderName);

        public static string GetCubismCorePath(string? rootOverride = null) =>
            Path.Combine(GetRuntimeDirectory(rootOverride), CubismCoreFileName);

        public static bool IsCubismCoreInstalled(string? rootOverride = null)
        {
            try
            {
                string path = GetCubismCorePath(rootOverride);
                return File.Exists(path) && new FileInfo(path).Length > 1024;
            }
            catch
            {
                return false;
            }
        }

        public static (bool Success, string Message) InstallCubismCore(string sourceFilePath, string? rootOverride = null)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            {
                return (false, "Selected file does not exist.");
            }

            if (!sourceFilePath.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Expected live2dcubismcore.min.js (.js file).");
            }

            try
            {
                var info = new FileInfo(sourceFilePath);
                if (info.Length < 1024)
                {
                    return (false, "File is too small to be a valid Live2D Cubism Core runtime.");
                }

                string runtimeDir = GetRuntimeDirectory(rootOverride);
                Directory.CreateDirectory(runtimeDir);
                string dest = Path.Combine(runtimeDir, CubismCoreFileName);
                File.Copy(sourceFilePath, dest, overwrite: true);
                return (true, "Live2D Cubism Core installed locally. Live2D Cubism 3/4/5 models are now ready!");
            }
            catch (Exception ex)
            {
                return (false, $"Could not install Cubism Core: {ex.Message}");
            }
        }

        public static bool IsWebView2Mode(SlimeSettings? settings) =>
            settings != null &&
            string.Equals(settings.AvatarRendererMode, RendererWebView2, StringComparison.OrdinalIgnoreCase);

        public static List<ExternalAvatarDescriptor> DiscoverModels(string? rootOverride = null)
        {
            var results = new List<ExternalAvatarDescriptor>();
            string root = GetAvatarsRoot(rootOverride);
            if (!Directory.Exists(root))
            {
                return results;
            }

            // 1. Standalone .vrm files directly inside Avatars root
            foreach (string vrmFile in Directory.GetFiles(root, "*.vrm", SearchOption.TopDirectoryOnly))
            {
                string id = SanitizeModelId(Path.GetFileNameWithoutExtension(vrmFile));
                long size = SafeFileLength(vrmFile);
                results.Add(new ExternalAvatarDescriptor
                {
                    Id = id,
                    DisplayName = FormatDisplayName(Path.GetFileNameWithoutExtension(vrmFile)),
                    Kind = ExternalAvatarKind.Vrm,
                    EntryFilePath = vrmFile,
                    RelativeUrl = BuildAvatarUrl(root, vrmFile),
                    DirectoryPath = root,
                    RequiresCubismCore = false,
                    SizeBytes = size
                });
            }

            // 2. Per-model subdirectories under Avatars root (skipping "runtime")
            foreach (string dir in Directory.GetDirectories(root))
            {
                string folderName = Path.GetFileName(dir);
                if (string.Equals(folderName, RuntimeFolderName, StringComparison.OrdinalIgnoreCase) ||
                    folderName.StartsWith(".", StringComparison.Ordinal))
                {
                    continue;
                }

                string? entry = FindModelEntryFile(dir, out ExternalAvatarKind kind, out bool requiresCore);
                if (entry == null)
                {
                    continue;
                }

                string id = SanitizeModelId(folderName);
                results.Add(new ExternalAvatarDescriptor
                {
                    Id = id,
                    DisplayName = FormatDisplayName(folderName),
                    Kind = kind,
                    EntryFilePath = entry,
                    RelativeUrl = BuildAvatarUrl(root, entry),
                    DirectoryPath = dir,
                    RequiresCubismCore = requiresCore,
                    SizeBytes = SafeDirectorySize(dir)
                });
            }

            return results
                .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static ExternalAvatarDescriptor? FindModel(string? modelId, string? rootOverride = null)
        {
            if (string.IsNullOrWhiteSpace(modelId)) return null;
            return DiscoverModels(rootOverride)
                .FirstOrDefault(m => string.Equals(m.Id, modelId.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        public static (bool Success, string Message, ExternalAvatarDescriptor? Model) ImportModel(
            string sourcePath,
            string? rootOverride = null)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                return (false, "Source file not found.", null);
            }

            string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            string root = GetAvatarsRoot(rootOverride);
            Directory.CreateDirectory(root);

            if (ext == ".vrm")
            {
                return ImportVrmFile(sourcePath, root);
            }

            if (ext == ".zip")
            {
                return ImportZipArchive(sourcePath, root);
            }

            if (sourcePath.EndsWith(".model3.json", StringComparison.OrdinalIgnoreCase) ||
                sourcePath.EndsWith(".model.json", StringComparison.OrdinalIgnoreCase))
            {
                string? sourceDir = Path.GetDirectoryName(sourcePath);
                if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
                {
                    return (false, "Could not locate model directory.", null);
                }

                return ImportLive2DDirectory(sourceDir, root);
            }

            return (false, "Unsupported file type. Select a .vrm file, a Live2D .zip archive, or a .model3.json file.", null);
        }

        public static (bool Success, string Message) DeleteModel(string modelId, string? rootOverride = null)
        {
            var model = FindModel(modelId, rootOverride);
            if (model == null)
            {
                return (false, $"Avatar '{modelId}' not found.");
            }

            string root = Path.GetFullPath(GetAvatarsRoot(rootOverride));
            string fullEntry = Path.GetFullPath(model.EntryFilePath);
            if (!fullEntry.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Refused to delete files outside the Avatars directory.");
            }

            try
            {
                if (string.Equals(Path.GetFullPath(model.DirectoryPath), root, StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(fullEntry))
                    {
                        File.Delete(fullEntry);
                    }
                }
                else
                {
                    string targetDir = Path.GetFullPath(model.DirectoryPath);
                    if (string.Equals(Path.GetFileName(targetDir), RuntimeFolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        return (false, "Cannot delete the runtime directory.");
                    }

                    if (Directory.Exists(targetDir))
                    {
                        Directory.Delete(targetDir, recursive: true);
                    }
                }

                return (true, $"Deleted avatar '{model.DisplayName}'.");
            }
            catch (Exception ex)
            {
                return (false, $"Could not delete avatar: {ex.Message}");
            }
        }

        public static ExternalAvatarEmotionCue MapEmotionCue(string? status)
        {
            string upper = (status ?? "IDLE").Trim().ToUpperInvariant();
            return upper switch
            {
                "HURRAY" or "STREAK" => new ExternalAvatarEmotionCue(upper, "happy", 0.95, "happy", "TapBody", 6.0),
                "CUTE" or "POKE" => new ExternalAvatarEmotionCue(upper, "happy", 0.78, "cute", "FlickHead", 9.0),
                "ERROR" or "ANNOYED" => new ExternalAvatarEmotionCue(upper, "angry", 0.85, "angry", "TapBody", -5.0),
                "WARNING" or "SCARED" => new ExternalAvatarEmotionCue(upper, "surprised", 0.90, "surprised", "FlickHead", -4.0),
                "SAD" or "DIRTY" => new ExternalAvatarEmotionCue(upper, "sad", 0.75, "sad", "Idle", -6.0),
                "TIRED" or "SLEEP" => new ExternalAvatarEmotionCue(upper, "relaxed", 0.90, "sleep", "Idle", -10.0),
                "THINKING" or "UNSURE" => new ExternalAvatarEmotionCue(upper, "neutral", 0.50, "thinking", "Idle", 10.0),
                _ => new ExternalAvatarEmotionCue("IDLE", "neutral", 0.0, "neutral", "Idle", 0.0)
            };
        }

        public static string BuildLoadModelMessage(
            ExternalAvatarDescriptor model,
            double scale,
            bool cubismCoreInstalled)
        {
            double clampedScale = Math.Clamp(scale, 0.5, 2.0);
            var payload = new
            {
                type = "loadModel",
                id = model.Id,
                name = model.DisplayName,
                kind = model.Kind == ExternalAvatarKind.Vrm ? "vrm" : "live2d",
                url = model.RelativeUrl,
                scale = clampedScale,
                requiresCubismCore = model.RequiresCubismCore,
                cubismCoreInstalled
            };
            return JsonSerializer.Serialize(payload, BridgeJsonOptions);
        }

        public static string BuildEmotionMessage(string? status)
        {
            var cue = MapEmotionCue(status);
            var payload = new
            {
                type = "setEmotion",
                status = cue.Status,
                vrmExpression = cue.VrmExpression,
                vrmWeight = cue.VrmWeight,
                live2dExpression = cue.Live2DExpressionHint,
                live2dMotionGroup = cue.Live2DMotionGroup,
                headTiltDeg = cue.HeadTiltDeg
            };
            return JsonSerializer.Serialize(payload, BridgeJsonOptions);
        }

        public static string BuildLipSyncMessage(double amplitude)
        {
            double clamped = Math.Clamp(double.IsNaN(amplitude) ? 0.0 : amplitude, 0.0, 1.0);
            var payload = new
            {
                type = "setLipSync",
                amplitude = Math.Round(clamped, 3)
            };
            return JsonSerializer.Serialize(payload, BridgeJsonOptions);
        }

        public static string BuildLookAtMessage(double x, double y)
        {
            double cx = Math.Clamp(double.IsNaN(x) ? 0.0 : x, -1.0, 1.0);
            double cy = Math.Clamp(double.IsNaN(y) ? 0.0 : y, -1.0, 1.0);
            var payload = new
            {
                type = "setLookAt",
                x = Math.Round(cx, 3),
                y = Math.Round(cy, 3)
            };
            return JsonSerializer.Serialize(payload, BridgeJsonOptions);
        }

        public static string BuildScaleMessage(double scale)
        {
            double clamped = Math.Clamp(double.IsNaN(scale) ? 1.0 : scale, 0.5, 2.0);
            var payload = new
            {
                type = "setScale",
                scale = Math.Round(clamped, 2)
            };
            return JsonSerializer.Serialize(payload, BridgeJsonOptions);
        }

        public static string SanitizeModelId(string? raw)
        {
            string trimmed = (raw ?? "").Trim();
            string cleaned = Regex.Replace(trimmed, @"[^a-zA-Z0-9_\-]", "-");
            cleaned = Regex.Replace(cleaned, @"-{2,}", "-").Trim('-');
            if (string.IsNullOrWhiteSpace(cleaned) ||
                string.Equals(cleaned, RuntimeFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return "avatar";
            }

            return cleaned.Length > 48 ? cleaned[..48] : cleaned;
        }

        internal static string BuildAvatarUrl(string avatarsRoot, string absoluteFilePath)
        {
            string rel = Path.GetRelativePath(avatarsRoot, absoluteFilePath).Replace('\\', '/');
            string encoded = string.Join("/", rel.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));
            return $"https://{AvatarsVirtualDomain}/{encoded}";
        }

        private static (bool Success, string Message, ExternalAvatarDescriptor? Model) ImportVrmFile(string sourcePath, string root)
        {
            try
            {
                long size = SafeFileLength(sourcePath);
                if (size <= 0)
                {
                    return (false, "VRM file is empty.", null);
                }

                if (size > MaxImportUncompressedBytes)
                {
                    return (false, "VRM file exceeds the 300 MB safety limit.", null);
                }

                string id = SanitizeModelId(Path.GetFileNameWithoutExtension(sourcePath));
                string targetDir = Path.Combine(root, id);
                Directory.CreateDirectory(targetDir);

                string destFile = Path.Combine(targetDir, $"{id}.vrm");
                File.Copy(sourcePath, destFile, overwrite: true);

                var model = FindModel(id, root);
                return model != null
                    ? (true, $"Imported 3D VRM avatar '{model.DisplayName}'.", model)
                    : (false, "VRM file copied, but could not be discovered.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Could not import VRM file: {ex.Message}", null);
            }
        }

        private static (bool Success, string Message, ExternalAvatarDescriptor? Model) ImportZipArchive(string zipPath, string root)
        {
            string stagingDir = Path.Combine(root, $".import-{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(stagingDir);
                string stagingFull = Path.GetFullPath(stagingDir);
                if (!stagingFull.EndsWith(Path.DirectorySeparatorChar))
                {
                    stagingFull += Path.DirectorySeparatorChar;
                }

                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    if (archive.Entries.Count == 0)
                    {
                        return (false, "Archive is empty.", null);
                    }

                    if (archive.Entries.Count > MaxImportEntries)
                    {
                        return (false, $"Archive exceeds maximum file count ({MaxImportEntries}).", null);
                    }

                    long totalBytes = 0;
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;

                        totalBytes += Math.Max(0, entry.Length);
                        if (totalBytes > MaxImportUncompressedBytes)
                        {
                            return (false, "Archive exceeds the 300 MB uncompressed safety limit.", null);
                        }

                        string destPath = Path.GetFullPath(Path.Combine(stagingDir, entry.FullName));
                        if (!destPath.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                        {
                            return (false, "Archive contains unsafe path traversal entries (Zip-Slip blocked).", null);
                        }

                        string? parent = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(parent))
                        {
                            Directory.CreateDirectory(parent);
                        }

                        entry.ExtractToFile(destPath, overwrite: true);
                    }
                }

                // Unwrap single top-level folder if present
                string effectiveSource = stagingDir;
                var topDirs = Directory.GetDirectories(stagingDir);
                var topFiles = Directory.GetFiles(stagingDir);
                if (topFiles.Length == 0 && topDirs.Length == 1)
                {
                    effectiveSource = topDirs[0];
                }

                string? entryFile = FindModelEntryFile(effectiveSource, out _, out _);
                if (entryFile == null)
                {
                    return (false, "Archive does not contain a .vrm, .model3.json, or .model.json avatar.", null);
                }

                string id = SanitizeModelId(Path.GetFileNameWithoutExtension(zipPath));
                string targetDir = Path.Combine(root, id);
                if (Directory.Exists(targetDir))
                {
                    Directory.Delete(targetDir, recursive: true);
                }

                if (string.Equals(effectiveSource, stagingDir, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Move(stagingDir, targetDir);
                    stagingDir = "";
                }
                else
                {
                    Directory.Move(effectiveSource, targetDir);
                }

                var model = FindModel(id, root);
                return model != null
                    ? (true, $"Imported {model.KindLabel} avatar '{model.DisplayName}'.", model)
                    : (false, "Avatar extracted, but could not be discovered.", null);
            }
            catch (InvalidDataException)
            {
                return (false, "File is not a valid ZIP archive.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Could not import avatar archive: {ex.Message}", null);
            }
            finally
            {
                if (!string.IsNullOrEmpty(stagingDir) && Directory.Exists(stagingDir))
                {
                    try { Directory.Delete(stagingDir, recursive: true); } catch { }
                }
            }
        }

        private static (bool Success, string Message, ExternalAvatarDescriptor? Model) ImportLive2DDirectory(string sourceDir, string root)
        {
            try
            {
                var files = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
                if (files.Length > MaxImportEntries)
                {
                    return (false, $"Model folder exceeds maximum file count ({MaxImportEntries}).", null);
                }

                long totalBytes = files.Sum(SafeFileLength);
                if (totalBytes > MaxImportUncompressedBytes)
                {
                    return (false, "Model folder exceeds the 300 MB safety limit.", null);
                }

                string id = SanitizeModelId(Path.GetFileName(sourceDir));
                string targetDir = Path.Combine(root, id);
                string stagingDir = Path.Combine(root, $".import-{Guid.NewGuid():N}");

                try
                {
                    Directory.CreateDirectory(stagingDir);
                    foreach (string file in files)
                    {
                        string rel = Path.GetRelativePath(sourceDir, file);
                        string dest = Path.Combine(stagingDir, rel);
                        string? parent = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        File.Copy(file, dest, overwrite: true);
                    }

                    if (Directory.Exists(targetDir))
                    {
                        Directory.Delete(targetDir, recursive: true);
                    }

                    Directory.Move(stagingDir, targetDir);
                    stagingDir = "";
                }
                finally
                {
                    if (!string.IsNullOrEmpty(stagingDir) && Directory.Exists(stagingDir))
                    {
                        try { Directory.Delete(stagingDir, recursive: true); } catch { }
                    }
                }

                var model = FindModel(id, root);
                return model != null
                    ? (true, $"Imported {model.KindLabel} avatar '{model.DisplayName}'.", model)
                    : (false, "Live2D folder copied, but could not be discovered.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Could not import Live2D folder: {ex.Message}", null);
            }
        }

        private static string? FindModelEntryFile(string dir, out ExternalAvatarKind kind, out bool requiresCore)
        {
            // Prefer .vrm, then .model3.json (Cubism 3/4/5), then legacy .model.json (Cubism 2)
            string? vrm = Directory.GetFiles(dir, "*.vrm", SearchOption.AllDirectories)
                .OrderBy(f => f.Length)
                .FirstOrDefault();
            if (vrm != null)
            {
                kind = ExternalAvatarKind.Vrm;
                requiresCore = false;
                return vrm;
            }

            string? model3 = Directory.GetFiles(dir, "*.model3.json", SearchOption.AllDirectories)
                .OrderBy(f => f.Length)
                .FirstOrDefault();
            if (model3 != null)
            {
                kind = ExternalAvatarKind.Live2D;
                requiresCore = true;
                return model3;
            }

            string? model2 = Directory.GetFiles(dir, "*.model.json", SearchOption.AllDirectories)
                .OrderBy(f => f.Length)
                .FirstOrDefault();
            if (model2 != null)
            {
                kind = ExternalAvatarKind.Live2D;
                requiresCore = false;
                return model2;
            }

            kind = ExternalAvatarKind.Vrm;
            requiresCore = false;
            return null;
        }

        private static string FormatDisplayName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Avatar";
            return Regex.Replace(raw.Replace('_', ' ').Replace('-', ' '), @"\s+", " ").Trim();
        }

        private static long SafeFileLength(string path)
        {
            try { return new FileInfo(path).Length; } catch { return 0; }
        }

        private static long SafeDirectorySize(string dir)
        {
            try
            {
                return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(SafeFileLength);
            }
            catch
            {
                return 0;
            }
        }
    }
}
