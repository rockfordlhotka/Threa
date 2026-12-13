using Csla;
using GameMechanics.Effects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The GM's effect form (EffectForm): a template in and out of it, and what it keeps of a stored
/// behavior state it doesn't show (EffectState.ApplyFormSettings).
/// </summary>
[TestClass]
public class EffectFormTests : TestBase
{
    private EffectTemplate Template(EffectTemplateDto dto)
    {
        var dal = Services!.GetRequiredService<IEffectTemplateDal>();
        var saved = dal.SaveTemplateAsync(dto).GetAwaiter().GetResult();
        return Services!.GetRequiredService<IDataPortal<EffectTemplate>>().Fetch(dal.GetTemplateAsync(saved.Id).GetAwaiter().GetResult()!);
    }

    [TestMethod]
    public void ApplyFormSettings_StoredStateWithOtherKeys_KeepsThemAndReplacesTheForms()
    {
        var stored = "{\"ASModifier\":-4,\"FatDamagePerTick\":2,\"BehaviorTags\":[\"condition\",\"end-of-turn-remove\"],\"CustomData\":\"x\",\"Doses\":3}";

        var json = EffectState.ApplyFormSettings(stored, new EffectState { ASModifier = -2, SkillModifiers = new() { ["Dodge"] = -1 } });

        var state = EffectState.Deserialize(json);
        Assert.AreEqual(-2, state.ASModifier);
        Assert.AreEqual(-1, state.SkillModifiers!["Dodge"]);
        Assert.IsNull(state.FatDamagePerTick, "a setting the form cleared is gone");
        CollectionAssert.AreEqual(new[] { "condition", "end-of-turn-remove" }, state.BehaviorTags);
        Assert.AreEqual("x", state.CustomData);
        StringAssert.Contains(json, "\"Doses\":3", "another behavior's own state is kept");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("[1,2]")]
    [DataRow("not json")]
    public void ApplyFormSettings_NoObjectStored_StartsAfresh(string? stored)
    {
        var state = EffectState.Deserialize(EffectState.ApplyFormSettings(stored, new EffectState { ASModifier = 1 }));

        Assert.AreEqual(1, state.ASModifier);
        Assert.IsNull(state.BehaviorTags);
    }

    [TestMethod]
    public void FromTemplate_ToTemplateDto_RoundTripsWhatTheFormDoesntShow()
    {
        InitServices(seedData: false);
        var template = Template(new EffectTemplateDto
        {
            Name = "Stunned",
            EffectType = EffectType.Condition,
            Description = "Reeling.",
            IconName = "bi-lightning",
            Color = "#ffc107",
            Tags = "combat,condition",
            DurationType = DurationType.Rounds,
            DefaultDurationValue = 1,
            StateJson = "{\"ASModifier\":-4,\"BehaviorTags\":[\"condition\",\"end-of-turn-remove\"]}",
            NextEffect = new NextEffect { Name = "Dazed", EffectType = EffectType.Debuff, DurationSeconds = 9 },
            IsSystem = true,
            IsActive = true
        });

        var form = EffectForm.FromTemplate(template);
        form.ASModifier = -3;
        var dto = form.ToTemplateDto(template.Id);

        Assert.AreEqual(template.Id, dto.Id);
        Assert.AreEqual("Stunned", dto.Name);
        Assert.AreEqual(EffectType.Condition, dto.EffectType);
        Assert.AreEqual(("bi-lightning", "#ffc107", "combat,condition"), (dto.IconName, dto.Color, dto.Tags));
        Assert.AreEqual((DurationType.Rounds, (int?)1), (dto.DurationType, dto.DefaultDurationValue));
        Assert.AreEqual("Dazed", dto.NextEffect?.Name);
        var state = EffectState.Deserialize(dto.StateJson);
        Assert.AreEqual(-3, state.ASModifier);
        Assert.AreEqual("Reeling.", state.Description);
        CollectionAssert.AreEqual(new[] { "condition", "end-of-turn-remove" }, state.BehaviorTags);
    }

    [TestMethod]
    [DataRow(DurationType.Minutes, 30, EffectFormDuration.Minutes, 30, DurationType.Minutes, 30)]
    [DataRow(DurationType.Minutes, 5, EffectFormDuration.Minutes, 5, DurationType.Minutes, 5)]
    [DataRow(DurationType.Weeks, 2, EffectFormDuration.Days, 14, DurationType.Days, 14)]
    [DataRow(DurationType.Hours, 0, EffectFormDuration.Permanent, 5, DurationType.Permanent, null)]
    [DataRow(DurationType.UntilRemoved, 3, EffectFormDuration.Permanent, 5, DurationType.Permanent, null)]
    public void FromTemplate_Durations_AsTheFormShowsThemAndBack(DurationType type, int value,
        EffectFormDuration unit, int shown, DurationType storedType, int? storedValue)
    {
        InitServices(seedData: false);
        var template = Template(new EffectTemplateDto { Name = "Timed", EffectType = EffectType.Buff, DurationType = type, DefaultDurationValue = value, IsActive = true });

        var form = EffectForm.FromTemplate(template);
        var dto = form.ToTemplateDto();

        Assert.AreEqual((unit, shown), (form.DurationUnit, form.DurationValue));
        Assert.AreEqual((storedType, storedValue), (dto.DurationType, dto.DefaultDurationValue));
    }

    [TestMethod]
    public void ToTemplateDto_Permanent_StoresNoNextEffect()
    {
        var form = new EffectForm
        {
            Name = "Cursed",
            DurationUnit = EffectFormDuration.Permanent,
            NextEffect = new NextEffect { Name = "Relief", EffectType = EffectType.Buff, DurationSeconds = 3 }
        };

        Assert.IsNull(form.ToTemplateDto().NextEffect, "a permanent effect never runs its course");
        Assert.IsNull(form.DurationSeconds);
    }

    [TestMethod]
    [DataRow("", false)]
    [DataRow(" a ", false)]
    [DataRow("Ok", true)]
    [DataRow("A very long item effect name that goes well past eighty characters, as item effects may", true)]
    public void IsValid_NameLength_TrueFromTwoCharactersWithNoUpperLimit(string name, bool valid) =>
        Assert.AreEqual(valid, new EffectForm { Name = name }.IsValid);

    [TestMethod]
    public void EffectType_ChangedAfterATemplate_DropsTheTemplatesHiddenState()
    {
        InitServices(seedData: false);
        var template = Template(new EffectTemplateDto
        {
            Name = "Stunned", EffectType = EffectType.Condition, DurationType = DurationType.Rounds, DefaultDurationValue = 1,
            StateJson = "{\"ASModifier\":-4,\"BehaviorTags\":[\"condition\",\"end-of-turn-remove\"]}", IsActive = true
        });

        var kept = EffectForm.FromTemplate(template);
        kept.EffectType = EffectType.Condition;
        var changed = EffectForm.FromTemplate(template);
        changed.Name = "Inspired";
        changed.EffectType = EffectType.Buff;
        changed.ASModifier = 2;

        CollectionAssert.AreEqual(new[] { "condition", "end-of-turn-remove" }, EffectState.Deserialize(kept.BehaviorState()).BehaviorTags);
        var state = EffectState.Deserialize(changed.BehaviorState());
        Assert.IsNull(state.BehaviorTags, "another type isn't the template's: its tags don't ride along");
        Assert.AreEqual(2, state.ASModifier);
    }

    [TestMethod]
    public void ApplyFormSettings_DifferentlyCasedKeys_AreAnotherBehaviorsAndKept()
    {
        var json = EffectState.ApplyFormSettings("{\"description\":\"theirs\",\"asModifier\":7}", new EffectState { Description = "Mine" });

        StringAssert.Contains(json, "\"description\":\"theirs\"");
        StringAssert.Contains(json, "\"asModifier\":7");
        Assert.AreEqual("Mine", EffectState.Deserialize(json).Description);
    }
}
