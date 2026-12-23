using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MFGUnlockerGUI.Core
{
    /// <summary>
    /// Read-only lookups for the files the mod itself writes. Up to V1.7.3 they sit beside the game's program;
    /// from V1.8.0 the mod's first launch moves them into an MFG-Unlocker folder there. Both places are checked.
    /// </summary>
    public static class ModFiles
    {
        public const string FolderName = "MFG-Unlocker";
        public const string SettingsName = "RTXMFG-Universal.json";
        public const string StatusName = "RTXMFG-Universal.status.json";
        private const string LogPattern = "RTXMFG-*.log";

        private static IEnumerable<string> Places(string gameDir)
        {
            if (string.IsNullOrEmpty(gameDir)) return new string[0];
            return new[] { gameDir, Path.Combine(gameDir, FolderName) }.Where(Directory.Exists);
        }

        private static List<string> Existing(string gameDir, string name)
        {
            return Places(gameDir).Select(d => Path.Combine(d, name)).Where(File.Exists).ToList();
        }

        /// <summary>
        /// The settings files that exist, the one that counts first. That is the copy beside the game when there
        /// is one: older versions use it, and V1.8.0 and later put it in place of the folder's at the next launch.
        /// </summary>
        public static IReadOnlyList<string> Settings(string gameDir) { return Existing(gameDir, SettingsName); }

        public static IReadOnlyList<string> StatusFiles(string gameDir) { return Existing(gameDir, StatusName); }

        public static IReadOnlyList<string> Logs(string gameDir)
        {
            var found = new List<string>();
            foreach (var d in Places(gameDir))
            {
                try { found.AddRange(Directory.GetFiles(d, LogPattern)); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            return found;
        }

        /// <summary>The file's path as seen from the game's folder, e.g. "MFG-Unlocker\RTXMFG-Universal.json".</summary>
        public static string Relative(string gameDir, string file)
        {
            var inFolder = string.Equals(Path.GetDirectoryName(file), Path.Combine(gameDir, FolderName), StringComparison.OrdinalIgnoreCase);
            return inFolder ? Path.Combine(FolderName, Path.GetFileName(file)) : Path.GetFileName(file);
        }
    }
}
