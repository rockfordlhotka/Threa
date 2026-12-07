using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Item and NPC template tags as the GM's editors keep them (stored comma-joined).
/// </summary>
[TestClass]
public class TemplateTagsTests
{
    [TestMethod]
    public void Parse_CommaJoined_TrimsAndDropsEmpty()
    {
        CollectionAssert.AreEqual(new[] { "fire", "magic" }, TemplateTags.Parse(" fire , ,magic,"));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ")]
    public void Parse_None_IsEmpty(string? tags)
    {
        Assert.AreEqual(0, TemplateTags.Parse(tags).Count);
    }

    [TestMethod]
    public void Join_NoTags_IsNull()
    {
        Assert.IsNull(TemplateTags.Join(new List<string>()));
        Assert.AreEqual("fire,magic", TemplateTags.Join(new List<string> { "fire", "magic" }));
    }

    [TestMethod]
    public void TryAdd_Trimmed_LowerCase()
    {
        var tags = new List<string>();

        Assert.IsTrue(TemplateTags.TryAdd(tags, "  Fire "));

        CollectionAssert.AreEqual(new[] { "fire" }, tags);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("FIRE")]
    public void TryAdd_BlankOrAlreadyThere_NotAdded(string? input)
    {
        var tags = new List<string> { "fire" };

        Assert.IsFalse(TemplateTags.TryAdd(tags, input));

        Assert.AreEqual(1, tags.Count);
    }

    [TestMethod]
    public void TryAdd_Comma_RefusedAndRoundTrips()
    {
        var tags = new List<string> { "fire" };

        Assert.IsNotNull(TemplateTags.Refusal("fire, ice"));
        Assert.IsFalse(TemplateTags.TryAdd(tags, "fire, ice"));
        Assert.IsTrue(TemplateTags.TryAdd(tags, "ice"));

        // What's stored reads back as the same tags
        CollectionAssert.AreEqual(tags, TemplateTags.Parse(TemplateTags.Join(tags)));
    }

    [TestMethod]
    public void Refusal_NoComma_IsNull()
    {
        Assert.IsNull(TemplateTags.Refusal("fire"));
        Assert.IsNull(TemplateTags.Refusal(null));
    }
}
