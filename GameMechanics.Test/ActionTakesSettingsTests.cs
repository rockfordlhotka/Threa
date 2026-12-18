using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Items;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Skills;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Stage 2 of issue #309 (design/ACTIONS.md "How Long an Action Takes"): the "takes" setting on skill definitions,
/// item uses, item effect toggles and the GM's ad hoc actions. A full-round (or longer) one starts a full-round action
/// (<see cref="FullRoundActions"/>) and is carried out when it completes (<see cref="FullRoundActionCompleter"/>): a
/// check rolled, an item used or switched on.
/// </summary>
[TestClass]
public class ActionTakesSettingsTests : TestBase
{
    private readonly DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private static ActionCost OneAPOneFat => ActionCost.For(ActionCostType.OneAPOneFat);

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();

    #region The setting

    [TestMethod]
    [DataRow(ActionTakes.OneAction, 0, 0)]
    [DataRow(ActionTakes.OneAction, 5, 0)]
    [DataRow(ActionTakes.FullRound, 0, 1)]
    [DataRow(ActionTakes.FullRound, 4, 1)]
    [DataRow(ActionTakes.Rounds, 3, 3)]
    [DataRow(ActionTakes.Rounds, 1, 2)]
    public void Rounds_Setting_TheRoundsItRuns(ActionTakes takes, int takesRounds, int expected)
    {
        Assert.AreEqual(expected, ActionDuration.Rounds(takes, takesRounds));
    }

    [TestMethod]
    public async Task SkillDefinitionEdit_SeveralRoundsFewerThanTwo_Refused()
    {
        InitServices(seedData: false);
        var skill = await Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>().CreateAsync();

        skill.Takes = ActionTakes.Rounds;
        skill.TakesRounds = 1;
        var refused = skill.BrokenRulesCollection.Any(r => r.Property == nameof(SkillDefinitionEdit.Takes));
        skill.TakesRounds = 3;
        var allowed = !skill.BrokenRulesCollection.Any(r => r.Property == nameof(SkillDefinitionEdit.Takes));

        Assert.IsTrue(refused, "N rounds is 2 or more");
        Assert.IsTrue(allowed);
    }

    [TestMethod]
    public async Task SkillDefinitionEdit_FullRoundWithPreUseConcentration_Refused()
    {
        InitServices(seedData: false);
        var skill = await Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>().CreateAsync();
        skill.RequiresPreUseConcentration = true;
        skill.PreUseConcentrationRounds = 2;

        skill.Takes = ActionTakes.FullRound;

        var broken = skill.BrokenRulesCollection.FirstOrDefault(r => r.Property == nameof(SkillDefinitionEdit.Takes));
        Assert.IsNotNull(broken);
        StringAssert.Contains(broken.Description, "pre-use concentration");
        skill.RequiresPreUseConcentration = false;
        Assert.IsFalse(skill.BrokenRulesCollection.Any(r => r.Property == nameof(SkillDefinitionEdit.Takes)),
            "rounds left behind without the setting don't count");
    }

    [TestMethod]
    public async Task SkillDefinitionEdit_Save_StoresHowLongItTakes()
    {
        InitServices(seedData: false);
        var skill = await Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>().CreateAsync();
        skill.Id = "test-ritual";
        skill.Name = "Ritual";
        skill.PrimaryAttribute = "WIL";
        skill.Takes = ActionTakes.Rounds;
        skill.TakesRounds = 3;

        _ = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("test-ritual");
        Assert.AreEqual((ActionTakes.Rounds, 3), (stored!.Takes, stored.TakesRounds));
        var fetched = await Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>().FetchAsync("test-ritual");
        Assert.AreEqual((ActionTakes.Rounds, 3), (fetched.Takes, fetched.TakesRounds));
    }

    [TestMethod]
    [DataRow(SkillCategory.Combat, "test-sword", "Sword")]
    [DataRow(SkillCategory.Medical, "test-first-aid", "First aid")]
    public async Task SkillDefinitionEdit_CombatOrMedicalTakingAFullRound_Refused(SkillCategory category, string id, string name)
    {
        InitServices(seedData: false);
        var skill = await Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>().CreateAsync();
        skill.Id = id;
        skill.Name = name;
        skill.Category = category;

        skill.Takes = ActionTakes.FullRound;

        Assert.IsFalse(skill.CanTakeLonger);
        StringAssert.Contains(skill.BrokenRulesCollection.FirstOrDefault(r => r.Property == nameof(SkillDefinitionEdit.Takes))?.Description,
            "Combat and medical skills take one action");
    }

    [TestMethod]
    public async Task ItemEffectEdit_NotSwitchable_HowLongItTakesIsNotChecked()
    {
        InitServices(seedData: false);
        var effect = Services!.GetRequiredService<IChildDataPortal<ItemEffectEdit>>().CreateChild();
        effect.IsToggleable = true;
        effect.ToggleTakes = ActionTakes.Rounds;
        effect.ToggleTakesRounds = 1;
        var whileSwitchable = effect.BrokenRulesCollection.Any(r => r.Property == nameof(ItemEffectEdit.ToggleTakes));

        effect.IsToggleable = false;

        Assert.IsTrue(whileSwitchable);
        Assert.IsFalse(effect.BrokenRulesCollection.Any(r => r.Property == nameof(ItemEffectEdit.ToggleTakes)),
            "a hidden setting doesn't block the save");
        await Task.CompletedTask;
    }

    [TestMethod]
    public void ItemEffectDefinition_StoredBefore_TakesOneAction()
    {
        // Templates stored before stage 2 have no setting in their JSON: one action, as before
        var effect = System.Text.Json.JsonSerializer.Deserialize<ItemEffectDefinition>("{\"Name\":\"Glow\",\"IsToggleable\":true}")!;
        var template = System.Text.Json.JsonSerializer.Deserialize<ItemTemplate>("{\"Name\":\"Torch\"}")!;
        var skill = System.Text.Json.JsonSerializer.Deserialize<Skill>("{\"Id\":\"x\",\"Name\":\"X\"}")!;

        Assert.AreEqual(0, ItemActivationService.ToggleOnRounds(effect));
        Assert.AreEqual(0, ItemActivationService.UseRounds(template));
        Assert.AreEqual(0, ActionDuration.Rounds(skill.Takes, skill.TakesRounds));
    }

    #endregion

    #region Skills and ad hoc checks

    // A character who has learned Ritual, which takes as long as given; fetched, so its skill definitions are loaded
    private async Task<CharacterEdit> RitualistAsync(ActionTakes takes, int takesRounds = 0)
    {
        var provider = InitServices();
        await provider.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "ritual", Name = "Ritual", Category = SkillCategory.Other, PrimaryAttribute = "WIL",
            Takes = takes, TakesRounds = takesRounds
        });
        var character = Characters.Create(42);
        character.Name = "Alia";
        await character.Skills.AddSkillAsync("Ritual", provider.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            provider.GetRequiredService<IChildDataPortal<SkillEdit>>());
        character = await character.SaveAsync();
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = character.Fatigue.BaseValue;
        return character;
    }

    [TestMethod]
    public async Task UseSkill_FullRoundSkill_StartsAFullRoundActionInsteadOfRolling()
    {
        var c = await RitualistAsync(ActionTakes.FullRound);
        var combat = Services!.GetRequiredService<CombatService>();
        var ritual = SkillCheckContext.Find(c, "Ritual")!;

        var outcome = combat.UseSkill(c, ritual, 9, OneAPOneFat, boost: 1);

        Assert.AreEqual(1, ritual.TakesRounds, "from the definition");
        Assert.IsNull(outcome.Roll, "rolled when it completes");
        Assert.IsTrue(outcome.StartedFullRoundAction);
        StringAssert.Contains(outcome.Describe("Alia"), "Alia: begins Ritual, taking a full round (rolled at the end of the round");
        var action = FullRoundActions.Current(c)!;
        Assert.AreEqual(FullRoundActionKind.Check, action.Payload.Kind);
        Assert.AreEqual((9, 1), (action.Payload.Check!.TargetValue, action.Payload.Check.Boost));
        Assert.IsTrue(FullRoundActions.IsHolding(c), "the round's other AP is held");
        Assert.AreEqual(1, c.ActionPoints.Spent);
    }

    [TestMethod]
    public async Task UseSkill_FullRoundSkillAfterActing_Refused()
    {
        var c = await RitualistAsync(ActionTakes.FullRound);
        var combat = Services!.GetRequiredService<CombatService>();
        combat.PayAction(c, OneAPOneFat);
        var ritual = SkillCheckContext.Find(c, "Ritual")!;

        var refusal = CombatService.SkillCheckRefusal(c, ritual, OneAPOneFat);

        StringAssert.Contains(refusal, "Ritual (a full-round action) takes the whole round");
        Assert.ThrowsExactly<InvalidOperationException>(() => combat.UseSkill(c, ritual, 8, OneAPOneFat));
        Assert.IsNull(FullRoundActions.Current(c));
    }

    [TestMethod]
    public async Task UseSkill_OneActionSkill_RollsAtOnce()
    {
        var c = await RitualistAsync(ActionTakes.OneAction);

        var outcome = Services!.GetRequiredService<CombatService>().UseSkill(c, SkillCheckContext.Find(c, "Ritual")!, 8, OneAPOneFat);

        Assert.IsNotNull(outcome.Roll);
        Assert.IsNull(FullRoundActions.Current(c));
    }

    [TestMethod]
    public async Task AdvanceRounds_ThreeRoundSkill_RolledAtTheEndOfTheThirdRound()
    {
        var c = await RitualistAsync(ActionTakes.Rounds, 3);
        var tableId = await AddTableAsync();
        await JoinAsync(tableId, c.Id);
        Services!.GetRequiredService<CombatService>().UseSkill(c, SkillCheckContext.Find(c, "Ritual")!, 8, OneAPOneFat, boost: 1);
        _ = await c.SaveAsync();
        var time = Services!.GetRequiredService<TimeAdvancementService>();

        var first = await time.AdvanceRoundsAsync(tableId, 1);
        var second = await time.AdvanceRoundsAsync(tableId, 1);
        _dice.Queue4dFPlusResults(2);
        var third = await time.AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, first.Errors.Count + second.Errors.Count + third.Errors.Count, string.Join("; ", third.Errors));
        Assert.IsFalse(first.Completions.Any() || second.Completions.Any());
        var line = third.Completions.Single().Message;
        StringAssert.StartsWith(line, "Alia's Ritual, takes effect: AS ");
        StringAssert.Contains(line, "+ 4dF+ (+2)");
        StringAssert.Contains(line, "vs TV 8");
        var stored = await Characters.FetchAsync(c.Id);
        Assert.AreEqual(line, stored.LastConcentrationCheck, "kept for an NPC agent's get_npc");
        Assert.IsNull(stored.GetConcentrationEffect());
    }

    [TestMethod]
    public async Task CheckAttribute_FullRound_RolledWithTheStoredTvAndBoostWhenItCompletes()
    {
        var c = await RitualistAsync(ActionTakes.OneAction);
        var combat = Services!.GetRequiredService<CombatService>();
        int willAS = ActionAbilityScore.ForAttribute(c, "WIL");

        var outcome = combat.CheckAttribute(c, "WIL", 9, ActionCost.For(ActionCostType.OneAPOneFat, 1, 0), boost: 1,
            takesRounds: 1, name: "Hold the door");
        _dice.Queue4dFPlusResults(1);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(c, FullRoundActions.Current(c)!.Payload);

        Assert.IsNull(outcome.Roll);
        Assert.AreEqual("Hold the door (WIL)", outcome.Name);
        Assert.AreEqual($"Alia's Hold the door (WIL), takes effect: AS {willAS + 1} + 4dF+ (+1) = {willAS + 2} vs TV 9, " +
                        $"{(willAS + 2 >= 9 ? "success" : "failure")} (SV {(willAS + 2 - 9 >= 0 ? "+" : "")}{willAS + 2 - 9})", done!.Line);
    }

    [TestMethod]
    public async Task TakeLongAction_NoRoll_TakesEffect()
    {
        var c = await RitualistAsync(ActionTakes.OneAction);
        Services!.GetRequiredService<CombatService>().TakeLongAction(c, "Light the torch", 1, OneAPOneFat);

        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(c, FullRoundActions.Current(c)!.Payload);

        Assert.AreEqual("Alia's Light the torch takes effect.", done!.Line);
    }

    private async Task<Guid> AddTableAsync()
    {
        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Shrine", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true
        });
        return table.Id;
    }

    private Task JoinAsync(Guid tableId, int characterId) =>
        Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId, CharacterId = characterId, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });

    #endregion

    #region Items

    private sealed record Kit(ItemActivationService Service, ICharacterItemDal Items, int CharacterId);

    // A saved character with 6 AP and 10 FAT
    private async Task<Kit> ItemKitAsync()
    {
        var provider = InitServices();
        var character = Characters.Create(42);
        character.Name = "Vex";
        character = await character.SaveAsync();
        var characterDal = provider.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(character.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        await characterDal.SaveCharacterAsync(dto);
        return new Kit(provider.GetRequiredService<ItemActivationService>(), provider.GetRequiredService<ICharacterItemDal>(), character.Id);
    }

    private async Task<CharacterItem> GiveAsync(Kit k, ItemTemplate template, int stack = 1, EquipmentSlot? equippedIn = null)
    {
        template.IsActive = true;
        template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(template);
        var item = await k.Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = k.CharacterId, StackSize = stack
        });
        if (equippedIn is { } slot)
            await k.Items.EquipItemAsync(item.Id, [slot]);
        return item;
    }

    private Task<CharacterItem> RingAsync(Kit k, ActionTakes takes, int apCost = 0) =>
        GiveAsync(k, new ItemTemplate
        {
            Name = "Ring of Light", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1,
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Glow", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
                    IsToggleable = true, ToggleApCost = apCost, IsActive = true, ToggleTakes = takes
                }
            ]
        }, equippedIn: EquipmentSlot.FingerLeft1);

    private Task<CharacterItem> SalveAsync(Kit k, ActionTakes takes, int takesRounds = 0) =>
        GiveAsync(k, new ItemTemplate
        {
            Name = "Healing salve", ItemType = ItemType.Consumable, IsStackable = true, MaxStackSize = 10,
            UseTakes = takes, UseTakesRounds = takesRounds,
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Soothed", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse, DurationRounds = 5, IsActive = true
                }
            ]
        }, stack: 3);

    [TestMethod]
    public async Task Use_FullRoundItem_StartsAFullRoundActionAndUsesItWhenItCompletes()
    {
        var k = await ItemKitAsync();
        var salve = await SalveAsync(k, ActionTakes.FullRound);

        var outcome = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, salve.Id));
        var c = await Characters.FetchAsync(k.CharacterId);
        var beforeCompletion = (c.Effects.Any(e => e.Name == "Soothed"), (await k.Items.GetItemAsync(salve.Id)).StackSize);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(c, FullRoundActions.Current(c)!.Payload);

        Assert.AreEqual(1, outcome.TakesRounds);
        StringAssert.Contains(outcome.Message, "Vex begins using Healing salve, taking a full round: it takes effect at the end of the round");
        Assert.AreEqual((false, 3), beforeCompletion, "nothing applied or used up until it completes");
        Assert.IsTrue(FullRoundActions.IsHolding(c) || c.ActionPoints.Locked > 0, "the round's other AP is held");
        Assert.AreEqual("Vex uses Healing salve: Soothed (5 rounds).", done!.Line);
        Assert.IsTrue(c.Effects.Any(e => e.Name == "Soothed"));
        Assert.AreEqual(2, (await k.Items.GetItemAsync(salve.Id)).StackSize, "used up when it completes");
    }

    [TestMethod]
    public async Task Use_OneActionItem_UsedAtOnce()
    {
        var k = await ItemKitAsync();
        var salve = await SalveAsync(k, ActionTakes.OneAction);

        var outcome = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, salve.Id));

        Assert.AreEqual(0, outcome.TakesRounds);
        var c = await Characters.FetchAsync(k.CharacterId);
        Assert.IsTrue(c.Effects.Any(e => e.Name == "Soothed"));
        Assert.IsNull(FullRoundActions.Current(c));
    }

    [TestMethod]
    public async Task Toggle_FullRoundSwitchOn_ComesOnWhenItCompletesAndSwitchingOffIsAtOnce()
    {
        var k = await ItemKitAsync();
        var ring = await RingAsync(k, ActionTakes.FullRound, apCost: 1);

        var outcome = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, ring.Id));
        var c = await Characters.FetchAsync(k.CharacterId);
        bool onBefore = c.Effects.Any(e => e.Name == "Glow");
        var heldAfterStart = (c.ActionPoints.Available, c.ActionPoints.Spent);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(c, FullRoundActions.Current(c)!.Payload);
        // The time system removes the completed concentration, gives the held AP back and saves: here, by hand
        c.Effects.RemoveEffect(c.GetConcentrationEffect()!.Id);
        c = await c.SaveAsync();
        var off = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Deactivate, ring.Id));

        Assert.AreEqual(1, outcome.TakesRounds);
        StringAssert.Contains(outcome.Message, "Vex begins turning Glow on (Ring of Light), taking a full round: on at the end of the round (1 AP)");
        Assert.IsFalse(onBefore, "not on until it completes");
        Assert.AreEqual((0, 1), heldAfterStart, "its 1 AP paid, the rest held");
        Assert.AreEqual("Vex turns Glow on (Ring of Light).", done!.Line);
        Assert.AreEqual(0, off.TakesRounds, "switching off is at once");
        Assert.IsFalse((await Characters.FetchAsync(k.CharacterId)).Effects.Any(e => e.Name == "Glow"));
    }

    [TestMethod]
    public async Task Toggle_FullRoundSwitchOnAfterSpendingAp_Refused()
    {
        var k = await ItemKitAsync();
        var ring = await RingAsync(k, ActionTakes.FullRound);
        var c = await Characters.FetchAsync(k.CharacterId);
        Services!.GetRequiredService<CombatService>().PayAction(c, OneAPOneFat);

        var refusal = await k.Service.RefusalAsync(c, new ActivationRequest(ActivationKind.Activate, ring.Id));

        StringAssert.Contains(refusal, "Turn on Glow (a full-round action) takes the whole round");
    }

    [TestMethod]
    public async Task Toggle_SecondFreeFullRoundSwitchOn_RefusedWhileTheFirstHolds()
    {
        var k = await ItemKitAsync();
        var first = await RingAsync(k, ActionTakes.FullRound);
        var second = await GiveAsync(k, new ItemTemplate
        {
            Name = "Torch", ItemType = ItemType.Miscellaneous, EquipmentSlot = EquipmentSlot.FingerRight1,
            Effects = [new ItemEffectDefinition
            {
                Name = "Flame", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
                IsToggleable = true, IsActive = true, ToggleTakes = ActionTakes.FullRound
            }]
        }, equippedIn: EquipmentSlot.FingerRight1);
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, first.Id));

        var refusal = await k.Service.RefusalAsync(await Characters.FetchAsync(k.CharacterId),
            new ActivationRequest(ActivationKind.Activate, second.Id));

        StringAssert.Contains(refusal, "Vex is already taking a full-round action (Turn on Glow) this round");
    }

    [TestMethod]
    public async Task Complete_CharacterCannotAct_NotCarriedOut()
    {
        var k = await ItemKitAsync();
        var salve = await SalveAsync(k, ActionTakes.FullRound);
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, salve.Id));
        var c = await Characters.FetchAsync(k.CharacterId);
        c.IsPassedOut = true;

        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(c, FullRoundActions.Current(c)!.Payload);

        StringAssert.StartsWith(done!.Line, "Vex's Use Healing salve is done, but not carried out:");
        Assert.IsFalse(c.Effects.Any(e => e.Name == "Soothed"));
        Assert.AreEqual(3, (await k.Items.GetItemAsync(salve.Id)).StackSize);
    }

    [TestMethod]
    public async Task Complete_ItemGoneBeforeItCompletes_NotCarriedOut()
    {
        var k = await ItemKitAsync();
        var salve = await SalveAsync(k, ActionTakes.FullRound);
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, salve.Id));
        var c = await Characters.FetchAsync(k.CharacterId);
        await k.Items.DeleteItemAsync(salve.Id);

        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(c, FullRoundActions.Current(c)!.Payload);

        Assert.AreEqual("Vex's Use Healing salve is done, but not carried out: the item no longer exists.", done!.Line);
        Assert.IsFalse(c.Effects.Any(e => e.Name == "Soothed"));
    }

    [TestMethod]
    public async Task AdvanceRounds_FullRoundToggle_ComesOnInTheTablesLog()
    {
        var k = await ItemKitAsync();
        var ring = await RingAsync(k, ActionTakes.FullRound);
        var tableId = await AddTableAsync();
        await JoinAsync(tableId, k.CharacterId);
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, ring.Id));

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        Assert.AreEqual("Vex turns Glow on (Ring of Light).", result.Completions.Single().Message);
        var stored = await Characters.FetchAsync(k.CharacterId);
        Assert.IsTrue(stored.Effects.Any(e => e.Name == "Glow" && e.SourceItemId == ring.Id));
        Assert.IsNull(stored.GetConcentrationEffect());
        Assert.AreEqual(0, stored.ActionPoints.Locked);
    }

    #endregion
}
