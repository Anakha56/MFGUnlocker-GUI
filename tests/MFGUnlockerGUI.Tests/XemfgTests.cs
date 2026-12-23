using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using MFGUnlockerGUI.Core;
using MFGUnlockerGUI.Tests.Fixtures;
using Xunit;

namespace MFGUnlockerGUI.Tests
{
    /// <summary>XeMFG standalone: card detection, Intel's XeSS files (download, install, remove) and upscaler detection.</summary>
    public class XemfgTests : IDisposable
    {
        private const string ZipUrl = "https://github.com/intel/xess/releases/download/v9.9.9/XeSS_SDK_9.9.9.zip";
        private readonly string _tmp = Path.Combine(Path.GetTempPath(), "MFGUnlockerGUI-test-" + Guid.NewGuid().ToString("N"));
        private readonly AppPaths _paths;
        private readonly FakeGame _game = FakeGame.Create();
        private readonly string _exe;

        public XemfgTests()
        {
            Directory.CreateDirectory(_tmp);
            _paths = new AppPaths(Path.Combine(_tmp, "app"));
            _game.File("Game.exe");
            _exe = _game.Path_("Game.exe");
        }

        public void Dispose()
        {
            _game.Dispose();
            try { Directory.Delete(_tmp, true); } catch { }
        }

        private static string Hash(string text) { return Hashing.Sha256Bytes(Encoding.ASCII.GetBytes(text)); }

        private static readonly string[][] Content =
        {
            new[] { "libxess_fg.dll", "bin/libxess_fg.dll", "FG-BYTES" },
            new[] { "libxell.dll", "bin/libxell.dll", "XELL-BYTES" },
            new[] { "LICENSE.txt", "LICENSE.txt", "INTEL-LICENCE" }
        };

        private static byte[] MakeZip(bool dropXell = false, bool tamperFg = false)
        {
            using (var ms = new MemoryStream())
            {
                using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    foreach (var c in Content)
                    {
                        if (dropXell && c[0] == "libxell.dll") continue;
                        var e = z.CreateEntry(c[1]);
                        using (var w = new StreamWriter(e.Open(), Encoding.ASCII))
                            w.Write(tamperFg && c[0] == "libxess_fg.dll" ? "EVIL" : c[2]);
                    }
                    using (var w = new StreamWriter(z.CreateEntry("bin/libxess.dll").Open())) w.Write("NOT NEEDED");
                }
                return ms.ToArray();
            }
        }

        private static XessPackage Pkg(byte[] zip)
        {
            return new XessPackage
            {
                Version = "9.9.9", ZipUrl = ZipUrl, ZipSha256 = Hashing.Sha256Bytes(zip), ZipBytes = zip.Length,
                Files = Content.Select(c => new XessFile { Name = c[0], ZipPath = c[1], Sha256 = Hash(c[2]) }).ToList()
            };
        }

        private XessStore Store(byte[] served, XessPackage pkg = null)
        {
            pkg = pkg ?? Pkg(served);
            var http = new FakeHttpHandler().Add(pkg.ZipUrl, served);
            return new XessStore(_paths, new GitHubClient(http), pkg);
        }

        private void MakeTemplate()
        {
            var dir = Path.Combine(_paths.Templates, "v1");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, TemplateStore.DllName), "DLL-ONE");
            var info = new TemplateInfo { Tag = "v1", PublishedUtc = DateTime.UtcNow, Sha256 = Hash("DLL-ONE") };
            using (var fs = new FileStream(Path.Combine(dir, "template.json"), FileMode.Create))
                new DataContractJsonSerializer(typeof(TemplateInfo)).WriteObject(fs, info);
        }

        /// <summary>Mod installed as version.dll, store downloaded and ready.</summary>
        private Installer Ready(out StateStore state)
        {
            MakeTemplate();
            var zip = MakeZip();
            var xess = Store(zip);
            xess.DownloadAsync().GetAwaiter().GetResult();
            state = new StateStore(_paths);
            var inst = new Installer(state, new BackupManager(_paths, state.Settings), new TemplateStore(_paths, null), p => false, xess);
            Assert.True(inst.Install(_game.Root, _exe, _game.Root, "version.dll").Ok);
            return inst;
        }

        private string XeDir { get { return Path.Combine(_game.Root, XessStore.GameFolderName); } }

        // ---------- cards ----------

        [Theory]
        [InlineData("AMD Radeon RX 7800 XT", GpuClass.AmdRadeonRx)]
        [InlineData("AMD Radeon(TM) RX 6600", GpuClass.AmdRadeonRx)]
        [InlineData("Intel(R) Arc(TM) B580 Graphics", GpuClass.IntelArc)]
        [InlineData("Intel(R) Arc(TM) A770 Graphics", GpuClass.IntelArc)]
        [InlineData("AMD Radeon(TM) Graphics", GpuClass.Unsupported)]
        [InlineData("Intel(R) Iris(R) Xe Graphics", GpuClass.Unsupported)]
        [InlineData("Intel(R) UHD Graphics 770", GpuClass.Unsupported)]
        [InlineData("NVIDIA GeForce GTX 1660 SUPER", GpuClass.Unsupported)]
        public void Classify_AmdAndIntelCards(string name, GpuClass expected)
        {
            Assert.Equal(expected, SystemInfo.Classify(new[] { name }));
        }

        [Fact]
        public void Classify_RtxWinsOverAmdOrIntel()
        {
            Assert.Equal(GpuClass.NvidiaRtx20to40, SystemInfo.Classify(new[] { "AMD Radeon RX 6800", "NVIDIA GeForce RTX 3090" }));
            Assert.Equal(GpuClass.NvidiaRtx20to40, SystemInfo.Classify(new[] { "Intel(R) Arc(TM) Graphics", "NVIDIA GeForce RTX 4070 Laptop GPU" }));
            Assert.Equal(GpuClass.AmdRadeonRx, SystemInfo.Classify(new[] { "Intel(R) UHD Graphics 770", "AMD Radeon RX 7900 XTX" }));
        }

        [Fact]
        public void XeOnly_IsAmdAndIntel()
        {
            Assert.True(SystemInfo.IsXeMfgOnly(GpuClass.AmdRadeonRx));
            Assert.True(SystemInfo.IsXeMfgOnly(GpuClass.IntelArc));
            Assert.False(SystemInfo.IsXeMfgOnly(GpuClass.NvidiaRtx20to40));
            Assert.False(SystemInfo.IsXeMfgOnly(GpuClass.Unsupported));
            Assert.Contains("untested on AMD", SystemInfo.Describe(GpuClass.AmdRadeonRx));
        }

        // ---------- pinned package ----------

        [Fact]
        public void DefaultPackage_IsIntels302_OnTheAllowlist()
        {
            var p = XessPackage.Default;
            Assert.Equal("3.0.2", p.Version);
            Assert.True(GitHubClient.IsAllowed(p.ZipUrl));
            Assert.Equal(new[] { "libxess_fg.dll", "libxell.dll", "LICENSE.txt" }, p.Files.Select(f => f.Name).ToArray());
            Assert.All(p.Files.Select(f => f.Sha256).Concat(new[] { p.ZipSha256 }), h => Assert.Matches("^[0-9A-F]{64}$", h));
        }

        [Fact]
        public void Allowlist_OnlyIntelsXessReleases()
        {
            Assert.True(GitHubClient.IsAllowed(ZipUrl));
            Assert.False(GitHubClient.IsAllowed("https://github.com/intel/other/releases/download/v1/x.zip"));
            Assert.False(GitHubClient.IsAllowed("https://github.com/someone/xess/releases/download/v1/x.zip"));
            Assert.False(GitHubClient.IsAllowed("http://github.com/intel/xess/releases/download/v1/x.zip"));
        }

        /// <summary>Opt-in: set MFGUG_XESS_ZIP to a local copy of Intel's XeSS_SDK_3.0.2.zip to check the pinned fingerprints against the real kit.</summary>
        [Fact]
        public async Task RealIntelZip_MatchesPinnedPackage()
        {
            var path = Environment.GetEnvironmentVariable("MFGUG_XESS_ZIP") ?? "";
            if (path.Length == 0 || !File.Exists(path)) return;   // not set: nothing to check here
            var store = Store(File.ReadAllBytes(path), XessPackage.Default);
            await store.DownloadAsync();
            Assert.True(store.IsReady());
        }

        // ---------- download ----------

        [Fact]
        public async Task Download_KeepsOnlyTheCheckedFiles()
        {
            var store = Store(MakeZip());
            Assert.False(store.IsReady());
            await store.DownloadAsync();
            Assert.True(store.IsReady());
            Assert.Equal(new[] { "LICENSE.txt", "libxell.dll", "libxess_fg.dll" },
                Directory.GetFiles(store.Folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public async Task Download_WrongZipFingerprint_KeepsNothing()
        {
            var good = MakeZip();
            var store = Store(MakeZip(tamperFg: true), Pkg(good));
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() => store.DownloadAsync());
            Assert.Contains("fingerprint", ex.Message);
            Assert.False(store.IsReady());
            Assert.False(Directory.Exists(store.Folder));
        }

        [Fact]
        public async Task Download_FileFingerprintWrong_KeepsNothing()
        {
            var bad = MakeZip(tamperFg: true);
            var pkg = Pkg(MakeZip());
            pkg.ZipSha256 = Hashing.Sha256Bytes(bad);   // zip "matches", but the file inside doesn't
            var store = Store(bad, pkg);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.DownloadAsync());
            Assert.False(store.IsReady());
        }

        [Fact]
        public async Task Download_MissingFile_Throws()
        {
            var zip = MakeZip(dropXell: true);
            var store = Store(zip);
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() => store.DownloadAsync());
            Assert.Contains("libxell.dll", ex.Message);
        }

        [Fact]
        public void Store_TamperedAfterDownload_IsNotReady()
        {
            var store = Store(MakeZip());
            store.DownloadAsync().GetAwaiter().GetResult();
            File.WriteAllText(store.PathOf(store.Package.Files[0]), "CHANGED");
            Assert.False(store.IsReady());
        }

        // ---------- install into the game ----------

        [Fact]
        public void InstallXess_AddsFolder_AndRecordsVersion()
        {
            StateStore state;
            var inst = Ready(out state);
            var res = inst.InstallXess(_game.Root);
            Assert.True(res.Ok, res.Message);
            foreach (var c in Content) Assert.Equal(c[2], File.ReadAllText(Path.Combine(XeDir, c[0])));
            Assert.Equal("9.9.9", state.Get(_game.Root).XessVersion);
            Assert.Null(inst.CheckXess(state.Get(_game.Root)));
            Assert.Empty(Directory.GetFiles(XeDir, "*.tmp"));
        }

        [Fact]
        public void InstallXess_NotDownloaded_Refuses()
        {
            MakeTemplate();
            var state = new StateStore(_paths);
            var inst = new Installer(state, new BackupManager(_paths, state.Settings), new TemplateStore(_paths, null), p => false, Store(MakeZip()));
            Assert.True(inst.Install(_game.Root, _exe, _game.Root, "version.dll").Ok);
            var res = inst.InstallXess(_game.Root);
            Assert.False(res.Ok);
            Assert.False(Directory.Exists(XeDir));
        }

        [Fact]
        public void InstallXess_ForeignFolder_LeftAlone()
        {
            StateStore state;
            var inst = Ready(out state);
            Directory.CreateDirectory(XeDir);
            File.WriteAllText(Path.Combine(XeDir, "libxess_fg.dll"), "USER'S OWN");
            Assert.True(inst.XessFolderIsForeign(_game.Root, _game.Root));
            var res = inst.InstallXess(_game.Root);
            Assert.False(res.Ok);
            Assert.Contains("didn't make it", res.Message);
            Assert.Equal("USER'S OWN", File.ReadAllText(Path.Combine(XeDir, "libxess_fg.dll")));
            Assert.Single(Directory.GetFiles(XeDir));
            Assert.Null(state.Get(_game.Root).XessVersion);
        }

        [Fact]
        public void InstallXess_PutsMissingFileBack_ButNeverReplacesAChangedOne()
        {
            StateStore state;
            var inst = Ready(out state);
            Assert.True(inst.InstallXess(_game.Root).Ok);

            File.Delete(Path.Combine(XeDir, "libxell.dll"));
            Assert.Contains("missing", inst.CheckXess(state.Get(_game.Root)));
            Assert.True(inst.InstallXess(_game.Root).Ok);
            Assert.Null(inst.CheckXess(state.Get(_game.Root)));

            File.WriteAllText(Path.Combine(XeDir, "libxess_fg.dll"), "PATCHED");
            Assert.Contains("changed", inst.CheckXess(state.Get(_game.Root)));
            Assert.False(inst.InstallXess(_game.Root).Ok);
            Assert.Equal("PATCHED", File.ReadAllText(Path.Combine(XeDir, "libxess_fg.dll")));
        }

        [Fact]
        public void InstallXess_GameRunning_Refuses()
        {
            MakeTemplate();
            var zip = MakeZip();
            var xess = Store(zip);
            xess.DownloadAsync().GetAwaiter().GetResult();
            var state = new StateStore(_paths);
            bool running = false;
            var inst = new Installer(state, new BackupManager(_paths, state.Settings), new TemplateStore(_paths, null), p => running, xess);
            Assert.True(inst.Install(_game.Root, _exe, _game.Root, "version.dll").Ok);
            running = true;
            Assert.False(inst.InstallXess(_game.Root).Ok);
            Assert.False(Directory.Exists(XeDir));
        }

        // ---------- uninstall / forget ----------

        [Fact]
        public void Uninstall_RemovesOurXessFolder()
        {
            StateStore state;
            var inst = Ready(out state);
            Assert.True(inst.InstallXess(_game.Root).Ok);
            var res = inst.Uninstall(_game.Root, false, false);
            Assert.True(res.Ok, res.Message);
            Assert.Contains("Removed Intel's XeSS files", res.Message);
            Assert.False(Directory.Exists(XeDir));
            Assert.False(File.Exists(Path.Combine(_game.Root, "version.dll")));
        }

        [Fact]
        public void Uninstall_LeavesFilesItDidNotPutThere()
        {
            StateStore state;
            var inst = Ready(out state);
            Assert.True(inst.InstallXess(_game.Root).Ok);
            File.WriteAllText(Path.Combine(XeDir, "notes.txt"), "mine");
            File.WriteAllText(Path.Combine(XeDir, "libxell.dll"), "CHANGED");
            var res = inst.Uninstall(_game.Root, false, false);
            Assert.True(res.Ok, res.Message);
            Assert.Contains("left", res.Message);
            Assert.Equal(new[] { "libxell.dll", "notes.txt" },
                Directory.GetFiles(XeDir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void Uninstall_WithoutXess_DoesNotTouchAForeignFolder()
        {
            StateStore state;
            var inst = Ready(out state);
            Directory.CreateDirectory(XeDir);
            File.WriteAllText(Path.Combine(XeDir, "libxess_fg.dll"), "FG-BYTES");   // identical to ours, but not added by the tool
            Assert.True(inst.Uninstall(_game.Root, false, false).Ok);
            Assert.True(File.Exists(Path.Combine(XeDir, "libxess_fg.dll")));
        }

        [Fact]
        public void Forget_SaysTheXessFolderStays()
        {
            StateStore state;
            var inst = Ready(out state);
            Assert.True(inst.InstallXess(_game.Root).Ok);
            var res = inst.Forget(_game.Root);
            Assert.Contains(XessStore.GameFolderName, res.Message);
            Assert.True(Directory.Exists(XeDir));
        }

        [Fact]
        public void Reinstall_KeepsTheXessRecord()
        {
            StateStore state;
            var inst = Ready(out state);
            Assert.True(inst.InstallXess(_game.Root).Ok);
            File.Delete(Path.Combine(_game.Root, "version.dll"));   // e.g. a launcher repair
            Assert.True(inst.Install(_game.Root, _exe, _game.Root, "version.dll").Ok);
            Assert.Equal("9.9.9", state.Get(_game.Root).XessVersion);
            Assert.False(inst.XessFolderIsForeign(_game.Root, _game.Root));
        }

        [Fact]
        public void OldStateFile_WithoutXessVersion_StillLoads()
        {
            File.WriteAllText(_paths.StateFile, "{\"Games\":[{\"GameRoot\":\"C:\\\\G\",\"InstalledName\":\"version.dll\"}],\"Settings\":{\"BackupsToKeep\":3}}");
            var s = new StateStore(_paths);
            Assert.Equal("version.dll", s.Get("C:\\G").InstalledName);
            Assert.Null(s.Get("C:\\G").XessVersion);
        }

        [Fact]
        public void Uninstall_LockedXessFile_StillClearsTheRecord()
        {
            StateStore state;
            var inst = Ready(out state);
            Assert.True(inst.InstallXess(_game.Root).Ok);
            var locked = Path.Combine(XeDir, "libxell.dll");
            File.SetAttributes(locked, FileAttributes.ReadOnly);
            try
            {
                var res = inst.Uninstall(_game.Root, false, false);
                Assert.True(res.Ok, res.Message);
                Assert.Contains("left", res.Message);
                Assert.Null(state.Get(_game.Root));
                Assert.False(File.Exists(Path.Combine(_game.Root, "version.dll")));
            }
            finally { File.SetAttributes(locked, FileAttributes.Normal); }
        }

        [Fact]
        public void Reinstall_IntoAnotherFolder_DoesNotClaimItsXessFolder()
        {
            StateStore state;
            var inst = Ready(out state);
            Assert.True(inst.InstallXess(_game.Root).Ok);
            File.Delete(Path.Combine(_game.Root, "version.dll"));
            // the user's own RTXMFG-XeSS beside another exe
            _game.File("Bin/Other.exe").TextFile("Bin/RTXMFG-XeSS/libxess_fg.dll", "FG-BYTES");
            var bin = _game.Path_("Bin");
            Assert.True(inst.Install(_game.Root, _game.Path_("Bin/Other.exe"), bin, "version.dll").Ok);
            Assert.Null(state.Get(_game.Root).XessVersion);
            Assert.True(inst.XessFolderIsForeign(_game.Root, bin));
            Assert.False(inst.InstallXess(_game.Root).Ok);
            Assert.True(inst.Uninstall(_game.Root, false, false).Ok);
            Assert.Equal("FG-BYTES", File.ReadAllText(Path.Combine(bin, "RTXMFG-XeSS", "libxess_fg.dll")));
        }

        [Fact]
        public void InstallXess_FileNamedLikeTheFolder_Refuses_AndIsNotForeignFolder()
        {
            StateStore state;
            var inst = Ready(out state);
            File.WriteAllText(XeDir, "a file, not a folder");
            Assert.False(inst.XessFolderIsForeign(_game.Root, _game.Root));
            Assert.False(inst.InstallXess(_game.Root).Ok);
            Assert.Equal("a file, not a folder", File.ReadAllText(XeDir));
        }

        [Fact]
        public void Analyzer_ReportsXessState()
        {
            StateStore state;
            var inst = Ready(out state);
            var table = CompatibilityTable.Parse("", "test");
            var analyzer = new GameAnalyzer(table, state, inst, new TemplateStore(_paths, null));
            var a = analyzer.Analyze(_game.Root, _exe);
            Assert.False(a.XessRecorded); Assert.False(a.XessInPlace); Assert.False(a.XessForeign);
            Assert.True(inst.InstallXess(_game.Root).Ok);
            a = analyzer.Analyze(_game.Root, _exe);
            Assert.True(a.XessRecorded); Assert.True(a.XessInPlace); Assert.False(a.XessForeign);
            File.Delete(Path.Combine(XeDir, "libxell.dll"));
            a = analyzer.Analyze(_game.Root, _exe);
            Assert.True(a.XessRecorded); Assert.False(a.XessInPlace);
        }

        [Theory]
        [InlineData("Intel(R) Arc(TM) Graphics")]
        [InlineData("Intel(R) Arc(TM) 140V GPU (16GB)")]
        public void Classify_IntelBuiltInArcGraphics_Unsupported(string name)
        {
            Assert.Equal(GpuClass.Unsupported, SystemInfo.Classify(new[] { name }));
        }

        private const string XeOnJson = "{\"followGame\":true,\"version\":13,\"xemfgStandalone\":1,\"xemfgFrames\":3}";

        [Theory]
        [InlineData("{\"xemfgStandalone\":1,\"xemfgFrames\":3}", true)]
        [InlineData("{\"xemfgStandalone\": true}", true)]
        [InlineData("{\"xemfgStandalone\":0,\"xemfgFrames\":3}", false)]
        [InlineData("{\"followGame\":true}", false)]
        public void XeMfgOnInSettings_ReadsTheModsSettingsFile(string json, bool expected)
        {
            File.WriteAllText(Path.Combine(_game.Root, Installer.SettingsFileName), json);
            Assert.Equal(expected, Installer.XeMfgOnInSettings(_game.Root));
        }

        [Fact]
        public void XeMfgOnInSettings_NoFile_False()
        {
            Assert.False(Installer.XeMfgOnInSettings(_game.Root));
            Assert.False(Installer.XeMfgOnInSettings(null));
        }

        [Fact]
        public void Uninstall_KeepingSettingsWithXeMfgOn_SaysItWillComeBack()
        {
            StateStore state;
            var inst = Ready(out state);
            var settings = Path.Combine(_game.Root, Installer.SettingsFileName);
            File.WriteAllText(settings, XeOnJson);
            var res = inst.Uninstall(_game.Root, false, false);
            Assert.True(res.Ok, res.Message);
            Assert.Contains("still has \"XeMFG standalone\" switched on", res.Message);
            Assert.Equal(XeOnJson, File.ReadAllText(settings));   // never edited
        }

        [Fact]
        public void Uninstall_MovingSettings_SwitchesXeMfgOffForAReinstall()
        {
            StateStore state;
            var inst = Ready(out state);
            File.WriteAllText(Path.Combine(_game.Root, Installer.SettingsFileName), XeOnJson);
            Assert.True(inst.Uninstall(_game.Root, true, false).Ok);
            Assert.False(Installer.XeMfgOnInSettings(_game.Root));
            Assert.Single(Directory.GetFiles(_paths.Backups, Installer.SettingsFileName, SearchOption.AllDirectories));
        }

        [Fact]
        public void Analyzer_FlagsXeMfgOnInSettings()
        {
            StateStore state;
            var inst = Ready(out state);
            var analyzer = new GameAnalyzer(CompatibilityTable.Parse("", "test"), state, inst, new TemplateStore(_paths, null));
            Assert.False(analyzer.Analyze(_game.Root, _exe).XeMfgOnInSettings);
            File.WriteAllText(Path.Combine(_game.Root, Installer.SettingsFileName), XeOnJson);
            Assert.True(analyzer.Analyze(_game.Root, _exe).XeMfgOnInSettings);
        }

        // ---------- upscalers ----------

        [Fact]
        public void FindUpscalers_DlssXessFsr31_NotFsr2()
        {
            _game.File("Engine/Plugins/DLSS/nvngx_dlss.dll").File("bin/libxess.dll").File("amd_fidelityfx_dx12.dll")
                 .File("ffx_fsr2_api_x64.dll");
            var found = FrameGenDetector.FindUpscalers(_game.Root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "amd_fidelityfx_dx12.dll", "libxess.dll", "nvngx_dlss.dll" }, found);
        }

        [Fact]
        public void FindUpscalers_NoneInAPlainGame()
        {
            Assert.Empty(FrameGenDetector.FindUpscalers(_game.Root));
        }
    }
}
