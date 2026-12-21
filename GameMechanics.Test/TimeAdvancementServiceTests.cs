using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// End-of-round and time-skip processing for a whole table (<see cref="TimeAdvancementService"/>).
/// </summary>
[TestClass]
public class TimeAdvancementServiceTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private async Task<Guid> AddTableAsync()
    {
        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Camp", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true
        });
        return table.Id;
    }

    private async Task<CharacterEdit> AddCharacterAsync(Guid tableId, string name)
    {
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = name;
        character = await character.SaveAsync();
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });
        return character;
    }

    [TestMethod]
    public async Task AdvanceRounds_HealerFinishesTreatment_PatientSavedFirstStillGetsTheHealing()
    {
        InitServices();
        var tableId = await AddTableAsync();
        // The patient joins first, so it is processed (and used to be saved) before the healer
        var patient = await AddCharacterAsync(tableId, "Patient");
        var healer = await AddCharacterAsync(tableId, "Healer");

        // The patient is short of FAT and VIT
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(patient.Id);
        dto.FatValue = 1;
        dto.VitValue = 1;
        await characterDal.SaveCharacterAsync(dto);

        // The healer's treatment (SV 3) completes at the end of this round
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        healer = await portal.FetchAsync(healer.Id);
        healer.Effects.AddEffect(effects.CreateChild(EffectType.Concentration, "Treating: Patient", null, null,
            ConcentrationBehavior.CreateMedicalHealingState(patient.Id, "Patient", healer.Id, "Healer", "First-Aid",
                successValue: 3, concentrationRounds: 1)));
        _ = await healer.SaveAsync();

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        CollectionAssert.AreEquivalent(new[] { patient.Id, healer.Id }, result.UpdatedCharacterIds);
        var stored = await portal.FetchAsync(patient.Id);
        Assert.IsTrue(stored.Fatigue.PendingHealing > 0 || stored.Fatigue.Value > 1,
            "The healing the healer's completed treatment gave the patient was saved");
        Assert.IsTrue(stored.Vitality.PendingHealing > 0 || stored.Vitality.Value > 1);
        Assert.IsFalse((await portal.FetchAsync(healer.Id)).Effects.Any(e => e.EffectType == EffectType.Concentration),
            "The treatment is over");
    }

    [TestMethod]
    public async Task AdvanceRounds_LooseRoundsLoaded_WeaponKnowsTheirType()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var hunter = await AddCharacterAsync(tableId, "Hunter");
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var items = Services!.GetRequiredService<ICharacterItemDal>();
        async Task<Guid> GiveAsync(ItemTemplate template, int count) => (await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = (await templates.SaveTemplateAsync(template)).Id, OwnerCharacterId = hunter.Id, StackSize = count
        })).Id;
        var shotgun = await GiveAsync(new ItemTemplate { Name = "Shotgun", ItemType = ItemType.Weapon, IsActive = true }, 1);
        var shells = await GiveAsync(new ItemTemplate { Name = "Buck shot", ItemType = ItemType.Ammunition, IsStackable = true, MaxStackSize = 12, IsActive = true }, 12);

        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        hunter = await portal.FetchAsync(hunter.Id);
        hunter.Effects.AddEffect(effects.CreateChild(EffectType.Concentration, "Reloading Shotgun", null, null,
            ConcentrationBehavior.CreateWeaponReloadState(shotgun, shells, 3, isLooseAmmo: true, ammoType: "12 gauge", weaponName: "Shotgun")));
        _ = await hunter.SaveAsync();

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        var state = GameMechanics.Combat.WeaponAmmoState.FromJson((await items.GetItemAsync(shotgun)).CustomProperties);
        Assert.AreEqual(3, state.LoadedAmmo);
        Assert.AreEqual("12 gauge", state.LoadedAmmoType, "A shot reads the round's modifiers by the type loaded");
        Assert.AreEqual(9, (await items.GetItemAsync(shells)).StackSize);
    }

    #region Sustained concentration's linked effects (#208)

    /// <summary>
    /// A target (joined first, so processed first) with a buff linked by id and one linked by
    /// SourceEffectId to the caster's sustained concentration, plus an unrelated buff; all saved.
    /// </summary>
    private async Task<(Guid TableId, int TargetId, int CasterId, Guid ById, Guid BySource, Guid Unrelated)> SustainedSetupAsync(
        int fatDrainPerRound = 0)
    {
        InitServices();
        var tableId = await AddTableAsync();
        var target = await AddCharacterAsync(tableId, "Target");
        var caster = await AddCharacterAsync(tableId, "Caster");

        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        var concentration = effects.CreateChild(EffectType.Concentration, "Sustaining Shield", null, null, null);

        target = await portal.FetchAsync(target.Id);
        var byId = effects.CreateChild(EffectType.Debuff, "Shield", null, null, "{}");
        var bySource = effects.CreateChild(EffectType.Debuff, "Shield glow", null, null, "{}");
        bySource.SourceEffectId = concentration.Id;
        var unrelated = effects.CreateChild(EffectType.Debuff, "Blessed", null, null, "{}");
        target.Effects.AddEffect(byId);
        target.Effects.AddEffect(bySource);
        target.Effects.AddEffect(unrelated);
        _ = await target.SaveAsync();

        caster = await portal.FetchAsync(caster.Id);
        concentration.BehaviorState = ConcentrationBehavior.CreateSustainedConcentrationState("Shield", [byId.Id],
            fatDrainPerRound: fatDrainPerRound);
        caster.Effects.AddEffect(concentration);
        _ = await caster.SaveAsync();

        return (tableId, target.Id, caster.Id, byId.Id, bySource.Id, unrelated.Id);
    }

    private async Task<CharacterEdit> FetchAsync(int id) =>
        await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);

    private async Task AssertLinkedEffectsRemovedAsync(
        (Guid TableId, int TargetId, int CasterId, Guid ById, Guid BySource, Guid Unrelated) w)
    {
        var target = await FetchAsync(w.TargetId);
        Assert.IsFalse(target.Effects.Any(e => e.Id == w.ById), "the effect linked by id is gone (saved)");
        Assert.IsFalse(target.Effects.Any(e => e.Id == w.BySource), "the effect linked by SourceEffectId is gone (saved)");
        Assert.IsTrue(target.Effects.Any(e => e.Id == w.Unrelated), "other effects stay");
        Assert.AreEqual(0, (await FetchAsync(w.CasterId)).PendingLinkedEffectRemovals.Count, "carried out once");
    }

    [TestMethod]
    public async Task AdvanceRounds_CasterTooExhaustedToSustain_LinkedEffectsRemovedFromTarget()
    {
        var w = await SustainedSetupAsync(fatDrainPerRound: 1);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.CasterId);
        dto.FatValue = 1; // the round's drain exhausts the caster: the concentration breaks
        await characterDal.SaveCharacterAsync(dto);

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(w.TableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        Assert.IsFalse((await FetchAsync(w.CasterId)).Effects.Any(e => e.EffectType == EffectType.Concentration),
            "the concentration broke");
        await AssertLinkedEffectsRemovedAsync(w);
        Assert.IsTrue(result.Completions.Any(c => c.Message.Contains("Shield") && c.Message.Contains("Target")),
            string.Join("; ", result.Completions.Select(c => c.Message)));
    }

    [TestMethod]
    public async Task AdvanceRounds_ConcentrationBrokenAndSavedBefore_LinkedEffectsRemovedAtTheAdvance()
    {
        var w = await SustainedSetupAsync();
        // Broken outside the time system (an action, a dropped concentration), and saved
        var caster = await FetchAsync(w.CasterId);
        ConcentrationBehavior.BreakConcentration(caster);
        _ = await caster.SaveAsync();
        Assert.AreEqual(1, (await FetchAsync(w.CasterId)).PendingLinkedEffectRemovals.Count, "the record is saved");
        Assert.IsTrue((await FetchAsync(w.TargetId)).Effects.Any(e => e.Id == w.ById), "not removed yet");

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(w.TableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        await AssertLinkedEffectsRemovedAsync(w);
    }

    [TestMethod]
    public async Task ClearRoundState_OnlyTheCasterLoaded_KeepsTheRecordForTheNextAdvance()
    {
        var w = await SustainedSetupAsync();
        // The caster broke concentration by acting; the target didn't act
        var caster = await FetchAsync(w.CasterId);
        ConcentrationBehavior.BreakConcentration(caster);
        caster.ActionPoints.ActionsTakenThisRound = 1;
        _ = await caster.SaveAsync();
        var service = Services!.GetRequiredService<TimeAdvancementService>();

        // Combat's start/end loads only characters with round state to clear: the caster
        var cleared = await service.ClearRoundStateAsync(w.TableId);

        Assert.AreEqual(0, cleared.Errors.Count, string.Join("; ", cleared.Errors));
        CollectionAssert.AreEqual(new[] { w.CasterId }, cleared.UpdatedCharacterIds);
        Assert.AreEqual(1, (await FetchAsync(w.CasterId)).PendingLinkedEffectRemovals.Count, "not carried out on a partial set");

        var result = await service.AdvanceRoundsAsync(w.TableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        await AssertLinkedEffectsRemovedAsync(w);
    }

    [TestMethod]
    public async Task ProcessTimeSkip_DeadCasterWithEndedConcentration_LinkedEffectsStillRemoved()
    {
        var w = await SustainedSetupAsync();
        var caster = await FetchAsync(w.CasterId);
        ConcentrationBehavior.BreakConcentration(caster);
        caster.DiedAtGameTime = caster.CurrentGameTimeSeconds;
        _ = await caster.SaveAsync();

        var result = await Services!.GetRequiredService<TimeAdvancementService>()
            .ProcessTimeSkipAsync(w.TableId, TimeEventType.EndOfMinute, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        await AssertLinkedEffectsRemovedAsync(w);
    }

    #endregion
}
