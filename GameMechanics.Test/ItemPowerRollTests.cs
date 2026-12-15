using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Items;
using GameMechanics.Powers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Item powers rolled with the wielder's skill (design/POWERS.md stage 5e): an item effect's power settings name the
/// skill (<see cref="PowerCheck.Skill"/>) its fixed-TV check is rolled with; the roll is the skill's AS (level 0 when
/// unlearned) + 4dF+ against the check's TV. A failure still pays what was paid and does nothing.
/// </summary>
[TestClass]
public class ItemPowerRollTests : TestBase
{
    private const long GameTime = 1_000_000;

    /// <summary>A seeded skill the test character hasn't learned: it is rolled at level 0.</summary>
    private const string SkillName = "Awareness";

    private static readonly string Battery = PowerPools.Item(ItemPoolKinds.Battery);
    private static readonly string Charges = PowerPools.Item(ItemPoolKinds.Charges);
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        services.AddGameMechanics();
        GameMechanics.Messaging.InMemory.ServiceCollectionExtensions.AddInMemoryMessaging(services);
    }

    private sealed record Kit(ItemActivationService Service, ICharacterItemDal Items, int CharacterId);

    private async Task<Kit> SetupAsync()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Vex";
        character.CurrentGameTimeSeconds = GameTime;
        character = await character.SaveAsync();
        var characterDal = provider.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(character.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        await characterDal.SaveCharacterAsync(dto);
        return new Kit(provider.GetRequiredService<ItemActivationService>(), provider.GetRequiredService<ICharacterItemDal>(), character.Id);
    }

    private static ItemEffectDefinition Toggle(string name, PowerSettings? power, int apCost = 0) => new()
    {
        Name = name, EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
        IsToggleable = true, ToggleApCost = apCost, IsActive = true, Power = power
    };

    /// <summary>Power settings rolled with <see cref="SkillName"/> against <paramref name="tv"/>, taking <paramref name="amount"/> of a pool.</summary>
    private static PowerSettings Rolled(string? pool, int amount, int tv)
    {
        var power = new PowerSettings { Check = new PowerCheck { Skill = SkillName, TV = tv } };
        if (!string.IsNullOrEmpty(pool))
            power.PoolCosts.Add(new PowerPoolCost { Pool = pool, Amount = amount });
        return power;
    }

    private async Task<CharacterItem> GiveAsync(Kit k, ItemTemplate template, EquipmentSlot? equippedIn = null)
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

    private Task<CharacterItem> ImplantAsync(Kit k, int battery, params ItemEffectDefinition[] effects) =>
        GiveAsync(k, new ItemTemplate
        {
            Name = "Reflex booster", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, Effects = [.. effects],
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = battery }]
        }, EquipmentSlot.FingerLeft1);

    private Task<CharacterEdit> FetchAsync(Kit k) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(k.CharacterId);

    private async Task<long> PoolAsync(Kit k, CharacterItem item, string kind)
    {
        var stored = await k.Items.GetItemAsync(item.Id);
        var c = await FetchAsync(k);
        return ItemPowers.ItemPoolNow(c, stored, stored.Template!, kind);
    }

    /// <summary>The AS the character's roll uses: the skill's AS (level 0 when unlearned), without a multiple-action penalty.</summary>
    private async Task<int> AbilityScoreAsync(Kit k) =>
        SkillLookup.Resolve(await FetchAsync(k), SkillName)!.AbilityScore;

    #region Settings

    [TestMethod]
    public void SettingsRefusal_SkillWithResistanceCheck_Refused()
    {
        var power = new PowerSettings { Check = new PowerCheck { Kind = PowerCheckKind.TargetResistance, Skill = SkillName } };

        StringAssert.Contains(ItemPowers.SettingsRefusal(power, null, toggleable: true), "fixed TV");
    }

    [TestMethod]
    public void SettingsRefusal_SkillWithFixedTV_Allowed()
    {
        var power = new PowerSettings { Check = new PowerCheck { Skill = SkillName, TV = 8 } };

        Assert.IsNull(ItemPowers.SettingsRefusal(power, null, toggleable: true));
    }

    #endregion

    #region Toggles

    [TestMethod]
    public async Task Toggle_RolledToggleSucceeds_ItComesOn()
    {
        var k = await SetupAsync();
        var skillAs = await AbilityScoreAsync(k);
        _dice.Queue4dFPlusResults(2);
        var implant = await ImplantAsync(k, 5, Toggle("Neural boost", Rolled(Battery, 1, tv: skillAs + 1)));

        var on = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));

        StringAssert.Contains(on.Message, "vs TV");
        Assert.IsTrue((await FetchAsync(k)).Effects.Any(e => e.SourceItemId == implant.Id));
    }

    [TestMethod]
    public async Task Toggle_RolledToggleFails_ItStaysOffButItsCostsArePaid()
    {
        var k = await SetupAsync();
        var skillAs = await AbilityScoreAsync(k);
        _dice.Queue4dFPlusResults(-3);
        var implant = await ImplantAsync(k, 5, Toggle("Neural boost", Rolled(Battery, 2, tv: skillAs + 2), apCost: 2));

        var on = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));

        StringAssert.Contains(on.Message, "fails");
        var c = await FetchAsync(k);
        Assert.IsFalse(c.Effects.Any(e => e.SourceItemId == implant.Id));
        Assert.AreEqual(4, c.ActionPoints.Available, "the toggle's AP is still paid");
        Assert.AreEqual(3, await PoolAsync(k, implant, ItemPoolKinds.Battery));
    }

    [TestMethod]
    public async Task Toggle_NoSkill_ThereIsNoRoll()
    {
        var k = await SetupAsync();
        // Nothing queued: were it rolled, the default 4dF+ of 0 would fail against the TV of 8
        var implant = await ImplantAsync(k, 5, Toggle("Glow", new PowerSettings()));

        var on = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));

        Assert.IsTrue((await FetchAsync(k)).Effects.Any(e => e.SourceItemId == implant.Id));
        Assert.IsFalse(on.Message.Contains("vs TV"), on.Message);
    }

    #endregion

    #region Uses

    private static ItemTemplate Wand(int tv, int charges = 0)
    {
        var template = new ItemTemplate
        {
            Name = "Wand of light", ItemType = ItemType.Miscellaneous,
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Light", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse, IsActive = true,
                    DurationRounds = 10, Power = Rolled(charges > 0 ? Charges : null, 1, tv)
                }
            ]
        };
        if (charges > 0)
            template.Pools.Add(new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = charges });
        return template;
    }

    [TestMethod]
    public async Task Use_RolledOnUseEffectFails_ItIsNotAppliedButTheActionIsPaid()
    {
        var k = await SetupAsync();
        var skillAs = await AbilityScoreAsync(k);
        _dice.Queue4dFPlusResults(-4);
        var wand = await GiveAsync(k, Wand(tv: skillAs + 4, charges: 3));

        var used = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, wand.Id));

        StringAssert.Contains(used.Message, "Light fails");
        var c = await FetchAsync(k);
        Assert.IsFalse(c.Effects.Any(e => e.Name == "Light"));
        Assert.AreEqual(5, c.ActionPoints.Available, "the action is still paid");
        Assert.AreEqual(2, await PoolAsync(k, wand, ItemPoolKinds.Charges), "the charge is still paid");
    }

    [TestMethod]
    public async Task Use_RolledOnUseEffectAfterActing_TheRollTakesTheMultipleActionPenalty()
    {
        var k = await SetupAsync();
        // The character has already acted this round, so the roll reads -1 (before the action is paid)
        var dto = await Services!.GetRequiredService<ICharacterDal>().GetCharacterAsync(k.CharacterId);
        dto.ActionsTakenThisRound = 1;
        await Services!.GetRequiredService<ICharacterDal>().SaveCharacterAsync(dto);
        var skillAs = await AbilityScoreAsync(k);
        // AS - 1 (penalty) + 1 = AS, just under the TV: it fails only because of the penalty
        _dice.Queue4dFPlusResults(1);
        var wand = await GiveAsync(k, Wand(tv: skillAs + 1));

        var used = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, wand.Id));

        StringAssert.Contains(used.Message, "fails");
        Assert.IsFalse((await FetchAsync(k)).Effects.Any(e => e.Name == "Light"));
    }

    #endregion
}
