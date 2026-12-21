using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.GamePlay;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The game master's small character changes as commands (GameMechanics/GamePlay/GmCharacterCommands.cs):
/// pending damage and healing, effects and wounds, currency, NPC visibility. Each changes the
/// stored character in one unit of work, for the table's game master only.
/// </summary>
[TestClass]
public class GmCharacterCommandTests : TestBase
{
    private const int Alice = 101, Gm = 42;
    // The table's clock: start + 10 rounds of 3 s
    private const long TableStart = 100_000, TableNow = TableStart + 30;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        // The disposition command's service (and the table's log it writes) come with the stack
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(int AliceCharacter, int Npc, int Elsewhere, Guid TableId);

    /// <summary>Alice's character and an NPC at the GM's table (clocks behind it); a character not at it.</summary>
    private async Task<World> SetupAsync()
    {
        InitServices(seedData: false);
        _ = Services!.GetRequiredService<IPlayerDal>();
        var portal = Portal<CharacterEdit>();
        var alice = portal.Create(Alice); alice.Name = "Alice's"; alice = await alice.SaveAsync();
        var npc = portal.Create(Gm); npc.Name = "Goblin"; npc.IsNpc = true; npc.VisibleToPlayers = false; npc = await npc.SaveAsync();
        var elsewhere = portal.Create(Alice); elsewhere.Name = "Elsewhere"; elsewhere = await elsewhere.SaveAsync();

        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active,
            StartTimeSeconds = TableStart, CurrentRound = 10
        });
        foreach (var (id, playerId) in new[] { (alice.Id, Alice), (npc.Id, Gm) })
            await tableDal.AddCharacterToTableAsync(new TableCharacter
            {
                TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow
            });
        SignIn(Gm, Roles.GameMaster);
        return new World(alice.Id, npc.Id, elsewhere.Id, table.Id);
    }

    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    /// <summary>Moves the table's clock on, as playing rounds does.</summary>
    private async Task AdvanceTableAsync(Guid tableId, int rounds)
    {
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.GetTableAsync(tableId);
        table.CurrentRound += rounds;
        await tableDal.SaveTableAsync(table);
    }
    private Task<CharacterEdit> LoadAsync(int id) => Portal<CharacterEdit>().FetchAsync(id);
    private IActivityLogService ActivityLog => Services!.GetRequiredService<IActivityLogService>();
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);

    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    #region Pools

    [TestMethod]
    [DataRow(HealthPool.Fatigue, true)]
    [DataRow(HealthPool.Fatigue, false)]
    [DataRow(HealthPool.Vitality, true)]
    [DataRow(HealthPool.Vitality, false)]
    public async Task PoolAdjuster_Execute_AddsToThePendingPool(HealthPool pool, bool damage)
    {
        var w = await SetupAsync();

        await Portal<PoolAdjuster>().ExecuteAsync(w.TableId, w.AliceCharacter, pool, damage, 3);
        await Portal<PoolAdjuster>().ExecuteAsync(w.TableId, w.AliceCharacter, pool, damage, 2);

        var c = await LoadAsync(w.AliceCharacter);
        var p = pool == HealthPool.Fatigue ? (c.Fatigue.PendingDamage, c.Fatigue.PendingHealing) : (c.Vitality.PendingDamage, c.Vitality.PendingHealing);
        Assert.AreEqual(damage ? (5, 0) : (0, 5), p);
        var other = pool == HealthPool.Fatigue ? c.Vitality.PendingDamage + c.Vitality.PendingHealing : c.Fatigue.PendingDamage + c.Fatigue.PendingHealing;
        Assert.AreEqual(0, other, "the other pool is untouched");
    }

    [TestMethod]
    public async Task PoolAdjuster_ZeroAmount_RefusedAndNothingSaved()
    {
        var w = await SetupAsync();

        Assert.AreEqual(PoolAdjuster.AmountTooSmall,
            await RefusedAsync(() => Portal<PoolAdjuster>().ExecuteAsync(w.TableId, w.AliceCharacter, HealthPool.Fatigue, true, 0)));

        Assert.AreEqual(0, (await LoadAsync(w.AliceCharacter)).Fatigue.PendingDamage);
    }

    [TestMethod]
    public async Task GmCommands_CharacterNotAtTheTable_RefusedWithAReadableMessage()
    {
        var w = await SetupAsync();

        Assert.AreEqual(GmCharacterChange.NotAtTable,
            await RefusedAsync(() => Portal<PoolAdjuster>().ExecuteAsync(w.TableId, w.Elsewhere, HealthPool.Vitality, true, 1)));
        Assert.AreEqual(GmCharacterChange.NotAtTable,
            await RefusedAsync(() => Portal<EffectRemover>().ExecuteAsync(w.TableId, w.Elsewhere, Guid.NewGuid())));
        Assert.AreEqual(0, (await LoadAsync(w.Elsewhere)).Vitality.PendingDamage);
    }

    [TestMethod]
    public async Task GmCommands_PlayerOrAnotherTablesGm_Refused()
    {
        var w = await SetupAsync();

        foreach (var (who, role) in new[] { (Alice, Roles.Player), (Gm + 1, Roles.GameMaster) })
        {
            SignIn(who, role);
            await Denied(() => Portal<PoolAdjuster>().ExecuteAsync(w.TableId, w.AliceCharacter, HealthPool.Vitality, false, 5));
            await Denied(() => Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, Guid.NewGuid()));
            await Denied(() => Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, "Torso", "Minor", "cut", -1, 1, 0, (long?)null, true));
            await Denied(() => Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, EffectType.Buff, "Blessed", "", "{}", (long?)null, true));
            await Denied(() => Portal<WalletSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, new[] { "GP" }, new[] { 999 }));
            await Denied(() => Portal<PowerPoolSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, "mana:fire", 3));
            await Denied(() => Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Npc, true));
            await Denied(() => Portal<NpcDispositionSetter>().ExecuteAsync(w.TableId, w.Npc, NpcDisposition.Neutral));
        }
    }

    #endregion

    #region Wounds and effects

    [TestMethod]
    public async Task WoundSetter_Add_WoundHealsFromTheTablesTime()
    {
        var w = await SetupAsync();

        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, "Left Arm", "Moderate",
            "sword cut", -2, 1, 0, (long?)3600, true);

        var c = await LoadAsync(w.AliceCharacter);
        var wound = c.Effects.Single(e => e.EffectType == EffectType.Wound);
        Assert.AreEqual("Left Arm", wound.Location);
        var state = WoundState.Deserialize(wound.BehaviorState);
        Assert.AreEqual("sword cut", state.Description);
        Assert.AreEqual(TableNow + 3600, wound.ExpiresAtEpochSeconds, "timed from the table's clock, not the character's 0");
        Assert.AreEqual(TableNow, c.CurrentGameTimeSeconds, "the character's clock caught up with the table");
    }

    [TestMethod]
    public async Task WoundSetter_AddWithHealingZero_HealsOnlyWhenTheGmSays()
    {
        var w = await SetupAsync();

        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, "Left Arm", "Moderate",
            "sword cut", -2, 1, 0, (long?)0, true);

        var wound = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.EffectType == EffectType.Wound);
        Assert.IsNull(wound.ExpiresAtEpochSeconds, "0 = manual healing only, not the severity's usual time");
        Assert.IsNull(WoundState.Deserialize(wound.BehaviorState).ExpiryTimeSeconds);
    }

    [TestMethod]
    public async Task WoundSetter_AddWithNoHealingTime_HealsInTheSeveritysUsualTime()
    {
        var w = await SetupAsync();

        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, "Left Arm", "Moderate",
            "sword cut", -2, 1, 0, (long?)null, true);

        var wound = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.EffectType == EffectType.Wound);
        Assert.AreEqual(TableNow + WoundState.GetDefaultHealingTimeSeconds("Moderate"), wound.ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task WoundSetter_Edit_ChangesTheWound_RemovedMeanwhileRefused()
    {
        var w = await SetupAsync();
        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, "Head", "Minor", "graze", -1, 1, 0, (long?)null, true);
        var woundId = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.EffectType == EffectType.Wound).Id;

        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)woundId, "Head", "Severe", "split scalp", -3, 2, 1, (long?)600, true);

        var wound = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Id == woundId);
        var state = WoundState.Deserialize(wound.BehaviorState);
        Assert.AreEqual("Severe", state.Severity);
        Assert.AreEqual(-3, state.CustomASPenalty);
        Assert.AreEqual(TableNow + 600, wound.ExpiresAtEpochSeconds, "the new healing time is the one that counts");

        await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, woundId);
        Assert.AreEqual(WoundSetter.WoundGone,
            await RefusedAsync(() => Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)woundId, "Head", "Minor", "x", -1, 1, 0, (long?)null, true)));
    }

    [TestMethod]
    public async Task WoundSetter_EditWithoutChangingHealing_KeepsItsHealing_ZeroMeansGmHealsIt()
    {
        var w = await SetupAsync();
        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, "Torso", "Moderate", "stab", -2, 1, 0, (long?)3600, true);
        var before = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.EffectType == EffectType.Wound);
        await AdvanceTableAsync(w.TableId, 5);

        // Description only: the form sends the remaining time back, but it isn't a change
        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)before.Id, "Torso", "Moderate", "deep stab", -2, 1, 0, (long?)1800, false);
        var kept = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Id == before.Id);
        Assert.AreEqual(before.ExpiresAtEpochSeconds, kept.ExpiresAtEpochSeconds);
        Assert.AreEqual(before.CreatedAtEpochSeconds, kept.CreatedAtEpochSeconds);

        // Changed to 0: heals only when the GM says so
        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)before.Id, "Torso", "Moderate", "deep stab", -2, 1, 0, (long?)null, true);
        Assert.IsNull((await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Id == before.Id).ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task WoundSetter_EditDamageAndSeverity_StoredAsANewWoundWouldBe()
    {
        var w = await SetupAsync();
        var minor = WoundState.GetSeverityDefaults("Minor");
        // A custom FAT per tick (not Minor's default) is stored as an override
        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, "Torso", "Minor", "burn",
            minor.asPenalty, minor.fatPerTick + 2, minor.vitPerTick, (long?)null, true);
        var wound = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.EffectType == EffectType.Wound);
        Assert.AreEqual(minor.fatPerTick + 2, WoundState.Deserialize(wound.BehaviorState).CustomFatDamagePerTick);

        // Back to the defaults, at another severity: the overrides go, the wound starts from the new severity
        var severe = WoundState.GetSeverityDefaults("Severe");
        await Portal<WoundSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)wound.Id, "Torso", "Severe", "burn",
            severe.asPenalty, severe.fatPerTick, severe.vitPerTick, (long?)null, false);

        var state = WoundState.Deserialize((await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Id == wound.Id).BehaviorState);
        Assert.IsNull(state.CustomFatDamagePerTick, "the old override would have kept dealing its damage");
        Assert.IsNull(state.CustomASPenalty, "default penalty: it keeps easing as it heals");
        Assert.IsNull(state.FatDamagePerTick);
        Assert.AreEqual("Severe", state.OriginalSeverity);
        Assert.AreEqual("Severe", state.Severity);
    }

    [TestMethod]
    public async Task EffectSetter_EditWithoutChangingDuration_KeepsTheTimeLeft()
    {
        var w = await SetupAsync();
        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, EffectType.Debuff, "Slowed", "", "{}", (long?)30, true);
        var before = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Name == "Slowed");
        await AdvanceTableAsync(w.TableId, 5);

        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)before.Id, EffectType.Debuff, "Slowed (typo fixed)", "", "{}", (long?)30, false);

        var after = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Id == before.Id);
        Assert.AreEqual("Slowed (typo fixed)", after.Name);
        Assert.AreEqual(before.ExpiresAtEpochSeconds, after.ExpiresAtEpochSeconds);
        Assert.AreEqual(before.CreatedAtEpochSeconds, after.CreatedAtEpochSeconds);
    }

    [TestMethod]
    public async Task GmCommands_NothingToChange_CharacterNotSaved()
    {
        var w = await SetupAsync();
        var before = await LoadAsync(w.AliceCharacter);

        var removal = await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, Guid.NewGuid());
        await Portal<WalletSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, new[] { "NOPE" }, new[] { 5 });

        Assert.IsFalse(removal.Removed);
        var after = await LoadAsync(w.AliceCharacter);
        Assert.AreEqual(before.Version, after.Version, "a save would make the player's copy stale for nothing");
        Assert.AreEqual(before.CurrentGameTimeSeconds, after.CurrentGameTimeSeconds, "the clock is only synced for timed changes");
    }

    [TestMethod]
    public async Task EffectSetter_Add_GmEffectTimedFromTheTablesTime()
    {
        var w = await SetupAsync();
        var state = new EffectState { ASModifier = 2 }.Serialize();

        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, EffectType.Buff, "Blessed",
            "a priest's blessing", state, (long?)60, true);

        var effect = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Name == "Blessed");
        Assert.AreEqual(EffectType.Buff, effect.EffectType);
        Assert.AreEqual("GM", effect.Source);
        Assert.AreEqual("a priest's blessing", effect.Description);
        Assert.AreEqual(TableNow, effect.CreatedAtEpochSeconds);
        Assert.AreEqual(TableNow + 60, effect.ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task EffectSetter_Edit_NewDurationFromNow_PermanentWithoutOne()
    {
        var w = await SetupAsync();
        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, EffectType.Buff, "Blessed", "", "{}", (long?)60, true);
        var id = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Name == "Blessed").Id;

        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)id, EffectType.Buff, "Greater Blessing", "more", "{}", (long?)null, true);

        var effect = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Id == id);
        Assert.AreEqual("Greater Blessing", effect.Name);
        Assert.IsNull(effect.ExpiresAtEpochSeconds, "no duration: lasts until removed");

        await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, id);
        Assert.AreEqual(EffectSetter.EffectGone,
            await RefusedAsync(() => Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)id, EffectType.Buff, "x", "", "{}", (long?)null, true)));
    }

    [TestMethod]
    public async Task EffectRemover_Execute_RemovesOnce()
    {
        var w = await SetupAsync();
        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, EffectType.Debuff, "Slowed", "", "{}", (long?)null, true);
        var id = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Name == "Slowed").Id;

        var first = await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, id);
        var second = await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, id);

        Assert.IsTrue(first.Removed);
        Assert.IsFalse(second.Removed, "already gone: nothing to do");
        Assert.IsFalse((await LoadAsync(w.AliceCharacter)).Effects.Any(e => e.Id == id));
    }

    [TestMethod]
    public async Task EffectRemover_SustainedConcentration_RemovesItsLinkedEffectsFromTargetsAtOnce()
    {
        var w = await SetupAsync();
        var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

        // The goblin sustains Hold Person on Alice's character
        var alice = await LoadAsync(w.AliceCharacter);
        var held = effects.CreateChild(EffectType.Debuff, "Held", null, null, "{}");
        var blessed = effects.CreateChild(EffectType.Buff, "Blessed", null, null, "{}");
        alice.Effects.AddEffect(held);
        alice.Effects.AddEffect(blessed);
        _ = await alice.SaveAsync();
        var goblin = await LoadAsync(w.Npc);
        var concentration = effects.CreateChild(EffectType.Concentration, "Sustaining Hold Person", null, null,
            ConcentrationBehavior.CreateSustainedConcentrationState("Hold Person", [held.Id], fatDrainPerRound: 0));
        goblin.Effects.AddEffect(concentration);
        _ = await goblin.SaveAsync();

        var removal = await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.Npc, concentration.Id);

        Assert.IsTrue(removal.Removed);
        CollectionAssert.AreEqual(new[] { w.AliceCharacter }, removal.LinkedEffectsRemovedFrom.ToList());
        alice = await LoadAsync(w.AliceCharacter);
        Assert.IsFalse(alice.Effects.Any(e => e.Id == held.Id), "the held effect ended with the concentration");
        Assert.IsTrue(alice.Effects.Any(e => e.Id == blessed.Id), "other effects stay");
        goblin = await LoadAsync(w.Npc);
        Assert.IsFalse(goblin.Effects.Any(e => e.Id == concentration.Id));
        Assert.AreEqual(0, goblin.PendingLinkedEffectRemovals.Count, "carried out: nothing left for the time system");
    }

    [TestMethod]
    public async Task EffectRemover_PostUseConcentration_PenaltyTimedFromTheTablesTime()
    {
        var w = await SetupAsync(); // Alice's clock is behind the table's
        var alice = await LoadAsync(w.AliceCharacter);
        var concentration = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Lockpicking", null, null,
            ConcentrationBehavior.CreatePostUseSkillState("lockpicking", "Lockpicking", 3,
                interruptionDebuff: new InterruptionDebuffConfig { Name = "Lockpicking Concentration Broken", DurationRounds = 2, GlobalAsPenalty = -1 }));
        alice.Effects.AddEffect(concentration);
        _ = await alice.SaveAsync();

        await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, concentration.Id);

        var debuff = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Name == "Lockpicking Concentration Broken");
        Assert.AreEqual(TableNow + 2 * GameRules.SecondsPerRound, debuff.ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task EffectRemover_PostUseConcentrationPenaltyWaived_NoDebuffAndClockUntouched()
    {
        var w = await SetupAsync();
        var alice = await LoadAsync(w.AliceCharacter);
        var concentration = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Lockpicking", null, null,
            ConcentrationBehavior.CreatePostUseSkillState("lockpicking", "Lockpicking", 3,
                interruptionDebuff: new InterruptionDebuffConfig { Name = "Lockpicking Concentration Broken", DurationRounds = 2, GlobalAsPenalty = -1 }));
        alice.Effects.AddEffect(concentration);
        alice = await alice.SaveAsync();

        var removal = await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, concentration.Id, false);

        Assert.IsTrue(removal.Removed);
        var after = await LoadAsync(w.AliceCharacter);
        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(after));
        Assert.IsFalse(after.Effects.Any(e => e.EffectType == EffectType.Debuff), "the GM waived the penalty");
        Assert.AreEqual(alice.CurrentGameTimeSeconds, after.CurrentGameTimeSeconds, "nothing timed: the clock isn't synced");
    }

    [TestMethod]
    public async Task EffectRemover_OrdinaryEffect_ChangesNoOtherCharacter()
    {
        var w = await SetupAsync();
        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, (Guid?)null, EffectType.Debuff, "Slowed", "", "{}", (long?)null, true);
        var id = (await LoadAsync(w.AliceCharacter)).Effects.Single(e => e.Name == "Slowed").Id;

        var removal = await Portal<EffectRemover>().ExecuteAsync(w.TableId, w.AliceCharacter, id);

        Assert.AreEqual(0, removal.LinkedEffectsRemovedFrom.Count);
    }

    #endregion

    #region Currency and visibility

    [TestMethod]
    public async Task WalletSetter_Execute_SetsTheGivenCurrencies_NegativeIsZero()
    {
        var w = await SetupAsync();
        var before = await LoadAsync(w.AliceCharacter);
        var codes = before.Wallet.Select(e => e.CurrencyCode).ToList();
        Assert.IsTrue(codes.Count >= 2, "the character has a wallet for its setting");

        await Portal<WalletSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, new[] { codes[0], codes[1], "NOPE" }, new[] { 25, -5, 7 });

        var after = await LoadAsync(w.AliceCharacter);
        Assert.AreEqual(25, after.Wallet.Single(e => e.CurrencyCode == codes[0]).Amount);
        Assert.AreEqual(0, after.Wallet.Single(e => e.CurrencyCode == codes[1]).Amount);
        Assert.AreEqual(codes.Count, after.Wallet.Count, "an unknown currency adds nothing");
    }

    [TestMethod]
    public async Task PowerPoolSetter_Execute_SetsTheManaWithinTheMax()
    {
        var w = await SetupAsync();
        var alice = await LoadAsync(w.AliceCharacter);
        var skill = await alice.Skills.AddSkillAsync("Fire Mana", Portal<Reference.SkillList>(), Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        skill.Level = 4;
        alice = await alice.SaveAsync();
        // At a table with no FirstPlayed in its chronicle (it joined before there was one): it has played, so it
        // starts empty
        Assert.AreEqual(0, alice.Pool("mana:fire")!.Current);

        await Portal<PowerPoolSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, "mana:fire", 2);
        Assert.AreEqual((2, 4), ((await LoadAsync(w.AliceCharacter)).Pool("mana:fire")!.Current, 4));

        await Portal<PowerPoolSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, "mana:fire", 99);
        Assert.AreEqual(4, (await LoadAsync(w.AliceCharacter)).Pool("mana:fire")!.Current, "never past the max");
        StringAssert.Contains(await RefusedAsync(() => Portal<PowerPoolSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, "mana:water", 1)),
            "no water mana pool");
    }
    [TestMethod]
    public async Task WalletSetter_AmountsDontMatchCurrencies_Refused()
    {
        var w = await SetupAsync();

        await Assert.ThrowsAsync<DataPortalException>(() => Portal<WalletSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, new[] { "GP", "SP" }, new[] { 1 }));
    }

    [TestMethod]
    public async Task NpcVisibilitySetter_Npc_RevealedAndHidden_PlayersCharacterRefused()
    {
        var w = await SetupAsync();

        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Npc, true);
        Assert.IsTrue((await LoadAsync(w.Npc)).VisibleToPlayers);
        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Npc, false);
        Assert.IsFalse((await LoadAsync(w.Npc)).VisibleToPlayers);

        var message = await RefusedAsync(() => Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.AliceCharacter, false));
        StringAssert.Contains(message, "isn't an NPC");
        Assert.IsTrue((await LoadAsync(w.AliceCharacter)).VisibleToPlayers);
    }

    #endregion

    #region Disposition

    [TestMethod]
    public async Task NpcDispositionSetter_ChangesAndPersists_TheNpcsDisposition()
    {
        var w = await SetupAsync();

        var result = await Portal<NpcDispositionSetter>().ExecuteAsync(w.TableId, w.Npc, NpcDisposition.Friendly);

        Assert.IsTrue(result!.Change!.Changed);
        Assert.AreEqual(NpcDisposition.Friendly, (await LoadAsync(w.Npc)).DefaultDisposition);

        // Unchanged when it already has that disposition: a no-op, reported as such
        var again = await Portal<NpcDispositionSetter>().ExecuteAsync(w.TableId, w.Npc, NpcDisposition.Friendly);
        Assert.IsFalse(again.Change!.Changed);
        Assert.AreEqual(NpcDisposition.Friendly, (await LoadAsync(w.Npc)).DefaultDisposition);
    }

    [TestMethod]
    public async Task NpcDispositionSetter_PlayersCharacterOrNotAtTheTable_Refused()
    {
        var w = await SetupAsync();

        var message = await RefusedAsync(() => Portal<NpcDispositionSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, NpcDisposition.Neutral));
        StringAssert.Contains(message, "isn't an NPC");
        Assert.AreEqual(NpcDisposition.Hostile, (await LoadAsync(w.AliceCharacter)).DefaultDisposition);

        Assert.AreEqual(GmCharacterChange.NotAtTable,
            await RefusedAsync(() => Portal<NpcDispositionSetter>().ExecuteAsync(w.TableId, w.Elsewhere, NpcDisposition.Neutral)));
    }

    [TestMethod]
    public async Task NpcDispositionSetter_LogsTheTurn_GmOnlyWhenTheNpcIsHidden()
    {
        var w = await SetupAsync();
        var log = new List<ActivityLogMessage>();
        using (ActivityLog.Subscribe(w.TableId, m => log.Add(m)))
        {
            // The setup's NPC is hidden from players: the line is the GM's only
            await Portal<NpcDispositionSetter>().ExecuteAsync(w.TableId, w.Npc, NpcDisposition.Friendly);
            Assert.HasCount(1, log);
            Assert.AreEqual("Goblin is now Friendly", log[0].Message);
            Assert.IsTrue(log[0].GmOnly);

            // A visible NPC's disposition is already public in its icon: the line is the table's
            await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Npc, true);
            log.Clear();
            await Portal<NpcDispositionSetter>().ExecuteAsync(w.TableId, w.Npc, NpcDisposition.Neutral);
            Assert.HasCount(1, log);
            Assert.AreEqual("Goblin is now Neutral", log[0].Message);
            Assert.IsFalse(log[0].GmOnly);
        }
    }

    #endregion
}
