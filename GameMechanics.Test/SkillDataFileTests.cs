using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// The skill file Threa.Admin imports (data/skills.csv; finding 7): plain ASCII - a cp1252 apostrophe
/// in it made an import store a U+FFFD replacement character in the skill's name - and one
/// "General comp", the skill the characters use, not a second one beside it (a 2026-11-30 cleanup
/// deleted the duplicate once and an import brought it back; migration 36 removes it from stored
/// databases and repoints their references).
/// </summary>
[TestClass]
public class SkillDataFileTests
{
    private static string[] Lines()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Threa.sln")))
            folder = folder.Parent;
        Assert.IsNotNull(folder, "the repository's root");
        return [.. File.ReadAllLines(Path.Combine(folder.FullName, "data", "skills.csv")).Where(l => l.Length > 0)];
    }

    [TestMethod]
    public void SkillsCsv_HoldsNoNonAsciiByte()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Threa.sln")))
            folder = folder.Parent;
        Assert.IsNotNull(folder, "the repository's root");
        var bytes = File.ReadAllBytes(Path.Combine(folder.FullName, "data", "skills.csv"));
        Assert.IsFalse(bytes.Any(b => b >= 0x80),
            "data/skills.csv is plain ASCII: a cp1252 byte in it became U+FFFD in an imported skill's name");
    }

    [TestMethod]
    public void SkillsCsv_ReadingSkill_HasAnApostrophe()
    {
        var row = Lines().Skip(1).Single(l => l.Split(',')[0] == "reading-don-t-speak").Split(',');
        Assert.AreEqual("Reading (don't speak)", row[1], "an ASCII apostrophe, not a cp1252 one");
    }

    [TestMethod]
    public void SkillsCsv_HoldsOneGeneralComp()
    {
        var rows = Lines().Skip(1).Select(l => l.Split(',')).ToList();
        Assert.IsFalse(rows.Any(cells => string.Equals(cells[0], "general-comp", StringComparison.OrdinalIgnoreCase)),
            "no second General comp: the duplicate's id is gone from the file");
        var kept = rows.Single(cells => cells[0] == "General comp");
        Assert.AreEqual("General comp", kept[1]);
        Assert.AreEqual("Knowledge", kept[2], "the kept skill's category (5): an import must not overwrite it");
    }
}
