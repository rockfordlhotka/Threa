using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Services;

namespace GameMechanics.Test
{
    /// <summary>
    /// Tests for <see cref="ThemePageRule.IsGamePage"/> - the rule that decides which pages wear
    /// the table's fantasy/sci-fi theme (game pages) and which wear the neutral theme (everything
    /// else). The browser-side mirror lives in wwwroot/js/theme.js (window.threaTheme.isGamePage);
    /// keep the two in sync.
    /// </summary>
    [TestClass]
    public class ThemePageRuleTests
    {
        [TestMethod]
        public void PlayTable_IsGamePage()
        {
            Assert.IsTrue(ThemePageRule.IsGamePage("/play/123"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/play/0"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/play/987654321"));
        }

        [TestMethod]
        public void PlayTable_AnythingAfterIt_IsGamePage()
        {
            Assert.IsTrue(ThemePageRule.IsGamePage("/play/123/456"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/play/123/anything"));
        }

        [TestMethod]
        public void GmTable_IsGamePage()
        {
            Assert.IsTrue(ThemePageRule.IsGamePage("/gamemaster/table/3f2b8a1e-0000-0000-0000-000000000001"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/gamemaster/table/abc/anything"));
        }

        [TestMethod]
        public void BattleMap_IsGamePage()
        {
            Assert.IsTrue(ThemePageRule.IsGamePage("/table/3f2b8a1e-0000-0000-0000-000000000001/map"));
        }

        [TestMethod]
        public void GamePage_MatchingIsCaseInsensitive()
        {
            Assert.IsTrue(ThemePageRule.IsGamePage("/PLAY/123"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/Play/123"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/GameMaster/Table/abc"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/TABLE/abc/MAP"));
        }

        [TestMethod]
        public void GamePage_TrailingSlashDoesNotChangeTheAnswer()
        {
            Assert.IsTrue(ThemePageRule.IsGamePage("/play/123/"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/gamemaster/table/abc/"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/table/abc/map/"));

            Assert.IsFalse(ThemePageRule.IsGamePage("/play/"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/play"));
        }

        [TestMethod]
        public void FullUri_OnlyThePathIsConsidered()
        {
            Assert.IsTrue(ThemePageRule.IsGamePage("https://example.com/play/123"));
            Assert.IsTrue(ThemePageRule.IsGamePage("http://localhost:5000/gamemaster/table/abc"));
            Assert.IsFalse(ThemePageRule.IsGamePage("https://example.com/players"));
        }

        [TestMethod]
        public void QueryAndFragment_AreIgnored()
        {
            Assert.IsTrue(ThemePageRule.IsGamePage("/play/123?foo=bar"));
            Assert.IsTrue(ThemePageRule.IsGamePage("/play/123#section"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/players?foo=bar"));
        }

        [TestMethod]
        public void PlayWithoutCharacterId_IsNotGamePage()
        {
            // /play is the character-selection page, /play/join/... the join-request flow
            Assert.IsFalse(ThemePageRule.IsGamePage("/play"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/play/join/3f2b8a1e-0000-0000-0000-000000000001"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/play/join"));
        }

        [TestMethod]
        public void PlayWithNonNumericId_IsNotGamePage()
        {
            Assert.IsFalse(ThemePageRule.IsGamePage("/play/abc"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/play/12x"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/play/-5"));
        }

        [TestMethod]
        public void GamemasterListAndMapPages_AreNotGamePages()
        {
            Assert.IsFalse(ThemePageRule.IsGamePage("/gamemaster/tables"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/gamemaster/table"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/gamemaster/maps"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/gamemaster/maps/abc"));
        }

        [TestMethod]
        public void TableWithoutMap_IsNotGamePage()
        {
            Assert.IsFalse(ThemePageRule.IsGamePage("/table/abc"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/table/abc/other"));
        }

        [TestMethod]
        public void PlayersLikeNearMisses_AreNotGamePages()
        {
            Assert.IsFalse(ThemePageRule.IsGamePage("/players"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/player"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/player/characters"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/PLAYERS"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/playersons"));
        }

        [TestMethod]
        public void OtherOutGamePages_AreNotGamePages()
        {
            Assert.IsFalse(ThemePageRule.IsGamePage("/"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/login"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/register"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/forgot-password"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/campaigns/create"));
            Assert.IsFalse(ThemePageRule.IsGamePage("/admin/users"));
        }

        [TestMethod]
        public void NullOrEmpty_IsNotGamePage()
        {
            Assert.IsFalse(ThemePageRule.IsGamePage(null));
            Assert.IsFalse(ThemePageRule.IsGamePage(""));
            Assert.IsFalse(ThemePageRule.IsGamePage("   "));
            Assert.IsFalse(ThemePageRule.IsGamePage("/"));
        }
    }
}
