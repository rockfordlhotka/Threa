using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Suppression by tag and by an outside source cut off, and dispel (design/POWERS.md decision 12 and 23, "Built
/// (stage 11)"): an effect a power puts on records the power's tags and the outside sources its cost drew on; a tag
/// suppressed on a character (an anti-magic condition's <c>magical</c>) pauses every power carrying it and every
/// effect those powers put on - the effect stays but does nothing, its clock running on; a source cut off pauses
/// what draws on it; and a power whose outcome carries dispel tags removes the effects those tags name when it lands.
/// </summary>
[TestClass]
public class PowerSuppressionTests : TestBase
{
    private const long Start = 100_000;
    private const long GameTime = 1_000_000;
    private static readonly string Fire = PowerPools.Mana("fire");
    private static readonly string Battery = PowerPools.Item(ItemPoolKinds.Battery);
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ITableDal Tables => Services!.GetRequiredService<ITableDal>();
    private PowerCastingService Casting => Services!.GetRequiredService<PowerCastingService>();
    private ItemActivationService Activation => Services!.GetRequiredService<ItemActivationService>();
    private ExtendedActionService Extended => Services!.GetRequiredService<ExtendedActionService>();
    private ExchangePayments Payments => Services!.GetRequiredService<ExchangePayments>();
    private System.Security.Principal.IPrincipal Caller => Services!.GetRequiredService<ApplicationContext>().User;

    // ----- the rules, in memory: an effect on a character and what suppresses it -----

    private (CharacterEdit Character, IChildDataPortal<EffectRecord> Effects) NewCharacter()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Alia";
        character.CurrentGameTimeSeconds = 1000;
        return (character, provider.GetRequiredService<IChildDataPortal<EffectRecord>>());
    }

    // An effect of the given state on the character, lasting durationSeconds from its clock (null: until removed).
    // A condition: spell buffs don't stack by name, and these tests put several effects on one character
    private static void PutOn(CharacterEdit c, IChildDataPortal<EffectRecord> portal, string name, EffectState state,
        long? durationSeconds = null, Guid? sourceEffectId = null)
    {
        var effect = portal.CreateChild(EffectType.Condition, name, (string?)null, durationSeconds, state.Serialize(),
            c.CurrentGameTimeSeconds);
        if (sourceEffectId != null)
            effect.SourceEffectId = sourceEffectId;
        Assert.IsTrue(c.Effects.AddEffect(effect));
    }

    private static EffectState AntiMagic(params string[] suppresses) => new() { Suppresses = [.. suppresses] };

    private static EffectState MagicalBuff(int strength) => new()
    {
        AttributeModifiers = new() { ["STR"] = strength },
        PowerTags = [PowerTags.Magical]
    };

    [TestMethod]
    public void SuppressedBuff_ModifiersGoneWhileSuppressedAndBackAfter()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Haste", MagicalBuff(2));
        Assert.AreEqual(2, c.Effects.GetAttributeModifier("STR", 10));

        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical));
        Assert.AreEqual(0, c.Effects.GetAttributeModifier("STR", 10), "the buff is suppressed: its modifier is not read");

        // Removing the suppression un-suppresses it on the next read: nothing is stored
        c.Effects.RemoveEffect(c.Effects.Single(e => e.Name == "Anti-magic field").Id);
        Assert.AreEqual(2, c.Effects.GetAttributeModifier("STR", 10));
    }

    [TestMethod]
    public void SuppressedBuff_LightAndVisionNotRead()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Daylight", new EffectState
        {
            Light = new EffectLightDto { BrightMeters = 10, DimMeters = 20 },
            Vision = new EffectVisionDto { SeeInvisible = true },
            PowerTags = [PowerTags.Magical]
        });
        Assert.AreEqual(1, EffectLights.On(c).Count);
        Assert.AreEqual(1, EffectVision.On(c).Count);

        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical));
        Assert.AreEqual(0, EffectLights.On(c).Count, "a suppressed effect gives no light");
        Assert.AreEqual(0, EffectVision.On(c).Count, "a suppressed effect does nothing to sight");
    }

    [TestMethod]
    public void SuppressedEffect_ItsPerTickNumbersDoNotRun()
    {
        var (c, portal) = NewCharacter();
        var fatDamage = c.Vitality.PendingDamage;
        PutOn(c, portal, "Bleeding", new EffectState
        {
            FatDamagePerTick = 2,
            PowerTags = [PowerTags.Magical]
        });
        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical));

        c.Effects.EndOfRound(c.CurrentGameTimeSeconds + 3);

        Assert.AreEqual(fatDamage, c.Vitality.PendingDamage, "a suppressed effect's tick does nothing");
    }

    [TestMethod]
    public void SuppressedEffect_StillExpiresOnTime()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Haste", MagicalBuff(2), durationSeconds: 30);
        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical));

        c.Effects.EndOfRound(c.CurrentGameTimeSeconds + 30);

        Assert.IsFalse(c.Effects.Any(e => e.Name == "Haste"),
            "suppression is not a freeze: the effect's clock runs on and it expires on time");
        Assert.IsTrue(c.Effects.Any(e => e.Name == "Anti-magic field"), "the suppression itself lasts until removed");
    }

    [TestMethod]
    public void SuppressionItselfSuppressed_StillSuppresses()
    {
        var (c, portal) = NewCharacter();
        // An EMP suppressing psionic, and an anti-magic field that is itself a psionic effect: the EMP suppresses
        // the field - but a suppressor always suppresses (default), so the field's magic suppression still counts
        PutOn(c, portal, "EMP", new EffectState { Suppresses = [PowerTags.Psionic] });
        PutOn(c, portal, "Anti-magic field", new EffectState
        {
            Suppresses = [PowerTags.Magical],
            PowerTags = [PowerTags.Psionic]
        });
        PutOn(c, portal, "Haste", MagicalBuff(2));

        Assert.IsTrue(PowerSuppression.IsEffectSuppressed(c, c.Effects.Single(e => e.Name == "Anti-magic field")),
            "the field is suppressed (it carries a tag the EMP suppresses)");
        Assert.AreEqual(0, c.Effects.GetAttributeModifier("STR", 10),
            "a suppression effect that is itself suppressed still suppresses: Haste (magical) is paused");
    }

    [TestMethod]
    public void MutualSuppression_BothSuppressBothPause_AnExtraEffectChangesNothing()
    {
        // Two effects that suppress each other's tags (default: a suppressor always suppresses, whether or not it
        // is itself suppressed): both suppress, and both are paused. An unrelated extra effect changes nothing
        foreach (var withExtra in new[] { false, true })
        {
            var (c, portal) = NewCharacter();
            PutOn(c, portal, "Field A", new EffectState
            {
                Suppresses = [PowerTags.Magical],
                PowerTags = [PowerTags.Psionic],
                AttributeModifiers = new() { ["STR"] = 5 }
            });
            PutOn(c, portal, "Field B", new EffectState
            {
                Suppresses = [PowerTags.Psionic],
                PowerTags = [PowerTags.Magical],
                AttributeModifiers = new() { ["STR"] = 7 }
            });
            if (withExtra)
                PutOn(c, portal, "Haste", MagicalBuff(2));

            CollectionAssert.AreEqual(new[] { PowerTags.Magical, PowerTags.Psionic },
                PowerSuppression.SuppressedTags(c).OrderBy(t => t, StringComparer.Ordinal).ToList(),
                "both tags are suppressed: each suppressor always suppresses");
            Assert.IsTrue(PowerSuppression.IsEffectSuppressed(c, c.Effects.Single(e => e.Name == "Field A")));
            Assert.IsTrue(PowerSuppression.IsEffectSuppressed(c, c.Effects.Single(e => e.Name == "Field B")),
                "both fields are suppressed: each carries a tag the other suppresses");
            Assert.AreEqual(0, c.Effects.GetAttributeModifier("STR", 10),
                "both fields are paused: their modifiers are not read");
            if (withExtra)
                Assert.IsTrue(PowerSuppression.IsEffectSuppressed(c, c.Effects.Single(e => e.Name == "Haste")),
                    "the unrelated effect (magical) is suppressed too");
        }
    }

    [TestMethod]
    public void SelfExemption_OnlyFromItsOwnSuppression_ShellInsideAFieldIsSuppressed()
    {
        // An effect is exempt only from its OWN suppression: an anti-magic shell (magical, suppressing magic)
        // alone still works, but inside another anti-magic field it is suppressed like anything else magical
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Anti-magic shell", new EffectState
        {
            Suppresses = [PowerTags.Magical],
            PowerTags = [PowerTags.Magical],
            AttributeModifiers = new() { ["STR"] = 1 }
        });
        Assert.AreEqual(1, c.Effects.GetAttributeModifier("STR", 10), "alone it works");
        Assert.IsFalse(PowerSuppression.IsEffectSuppressed(c, c.Effects.Single(e => e.Name == "Anti-magic shell")));

        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical));
        Assert.IsTrue(PowerSuppression.IsEffectSuppressed(c, c.Effects.Single(e => e.Name == "Anti-magic shell")),
            "inside another anti-magic field the shell is suppressed");
        Assert.AreEqual(0, c.Effects.GetAttributeModifier("STR", 10),
            "the shell is paused: its own modifier is not read");

        // Its own suppression still suppresses (a suppressor always suppresses): magic stays suppressed here
        PutOn(c, portal, "Haste", MagicalBuff(2));
        Assert.IsTrue(PowerSuppression.IsEffectSuppressed(c, c.Effects.Single(e => e.Name == "Haste")),
            "Haste (magical) is suppressed by the fields");
    }

    [TestMethod]
    public void AntiMagicEffect_ItsOwnTagDoesNotSuppressIt()
    {
        var (c, portal) = NewCharacter();
        // An anti-magic shell that is itself a spell: magical, suppressing magic, with a modifier of its own
        PutOn(c, portal, "Anti-magic shell", new EffectState
        {
            Suppresses = [PowerTags.Magical],
            PowerTags = [PowerTags.Magical],
            AttributeModifiers = new() { ["STR"] = 1 }
        });
        PutOn(c, portal, "Haste", MagicalBuff(2));

        Assert.AreEqual(1, c.Effects.GetAttributeModifier("STR", 10),
            "the shell still works - a suppression doesn't suppress what it carries - while Haste (magical) is suppressed");
    }

    [TestMethod]
    public void EffectWithoutTags_NeverSuppressedByTag()
    {
        var (c, portal) = NewCharacter();
        // A GM's template or an item effect without power settings: no tags in its state
        PutOn(c, portal, "Old blessing", new EffectState { AttributeModifiers = new() { ["STR"] = 3 } });
        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical));

        Assert.AreEqual(3, c.Effects.GetAttributeModifier("STR", 10),
            "(default) an effect stored without tags is never suppressed or dispelled by tag");
    }

    [TestMethod]
    public void EffectFromCutOffSource_PausedAndBackOnRestore()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Plane-touched", new EffectState
        {
            AttributeModifiers = new() { ["STR"] = 2 },
            PowerSources = ["solara"]
        });
        Assert.AreEqual(2, c.Effects.GetAttributeModifier("STR", 10));

        c.CutOffFromSource("solara", null);
        Assert.AreEqual(0, c.Effects.GetAttributeModifier("STR", 10),
            "the source is cut off for the character: the effect it feeds is paused");

        c.RestoreSource("solara");
        Assert.AreEqual(2, c.Effects.GetAttributeModifier("STR", 10),
            "restoring the source un-suppresses it on the next read: nothing is stored");
    }

    [TestMethod]
    public void SuppressedTags_TheUnionOverAllActiveEffects()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Anti-magic field", new EffectState
        {
            Suppresses = [PowerTags.Magical, PowerTags.Divine],
            PowerTags = [PowerTags.Psionic]
        });
        PutOn(c, portal, "Null field", AntiMagic(PowerTags.Psionic));

        // The anti-magic field is psionic: the null field suppresses psionic, so the field is itself suppressed -
        // but a suppressor always suppresses (default), so its magic and divine still count too
        var tags = PowerSuppression.SuppressedTags(c);
        CollectionAssert.AreEqual(new[] { PowerTags.Divine, PowerTags.Magical, PowerTags.Psionic },
            tags.OrderBy(t => t, StringComparer.Ordinal).ToList(),
            "the union over all the active effects, suppressed suppressors included");
        Assert.IsTrue(PowerSuppression.IsEffectSuppressed(c, c.Effects.Single(e => e.Name == "Anti-magic field")),
            "the field is suppressed (it carries a tag the null field suppresses)");
    }

    // ----- the reason a screen says with a suppressed effect (task B's "(suppressed)" title) -----

    [TestMethod]
    public void SuppressionReason_TagSuppressed_NamesTheTagAndTheEffect()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Haste", MagicalBuff(2));
        Assert.IsNull(PowerSuppression.SuppressionReason(c, c.Effects.Single(e => e.Name == "Haste")),
            "an effect that isn't suppressed has no reason");

        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical));
        var haste = c.Effects.Single(e => e.Name == "Haste");
        Assert.AreEqual("magic is suppressed here (Anti-magic field)",
            PowerSuppression.SuppressionReason(c, haste),
            "the tag suppressed by which effect");
    }

    [TestMethod]
    public void SuppressionReason_SourceCutOff_NamesTheSource()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Plane-touched", new EffectState
        {
            AttributeModifiers = new() { ["STR"] = 2 },
            PowerSources = ["solara"]
        });
        Assert.IsNull(PowerSuppression.SuppressionReason(c, c.Effects.Single(e => e.Name == "Plane-touched")));

        c.CutOffFromSource("solara", null);
        Assert.AreEqual("draws on solara, which is cut off from this character",
            PowerSuppression.SuppressionReason(c, c.Effects.Single(e => e.Name == "Plane-touched")),
            "the source cut off for the character (no name known here: the id, review finding 4)");
    }

    [TestMethod]
    public void SuppressionReason_BothTagsAndSource_SaysBoth()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Warded flight", new EffectState
        {
            AttributeModifiers = new() { ["STR"] = 2 },
            PowerTags = [PowerTags.Magical],
            PowerSources = ["solara"]
        });
        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical));
        c.CutOffFromSource("solara", null);

        Assert.AreEqual("magic is suppressed here (Anti-magic field); draws on solara, which is cut off from this character",
            PowerSuppression.SuppressionReason(c, c.Effects.Single(e => e.Name == "Warded flight")));
    }

    [TestMethod]
    public void SuppressionReason_SelfSuppressingShell_None()
    {
        var (c, portal) = NewCharacter();
        // An anti-magic shell that is itself a spell: magical, suppressing magic - it still works, so it has
        // no reason, even while magic is otherwise suppressed
        PutOn(c, portal, "Anti-magic shell", new EffectState
        {
            Suppresses = [PowerTags.Magical],
            PowerTags = [PowerTags.Magical],
            AttributeModifiers = new() { ["STR"] = 1 }
        });
        PutOn(c, portal, "Haste", MagicalBuff(2));

        Assert.IsNull(PowerSuppression.SuppressionReason(c, c.Effects.Single(e => e.Name == "Anti-magic shell")),
            "a suppression doesn't suppress what it carries: it isn't suppressed, so it has no reason");
        Assert.AreEqual("magic is suppressed here (Anti-magic shell)",
            PowerSuppression.SuppressionReason(c, c.Effects.Single(e => e.Name == "Haste")),
            "the shell is the effect Haste is suppressed by");
    }

    // ----- a table, a power and a cast -----

    private int _templateId;
    private Guid _tableId;

    /// <summary>
    /// A table at <see cref="Start"/>, the effect template "Warded" (10 rounds), the power skill "Ward" (2 fire
    /// mana, TV 8, on someone else, magical) as <paramref name="power"/> changes it, and the caster Alia (player
    /// 42) at the table with Fire Mana 5 and Ward 3.
    /// </summary>
    private async Task<CharacterEdit> CasterAsync(Action<PowerSettings>? power = null)
    {
        InitServices();
        var template = await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Warded", EffectType = EffectType.Buff, DurationType = DurationType.Rounds, DefaultDurationValue = 10,
            StateJson = new EffectState().Serialize()
        });
        _templateId = template.Id;
        var settings = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 },
            Outcome = new PowerOutcome { EffectTemplateId = template.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Duration },
            Tags = [PowerTags.Magical]
        };
        power?.Invoke(settings);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "ward", Name = "Ward", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4, Power = settings
        });

        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        _tableId = (await Tables.SaveTableAsync(table)).Id;

        return await CharacterAsync("Alia", 42, ("Fire Mana", 5), ("Ward", 3));
    }

    private async Task<CharacterEdit> CharacterAsync(string name, int playerId, params (string Skill, int Level)[] skills)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        foreach (var (skillName, level) in skills)
        {
            var skill = await character.Skills.AddSkillAsync(skillName,
                Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter
            { TableId = _tableId, CharacterId = character.Id, PlayerId = playerId, CharacterName = name });
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        return await character.SaveAsync();
    }

    /// <summary>Queues the 4dF+ roll that gives SV <paramref name="sv"/> for the caster's Ward against TV 8.</summary>
    private void RollFor(CharacterEdit caster, int sv) =>
        _dice.Queue4dFPlusResults(8 + sv - (PowerCasting.Find(caster, "ward")!.Skill.AbilityScore));

    private static CastRequest Ward(int? targetId = null) => new()
    {
        SkillId = "ward",
        TargetId = targetId,
        Cost = ActionCost.For(ActionCostType.TwoAP)
    };

    // An effect on a stored character (so a cast that reloads it sees it), lasting until removed
    private async Task AddStoredEffectAsync(int characterId, string name, EffectState state,
        EffectType effectType = EffectType.Condition, Guid? sourceEffectId = null, string? source = null)
    {
        var character = await Characters.FetchAsync(characterId);
        var effect = await Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChildAsync(
            effectType, name, (string?)null, (long?)null, state.Serialize(), character.CurrentGameTimeSeconds);
        if (sourceEffectId != null)
            effect.SourceEffectId = sourceEffectId;
        if (source != null)
            effect.Source = source;
        character.Effects.AddEffect(effect);
        character = await character.SaveAsync();
    }

    [TestMethod]
    public async Task Cast_UnderAntiMagic_RefusedWithoutItAllowed()
    {
        var alia = await CasterAsync();
        RollFor(alia, sv: 2);

        var outcome = await Casting.CastAsync(alia.Id, Ward());
        Assert.IsTrue(outcome.Succeeded);
        StringAssert.Contains(outcome.Message, "Warded on Alia", "no suppression: the cast goes on");

        await AddStoredEffectAsync(alia.Id, "Anti-magic field", AntiMagic(PowerTags.Magical));

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "Ward is magical, and magic is suppressed here (Anti-magic field).");

        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "nothing of the refused cast is paid (2 mana for the first cast)");
    }

    [TestMethod]
    public async Task Cast_PowerWithNoTags_NotSuppressed()
    {
        var alia = await CasterAsync(p => p.Tags.Clear());
        await AddStoredEffectAsync(alia.Id, "Anti-magic field", AntiMagic(PowerTags.Magical));
        RollFor(alia, sv: 2);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        Assert.IsTrue(outcome.Succeeded, "(default) a power with no tags is never suppressed by tag");
        StringAssert.Contains(outcome.Message, "Warded on Alia");
    }

    [TestMethod]
    public async Task Cast_FromACutOffSource_Refused_TableAndCharacter()
    {
        var alia = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.Source("solara"), Amount = 1 }]);
        await Services!.GetRequiredService<IPowerSourceDal>().SaveSourceAsync(new PowerSource { Id = "solara", Name = "Solara" });
        await Tables.SetPowerSourceStateAsync(_tableId, "solara", new PowerSourceState { Outages = [new SourceOutage { From = Start - 10 }] });

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "Ward draws on Solara, which is cut off here.",
            "the table's cut-off, the source by its name (review finding 4)");

        // The character's own cut-off, with the table's connected
        await Tables.SetPowerSourceStateAsync(_tableId, "solara", new PowerSourceState { Max = 10, Current = 10, AsOfSeconds = Start });
        var alia2 = await Characters.FetchAsync(alia.Id);
        alia2.CutOffFromSource("solara", null);
        alia2 = await alia2.SaveAsync();

        ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "Ward draws on Solara, which is cut off from this character.",
            "the character's own cut-off (review finding 4)");
    }

    [TestMethod]
    public async Task Reaction_UnderAntiMagic_Refused()
    {
        var alia = await CasterAsync(p =>
        {
            p.Speed = PowerSpeed.Instant;
            p.PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 1 }];
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 7 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self, Range = 0 };
        });
        await AddStoredEffectAsync(alia.Id, "Anti-magic field", AntiMagic(PowerTags.Magical));
        // ReactAsync works on the character in memory: fetch the one the suppression is on
        alia = await Characters.FetchAsync(alia.Id);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.ReactAsync(alia, Ward()));
        StringAssert.Contains(ex.Message, "Ward is magical, and magic is suppressed here (Anti-magic field).");
        Assert.AreEqual(5, alia.Pool(Fire)!.Current, "nothing of the reaction is paid");
    }

    // ----- item powers -----

    private static ItemEffectDefinition Toggle(string name, PowerSettings? power) => new()
    {
        Name = name, EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
        IsToggleable = true, ToggleApCost = 0, IsActive = true, Power = power
    };

    private async Task<(ItemActivationService Service, ICharacterItemDal Items, int CharacterId)> SetupCharacterAsync()
    {
        InitServices();
        var character = Characters.Create(42);
        character.Name = "Vex";
        character.CurrentGameTimeSeconds = GameTime;
        character = await character.SaveAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(character.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        await characterDal.SaveCharacterAsync(dto);
        // A table to be at, as a cast's table is (the GM is player 42)
        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = GameTime;
        _tableId = (await Tables.SaveTableAsync(table)).Id;
        await Tables.AddCharacterToTableAsync(new TableCharacter
            { TableId = _tableId, CharacterId = character.Id, PlayerId = 42, CharacterName = "Vex" });
        return (Activation, Items: Services!.GetRequiredService<ICharacterItemDal>(), CharacterId: character.Id);
    }

    private async Task<CharacterItem> GiveAsync(ItemTemplate template,
        (ItemActivationService Service, ICharacterItemDal Items, int CharacterId) k, EquipmentSlot? equippedIn = null)
    {
        template.IsActive = true;
        template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(template);
        var item = await k.Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = k.CharacterId, StackSize = 1
        });
        if (equippedIn is { } slot)
            await k.Items.EquipItemAsync(item.Id, [slot]);
        return item;
    }

    private Task<CharacterItem> ImplantAsync((ItemActivationService Service, ICharacterItemDal Items, int CharacterId) k,
        int battery, params ItemEffectDefinition[] effects) =>
        GiveAsync(new ItemTemplate
        {
            Name = "Reflex booster", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1,
            Effects = [.. effects], Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = battery }]
        }, k, EquipmentSlot.FingerLeft1);

    private Task<CharacterEdit> FetchAsync((ItemActivationService Service, ICharacterItemDal Items, int CharacterId) k) =>
        Characters.FetchAsync(k.CharacterId);

    [TestMethod]
    public async Task ItemPower_SwitchOnUseAndTrigger_UnderAntiMagic_Refused()
    {
        var k = await SetupCharacterAsync();
        var implant = await ImplantAsync(k, 5,
            Toggle("Wired reflexes", new PowerSettings { PoolCosts = [new PowerPoolCost { Pool = Battery, Amount = 2 }], Tags = [PowerTags.Magical] }),
            Toggle("Auto-injector", new PowerSettings
            {
                PoolCosts = [new PowerPoolCost { Pool = Battery, Amount = 1 }],
                Tags = [PowerTags.Magical],
                Triggers = PowerTriggers.Hurt,
                Lasting = new PowerLasting { DrainPool = Battery, DrainAmount = 1, DrainSeconds = 60 }
            }));
        await AddStoredEffectAsync(k.CharacterId, "Anti-magic field", AntiMagic(PowerTags.Magical));

        // Switched on: refused, nothing paid
        var refusal = await Activation.RefusalAsync(await FetchAsync(k),
            new ActivationRequest(ActivationKind.Activate, implant.Id, EffectName: "Wired reflexes"));
        StringAssert.Contains(refusal, "Wired reflexes is magical, and magic is suppressed here (Anti-magic field).");
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Activation.ChangeAsync(k.CharacterId,
                new ActivationRequest(ActivationKind.Activate, implant.Id, EffectName: "Wired reflexes")));
        StringAssert.Contains(ex.Message, "magic is suppressed here");

        // Used: an On Use power's effect can't be applied
        var wand = await GiveAsync(new ItemTemplate
        {
            Name = "Wand", ItemType = ItemType.Tool,
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Flash", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse, IsActive = true,
                    Power = new PowerSettings { PoolCosts = [new PowerPoolCost { Pool = Battery, Amount = 1 }], Tags = [PowerTags.Magical] }
                }
            ],
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = 3 }]
        }, k);
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Activation.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, wand.Id)));
        StringAssert.Contains(ex.Message, "Flash is magical, and magic is suppressed here");

        // Set off by a trigger: logged as a trigger that can't fire
        var c = await FetchAsync(k);
        var due = ItemPowers.Due(c, new ItemPowers.RoundHealth(10, 8, 10, 10, true)).Single(e => e.Effect.Name == "Auto-injector");
        var line = await Activation.TriggerAsync(c, due);
        StringAssert.Contains(line, "would switch itself on");
        StringAssert.Contains(line, "magic is suppressed here");

        // Nothing was paid: the battery is whole
        var stored = await k.Items.GetItemAsync(implant.Id);
        Assert.AreEqual(5, ItemPowers.ItemPoolNow(await FetchAsync(k), stored, stored.Template!, ItemPoolKinds.Battery));
    }

    // ----- rituals -----

    /// <summary>
    /// A table at <see cref="Start"/>, the ritual power skill "Ward" (magical, 2 fire mana a step, TV 8, Self) and
    /// the leader Alia (player 42) at the table with Fire Mana 5 and Ward 3.
    /// </summary>
    private async Task<CharacterEdit> RitualCasterAsync()
    {
        InitServices();
        var template = await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Warded", EffectType = EffectType.Buff, DurationType = DurationType.Rounds,
            DefaultDurationValue = 10, StateJson = new EffectState().Serialize()
        });
        var settings = new PowerSettings
        {
            Ritual = new PowerRitual(),
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self, Range = 0 },
            Outcome = new PowerOutcome { EffectTemplateId = template.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Duration },
            Tags = [PowerTags.Magical]
        };
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "ward", Name = "Ward", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4, Power = settings
        });
        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        _tableId = (await Tables.SaveTableAsync(table)).Id;
        return await CharacterAsync("Alia", 42, ("Fire Mana", 5), ("Ward", 3));
    }

    [TestMethod]
    public async Task Ritual_BegunThenSuppressed_ItsStepRefused()
    {
        var alia = await RitualCasterAsync();
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        await AddStoredEffectAsync(alia.Id, "Anti-magic field", AntiMagic(PowerTags.Magical));

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" }));
        StringAssert.Contains(ex.Message, "Ward is magical, and magic is suppressed here (Anti-magic field).");

        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(5, alia.Pool(Fire)!.Current, "nothing of the refused step is paid");
    }

    [TestMethod]
    public async Task Ritual_BegunUnderAntiMagic_Refused()
    {
        var alia = await RitualCasterAsync();
        await AddStoredEffectAsync(alia.Id, "Anti-magic field", AntiMagic(PowerTags.Magical));

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(alia.Id, "ward", null));
        StringAssert.Contains(ex.Message, "Ward is magical, and magic is suppressed here (Anti-magic field).");
    }

    // ----- dispel -----

    [TestMethod]
    public async Task Dispel_RemovesTaggedEffects_EndsSustainingConcentration_SwitchesOffAnItemPower()
    {
        var alia = await CasterAsync(p =>
        {
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self, Range = 0 };
            p.Outcome = new PowerOutcome { DispelTags = [PowerTags.Magical] };
            p.Tags.Clear();
        });
        // An item power switched on (magical, draining) and effects on Alia: a magical buff, a magical effect
        // sustained by a concentration, and an effect with no tags. Her clock to the table's first, so the item
        // power's drain starts at the table's time (the dispel cast brings it up too, and the drain is computed
        // from when it started)
        alia = await Characters.FetchAsync(alia.Id);
        alia.CurrentGameTimeSeconds = Start;
        alia = await alia.SaveAsync();
        var k = (Activation, Items: Services!.GetRequiredService<ICharacterItemDal>(), CharacterId: alia.Id);
        var implant = await ImplantAsync(k, 5, Toggle("Wired reflexes",
            new PowerSettings
            {
                PoolCosts = [new PowerPoolCost { Pool = Battery, Amount = 2 }],
                Tags = [PowerTags.Magical],
                Lasting = new PowerLasting { DrainPool = Battery, DrainAmount = 1, DrainSeconds = 60 }
            }));
        await Activation.ChangeAsync(alia.Id, new ActivationRequest(ActivationKind.Activate, implant.Id));

        await AddStoredEffectAsync(alia.Id, "Haste", MagicalBuff(2));
        await AddStoredEffectAsync(alia.Id, "Old blessing", new EffectState { AttributeModifiers = new() { ["STR"] = 3 } });
        var concentration = await Characters.FetchAsync(alia.Id);
        var sustainedState = ConcentrationBehavior.CreateSustainedConcentrationState("Ward", fatDrainPerRound: 1);
        var concEffect = await Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChildAsync(
            EffectType.Concentration, "Sustaining: Ward", (string?)null, (long?)null, sustainedState,
            concentration.CurrentGameTimeSeconds);
        concentration.Effects.AddEffect(concEffect);
        concentration = await concentration.SaveAsync();
        await AddStoredEffectAsync(alia.Id, "Sustained ward", MagicalBuff(1), EffectType.Condition, concEffect.Id);

        RollFor(alia, sv: 2);
        var outcome = await Casting.CastAsync(alia.Id, Ward());
        StringAssert.Contains(outcome.Message, "removes");

        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Haste"), "the magical buff is removed");
        Assert.IsTrue(alia.Effects.Any(e => e.Name == "Old blessing"), "(default) effects with no tags stay");
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Sustained ward"), "the sustained magical effect is removed");
        Assert.IsFalse(alia.Effects.Any(e => e.EffectType == EffectType.Concentration),
            "(default) each removal ends what it is linked to as removing it by hand does: the concentration ends");
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Wired reflexes"), "the item power's switched-on effect is removed");

        // The log names each removal ("Dispel removes Haste from Alia.") - the power is named Ward here
        StringAssert.Contains(outcome.Message, "Ward removes Haste from Alia");

        // The item power's drain writes back what's left when its effect is off (the character's save)
        var stored = await k.Items.GetItemAsync(implant.Id);
        Assert.AreEqual(3, ItemPowers.ItemPoolNow(alia, stored, stored.Template!, ItemPoolKinds.Battery),
            "(default) the switched-on effect switches off and writes back its drain: 2 of the 5 spent switching on");
    }

    [TestMethod]
    public async Task Dispel_AttackHit_RemovesTaggedEffectsFromTheDefender()
    {
        // An attack power with dispel tags: its hit removes the defender's magical effects, as a cast's does
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 3, DispelTags = [PowerTags.Magical] };
            p.Tags.Clear();
        });
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 5));
        await AddStoredEffectAsync(bo.Id, "Haste", MagicalBuff(2));
        await AddStoredEffectAsync(bo.Id, "Old blessing", new EffectState { AttributeModifiers = new() { ["STR"] = 3 } });

        RollFor(alia, sv: 4);
        var id = (await Casting.CastAsync(alia.Id, Ward(bo.Id))).InteractionId!.Value;
        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 5 });
        var hit = await Payments.ApplyHitAsync(Caller, id);

        Assert.IsTrue(hit.Outcome!.Applied);
        // The dispel's removals are their own lines, not "on-hit effects applied" (review finding 7)
        CollectionAssert.Contains(hit.Outcome.EffectsDispelled.ToList(), "Ward removes Haste from Bo");
        Assert.IsFalse(hit.Outcome.EffectsApplied.Contains("Ward removes Haste from Bo"));
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Haste"), "the hit's dispel removes the defender's magical effect");
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Old blessing"), "effects with no tags stay");
    }

    [TestMethod]
    public async Task Dispel_AttackHit_GoesBeforeThePowerOwnEffect_WhichStays()
    {
        // A dispel power that also puts on an effect carrying its own dispel tag (review finding 1): the hit's
        // dispel goes first, as a cast's does, so the effect it puts on is not stripped by it
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 };
            p.Outcome = new PowerOutcome
            {
                DamageType = "Energy", BaseDamage = 3, DispelTags = [PowerTags.Magical],
                EffectTemplateId = _templateId
            };
        });
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 5));
        await AddStoredEffectAsync(bo.Id, "Haste", MagicalBuff(2));

        RollFor(alia, sv: 4);
        var id = (await Casting.CastAsync(alia.Id, Ward(bo.Id))).InteractionId!.Value;
        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 5 });
        var hit = await Payments.ApplyHitAsync(Caller, id);

        Assert.IsTrue(hit.Outcome!.Applied);
        CollectionAssert.Contains(hit.Outcome.EffectsDispelled.ToList(), "Ward removes Haste from Bo");
        CollectionAssert.Contains(hit.Outcome.EffectsApplied.ToList(), "Warded");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Haste"), "the defender's magical effect is removed");
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Warded"),
            "the power's own effect (magical, like its dispel tag) goes on after the dispel and stays");
    }

    // ----- a dispel of a sustained effect on a character it isn't on -----

    /// <summary>
    /// Two characters in memory under one service provider: <paramref name="casterName"/> sustains "Warded"
    /// (magical) on Bo - the effect is on Bo, the concentration it is linked to is on the caster.
    /// </summary>
    private (CharacterEdit Caster, CharacterEdit Target, Guid SustainId) SustainedPair(string casterName)
    {
        var provider = InitServices();
        var portal = provider.GetRequiredService<IChildDataPortal<EffectRecord>>();
        var caster = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        caster.Name = casterName;
        caster.CurrentGameTimeSeconds = 1000;
        var target = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(43);
        target.Name = "Bo";
        target.CurrentGameTimeSeconds = 1000;
        var concentration = portal.CreateChild(EffectType.Concentration, $"Sustaining: {casterName}", (string?)null,
            (long?)null, ConcentrationBehavior.CreateSustainedConcentrationState(casterName), caster.CurrentGameTimeSeconds);
        Assert.IsTrue(caster.Effects.AddEffect(concentration));
        var effect = portal.CreateChild(EffectType.Condition, "Warded", (string?)null, (long?)null,
            new EffectState { PowerTags = [PowerTags.Magical] }.Serialize(), target.CurrentGameTimeSeconds);
        effect.SourceEffectId = concentration.Id;
        effect.Source = casterName;
        Assert.IsTrue(target.Effects.AddEffect(effect));
        return (caster, target, concentration.Id);
    }

    [TestMethod]
    public void Dispel_SustainedOnAnotherCharacter_EndsTheLoadedCastersConcentration_TellsTheGmWhenNot()
    {
        // The caster is loaded in the same unit of work: the dispel on Bo ends the caster's concentration too
        var (caster, target, sustainId) = SustainedPair("Alia");
        var loaded = PowerDispel.RemoveTagged(target, [PowerTags.Magical], [caster]);
        CollectionAssert.AreEqual(new[] { "Warded" }, loaded.Removed.ToList());
        CollectionAssert.AreEqual(Array.Empty<string>(), loaded.GmNotes.ToList());
        Assert.IsFalse(caster.Effects.Any(e => e.Id == sustainId), "the caster's sustaining concentration ends");

        // The caster isn't loaded: the GM is told to end it, as a sustained power's "nothing to sustain" tells
        var (caster2, target2, sustainId2) = SustainedPair("Alia");
        var notLoaded = PowerDispel.RemoveTagged(target2, [PowerTags.Magical]);
        CollectionAssert.AreEqual(new[] { "Warded" }, notLoaded.Removed.ToList());
        CollectionAssert.AreEqual(new[] { "Alia still sustains Warded, which was dispelled: end it." },
            notLoaded.GmNotes.ToList());
        Assert.IsTrue(caster2.Effects.Any(e => e.Id == sustainId2), "the concentration is left for the GM to end");
    }

    [TestMethod]
    public void Dispel_EndsALinkedConcentration_WithoutAnInterruptionPenalty()
    {
        var (c, portal) = NewCharacter();
        // A post-use skill concentration that gives a penalty when broken, with an effect linked to it
        var concentration = portal.CreateChild(EffectType.Concentration, "Concentrating: Lockpicking", (string?)null,
            (long?)null,
            ConcentrationBehavior.CreatePostUseSkillState("lockpicking", "Lockpicking", 3,
                interruptionDebuff: new InterruptionDebuffConfig
                {
                    Name = "Lockpicking Concentration Broken", DurationRounds = 2, GlobalAsPenalty = -1
                }),
            c.CurrentGameTimeSeconds);
        Assert.IsTrue(c.Effects.AddEffect(concentration));
        var linked = portal.CreateChild(EffectType.Condition, "Warded", (string?)null, (long?)null,
            new EffectState { PowerTags = [PowerTags.Magical] }.Serialize(), c.CurrentGameTimeSeconds);
        linked.SourceEffectId = concentration.Id;
        Assert.IsTrue(c.Effects.AddEffect(linked));

        // The dispel removes the effect and ends its concentration: a dispel is not an interruption, so no
        // penalty debuff is applied (review finding 5)
        var result = PowerDispel.RemoveTagged(c, [PowerTags.Magical]);
        CollectionAssert.AreEqual(new[] { "Warded" }, result.Removed.ToList());
        Assert.IsFalse(c.Effects.Any(e => e.Id == concentration.Id), "the linked concentration ends");
        Assert.IsFalse(c.Effects.Any(e => e.EffectType == EffectType.Debuff),
            "no interruption penalty debuff is applied");
    }

    // ----- the second review's findings (task D) -----

    [TestMethod]
    public async Task Dispel_OnlyPower_CastAtSomeone_WaitsForTheirAnswer_WhichLandsTheDispel()
    {
        // A dispel-only power (no effect template, no healing) cast on someone else has its answer waited for
        // too (review finding 1): accepted, its dispel lands on them
        var alia = await CasterAsync(p =>
        {
            p.Outcome = new PowerOutcome { DispelTags = [PowerTags.Magical] };
            p.Tags.Clear();
        });
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 5));
        await AddStoredEffectAsync(bo.Id, "Haste", MagicalBuff(2));
        await AddStoredEffectAsync(bo.Id, "Old blessing", new EffectState { AttributeModifiers = new() { ["STR"] = 3 } });

        RollFor(alia, sv: 1);
        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        Assert.IsNotNull(outcome.OfferId, "the cast waits for Bo's answer");
        StringAssert.Contains(outcome.Message, "waiting for Bo to accept or resist it");
        Assert.IsTrue((await Characters.FetchAsync(bo.Id)).Effects.Any(e => e.Name == "Haste"),
            "nothing is removed before Bo answers");

        var answer = await Services!.GetRequiredService<PowerOfferService>()
            .AnswerAsync(outcome.OfferId!.Value, PowerOfferChoice.Accept);
        Assert.IsTrue(answer.Answered, answer.Message);
        StringAssert.Contains(answer.Message, "Ward removes Haste from Bo");

        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Haste"), "accepting the offer lands the dispel");
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Old blessing"), "(default) effects with no tags stay");
    }

    [TestMethod]
    public async Task Dispel_AttackWithNothingElse_StillCastsAndItsHitRemovesTheTaggedEffect()
    {
        // An attack whose outcome carries only dispel tags is not refused as one that would do nothing on a hit
        // (review finding 2): it casts, and its hit removes the defender's tagged effects
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 };
            p.Outcome = new PowerOutcome { DispelTags = [PowerTags.Magical] };
            p.Tags.Clear();
        });
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 5));
        await AddStoredEffectAsync(bo.Id, "Haste", MagicalBuff(2));
        await AddStoredEffectAsync(bo.Id, "Old blessing", new EffectState { AttributeModifiers = new() { ["STR"] = 3 } });

        RollFor(alia, sv: 4);
        var id = (await Casting.CastAsync(alia.Id, Ward(bo.Id))).InteractionId!.Value;
        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 5 });
        var hit = await Payments.ApplyHitAsync(Caller, id);

        Assert.IsTrue(hit.Outcome!.Applied, "the hit lands");
        CollectionAssert.Contains(hit.Outcome.EffectsDispelled.ToList(), "Ward removes Haste from Bo");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Haste"), "the hit's dispel removes the defender's magical effect");
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Old blessing"), "effects with no tags stay");
    }

    [TestMethod]
    public void ExpiredSuppressor_SuppressesNothing()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Haste", MagicalBuff(2));
        // The anti-magic field runs 30 seconds of game time (review finding 5): its clock runs on while it is
        // on the list, as every effect's does
        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical), durationSeconds: 30);
        Assert.AreEqual(0, c.Effects.GetAttributeModifier("STR", 10), "while it runs, the field suppresses Haste");

        // The character's clock passes the field's end (the effect is still on the list): an expired effect
        // suppresses nothing, as EffectLights.On and EffectVision.On read expired effects
        c.CurrentGameTimeSeconds += 30;
        Assert.AreEqual(2, c.Effects.GetAttributeModifier("STR", 10), "the expired suppressor suppresses nothing");
    }

    // A stored effect row, as the DTO overloads read them (CustomProperties is the behavior state)
    private static CharacterEffect Row(string name, EffectState state, long? expiresAt = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        IsActive = true,
        ExpiresAtEpochSeconds = expiresAt,
        CustomProperties = state.Serialize()
    };

    [TestMethod]
    public void StoredEffectRows_LightsAndVision_SuppressionAppliedLikeTheSheet()
    {
        // The DTO overloads - what the map's token read rebuilds through and the character's save compares
        // with - apply the suppression rule the sheet's read makes (review finding 3): a suppressed effect's
        // light and sight settings are out, an expired one's are out (review finding 5), and a source cut off
        // for the character pauses what draws on it
        var rows = new[]
        {
            Row("Daylight", new EffectState
            {
                Light = new EffectLightDto { BrightMeters = 10, DimMeters = 20 },
                Vision = new EffectVisionDto { SeeInvisible = true },
                PowerTags = [PowerTags.Magical]
            }),
            Row("Anti-magic field", AntiMagic(PowerTags.Magical))
        };
        Assert.AreEqual(0, EffectLights.On(rows, 1000).Count, "the magical light is suppressed by the field");
        Assert.AreEqual(0, EffectVision.On(rows, 1000).Count, "and the effect does nothing to sight");

        // A source cut off for the character pauses what draws on it (its table's cut-off or its own)
        var planeTouched = Row("Plane-touched", new EffectState
        {
            Light = new EffectLightDto { BrightMeters = 5, DimMeters = 10 },
            PowerSources = ["solara"]
        });
        var sourceRows = new[] { planeTouched };
        Assert.AreEqual(1, EffectLights.On(sourceRows, 1000, _ => false).Count, "no source cut off: the light");
        Assert.AreEqual(0, EffectLights.On(sourceRows, 1000, id => id == "solara").Count, "the source cut off");

        // An expired effect gives nothing, and an expired suppressor suppresses nothing (review finding 5)
        var expiredField = Row("Spent field", AntiMagic(PowerTags.Magical), expiresAt: 900);
        var glow = Row("Glow", new EffectState
        {
            Light = new EffectLightDto { BrightMeters = 5, DimMeters = 10 },
            PowerTags = [PowerTags.Magical]
        });
        Assert.AreEqual(1, EffectLights.On(new[] { glow, expiredField }, 1000).Count,
            "the expired field suppresses nothing");
        var expiredGlow = Row("Spent glow", new EffectState
        {
            Light = new EffectLightDto { BrightMeters = 5, DimMeters = 10 }
        }, expiresAt: 900);
        Assert.AreEqual(0, EffectLights.On(new[] { expiredGlow }, 1000).Count, "an expired effect gives no light");
    }

    [TestMethod]
    public async Task Save_SuppressedLightNotAChange_LiftingItIs()
    {
        // The save compares like with like (review finding 3): the lights and vision as stored carry the
        // suppression the stored rows carry (the character's own cut-offs as stored, the table's states as
        // loaded), so a save while a light is suppressed publishes nothing; a save that lifts the suppression
        // is the change the map needs to hear about
        var alia = await CasterAsync();
        await AddStoredEffectAsync(alia.Id, "Daylight", new EffectState
        {
            Light = new EffectLightDto { BrightMeters = 10, DimMeters = 20 },
            PowerTags = [PowerTags.Magical]
        });
        await AddStoredEffectAsync(alia.Id, "Anti-magic field", AntiMagic(PowerTags.Magical));

        var updates = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(_tableId, updates.Add))
        {
            var alia2 = await Characters.FetchAsync(alia.Id);
            alia2.Name = "Alia the Second";
            alia2 = await alia2.SaveAsync();
            Assert.IsFalse(updates.Any(m => m.Kind == MapUpdateKind.VisionChanged),
                "the light is suppressed before and after the save: no change for the map");

            var alia3 = await Characters.FetchAsync(alia.Id);
            alia3.Effects.RemoveEffect(alia3.Effects.Single(e => e.Name == "Anti-magic field").Id);
            alia3 = await alia3.SaveAsync();
            Assert.IsTrue(updates.Any(m => m.Kind == MapUpdateKind.VisionChanged),
                "lifting the suppression brings the light back: the map relights");
        }
    }

    [TestMethod]
    public async Task MapTokens_SuppressedLightsAndVision_AreOutOfTheToken()
    {
        // The map matches the sheet (review finding 3): a token's lights and vision are read with them from
        // SQL over the stored effects; SceneTokenSuppression rebuilds them with suppression - the
        // character's own cut-offs and the table's source states with them - before the view or the facts
        // read them
        var alia = await CasterAsync();
        await AddStoredEffectAsync(alia.Id, "Daylight", new EffectState
        {
            Light = new EffectLightDto { BrightMeters = 10, DimMeters = 20 },
            Vision = new EffectVisionDto { SeeInvisible = true },
            PowerTags = [PowerTags.Magical]
        });

        var scenes = Services!.GetRequiredService<ISceneDal>();
        var scene = await scenes.AddSceneAsync(new SceneDto { TableId = _tableId, Name = "Keep" });
        await scenes.AddTokenAsync(new SceneTokenDto
        {
            SceneId = scene.Id, Kind = SceneTokenKind.Character, CharacterId = alia.Id, Name = "Alia"
        });

        var read = await scenes.GetTokensAsync(scene.Id);
        Assert.AreEqual(1, read.Single().Character!.Lights.Count,
            "the SQL read gives the light: suppression is GameMechanics', not the DAL's");
        Assert.AreEqual(1, read.Single().Character!.Vision.Count);

        var table = await Tables.GetTableAsync(_tableId);
        var characters = Services!.GetRequiredService<ICharacterDal>();
        await GameMechanics.Map.SceneTokenSuppression.ApplyAsync(read, table, characters);
        Assert.AreEqual(1, read.Single().Character!.Lights.Count, "un-suppressed, the token keeps its light");
        Assert.AreEqual(1, read.Single().Character!.Vision.Count);

        await AddStoredEffectAsync(alia.Id, "Anti-magic field", AntiMagic(PowerTags.Magical));
        var tokens = await scenes.GetTokensAsync(scene.Id);
        await GameMechanics.Map.SceneTokenSuppression.ApplyAsync(tokens, table, characters);
        Assert.AreEqual(0, tokens.Single().Character!.Lights.Count, "the suppressed light is out of the map");
        Assert.AreEqual(0, tokens.Single().Character!.Vision.Count, "and so is the suppressed sight setting");
    }

    // ----- the third review's findings -----

    [TestMethod]
    public void ExpiryChangeOnAnEffect_DropsTheSuppressionCache()
    {
        var (c, portal) = NewCharacter();
        PutOn(c, portal, "Haste", MagicalBuff(2));
        // The field runs 30 seconds of game time: while it runs it suppresses Haste
        PutOn(c, portal, "Anti-magic field", AntiMagic(PowerTags.Magical), durationSeconds: 30);
        Assert.AreEqual(0, c.Effects.GetAttributeModifier("STR", 10), "while the field runs, it suppresses Haste");

        // The field's expiry is moved into the past - the effect's own ExpiresAtEpochSeconds changes, not the
        // character's clock. PowerSuppression.Compute reads it to tell an expired effect from one that runs on,
        // so the change drops the cached suppression set: the next read sees the field expired and Haste
        // un-suppressed, not the stale set (the third review's finding 1)
        c.Effects.Single(e => e.Name == "Anti-magic field").ExpiresAtEpochSeconds = c.CurrentGameTimeSeconds - 1;

        Assert.AreEqual(2, c.Effects.GetAttributeModifier("STR", 10),
            "the changed expiry dropped the cache: the field reads expired and suppresses nothing");
    }

    [TestMethod]
    public async Task Dispel_AttackHit_SustainedEffectElsewhere_GoesToTheGmOnly()
    {
        // An attack power with dispel tags: its hit removes the defender's magical effects. One of them is
        // sustained by a caster elsewhere (its concentration is not on the defender), so the dispel leaves the
        // sustaining to be ended - a GM line ("... still sustains ..."), never one of the public hit lines
        // (the third review's finding 2)
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 3, DispelTags = [PowerTags.Magical] };
            p.Tags.Clear();
        });
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 5));
        await AddStoredEffectAsync(bo.Id, "Warded", MagicalBuff(1), EffectType.Condition, Guid.NewGuid(), "Alia");

        RollFor(alia, sv: 4);
        var id = (await Casting.CastAsync(alia.Id, Ward(bo.Id))).InteractionId!.Value;
        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 5 });
        var hit = await Payments.ApplyHitAsync(Caller, id);

        Assert.IsTrue(hit.Outcome!.Applied);
        CollectionAssert.Contains(hit.Outcome.GmNotes.ToList(),
            "Alia still sustains Warded, which was dispelled: end it.");
        Assert.IsFalse(hit.Outcome.EffectsDispelled.Any(l => l.Contains("still sustains")),
            "the sustaining note is its own GM-only line, not one of the public removals");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Warded"), "the hit's dispel removes the sustained effect");
    }

    [TestMethod]
    public async Task RitualStep_SuppressionIsCheckedAfterTheClockComesUpToTheTables()
    {
        var alia = await RitualCasterAsync();
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        // The table's clock runs ahead of Alia's (a character's can lag it). The anti-magic field runs until a
        // time between her lagging clock and the table's: at her clock magic is still suppressed, at the table's
        // the field has run on. The step brings her clock up to the table's before it checks suppression, so the
        // field reads expired and the step is not refused for suppression (the third review's finding 3)
        var table = await Tables.GetTableAsync(_tableId);
        var tableNow = CharacterChronicle.TableTime(table);
        alia = await Characters.FetchAsync(alia.Id);
        alia.CurrentGameTimeSeconds = tableNow - 100;
        var field = await Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChildAsync(
            EffectType.Condition, "Anti-magic field", (string?)null, (long?)null,
            AntiMagic(PowerTags.Magical).Serialize(), alia.CurrentGameTimeSeconds);
        field.ExpiresAtEpochSeconds = tableNow - 50;
        alia.Effects.AddEffect(field);
        alia = await alia.SaveAsync();

        Assert.IsTrue(PowerSuppression.SuppressedTags(alia).Contains(PowerTags.Magical),
            "at Alia's lagging clock the field is still running and magic is suppressed");

        string? refusal = null;
        try
        {
            await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" });
        }
        catch (InvalidOperationException ex)
        {
            refusal = ex.Message;
        }
        Assert.IsFalse(refusal?.Contains("suppressed") ?? false,
            $"the step was refused for suppression although the field had run on by the table's clock: {refusal}");
    }

    [TestMethod]
    public async Task SuppressionReason_SourceCutOff_SaysTheNameTheCharacterCarries()
    {
        var alia = await CasterAsync();
        await Services!.GetRequiredService<IPowerSourceDal>().SaveSourceAsync(new PowerSource { Id = "solara", Name = "Solara" });
        // Refetched after the source was saved: the character carries the library's source names with it, as it
        // carries the table's states (the third review's finding 6)
        alia = await Characters.FetchAsync(alia.Id);
        var portal = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        PutOn(alia, portal, "Plane-touched", new EffectState
        {
            AttributeModifiers = new() { ["STR"] = 2 },
            PowerSources = ["solara"]
        });
        alia.CutOffFromSource("solara", null);

        Assert.AreEqual("draws on Solara, which is cut off from this character",
            PowerSuppression.SuppressionReason(alia, alia.Effects.Single(e => e.Name == "Plane-touched")),
            "the character carries the source's name: the reason says the name, not the id (the third review's finding 6)");
    }

}
