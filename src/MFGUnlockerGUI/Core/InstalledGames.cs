using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MFGUnlockerGUI.Core
{
    /// <summary>A game as a launcher records it. The folder may no longer exist.</summary>
    public class InstalledGame
    {
        public string Name { get; set; }
        public string Root { get; set; }
    }

    /// <summary>An installed game that is on dashdogy's list and really has a game program in its folder.</summary>
    public class DetectedGame
    {
        public string Title { get; set; }
        public string Root { get; set; }
    }

    /// <summary>
    /// Finds installed games by reading the launchers' own records. Read-only, and nothing leaves the PC.
    /// Records that are missing or broken are skipped, never an error.
    /// </summary>
    public static class InstalledGames
    {
        // ---------- which games to show ----------

        /// <summary>
        /// The installed games that are on the list. Left out: folders without a game program (launchers leave records
        /// behind), and games that never had DLSS, which need a folder this tool doesn't add yet.
        /// </summary>
        public static List<DetectedGame> OnList(IEnumerable<InstalledGame> installed, CompatibilityTable table)
        {
            var found = new List<DetectedGame>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in installed ?? new InstalledGame[0])
            {
                var root = g == null ? null : CleanRoot(g.Root);
                if (root == null || seen.Contains(root)) continue;
                var entry = table.Games.FirstOrDefault(e => !e.NeverHadDlss && (SameGame(g.Name, e) || SameGame(Path.GetFileName(root), e)));
                if (entry == null || !Directory.Exists(root) || ExeLocator.FindCandidates(root).Count == 0) continue;
                seen.Add(root);
                found.Add(new DetectedGame { Title = entry.Title, Root = root });
            }
            return found;
        }

        // Words a store adds to a name without it being a different game.
        private static readonly HashSet<string> EditionWords = new HashSet<string>
        {
            "edition", "deluxe", "premium", "ultimate", "gold", "goty", "game", "of", "the", "year", "complete", "definitive",
            "standard", "digital", "collector", "collectors", "director", "directors", "s", "cut", "anniversary", "remaster", "remastered", "enhanced"
        };

        // Things that share a game's name but aren't the game.
        private static readonly HashSet<string> NotTheGame = new HashSet<string>
        {
            "demo", "benchmark", "redkit", "sdk", "editor", "toolkit", "tool", "tools", "server", "soundtrack", "artbook", "beta", "playtest"
        };

        /// <summary>
        /// Stricter than CompatibilityTable.Find, because nobody has looked at the folder: the same name, or the listed
        /// name followed only by edition words. A listed name that ends in a number may be followed by a subtitle
        /// ("The Witcher 3: Wild Hunt"); otherwise extra words mean another game ("God of War Ragnarök").
        /// </summary>
        public static bool SameGame(string name, CompatEntry e)
        {
            var have = CompatibilityTable.Tokens(name);
            var want = CompatibilityTable.Tokens(e.Title);
            if (have.Length == 0 || want.Length == 0) return false;
            if (CompatibilityTable.Normalize(name) == CompatibilityTable.Normalize(e.Title)) return true;
            if (want.Length < 2 || have.Length <= want.Length || !have.Take(want.Length).SequenceEqual(want)) return false;
            var rest = have.Skip(want.Length).ToList();
            if (rest.Any(NotTheGame.Contains)) return false;
            return want[want.Length - 1].All(char.IsDigit) || rest.All(EditionWords.Contains);
        }

        /// <summary>A full local folder path without a trailing slash, or null when it can't be one game's folder.</summary>
        private static string CleanRoot(string path)
        {
            try
            {
                path = (path ?? "").Trim().Trim('"').Trim();
                if (path.Length < 4 || !char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return null;
                var full = Path.GetFullPath(path).TrimEnd('\\', '/');
                return full.Length > 3 ? full : null;   // never a whole drive
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is System.Security.SecurityException) { return null; }
        }

        // ---------- the launchers' records ----------

        /// <summary>Everything the launchers and Windows record as installed on this PC.</summary>
        public static List<InstalledGame> All()
        {
            var all = new List<InstalledGame>();
            Action<Func<List<InstalledGame>>> add = read => { try { all.AddRange(read()); } catch { /* skip this launcher */ } };
            add(() => Steam(ReadValue(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamPath")));
            add(Gog);
            add(() => Epic(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests")));
            add(() => Xbox(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name)));
            add(WindowsPrograms);   // Battle.net, EA, Ubisoft, Rockstar and others
            return all;
        }

        private static readonly Regex VdfPair = new Regex("\"((?:[^\"\\\\]|\\\\.)*)\"[ \\t]+\"((?:[^\"\\\\]|\\\\.)*)\"");

        private static IEnumerable<string> VdfValues(string file, string key)
        {
            string text;
            try { text = File.ReadAllText(file); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { yield break; }
            foreach (Match m in VdfPair.Matches(text))
                if (string.Equals(m.Groups[1].Value, key, StringComparison.OrdinalIgnoreCase))
                    yield return Regex.Replace(m.Groups[2].Value, @"\\(.)", "$1");
        }

        private static string[] Files(string dir, string pattern)
        {
            try { return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : new string[0]; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new string[0]; }
        }

        public static List<InstalledGame> Steam(string steamPath)
        {
            var games = new List<InstalledGame>();
            if (string.IsNullOrEmpty(steamPath)) return games;
            var libraries = new List<string> { steamPath };
            libraries.AddRange(VdfValues(Path.Combine(steamPath, @"steamapps\libraryfolders.vdf"), "path"));
            foreach (var lib in libraries.Select(CleanRoot).Where(l => l != null).Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var manifest in Files(Path.Combine(lib, "steamapps"), "appmanifest_*.acf"))
                {
                    var name = VdfValues(manifest, "name").FirstOrDefault();
                    var dir = VdfValues(manifest, "installdir").FirstOrDefault();
                    if (!string.IsNullOrEmpty(dir) && dir.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                        games.Add(new InstalledGame { Name = name, Root = Path.Combine(lib, @"steamapps\common", dir) });
                }
            return games;
        }

        [DataContract]
        internal class EpicManifest
        {
            [DataMember(Name = "DisplayName")] public string DisplayName { get; set; }
            [DataMember(Name = "InstallLocation")] public string InstallLocation { get; set; }
        }

        public static List<InstalledGame> Epic(string manifestDir)
        {
            var games = new List<InstalledGame>();
            foreach (var file in Files(manifestDir, "*.item"))
            {
                try
                {
                    using (var fs = File.OpenRead(file))
                    {
                        var m = (EpicManifest)new DataContractJsonSerializer(typeof(EpicManifest)).ReadObject(fs);
                        if (m != null) games.Add(new InstalledGame { Name = m.DisplayName, Root = m.InstallLocation });
                    }
                }
                catch (Exception ex) when (ex is SerializationException || ex is IOException || ex is UnauthorizedAccessException) { }
            }
            return games;
        }

        /// <summary>
        /// Each drive the Xbox app uses has a .GamingRoot file: "RGBX", a count, then the folder names (UTF-16, each
        /// ending in a zero). A game is in Name\Content there.
        /// </summary>
        public static List<InstalledGame> Xbox(IEnumerable<string> driveRoots)
        {
            var games = new List<InstalledGame>();
            foreach (var drive in driveRoots)
            {
                try
                {
                    var file = Path.Combine(drive, ".GamingRoot");
                    if (!File.Exists(file)) continue;
                    var b = File.ReadAllBytes(file);
                    if (b.Length <= 8 || Encoding.ASCII.GetString(b, 0, 4) != "RGBX") continue;
                    foreach (var folder in Encoding.Unicode.GetString(b, 8, b.Length - 8).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var root = Path.Combine(drive, folder);
                        if (!Directory.Exists(root)) continue;
                        foreach (var game in Directory.GetDirectories(root))
                        {
                            var content = Path.Combine(game, "Content");
                            if (Directory.Exists(content)) games.Add(new InstalledGame { Name = Path.GetFileName(game), Root = content });
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { }
            }
            return games;
        }

        private static List<InstalledGame> Gog()
        {
            return FromSubKeys(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\GOG.com\Games", "gameName", "path");
        }

        private static List<InstalledGame> WindowsPrograms()
        {
            const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            var games = FromSubKeys(RegistryHive.LocalMachine, RegistryView.Registry64, key, "DisplayName", "InstallLocation");
            games.AddRange(FromSubKeys(RegistryHive.LocalMachine, RegistryView.Registry32, key, "DisplayName", "InstallLocation"));
            games.AddRange(FromSubKeys(RegistryHive.CurrentUser, RegistryView.Default, key, "DisplayName", "InstallLocation"));
            return games;
        }

        private static List<InstalledGame> FromSubKeys(RegistryHive hive, RegistryView view, string path, string nameValue, string rootValue)
        {
            var games = new List<InstalledGame>();
            using (var b = RegistryKey.OpenBaseKey(hive, view))
            using (var k = b.OpenSubKey(path))
            {
                if (k == null) return games;
                foreach (var sub in k.GetSubKeyNames())
                {
                    try
                    {
                        using (var s = k.OpenSubKey(sub))
                        {
                            var root = s == null ? null : s.GetValue(rootValue) as string;
                            if (!string.IsNullOrWhiteSpace(root)) games.Add(new InstalledGame { Name = s.GetValue(nameValue) as string, Root = root });
                        }
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) { }
                }
            }
            return games;
        }

        private static string ReadValue(RegistryHive hive, RegistryView view, string path, string value)
        {
            using (var b = RegistryKey.OpenBaseKey(hive, view))
            using (var k = b.OpenSubKey(path))
                return k == null ? null : k.GetValue(value) as string;
        }
    }
}
