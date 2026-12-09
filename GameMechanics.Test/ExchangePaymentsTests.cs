using System;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Sqlite;
using Threa.Dal.Dto;
using GameMechanics.Time;

namespace GameMechanics.Test;

/// <summary>
/// The exchange owns what its sides pay (design/TARGETED_EXCHANGE.md): a lock-in pays on the
/// character as stored before the side is confirmed; an unlock, a cancel (by either side, with or
/// without a page) refunds each payment once, on the stored character, as whoever paid; a refund
/// that fails stays owed and is retried; a resolved exchange keeps its payments.
/// </summary>
[TestClass]
public class ExchangePaymentsTests : TestBase
{
    private const int PlayerId = 7;
    private static readonly Guid TableId = Guid.NewGuid();
    private DeterministicDiceRoller _dice = new();
    private FlakyUnitOfWork? _unit;
    private FlakyPublisher? _publisher;

    /// <summary>The app's publisher, whose targeting updates or results can be made to fail.</summary>
    private sealed class FlakyPublisher(ITimeEventPublisher inner) : ITimeEventPublisher
    {
        public volatile bool FailUpdates;
        public volatile bool FailResults;

        public Task PublishTargetingUpdateAsync(TargetingUpdateMessage message, CancellationToken cancellationToken = default) =>
            FailUpdates ? throw new InvalidOperationException("The message bus is down.") : inner.PublishTargetingUpdateAsync(message, cancellationToken);
        public Task PublishTargetingResultAsync(TargetingResultMessage message, CancellationToken cancellationToken = default) =>
            FailResults ? throw new InvalidOperationException("The message bus is down.") : inner.PublishTargetingResultAsync(message, cancellationToken);

        public Task PublishTimeEventAsync(TimeEventMessage message, CancellationToken cancellationToken = default) => inner.PublishTimeEventAsync(message, cancellationToken);
        public Task PublishTimeSkipAsync(TimeSkipMessage message, CancellationToken cancellationToken = default) => inner.PublishTimeSkipAsync(message, cancellationToken);
        public Task PublishCombatStateAsync(CombatStateMessage message, CancellationToken cancellationToken = default) => inner.PublishCombatStateAsync(message, cancellationToken);
        public Task PublishCharacterUpdateAsync(CharacterUpdateMessage message, CancellationToken cancellationToken = default) => inner.PublishCharacterUpdateAsync(message, cancellationToken);
        public Task PublishTableUpdateAsync(TableUpdateMessage message, CancellationToken cancellationToken = default) => inner.PublishTableUpdateAsync(message, cancellationToken);
        public Task PublishJoinRequestAsync(JoinRequestMessage message, CancellationToken cancellationToken = default) => inner.PublishJoinRequestAsync(message, cancellationToken);
        public Task PublishCharactersUpdatedAsync(CharactersUpdatedMessage message, CancellationToken cancellationToken = default) => inner.PublishCharactersUpdatedAsync(message, cancellationToken);
        public Task PublishTargetingRequestAsync(TargetingRequestMessage message, CancellationToken cancellationToken = default) => inner.PublishTargetingRequestAsync(message, cancellationToken);
        public Task PublishTargetingResponseAsync(TargetingResponseMessage message, CancellationToken cancellationToken = default) => inner.PublishTargetingResponseAsync(message, cancellationToken);
        public Task PublishTargetingCancelledAsync(TargetingCancelledMessage message, CancellationToken cancellationToken = default) => inner.PublishTargetingCancelledAsync(message, cancellationToken);
        public Task ConnectAsync(CancellationToken cancellationToken = default) => inner.ConnectAsync(cancellationToken);
        public bool IsConnected => inner.IsConnected;
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>
    /// The database's unit of work, which can be made to fail (a locked database) or to wait
    /// inside its transaction (a lock-in still being saved).
    /// </summary>
    private sealed class FlakyUnitOfWork(SqliteDatabase inner) : IUnitOfWork
    {
        public volatile bool Fail;
        /// <summary>When 0 or more: that many more units succeed, then <see cref="Fail"/> turns on.</summary>
        public int FailAfter = -1;
        /// <summary>When 0 or more: that many more units succeed, then one fails with a NotFoundException (not the character's).</summary>
        public int NotFoundAfter = -1;
        /// <summary>Awaited once, inside the next unit's transaction, before its work.</summary>
        public Func<Task>? PauseOnce;

        public Task RunAsync(Func<Task> work) => RunAsync(async () => { await work(); return true; });

        public void AfterCommit(Action action) => inner.AfterCommit(action);

        /// <summary>Awaited once, before the next unit starts its transaction (holding no lock).</summary>
        public Func<Task>? PauseBeforeOnce;

        public async Task<T> RunAsync<T>(Func<Task<T>> work)
        {
            if (Interlocked.Exchange(ref PauseBeforeOnce, null) is { } before)
                await before();
            if (FailAfter >= 0 && Interlocked.Decrement(ref FailAfter) < 0)
            {
                FailAfter = -1;
                Fail = true;
            }
            if (NotFoundAfter >= 0 && Interlocked.Decrement(ref NotFoundAfter) < 0)
            {
                NotFoundAfter = -1;
                throw new NotFoundException("Item not found.");
            }
            if (Fail)
                throw new OperationFailedException("The database is locked.");
            return await inner.RunAsync(async () =>
            {
                if (Interlocked.Exchange(ref PauseOnce, null) is { } pause)
                    await pause();
                return await work();
            });
        }
    }

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        services.AddSingleton<ITimeEventPublisher>(sp =>
            _publisher = new FlakyPublisher(ActivatorUtilities.CreateInstance<InMemoryTimeEventPublisher>(sp)));
        services.AddSingleton(sp => _unit = new FlakyUnitOfWork(sp.GetRequiredService<SqliteDatabase>()));
        services.AddSingleton<IUnitOfWork>(sp => sp.GetRequiredService<FlakyUnitOfWork>());
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ExchangePayments Payments => Services!.GetRequiredService<ExchangePayments>();
    private ITargetingInteractionManager Targeting => Services!.GetRequiredService<ITargetingInteractionManager>();
    private IPrincipal Caller => Services!.GetRequiredService<ApplicationContext>().User;
    private FlakyUnitOfWork Unit => _unit ??= (FlakyUnitOfWork)Services!.GetRequiredService<IUnitOfWork>();
    private FlakyPublisher Publisher => _publisher ??= (FlakyPublisher)Services!.GetRequiredService<ITimeEventPublisher>();

    private void Init(DeterministicDiceRoller? dice = null)
    {
        _dice = dice ?? new DeterministicDiceRoller();
        InitServices(seedData: false);
        Payments.RetryInterval = TimeSpan.FromMilliseconds(50);
    }

    /// <summary>A stored character with 6 AP and 10 FAT (an NPC, or player 7's character).</summary>
    private async Task<int> CharacterAsync(string name, bool isNpc)
    {
        var character = Characters.Create(isNpc ? 42 : PlayerId);
        character.Name = name;
        character.IsNpc = isNpc;
        character = await character.SaveAsync();
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(character.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        await dal.SaveCharacterAsync(dto);
        return character.Id;
    }

    private static TargetingAttackerData Sword() => new()
    {
        ActionType = TargetingActionType.MeleeAttack,
        SkillAS = 12,
        WeaponName = "Sword",
        WeaponDamageClass = 1,
        ActionCostType = ActionCostType.OneAPOneFat
    };

    private static TargetingDefenderData Dodge() => new()
    {
        DefenseType = DefenseType.Dodge,
        DodgeAS = 9,
        DefenseCostType = ActionCostType.OneAPOneFat
    };

    private async Task<Guid> StartAsync(int attackerId, int defenderId, TargetingAttackerData? attack = null)
    {
        var (interaction, _) = await Targeting.StartInteractionAsync(TableId, attackerId, "Ligo", defenderId, "Brigand", attack ?? Sword());
        return interaction.InteractionId;
    }

    private async Task<(int AP, int FAT)> PoolsAsync(int id)
    {
        var stored = await Characters.FetchAsync(id);
        return (stored.ActionPoints.Available, stored.Fatigue.Value);
    }

    private static IPrincipal Principal(int playerId, params string[] roles) =>
        new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, playerId.ToString()) }
                .Concat(roles.Select(r => new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, r))),
            "test"));

    #region Lock-in

    [TestMethod]
    public async Task LockInAttackAsync_AttackerSavedElsewhereSincePageLoadedIt_PaysOnTheStoredCharacterThenConfirms()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var pageCopy = await Characters.FetchAsync(ligo);
        var other = await Characters.FetchAsync(ligo);
        other.ActionPoints.Available = 5; // round processing, the GM
        _ = await other.SaveAsync();
        var id = await StartAsync(ligo, brigand);

        var result = await Payments.LockInAttackAsync(Caller, id);

        Assert.AreEqual(LockInStatus.Confirmed, result.Status, result.Message);
        Assert.IsTrue(result.Paid);
        Assert.AreEqual((4, 9), await PoolsAsync(ligo), "Paid from the stored 5 AP, not the page's 6");
        Assert.IsTrue(Targeting.GetInteraction(id)!.AttackerConfirmed);
        Assert.AreNotEqual(pageCopy.Version, (await Characters.FetchAsync(ligo)).Version, "Saved");
    }

    [TestMethod]
    public async Task LockInAttackAsync_StoredCharacterCannotPay_RefusedUnconfirmedAndNothingCharged()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var drained = await Characters.FetchAsync(ligo);
        drained.ActionPoints.Available = 0;
        drained = await drained.SaveAsync();
        var id = await StartAsync(ligo, brigand);

        var result = await Payments.LockInAttackAsync(Caller, id);

        Assert.AreEqual(LockInStatus.Refused, result.Status);
        Assert.AreEqual("Not enough AP or FAT left for this attack.", result.Message);
        Assert.IsFalse(Targeting.GetInteraction(id)!.AttackerConfirmed, "No confirm without a saved payment");
        Assert.AreEqual(drained.Version, (await Characters.FetchAsync(ligo)).Version, "Not saved");
    }

    [TestMethod]
    public async Task LockInAttackAsync_NotEnoughAmmoLoaded_RefusedWithoutLoading()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            SkillAS = 12,
            WeaponName = "Pistol",
            ActionCostType = ActionCostType.OneAPOneFat,
            FireMode = FireMode.Burst,
            BurstSize = 3,
            CurrentLoadedAmmo = 1
        };
        var id = await StartAsync(ligo, brigand, attack);

        var result = await Payments.LockInAttackAsync(Caller, id);

        Assert.AreEqual(LockInStatus.Refused, result.Status);
        StringAssert.Contains(result.Message, "3 rounds needed, 1 loaded");
        Assert.AreEqual((6, 10), await PoolsAsync(ligo));
    }

    // Stage 17: the attacker's panel switched to a melee weapon that doesn't reach the target on the battle map
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task LockInAttackAsync_RefusedByTheMap_RefusedUnlessTheGmAllowedIt(bool allowedByGm, bool confirmed)
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var facts = new GameMechanics.Map.MapTargetFacts { Known = true, Meters = 3, RangeValue = 2 };
        var dagger = new MeleeWeaponInfo { Name = "Dagger", SkillName = "Swords", Reach = 1 };
        var spear = new MeleeWeaponInfo { Name = "Spear", SkillName = "Swords", Reach = 2 };
        var attack = Sword().With(new AttackChoices(), spear).WithMap(facts, null, null, targetName: "Brigand");
        if (allowedByGm)
            attack = attack.AllowedByGm();
        attack = attack.With(new AttackChoices(), dagger);
        Assert.AreEqual(!allowedByGm, attack.IsRefusedByMap);
        var id = await StartAsync(ligo, brigand, attack);

        var result = await Payments.LockInAttackAsync(Caller, id);

        Assert.AreEqual(confirmed ? LockInStatus.Confirmed : LockInStatus.Refused, result.Status, result.Message);
        if (!confirmed)
        {
            Assert.AreEqual("Brigand is out of reach: 3 m away; the Dagger reaches Range 1 (1 m).", result.Message);
            Assert.AreEqual((6, 10), await PoolsAsync(ligo), "Nothing charged");
        }
    }

    // Stage 17 (review): a melee attack is checked again at lock-in with the tokens where they are now, not where they
    // were when it was built (1.5 m squares, 1 m tokens)
    [TestMethod]
    [DataRow(2.5, true, DisplayName = "Built beside him, he stepped away: refused")]
    [DataRow(5.5, false, DisplayName = "Built 5 m off (refused then), he came beside him: locks in")]
    public async Task LockInAttackAsync_MeleeTokensMovedSinceBuilt_TheMapNowDecides(double builtAt, bool refused)
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var scenes = Services!.GetRequiredService<ISceneDal>();
        var scene = await scenes.AddSceneAsync(new SceneDto
        {
            TableId = TableId,
            Name = "Yard",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1.5 } }
        });
        await scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = ligo, Name = "Ligo", X = 1.5, Y = 1.5 });
        await scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = brigand, Name = "Brigand", X = builtAt, Y = 1.5 });
        await Services!.GetRequiredService<ITableDal>().SetActiveSceneAsync(TableId, scene.Id);
        var maps = Services!.GetRequiredService<GameMechanics.Map.MapQueries>();
        var attack = new AttackOptionsFacts(Sword()).With(await maps.GetFactsAsync(TableId, ligo, brigand));
        Assert.AreEqual(builtAt > 2.5, attack.IsRefusedByMap, "As built");
        // Then he moves: away from Ligo, or up beside him
        var token = (await scenes.GetTokensAsync(scene.Id)).Single(t => t.CharacterId == brigand);
        await scenes.MoveTokenAsync(token.Id, builtAt > 2.5 ? 2.5 : 5.5, 1.5);
        var id = await StartAsync(ligo, brigand, attack);

        var result = await Payments.LockInAttackAsync(Caller, id);

        Assert.AreEqual(refused ? LockInStatus.Refused : LockInStatus.Confirmed, result.Status, result.Message);
        if (refused)
        {
            Assert.AreEqual("Brigand is out of reach: 5 m away; the Sword reaches Range 1 (1 m).", result.Message);
            Assert.AreEqual((6, 10), await PoolsAsync(ligo), "Nothing charged");
        }
        else
        {
            Assert.IsFalse(Targeting.GetInteraction(id)!.AttackerData.IsRefusedByMap, "Confirmed with the map as it is now");
        }
    }

    // A melee attack with the map's facts, as AttackOptions.WithMap builds it
    private sealed record AttackOptionsFacts(TargetingAttackerData Attack)
    {
        public TargetingAttackerData With(GameMechanics.Map.MapTargetFacts facts) =>
            Attack.WithMap(facts, null, GameMechanics.Map.MapTargeting.Refusal(TargetingActionType.MeleeAttack, facts, "Brigand",
                weaponName: Attack.WeaponName), targetName: "Brigand");
    }

    [TestMethod]
    public async Task LockInAttackAsync_TwoClicksAtOnce_ChargesOnce()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);

        var results = await Task.WhenAll(Payments.LockInAttackAsync(Caller, id), Payments.LockInAttackAsync(Caller, id));

        Assert.IsTrue(results.All(r => r.Confirmed));
        Assert.AreEqual(1, results.Count(r => r.Paid), "The second finds the side locked in");
        Assert.AreEqual((5, 9), await PoolsAsync(ligo));
    }

    [TestMethod]
    public async Task LockInDefenseAsync_NpcSavedSinceGmLoadedIt_PaysOnTheStoredNpcAndAttachesItsEquipment()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var other = await Characters.FetchAsync(brigand);
        other.ActionPoints.Available = 5; // an NPC agent, round processing
        _ = await other.SaveAsync();
        var id = await StartAsync(ligo, brigand);
        var dodge = Dodge();
        dodge.IsDefenseless = true;

        var result = await Payments.LockInDefenseAsync(Caller, id, dodge);

        Assert.AreEqual(LockInStatus.Confirmed, result.Status, result.Message);
        Assert.AreEqual((4, 9), await PoolsAsync(brigand));
        Assert.IsFalse(dodge.IsDefenseless, "The NPC's state is attached for damage resolution");
        Assert.AreSame(dodge, Targeting.GetInteraction(id)!.DefenderData, "The defense paid for is the one confirmed");
        Assert.IsTrue(Targeting.GetInteraction(id)!.DefenderConfirmed);
    }

    [TestMethod]
    public async Task LockInDefenseAsync_PlayerDefendsWithTheirOwnCharacter_PaysAsThePlayer()
    {
        Init();
        var npc = await CharacterAsync("Brigand", isNpc: true);
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var id = await StartAsync(npc, ligo);
        await Targeting.UpdateDefenderDataAsync(id, Dodge());

        var result = await Payments.LockInDefenseAsync(Principal(PlayerId, "Player"), id);

        Assert.AreEqual(LockInStatus.Confirmed, result.Status, result.Message);
        Assert.AreEqual((5, 9), await PoolsAsync(ligo));
    }

    [TestMethod]
    public async Task LockInDefenseAsync_PassiveDefense_ConfirmsWithoutCharging()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var before = await Characters.FetchAsync(brigand);
        var id = await StartAsync(ligo, brigand);

        var result = await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });

        Assert.IsTrue(result.Confirmed);
        Assert.IsFalse(result.Paid);
        Assert.AreEqual(before.Version, (await Characters.FetchAsync(brigand)).Version, "Nothing to save");
    }

    [TestMethod]
    public async Task LockInDefenseAsync_FreeParryNoLongerInParryMode_Refused()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);

        var result = await Payments.LockInDefenseAsync(Caller, id,
            new TargetingDefenderData { DefenseType = DefenseType.Parry, IsInParryMode = true, ParryAS = 10 });

        Assert.AreEqual(LockInStatus.Refused, result.Status);
        StringAssert.Contains(result.Message, "no longer in parry mode");
        Assert.IsFalse(Targeting.GetInteraction(id)!.DefenderConfirmed);
    }

    [TestMethod]
    public async Task LockInAttackAsync_ExchangeAlreadyCancelled_EndedAndNothingCharged()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Targeting.CancelAsync(id, "The GM called it off");

        var result = await Payments.LockInAttackAsync(Caller, id);

        Assert.AreEqual(LockInStatus.Ended, result.Status);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo));
    }

    [TestMethod]
    public async Task LockInAttackAsync_CancelledWhileThePaymentIsSaved_RefundedNotConfirmed()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        var paying = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        Unit.PauseOnce = async () =>
        {
            paying.SetResult();
            await cancelled.Task;
        };

        var lockIn = Payments.LockInAttackAsync(Caller, id);
        await paying.Task;
        await Targeting.CancelAsync(id, "The defender left");
        cancelled.SetResult();
        var result = await lockIn;

        Assert.AreEqual(LockInStatus.Ended, result.Status);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo), "Paid, then given back");
        Assert.AreEqual(0, Payments.OwedCount(id));
    }

    #endregion

    #region Unlock, cancel, abandoned

    [TestMethod]
    public async Task UnlockAsync_LockedInAttack_UnconfirmsAndRefundsOnce()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);

        var first = await Payments.UnlockAsync(id, ExchangeSide.Attacker);
        var second = await Payments.UnlockAsync(id, ExchangeSide.Attacker);

        Assert.IsTrue(first.Done);
        Assert.IsNull(first.Message);
        Assert.IsTrue(second.Done, "Nothing locked in: nothing to do");
        Assert.IsFalse(Targeting.GetInteraction(id)!.AttackerConfirmed);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo), "Refunded once, not twice");

        // Locked in again: paid again
        Assert.IsTrue((await Payments.LockInAttackAsync(Caller, id)).Paid);
        Assert.AreEqual((5, 9), await PoolsAsync(ligo));
    }

    [TestMethod]
    public async Task UpdateDefenderDataAsync_ConfirmedDefenseChangedWithoutUnlock_PaymentRefunded()
    {
        // The defense panel sends a changed defense as unconfirmed: what it paid goes back
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInDefenseAsync(Caller, id, Dodge());

        await Targeting.UpdateDefenderDataAsync(id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });
        await Payments.SettleAsync(id);

        Assert.AreEqual((6, 10), await PoolsAsync(brigand));
    }

    [TestMethod]
    public async Task CancelAsync_AttackLockedInAfterAnUnlockedDefense_EachPaymentRefundedOnce()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand, Sword());
        await Payments.LockInDefenseAsync(Caller, id, Dodge());
        // (both locked in would resolve: the defense is unlocked, then the attack locked in)
        await Payments.UnlockAsync(id, ExchangeSide.Defender);
        await Payments.LockInAttackAsync(Caller, id);
        Assert.AreEqual((5, 9), await PoolsAsync(ligo));
        Assert.AreEqual((6, 10), await PoolsAsync(brigand));

        var result = await Payments.CancelAsync(id, "Cancelled by attacker");

        Assert.IsTrue(result.Done);
        Assert.AreEqual(TargetingState.Cancelled, Targeting.GetInteraction(id)!.State);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo));
    }

    [TestMethod]
    public async Task CancelledByTheOtherSide_DefenderPageGone_RefundedAsWhoeverPaid()
    {
        // The GM locked in the NPC's dodge and left; the player attacking it calls the attack off
        // from their own page (a player can't change an NPC): the exchange refunds the NPC as the GM
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        var gm = Principal(42, "GameMaster");
        await Payments.LockInDefenseAsync(gm, id, Dodge());
        Assert.AreEqual((5, 9), await PoolsAsync(brigand));

        SignIn(PlayerId, "Player");
        await Targeting.CancelAsync(id, "Cancelled by attacker"); // straight to the manager, no owner call
        await Payments.SettleAsync(id);

        SignIn(42, "Administrator");
        Assert.AreEqual((6, 10), await PoolsAsync(brigand));
        Assert.AreEqual(0, Payments.OwedCount(id));
    }

    [TestMethod]
    public async Task Refund_DatabaseLocked_StaysOwedAndIsRetriedUntilStored()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInDefenseAsync(Caller, id, Dodge());

        Unit.Fail = true;
        await Targeting.CancelAsync(id, "The attacker left");
        await Payments.SettleAsync(id);
        await Task.Delay(150); // retries fail too
        Assert.AreEqual(1, Payments.OwedCount(id), "Still owed");
        Assert.AreEqual((5, 9), await PoolsAsync(brigand), "Not refunded yet");
        Unit.Fail = false;

        // No page, no further step: the periodic retry stores it
        for (int i = 0; i < 100 && Payments.OwedCount(id) > 0; i++)
            await Task.Delay(20);

        Assert.AreEqual(0, Payments.OwedCount(id));
        Assert.AreEqual((6, 10), await PoolsAsync(brigand), "Refunded once");
        await Task.Delay(150);
        Assert.AreEqual((6, 10), await PoolsAsync(brigand), "...and only once");
    }

    [TestMethod]
    public async Task CancelAsync_AttackInParryMode_RefundRestoresParryMode()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var combat = Services!.GetRequiredService<CombatService>();
        var attacker = await Characters.FetchAsync(ligo);
        combat.EnterParryMode(attacker, "Swords", ActionCost.For(ActionCostType.TwoAP));
        _ = await attacker.SaveAsync(); // 4 AP, 10 FAT, parry mode
        var id = await StartAsync(ligo, brigand);

        await Payments.LockInAttackAsync(Caller, id);
        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(await Characters.FetchAsync(ligo)), "Paying for the attack ends parry mode");
        await Payments.CancelAsync(id, "Cancelled by attacker");

        var stored = await Characters.FetchAsync(ligo);
        Assert.AreEqual(4, stored.ActionPoints.Available);
        Assert.AreEqual(10, stored.Fatigue.Value);
        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(stored), "A cancelled attack doesn't end parry mode");
        Assert.AreEqual("Swords", CombatStanceBehavior.GetParrySkillName(stored));
    }

    #endregion

    #region The result

    [TestMethod]
    public async Task Resolved_BothSidesPaid_PaymentsStaySpent()
    {
        // Attack 4dF+ = 0 vs dodge 4dF+ = 0, then a hit location and damage if it hits
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(0, 0).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);

        await Payments.LockInDefenseAsync(Caller, id, Dodge());
        Assert.AreEqual(TargetingState.Resolved, Targeting.GetInteraction(id)!.State);

        var cancel = await Payments.CancelAsync(id, "Too late");
        var unlock = await Payments.UnlockAsync(id, ExchangeSide.Defender);
        await Payments.SettleAsync(id);

        Assert.IsFalse(cancel.Done, "A resolved exchange stands");
        Assert.IsFalse(unlock.Done);
        StringAssert.Contains(unlock.Message, "spent");
        Assert.AreEqual((5, 9), await PoolsAsync(ligo));
        Assert.AreEqual((5, 9), await PoolsAsync(brigand));
    }

    // The Brigand rests with 2 AP (a full-round action, #309): 4 AP held, FAT 5 (with FAT to recover)
    private async Task RestAsync(int id)
    {
        var defender = await Characters.FetchAsync(id);
        defender.Fatigue.Value = 5;
        Services!.GetRequiredService<CombatService>().Rest(defender, 2);
        _ = await defender.SaveAsync();
    }

    [TestMethod]
    public async Task ActiveDefenseWhileResting_PaidFromTheHeldAp_ResolutionSpoilsTheRest()
    {
        // Attack 4dF+ = 0 (AV 12) vs dodge 4dF+ = +10 (TV 19): a miss, so no damage dice
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(0, 10));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await RestAsync(brigand);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);

        var locked = await Payments.LockInDefenseAsync(Caller, id, Dodge());
        Assert.IsTrue(locked.Paid, locked.Message);
        Assert.AreEqual(TargetingState.Resolved, Targeting.GetInteraction(id)!.State);
        await Payments.SettleAsync(id);

        var stored = await Characters.FetchAsync(brigand);
        Assert.IsNull(FullRoundActions.Current(stored), "the active defense spoiled the rest");
        Assert.AreEqual(3, stored.ActionPoints.Available, "6 - 2 rested - 1 dodge; the rest of the hold released");
        Assert.AreEqual(0, stored.ActionPoints.Locked);
        Assert.AreEqual(4, stored.Fatigue.Value, "the dodge's FAT");
        Assert.AreEqual(0, stored.Fatigue.PendingHealing, "a spoiled rest recovers nothing");
    }

    [TestMethod]
    public async Task PassiveDefenseWhileResting_FocusCheckFailsAtResolution_RestSpoiledAndSaved()
    {
        // Rocky 2026-12-08: a failed Focus roll fails a full-round action. Attack 4dF+ = -10 (AV 2): a miss,
        // so no damage dice; then the Focus check at resolution 4dF+ = -20: a failure
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(-10, -20));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await RestAsync(brigand);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);

        var locked = await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });
        Assert.IsFalse(locked.Paid, "a passive defense costs nothing");
        Assert.AreEqual(TargetingState.Resolved, Targeting.GetInteraction(id)!.State);
        await Payments.SettleAsync(id);

        var stored = await Characters.FetchAsync(brigand);
        Assert.IsNull(FullRoundActions.Current(stored), "the failed Focus check spoiled the rest");
        Assert.AreEqual(4, stored.ActionPoints.Available, "the held AP comes back");
        Assert.AreEqual(0, stored.ActionPoints.Locked);
        Assert.AreEqual(2, stored.ActionPoints.Spent, "the AP rested stays spent");
        Assert.AreEqual(0, stored.Fatigue.PendingHealing, "a spoiled rest recovers nothing");
    }

    [TestMethod]
    public async Task ActiveDefenseWhileResting_CalledOff_RefundGoesBackToTheHold()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await RestAsync(brigand);
        var id = await StartAsync(ligo, brigand);
        Assert.IsTrue((await Payments.LockInDefenseAsync(Caller, id, Dodge())).Paid);
        var paid = await Characters.FetchAsync(brigand);
        Assert.AreEqual((0, 3), (paid.ActionPoints.Available, paid.ActionPoints.Locked));

        await Payments.CancelAsync(id, "Cancelled by attacker");

        var stored = await Characters.FetchAsync(brigand);
        Assert.AreEqual(0, stored.ActionPoints.Available);
        Assert.AreEqual(4, stored.ActionPoints.Locked, "the refund goes back to the hold");
        Assert.AreEqual(5, stored.Fatigue.Value);
        Assert.AreEqual(FullRoundActionKind.Rest, FullRoundActions.Current(stored)?.Payload.Kind, "a called-off exchange doesn't spoil it");
    }

    [TestMethod]
    public async Task LockInAttackAsync_WhileResting_RefusedSayingWhy()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await RestAsync(ligo);
        var id = await StartAsync(ligo, brigand);

        var result = await Payments.LockInAttackAsync(Caller, id);

        Assert.IsFalse(result.Paid);
        StringAssert.Contains(result.Message, "Ligo is taking a full-round action (Rest)");
    }

    [TestMethod]
    public async Task SettleAsync_ResolvedWithNoAcceptAndNoPage_HitAppliedOnceToTheStoredDefender()
    {
        // Rocky 2026-12-06: a successful attack's damage lands at resolution, whatever the defender's
        // page does. Attack 4dF+ = 0, hit location d24 = 10 (torso), SV 4 damage 1d10 = 7 -> 7 FAT, 4 VIT, 1 wound
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var other = await Characters.FetchAsync(brigand);
        other.ActionPoints.Available = 5; // saved elsewhere before the resolution
        _ = await other.SaveAsync();
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);
        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });

        // Nobody clicks Accept Damage: the exchange applies it on its own
        await Payments.SettleAsync(id);

        var stored = await Characters.FetchAsync(brigand);
        Assert.AreEqual(7, stored.Fatigue.PendingDamage);
        Assert.AreEqual(4, stored.Vitality.PendingDamage);
        Assert.AreEqual(1, stored.Effects.Count(e => e.EffectType == Threa.Dal.Dto.EffectType.Wound));
        Assert.AreEqual(5, stored.ActionPoints.Available, "Built on the other save");

        // Accept Damage later acknowledges it: nothing more is applied
        var accepted = await Payments.ApplyHitAsync(Caller, id);
        Assert.AreEqual(ResultStatus.AlreadyApplied, accepted.Status);
        Assert.IsTrue(accepted.Outcome!.Applied, "With what was applied");
        Assert.AreEqual(7, (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage, "Once");
    }

    [TestMethod]
    public async Task SettleAsync_HitSaveFails_RetriedUntilTheHitLandsOnce()
    {
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);
        Unit.FailAfter = 1; // the defense's lock-in is saved; then the database is locked

        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });
        await Payments.SettleAsync(id);
        await Task.Delay(150); // retries fail too
        Assert.AreEqual(0, (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage, "Not applied yet");
        Unit.Fail = false;

        for (int i = 0; i < 100 && (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage == 0; i++)
            await Task.Delay(20);
        Assert.AreEqual(7, (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage, "Applied by the retry");
        await Task.Delay(150);
        Assert.AreEqual(7, (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage, "...once");
    }

    [TestMethod]
    public async Task ApplyAttackerAftermathAsync_PoorPhysicalityCheck_PenaltyOnTheStoredAttackerOnce()
    {
        // Attack 4dF+ = 0, hit location 10, Physicality 4dF+ = -4 (RV -4: a penalty), damage 7
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(0, -4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack,
            SkillAS = 12,
            WeaponName = "Sword",
            WeaponDamageClass = 1,
            ActionCostType = ActionCostType.OneAPOneFat,
            UsePhysicality = true,
            PhysicalityAS = 8
        };
        var id = await StartAsync(ligo, brigand, attack);
        await Payments.LockInAttackAsync(Caller, id);
        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });
        Assert.IsTrue(Targeting.GetInteraction(id)!.Resolution!.PhysicalityAVPenalty < 0, "Scripted a penalty");

        var first = await Payments.ApplyAttackerAftermathAsync(Caller, id);
        var second = await Payments.ApplyAttackerAftermathAsync(Caller, id);

        Assert.IsNotNull(first.Outcome!.PhysicalityPenaltyDescription);
        Assert.AreEqual(ResultStatus.AlreadyApplied, second.Status);
        var stored = await Characters.FetchAsync(ligo);
        Assert.AreEqual(1, stored.Effects.Count(e => e.Name == "Overexertion"));
        Assert.AreEqual((5, 9), (stored.ActionPoints.Available, stored.Fatigue.Value), "The attack stays paid");
    }

    [TestMethod]
    public async Task ApplyHitAsync_ManagerForgotTheResolvedExchange_StillAppliedOnce()
    {
        // The defense was confirmed straight through the manager (nobody the exchange could apply
        // the hit as), and Accept Damage is clicked after the manager dropped the resolved exchange
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 7));
        Services!.GetRequiredService<TargetingInteractionManager>().FinishedRetention = TimeSpan.FromMilliseconds(20);
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);
        await Targeting.UpdateDefenderDataAsync(id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 }, isConfirmed: true);
        await Payments.SettleAsync(id);
        for (int i = 0; i < 100 && Targeting.GetInteraction(id) != null; i++)
            await Task.Delay(10);
        Assert.IsNull(Targeting.GetInteraction(id), "The manager forgot it");
        Assert.AreEqual(0, (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage, "Not applied yet");

        var hit = await Payments.ApplyHitAsync(Caller, id);
        var aftermath = await Payments.ApplyAttackerAftermathAsync(Caller, id);
        var again = await Payments.ApplyHitAsync(Caller, id);

        Assert.AreEqual(ResultStatus.Applied, hit.Status);
        Assert.IsTrue(hit.Outcome!.Applied);
        Assert.AreEqual(ResultStatus.AlreadyApplied, aftermath.Status, "Applied at resolution as the attacker's locker");
        Assert.AreEqual(ResultStatus.AlreadyApplied, again.Status);
        Assert.AreEqual(7, (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage);
    }

    [TestMethod]
    public async Task ApplyHitAsync_UnknownExchange_UnavailableNotAlreadyApplied()
    {
        Init();

        var hit = await Payments.ApplyHitAsync(Caller, Guid.NewGuid());

        Assert.AreEqual(ResultStatus.Unavailable, hit.Status);
        Assert.IsNull(hit.Outcome);
    }

    [TestMethod]
    public async Task LockInAttackAsync_PublishingTheConfirmationFails_LockedInSideKeepsItsPayment()
    {
        // The manager confirms the side, then publishing the update throws
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        Publisher.FailUpdates = true;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Payments.LockInAttackAsync(Caller, id));
        Publisher.FailUpdates = false;
        await Payments.SettleAsync(id);

        Assert.IsTrue(Targeting.GetInteraction(id)!.AttackerConfirmed, "Locked in anyway");
        Assert.AreEqual((5, 9), await PoolsAsync(ligo), "...and paid: no free attack");
        Assert.IsFalse((await Payments.LockInAttackAsync(Caller, id)).Paid, "Not charged again");

        await Payments.CancelAsync(id, "Cancelled by attacker");
        Assert.AreEqual((6, 10), await PoolsAsync(ligo), "Refunded once on the cancel");
    }

    [TestMethod]
    public async Task LockInDefenseAsync_PublishingTheResultFails_PaymentsStaySpent()
    {
        // The defense's lock-in resolves the exchange, then publishing the result throws
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(0, 0).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);
        Publisher.FailResults = true;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Payments.LockInDefenseAsync(Caller, id, Dodge()));
        Publisher.FailResults = false;
        await Payments.SettleAsync(id);

        Assert.AreEqual(TargetingState.Resolved, Targeting.GetInteraction(id)!.State);
        Assert.AreEqual((5, 9), await PoolsAsync(brigand), "The dodge was spent on the resolution");
        Assert.AreEqual((5, 9), await PoolsAsync(ligo));
    }

    #endregion

    #region Rocky's rulings (2026-12-06)

    /// <summary>The table at <see cref="TableId"/>, run by player 42, active and in combat, with the characters at it.</summary>
    private async Task TableAsync(params int[] characterIds)
    {
        var tables = Services!.GetRequiredService<ITableDal>();
        await tables.SaveTableAsync(new GameTable
        {
            Id = TableId, Name = "Rulings", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true,
            StartTimeSeconds = 0
        });
        foreach (var id in characterIds)
            await tables.AddCharacterToTableAsync(new TableCharacter { TableId = TableId, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow });
    }

    [TestMethod]
    public async Task LockInAttackAsync_TableGmLocksInAPlayersAttack_ChargesThePlayer()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false); // player 7's
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand);

        var result = await Payments.LockInAttackAsync(Principal(42, "GameMaster"), id);

        Assert.IsTrue(result.Confirmed, result.Message);
        Assert.IsTrue(result.Paid);
        Assert.AreEqual((5, 9), await PoolsAsync(ligo), "The player's character pays");
        await Payments.UnlockAsync(id, ExchangeSide.Attacker);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo), "...and gets it back on an unlock");
    }

    [TestMethod]
    public async Task LockInAttackAsync_AnotherTablesGm_RefusedAndNothingCharged()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand);

        var result = await Payments.LockInAttackAsync(Principal(99, "GameMaster"), id);

        Assert.AreEqual(LockInStatus.Refused, result.Status);
        StringAssert.Contains(result.Message, "Only this table's GM");
        Assert.AreEqual((6, 10), await PoolsAsync(ligo));
        Assert.IsFalse(Targeting.GetInteraction(id)!.AttackerConfirmed);
    }

    [TestMethod]
    public async Task EndOfRoundAsync_AttackerLockedInDefenderNot_ResolvesAgainstPassiveAndTheHitLands()
    {
        // Attack 4dF+ = +4 (AS 20: a sure hit against a passive defense), location 10, damage 7
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand, new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, SkillAS = 20, WeaponName = "Sword",
            WeaponDamageClass = 1, ActionCostType = ActionCostType.OneAPOneFat
        });
        await Payments.LockInAttackAsync(Caller, id);
        // The defender chose a dodge but never locked it in
        await Targeting.UpdateDefenderDataAsync(id, Dodge());

        var lines = await Payments.EndOfRoundAsync(Caller, TableId);

        var interaction = Targeting.GetInteraction(id)!;
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(DefenseType.Passive, interaction.DefenderData!.DefenseType, "Passive, not the dodge it never locked in");
        Assert.IsTrue(interaction.Resolution!.IsHit);
        Assert.IsTrue((await Characters.FetchAsync(brigand)).Fatigue.PendingDamage > 0, "The hit landed, before the round's processing");
        Assert.AreEqual((6, 10), await PoolsAsync(brigand), "A passive defense costs nothing");
        Assert.AreEqual((5, 9), await PoolsAsync(ligo), "The attack stays paid");
        StringAssert.Contains(lines.Single(), "passive defense");
    }

    // Stage 21 (review): the passive defense a round's end builds starts at the defender's token's posture as it stands
    // then, not as the attack's map facts had it
    [TestMethod]
    [DataRow(TokenPosture.Standing, TokenPosture.Prone, true, DisplayName = "Dropped prone after the shot was aimed: prone")]
    [DataRow(TokenPosture.Prone, TokenPosture.Standing, false, DisplayName = "Stood up since: not prone")]
    public async Task EndOfRoundAsync_RangedPassiveDefense_PostureAsTheTokenStandsNow(TokenPosture built, TokenPosture now, bool prone)
    {
        // Attack 4dF+ = -4 at AS 1: a miss, nothing more rolled
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(-4, -4, -4));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var scenes = Services!.GetRequiredService<ISceneDal>();
        var scene = await scenes.AddSceneAsync(new SceneDto
        {
            TableId = TableId,
            Name = "Yard",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1.5 } }
        });
        await scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = ligo, Name = "Ligo", X = 1.5, Y = 1.5 });
        var brigandToken = await scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = brigand, Name = "Brigand", X = 6.5, Y = 1.5, Posture = built });
        await Services!.GetRequiredService<ITableDal>().SetActiveSceneAsync(TableId, scene.Id);
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 1, WeaponName = "Pistol",
            ActionCostType = ActionCostType.OneAPOneFat, FireMode = FireMode.Single, CurrentLoadedAmmo = 5
        }.WithMap(await Services!.GetRequiredService<GameMechanics.Map.MapQueries>().GetFactsAsync(TableId, ligo, brigand), null, null);
        Assert.AreEqual(built == TokenPosture.Prone, GameMechanics.Map.MapTargeting.DefenderProne(attack), "as built");
        await scenes.SetTokenPostureAsync(brigandToken.Id, now);
        var id = await StartAsync(ligo, brigand, attack);
        var lockIn = await Payments.LockInAttackAsync(Caller, id);
        Assert.AreEqual(LockInStatus.Confirmed, lockIn.Status, lockIn.Message);

        await Payments.EndOfRoundAsync(Caller, TableId);

        var defense = Targeting.GetInteraction(id)!.DefenderData!;
        Assert.AreEqual(DefenseType.Passive, defense.DefenseType);
        Assert.AreEqual(prone, defense.IsProne);
    }

    [TestMethod]
    public async Task EndOfRoundAsync_AttackerNotLockedIn_CalledOffAndTheDefenseRefunded()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInDefenseAsync(Caller, id, Dodge());
        Assert.AreEqual((5, 9), await PoolsAsync(brigand));

        var lines = await Payments.EndOfRoundAsync(Caller, TableId);

        Assert.AreEqual(TargetingState.Cancelled, Targeting.GetInteraction(id)!.State);
        Assert.AreEqual((6, 10), await PoolsAsync(brigand), "The dodge is given back");
        StringAssert.Contains(lines.Single(), "called off");
    }

    [TestMethod]
    public async Task AdvanceRoundsAsync_OpenExchangeAtTheEndOfTheRound_RefundedBeforeTheRoundsRecovery()
    {
        // The Brigand at its max AP pays 1 AP for a dodge, refunded at the end of the round.
        // Refunded first: max + recovery capped at max = max. Refunded after the round's recovery
        // it would be max - 1 + 1 (recovery up to max) = max, then + 1 = max + 1
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        // The Brigand at its max AP (recovery can't add any)
        var dal = Services!.GetRequiredService<ICharacterDal>();
        int max = (await Characters.FetchAsync(brigand)).ActionPoints.Max;
        var dto = await dal.GetCharacterAsync(brigand);
        dto.ActionPointAvailable = max;
        await dal.SaveCharacterAsync(dto);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInDefenseAsync(Caller, id, Dodge());

        var result = await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(TableId);

        Assert.IsTrue(result.Changed, result.Error);
        Assert.AreEqual(TargetingState.Cancelled, Targeting.GetInteraction(id)!.State);
        var stored = await Characters.FetchAsync(brigand);
        Assert.AreEqual(max, stored.ActionPoints.Available, "Refunded before the recovery: capped at max, not past it");
        Assert.AreEqual(0, stored.ActionPoints.Spent);
        Assert.AreEqual(0, stored.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public async Task AdvanceRoundsAsync_LockedInAttackUnanswered_HitLandsInThisRoundsProcessing()
    {
        // The hit's damage is in the pending pools before the round's processing applies them
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand, new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, SkillAS = 20, WeaponName = "Sword",
            WeaponDamageClass = 1, ActionCostType = ActionCostType.OneAPOneFat
        });
        await Payments.LockInAttackAsync(Caller, id);

        await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(TableId);

        Assert.AreEqual(TargetingState.Resolved, Targeting.GetInteraction(id)!.State);
        var stored = await Characters.FetchAsync(brigand);
        Assert.IsTrue(stored.Fatigue.Value < 10, "The round's processing applied the hit's FAT damage");
    }

    [TestMethod]
    public async Task UnlockAsync_DefenderUnlocksAgainstALockedInAttack_ExchangeStaysOpenAndStillResolves()
    {
        // Nothing on the defender's side calls off a locked-in attack: unlocking only changes its defense
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand, new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, SkillAS = 20, WeaponName = "Sword",
            WeaponDamageClass = 1, ActionCostType = ActionCostType.OneAPOneFat
        });
        // The defender locks in first, then unlocks (the GM leaving the table does this), then the attacker locks in
        await Payments.LockInDefenseAsync(Caller, id, Dodge());
        await Payments.UnlockAsync(id, ExchangeSide.Defender);
        await Payments.LockInAttackAsync(Caller, id);

        var interaction = Targeting.GetInteraction(id)!;
        Assert.AreEqual(TargetingState.AttackerConfirmed, interaction.State, "Still open");
        Assert.IsFalse(ExchangePayments.MayCallOffForMissingTarget(interaction, defenderStillAtTable: true), "Hiding the defender doesn't call it off");
        await Payments.EndOfRoundAsync(Caller, TableId);
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.IsTrue((await Characters.FetchAsync(brigand)).Fatigue.PendingDamage > 0);
    }

    [TestMethod]
    public async Task MayCallOffForMissingTarget_AttackNotLockedIn_True()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);

        Assert.IsTrue(ExchangePayments.MayCallOffForMissingTarget(Targeting.GetInteraction(id)!, defenderStillAtTable: true));
    }


    private static TargetingAttackerData SureHit() => new()
    {
        ActionType = TargetingActionType.MeleeAttack, SkillAS = 20, WeaponName = "Sword",
        WeaponDamageClass = 1, ActionCostType = ActionCostType.OneAPOneFat
    };

    [TestMethod]
    public async Task EndOfRoundAsync_AttackerUnlocksWhileTheRoundEnds_CalledOffNotResolved()
    {
        // Two open attacks; while the first is being settled (its passive defense saving), the second's
        // attacker unlocks. The second is settled on its live state: called off, not rolled
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4, 4).QueueDiceRolls(10, 7, 10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var guard = await CharacterAsync("Guard", isNpc: true);
        var ogre = await CharacterAsync("Ogre", isNpc: true);
        await TableAsync(ligo, brigand, guard, ogre);
        var first = await StartAsync(ligo, brigand, SureHit());
        await Task.Delay(20);
        var (second, _) = await Targeting.StartInteractionAsync(TableId, guard, "Guard", ogre, "Ogre", SureHit());
        var secondId = second.InteractionId;
        await Payments.LockInAttackAsync(Caller, first);
        await Payments.LockInAttackAsync(Caller, secondId);
        Assert.AreEqual((5, 9), await PoolsAsync(guard));

        var settling = new TaskCompletionSource();
        var unlocked = new TaskCompletionSource();
        Unit.PauseBeforeOnce = async () =>
        {
            settling.SetResult();
            await unlocked.Task;
        };
        var endOfRound = Payments.EndOfRoundAsync(Caller, TableId);
        await settling.Task;
        await Payments.UnlockAsync(secondId, ExchangeSide.Attacker);
        unlocked.SetResult();
        var lines = await endOfRound;

        Assert.AreEqual(TargetingState.Resolved, Targeting.GetInteraction(first)!.State);
        Assert.AreEqual(TargetingState.Cancelled, second.State, "Not resolved on the refunded attack");
        Assert.IsNull(second.Resolution);
        Assert.AreEqual(0, (await Characters.FetchAsync(ogre)).Fatigue.PendingDamage, "No damage from a refunded attack");
        Assert.AreEqual((6, 10), await PoolsAsync(guard), "Refunded once");
        Assert.AreEqual(2, lines.Count);
    }

    [TestMethod]
    public async Task EndOfRoundAsync_DefenderDeleted_CalledOffAndTheAttackRefunded()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);
        await Services!.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(brigand);

        var lines = await Payments.EndOfRoundAsync(Caller, TableId);

        Assert.AreEqual(TargetingState.Cancelled, Targeting.GetInteraction(id)!.State);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo), "The attacker's payment isn't held forever");
        StringAssert.Contains(lines.Single(), "no longer at the table");
    }

    [TestMethod]
    public async Task EndOfRoundAsync_DefenderRemovedFromTheTable_CalledOffAndTheAttackRefunded()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);
        await Services!.GetRequiredService<ITableDal>().RemoveCharacterFromTableAsync(TableId, brigand);

        await Payments.EndOfRoundAsync(Caller, TableId);

        Assert.AreEqual(TargetingState.Cancelled, Targeting.GetInteraction(id)!.State);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo));
        Assert.AreEqual(0, (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage);
    }

    [TestMethod]
    public async Task MayCallOffForMissingTarget_LockedInAttackDefenderGoneFromTheTable_True()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInAttackAsync(Caller, id);
        var interaction = Targeting.GetInteraction(id)!;

        Assert.IsTrue(ExchangePayments.MayCallOffForMissingTarget(interaction, defenderStillAtTable: false), "Gone: the defender didn't escape");
        Assert.IsFalse(ExchangePayments.MayCallOffForMissingTarget(interaction, defenderStillAtTable: true), "Only hidden: it stands");
    }

    [TestMethod]
    public async Task SettleAsync_AttackUnlockedThenConfirmedOutsideTheExchange_AftermathNotAppliedAsTheOldLocker()
    {
        // Whoever locked in the attack and unlocked it is no longer who the result is applied as
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand, SureHit());
        await Payments.LockInAttackAsync(Caller, id);
        await Payments.UnlockAsync(id, ExchangeSide.Attacker);
        await Targeting.ConfirmAttackerAsync(id); // straight through the manager
        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });
        await Payments.SettleAsync(id);

        var aftermath = await Payments.ApplyAttackerAftermathAsync(Caller, id);

        Assert.AreEqual(ResultStatus.Applied, aftermath.Status, "Not applied before as the attacker's old locker");
    }

    [TestMethod]
    public async Task ApplyHitAsync_HitDroppedBecauseTheDefenderWasDeleted_AlreadyAppliedWithoutReloading()
    {
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand, SureHit());
        await Payments.LockInAttackAsync(Caller, id);
        Unit.FailAfter = 1; // the defense's lock-in is saved; applying the hit fails
        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });
        await Payments.SettleAsync(id);
        await Services!.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(brigand);
        Unit.Fail = false;
        await Payments.SettleAsync(id); // the retry finds the defender gone: the hit is dropped

        var accepted = await Payments.ApplyHitAsync(Caller, id);

        Assert.AreEqual(ResultStatus.AlreadyApplied, accepted.Status);
        Assert.IsNull(accepted.Outcome);
    }

    /// <summary>The activity log lines published for the table, in order.</summary>
    private System.Collections.Generic.List<string> WatchLog()
    {
        var lines = new System.Collections.Generic.List<string>();
        Services!.GetRequiredService<IActivityLogService>().Subscribe(TableId, m => { lock (lines) lines.Add(m.Message); });
        return lines;
    }

    // Stage 18 (Rocky 2026-12-08): a ranged attack that misses with someone in the line of fire gets the GM a GM-only
    // line naming them; nothing is rolled or applied. Review: who was in the way is read from the scene at resolution,
    // server-side, so an NPC the GM hid (Bram here), which no attack's facts carry, is named too. Attack 4dF+ = -10: a miss
    [TestMethod]
    [DataRow(true, DisplayName = "Bram (hidden from players) in the way")]
    [DataRow(false, DisplayName = "Nobody in the way")]
    public async Task Resolution_RangedMissPastSomeone_GmOnlyLineNamingThem(bool someone)
    {
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(-10, -10, -10));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var bram = await CharacterAsync("Bram", isNpc: true);
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var hidden = await dal.GetCharacterAsync(bram);
        hidden.VisibleToPlayers = false;
        await dal.SaveCharacterAsync(hidden);
        await TableAsync(ligo, brigand, bram);
        var scenes = Services!.GetRequiredService<ISceneDal>();
        var scene = await scenes.AddSceneAsync(new SceneDto
        {
            TableId = TableId,
            Name = "Yard",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1.5 } }
        });
        await scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = ligo, Name = "Ligo", X = 1.5, Y = 1.5 });
        await scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = brigand, Name = "Brigand", X = 10.5, Y = 1.5 });
        await scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = bram, Name = "Bram", X = 5.5, Y = someone ? 1.5 : 6.5 });
        await Services!.GetRequiredService<ITableDal>().SetActiveSceneAsync(TableId, scene.Id);
        var facts = await Services!.GetRequiredService<GameMechanics.Map.MapQueries>().GetFactsAsync(TableId, ligo, brigand);
        Assert.AreEqual(0, facts.InTheWay.Count, "The attack's facts never carry an NPC the GM hid");
        var shot = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 10, WeaponName = "Bow", WeaponDamageClass = 1,
            ActionCostType = ActionCostType.OneAPOneFat, CurrentLoadedAmmo = 1, Map = facts
        };
        var log = new System.Collections.Generic.List<ActivityLogMessage>();
        Services!.GetRequiredService<IActivityLogService>().Subscribe(TableId, m => { lock (log) log.Add(m); });
        var id = await StartAsync(ligo, brigand, shot);
        await Payments.LockInAttackAsync(Caller, id);

        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });

        Assert.IsFalse(Targeting.GetInteraction(id)!.Resolution!.IsHit);
        // The line is read apart from the exchange: wait for it (or, with nobody, give it the time it would take)
        ActivityLogMessage[] lines = [];
        for (var i = 0; i < (someone ? 200 : 20) && lines.Length == 0; i++)
        {
            await Task.Delay(10);
            lock (log)
                lines = log.Where(m => m.Message.Contains("line of fire")).ToArray();
        }
        if (!someone)
        {
            Assert.AreEqual(0, lines.Length);
            return;
        }
        Assert.AreEqual("Ligo's shot missed; Bram was in the line of fire: your call.", lines.Single().Message,
            "Named for the GM, though players aren't shown him");
        Assert.IsTrue(lines.Single().GmOnly);
        Assert.AreEqual(ActivityCategory.Combat, lines.Single().Category);
    }

    [TestMethod]
    public async Task AdvanceRoundsAsync_OpenExchange_SettledBeforeTheTableMovesOn()
    {
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand, SureHit());
        await Payments.LockInAttackAsync(Caller, id);
        var log = WatchLog();

        await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(TableId);

        int settled = log.FindIndex(l => l.Contains("resolved as the round ended"));
        int advanced = log.FindIndex(l => l.StartsWith("Advanced to round"));
        Assert.IsTrue(settled >= 0 && advanced >= 0, string.Join(" | ", log));
        Assert.IsTrue(settled < advanced, "Round 1's exchange is settled before the table moves to round 2: " + string.Join(" | ", log));
        Assert.IsTrue(log.FindIndex(l => l.Contains("took")) < advanced, "...and its hit lands in round 1");
    }

    [TestMethod]
    public async Task EndCombatAsync_OpenExchanges_SettledLikeTheEndOfARound()
    {
        // A locked-in attack resolves (passive defense) and its hit lands; an attack not locked in is
        // called off and the defender's dodge refunded, before the round state is cleared
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var guard = await CharacterAsync("Guard", isNpc: true);
        var ogre = await CharacterAsync("Ogre", isNpc: true);
        await TableAsync(ligo, brigand, guard, ogre);
        var lockedIn = await StartAsync(ligo, brigand, SureHit());
        await Payments.LockInAttackAsync(Caller, lockedIn);
        var (open, _) = await Targeting.StartInteractionAsync(TableId, guard, "Guard", ogre, "Ogre", Sword());
        await Payments.LockInDefenseAsync(Caller, open.InteractionId, Dodge());
        var log = WatchLog();

        var result = await Services!.GetRequiredService<TableTimeService>().EndCombatAsync(TableId);

        Assert.IsTrue(result.Changed, result.Error);
        Assert.AreEqual(TargetingState.Resolved, Targeting.GetInteraction(lockedIn)!.State);
        Assert.IsTrue((await Characters.FetchAsync(brigand)).Fatigue.PendingDamage > 0, "The hit landed");
        Assert.AreEqual(TargetingState.Cancelled, open.State);
        Assert.AreEqual((6, 10), await PoolsAsync(ogre), "The dodge is given back");
        Assert.IsTrue(log.FindIndex(l => l.Contains("as combat ended")) < log.IndexOf("Combat ended"), string.Join(" | ", log));
    }

    [TestMethod]
    public async Task EndOfRoundAsync_RosterUnreadable_StillSettlesWithoutThrowing()
    {
        // Who is at the table can't be read (here: a caller who may not read it): the round still
        // moves on, the defender counted as present
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInDefenseAsync(Caller, id, Dodge());

        var lines = await Payments.EndOfRoundAsync(Principal(99, "Player"), TableId);

        Assert.AreEqual(TargetingState.Cancelled, Targeting.GetInteraction(id)!.State, "Not locked in by the attacker: called off");
        Assert.AreEqual((6, 10), await PoolsAsync(brigand), "...and the dodge refunded (as whoever paid)");
        StringAssert.Contains(lines.Single(), "before it was locked in");
    }

    [TestMethod]
    public async Task SettleAsync_HitFailsWithAnotherNotFound_RetriedUntilTheHitLands()
    {
        // Something other than the character not found (an armor item deleted meanwhile): the hit
        // isn't dropped, it lands on a retry
        Init(new DeterministicDiceRoller().Queue4dFPlusResults(4).QueueDiceRolls(10, 7));
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        var id = await StartAsync(ligo, brigand, SureHit());
        await Payments.LockInAttackAsync(Caller, id);
        Unit.NotFoundAfter = 1; // the defense's lock-in is saved; applying the hit hits a NotFound once

        await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });
        await Payments.SettleAsync(id);
        for (int i = 0; i < 100 && (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage == 0; i++)
            await Task.Delay(20);

        int landed = (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage;
        Assert.IsTrue(landed > 0, "The hit landed on the retry");
        await Task.Delay(150);
        Assert.AreEqual(landed, (await Characters.FetchAsync(brigand)).Fatigue.PendingDamage, "...once");
    }

    [TestMethod]
    public async Task AdvanceRoundsAsync_TableSavedWhileExchangesSettle_StillAdvances()
    {
        Init();
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true);
        await TableAsync(ligo, brigand);
        var id = await StartAsync(ligo, brigand);
        await Payments.LockInDefenseAsync(Caller, id, Dodge());
        var tables = Services!.GetRequiredService<IDataPortal<GameMechanics.GamePlay.TableEdit>>();
        Unit.PauseBeforeOnce = async () =>
        {
            // While the dodge's refund is being saved, the GM's page saves the table
            var table = await tables.FetchAsync(TableId);
            table.Name = "Rulings (renamed)";
            _ = await table.SaveAsync();
        };

        var result = await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(TableId);

        Assert.IsTrue(result.Changed, result.Error);
        Assert.AreEqual(2, result.Table.CurrentRound);
        Assert.AreEqual("Rulings (renamed)", result.Table.Name, "The other save is kept");
        Assert.AreEqual(TargetingState.Cancelled, Targeting.GetInteraction(id)!.State);
    }

    #endregion
}
