using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MFGUnlockerGUI.Core;
using MFGUnlockerGUI.Tests.Fixtures;
using Xunit;

namespace MFGUnlockerGUI.Tests
{
    /// <summary>Auto-detect: launcher records -> installed games -> only those on dashdogy's list.</summary>
    public class InstalledGamesTests : IDisposable
    {
        private readonly FakeGame _pc = FakeGame.Create();   // a folder standing in for the PC's drives

        public void Dispose() { _pc.Dispose(); }

        private static CompatibilityTable Table(params string[] games)
        {
            return CompatibilityTable.Parse("## Games\n| Game | Use |\n|---|---|\n"
                + string.Concat(games.Select(g => "| " + g + " | `version.dll` |\n")), "test");
        }

        private static CompatEntry Entry(string game) { return Table(game).Games.Single(); }

        private static string Vdf(string path) { return path.Replace(@"\", @"\\"); }

        // ---------- the list's own marks ----------

        [Fact]
        public void List_MarksAreReadAndRemovedFromTheName()
        {
            var t = Table(@"Fallout 4 \*", "Dragon's Dogma 2 \u2020", "DOOM: The Dark Ages (Vulkan)", @"Elden Ring \* (offline, Easy Anti-Cheat not running)");
            Assert.Equal(new[] { "Fallout 4", "Dragon's Dogma 2", "DOOM: The Dark Ages (Vulkan)", "Elden Ring (offline, Easy Anti-Cheat not running)" }, t.Games.Select(g => g.Game).ToArray());
            Assert.Equal(new[] { "Fallout 4", "Dragon's Dogma 2", "DOOM: The Dark Ages", "Elden Ring" }, t.Games.Select(g => g.Title).ToArray());
            Assert.Equal(new[] { true, false, false, true }, t.Games.Select(g => g.NeverHadDlss).ToArray());
            Assert.Equal(new[] { false, true, false, false }, t.Games.Select(g => g.NeedsReframework).ToArray());
        }

        [Fact]
        public void BuiltInList_HasTenWithoutDlssAndThreeNeedingReframework()
        {
            var t = CompatibilityTable.BuiltIn();
            Assert.Equal(10, t.Games.Count(g => g.NeverHadDlss));
            Assert.Equal(new[] { "Dragon's Dogma 2", "Monster Hunter Wilds", "Pragmata" }, t.Games.Where(g => g.NeedsReframework).Select(g => g.Title).ToArray());
        }

        [Fact]
        public void Find_FolderNamedLikeTheTitleWithoutItsNote_IsExact()
        {
            bool exact;
            Assert.Equal("DOOM: The Dark Ages (Vulkan)", CompatibilityTable.BuiltIn().Find(new[] { "Doom The Dark Ages" }, out exact).Game);
            Assert.True(exact);
        }

        // ---------- name matching ----------

        [Theory]
        [InlineData("DOOM The Dark Ages", "DOOM: The Dark Ages (Vulkan)")]
        [InlineData("DOOM: The Dark Ages Premium Edition", "DOOM: The Dark Ages (Vulkan)")]
        [InlineData("The Witcher 3: Wild Hunt - Game of the Year Edition", "The Witcher 3")]
        [InlineData("God of War", "God of War (2018)")]
        [InlineData("The Last of Us\u2122 Part II Remastered", "The Last of Us Part II")]
        [InlineData("S.T.A.L.K.E.R. 2: Heart of Chornobyl", "S.T.A.L.K.E.R. 2")]
        [InlineData("Dying Light 2 Stay Human", "Dying Light 2")]
        public void SameGame_Yes(string installed, string listed) { Assert.True(InstalledGames.SameGame(installed, Entry(listed))); }

        [Theory]
        [InlineData("God of War Ragnar\u00f6k", "God of War (2018)")]
        [InlineData("Subnautica 2", "Subnautica")]
        [InlineData("Subnautica: Below Zero", "Subnautica")]
        [InlineData("Alan Wake", "Alan Wake 2")]
        [InlineData("Control", "Control Resonant")]
        [InlineData("Control Ultimate Edition", "Control Resonant")]
        [InlineData("The Witcher 3 REDkit", "The Witcher 3")]
        [InlineData("Black Myth: Wukong Benchmark Tool", "Black Myth: Wukong")]
        [InlineData("Resident Evil 4", "Resident Evil Requiem")]
        [InlineData("How to beat Dying Light 2", "Dying Light 2")]
        [InlineData("", "Dying Light 2")]
        [InlineData(null, "Dying Light 2")]
        public void SameGame_No(string installed, string listed) { Assert.False(InstalledGames.SameGame(installed, Entry(listed))); }

        // ---------- which installed games are shown ----------

        [Fact]
        public void OnList_OnlyListedGamesThatAreReallyThere()
        {
            _pc.File("Doom/DOOMTheDarkAges.exe").File("Nms/Binaries/NMS.exe").Dir("Cyberpunk").File("F4/Fallout4.exe");
            var found = InstalledGames.OnList(new[]
            {
                new InstalledGame { Name = "DOOM The Dark Ages", Root = _pc.Path_("Doom") },
                new InstalledGame { Name = "No Man's Sky", Root = _pc.Path_("Nms") },              // not on the list
                new InstalledGame { Name = "Cyberpunk 2077", Root = _pc.Path_("Cyberpunk") },      // folder left behind, no game in it
                new InstalledGame { Name = "Alan Wake 2", Root = _pc.Path_("gone") },              // record left behind
                new InstalledGame { Name = "Fallout 4", Root = _pc.Path_("F4") }                   // needs a folder the tool can't add yet
            }, CompatibilityTable.BuiltIn());
            var g = Assert.Single(found);
            Assert.Equal("DOOM: The Dark Ages", g.Title);
            Assert.Equal(_pc.Path_("Doom"), g.Root);
        }

        [Fact]
        public void OnList_SameFolderFromTwoLaunchers_OnceOnly()
        {
            _pc.File("W3/bin/witcher3.exe");
            var found = InstalledGames.OnList(new[]
            {
                new InstalledGame { Name = "The Witcher 3: Wild Hunt", Root = _pc.Path_("W3") },
                new InstalledGame { Name = "The Witcher 3", Root = _pc.Path_("W3").ToUpperInvariant() + "\\" }
            }, CompatibilityTable.BuiltIn());
            Assert.Single(found);
        }

        [Fact]
        public void OnList_MatchesByFolderNameWhenTheStoreNameDiffers()
        {
            _pc.File("Alan Wake 2/AlanWake2.exe");
            Assert.Single(InstalledGames.OnList(new[] { new InstalledGame { Name = "AW2-Retail", Root = _pc.Path_("Alan Wake 2") } }, CompatibilityTable.BuiltIn()));
        }

        [Fact]
        public void OnList_BadPathsAndDriveRoots_AreSkipped()
        {
            var bad = new[] { null, "", "   ", "C:\\", "relative\\path", "bad|<>path", "\"C:\\" }
                .Select(p => new InstalledGame { Name = "Alan Wake 2", Root = p });
            Assert.Empty(InstalledGames.OnList(bad, CompatibilityTable.BuiltIn()));
        }

        // ---------- launchers ----------

        [Fact]
        public void Steam_ReadsEveryLibrary()
        {
            _pc.TextFile("Steam/steamapps/libraryfolders.vdf", "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + Vdf(_pc.Path_("Steam"))
                + "\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"" + Vdf(_pc.Path_("Lib2")) + "\"\n\t}\n}\n")
               .TextFile("Steam/steamapps/appmanifest_1.acf", "\"AppState\"\n{\n\t\"name\"\t\t\"Alan Wake 2\"\n\t\"installdir\"\t\t\"AlanWake2\"\n}\n")
               .TextFile("Lib2/steamapps/appmanifest_2.acf", "\"AppState\"\n{\n\t\"name\"\t\t\"Say \\\"Hi\\\"\"\n\t\"installdir\"\t\t\"Hi\"\n}\n")
               .TextFile("Lib2/steamapps/appmanifest_3.acf", "broken");
            var g = InstalledGames.Steam(_pc.Path_("Steam").Replace('\\', '/')).OrderBy(x => x.Name).ToList();
            Assert.Equal(new[] { "Alan Wake 2", "Say \"Hi\"" }, g.Select(x => x.Name).ToArray());
            Assert.Equal(_pc.Path_(@"Steam\steamapps\common\AlanWake2"), g[0].Root, ignoreCase: true);
            Assert.Equal(_pc.Path_(@"Lib2\steamapps\common\Hi"), g[1].Root, ignoreCase: true);
        }

        [Fact]
        public void Epic_ReadsManifests_SkipsBrokenOnes()
        {
            _pc.TextFile("Manifests/a.item", "{\"FormatVersion\":0,\"bIsIncompleteInstall\":false,\"DisplayName\":\"Alan Wake 2\",\"InstallLocation\":\"D:\\\\Epic\\\\AlanWake2\",\"Tags\":[]}")
               .TextFile("Manifests/b.item", "not json").TextFile("Manifests/c.txt", "{}");
            var g = Assert.Single(InstalledGames.Epic(_pc.Path_("Manifests")));
            Assert.Equal("Alan Wake 2", g.Name);
            Assert.Equal(@"D:\Epic\AlanWake2", g.Root);
        }

        [Fact]
        public void Xbox_ReadsTheDrivesGameFolder()
        {
            var bytes = new byte[] { 0x52, 0x47, 0x42, 0x58, 1, 0, 0, 0 }.Concat(Encoding.Unicode.GetBytes("Stuff\\XboxGames\0")).ToArray();
            File.WriteAllBytes(_pc.Path_(".GamingRoot"), bytes);
            _pc.File("Stuff/XboxGames/Alan Wake 2/Content/AlanWake2.exe").Dir("Stuff/XboxGames/GameSave");
            var g = Assert.Single(InstalledGames.Xbox(new[] { _pc.Root, _pc.Path_("no-such-drive") }));
            Assert.Equal("Alan Wake 2", g.Name);
            Assert.Equal(_pc.Path_(@"Stuff\XboxGames\Alan Wake 2\Content"), g.Root, ignoreCase: true);
        }

        [Fact]
        public void MissingLaunchers_GiveNothing_NeverThrow()
        {
            Assert.Empty(InstalledGames.Steam(null));
            Assert.Empty(InstalledGames.Steam(_pc.Path_("nope")));
            Assert.Empty(InstalledGames.Epic(null));
            Assert.Empty(InstalledGames.Epic(_pc.Path_("nope")));
            Assert.Empty(InstalledGames.Xbox(new string[0]));
        }

        // ---------- the drop-down ----------

        private static GameRecord Rec(string root) { return new GameRecord { GameRoot = root, InstalledName = "version.dll", Version = "v1" }; }
        private static DetectedGame Det(string title, string root) { return new DetectedGame { Title = title, Root = root }; }

        [Fact]
        public void Picker_InstalledFirst_ThenFound()
        {
            var e = AppliedGames.BuildEntries(new[] { Rec(@"C:\G\Zed") }, null, new[] { Det("Alan Wake 2", @"C:\G\AW2") });
            Assert.Equal(new[] { "Zed \u2014 version.dll (v1)", "Alan Wake 2 \u2014 on the official list, not installed yet" }, e.Select(x => x.Text).ToArray());
            Assert.Equal(new[] { true, false }, e.Select(x => x.Recorded).ToArray());
        }

        [Theory]
        [InlineData(@"C:\G\AW2\")]
        [InlineData(@"c:\g\aw2\Content")]
        [InlineData(@"C:\G")]
        public void Picker_FoundGameAlreadyInstalled_NotListedTwice(string recorded)
        {
            Assert.Single(AppliedGames.BuildEntries(new[] { Rec(recorded) }, null, new[] { Det("Alan Wake 2", @"C:\G\AW2") }));
        }

        [Fact]
        public void Picker_NeighbourWithSimilarFolderName_IsStillListed()
        {
            Assert.Equal(2, AppliedGames.BuildEntries(new[] { Rec(@"C:\G\AW") }, null, new[] { Det("Alan Wake 2", @"C:\G\AW2") }).Count);
        }

        [Fact]
        public void Picker_FoundGameOpen_OneEntry()
        {
            var e = Assert.Single(AppliedGames.BuildEntries(null, @"C:\G\AW2\", new[] { Det("Alan Wake 2", @"C:\G\AW2") }));
            Assert.Equal("Alan Wake 2 \u2014 on the official list, not installed yet", e.Text);
        }

        [Fact]
        public void Picker_SameGameInTwoPlaces_ShowsWhere()
        {
            var e = AppliedGames.BuildEntries(null, null, new[] { Det("Alan Wake 2", @"C:\A\AW2"), Det("Alan Wake 2", @"D:\B\AW2") });
            Assert.Contains(@"C:\A\AW2", e[0].Text);
            Assert.Contains(@"D:\B\AW2", e[1].Text);
        }

        // ---------- REFramework ----------

        [Fact]
        public void Analyzer_SaysWhenReframeworkIsNeededAndMissing()
        {
            using (var g = FakeGame.Create())
            {
                g.File("Pragmata/PRAGMATA.exe");
                var paths = new AppPaths(g.Path_("app"));
                var state = new StateStore(paths);
                var store = new TemplateStore(paths, null);
                var an = new GameAnalyzer(CompatibilityTable.BuiltIn(), state, new Installer(state, new BackupManager(paths, state.Settings), store, p => false), store);
                Assert.True(an.Analyze(g.Path_("Pragmata")).ReframeworkMissing);
                g.File("Pragmata/dinput8.dll");
                Assert.False(an.Analyze(g.Path_("Pragmata")).ReframeworkMissing);
                g.File("Alan Wake 2/AlanWake2.exe");
                Assert.False(an.Analyze(g.Path_("Alan Wake 2")).ReframeworkMissing);
            }
        }
    }
}
