using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;

namespace MFGUnlockerGUI.Core
{
    public class XessFile
    {
        /// <summary>Name in the game's RTXMFG-XeSS folder, e.g. "libxess_fg.dll".</summary>
        public string Name { get; set; }
        /// <summary>Path inside Intel's zip, e.g. "bin/libxess_fg.dll".</summary>
        public string ZipPath { get; set; }
        public string Sha256 { get; set; }
    }

    /// <summary>One pinned Intel XeSS SDK release: where it is and the fingerprints of the files MFG Unlocker needs.</summary>
    public class XessPackage
    {
        public string Version { get; set; }
        public string ZipUrl { get; set; }
        public string ZipSha256 { get; set; }
        public long ZipBytes { get; set; }
        public IReadOnlyList<XessFile> Files { get; set; }

        /// <summary>
        /// XeSS SDK 3.0.2, the version dashdogy's docs say is tested (docs/xemfg.md).
        /// Zip digest as published by GitHub; file fingerprints checked by hand on 2026-11-08.
        /// </summary>
        public static readonly XessPackage Default = new XessPackage
        {
            Version = "3.0.2",
            ZipUrl = "https://github.com/intel/xess/releases/download/v3.0.2/XeSS_SDK_3.0.2.zip",
            ZipSha256 = "88B8A373F30E33F3558A77A93E634F11B8132FC3047EA1A8EDEEAD32B8471990",
            ZipBytes = 76839749,
            Files = new[]
            {
                new XessFile { Name = "libxess_fg.dll", ZipPath = "bin/libxess_fg.dll", Sha256 = "EC5E0C65E075570C6EDE72618BB666D0BE0C2E10B2EA9762C0FE8CB8E375AB27" },
                new XessFile { Name = "libxell.dll", ZipPath = "bin/libxell.dll", Sha256 = "D2030DCD694FDA8F2EC7E044B13E6DB8F0B56D4BA9113A5EFAD334E3F3DED8C7" },
                new XessFile { Name = "LICENSE.txt", ZipPath = "LICENSE.txt", Sha256 = "784BE42C39A4A4D03CF85D88E15E59D75828FCA773CE45B8DBFFFBD7EAF208DF" }
            }
        };

        /// <summary>Every XeSS version this tool has ever placed. When Default moves on, keep the old one listed here.</summary>
        public static readonly IReadOnlyList<XessPackage> Known = new[] { Default };
    }

    /// <summary>
    /// Keeps one checked copy of Intel's XeSS files for XeMFG. Downloads only when asked (the user has agreed),
    /// only from Intel's GitHub release, and keeps nothing that fails its fingerprint.
    /// </summary>
    public class XessStore
    {
        public const string GameFolderName = "RTXMFG-XeSS";
        public const string LicenceUrl = "https://github.com/intel/xess/blob/main/LICENSE.txt";
        public const string XeMfgDocsUrl = "https://github.com/dashdogy/MFG-Unlocker/blob/main/docs/xemfg.md";

        /// <summary>What the user does in the game after the files are in place (from dashdogy's docs/xemfg.md).</summary>
        public const string XeMfgSteps = "To use XeMFG: start the game, press Backspace to open the mod's menu, tick \"XeMFG standalone\" and choose the MFG mode (2x to 6x, or Dynamic), then restart the game. "
            + "If the game has DLSS Frame Generation, turn it on in the game's settings (XeMFG takes it over). Otherwise turn on DLSS, XeSS or FSR 3.1 upscaling, and turn off the game's own FSR or XeSS frame generation.";
        public const string AmdHint = "AMD Radeon RX 7000/9000: Adrenalin 26.10.1 or newer gives smoother pacing.";
        public const string ArcHint = "Intel Arc: leave the frame generation override in Intel Graphics Software off or following the game.";

        private readonly AppPaths _paths;
        private readonly GitHubClient _gh;

        public XessStore(AppPaths p, GitHubClient g, XessPackage package = null)
        {
            _paths = p; _gh = g;
            Package = package ?? XessPackage.Default;
        }

        public XessPackage Package { get; private set; }

        public string Folder
        {
            get { return Path.Combine(_paths.Xess, Package.Version); }
        }

        public string PathOf(XessFile f)
        {
            return Path.Combine(Folder, f.Name);
        }

        /// <summary>True when every file is in the store and matches its fingerprint.</summary>
        public bool IsReady()
        {
            try { return Package.Files.All(f => File.Exists(PathOf(f)) && Same(Hashing.Sha256File(PathOf(f)), f.Sha256)); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// True when name/hash is one of this package's files, or of an earlier XeSS version this tool used
        /// (so files from an older version can still be checked and removed after an update).
        /// </summary>
        public bool IsOurs(string fileName, string sha256)
        {
            return new[] { Package }.Concat(XessPackage.Known).SelectMany(p => p.Files)
                .Any(f => string.Equals(f.Name, fileName, StringComparison.OrdinalIgnoreCase) && Same(sha256, f.Sha256));
        }

        /// <summary>Downloads Intel's zip, checks it, and keeps only the needed files. Throws (keeping nothing new) on any mismatch.</summary>
        public async Task DownloadAsync()
        {
            Directory.CreateDirectory(_paths.Xess);
            var incoming = Path.Combine(_paths.Xess, ".incoming");
            try
            {
                if (Directory.Exists(incoming)) Directory.Delete(incoming, true);
                Directory.CreateDirectory(incoming);

                var zipBytes = await _gh.DownloadAsync(Package.ZipUrl).ConfigureAwait(false);
                if (!Same(Hashing.Sha256Bytes(zipBytes), Package.ZipSha256))
                    throw new InvalidDataException("Intel's download does not match its published fingerprint, so it was not used.");

                using (var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
                    foreach (var f in Package.Files)
                    {
                        var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), f.ZipPath, StringComparison.OrdinalIgnoreCase));
                        if (entry == null) throw new InvalidDataException("Intel's download does not contain " + f.ZipPath + ".");
                        var dest = Path.Combine(incoming, f.Name);
                        using (var src = entry.Open())
                        using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
                            src.CopyTo(dst);
                        if (!Same(Hashing.Sha256File(dest), f.Sha256))
                            throw new InvalidDataException(f.Name + " does not match its expected fingerprint, so it was not used.");
                    }

                var final = Folder;
                if (Directory.Exists(final)) Directory.Delete(final, true);   // only ever our own store folder
                Directory.Move(incoming, final);
            }
            finally
            {
                try { if (Directory.Exists(incoming)) Directory.Delete(incoming, true); } catch { }
            }
        }

        private static bool Same(string a, string b)
        {
            return !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
