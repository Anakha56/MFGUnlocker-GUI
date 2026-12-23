using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using MFGUnlockerGUI.Core;
using MFGUnlockerGUI.Tests.Fixtures;
using Xunit;

namespace MFGUnlockerGUI.Tests
{
    /// <summary>From V1.8.0 the mod keeps its settings, status file and logs in MFG-Unlocker\ beside the game's program.</summary>
    public class ModFolderTests : IDisposable
    {
        private const string XeOn = "{\"xemfgStandalone\":1,\"xemfgFrames\":3}";
        private const string XeOff = "{\"xemfgStandalone\":0,\"xemfgFrames\":3}";
        private readonly string _tmp = Path.Combine(Path.GetTempPath(), "MFGUnlockerGUI-test-" + Guid.NewGuid().ToString("N"));
        private readonly AppPaths _paths;
        private readonly FakeGame _game = FakeGame.Create();
        private readonly string _exe;
        private readonly string _emptyTemp;

        public ModFolderTests()
        {
            Directory.CreateDirectory(_tmp);
            _paths = new AppPaths(Path.Combine(_tmp, "app"));
            _emptyTemp = Path.Combine(_tmp, "fake-temp");
            Directory.CreateDirectory(_emptyTemp);
            _game.File("Game.exe");
            _exe = _game.Path_("Game.exe");
        }

        public void Dispose()
        {
            _game.Dispose();
            try { Directory.Delete(_tmp, true); } catch { }
        }

        private string InFolder(string name) { return Path.Combine(_game.Root, "MFG-Unlocker", name); }
        private string Beside(string name) { return Path.Combine(_game.Root, name); }

        private static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }

        private GameRecord Rec()
        {
            return new GameRecord
            {
                GameRoot = _game.Root, ExePath = _exe, TargetDir = _game.Root,
                InstalledName = "version.dll", Version = "v1.8.1", InstalledUtc = DateTime.UtcNow.AddMinutes(-10)
            };
        }

        private Installer Installed()
        {
            var dir = Path.Combine(_paths.Templates, "v1.8.1");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "MFGUnlocker.dll"), "MOD-BYTES");
            var info = new TemplateInfo { Tag = "v1.8.1", PublishedUtc = DateTime.UtcNow, Sha256 = Hashing.Sha256Bytes(Encoding.UTF8.GetBytes("MOD-BYTES")) };
            using (var fs = File.Create(Path.Combine(dir, "template.json")))
                new DataContractJsonSerializer(typeof(TemplateInfo)).WriteObject(fs, info);
            var state = new StateStore(_paths);
            var inst = new Installer(state, new BackupManager(_paths, state.Settings), new TemplateStore(_paths, null), p => false);
            var res = inst.Install(_game.Root, _exe, _game.Root, "version.dll");
            Assert.True(res.Ok, res.Message);
            return inst;
        }

        private string[] BackedUp(string pattern) { return Directory.GetFiles(_paths.Backups, pattern, SearchOption.AllDirectories); }

        // ---------- settings ----------

        [Fact]
        public void XeMfgOn_ReadFromTheModsFolder()
        {
            Write(InFolder("RTXMFG-Universal.json"), XeOn);
            Assert.True(Installer.XeMfgOnInSettings(_game.Root));
        }

        [Theory]
        [InlineData(XeOff, XeOn, false)]
        [InlineData(XeOn, XeOff, true)]
        public void XeMfgOn_FileBesideTheGameWins_BecauseTheModTakesItIn(string beside, string inFolder, bool expected)
        {
            Write(Beside("RTXMFG-Universal.json"), beside);
            Write(InFolder("RTXMFG-Universal.json"), inFolder);
            Assert.Equal(expected, Installer.XeMfgOnInSettings(_game.Root));
        }

        [Fact]
        public void Uninstall_MovesSettingsFromBothPlaces()
        {
            var inst = Installed();
            Write(Beside("RTXMFG-Universal.json"), XeOff);
            Write(InFolder("RTXMFG-Universal.json"), XeOn);
            var res = inst.Uninstall(_game.Root, true, false);
            Assert.True(res.Ok, res.Message);
            Assert.False(File.Exists(Beside("RTXMFG-Universal.json")));
            Assert.False(File.Exists(InFolder("RTXMFG-Universal.json")));
            Assert.Equal(new[] { XeOff, XeOn }, BackedUp("RTXMFG-Universal*.json").Select(File.ReadAllText).OrderBy(t => t, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void Uninstall_KeepingSettings_LeavesTheFolderAndSaysWhereTheyAre()
        {
            var inst = Installed();
            Write(InFolder("RTXMFG-Universal.json"), XeOn);
            var res = inst.Uninstall(_game.Root, false, false);
            Assert.True(res.Ok, res.Message);
            Assert.Equal(XeOn, File.ReadAllText(InFolder("RTXMFG-Universal.json")));
            Assert.Contains("still has \"XeMFG standalone\" switched on", res.Message);
            Assert.Contains(@"MFG-Unlocker\RTXMFG-Universal.json", res.Message);
        }

        // ---------- logs ----------

        [Fact]
        public void Uninstall_MovesLogsFromTheModsFolder_LeavesOtherFiles()
        {
            var inst = Installed();
            Write(InFolder("RTXMFG-game-1.log"), "log");
            Write(InFolder("RTX40MFG-UI.ini"), "[UI]");
            Assert.True(inst.Uninstall(_game.Root, false, true).Ok);
            Assert.False(File.Exists(InFolder("RTXMFG-game-1.log")));
            Assert.Single(BackedUp("RTXMFG-game-1.log"));
            Assert.True(File.Exists(InFolder("RTX40MFG-UI.ini")));
        }

        [Fact]
        public void MenuMissing_LogInTheModsFolder_Loaded()
        {
            Write(InFolder("RTXMFG-game-1.log"), "log");
            Assert.Equal(LogVerdict.Loaded, new Troubleshooter((since, name) => false, p => false).CheckMenuMissing(Rec(), _emptyTemp));
        }

        [Fact]
        public void Report_IncludesLogsAndStatusFromTheModsFolder()
        {
            Write(InFolder("RTXMFG-game-1.log"), "log");
            Write(InFolder("RTXMFG-Universal.status.json"), "{}");
            var folder = new Troubleshooter((since, name) => false, p => false).BuildReport(Rec(), _paths, "gpu", "driver", "v1.8.1");
            Assert.True(File.Exists(Path.Combine(folder, "RTXMFG-game-1.log")));
            Assert.True(File.Exists(Path.Combine(folder, "RTXMFG-Universal.status.json")));
        }
    }
}
