using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameMechanics.Combat;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The item files Threa.Admin imports (<c>data/*.csv</c>) fit together: a ranged weapon can be loaded with
/// ammunition that is in the files. And which skill a ranged weapon's attack uses.
/// </summary>
[TestClass]
public class ItemDataFileTests
{
    // The files have no quoted cells in the columns' way: a plain split reads them
    private static List<Dictionary<string, string>> Read(string file)
    {
        var lines = Lines(file);
        var head = lines[0].Split(',');
        return [.. lines.Skip(1).Select(l => l.Split(',')).Select(cells =>
        {
            Assert.AreEqual(head.Length, cells.Length, $"{file}: {cells[0]}");
            return head.Zip(cells).ToDictionary(p => p.First, p => p.Second);
        })];
    }

    private static List<string> Lines(string file)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Threa.sln")))
            folder = folder.Parent;
        Assert.IsNotNull(folder, "the repository's root");
        return [.. File.ReadAllLines(Path.Combine(folder.FullName, "data", file)).Where(l => l.Length > 0)];
    }

    // Only the ids: skills.csv has names with commas in quotes
    private static List<string> SkillIds() => [.. Lines("skills.csv").Skip(1).Select(l => l.Split(',')[0])];

    [TestMethod]
    public void RangedWeapons_CanBeLoadedWithAmmoInTheFiles()
    {
        var rounds = Read("ammo.csv").Select(a => a["AmmoType"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var weapon in Read("ranged-weapons.csv").Where(w => w["IsThrown"] != "TRUE"))
        {
            Assert.IsTrue(rounds.Contains(weapon["AmmoType"]), $"{weapon["Name"]}: no {weapon["AmmoType"]} ammunition");
            if (weapon["ReloadType"] == "SingleRound")
                Assert.AreEqual("TRUE", weapon["AcceptsLooseAmmo"], $"{weapon["Name"]} takes its rounds one by one");
        }
    }

    [TestMethod]
    public void AmmoContainers_HoldAmmoInTheFiles()
    {
        var rounds = Read("ammo.csv").Select(a => a["AmmoType"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var container in Read("ammo-containers.csv"))
        {
            Assert.IsTrue(rounds.Contains(container["AmmoType"]), $"{container["Name"]}: no {container["AmmoType"]} ammunition");
            Assert.AreEqual(container["AmmoType"], container["AllowedAmmoTypes"], container["Name"]);
        }
    }

    [TestMethod]
    [DataRow("Shotgun 12 gauge")]
    [DataRow("Rifle 5mm")]
    [DataRow("Long bow")]
    [DataRow("Spear")]
    [DataRow("Javelin")]
    public void RangedWeapons_UseSkillsInTheFiles(string name)
    {
        var skills = SkillIds();
        var weapon = Read("ranged-weapons.csv").Single(w => w["Name"] == name);
        CollectionAssert.Contains(skills, weapon["Skill"]);
        CollectionAssert.Contains(skills, weapon["MeleeSkill"]);
    }

    [TestMethod]
    [DataRow("Short bow", "archery")]
    [DataRow("Straight bow", "archery")]
    [DataRow("Long bow", "archery")]
    [DataRow("Light crossbow", "crossbow-light")]
    [DataRow("Heavy crossbow", "crossbow-heavy")]
    [DataRow("Slingshot", "slingshot")]
    [DataRow("Spear", "throwing-heavy")]
    public void RangedWeapons_AreShotWithTheirOwnSkill(string name, string skill) =>
        Assert.AreEqual(skill, Read("ranged-weapons.csv").Single(w => w["Name"] == name)["Skill"]);

    [TestMethod]
    [DataRow("archery", "archery", DisplayName = "A bow: its ranged skill, not its melee one")]
    [DataRow("", "hand-to-hand", DisplayName = "No ranged skill: the related one")]
    public void AttackSkill_RangedWeapon(string rangedSkill, string expected)
    {
        var bow = new ItemTemplate
        {
            RelatedSkill = "hand-to-hand",
            CustomProperties = new RangedWeaponProperties { IsRangedWeapon = true, RangedSkill = rangedSkill }.ToJson()
        };
        Assert.AreEqual(expected, RangedWeaponProperties.AttackSkill(bow));
    }

    [TestMethod]
    public void AttackSkill_MeleeWeapon_RelatedSkill() =>
        Assert.AreEqual("polearms", RangedWeaponProperties.AttackSkill(new ItemTemplate { RelatedSkill = "polearms", CustomProperties = "" }));
}
