using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CommonPluginsShared;
using CommonPluginsShared.Extensions;
using Playnite.SDK;

namespace GameActivity.Services
{
    /// <summary>
    /// Result of resolving a Source icon: optional image path and glyph fallback.
    /// </summary>
    public sealed class SourceIconResolution
    {
        /// <summary>
        /// Absolute path to a custom or platform image file; empty when only a glyph is available.
        /// </summary>
        public string IconPath { get; set; }

        /// <summary>
        /// Glyph from <see cref="TransformIcon"/>, or a 1–2 letter compact label when no glyph exists.
        /// </summary>
        public string IconText { get; set; }

        /// <summary>
        /// True when <see cref="IconPath"/> comes from a file under <c>Images/Sources</c>.
        /// </summary>
        public bool IsCustomFile { get; set; }

        /// <summary>
        /// True when <see cref="IconText"/> is a compact initials fallback (not an icon-font glyph).
        /// </summary>
        public bool IsCompactFallback { get; set; }
    }

    /// <summary>
    /// Single Source icon resolver: plugin custom file, then Playnite platform icon, then glyph.
    /// Custom files live under <c>&lt;PluginUserDataPath&gt;/Images/Sources/&lt;exact name&gt;</c>
    /// (case-insensitive stem) with extensions <c>.png</c>, <c>.jpg</c>, <c>.jpeg</c>, <c>.ico</c>.
    /// </summary>
    public static class SourceIconResolver
    {
        private static readonly string[] AllowedExtensions = { ".png", ".jpg", ".jpeg", ".ico" };
        private static readonly object CustomMissLogLock = new object();
        private static readonly HashSet<string> LoggedCustomMissSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _loggedCustomDirectoryMissing;

        private static ILogger Logger => LogManager.GetLogger();
        private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

        /// <summary>
        /// Absolute directory that stores custom Source icon files.
        /// </summary>
        public static string CustomIconsDirectory
        {
            get
            {
                string root = PluginDatabase?.Paths?.PluginUserDataPath;
                if (root.IsNullOrEmpty())
                {
                    return string.Empty;
                }

                return Path.Combine(root, "Images", "Sources");
            }
        }

        /// <summary>
        /// Resolves the image path and glyph for a Source name.
        /// Order: custom file → platform icon → glyph text.
        /// </summary>
        /// <param name="sourceName">Exact Source display name.</param>
        /// <param name="returnDefaultGlyph">
        /// When true, unknown Sources fall back to the Playnite glyph
        /// (same as <see cref="TransformIcon.Get(string, bool, bool)"/> <c>returnDefault</c>).
        /// </param>
        /// <returns>Never null; paths and text may be empty.</returns>
        public static SourceIconResolution Resolve(string sourceName, bool returnDefaultGlyph = false)
        {
            if (sourceName.IsNullOrEmpty())
            {
                return new SourceIconResolution
                {
                    IconPath = string.Empty,
                    IconText = string.Empty,
                    IsCustomFile = false,
                    IsCompactFallback = false
                };
            }

            string customPath = TryFindCustomFile(sourceName);
            string platformPath = customPath.IsNullOrEmpty()
                ? PlayniteTools.GetPlatformIcon(sourceName)
                : string.Empty;
            string iconPath = !customPath.IsNullOrEmpty()
                ? customPath
                : (platformPath ?? string.Empty);

            string glyphOrName = TransformIcon.Get(sourceName, returnDefault: returnDefaultGlyph);
            bool hasRealGlyph = !glyphOrName.IsNullOrEmpty()
                && !string.Equals(glyphOrName, sourceName, StringComparison.OrdinalIgnoreCase);

            if (hasRealGlyph)
            {
                return new SourceIconResolution
                {
                    IconPath = iconPath,
                    IconText = glyphOrName,
                    IsCustomFile = !customPath.IsNullOrEmpty(),
                    IsCompactFallback = false
                };
            }

            return new SourceIconResolution
            {
                IconPath = iconPath,
                IconText = GetCompactFallbackLabel(sourceName),
                IsCustomFile = !customPath.IsNullOrEmpty(),
                IsCompactFallback = true
            };
        }

        /// <summary>
        /// Builds a short uppercase label (1–2 letters) from a Source name when no icon or glyph exists.
        /// Multi-word names use the first letter of the first two words; a single word uses its first 1–2 letters.
        /// </summary>
        /// <param name="sourceName">Source display name.</param>
        /// <returns>Never null; <c>?</c> when no letter can be derived.</returns>
        public static string GetCompactFallbackLabel(string sourceName)
        {
            if (sourceName.IsNullOrEmpty())
            {
                return "?";
            }

            char[] separators = { ' ', '-', '_', '.', ':', '/', '\\', '(', ')', '[', ']', '+', '&' };
            string[] parts = sourceName.Split(separators, StringSplitOptions.RemoveEmptyEntries);
            StringBuilder initials = new StringBuilder(2);

            for (int i = 0; i < parts.Length && initials.Length < 2; i++)
            {
                string part = parts[i];
                for (int c = 0; c < part.Length; c++)
                {
                    if (char.IsLetter(part[c]))
                    {
                        initials.Append(char.ToUpperInvariant(part[c]));
                        break;
                    }
                }
            }

            if (initials.Length >= 2)
            {
                return initials.ToString();
            }

            if (initials.Length == 1 && parts.Length == 1)
            {
                // Single word: add a second letter from the same word when present.
                string part = parts[0];
                bool skippedFirstLetter = false;
                for (int c = 0; c < part.Length; c++)
                {
                    if (!char.IsLetter(part[c]))
                    {
                        continue;
                    }

                    if (!skippedFirstLetter)
                    {
                        skippedFirstLetter = true;
                        continue;
                    }

                    initials.Append(char.ToUpperInvariant(part[c]));
                    break;
                }
            }

            if (initials.Length > 0)
            {
                return initials.ToString();
            }

            // No letters: take up to two non-whitespace characters.
            StringBuilder fallback = new StringBuilder(2);
            for (int i = 0; i < sourceName.Length && fallback.Length < 2; i++)
            {
                char ch = sourceName[i];
                if (!char.IsWhiteSpace(ch))
                {
                    fallback.Append(char.ToUpperInvariant(ch));
                }
            }

            return fallback.Length > 0 ? fallback.ToString() : "?";
        }

        /// <summary>
        /// True when <paramref name="iconText"/> is the compact initials fallback for <paramref name="sourceName"/>.
        /// </summary>
        public static bool IsCompactFallbackText(string iconText, string sourceName)
        {
            if (iconText.IsNullOrEmpty())
            {
                return true;
            }

            if (!sourceName.IsNullOrEmpty()
                && string.Equals(iconText, sourceName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return string.Equals(iconText, GetCompactFallbackLabel(sourceName), StringComparison.Ordinal);
        }

        /// <summary>
        /// Copies <paramref name="sourceFilePath"/> into <see cref="CustomIconsDirectory"/> as
        /// <c>&lt;sourceName&gt;.&lt;ext&gt;</c>, replacing any existing custom file for that name.
        /// </summary>
        /// <param name="sourceName">Exact Source / Platform display name (file stem).</param>
        /// <param name="sourceFilePath">User-selected image path (.png / .jpg / .jpeg / .ico).</param>
        /// <returns><c>true</c> when the file was written.</returns>
        public static bool TrySaveCustomFile(string sourceName, string sourceFilePath)
        {
            if (sourceName.IsNullOrEmpty() || sourceFilePath.IsNullOrEmpty() || !File.Exists(sourceFilePath))
            {
                return false;
            }

            string extension = Path.GetExtension(sourceFilePath);
            if (!IsAllowedExtension(extension))
            {
                Logger.Warn($"[SourceIcons][save] rejectedExtension source=\"{sourceName}\"");
                return false;
            }

            string directory = CustomIconsDirectory;
            if (directory.IsNullOrEmpty())
            {
                Logger.Warn($"[SourceIcons][save] noUserDataPath source=\"{sourceName}\"");
                return false;
            }

            try
            {
                Directory.CreateDirectory(directory);
                TryDeleteCustomFiles(sourceName);
                string destination = Path.Combine(directory, sourceName + extension.ToLowerInvariant());
                File.Copy(sourceFilePath, destination, overwrite: true);
                ClearCustomMissCache(sourceName);
                Common.LogDebug($"[SourceIcons][save] ok source=\"{sourceName}\" ext={extension.ToLowerInvariant()}");
                return true;
            }
            catch (IOException ex)
            {
                Logger.Warn(ex, $"[SourceIcons][save] failed source=\"{sourceName}\"");
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Warn(ex, $"[SourceIcons][save] denied source=\"{sourceName}\"");
                return false;
            }
        }

        /// <summary>
        /// Deletes custom icon files for <paramref name="sourceName"/> under <see cref="CustomIconsDirectory"/>.
        /// </summary>
        /// <param name="sourceName">Exact Source / Platform display name (file stem).</param>
        /// <returns><c>true</c> when at least one file was removed.</returns>
        public static bool TryDeleteCustomFiles(string sourceName)
        {
            if (sourceName.IsNullOrEmpty())
            {
                return false;
            }

            string directory = CustomIconsDirectory;
            if (directory.IsNullOrEmpty() || !Directory.Exists(directory))
            {
                return false;
            }

            bool removed = false;
            try
            {
                for (int i = 0; i < AllowedExtensions.Length; i++)
                {
                    string candidate = Path.Combine(directory, sourceName + AllowedExtensions[i]);
                    if (File.Exists(candidate))
                    {
                        File.Delete(candidate);
                        removed = true;
                    }
                }

                foreach (string filePath in Directory.EnumerateFiles(directory))
                {
                    string extension = Path.GetExtension(filePath);
                    if (!IsAllowedExtension(extension))
                    {
                        continue;
                    }

                    string stem = Path.GetFileNameWithoutExtension(filePath);
                    if (!string.Equals(stem, sourceName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    File.Delete(filePath);
                    removed = true;
                }
            }
            catch (IOException ex)
            {
                Logger.Warn(ex, $"[SourceIcons][reset] failed source=\"{sourceName}\"");
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Warn(ex, $"[SourceIcons][reset] denied source=\"{sourceName}\"");
                return false;
            }

            if (removed)
            {
                ClearCustomMissCache(sourceName);
                Common.LogDebug($"[SourceIcons][reset] ok source=\"{sourceName}\"");
            }

            return removed;
        }

        /// <summary>
        /// Looks up a custom icon file for <paramref name="sourceName"/> under <see cref="CustomIconsDirectory"/>.
        /// </summary>
        /// <param name="sourceName">Exact Source name (stem match is case-insensitive).</param>
        /// <returns>Absolute file path, or empty when none matches.</returns>
        public static string TryFindCustomFile(string sourceName)
        {
            if (sourceName.IsNullOrEmpty())
            {
                return string.Empty;
            }

            string directory = CustomIconsDirectory;
            if (directory.IsNullOrEmpty())
            {
                return string.Empty;
            }

            if (!Directory.Exists(directory))
            {
                LogCustomDirectoryMissingOnce(directory);
                return string.Empty;
            }

            for (int i = 0; i < AllowedExtensions.Length; i++)
            {
                string candidate = Path.Combine(directory, sourceName + AllowedExtensions[i]);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(directory))
                {
                    string extension = Path.GetExtension(filePath);
                    if (!IsAllowedExtension(extension))
                    {
                        continue;
                    }

                    string stem = Path.GetFileNameWithoutExtension(filePath);
                    if (string.Equals(stem, sourceName, StringComparison.OrdinalIgnoreCase))
                    {
                        return filePath;
                    }
                }
            }
            catch (IOException ex)
            {
                // Recoverable: platform icon / glyph still apply.
                Logger.Warn(ex, "[SourceIcons][resolve] enumerateFailed folder=Images/Sources");
                return string.Empty;
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Warn(ex, "[SourceIcons][resolve] enumerateDenied folder=Images/Sources");
                return string.Empty;
            }

            LogCustomMissOnce(sourceName);
            return string.Empty;
        }

        private static bool IsAllowedExtension(string extension)
        {
            if (extension.IsNullOrEmpty())
            {
                return false;
            }

            for (int i = 0; i < AllowedExtensions.Length; i++)
            {
                if (string.Equals(extension, AllowedExtensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Clears the one-shot custom-miss log cache for <paramref name="sourceName"/> after save/reset.
        /// </summary>
        private static void ClearCustomMissCache(string sourceName)
        {
            if (sourceName.IsNullOrEmpty())
            {
                return;
            }

            lock (CustomMissLogLock)
            {
                LoggedCustomMissSources.Remove(sourceName);
            }
        }

        /// <summary>
        /// One Debug line per Source when <c>Images/Sources</c> exists but has no matching file (no per-point spam).
        /// </summary>
        private static void LogCustomMissOnce(string sourceName)
        {
            lock (CustomMissLogLock)
            {
                if (!LoggedCustomMissSources.Add(sourceName))
                {
                    return;
                }
            }

            Common.LogDebug($"[SourceIcons][resolve] customMiss source=\"{sourceName}\"");
        }

        /// <summary>
        /// One Debug line for the whole session when the custom icons directory is absent.
        /// Absolute path omitted (user profile segment).
        /// </summary>
        private static void LogCustomDirectoryMissingOnce(string directory)
        {
            if (directory.IsNullOrEmpty())
            {
                return;
            }

            lock (CustomMissLogLock)
            {
                if (_loggedCustomDirectoryMissing)
                {
                    return;
                }

                _loggedCustomDirectoryMissing = true;
            }

            Common.LogDebug("[SourceIcons][resolve] customDirMissing folder=Images/Sources");
        }
    }
}
