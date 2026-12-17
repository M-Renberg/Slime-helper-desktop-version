using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public sealed class SlimeSkinManifest
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Author { get; set; } = "Community";
        public string Version { get; set; } = "1.0.0";
        public string Description { get; set; } = "";
        public double Scale { get; set; } = 1.0;
        public double EyeScale { get; set; } = 1.0;
        public double EyeOffsetX { get; set; } = 0.0;
        public double EyeOffsetY { get; set; } = 0.0;
        public string? Greeting { get; set; }
        public string? PersonaPrompt { get; set; }
        public Dictionary<string, string>? Sounds { get; set; }
    }

    public sealed record SlimeSkinDescriptor(
        string Id,
        string DisplayName,
        string DirectoryPath,
        bool IsBuiltIn,
        SlimeSkinManifest Manifest);

    /// <summary>
    /// Discovers built-in and user-installed skins, and safely imports/exports portable .slimeskin packages
    /// (ZIP archives containing manifest.json, state PNGs / Paper-Doll Layers, and optional custom WAV sounds).
    /// Zero external NuGet dependencies.
    /// </summary>
    public static class SlimeSkinService
    {
        public const string PackageExtension = ".slimeskin";
        private const long MaxPackageBytes = 300L * 1024 * 1024; // 300 MB (supports full high-res 18-state Paper-Doll skins)
        private const int MaxPackageEntries = 1000;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            WriteIndented = true
        };

        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".wav", ".json", ".txt", ".md"
        };

        private static readonly Regex SafeIdRegex = new(@"[^a-zA-Z0-9_\-]", RegexOptions.Compiled);

        public static string GetUserSkinsRoot()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Path.GetTempPath();
            }
            return Path.Combine(localAppData, "SlimeHelper", "Skins");
        }

        public static string SanitizeSkinId(string? raw)
        {
            string cleaned = SafeIdRegex.Replace((raw ?? "").Trim(), "-").Trim('-', '_');
            if (cleaned.Length > 48) cleaned = cleaned[..48];
            return string.IsNullOrWhiteSpace(cleaned) ? "custom-skin" : cleaned;
        }

        public static List<SlimeSkinDescriptor> DiscoverSkins(string appBaseDir, string? userSkinsRoot = null)
        {
            var byId = new Dictionary<string, SlimeSkinDescriptor>(StringComparer.OrdinalIgnoreCase);

            // 1. Built-in skins under <appBaseDir>/Images/<SkinName>
            string builtInRoot = Path.Combine(appBaseDir, "Images");
            if (Directory.Exists(builtInRoot))
            {
                foreach (string dir in Directory.GetDirectories(builtInRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    if (!ContainsAnySkinAsset(dir)) continue;
                    string folderName = Path.GetFileName(dir);
                    var manifest = LoadOrDefaultManifest(dir, folderName, isBuiltIn: true);
                    string displayName = folderName.Equals("Default", StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(manifest.Name, "Default", StringComparison.OrdinalIgnoreCase)
                        ? "Blue (Default)"
                        : manifest.Name;

                    byId[folderName] = new SlimeSkinDescriptor(
                        Id: folderName,
                        DisplayName: displayName,
                        DirectoryPath: dir,
                        IsBuiltIn: true,
                        Manifest: manifest);
                }
            }

            // 2. User-installed skins under %LOCALAPPDATA%\SlimeHelper\Skins\<SkinId>
            string customRoot = userSkinsRoot ?? GetUserSkinsRoot();
            if (Directory.Exists(customRoot))
            {
                foreach (string dir in Directory.GetDirectories(customRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    if (!ContainsAnySkinAsset(dir)) continue;
                    string folderName = Path.GetFileName(dir);
                    var manifest = LoadOrDefaultManifest(dir, folderName, isBuiltIn: false);
                    string id = string.IsNullOrWhiteSpace(manifest.Id) ? folderName : manifest.Id;
                    string name = string.IsNullOrWhiteSpace(manifest.Name) ? folderName : manifest.Name;

                    byId[id] = new SlimeSkinDescriptor(
                        Id: id,
                        DisplayName: name,
                        DirectoryPath: dir,
                        IsBuiltIn: false,
                        Manifest: manifest);
                }
            }

            return byId.Values
                .OrderBy(s => s.IsBuiltIn ? 0 : 1)
                .ThenBy(s => s.Id.Equals("Default", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static SlimeSkinDescriptor? FindSkin(string? skinId, string appBaseDir, string? userSkinsRoot = null)
        {
            var all = DiscoverSkins(appBaseDir, userSkinsRoot);
            if (all.Count == 0) return null;

            if (!string.IsNullOrWhiteSpace(skinId))
            {
                string target = skinId.Trim();
                var exact = all.FirstOrDefault(s =>
                    s.Id.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                    s.DisplayName.Equals(target, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }

            return all.FirstOrDefault(s => s.Id.Equals("Default", StringComparison.OrdinalIgnoreCase)) ?? all[0];
        }

        public static string? ResolveSoundPath(SlimeSkinDescriptor? skin, string soundFileName, string appBaseDir)
        {
            if (string.IsNullOrWhiteSpace(soundFileName)) return null;

            if (skin != null && Directory.Exists(skin.DirectoryPath))
            {
                // 1. Explicit manifest sound override
                if (skin.Manifest.Sounds != null &&
                    skin.Manifest.Sounds.TryGetValue(soundFileName, out string? relPath) &&
                    !string.IsNullOrWhiteSpace(relPath))
                {
                    string candidate = Path.GetFullPath(Path.Combine(skin.DirectoryPath, relPath));
                    string rootFull = Path.GetFullPath(skin.DirectoryPath) + Path.DirectorySeparatorChar;
                    if (candidate.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                    {
                        return candidate;
                    }
                }

                // 2. Conventional <skinDir>/Sounds/<soundFileName>
                string skinSound = Path.Combine(skin.DirectoryPath, "Sounds", soundFileName);
                if (File.Exists(skinSound)) return skinSound;
            }

            string defaultSound = Path.Combine(appBaseDir, "Sounds", soundFileName);
            return File.Exists(defaultSound) ? defaultSound : null;
        }

        /// <summary>
        /// Safely imports a .slimeskin (or .zip) archive into the user skins directory with Zip-Slip protection
        /// and strict file-extension filtering.
        /// </summary>
        public static (bool Success, string Message, SlimeSkinDescriptor? Skin) ImportPackage(
            string packagePath,
            string? userSkinsRoot = null)
        {
            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
            {
                return (false, "Skin package file was not found.", null);
            }

            string ext = Path.GetExtension(packagePath);
            if (!ext.Equals(PackageExtension, StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Unsupported file type '{ext}'. Expected a {PackageExtension} or .zip archive.", null);
            }

            var fileInfo = new FileInfo(packagePath);
            if (fileInfo.Length > MaxPackageBytes)
            {
                return (false, "Skin package exceeds the 300 MB safety limit.", null);
            }

            string customRoot = userSkinsRoot ?? GetUserSkinsRoot();
            Directory.CreateDirectory(customRoot);

            try
            {
                using var archive = ZipFile.OpenRead(packagePath);
                if (archive.Entries.Count == 0 || archive.Entries.Count > MaxPackageEntries)
                {
                    return (false, $"Skin package has an invalid entry count ({archive.Entries.Count}).", null);
                }

                // Detect optional single top-level folder inside the archive
                string stripPrefix = DetectCommonRootFolder(archive);

                // Read manifest.json if present
                SlimeSkinManifest? manifest = null;
                var manifestEntry = archive.Entries.FirstOrDefault(e =>
                {
                    string rel = StripPrefix(e.FullName, stripPrefix);
                    return rel.Equals("manifest.json", StringComparison.OrdinalIgnoreCase);
                });

                if (manifestEntry != null)
                {
                    using var sr = new StreamReader(manifestEntry.Open());
                    manifest = JsonSerializer.Deserialize<SlimeSkinManifest>(sr.ReadToEnd(), JsonOptions);
                }

                string fallbackName = Path.GetFileNameWithoutExtension(packagePath);
                manifest ??= new SlimeSkinManifest { Name = fallbackName };
                if (string.IsNullOrWhiteSpace(manifest.Name)) manifest.Name = fallbackName;
                manifest.Id = SanitizeSkinId(string.IsNullOrWhiteSpace(manifest.Id) ? manifest.Name : manifest.Id);

                string targetDir = Path.Combine(customRoot, manifest.Id);
                string stagingDir = Path.Combine(customRoot, $"{manifest.Id}.staging_{Guid.NewGuid():N}");
                string stagingDirFull = Path.GetFullPath(stagingDir) + Path.DirectorySeparatorChar;
                Directory.CreateDirectory(stagingDir);

                long totalExtractedBytes = 0;
                int extractedFiles = 0;

                try
                {
                    foreach (var entry in archive.Entries)
                    {
                        // Skip directory placeholders
                        if (string.IsNullOrEmpty(entry.Name)) continue;

                        string rel = StripPrefix(entry.FullName, stripPrefix).Replace('/', Path.DirectorySeparatorChar);
                        if (string.IsNullOrWhiteSpace(rel)) continue;

                        string entryExt = Path.GetExtension(entry.Name);
                        if (!AllowedExtensions.Contains(entryExt)) continue;

                        // Zip-Slip path traversal protection against staging root
                        string destPath = Path.GetFullPath(Path.Combine(stagingDir, rel));
                        if (!destPath.StartsWith(stagingDirFull, StringComparison.OrdinalIgnoreCase))
                        {
                            return (false, "Blocked unsafe skin archive (path traversal detected).", null);
                        }

                        totalExtractedBytes += entry.Length;
                        if (totalExtractedBytes > MaxPackageBytes)
                        {
                            return (false, "Skin package uncompressed size exceeds the 300 MB safety limit.", null);
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                        entry.ExtractToFile(destPath, overwrite: true);
                        extractedFiles++;
                    }

                    if (extractedFiles == 0 || !ContainsAnySkinAsset(stagingDir))
                    {
                        return (false, "Archive did not contain any valid state PNGs (e.g. IDLE/01.png or IDLE/Layers/base.png).", null);
                    }

                    // Write normalized manifest.json into staging before atomic swap
                    File.WriteAllText(
                        Path.Combine(stagingDir, "manifest.json"),
                        JsonSerializer.Serialize(manifest, JsonOptions));

                    // Only replace existing skin folder after full validation succeeds
                    if (Directory.Exists(targetDir))
                    {
                        Directory.Delete(targetDir, recursive: true);
                    }
                    Directory.Move(stagingDir, targetDir);
                }
                finally
                {
                    if (Directory.Exists(stagingDir))
                    {
                        try { Directory.Delete(stagingDir, recursive: true); } catch { }
                    }
                }

                var descriptor = new SlimeSkinDescriptor(
                    Id: manifest.Id,
                    DisplayName: manifest.Name,
                    DirectoryPath: targetDir,
                    IsBuiltIn: false,
                    Manifest: manifest);

                return (true, $"Imported skin '{descriptor.DisplayName}' (v{manifest.Version}).", descriptor);
            }
            catch (InvalidDataException)
            {
                return (false, "Invalid or corrupted .slimeskin ZIP archive.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Failed to import skin: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Packages an existing skin folder into a shareable .slimeskin ZIP archive (skipping backup files like *.PNG~).
        /// </summary>
        public static (bool Success, string Message) ExportPackage(SlimeSkinDescriptor skin, string outputPath)
        {
            if (skin == null || !Directory.Exists(skin.DirectoryPath))
            {
                return (false, "Source skin directory does not exist.");
            }

            try
            {
                string? outDir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
                if (File.Exists(outputPath)) File.Delete(outputPath);

                using var archive = ZipFile.Open(outputPath, ZipArchiveMode.Create);

                // Always include a clean manifest.json at the archive root
                var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
                using (var sw = new StreamWriter(manifestEntry.Open()))
                {
                    sw.Write(JsonSerializer.Serialize(skin.Manifest, JsonOptions));
                }

                string rootFull = Path.GetFullPath(skin.DirectoryPath);
                foreach (string file in Directory.GetFiles(rootFull, "*.*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(rootFull, file).Replace('\\', '/');
                    if (rel.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
                    string ext = Path.GetExtension(file);
                    if (!AllowedExtensions.Contains(ext)) continue;

                    archive.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                }

                return (true, $"Exported '{skin.DisplayName}' to {outputPath}");
            }
            catch (Exception ex)
            {
                return (false, $"Failed to export skin: {ex.Message}");
            }
        }

        public static (bool Success, string Message) DeleteUserSkin(string skinId, string? userSkinsRoot = null)
        {
            if (string.IsNullOrWhiteSpace(skinId)) return (false, "Skin ID is empty.");
            string customRoot = Path.GetFullPath(userSkinsRoot ?? GetUserSkinsRoot());
            string target = Path.GetFullPath(Path.Combine(customRoot, SanitizeSkinId(skinId)));

            if (!target.StartsWith(customRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Invalid skin path.");
            }
            if (!Directory.Exists(target))
            {
                return (false, "Custom skin was not found (built-in skins cannot be deleted).");
            }

            try
            {
                Directory.Delete(target, recursive: true);
                return (true, $"Deleted custom skin '{skinId}'.");
            }
            catch (Exception ex)
            {
                return (false, $"Could not delete skin: {ex.Message}");
            }
        }

        private static bool ContainsAnySkinAsset(string skinDir)
        {
            if (!Directory.Exists(skinDir)) return false;
            foreach (string stateDir in Directory.GetDirectories(skinDir))
            {
                string dirName = Path.GetFileName(stateDir);
                if (dirName.Equals("Sounds", StringComparison.OrdinalIgnoreCase)) continue;

                if (Directory.EnumerateFiles(stateDir, "*.png").Any()) return true;
                string layersDir = Path.Combine(stateDir, "Layers");
                if (Directory.Exists(layersDir) && Directory.EnumerateFiles(layersDir, "*.png").Any()) return true;
            }
            return false;
        }

        private static SlimeSkinManifest LoadOrDefaultManifest(string skinDir, string folderName, bool isBuiltIn)
        {
            string manifestPath = Path.Combine(skinDir, "manifest.json");
            if (File.Exists(manifestPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<SlimeSkinManifest>(File.ReadAllText(manifestPath), JsonOptions);
                    if (loaded != null)
                    {
                        if (string.IsNullOrWhiteSpace(loaded.Id)) loaded.Id = folderName;
                        if (string.IsNullOrWhiteSpace(loaded.Name)) loaded.Name = folderName;
                        return loaded;
                    }
                }
                catch { }
            }

            return new SlimeSkinManifest
            {
                Id = folderName,
                Name = folderName,
                Author = isBuiltIn ? "SlimeHelper Built-in" : "Community",
                Version = "1.0.0"
            };
        }

        private static string DetectCommonRootFolder(ZipArchive archive)
        {
            var topSegments = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .Select(e =>
                {
                    string norm = e.FullName.Replace('\\', '/').TrimStart('/');
                    int slash = norm.IndexOf('/');
                    return slash > 0 ? norm[..(slash + 1)] : "";
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (topSegments.Count == 1 && !string.IsNullOrEmpty(topSegments[0]))
            {
                // Only strip if the single top folder is NOT itself a state folder like "IDLE/"
                string folderName = topSegments[0].TrimEnd('/');
                string[] knownStates = ["IDLE", "BLINK", "BREAK", "CUTE", "DIRTY", "ERROR", "FUNNY", "HURRAY", "NOTES", "POKE", "PUSH", "SCARED", "SLEEP", "STREAK", "THINKING", "TIRED", "UNSURE", "WARNING", "SOUNDS"];
                if (!knownStates.Contains(folderName, StringComparer.OrdinalIgnoreCase))
                {
                    return topSegments[0];
                }
            }

            return "";
        }

        private static string StripPrefix(string fullName, string prefix)
        {
            string norm = fullName.Replace('\\', '/').TrimStart('/');
            if (!string.IsNullOrEmpty(prefix) && norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return norm[prefix.Length..];
            }
            return norm;
        }
    }
}
