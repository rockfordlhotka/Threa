using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Magic;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Security;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Powers that take a full round or longer can be attacks, areas, chains and places (design/POWERS.md "Built
/// (stage 10c)"): such a cast starts as every full-round cast does - checked, paid once, a
/// <see cref="FullRoundActionKind.Cast"/> payload carrying what the completion needs - and completes as the cast-now
/// path does it when the casting completes (the exchange it starts, the targets it re-plans, the region it draws).
/// And the color paid for `mana:any` sets the damage type (decision 51): the school that actually paid it decides
/// the cast's SV damage type when it sets one (<see cref="PowerCasting.DamageTypeFor"/>).
/// </summary>
[TestClass]
public class PowerFullRoundTests : TestBase
{
    private const long Start = 100_000;
    private const double Mps = 1.5;
    private static readonly string Fire = PowerPools.Mana("fire");
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    /// <summary>Records the map effects published (an area's blast, a chain's beams, a place's explosion).</summary>
    private sealed class CapturedEffects : IMapEffectService
    {
        /// <summary>While true, publishing throws: the map effect's playback fails. False in every other test.</summary>
        public Func<bool> Fail { get; set; } = () => false;

        public List<MapEffectMessage> Published { get; } = [];
        public void Publish(MapEffectMessage message)
        {
            if (Fail())
                throw new InvalidOperationException("The map effect couldn't be published.");
            Published.Add(message);
        }
        public IDisposable Subscribe(Guid tableId, Action<MapEffectMessage> onMessage) => throw new NotSupportedException();
    }

    private readonly CapturedEffects _effects = new();

    /// <summary>The defender whose exchange the targeting manager refuses: the
    /// completion's "resolve it by hand" note is only published when the exchange couldn't be started.
    /// Null in every other test, and none is refused then.</summary>
    private int? _refuseExchangeForDefender;

    /// <summary>Runs when an exchange is started, if a test asks for it: a test watching when a cast's
    /// completion starts its exchange against the save it must wait for. Null in every other test, and
    /// no start is watched then.</summary>
    private Func<int, Task>? _onExchangeStart;

    /// <summary>The targeting manager with one exchange refused, and an exchange start watched when a
    /// test asks for it: everything else goes through to the real manager.</summary>
    private sealed class RefusingTargetingManager : ITargetingInteractionManager
    {
        private readonly TargetingInteractionManager _inner;
        private readonly Func<int, bool> _refuse;
        private readonly Func<int, Task> _watchStart;

        public RefusingTargetingManager(TargetingInteractionManager inner, Func<int, bool> refuse,
            Func<int, Task> watchStart)
        {
            _inner = inner;
            _refuse = refuse;
            _watchStart = watchStart;
        }

        public event EventHandler<TargetingChangedEventArgs>? InteractionChanged
        {
            add => _inner.InteractionChanged += value;
            remove => _inner.InteractionChanged -= value;
        }

        public async Task<(TargetingInteraction Interaction, int QueuePosition)> StartInteractionAsync(
            Guid tableId, int attackerId, string attackerName, int defenderId, string defenderName,
            TargetingAttackerData attackerData)
        {
            if (_refuse(defenderId))
                throw new InvalidOperationException("The exchange can't be started here.");
            // A test watching when an exchange starts sees it as it starts
            await _watchStart(defenderId);
            return await _inner.StartInteractionAsync(tableId, attackerId, attackerName, defenderId, defenderName,
                attackerData);
        }

        public TargetingInteraction? GetInteraction(Guid interactionId) => _inner.GetInteraction(interactionId);

        public TargetingInteraction? GetActiveInteractionForDefender(int defenderId) =>
            _inner.GetActiveInteractionForDefender(defenderId);

        public TargetingInteraction? GetActiveInteractionForAttacker(int attackerId) =>
            _inner.GetActiveInteractionForAttacker(attackerId);

        public IReadOnlyList<TargetingInteraction> GetOpenInteractionsForTable(Guid tableId) =>
            _inner.GetOpenInteractionsForTable(tableId);

        public IReadOnlyList<TargetingInteraction> GetPendingInteractionsForDefender(int defenderId) =>
            _inner.GetPendingInteractionsForDefender(defenderId);

        public Task UpdateAttackerDataAsync(Guid interactionId, TargetingAttackerData data, bool isConfirmed = false) =>
            _inner.UpdateAttackerDataAsync(interactionId, data, isConfirmed);

        public Task UpdateDefenderDataAsync(Guid interactionId, TargetingDefenderData data, bool isConfirmed = false) =>
            _inner.UpdateDefenderDataAsync(interactionId, data, isConfirmed);

        public Task ConfirmAttackerAsync(Guid interactionId) => _inner.ConfirmAttackerAsync(interactionId);

        public Task ConfirmDefenderAsync(Guid interactionId) => _inner.ConfirmDefenderAsync(interactionId);

        public Task CancelAsync(Guid interactionId, string? reason = null) => _inner.CancelAsync(interactionId, reason);

        public Task<TargetingResolutionData?> ResolveInteractionAsync(Guid interactionId) =>
            _inner.ResolveInteractionAsync(interactionId);

        public Task AcceptDamageAsync(Guid interactionId) => _inner.AcceptDamageAsync(interactionId);
    }

    /// <summary>The scene reads that fail: the completion's map read throws,
    /// and the completion catches it as <c>MapNowAsync</c> catches its own. False in every other test.</summary>
    private bool _failSceneRead;

    /// <summary>The scene write that fails: the place's draw at completion throws a failure that is no
    /// rule's own, and the completion catches it as the draw's other failures are - the time system commits
    /// the batch whatever a completion throws - so the region is not drawn and the GM applies the cast by
    /// hand. False in every other test.</summary>
    private bool _failSceneWrite;

    /// <summary>The scene's tokens read that fails, from this call on (2: the draw's own read of them at
    /// completion - the aim's plan reads them first). 0 in every other test, and no read fails then.</summary>
    private int _failTokenReadFromCall;

    /// <summary>How many times the scene's tokens have been read, counted across every consumer, as the
    /// failing read starts from a call on.</summary>
    private int _tokenReadCalls;

    /// <summary>The schools' read that fails, from this call on (1: every read - the completion's school read
    /// failing, which falls back to the power's own damage type; 2: the agent view's powers read failing, the
    /// character its sheet is built from being fetched first, and a fetch reads the schools once for its pools).
    /// 0 in every other test, and no read fails then.</summary>
    private int _failSchoolReadFromCall;

    /// <summary>How many times the schools have been read, counted across every consumer (the character
    /// fetch's pools read and the agent view's powers read alike), as the failing read starts from a call on.</summary>
    private int _schoolReadCalls;

    /// <summary>The scene DAL whose scene reads fail while <see cref="_failSceneRead"/>, whose scene's
    /// tokens read fails from the call <see cref="_failTokenReadFromCall"/> asks for, and whose scene write
    /// fails while <see cref="_failSceneWrite"/>: what the map query reads the map with -
    /// <c>ReplanManyAsync</c> and <c>PlanAreaAsync</c> read the active scene through it, and its failure is
    /// the map read's failure they catch - what the place's draw reads the scene's tokens with, and what it
    /// writes the region through. Everything else goes through to the real scene DAL.</summary>
    private sealed class FailingSceneDal : Threa.Dal.Sqlite.SceneDal, ISceneDal
    {
        private readonly Func<bool> _fail;
        private readonly Func<bool> _failTokens;
        private readonly Func<bool> _failWrite;

        public FailingSceneDal(Threa.Dal.Sqlite.SqliteDatabase db, Func<bool> fail, Func<bool> failTokens,
            Func<bool> failWrite) : base(db)
        {
            _fail = fail;
            _failTokens = failTokens;
            _failWrite = failWrite;
        }

        // The re-implementation of the interface: while the test asks for it, the map query's read of the
        // scene fails, the scene's tokens read fails from the call asked for (a failure no rule's own, at the
        // draw's read of them), and the place's draw's write fails; the other members are the real DAL's
        Task<SceneDto> ISceneDal.GetSceneAsync(int id) => _fail()
            ? throw new InvalidOperationException("The scene couldn't be read.")
            : base.GetSceneAsync(id);

        Task<List<SceneTokenDto>> ISceneDal.GetTokensAsync(int sceneId) => _fail()
            ? throw new InvalidOperationException("The scene couldn't be read.")
            : _failTokens()
                ? throw new Exception("The scene's tokens couldn't be read.")
                : base.GetTokensAsync(sceneId);

        Task ISceneDal.SaveSceneDocumentAsync(SceneDto scene) => _failWrite()
            ? throw new Exception("The scene couldn't be written.")
            : base.SaveSceneDocumentAsync(scene);
    }

    /// <summary>The schools' DAL whose read fails from the call <see cref="_failSchoolReadFromCall"/> asks
    /// for: what the completion's color read and the agent view's powers read use -
    /// <c>_schools.GetAllSchoolsAsync()</c> - fails (the completion falls back to the power's own damage
    /// type, the agent view's powers come without their any-school colors). Everything else goes through
    /// to the real school DAL.</summary>
    private sealed class FailingSchoolDal : Threa.Dal.Sqlite.MagicSchoolDal, IMagicSchoolDal
    {
        private readonly Func<bool> _fail;

        public FailingSchoolDal(Threa.Dal.Sqlite.SqliteDatabase db, Func<bool> fail) : base(db) => _fail = fail;

        // The re-implementation of the interface: while the test asks for it, the schools' read fails;
        // the other members are the real DAL's
        Task<List<MagicSchoolDefinition>> IMagicSchoolDal.GetAllSchoolsAsync() => _fail()
            ? throw new InvalidOperationException("The schools couldn't be read.")
            : base.GetAllSchoolsAsync();
    }

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        services.AddSingleton<IMapEffectService>(_effects);
        // Registered after the real one, so it is what every consumer gets (the refusal reads the field at
        // call time: none is refused unless a test asks for it; the watch reads it at call time too: no start
        // is watched unless a test asks for it)
        services.AddSingleton<ITargetingInteractionManager>(sp =>
            new RefusingTargetingManager(sp.GetRequiredService<TargetingInteractionManager>(),
                id => _refuseExchangeForDefender == id,
                id => _onExchangeStart is { } watch ? watch(id) : Task.CompletedTask));
        // The same for the scene reads, the scene's tokens read that fails from the call asked for, and
        // the scene write that fails
        services.AddTransient<ISceneDal>(sp =>
            new FailingSceneDal(sp.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>(), () => _failSceneRead,
                () => _failTokenReadFromCall > 0
                      && System.Threading.Interlocked.Increment(ref _tokenReadCalls) >= _failTokenReadFromCall,
                () => _failSceneWrite));
        // The same for the schools' read that fails, from the call the test asks for (counted across
        // every consumer: the character fetch's pools read and the agent view's powers read alike)
        services.AddTransient<IMagicSchoolDal>(sp =>
            new FailingSchoolDal(sp.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>(),
                () => _failSchoolReadFromCall > 0
                      && System.Threading.Interlocked.Increment(ref _schoolReadCalls) >= _failSchoolReadFromCall));
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ITableDal Tables => Services!.GetRequiredService<ITableDal>();
    private ISceneDal Scenes => Services!.GetRequiredService<ISceneDal>();
    private PowerCastingService Casting => Services!.GetRequiredService<PowerCastingService>();
    private ExchangePayments Payments => Services!.GetRequiredService<ExchangePayments>();
    private ITargetingInteractionManager Targeting => Services!.GetRequiredService<ITargetingInteractionManager>();
    private FullRoundActionCompleter Completer => Services!.GetRequiredService<FullRoundActionCompleter>();
    private System.Security.Principal.IPrincipal Caller => Services!.GetRequiredService<ApplicationContext>().User;

    private int _scorchedId;
    private Guid _tableId;
    private int _sceneId;

    /// <summary>
    /// A table at <see cref="Start"/>, the effect template "Scorched" (a debuff), the power skill "Bolt" (an attack at
    /// Range 3, 2 fire mana, TV 8 against its target's defense, Energy damage with base 3 and Scorched on a hit, as
    /// <paramref name="power"/> changes it) taking <paramref name="takes"/> (a full round by default), and the caster
    /// Alia (player 42) with Fire Mana 5 and Bolt 3.
    /// </summary>
    private async Task<CharacterEdit> CasterAsync(Action<PowerSettings>? power = null,
        ActionTakes takes = ActionTakes.FullRound, int takesRounds = 0,
        IReadOnlyList<(string Skill, int Level)>? moreSkills = null, string skillId = "bolt", string skillName = "Bolt",
        string name = "Alia", bool npc = false, bool visibleToPlayers = true)
    {
        InitServices();
        var scorched = await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Scorched", EffectType = EffectType.Debuff, DurationType = DurationType.Rounds, DefaultDurationValue = 3,
            StateJson = new EffectState().Serialize()
        });
        _scorchedId = scorched.Id;
        var settings = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 },
            Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 3, EffectTemplateId = scorched.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Instant },
            Tags = [PowerTags.Magical]
        };
        power?.Invoke(settings);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = skillId, Name = skillName, Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4, Power = settings, Takes = takes, TakesRounds = takesRounds
        });

        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await Tables.SaveTableAsync(table);
        _tableId = table.Id;

        var skills = new List<(string Skill, int Level)> { ("Fire Mana", 5), (skillName, 3) };
        if (moreSkills != null)
            skills.AddRange(moreSkills);
        return await CharacterAsync(name, 42, [.. skills], npc: npc, visibleToPlayers: visibleToPlayers);
    }

    private async Task<CharacterEdit> CharacterAsync(string name, int playerId,
        IReadOnlyList<(string Skill, int Level)>? skills = null, bool npc = false, bool visibleToPlayers = true)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        if (npc)
        {
            character.IsNpc = true;
            character.VisibleToPlayers = visibleToPlayers;
        }
        foreach (var (skillName, level) in skills ?? [])
        {
            var skill = await character.Skills.AddSkillAsync(skillName, Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter { TableId = _tableId, CharacterId = character.Id, PlayerId = playerId, CharacterName = name });
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        return await character.SaveAsync();
    }

    /// <summary>A character at no table (for the table-membership check).</summary>
    private async Task<CharacterEdit> OffTableCharacterAsync(string name, int playerId)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        return await character.SaveAsync();
    }

    /// <summary>Puts up a 60 × 20 scene (1.5 m squares) with these tokens (positions in squares) and makes it the table's.</summary>
    private async Task SceneAsync(params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await Scenes.AddSceneAsync(new SceneDto
        {
            TableId = _tableId,
            Name = "Field",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 60, HeightSquares = 20, MetersPerSquare = Mps }
            }
        });
        _sceneId = scene.Id;
        foreach (var (id, x, y) in tokens)
            await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await Tables.SetActiveSceneAsync(_tableId, scene.Id);
    }

    private async Task MoveTokenAsync(int characterId, double x, double y)
    {
        var token = (await Scenes.GetCharacterTokensAsync(_sceneId, [characterId])).Single();
        await Scenes.MoveTokenAsync(token.Id, x, y);
    }

    private int BoltAS(CharacterEdit caster) => PowerCasting.Find(caster, "bolt")!.Skill.AbilityScore;

    /// <summary>Queues the cast's 4dF+ so that its total (the AV) is <paramref name="total"/>.</summary>
    private void CastTotal(CharacterEdit caster, int total, string skillId = "bolt") =>
        _dice.Queue4dFPlusResults(total - PowerCasting.Find(caster, skillId)!.Skill.AbilityScore);

    private static CastRequest Bolt(int? targetId, int fasterSteps = 0, string? anySchool = null) => new()
    {
        SkillId = "bolt",
        TargetId = targetId,
        FasterSteps = fasterSteps,
        AnySchool = anySchool,
        Cost = ActionCost.For(ActionCostType.TwoAP)
    };

    private static CastRequest Blast(CastArea? area = null, params int[] targetIds) => new()
    {
        SkillId = "blast",
        Area = area,
        TargetIds = targetIds,
        Cost = ActionCost.For(ActionCostType.TwoAP)
    };

    private async Task<List<MapRegionDto>> PlacesAsync() =>
        (await Scenes.GetSceneAsync(_sceneId)).Document.Regions.Where(r => r.Power != null).ToList();

    // A server-made principal for one character (ThreaPrincipal.ForCharacter, which only GameMechanics makes)
    private static System.Security.Principal.IPrincipal ServerPrincipal(int characterId) =>
        new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(ThreaPrincipal.CharacterClaim, characterId.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            "threa:server"));

    // A cast completion's principal for one character (ThreaPrincipal.ForCastCompletion, which only
    // GameMechanics makes): the claims it carries, the cast's table its membership is scoped to, and the
    // staff rights scoped to the table the cast started at
    private static System.Security.Principal.IPrincipal CastCompletionPrincipal(int characterId, Guid? castTableId,
        bool staffRights = false, Guid? staffTableId = null)
    {
        var claims = new List<System.Security.Claims.Claim>
        {
            new(ThreaPrincipal.CharacterClaim, characterId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(ThreaPrincipal.CastCompletionClaim, "1")
        };
        if (castTableId is { } castTable)
            claims.Add(new(ThreaPrincipal.CastTableClaim, castTable.ToString("D")));
        if (staffRights)
        {
            claims.Add(new System.Security.Claims.Claim(ThreaPrincipal.ServerStaffClaim, "1"));
            claims.Add(new System.Security.Claims.Claim(ThreaPrincipal.CastStaffTableClaim,
                (staffTableId ?? Guid.Empty).ToString("D")));
        }
        return new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity(claims, "threa:server"));
    }

    // The post-commit work runs apart from the caller's flow: wait for its line (the tests' path publishes it
    // at once, but nothing promises the order)
    private static async Task WaitForLineAsync(List<ActivityLogMessage> lines, Func<ActivityLogMessage, bool> match,
        int count = 1)
    {
        for (var waited = 0; waited < 100 && lines.Count(match) < count; waited++)
            await Task.Delay(20);
    }

    // The post-commit work runs on its own task apart from the caller's flow: wait for the
    // exchanges it starts - the whole of it starts in that one task, so the last is there when the first is
    private async Task WaitForExchangesAsync(params int[] defenderIds)
    {
        for (var waited = 0; waited < 100; waited++)
        {
            if (defenderIds.All(id => Targeting.GetActiveInteractionForDefender(id) != null))
                return;
            await Task.Delay(20);
        }
    }

    private static string Broken(Csla.Core.BusinessBase target) => target.BrokenRulesCollection.ToString();

    // ----- a full-round power attack (stage 10c) -----

    [TestMethod]
    public async Task Cast_FullRoundAttack_PaidWhenItStarts_TheExchangeStartsWhenItCompletes()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id));

        Assert.IsTrue(outcome.Started);
        Assert.IsNull(outcome.InteractionId, "no exchange yet: the casting has not completed");
        StringAssert.Contains(outcome.Message, "Alia begins casting Bolt on Bo (a full round)");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "the 2 mana paid when it started");
        Assert.IsTrue(FullRoundActions.IsHolding(alia));
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual(FullRoundActionKind.Cast, action.Payload.Kind);
        Assert.AreEqual("bolt", action.Payload.Cast!.SkillId);
        Assert.AreEqual(bo.Id, action.Payload.Cast.TargetId);

        // The completion rolls (its total the AV) and starts the exchange, as the cast-now path does
        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Alia's casting of Bolt on Bo completes");
        await WaitForExchangesAsync(bo.Id);
        var interaction = Targeting.GetActiveInteractionForDefender(bo.Id);
        Assert.IsNotNull(interaction, "the completion started the exchange");
        Assert.IsTrue(interaction.AttackerConfirmed);
        Assert.AreEqual(TargetingActionType.PowerAttack, interaction.AttackerData.ActionType);
        Assert.AreEqual(12, interaction.AttackerData.PowerAttack!.AV, "the roll's total is the AV");
        Assert.AreEqual(DamageType.Energy, interaction.AttackerData.DamageType);
        Assert.AreEqual(3, interaction.AttackerData.PowerAttack.DamageBonus);
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_HitAfterCompletion_LandsDamageAndEffect()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);
        await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        await WaitForExchangesAsync(bo.Id);
        var id = Targeting.GetActiveInteractionForDefender(bo.Id)!.InteractionId;
        var locked = await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 5 });
        Assert.IsTrue(locked.Confirmed);
        var hit = await Payments.ApplyHitAsync(Caller, id);

        Assert.IsTrue(hit.Outcome!.Applied);
        CollectionAssert.Contains(hit.Outcome.EffectsApplied.ToList(), "Scorched");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsTrue(bo.Fatigue.PendingDamage + bo.Vitality.PendingDamage > 0, "the bolt's damage is pending");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_TargetDeadByCompletion_NothingHappens()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // Bo dies between the cast starting and completing
        bo = await Characters.FetchAsync(bo.Id);
        bo.DiedAtGameTime = Start + 1;

        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Bo is dead: nothing happens");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_TargetMovedOutOfRangeByCompletion_NothingHappens()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2)); // 3 m apart, within Range 3
        await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // Bo walks away while the casting is still going
        await MoveTokenAsync(bo.Id, 20, 2);
        bo = await Characters.FetchAsync(bo.Id);

        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "out of range");
        StringAssert.Contains(done!.Line, "Nothing happens");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_FailedByCompletion_NoExchangeAndThePenalty()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The roll fails (total 5 against TV 8): the cast stays spent, the failure penalty goes on, no exchange
        CastTotal(alia, 5);
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "completes");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
        Assert.IsTrue(alia.Effects.Any(e => e.Name == "Bolt failed"), "the failure penalty is on the caster");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_OneStepFaster_StillAnOptionNotANecessity()
    {
        // A full-round power cast one step down the ladder (+1 TV) comes out as one action, as it always could
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12); // TV 9 now (8 + 1 step), total 12 still beats it

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id, fasterSteps: 1));

        Assert.IsTrue(outcome.Succeeded == true, outcome.Message);
        Assert.IsNotNull(outcome.InteractionId, "the exchange starts at once");
        Assert.IsFalse(FullRoundActions.IsHolding(alia = await Characters.FetchAsync(alia.Id)), "not a full-round action");
        var interaction = Targeting.GetInteraction(outcome.InteractionId!.Value)!;
        Assert.AreEqual(12, interaction.AttackerData.PowerAttack!.AV);
    }

    [TestMethod]
    public async Task Cast_TwoRoundsPowerOneStepFaster_StillATwoRoundCastDownToOne()
    {
        // A two-round power cast one step faster still takes a round: it starts as a full-round action of one round
        var alia = await CasterAsync(takes: ActionTakes.Rounds, takesRounds: 2);
        var bo = await CharacterAsync("Bo", 43);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id, fasterSteps: 1));

        Assert.IsTrue(outcome.Started);
        StringAssert.Contains(outcome.Message, "(a full round)");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(1, FullRoundActions.Current(alia)!.Payload.Rounds, "down from two rounds to one");
    }

    // ----- a full-round area (stage 10c) -----

    [TestMethod]
    public async Task Cast_FullRoundArea_HitsWhoeverIsInTheAreaWhenItCompletes()
    {
        // Alia (2,2), Bo (6,2) - 6 m off, the area's 3 m radius centred on Bo; Cy well off at (14,2)
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2), (cy.Id, 14, 2));

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(outcome.Started);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual(bo.Id, action.Payload.Cast!.Area!.AtCharacterId);

        // Cy steps into the area (beside Bo) while the casting is still going: the completion re-plans from the map,
        // so it is Cy who is hit now, not whom the cast aimed at when it started
        await MoveTokenAsync(cy.Id, 7.5, 2);
        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        cy = await Characters.FetchAsync(cy.Id);

        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [cy.Id] = cy });

        StringAssert.Contains(done!.Line, "defend against AV 12");
        await WaitForExchangesAsync(bo.Id, cy.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "Bo is in the area at completion");
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(cy.Id), "Cy - in the area only at completion - is hit");
    }

    [TestMethod]
    public async Task Cast_FullRoundArea_NobodyInTheAreaByCompletion_NoExchange()
    {
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2), (cy.Id, 14, 2));

        await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // Bo dies while the casting is still going: no one is left in the area
        bo = await Characters.FetchAsync(bo.Id);
        bo.DiedAtGameTime = Start + 1;
        CastTotal(alia, 12, "blast");

        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [cy.Id] = await Characters.FetchAsync(cy.Id) });

        StringAssert.Contains(done!.Line, "no one is in the area");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
    }

    // ----- a full-round chain (stage 10c) -----

    [TestMethod]
    public async Task Cast_FullRoundChain_DropsTheLinkThatIsNoLongerValid()
    {
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Chain, Range = 3, ChainJumps = 2, ChainMeters = 10 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        var dee = await CharacterAsync("Dee", 45);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2), (cy.Id, 7.5, 2), (dee.Id, 14, 2));

        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id, dee.Id));
        Assert.IsTrue(outcome.Started);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        CollectionAssert.AreEqual(new[] { bo.Id, cy.Id, dee.Id }, action.Payload.Cast!.TargetIds.ToArray());

        // Cy (the second link) dies while the casting is still going: the chain ends at the first that isn't a valid link
        cy = await Characters.FetchAsync(cy.Id);
        cy.DiedAtGameTime = Start + 1;
        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        dee = await Characters.FetchAsync(dee.Id);

        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [cy.Id] = cy, [dee.Id] = dee });

        StringAssert.Contains(done!.Line, "Bo defends against AV 12");
        await WaitForExchangesAsync(bo.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the first link is reached");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(cy.Id), "the chain ended at Cy");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(dee.Id), "and the link after it is not reached");
    }

    // ----- a full-round place (stage 10c) -----

    [TestMethod]
    public async Task Cast_FullRoundPlace_DrawsTheRegionWhenItCompletes()
    {
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started);
        Assert.AreEqual(0, (await PlacesAsync()).Count, "nothing is drawn when the cast only starts");
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        CastTotal(alia, 12, "field"); // SV 4
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        // The region is drawn when the casting completes: centred on Bo (where it was aimed), as the cast-now path draws it
        var region = (await PlacesAsync()).Single();
        Assert.AreEqual("Alia's Fire Field", region.Name);
        Assert.AreEqual(MapRegionShape.Circle, region.Shape);
        Assert.AreEqual(4, region.Points[0].X, 1e-9);
        Assert.AreEqual(2, region.Radius, 1e-9, "3 m on 1.5 m squares");
        Assert.AreEqual(alia.Id, region.Power!.CasterId);
        // Its trigger does the power: the cast's SV 4 + the base 2, the power's own Energy damage
        Assert.IsTrue(region.Triggers.All(t => t.DamageSV == 6 && t.DamageType == "Energy"), "SV 4 + base 2, Energy");
        StringAssert.Contains(done!.Line, "Fire Field");
    }

    // ----- the color paid for `mana:any` sets the damage type (decision 51) -----

    [TestMethod]
    public async Task Cast_AnySchoolMana_PaidWithASchoolThatSetsADamageType_TheExchangeDealsThatType()
    {
        // 2 mana of any one school, the power's own Energy; paid with Life (whose color is Piercing)
        var alia = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            takes: ActionTakes.OneAction, moreSkills: [("Life Mana", 5)]);
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id, anySchool: "life"));

        Assert.IsTrue(outcome.Succeeded == true, outcome.Message);
        var interaction = Targeting.GetInteraction(outcome.InteractionId!.Value)!;
        Assert.AreEqual(DamageType.Piercing, interaction.AttackerData.DamageType, "Life's color decides it");
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, after.Pool(PowerPools.Mana("life"))!.Current, "the 2 any-one-school mana came from Life Mana");
    }

    [TestMethod]
    public async Task Cast_AnySchoolMana_PaidWithASchoolWithoutADamageType_ThePowerOwnTypeStands()
    {
        // Paid with Dark (which sets no damage type): the power's own Energy stands
        var alia = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            takes: ActionTakes.OneAction, moreSkills: [("Dark Mana", 5)]);
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id, anySchool: "dark"));

        Assert.IsTrue(outcome.Succeeded == true, outcome.Message);
        var interaction = Targeting.GetInteraction(outcome.InteractionId!.Value)!;
        Assert.AreEqual(DamageType.Energy, interaction.AttackerData.DamageType, "the power's own type");
    }

    [TestMethod]
    public async Task Cast_FullRoundAnySchoolMana_ThePaidSchoolRidesThePayloadAndDecidesTheCompletion()
    {
        // A full-round mana:any attack paid with Life: the color is carried in the payload and decides at completion
        var alia = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            moreSkills: [("Life Mana", 5)]);
        var bo = await CharacterAsync("Bo", 43);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id, anySchool: "life"));
        Assert.IsTrue(outcome.Started);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual("life", action.Payload.Cast!.AnySchool, "the color paid rides the payload");

        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);
        await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        await WaitForExchangesAsync(bo.Id);
        var interaction = Targeting.GetActiveInteractionForDefender(bo.Id);
        Assert.IsNotNull(interaction);
        Assert.AreEqual(DamageType.Piercing, interaction.AttackerData.DamageType, "Life's color decides it at completion");
    }

    [TestMethod]
    public void DamageTypeFor_ThePowerAsksAnySchoolMana_ThePaidSchoolsColorSetsTheTypeWhenItSetsOne()
    {
        var schools = new List<MagicSchoolDefinition>
        {
            new() { Id = "life", Name = "Life", DamageType = "Piercing" },
            new() { Id = "dark", Name = "Dark", DamageType = null },
        };
        var anyMana = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            Outcome = new PowerOutcome { DamageType = "Energy" }
        };
        var named = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Outcome = new PowerOutcome { DamageType = "Energy" }
        };
        var noDamage = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            Outcome = new PowerOutcome()
        };

        // mana:any paid with a school that sets one: the school's
        Assert.AreEqual("Piercing", PowerCasting.DamageTypeFor(anyMana, "life", schools));
        // mana:any paid with a school that sets none: the power's own
        Assert.AreEqual("Energy", PowerCasting.DamageTypeFor(anyMana, "dark", schools));
        // no mana:any: the power's own, whatever school's mana it was paid with
        Assert.AreEqual("Energy", PowerCasting.DamageTypeFor(named, "life", schools));
        // no school paid: the power's own
        Assert.AreEqual("Energy", PowerCasting.DamageTypeFor(anyMana, null, schools));
        // a power without SV damage: nothing to decide
        Assert.IsNull(PowerCasting.DamageTypeFor(noDamage, "life", schools));

        // The log line names the color when it decides it
        Assert.AreEqual("life's color", PowerCasting.DamageColorNote(anyMana, "life", schools));
        Assert.IsNull(PowerCasting.DamageColorNote(anyMana, "dark", schools), "a school without one decides nothing");
        Assert.IsNull(PowerCasting.DamageColorNote(named, "life", schools), "no any-school mana");
    }

    // ----- the school's damage type: the edit rule, the migration, the table membership -----

    [TestMethod]
    public async Task School_TheDamageTypeOfItsColor_MustBeAGameDamageTypeOrNull()
    {
        InitServices(seedData: false);
        var school = await Services!.GetRequiredService<IDataPortal<MagicSchoolDefinitionEdit>>().CreateAsync();
        school.Id = "storm";
        school.Name = "Storm";

        school.DamageType = "Flame"; // not one of the game's
        Assert.IsFalse(school.IsSavable);
        StringAssert.Contains(Broken(school), "damage type");

        school.DamageType = "Cutting";
        Assert.IsTrue(school.IsSavable, Broken(school));

        school.DamageType = null; // "the spell's own"
        Assert.IsTrue(school.IsSavable, Broken(school));
    }

    [TestMethod]
    public async Task EnsureSchema_FreshDatabase_CoreSchoolsGetTheirDamageTypeDefaults()
    {
        // Migration 2's seed is a released migration's - it stays as it was, setting no
        // DamageType - and migration 34 sets the defaults where absent on every database, new ones included
        // (it runs after 2): a fresh database gets fire Energy, water Energy, light Energy and life Piercing
        InitServices(seedData: false);
        var db = Services!.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>();
        db.EnsureSchema();

        async Task<string?> DamageTypeOf(string schoolId)
        {
            using var connection = db.Open();
            using var command = connection.CreateCommand(
                $"SELECT json_extract(Json, '$.DamageType') FROM MagicSchools WHERE Id = '{schoolId}'");
            return command.ExecuteScalar() as string;
        }

        Assert.AreEqual("Energy", await DamageTypeOf("fire"));
        Assert.AreEqual("Energy", await DamageTypeOf("water"));
        Assert.AreEqual("Energy", await DamageTypeOf("light"));
        Assert.AreEqual("Piercing", await DamageTypeOf("life"));
    }

    [TestMethod]
    public async Task EnsureSchema_SchoolDamageTypes_SetOnlyWhereAbsent_AndIdempotent()
    {
        InitServices(seedData: false);
        var db = Services!.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>();
        db.EnsureSchema();

        // An old database: the four core schools without a DamageType, one with the GM's own value
        async Task Execute(string sql)
        {
            using var connection = db.Open();
            using var command = connection.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
        async Task<string?> DamageTypeOf(string schoolId)
        {
            using var connection = db.Open();
            using var command = connection.CreateCommand(
                $"SELECT json_extract(Json, '$.DamageType') FROM MagicSchools WHERE Id = '{schoolId}'");
            return command.ExecuteScalar() as string;
        }

        await Execute(@"
            DELETE FROM SchemaVersion WHERE Version >= 34;
            UPDATE MagicSchools SET Json = json_remove(Json, '$.DamageType') WHERE Id IN ('fire','water','light','life');
            UPDATE MagicSchools SET Json = json_set(Json, '$.DamageType', 'Cutting') WHERE Id = 'water';");

        // A restart re-applies migration 34: the defaults set where absent, the GM's value kept
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>().EnsureSchema();

        Assert.AreEqual("Energy", await DamageTypeOf("fire"));
        Assert.AreEqual("Cutting", await DamageTypeOf("water"), "the GM's value wins");
        Assert.AreEqual("Energy", await DamageTypeOf("light"));
        Assert.AreEqual("Piercing", await DamageTypeOf("life"));

        // A re-run changes nothing (the property is no longer absent)
        await Execute("DELETE FROM SchemaVersion WHERE Version >= 34;");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var services2 = new ServiceCollection();
        services2.AddTestSqlite(DbPath!);
        await using (var restarted2 = services2.BuildServiceProvider())
            restarted2.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>().EnsureSchema();

        Assert.AreEqual("Cutting", await DamageTypeOf("water"), "a re-run changes nothing");
        Assert.AreEqual("Energy", await DamageTypeOf("fire"));
        Assert.AreEqual("Piercing", await DamageTypeOf("life"));
    }

    [TestMethod]
    public async Task IsTableMember_TheCastCompletionPrincipal_IsAMemberForTheCastTableOnly()
    {
        // The cast completion's principal (ThreaPrincipal.ForCastCompletion) - and only it - is a member
        // of the table the cast started at, the one its claim carries: the time system completes a
        // full-round cast as its caster (design/POWERS.md "Built (stage 10c)"), reading the map the cast
        // reads and starting the cast's exchanges as the caster - at the table the cast started at, never
        // at another table the caster is listed at by then. A plain server-made principal
        // (ThreaPrincipal.ForCharacter) reads and changes its one character and nothing else: it is not a
        // member, and it can't read the map
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));
        var context = Services!.GetRequiredService<ApplicationContext>();
        var maps = Services!.GetRequiredService<MapQueries>();

        context.User = ServerPrincipal(alia.Id);
        Assert.IsFalse(await AccessChecks.IsTableMemberAsync(context, _tableId),
            "a plain server principal is not a member of the character's tables");
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(
            () => maps.GetFactsAsync(_tableId, alia.Id, bo.Id));

        // The cast's completion principal: a member of the table the cast started at - the one its claim
        // carries - reading the map the caster reads there
        context.User = CastCompletionPrincipal(alia.Id, _tableId);
        Assert.IsTrue(await AccessChecks.IsTableMemberAsync(context, _tableId),
            "the cast's completion is a member of the table the cast started at");
        Assert.IsTrue((await maps.GetFactsAsync(_tableId, alia.Id, bo.Id)).Known,
            "and reads the map the caster reads");

        // Another table the caster is listed at is not the cast's table: the completion's membership does
        // not reach it, whoever asks - the cast belongs to the table it started at
        var elsewhere = Tables.GetBlank();
        elsewhere.Name = "Elsewhere";
        elsewhere.GameMasterId = 42;
        elsewhere.Status = TableStatus.Active;
        elsewhere.StartTimeSeconds = Start;
        elsewhere = await Tables.SaveTableAsync(elsewhere);
        await Tables.AddCharacterToTableAsync(new TableCharacter
        { TableId = elsewhere.Id, CharacterId = alia.Id, PlayerId = 42, CharacterName = "Alia" });
        Assert.IsFalse(await AccessChecks.IsTableMemberAsync(context, elsewhere.Id),
            "the completion is not a member of another table its caster is listed at");
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(
            () => maps.GetFactsAsync(elsewhere.Id, alia.Id, bo.Id));

        // A completion principal carrying no cast table is a member of no table
        context.User = CastCompletionPrincipal(alia.Id, null);
        Assert.IsFalse(await AccessChecks.IsTableMemberAsync(context, _tableId),
            "a completion principal without the cast table claim is not a member");
    }

    [TestMethod]
    public async Task SeesAll_TheCastCompletionStaffClaim_SeesOnlyTheTableTheCastStartedAt()
    {
        // The staff rights the cast completion reads the map with are scoped to the table
        // the cast started at (ThreaPrincipal.ForCastCompletion's staff table claim, the table id the cast
        // payload stores): they see every token of that table's map - a hidden NPC the cast reached stays
        // one it reaches - and no token of any other, whoever asks
        var alia = await CasterAsync();
        var grim = await CharacterAsync("Grim", 44, npc: true, visibleToPlayers: false);
        await SceneAsync((alia.Id, 2, 2), (grim.Id, 4, 2));
        var context = Services!.GetRequiredService<ApplicationContext>();
        var maps = Services!.GetRequiredService<MapQueries>();

        // A cast that started at this table with the GM's rights: its completion's staff claim sees every
        // token of this table's map, the hidden one too
        context.User = CastCompletionPrincipal(alia.Id, _tableId, staffRights: true, staffTableId: _tableId);
        Assert.IsTrue((await maps.GetFactsAsync(_tableId, alia.Id, grim.Id)).Known,
            "the staff claim scoped to the cast's table sees every token of it");

        // The same claim scoped to another table (a cast that started there): it reads this table's map as
        // any member does - the hidden NPC is not among what it sees
        var elsewhere = Tables.GetBlank();
        elsewhere.Name = "Elsewhere";
        elsewhere.GameMasterId = 42;
        elsewhere.Status = TableStatus.Active;
        elsewhere.StartTimeSeconds = Start;
        elsewhere = await Tables.SaveTableAsync(elsewhere);
        context.User = CastCompletionPrincipal(alia.Id, _tableId, staffRights: true, staffTableId: elsewhere.Id);
        Assert.IsFalse((await maps.GetFactsAsync(_tableId, alia.Id, grim.Id)).Known,
            "the staff claim scoped to another table sees no token of this one beyond a member's");
    }

    // ----- the full-round cast's completion, its principal and flow, and the {M} color -----

    [TestMethod]
    public async Task Cast_FullRoundAttack_TheCompletionReadsTheMapAsTheCast_TheSharedContextUserIsNeverSwapped()
    {
        // The completion's map reads are scopes of their own as the rights the cast started
        // with - the shared ApplicationContext's user is never swapped, whoever the ambient caller is. The
        // ambient here is a player at no table: the read still runs as the caster (the out-of-range refusal
        // proves it read the map with the caster's membership - a read as the ambient would be refused as a
        // non-member's, and the cast would go on without the map)
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2)); // 3 m apart, within Range 3
        await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // Bo walks away while the casting is still going
        await MoveTokenAsync(bo.Id, 20, 2);
        bo = await Characters.FetchAsync(bo.Id);
        SignIn(99); // a player at no table, with no roles: not the cast's caster

        var context = Services!.GetRequiredService<ApplicationContext>();
        var ambient = context.User;
        CastTotal(alia, 12);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "out of range");
        StringAssert.Contains(done.Line, "Nothing happens");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
        Assert.AreSame(ambient, context.User, "the shared context's user is never swapped");
    }

    [TestMethod]
    public async Task Cast_FullRoundHeal_TheAllyHiddenAndGoneOutOfRangeByCompletion_IsRefused()
    {
        // The completion's range/sight refusal is no weaker than the cast-now path's - it
        // reads the map with the time system's own ambient user, as main's completion read it, not as the
        // cast completion's principal alone: a player's full-round heal on an ally the GM hid and moved out
        // of range while the casting was going is refused at completion. The limited principal would read
        // the hidden ally as the map saying nothing and let the cast go on unchecked (a regression from main)
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 };
            p.Outcome = new PowerOutcome { Healing = PowerHealing.AtOnceBySV };
        }, skillId: "mend", skillName: "Mending");
        var bo = await CharacterAsync("Bo", 43, npc: true);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        // The cast is the player's own (no staff rights), so it is started as the player, not as the GM
        // the tests sign in as
        SignIn(42, GameMechanics.Player.Roles.Player);
        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "mend",
            TargetId = bo.Id,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The GM hides Bo and moves it out of range while the casting is still going
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        bo = await Characters.FetchAsync(bo.Id);
        bo.VisibleToPlayers = false;
        bo = await bo.SaveAsync();
        await MoveTokenAsync(bo.Id, 20, 2);

        // The time system completes it as the GM: the refusal read is the ambient's, as main's was
        CastTotal(alia, 12, "mend");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "out of range");
        StringAssert.Contains(done.Line, "Nothing happens");
        Assert.IsFalse(done.Line.Contains("waiting for"), "the cast is refused, not left waiting for Bo");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_TargetHiddenFromPlayersByCompletion_TheRefusalStatesNoDistance()
    {
        // A player's full-round attack on an NPC the GM hides while the casting is going, moved out of
        // range too: the cast started without the staff rights and the cast's own facts know nothing of a
        // token the players aren't shown, so the completion's refusal never states the token's distance or
        // position - the ambient (GM) read decides only that it is refused (no weaker than the cast-now
        // path's), and the line says the generic "can't be seen"
        var alia = await CasterAsync();
        var grim = await CharacterAsync("Grim", 44, npc: true);
        await SceneAsync((alia.Id, 2, 2), (grim.Id, 4, 2));

        // The table's GM is player 99 (at no table), so Alia - a player, not the GM - casts without the
        // staff rights (the one rule at both ends: this table's GM by the player's id, or its agent)
        var table = await Tables.GetTableAsync(_tableId);
        table.GameMasterId = 99;
        await Tables.SaveTableAsync(table);
        SignIn(42, GameMechanics.Player.Roles.Player);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(grim.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsFalse(action.Payload.Cast!.StaffRights, "a player's cast starts without the staff rights");

        // The GM hides Grim and moves it out of range while the casting is still going
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster,
            GameMechanics.Player.Roles.Player);
        grim = await Characters.FetchAsync(grim.Id);
        grim.VisibleToPlayers = false;
        grim = await grim.SaveAsync();
        await MoveTokenAsync(grim.Id, 20, 2);

        CastTotal(alia, 12);
        grim = await Characters.FetchAsync(grim.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [grim.Id] = grim });

        // Refused - the ambient read decides that - but the line never states the hidden token's distance
        // or position: the cast's own facts say nothing of it, so the generic "can't be seen" wording stands
        StringAssert.Contains(done!.Line, "can't see");
        StringAssert.Contains(done.Line, "Nothing happens");
        Assert.IsFalse(done.Line.Contains("out of range"), "the line doesn't state the token's range");
        Assert.IsFalse(done.Line.Contains("m away"), "the line doesn't state the token's distance");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(grim.Id), "no exchange");
    }

    [TestMethod]
    public async Task Cast_SustainedFullRoundPlace_AimRefusedAtCompletion_LeavesNoConcentration()
    {
        // A sustained full-round place whose aim is refused at completion drops its
        // concentration (nothing took the power's effect), and the parts - the pump paid - stay in the line
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
            p.Pump = new PowerPump { Fatigue = true, Buys = PowerPumpBuys.Damage };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Pump = 2,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        // The full-round action's concentration completes and goes as the casting completes, as the time system
        // has it (the sustained concentration OnCaster makes at completion is then the character's one)
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);

        // Bo walks away while the casting is still going: the aim isn't there anymore at completion
        await MoveTokenAsync(bo.Id, 20, 2);
        bo = await Characters.FetchAsync(bo.Id);

        CastTotal(alia, 12, "field");
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "out of range");
        StringAssert.Contains(done.Line, "pumped", "the pump paid stays in the line");
        StringAssert.Contains(done.Line, "nothing to sustain");
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Sustaining: Fire Field"), "the concentration dropped");
        Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttackByAPlayer_TheExchangeCarriesTheFactsTheCastersSideSees()
    {
        // A player's full-round attack's exchange carries the map facts the caster's side sees, read with the
        // cast's own rights - not the ones the time system's ambient user (the GM here, seeing every token)
        // sees. The completion's range/sight refusal stays the ambient's (no weaker than the cast-now path's):
        // the GM sees Bo and the cast is not refused, but the exchange carries what the caster's side sees -
        // nothing of Bo in the dark
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2)); // 3 m apart, within Range 3

        // The cast is the player's own (no staff rights: the table's GM is player 99, who is at no table), so
        // it is started as the player, not as the GM the tests sign in as
        var table = await Tables.GetTableAsync(_tableId);
        table.GameMasterId = 99;
        await Tables.SaveTableAsync(table);
        SignIn(42, GameMechanics.Player.Roles.Player);
        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The GM darkens the scene while the casting is still going, and each player sees only their own
        // character's sight: at completion the caster's side sees nothing of Bo, and the ambient (the GM) sees
        // every token
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        var scene = await Scenes.GetSceneAsync(_sceneId);
        scene.Document.AmbientLight = 0;
        await Scenes.SaveSceneDocumentAsync(scene);
        await Scenes.SetVisionModeAsync(_sceneId, SceneVisionMode.PerCharacter);

        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);
        await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        await WaitForExchangesAsync(bo.Id);
        var interaction = Targeting.GetActiveInteractionForDefender(bo.Id);
        Assert.IsNotNull(interaction, "the completion started the exchange");
        Assert.IsTrue(interaction.AttackerData.Map is { Known: true }, "the map facts ride the exchange");
        // The facts are the caster's side's - Bo unseen in the dark - not the ambient's (the GM's), which see him
        var mapQueries = Services!.GetRequiredService<MapQueries>();
        var ambient = await mapQueries.GetFactsAsync(_tableId, alia.Id, bo.Id);
        var castSide = await mapQueries.GetFactsAsync(_tableId, alia.Id, bo.Id, CastCompletionPrincipal(alia.Id, _tableId));
        Assert.IsTrue(ambient.CanSee, "the ambient read (the GM's, seeing every token) sees Bo");
        Assert.IsFalse(castSide.CanSee, "the caster's side sees nothing of Bo in the dark");
        Assert.AreEqual(castSide.Meters, interaction.AttackerData.Map!.Meters, 1e-9);
        Assert.AreEqual(castSide.RangeValue, interaction.AttackerData.Map!.RangeValue);
        Assert.AreNotEqual(ambient.Meters, interaction.AttackerData.Map!.Meters, "the exchange does not carry the ambient's facts");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_TheCompletionWorksFromAScopeOfItsOwn()
    {
        // The completion's post-commit work runs in a scope of its own - the scope that made
        // the cast may be disposed by then. The completion here is made from a scope disposed before it runs:
        // its map read (in the caller's flow and unit) and its post-commit exchange still
        // work, the exchange's in a fresh scope
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);

        FullRoundActionCompleter completer;
        await using (var scope = Services!.CreateAsyncScope())
            completer = scope.ServiceProvider.GetRequiredService<FullRoundActionCompleter>();

        var done = await completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        Assert.IsNotNull(done!.Line, "the completion ran");
        await WaitForExchangesAsync(bo.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the exchange started (the post-commit work ran in a fresh scope)");
    }

    [TestMethod]
    public async Task Cast_GmNpcFullRoundArea_HitsAHiddenNpcInTheAreaAtCompletion()
    {
        // The GM's NPC casts a full-round area; the cast starts with the GM's staff rights, so
        // its completion re-plans with the equivalent rights: a hidden NPC in the area stays a target it reaches,
        // as it would cast now (its exchange starts, and the GM-only line names it)
        var brigand = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast", name: "Brigand", npc: true);
        var bo = await CharacterAsync("Bo", 43);
        var grim = await CharacterAsync("Grim", 44, npc: true, visibleToPlayers: false);
        await SceneAsync((brigand.Id, 2, 2), (bo.Id, 6, 2), (grim.Id, 7.5, 2)); // Grim beside Bo, in the area's 3 m

        var outcome = await Casting.CastAsync(brigand.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(outcome.Started, outcome.Message);
        brigand = await Characters.FetchAsync(brigand.Id);
        var action = FullRoundActions.Current(brigand)!;

        CastTotal(brigand, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        grim = await Characters.FetchAsync(grim.Id);

        var done = await Completer.CompleteAsync(brigand, action.Payload,
            new Dictionary<int, CharacterEdit> { [brigand.Id] = brigand, [bo.Id] = bo, [grim.Id] = grim });

        // The hidden NPC is reached as it would be cast now: its exchange starts, not a "apply it by hand" note
        Assert.IsNotNull(done, "the completion ran");
        await WaitForExchangesAsync(grim.Id, bo.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(grim.Id), "the hidden NPC is hit");
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "and Bo with it");
        Assert.IsTrue(done.GmNotes.Any(note => note.Contains("Grim")), "the GM-only line names the hidden NPC");
        Assert.IsFalse(done.Line.Contains("Grim"), "the players' line doesn't name the hidden NPC");
    }

    [TestMethod]
    public async Task AgentView_AnySchoolDamage_ListsOnlyTheActiveSchools()
    {
        // What an NPC agent's powers list as each school's color gives an any-one-school
        // mana's damage - only the active schools' (a school the GM retired is not listed, as the Magic tab's
        // note doesn't list it either). And only the schools this caster could pay the
        // mana:any cost from (the any-school choice's own list): Brigand pays from Fire and Life, so the
        // active schools' colors he can't pay from - Water's and Light's - say nothing here either
        var brigand = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            skillId: "anyblast", skillName: "Any Blast", name: "Brigand", npc: true,
            moreSkills: [("Life Mana", 5)]);
        // A school the GM retired, saved into the caster's database (CasterAsync's own) so that it is in it
        await Services!.GetRequiredService<IMagicSchoolDal>().SaveSchoolAsync(new MagicSchoolDefinition
        {
            Id = "storm",
            Name = "Storm",
            Description = "Retired by the GM",
            ShortDescription = "What was",
            ColorCode = "#888888",
            IsActive = false,
            IsCore = false,
            ManaSkillId = "storm-mana",
            DisplayOrder = 90,
            DamageType = "Cutting"
        });

        var detail = await Services!.GetRequiredService<NpcAgentView>().GetNpcAsync(_tableId, brigand.Id);
        var power = detail.Powers!.Single(p => p.Id == "anyblast");
        var anySchoolDamage = power.AnySchoolDamage ?? throw new InvalidOperationException("the power lists no school damage");

        CollectionAssert.Contains(anySchoolDamage.ToArray(), "Fire — Energy damage");
        CollectionAssert.Contains(anySchoolDamage.ToArray(), "Life — Piercing damage");
        // An active school his pools can't pay from is not a choice, so its color says
        // nothing here either
        Assert.IsFalse(anySchoolDamage.Any(damage => damage.Contains("Water")), "Water: active, but not payable by Brigand");
        Assert.IsFalse(anySchoolDamage.Any(damage => damage.Contains("Light")), "Light: active, but not payable by Brigand");
        Assert.IsFalse(anySchoolDamage.Any(damage => damage.Contains("Storm")), "the retired school is not listed");
    }

    // ----- the full-round casts' lines and notes, and the school's damage type -----

    [TestMethod]
    public async Task Cast_FullRoundAttackByAHiddenCaster_TheByHandNoteIsTheGmOnly()
    {
        // The cast-now path keeps a hidden caster's line the GM's only; the completion's
        // by-hand note ("It didn't reach ... resolve it by hand") follows it
        var brigand = await CasterAsync(name: "Brigand", npc: true, visibleToPlayers: false);
        var bo = await CharacterAsync("Bo", 43);
        var lines = new List<ActivityLogMessage>();
        using var subscription = Services!.GetRequiredService<IActivityLogService>().Subscribe(_tableId, lines.Add);

        var outcome = await Casting.CastAsync(brigand.Id, Bolt(bo.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        brigand = await Characters.FetchAsync(brigand.Id);
        var action = FullRoundActions.Current(brigand)!;

        // The exchange can't be started: the completion's note asks the GM to resolve it by hand
        _refuseExchangeForDefender = bo.Id;
        CastTotal(brigand, 12);
        bo = await Characters.FetchAsync(bo.Id);
        await Completer.CompleteAsync(brigand, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        await WaitForLineAsync(lines, l => l.Message.Contains("resolve it by hand"));
        var notes = lines.Where(l => l.Message.Contains("resolve it by hand")).ToList();
        Assert.AreEqual(1, notes.Count, "the by-hand note is published");
        Assert.IsTrue(notes.Single().GmOnly, "a hidden caster's by-hand note is the GM's only");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttackOnAHiddenNpc_TheByHandNoteIsTheGmOnly()
    {
        // A target the players aren't shown keeps the completion's by-hand note on the
        // GM's line, as the cast-now path does
        var alia = await CasterAsync();
        var grim = await CharacterAsync("Grim", 44, npc: true, visibleToPlayers: false);
        var lines = new List<ActivityLogMessage>();
        using var subscription = Services!.GetRequiredService<IActivityLogService>().Subscribe(_tableId, lines.Add);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(grim.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        _refuseExchangeForDefender = grim.Id;
        CastTotal(alia, 12);
        grim = await Characters.FetchAsync(grim.Id);
        await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [grim.Id] = grim });

        await WaitForLineAsync(lines, l => l.Message.Contains("resolve it by hand"));
        var notes = lines.Where(l => l.Message.Contains("resolve it by hand")).ToList();
        Assert.AreEqual(1, notes.Count, "the by-hand note is published");
        Assert.IsTrue(notes.Single().GmOnly, "a hidden target's by-hand note is the GM's only");
    }

    [TestMethod]
    public async Task Cast_FullRoundAreaByAHiddenCaster_TheByHandNoteIsTheGmOnly()
    {
        // As for the single attack, a hidden caster's area's by-hand note is the GM's only
        var brigand = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast", name: "Brigand", npc: true, visibleToPlayers: false);
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((brigand.Id, 2, 2), (bo.Id, 6, 2));
        var lines = new List<ActivityLogMessage>();
        using var subscription = Services!.GetRequiredService<IActivityLogService>().Subscribe(_tableId, lines.Add);

        var outcome = await Casting.CastAsync(brigand.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(outcome.Started, outcome.Message);
        brigand = await Characters.FetchAsync(brigand.Id);
        var action = FullRoundActions.Current(brigand)!;

        _refuseExchangeForDefender = bo.Id;
        CastTotal(brigand, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        await Completer.CompleteAsync(brigand, action.Payload,
            new Dictionary<int, CharacterEdit> { [brigand.Id] = brigand, [bo.Id] = bo });

        await WaitForLineAsync(lines, l => l.Message.Contains("resolve it by hand"));
        var notes = lines.Where(l => l.Message.Contains("resolve it by hand")).ToList();
        Assert.AreEqual(1, notes.Count, "the by-hand note is published");
        Assert.IsTrue(notes.Single().GmOnly, "a hidden caster's area by-hand note is the GM's only");
    }

    [TestMethod]
    public async Task Cast_FullRoundArea_ReachingAHiddenNpc_ItsByHandNoteIsTheGmOnly()
    {
        // The hidden targets are split onto the GM's line as StartManyAsync does
        // (many.HiddenTargets): the area reaches Bo and Grim, but only Grim's exchange can't be started, and
        // only Grim's by-hand note is the GM's only
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var grim = await CharacterAsync("Grim", 44, npc: true, visibleToPlayers: false);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2), (grim.Id, 7.5, 2));
        var lines = new List<ActivityLogMessage>();
        using var subscription = Services!.GetRequiredService<IActivityLogService>().Subscribe(_tableId, lines.Add);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        _refuseExchangeForDefender = grim.Id;
        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        grim = await Characters.FetchAsync(grim.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [grim.Id] = grim });

        await WaitForExchangesAsync(bo.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the shown target is reached");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(grim.Id), "the hidden one's exchange couldn't be started");
        await WaitForLineAsync(lines, l => l.Message.Contains("resolve it by hand"));
        var notes = lines.Where(l => l.Message.Contains("resolve it by hand")).ToList();
        Assert.AreEqual(1, notes.Count, "the by-hand note is published");
        Assert.IsTrue(notes.Single().GmOnly, "the hidden target's by-hand note is the GM's only");
        Assert.IsTrue(notes.Single().Message.Contains("Grim"));
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_OnTheCastersOwnSquare_TheTriggerActsOnItAtCompletion()
    {
        // The place's post-commit start runs as the cast completion's principal, not
        // anonymously: its trigger loads and saves the token inside the place through the data portal - here
        // the caster's own (the completion's principal is the caster's) - and the damage lands
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery
            {
                Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60,
                PlaceWhen = PowerPlaceWhen.Enters
            };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2 };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        await SceneAsync((alia.Id, 2, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: alia.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        CastTotal(alia, 12, "field"); // SV 4 + the base 2: the trigger deals SV 6
        alia = await Characters.FetchAsync(alia.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia });

        StringAssert.Contains(done!.Line, "Fire Field");
        var region = (await PlacesAsync()).Single();
        Assert.IsTrue(region.Triggers.All(t => t.DamageSV == 6), "the trigger deals SV 6");

        // The trigger acted on the token inside the place (the caster's own, as it stands in it): the damage
        // is pending. Anonymously the portal would have refused the load and save
        CharacterEdit saved = default!;
        var damaged = false;
        for (var waited = 0; waited < 100 && !damaged; waited++)
        {
            saved = await Characters.FetchAsync(alia.Id);
            damaged = saved.Fatigue.PendingDamage + saved.Vitality.PendingDamage > 0;
            if (!damaged) await Task.Delay(20);
        }
        Assert.IsTrue(damaged, "the place's trigger dealt the caster the damage");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_APlayerCastsItOnAnothersSquare_ItsTriggerActsOnThemAtCompletion()
    {
        // A full-round place's trigger must reach everyone in it. The cast-now path runs
        // the trigger dispatch as the caller; the completion runs it as the ambient the time system had -
        // not as the cast completion's principal for the caster, which reaches the caster alone: a
        // player's full-round damage place cast on another character's square damages them when it
        // completes (and puts its effect on them, as the scene triggers do for whoever fires them)
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery
            {
                Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60,
                PlaceWhen = PowerPlaceWhen.Enters
            };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        // The cast is the player's own (no staff rights), so it is started as the player, not as the GM
        // the tests sign in as
        SignIn(42, GameMechanics.Player.Roles.Player);
        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The time system completes the casting as the GM (the GM advances the round): the trigger dispatch
        // runs as that ambient, reaching whoever is inside the place
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        CastTotal(alia, 12, "field"); // SV 4 + the base 2: the trigger deals SV 6
        alia = await Characters.FetchAsync(alia.Id);
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Fire Field");
        var region = (await PlacesAsync()).Single();
        Assert.IsTrue(region.Triggers.All(t => t.DamageSV == 6 && t.EffectTemplateId == _scorchedId),
            "the trigger deals SV 6 and puts the power's effect on");

        // The trigger acted on Bo - inside the place, and not the caster's own character, which the cast
        // completion's principal would have reached alone: the damage is pending on Bo and the effect is
        // on them. The completion's principal would have had the portal refuse the load and save
        CharacterEdit saved = default!;
        var acted = false;
        for (var waited = 0; waited < 100 && !acted; waited++)
        {
            saved = await Characters.FetchAsync(bo.Id);
            acted = saved.Fatigue.PendingDamage + saved.Vitality.PendingDamage > 0
                && saved.Effects.Any(e => e.Name == "Scorched");
            if (!acted) await Task.Delay(20);
        }
        Assert.IsTrue(acted, "the place's trigger dealt Bo the damage and put its effect on Bo");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_TheLineNamesItsEffect()
    {
        // The place's log line (and the GM's notes, built from the same words) names its
        // effect, as the cast-now path's do: the effect name is read before the line is worked out, not
        // after - "Scorched and SV 6 Energy damage on whoever comes in", not the damage alone
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery
            {
                Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60,
                PlaceWhen = PowerPlaceWhen.Enters
            };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        CastTotal(alia, 12, "field"); // SV 4 + the base 2: the trigger deals SV 6
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Scorched and SV 6 Energy damage on whoever comes in");
    }

    [TestMethod]
    public async Task Cast_FullRoundArea_TheMapReadFailingAtCompletion_TheGmIsToldToResolveItByHand()
    {
        // A map read failing at completion is caught, as MapNowAsync catches its own -
        // the cast stays spent, the parts stay in the line, and the GM is told to resolve the cast by hand
        // (the AV it rolled), rather than the exception escaping past the roll, the pump and OnCaster
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2));

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The map's own read fails while the casting is still going (the map query that throws)
        _failSceneRead = true;
        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "completes");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange: the map couldn't be read");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "the map couldn't be read at completion");
        StringAssert.Contains(note, "resolve Alia's Blast by hand");
        StringAssert.Contains(note, "AV 12");
    }

    [TestMethod]
    public async Task Cast_FullRoundSustainedPlace_TheMapReadFailingAtCompletion_DropsTheConcentrationAndTellsTheGm()
    {
        // For a sustained place: the map read failing at completion drops the concentration
        // (nothing took the power's effect), the parts - the pump paid - stay in the line, and the GM is
        // told to apply the place by hand (what it does, and the cast's total)
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery
            {
                Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60,
                PlaceWhen = PowerPlaceWhen.Enters
            };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
            p.Pump = new PowerPump { Fatigue = true, Buys = PowerPumpBuys.Damage };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Pump = 2,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);

        // The map's own read fails while the casting is still going (the map query that throws)
        _failSceneRead = true;
        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });
        _failSceneRead = false;

        StringAssert.Contains(done!.Line, "pumped", "the pump paid stays in the line");
        StringAssert.Contains(done.Line, "nothing to sustain", "the concentration dropped");
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Sustaining: Fire Field"), "the concentration dropped");
        Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "the map couldn't be read at completion");
        StringAssert.Contains(note, "apply Alia's Fire Field by hand");
        // SV 4 (the cast's total 12 against TV 8) + the base 2 + half the 2 pumped (a place's power is spread)
        StringAssert.Contains(note, "Scorched and SV 7 Energy damage");
    }

    [TestMethod]
    public async Task Cast_FullRoundChain_TheLinkTheCasterCanNoLongerSeeEndsTheChainThere()
    {
        // The chain's links are seen by the caster as the cast picked them (the same rule
        // PickTargetsAsync uses); a link the caster can't see at completion - the GM hid it while the casting
        // was going - ends the chain there
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Chain, Range = 3, ChainJumps = 2, ChainMeters = 10 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var grim = await CharacterAsync("Grim", 44, npc: true);
        var dee = await CharacterAsync("Dee", 45);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2), (grim.Id, 7.5, 2), (dee.Id, 14, 2));

        // The cast is the player's own (no staff rights: a staff cast's completion sees all, as it started
        // seeing), so it is started as the player, not as the GM the tests sign in as. The staff rights are read
        // as this table's GM's (by the player's id, as MapQueries.SeesAllAsync does), not a role's anywhere:
        // the table's GM is player 99, who is at no table, so player 42's cast is a player's
        var table = await Tables.GetTableAsync(_tableId);
        table.GameMasterId = 99;
        await Tables.SaveTableAsync(table);
        SignIn(42, GameMechanics.Player.Roles.Player);
        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, grim.Id, dee.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The GM hides Grim while the casting is still going: the caster can't see the second link at
        // completion (the GM's doing, so it is done as the GM the tests sign in as)
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        grim = await Characters.FetchAsync(grim.Id);
        grim.VisibleToPlayers = false;
        grim = await grim.SaveAsync();

        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        dee = await Characters.FetchAsync(dee.Id);

        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [grim.Id] = grim, [dee.Id] = dee });

        StringAssert.Contains(done!.Line, "Bo defends against AV 12");
        await WaitForExchangesAsync(bo.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the first link is reached");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(grim.Id), "the chain ended at the link out of sight");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(dee.Id), "and the link after it is not reached");
    }

    [TestMethod]
    public void DamageTypeFor_ThePaidSchoolIsInactive_ThePowerOwnTypeStands()
    {
        // The screens list the active schools only, so an inactive school's color sets
        // nothing where the damage type is worked out either: the power's own type stands
        var schools = new List<MagicSchoolDefinition>
        {
            new() { Id = "life", Name = "Life", DamageType = "Piercing" },
            new() { Id = "storm", Name = "Storm", IsActive = false, DamageType = "Cutting" },
        };
        var anyMana = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            Outcome = new PowerOutcome { DamageType = "Energy" }
        };

        Assert.AreEqual("Energy", PowerCasting.DamageTypeFor(anyMana, "storm", schools),
            "the retired school's color sets nothing: the power's own type");
        Assert.IsNull(PowerCasting.DamageColorNote(anyMana, "storm", schools), "and nothing to name in the line");
        // An active school's color still decides
        Assert.AreEqual("Piercing", PowerCasting.DamageTypeFor(anyMana, "life", schools));
    }

    [TestMethod]
    public void DamageTypeNames_IsKnown_OnlyTheFiveNames()
    {
        // One of the five names, case-insensitive, and nothing else
        Assert.IsTrue(DamageTypeNames.IsKnown("Energy"));
        Assert.IsTrue(DamageTypeNames.IsKnown("energy"));
        Assert.IsTrue(DamageTypeNames.IsKnown(" PIERCING "));
        Assert.IsFalse(DamageTypeNames.IsKnown("1"), "an all-digit string is an enum value, not a name");
        Assert.IsFalse(DamageTypeNames.IsKnown("0"));
        Assert.IsFalse(DamageTypeNames.IsKnown("42"));
        Assert.IsFalse(DamageTypeNames.IsKnown("Bludgeoning"), "a synonym the parser reads is not one of the five");
        Assert.IsFalse(DamageTypeNames.IsKnown("Slashing"));
        Assert.IsFalse(DamageTypeNames.IsKnown("Flame"));
        Assert.IsFalse(DamageTypeNames.IsKnown(""));
        Assert.IsFalse(DamageTypeNames.IsKnown(null));
    }

    [TestMethod]
    public async Task School_TheDamageTypeOfItsColor_IsStoredUnderItsCanonicalName()
    {
        // The edit stores the canonical name (Energy, not energy) when valid; a name that
        // is no longer one of the five (a synonym) is refused
        InitServices(seedData: false);
        var portal = Services!.GetRequiredService<IDataPortal<MagicSchoolDefinitionEdit>>();
        var school = await portal.CreateAsync();
        school.Id = "storm";
        school.Name = "Storm";
        school.DamageType = "energy"; // reads as Energy, but is not the canonical name
        Assert.IsTrue(school.IsSavable, Broken(school));
        school = await school.SaveAsync();

        var stored = await Services!.GetRequiredService<IMagicSchoolDal>().GetSchoolAsync("storm");
        Assert.AreEqual("Energy", stored!.DamageType, "the canonical name is stored");

        var gale = await portal.CreateAsync();
        gale.Id = "gale";
        gale.Name = "Gale";
        gale.DamageType = "Slashing"; // a synonym is no name of the game's any more
        Assert.IsFalse(gale.IsSavable, Broken(gale));
    }

    [TestMethod]
    public async Task Cast_SustainedFullRoundPlace_TheRegionNotDrawn_TheSustainNoteStaysInTheLine()
    {
        // A sustained place whose region can't be drawn (the scene filled up while the
        // casting was going) drops its concentration as the other refusals' do, and the note stays in the line
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        // The full-round action's concentration completes and goes as the casting completes, as the time system
        // has it (the sustained concentration OnCaster makes at completion is then the character's one)
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);

        // The scene fills up while the casting is still going: the region can't be drawn at completion
        var scene = await Scenes.GetSceneAsync(_sceneId);
        for (var i = 0; i < GameMechanics.Map.MapRegionChanges.MaxRegions; i++)
            scene.Document.Regions.Add(new MapRegionDto
            {
                Id = Guid.NewGuid(),
                Name = $"#{i}",
                Shape = MapRegionShape.Circle,
                Points = [new MapPointDto { X = 1, Y = 1 }],
                Radius = 0.5
            });
        await Scenes.SaveSceneDocumentAsync(scene);

        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "it couldn't be drawn on the map");
        StringAssert.Contains(done.Line, "nothing to sustain", "the drop note stays in the line");
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Sustaining: Fire Field"), "the concentration dropped");
    }

    // ----- the completion's map reads and post-commit work -----

    [TestMethod]
    public async Task Cast_FullRoundChain_TheCompletionRunsInTheTimeSystemsUnit_AVisionCacheMissJoinsTheBatch()
    {
        // The completion's map reads run in the ambient flow and unit - the time system's
        // batch holds its BEGIN IMMEDIATE lock, and a second connection (a new scope, a suppressed flow)
        // would wait on it (~30 s then SQLITE_BUSY). The completion runs as the time system runs it, inside
        // a unit of work; the scene's vision was computed at the cast (its cache warm), and Bo moves while
        // the casting is going, so the completion's read computes the vision again: its exploration write
        // (SceneVisibility saves through its own unit of work) must join the batch's unit, not open a
        // second connection and wait on its write lock
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Chain, Range = 3, ChainJumps = 2, ChainMeters = 10 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2), (cy.Id, 12, 2));

        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // Bo moves while the casting is still going: the scene's state changed, so the completion's map
        // read computes the vision again (a cache miss) and saves the exploration rows through a unit of work
        await MoveTokenAsync(bo.Id, 7, 2);

        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        cy = await Characters.FetchAsync(cy.Id);
        var unit = Services!.GetRequiredService<IUnitOfWork>();
        var exploration = Services!.GetRequiredService<ISceneExplorationDal>();

        // The completion inside the time system's unit of work: it must complete promptly - the vision write
        // joins the batch's unit instead of a second connection waiting on its write lock
        var completion = unit.RunAsync(() => Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [cy.Id] = cy }));
        var finished = await Task.WhenAny(completion, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(completion, finished,
            "the completion's map reads must run in the ambient unit: a vision-cache miss must not open a second connection and wait on the batch's write lock");
        var done = await completion;

        // The chain reached Bo and Cy (Bo at 7 m off, within Range 3; Cy a jump off): the exchanges started,
        // no by-hand note - the map was read in the batch's unit - and the vision's exploration rows went
        // in with it
        StringAssert.Contains(done!.Line, "Bo and Cy defend against AV 12");
        Assert.AreEqual(0, done.GmNotes.Count, "the map was read in the batch's unit: no by-hand note");
        await WaitForExchangesAsync(bo.Id, cy.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the chain reaches Bo at completion");
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(cy.Id), "and Cy - the jump still within 10 m");
        Assert.IsTrue((await exploration.GetExplorationAsync(_sceneId)).Count > 0,
            "the vision-cache miss's exploration write joined the batch's unit");
    }

    [TestMethod]
    public async Task Cast_FullRoundArea_TheMapTakenDownByCompletion_TheGmIsToldToResolveItByHand()
    {
        // The map was taken down before the completion and the cast stored no targets to
        // fall back on (it was aimed at a spot on the map): "no one is in the area" alone would leave the GM
        // to guess - a GM-only line tells them to resolve the cast by hand (AV, SV, what it does), as the
        // place's no-map note does
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        // An area aimed at a spot on the map: no targets stored to fall back on
        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(X: 4, Y: 2)));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The map is taken down while the casting is still going
        await Tables.SetActiveSceneAsync(_tableId, null);

        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "there's no battle map up");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "there's no battle map up");
        StringAssert.Contains(note, "resolve Alia's Blast by hand");
        StringAssert.Contains(note, "AV 12");
        StringAssert.Contains(note, "SV +4");
        StringAssert.Contains(note, "Energy damage (3 base) and Scorched on each it reaches");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_CasterOffEveryTableByCompletion_TheLineDoesNotSayDefends()
    {
        // The exchange can't be started without a table, and no one defends: the "defends"
        // part is only added once the table check passes, so the line doesn't say otherwise while it asks
        // the GM to resolve the cast by hand
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The GM takes Alia off her table while the casting is still going
        await Tables.RemoveCharacterFromTableAsync(_tableId, alia.Id);
        alia = await Characters.FetchAsync(alia.Id);

        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "completes");
        Assert.IsFalse(done.Line.Contains("defends"), "no one defends: the line doesn't say otherwise");
        Assert.IsFalse(done.Line.Contains("waiting for"), "and the cast waits for no one");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "isn't at the table the cast started at anymore");
        StringAssert.Contains(note, "resolve Alia's Bolt on Bo by hand (AV 12)");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_TheSustainedConcentrationNamesAPlace()
    {
        // A full-round place's sustain names "a place", as the cast-now path's does
        // (CastOnPlaceAsync): the caster is not what the place is sustained on
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
        }, skillId: "field", skillName: "Fire Field");

        // A map up at the start (the spot aim is stored - the aim is stored only when the start
        // planned on a map) and taken down before the completion: the completion's no-map branch (the GM applies
        // the place by hand); the sustained concentration OnCaster makes at completion is what the line and the
        // effect name
        await SceneAsync((alia.Id, 2, 2));
        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(X: 4, Y: 2),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);

        // The map is taken down while the casting is still going
        await Tables.SetActiveSceneAsync(_tableId, null);

        CastTotal(alia, 12, "field");
        var done = await Completer.CompleteAsync(alia, action.Payload, null);

        StringAssert.Contains(done!.Line, "sustained for 1 FAT a round");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "there's no battle map up");
        StringAssert.Contains(note, "apply Alia's Fire Field");
        var sustained = alia.Effects.Single(e => e.Name == "Sustaining: Fire Field");
        StringAssert.Contains(sustained.Description, "Sustaining Fire Field on a place",
            "the place's sustain names a place, as the cast-now path's does");
    }
    // ----- the cast's effect and its duration -----

    [TestMethod]
    public async Task Cast_FullRoundSustainedPlace_EffectDurationGoneByCompletion_RefusedAndTheSustainDropped()
    {
        // A sustained full-round place re-checks its effect's duration at completion, as the
        // cast-now path checks it when the cast starts (CastOnPlaceAsync): the GM takes the effect's duration
        // out while the casting is going, so what the place's trigger would put on outlasts the place - the
        // completion is refused, the concentration drops, the parts stay in the line, and the GM is told
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        // The full-round action's concentration completes and goes as the casting completes, as the time system
        // has it (the sustained concentration OnCaster makes at completion is then the character's one)
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);

        // The GM takes the effect's duration out while the casting is still going: an effect with none would
        // outlast the sustained place
        await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(new EffectTemplateDto
        {
            Id = _scorchedId,
            Name = "Scorched", EffectType = EffectType.Debuff, DurationType = DurationType.Permanent,
            DefaultDurationValue = null, StateJson = new EffectState().Serialize()
        });

        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "has no duration of its own", "the line says why it is refused");
        StringAssert.Contains(done.Line, "nothing happens");
        StringAssert.Contains(done.Line, "nothing to sustain", "the drop note stays in the line");
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Sustaining: Fire Field"), "the concentration dropped");
        Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "sustained place whose effect, Scorched, has no duration of its own");
        StringAssert.Contains(note, "gives the effect a duration");
    }

    [TestMethod]
    public async Task Cast_FullRoundAttack_EffectDeletedByCompletion_RefusedAndTheGmTold()
    {
        // The cast-now path refuses a cast whose effect has been deleted when it starts; at
        // completion the attack treats an inactive or missing template the same way - the completion is
        // refused ("its effect has been deleted"), no exchange carries the gone effect, and the GM resolves
        // the cast by hand
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The GM deletes the effect template while the casting is still going
        await Services!.GetRequiredService<IEffectTemplateDal>().DeleteTemplateAsync(_scorchedId);

        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "its effect has been deleted");
        StringAssert.Contains(done.Line, "nothing happens");
        Assert.IsFalse(done.Line.Contains("defends"), "no exchange starts, so nothing says the target defends");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "its effect has been deleted");
        StringAssert.Contains(note, "resolve it on Bo by hand (AV 12)");
    }

    [TestMethod]
    public async Task Cast_FullRoundArea_EffectDeletedByCompletion_RefusedAndTheGmTold()
    {
        // For the area: the completion is refused before the map is re-read - no exchange
        // carries an effect that is gone, and the GM resolves the cast by hand, as the cast-now path refuses
        // such a cast when it starts
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The GM deletes the effect template while the casting is still going
        await Services!.GetRequiredService<IEffectTemplateDal>().DeleteTemplateAsync(_scorchedId);

        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "its effect has been deleted");
        StringAssert.Contains(done.Line, "nothing happens");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "its effect has been deleted");
        StringAssert.Contains(note, "resolve it by hand (AV 12)");
    }

    // ----- the stored aim, the staff rights and the completion's failures -----

    [TestMethod]
    public async Task Cast_FullRoundAreaNoMap_TheTableGetsAMapByCompletion_ItStillReachesItsNamedTargets()
    {
        // The area started without a map (no aim stored, the targets named) and the table
        // gets a map before the completion: the completion does not re-plan it on that map - there is no aim
        // to plan from - it reaches the targets the cast stored, each still at the table and alive
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);

        // No map up: the caster names whom the area catches - the cast stores the targets and no aim
        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsNull(action.Payload.Cast!.Area, "the cast stored no aim: it started without a map");
        Assert.AreEqual(2, action.Payload.Cast!.TargetIds.Count, "the two targets it named are stored");

        // The table gets a map while the casting is still going
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2), (cy.Id, 7.5, 2));

        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        cy = await Characters.FetchAsync(cy.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [cy.Id] = cy });

        // The cast reaches the targets it stored - not re-planned on the map (which gives it no aim to plan from)
        StringAssert.Contains(done!.Line, "Bo and Cy defend against AV 12");
        Assert.AreEqual(0, done.GmNotes.Count, "no by-hand note: the cast reached its stored targets");
        await WaitForExchangesAsync(bo.Id, cy.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the cast reaches the target it stored");
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(cy.Id), "and the one after it");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlaceNoAim_TheTableGetsAMapByCompletion_TheGmIsToldToApplyItByHand()
    {
        // For a place: it started without an aim (no map, none asked for) and the table gets
        // a map before the completion: there is still nothing to draw the place at - a GM note tells the GM to
        // apply the cast by hand, never a silent "Nothing happens"
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);

        // No map up and no aim asked for: the place starts with no stored aim
        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsNull(action.Payload.Cast!.Area, "the place stored no aim: it started without one");

        // The table gets a map while the casting is still going
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        Assert.IsFalse(done!.Line.Contains("Nothing happens"), "not a silent refusal");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "started without a battle map");
        StringAssert.Contains(note, "apply it by hand");
        Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
    }

    [TestMethod]
    public async Task Cast_FullRoundStaffRights_TheTableOwnGmOrItsAgentOnly()
    {
        // The staff rights a cast starts with are this table's GM's (by the player's id, as
        // MapQueries.SeesAllAsync reads them) or its agent's - not a GameMaster role anywhere. A user with the
        // GameMaster role playing at another's table casts without them
        var alia = await CasterAsync(); // the table's GM is player 42
        var bo = await CharacterAsync("Bo", 43);
        var gus = await CharacterAsync("Gus", 77, new List<(string Skill, int Level)> { ("Bolt", 3), ("Fire Mana", 5) });

        // A GameMaster-role user playing at another's table (the table's GM is 42, not 77): no staff rights
        SignIn(77, GameMechanics.Player.Roles.GameMaster);
        var gusCast = await Casting.CastAsync(gus.Id, Bolt(bo.Id));
        Assert.IsTrue(gusCast.Started, gusCast.Message);
        gus = await Characters.FetchAsync(gus.Id);
        Assert.IsFalse(FullRoundActions.Current(gus)!.Payload.Cast!.StaffRights,
            "a GameMaster-role user at another's table casts without the staff rights");

        // The table's own GM (player 42, by the player's id - not the Administrator role): the staff rights
        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        var aliaCast = await Casting.CastAsync(alia.Id, Bolt(bo.Id));
        Assert.IsTrue(aliaCast.Started, aliaCast.Message);
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsTrue(FullRoundActions.Current(alia)!.Payload.Cast!.StaffRights,
            "the table's own GM casts with the staff rights");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_TheSceneWriteFailingAtCompletion_TheFailureIsCaughtAndTheGmAppliesItByHand()
    {
        // The place's draw failing at completion with a failure that is no rule's own (the scene's write
        // failing) is caught as the draw's other failures are: the time system commits the batch whatever
        // a completion throws, so nothing rolls back - the write failing leaves the region undrawn, the
        // sustained concentration drops, the parts stay in the line, and the GM applies the cast by hand.
        // The rule's own InvalidOperationException is reported with its message - a test of its own
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);

        // The scene's write fails while the casting is still going (a failure that is no rule's own)
        _failSceneWrite = true;
        try
        {
            CastTotal(alia, 12, "field");
            bo = await Characters.FetchAsync(bo.Id);
            var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

            StringAssert.Contains(done!.Line, "it couldn't be drawn on the map");
            StringAssert.Contains(done.Line, "nothing to sustain", "the concentration dropped");
            Assert.IsFalse(alia.Effects.Any(e => e.Name == "Sustaining: Fire Field"), "no sustain is left");
            Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
            var note = done.GmNotes.Single();
            StringAssert.Contains(note, "apply Alia's Fire Field by hand");
        }
        finally
        {
            _failSceneWrite = false;
        }
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_TheDrawFailingAfterTheSceneSave_LeavesNoRegionAndNoSustain()
    {
        // A draw that throws a failure no rule's own at the point where the region could already be saved -
        // the scene's tokens read, which followed the scene's save - leaves no half-drawn region and no
        // sustain: the draw saves the region last, after the reads that can fail, so the failing read leaves
        // nothing saved, and the completion catches the failure - the time system commits the batch whatever
        // a completion throws - with the parts staying in the line, the sustained concentration dropped, and
        // the GM told to apply the cast by hand
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
            p.Pump = new PowerPump { Fatigue = true, Buys = PowerPumpBuys.Damage };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Pump = 2,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);

        // The scene's tokens read fails at the draw's own read of them (the second call - the aim's plan
        // reads them first): a failure no rule's own, at the read that followed the scene's save
        _failTokenReadFromCall = 2;
        try
        {
            CastTotal(alia, 12, "field");
            bo = await Characters.FetchAsync(bo.Id);
            var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

            StringAssert.Contains(done!.Line, "pumped", "the pump paid stays in the line");
            StringAssert.Contains(done.Line, "it couldn't be drawn on the map");
            StringAssert.Contains(done.Line, "nothing to sustain", "the concentration dropped");
            Assert.IsFalse(alia.Effects.Any(e => e.Name == "Sustaining: Fire Field"), "no sustain is left");
            Assert.AreEqual(0, (await PlacesAsync()).Count, "no region is drawn");
            var note = done.GmNotes.Single();
            StringAssert.Contains(note, "apply Alia's Fire Field by hand");
        }
        finally
        {
            _failTokenReadFromCall = 0;
            _tokenReadCalls = 0;
        }
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_CasterAtTwoTables_CompletesAtTheTableItStartedAt()
    {
        // A caster listed at two tables completes at the table the cast started at - the one its payload
        // stores - not at the first one listed: the region is drawn on the started table's scene, and the
        // first table's scene stays empty. The cast is made to have started at the second table (the table
        // id the start stores in the payload is the table the completion runs at, wherever the caster is
        // listed by then)
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);

        // The second table, with the caster and the aim on it too, and its own scene up
        var tableB = Tables.GetBlank();
        tableB.Name = "Second Keep";
        tableB.GameMasterId = 42;
        tableB.Status = TableStatus.Active;
        tableB.StartTimeSeconds = Start;
        tableB = await Tables.SaveTableAsync(tableB);
        await Tables.AddCharacterToTableAsync(new TableCharacter { TableId = tableB.Id, CharacterId = alia.Id, PlayerId = 42, CharacterName = "Alia" });
        await Tables.AddCharacterToTableAsync(new TableCharacter { TableId = tableB.Id, CharacterId = bo.Id, PlayerId = 43, CharacterName = "Bo" });
        var sceneB = await Scenes.AddSceneAsync(new SceneDto
        {
            TableId = tableB.Id,
            Name = "Field",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 60, HeightSquares = 20, MetersPerSquare = Mps }
            }
        });
        await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = sceneB.Id, CharacterId = alia.Id, Name = $"#{alia.Id}", X = 2, Y = 2 });
        await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = sceneB.Id, CharacterId = bo.Id, Name = $"#{bo.Id}", X = 4, Y = 2 });
        await Tables.SetActiveSceneAsync(tableB.Id, sceneB.Id);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsTrue(alia.TableIds.Contains(_tableId), "the caster is listed at the first table");
        Assert.IsTrue(alia.TableIds.Contains(tableB.Id), "and at the second");
        var action = FullRoundActions.Current(alia)!;
        // The cast started at the second table: the table id the start stores, the one the completion runs at
        action.Payload.Cast!.TableId = tableB.Id;

        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Fire Field");
        var drawn = (await Scenes.GetSceneAsync(sceneB.Id)).Document.Regions.Where(r => r.Power != null).ToList();
        Assert.HasCount(1, drawn, "the region is drawn on the started table's scene");
        Assert.AreEqual("Alia's Fire Field", drawn[0].Name);
        Assert.AreEqual(0, (await PlacesAsync()).Count, "and not on the first table's scene");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_TheSceneFullByCompletion_TheDrawsOwnRuleIsReportedAndTheConcentrationDrops()
    {
        // The place's draw refusing by the rule's own hand at completion - the scene is full of regions - is
        // caught as the rule's own is: the cast stays spent, the line says it couldn't be drawn and why, the
        // sustained concentration drops, and the GM applies it by hand. (Any other failure of the draw is
        // caught too - the time system commits the batch whatever a completion throws - the scene write
        // failing is a test of its own)
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);

        // The scene fills up while the casting is still going: the draw's own rule refuses the region at completion
        var scene = await Scenes.GetSceneAsync(_sceneId);
        for (var i = 0; i < MapRegionChanges.MaxRegions; i++)
            scene.Document.Regions.Add(new MapRegionDto { Id = Guid.NewGuid(), Shape = MapRegionShape.Circle, Name = $"filler {i}" });
        await Scenes.SaveSceneDocumentAsync(scene);

        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "it couldn't be drawn on the map (A map can have at most");
        StringAssert.Contains(done.Line, "nothing to sustain", "the concentration dropped");
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Sustaining: Fire Field"), "the concentration dropped");
        Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "apply Alia's Fire Field by hand");
    }

    [TestMethod]
    public async Task Cast_FullRoundAnySchoolMana_TheSchoolsReadFailingAtCompletion_ThePowerOwnTypeStands()
    {
        // The schools' read failing at completion falls back to the power's own damage type
        // (logged), and the completion never throws - the round it completes in stands
        var alia = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            moreSkills: [("Life Mana", 5)]);
        var bo = await CharacterAsync("Bo", 43);

        // Paid with Life (whose color sets Piercing): the cast starts fine
        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id, anySchool: "life"));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual("life", action.Payload.Cast!.AnySchool, "the color paid rides the payload");

        // Everyone is fetched before the schools' read is made to fail (fetching a character reads the
        // schools too, to sync its pools), so only the completion's own color read fails
        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);

        _failSchoolReadFromCall = 1;
        try
        {
            var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

            // The completion stands - it never throws into the round: the line is the attack's, and the color
            // that would have decided the type is not named, for the power's own damage type stands
            StringAssert.Contains(done!.Line, "Bo defends against AV 12");
            Assert.IsFalse(done.Line.Contains("life's color"), "the color decided nothing: nothing to name");
        }
        finally
        {
            _failSchoolReadFromCall = 0;
        }
    }

    [TestMethod]
    public async Task Cast_AnySchoolHealing_TheSchoolsReadThrowing_TheCastStands()
    {
        // A mana:any healing cast: the power sets no damage type, so the cast reads no schools for its
        // any-school color to decide - the guarded read, as the completion's (the power's own damage type
        // stands, whatever school's mana it was paid with). The schools' read is rigged to throw from the
        // cast's third read on: the cast's fetch of the caster is its first (every fetch reads the schools
        // once for its pools), and its save is the next - a cast that read the schools for its color would
        // make the throwing read a third time and go down with it. The cast stands on its two reads
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 };
            p.Outcome = new PowerOutcome { Healing = PowerHealing.AtOnceBySV };
            p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }];
        }, skillId: "mend", skillName: "Mending", moreSkills: [("Life Mana", 5)]);
        var bo = await CharacterAsync("Bo", 43);

        _failSchoolReadFromCall = 3;
        try
        {
            var outcome = await Casting.CastAsync(alia.Id, new CastRequest
            {
                SkillId = "mend",
                TargetId = bo.Id,
                AnySchool = "life",
                Cost = ActionCost.For(ActionCostType.TwoAP)
            });
            Assert.IsTrue(outcome.Started, outcome.Message);
        }
        finally
        {
            _failSchoolReadFromCall = 0;
        }
    }

    [TestMethod]
    public async Task Cast_FullRoundChainByAPlayer_TheNpcHiddenDuringTheCastingEndsTheChainThere()
    {
        // The chain started without a map (a player's chain names its targets) and the GM
        // hides an NPC while the casting is going: the player's chain ends at it, as the cast would have
        // refused it (CheckTargetAtTableAsync refuses a hidden NPC for one without the staff rights)
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Chain, Range = 3, ChainJumps = 2, ChainMeters = 10 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var grim = await CharacterAsync("Grim", 44, npc: true);
        var dee = await CharacterAsync("Dee", 45);

        // The table's GM is player 99 (at no table), so Alia - a player, not the GM - casts without the staff
        // rights - read as this table's GM's, by the player's id
        var table = await Tables.GetTableAsync(_tableId);
        table.GameMasterId = 99;
        await Tables.SaveTableAsync(table);
        SignIn(42, GameMechanics.Player.Roles.Player);
        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, grim.Id, dee.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsFalse(action.Payload.Cast!.StaffRights, "a player's cast starts without the staff rights");

        // The GM hides Grim while the casting is still going (done as an administrator)
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        grim = await Characters.FetchAsync(grim.Id);
        grim.VisibleToPlayers = false;
        grim = await grim.SaveAsync();

        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        dee = await Characters.FetchAsync(dee.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [grim.Id] = grim, [dee.Id] = dee });

        StringAssert.Contains(done!.Line, "Bo defends against AV 12");
        await WaitForExchangesAsync(bo.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the first link is reached");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(grim.Id), "the chain ended at the NPC hidden since the cast");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(dee.Id), "and the link after it is not reached");
    }

    [TestMethod]
    public async Task Cast_FullRoundAnySchoolManaTheColorDecided_TheCompletionLineNamesTheColor()
    {
        // The color named when it decided the damage type appears in the attack's line at
        // completion, as the place's line names it - "Piercing damage (life's color)"
        var alia = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            moreSkills: [("Life Mana", 5)]);
        var bo = await CharacterAsync("Bo", 43);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id, anySchool: "life"));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        CastTotal(alia, 12);
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Bo defends against AV 12");
        StringAssert.Contains(done.Line, "Piercing damage (life's color)", "the color that decided the type is named in the line");
    }

    // ----- one staff rule and a subtle place's seen line -----

    [TestMethod]
    public async Task Cast_FullRoundAttackByAPlayer_TheNpcHiddenDuringTheCastingIsDropped()
    {
        // A single-target full-round attack by a cast without the staff rights drops an
        // NPC the GM hid while the casting was going - as LinkAsync ends a chain at one, and
        // CheckTargetAtTableAsync refuses one when the cast picks it: nothing happens, the line doesn't
        // name the NPC (the GM-only note does), and the parts - the pump paid - stay in the line
        var alia = await CasterAsync(p => p.Pump = new PowerPump { Fatigue = true, Buys = PowerPumpBuys.Duration });
        var grim = await CharacterAsync("Grim", 44, npc: true);

        // The table's GM is player 99 (at no table), so Alia - a player, not the GM - casts without the
        // staff rights - read as this table's GM's, by the player's id
        var table = await Tables.GetTableAsync(_tableId);
        table.GameMasterId = 99;
        await Tables.SaveTableAsync(table);
        SignIn(42, GameMechanics.Player.Roles.Player);

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "bolt",
            TargetId = grim.Id,
            Pump = 2,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsFalse(action.Payload.Cast!.StaffRights, "a player's cast starts without the staff rights");

        // The GM hides Grim while the casting is still going (done as an administrator)
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        grim = await Characters.FetchAsync(grim.Id);
        grim.VisibleToPlayers = false;
        grim = await grim.SaveAsync();

        CastTotal(alia, 12);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [grim.Id] = grim });

        // Nothing happens: no exchange, the line doesn't name the NPC - the GM-only note does - and the
        // parts stay (the pump paid); a sustained concentration would drop with it (defensive: an attack
        // can't be sustained, so there is none to drop)
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(grim.Id), "the cast doesn't reach the NPC");
        Assert.IsFalse(done!.Line.Contains("Grim"), "the line doesn't name the NPC the players aren't shown");
        StringAssert.Contains(done.Line, "completes");
        StringAssert.Contains(done.Line, "nothing happens");
        StringAssert.Contains(done.Line, "pumped", "the parts - the pump paid - stay in the line");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "Grim");
    }

    [TestMethod]
    public async Task Cast_AGameMasterRoleAtAnothersTable_CantNameAHiddenNpcNowOrFullRound()
    {
        // One staff rule at both ends - the start's target check (CheckTargetAtTableAsync,
        // shared by the cast now, the area's and the chain's named targets and the agent's pre-check) reads
        // the staff rights as this table's rule, MapQueries.SeesAllAsync (the table's own GM by the player's
        // id, its NPC agent) - the one way the cast's StaffRights reads them - not a GameMaster role
        // anywhere: a GM-role user playing at another's table can't name a hidden NPC, cast now or full round
        var alia = await CasterAsync(); // the table's GM is player 42
        var grim = await CharacterAsync("Grim", 44, npc: true, visibleToPlayers: false);
        var gus = await CharacterAsync("Gus", 77, new List<(string Skill, int Level)> { ("Bolt", 3), ("Fire Mana", 5) });

        // A GameMaster-role user playing at another's table (the table's GM is 42, not 77)
        SignIn(77, GameMechanics.Player.Roles.GameMaster);

        // Cast now (one step faster, so one action): the hidden NPC isn't named - the same refusal a
        // character not at the table gets
        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(gus.Id, Bolt(grim.Id, fasterSteps: 1)));
        StringAssert.Contains(ex.Message, "isn't at Gus's table");

        // Full round: the same refusal when the cast starts - it never starts, nothing is paid
        ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(gus.Id, Bolt(grim.Id)));
        StringAssert.Contains(ex.Message, "isn't at Gus's table");

        // The table's own GM (player 42, by the player's id) may name the hidden NPC - the start accepts
        // what the completion keeps. Full round: the cast starts, with the staff rights
        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        var fullCast = await Casting.CastAsync(alia.Id, Bolt(grim.Id));
        Assert.IsTrue(fullCast.Started, fullCast.Message);
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsTrue(FullRoundActions.Current(alia)!.Payload.Cast!.StaffRights,
            "the table's own GM's cast starts with the staff rights");

        // Cast now (one step faster, so one action): the exchange starts - on another of the GM's
        // characters, Alia having taken the full-round action's whole round
        var vira = await CharacterAsync("Vira", 42, new List<(string Skill, int Level)> { ("Bolt", 3), ("Fire Mana", 5) });
        CastTotal(vira, 12);
        var nowCast = await Casting.CastAsync(vira.Id, Bolt(grim.Id, fasterSteps: 1));
        Assert.IsTrue(nowCast.Succeeded, nowCast.Message);
        Assert.IsNotNull(nowCast.InteractionId, "the cast-now exchange starts");
    }

    [TestMethod]
    public async Task Cast_FullRoundSubtlePlace_DrawnAtCompletion_ThePlayersGetTheSeenLine()
    {
        // A subtle full-round place's completion gives players the same "seen" line the
        // cast-now place path builds (PlayersMessage = seen) - what the place does, without its caster -
        // in the drawn branch
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery
            {
                Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60,
                PlaceWhen = PowerPlaceWhen.Enters
            };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
            p.Requirements = new PowerRequirements { Gestures = true };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        // Subtle: the power's gestures are skipped (decision 39)
        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            SkipGestures = true,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        Assert.IsTrue(outcome.Subtle);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The gesture skipped is a step's TV: TV 9, the total 12: SV 3, and the trigger's SV 3 + the base 2
        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Fire Field");
        // The players' seen line: the region's name (a subtle region's is the power's own, never its
        // caster's) and what the place does, as the cast-now place path builds it
        var seen = action.Payload.Cast!.SeenLine;
        Assert.IsNotNull(seen, "the subtle place's completion carries the players' seen line");
        Assert.IsFalse(seen!.Contains("Alia"), seen);
        StringAssert.Contains(seen, "Fire Field: Scorched and SV 5 Energy damage on whoever comes in for 1 minute.");
    }

    [TestMethod]
    public async Task Cast_FullRoundSubtlePlace_NoMapAtCompletion_ThePlayersGetTheSeenLine()
    {
        // The no-map branch - the place starts with a map up (its aim stored - the aim is stored only when the
        // start planned on a map) and the map is taken down before
        // the completion: the GM applies it by hand, and a subtle cast's players still get the seen line, by
        // the power's name (the place not being drawn)
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery
            {
                Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60,
                PlaceWhen = PowerPlaceWhen.Enters
            };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
            p.Requirements = new PowerRequirements { Gestures = true };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);

        // A map up at the start: the place starts with its spot aim stored
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));
        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(X: 5, Y: 2),
            SkipGestures = true,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsNotNull(action.Payload.Cast!.Area, "the spot aim is stored");

        // The map is taken down while the casting is still going
        await Tables.SetActiveSceneAsync(_tableId, null);

        CastTotal(alia, 12, "field");
        var done = await Completer.CompleteAsync(alia, action.Payload, null);

        StringAssert.Contains(done!.GmNotes.Single(), "no battle map");
        var seen = action.Payload.Cast!.SeenLine;
        Assert.IsNotNull(seen, "the subtle place's completion carries the players' seen line");
        Assert.IsFalse(seen!.Contains("Alia"), seen);
        StringAssert.Contains(seen, "Fire Field: Scorched and SV 5 Energy damage on whoever comes in for 1 minute.");
    }

    [TestMethod]
    public async Task Cast_FullRoundSubtlePlace_NoAim_ThePlayersGetTheSeenLine()
    {
        // The no-aim branch - the place started without a battle map and stored no aim, the table gets
        // a map before the completion: there is still nothing to draw
        // it at, the GM applies the cast by hand, and a subtle cast's players get the seen line
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery
            {
                Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60,
                PlaceWhen = PowerPlaceWhen.Enters
            };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
            p.Requirements = new PowerRequirements { Gestures = true };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);

        // No map up and no aim asked for: the place starts with no stored aim
        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            SkipGestures = true,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsNull(action.Payload.Cast!.Area, "the place stored no aim: it started without one");

        // The table gets a map while the casting is still going
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        Assert.IsFalse(done!.Line.Contains("Nothing happens"), "not a silent refusal");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "started without a battle map");
        var seen = action.Payload.Cast!.SeenLine;
        Assert.IsNotNull(seen, "the subtle place's completion carries the players' seen line");
        Assert.IsFalse(seen!.Contains("Alia"), seen);
        StringAssert.Contains(seen, "Fire Field: Scorched and SV 5 Energy damage on whoever comes in for 1 minute.");
        Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
    }

    // ----- the area's aim, its stored targets and the GM's by-hand notes -----

    [TestMethod]
    public async Task Cast_FullRoundArea_AimRefusedAtCompletion_TheLineSaysWhyAndTheGmResolvesItByHand()
    {
        // The area's aim isn't there anymore to plan from at completion (Bo walked out of
        // range): the completion says why in its line ("..., but <refusal> Nothing happens.") and the GM
        // resolves the cast by hand (AV, SV, what it does), as CompletePlaceAsync's refused aim says why - and
        // no exchange starts
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        // An area aimed at Bo's token, within range
        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // Bo walks away while the casting is still going: the aim isn't there anymore at completion
        await MoveTokenAsync(bo.Id, 20, 2);
        bo = await Characters.FetchAsync(bo.Id);

        CastTotal(alia, 12, "blast");
        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        // The line says why: the aim isn't there anymore, nothing happens
        StringAssert.Contains(done!.Line, "That spot is out of range");
        StringAssert.Contains(done.Line, "Nothing happens");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
        // The GM's by-hand note: the reason, the AV, the SV and what the cast does
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "resolve it by hand");
        StringAssert.Contains(note, "AV 12");
        StringAssert.Contains(note, "SV +4");
        StringAssert.Contains(note, "Energy damage (3 base) and Scorched on each it reaches");
    }

    [TestMethod]
    public async Task Cast_FullRoundArea_StartedWithAnAimButNoMap_ItReachesItsNamedTargetsWhenAMapGoesUp()
    {
        // The area started without a map but with an aim and named targets: the start's plan
        // wasn't Known, so the cast stores no aim - the completion takes its no-aim branch and reaches the
        // named targets it stored even though a map went up since (it does not re-plan on that map)
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);

        // No map up, an aim and the named targets: the cast starts on the named targets, storing no aim
        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id), bo.Id, cy.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsNull(action.Payload.Cast!.Area, "the cast stored no aim: its start planned without a map");
        CollectionAssert.AreEqual(new[] { bo.Id, cy.Id }, action.Payload.Cast!.TargetIds.ToArray());

        // The table gets a map while the casting is still going: the aim would plan on it now
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 6, 2), (cy.Id, 7.5, 2));

        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        cy = await Characters.FetchAsync(cy.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [cy.Id] = cy });

        // The completion reaches the targets the cast stored - not re-planned on the map that went up since
        StringAssert.Contains(done!.Line, "Bo and Cy defend against AV 12");
        Assert.AreEqual(0, done.GmNotes.Count, "no by-hand note: the cast reached its stored targets");
        await WaitForExchangesAsync(bo.Id, cy.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the cast reaches the target it stored");
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(cy.Id), "and the one after it");
    }

    [TestMethod]
    public async Task Cast_FullRoundAreaNoMap_NamedTargetsGoneByCompletion_TheGmIsToldTheyCantBeReached()
    {
        // The area started without a map and named its targets; all of them are gone by
        // completion: the GM-only note says the real reason - none of its named targets can be reached now -
        // not "there's no battle map up": the stored targets are checked whatever the map, so its absence is
        // not why nobody is reached
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);

        // No map up: the cast names its targets and stores them, no aim
        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsNull(action.Payload.Cast!.Area, "the cast stored no aim: it started without a map");

        // Both named targets die while the casting is still going
        bo = await Characters.FetchAsync(bo.Id);
        bo.DiedAtGameTime = Start + 1;
        cy = await Characters.FetchAsync(cy.Id);
        cy.DiedAtGameTime = Start + 1;

        CastTotal(alia, 12, "blast");
        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [cy.Id] = cy });

        StringAssert.Contains(done!.Line, "none of its targets can be reached");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id), "no exchange");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "named targets can be reached now");
        StringAssert.Contains(note, "resolve it by hand");
        StringAssert.Contains(note, "AV 12");
        StringAssert.Contains(note, "SV +4");
        StringAssert.Contains(note, "Energy damage (3 base) and Scorched on each it reaches");
        Assert.IsFalse(note.Contains("there's no battle map up"), "the real reason: the named targets, not the map");
    }

    // ----- full-round casts: the table's clock, the stored targets, and the refusals that tell the GM -----

    [TestMethod]
    public async Task Cast_FullRoundPlace_CastersClockAheadOfTheTable_ThePlaceEndsAtTheTablesTime()
    {
        // The place ends on the table's clock, which ends it: the completion reads the table's time as the
        // cast-now place path does, not the caster's own clock, which can run ahead of the table's
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The caster's clock runs ahead of the table's while the casting is still going
        alia.CurrentGameTimeSeconds = Start + 300;
        alia = await alia.SaveAsync();

        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Fire Field");
        var region = (await PlacesAsync()).Single();
        Assert.AreEqual(Start + 60, region.Power!.EndsAtSeconds ?? 0,
            "the table's time plus the place's duration, not the caster's clock ahead of it");
    }

    [TestMethod]
    public async Task Cast_FullRoundArea_MapPlannedStart_StoresNoNamedTargets_TheMapGoneAtCompletionTellsTheGm()
    {
        // An area whose start planned on a map stores no named targets, even when the request names some (they
        // are bogus here: the start planned on a map and reaches whom it catches there); with the map taken
        // down before the completion there is nothing to fall back on, and the GM is told to resolve the cast
        // by hand - no exchange on the caster or on the ally outside the area
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 10, 2), (cy.Id, 14, 2));

        // Aimed at a spot on the map the circle catches no one at; the request also names the caster and Cy,
        // far outside it: the start planned on a map, so it stores no named targets
        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(X: 4, Y: 2), alia.Id, cy.Id));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.IsNotNull(action.Payload.Cast!.Area, "the start planned on a map: the aim is stored");
        Assert.AreEqual(0, action.Payload.Cast!.TargetIds.Count,
            "the start planned on a map: no named targets stored");

        // The map is taken down while the casting is still going
        await Tables.SetActiveSceneAsync(_tableId, null);

        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        cy = await Characters.FetchAsync(cy.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload,
            new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo, [cy.Id] = cy });

        StringAssert.Contains(done!.Line, "there's no battle map up");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(alia.Id), "no exchange on the caster");
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(cy.Id), "no exchange on the ally outside the area");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "there's no battle map up");
        StringAssert.Contains(note, "resolve Alia's Blast by hand");
        StringAssert.Contains(note, "AV 12");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_AimRefusedAtCompletion_TheGmIsToldToResolveItByHand()
    {
        // A place whose aim isn't there anymore at completion (Bo walked out of range) tells the GM to resolve
        // it by hand - the reason, the AV, the SV and what the place does - as the area's and the attack's
        // completions do; until now the refusal went out with no GM note at all
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // Bo walks away while the casting is still going: the aim isn't there anymore at completion
        await MoveTokenAsync(bo.Id, 20, 2);
        bo = await Characters.FetchAsync(bo.Id);

        CastTotal(alia, 12, "field");
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "That spot is out of range");
        StringAssert.Contains(done.Line, "Nothing happens");
        Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "can't land: That spot is out of range");
        StringAssert.Contains(note, "resolve it by hand");
        StringAssert.Contains(note, "AV 12");
        StringAssert.Contains(note, "SV +4");
        StringAssert.Contains(note, "Scorched and SV 6 Energy damage on whoever comes in or ends a round in it");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_EffectDeletedByCompletion_RefusedAndTheGmTold()
    {
        // As the attack's and the area's completions do: a place whose effect was deleted while the casting
        // was going is refused before the map is re-read, and the GM resolves the cast by hand
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(AtCharacterId: bo.Id),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The GM deletes the effect template while the casting is still going
        await Services!.GetRequiredService<IEffectTemplateDal>().DeleteTemplateAsync(_scorchedId);

        CastTotal(alia, 12, "field");
        bo = await Characters.FetchAsync(bo.Id);
        var done = await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "its effect has been deleted");
        StringAssert.Contains(done.Line, "nothing happens");
        Assert.AreEqual(0, (await PlacesAsync()).Count, "no region drawn");
        var note = done.GmNotes.Single();
        StringAssert.Contains(note, "its effect has been deleted");
        StringAssert.Contains(note, "resolve it by hand (AV 12)");
    }

    // ----- the moment of completion, a map effect that can't play, and the agent's powers -----

    [TestMethod]
    public async Task Cast_FullRoundPlace_CompletingInASkip_ItEndsAtTheCompletionMomentPlusItsDuration()
    {
        // The time system drives a full-round action's completion round by round inside a time skip, with the
        // table's clock already at the skip's end (the table moved on before the characters were processed):
        // the place ends on the moment it completes - the character's clock as the time system advances it -
        // plus its duration, not on the table's clock at the skip's end
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        await SceneAsync((alia.Id, 2, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(X: 3, Y: 2),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsNotNull(FullRoundActions.Current(alia), "the casting is going");

        // A minute's skip: the casting completes in its first round, the table's clock already at the skip's end
        CastTotal(alia, 12, "field");
        await Services!.GetRequiredService<TableTimeService>().AdvanceTimeAsync(_tableId, 60);

        var region = (await PlacesAsync()).Single();
        Assert.AreEqual(Start + 3 + 60, region.Power!.EndsAtSeconds ?? 0,
            "the moment the casting completed (the skip's first round) plus the place's duration, not the table's clock at the skip's end");
    }

    [TestMethod]
    public async Task Cast_FullRoundPlace_OneRoundAdvanceWithTheClockAhead_TheTablesTimeEndsIt()
    {
        // An ordinary one-round advance still ends the place on the table's clock, even when the caster's
        // clock runs ahead of it: the completion reads the earlier of the character's clock and the table's,
        // and an advance never leaves the character's clock behind the table's
        var alia = await CasterAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60 };
            p.Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = _scorchedId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
        }, skillId: "field", skillName: "Fire Field");
        await SceneAsync((alia.Id, 2, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "field",
            Area = new CastArea(X: 3, Y: 2),
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);

        // The caster's clock runs ahead of the table's while the casting is still going
        alia = await Characters.FetchAsync(alia.Id);
        alia.CurrentGameTimeSeconds = Start + 300;
        alia = await alia.SaveAsync();

        CastTotal(alia, 12, "field");
        await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(_tableId, 1);

        var region = (await PlacesAsync()).Single();
        Assert.AreEqual(Start + 3 + 60, region.Power!.EndsAtSeconds ?? 0,
            "the table's clock after the round plus the place's duration, not the caster's clock ahead of it");
    }

    [TestMethod]
    public async Task Cast_FullRoundArea_TheMapEffectFailing_TheExchangesStayStartedAndTheGmIsTold()
    {
        // The map effect's playback fails (the publisher throws): the exchange the area started stays
        // started - the failure is the effect's own, logged and told to the GM ("the area's map effect
        // couldn't be shown"), never the whole cast reported as unreached
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 2 },
            skillId: "blast", skillName: "Blast");
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));
        var lines = new List<ActivityLogMessage>();
        using var subscription = Services!.GetRequiredService<IActivityLogService>().Subscribe(_tableId, lines.Add);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;

        // The map effect's playback fails from here on
        _effects.Fail = () => true;
        CastTotal(alia, 12, "blast");
        bo = await Characters.FetchAsync(bo.Id);
        await Completer.CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [alia.Id] = alia, [bo.Id] = bo });

        await WaitForExchangesAsync(bo.Id);
        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the exchange the area started stays started");
        await WaitForLineAsync(lines, l => l.Message.Contains("map effect couldn't be shown"));
        var note = lines.Single(l => l.Message.Contains("map effect couldn't be shown"));
        Assert.IsTrue(note.GmOnly, "the note is the GM's only");
        Assert.IsFalse(lines.Any(l => l.Message.Contains("didn't reach")),
            "the started exchanges are not reported as unreached");
    }

    // ----- solo play: the completion's post-commit work waits for the caster's save -----

    [TestMethod]
    public async Task SoloPlay_FullRoundCastCompleting_TheExchangeStartsOnlyAfterTheCasterIsSaved()
    {
        // Solo play (the Play page's own clock, no table on the page) carries out a completed full-round
        // cast and saves the caster after - the rounds' processing and the save inside one unit of work,
        // as the time system runs a batch at a table: the completion's post-commit work - the exchange it
        // starts, the offer, the place's start - runs once that save commits, never before it (the page
        // runs it so: this is the flow it runs). The exchange here starts only after the caster's save
        // committed: as it starts, the stored character already carries the completion (the held AP
        // released with it, the pump paid)
        var alia = await CasterAsync(p => p.Pump = new PowerPump { Fatigue = true, Buys = PowerPumpBuys.Duration });
        var bo = await CharacterAsync("Bo", 43);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 4, 2));

        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "bolt",
            TargetId = bo.Id,
            Pump = 2,
            Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(outcome.Started, outcome.Message);
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual(0, alia.ActionPoints.Available, "the casting holds the round's AP");
        Assert.AreEqual(4, alia.ActionPoints.Locked, "the held AP is there to release");

        // The local clock's round: the completion and the save in one unit of work, as the page runs them
        var order = new List<string>();
        var stored = Services!.GetRequiredService<ICharacterDal>();
        var lockedAtStart = -1;
        _onExchangeStart = async _ =>
        {
            order.Add("exchange");
            // What the stored caster says as the exchange starts: the completion's release of the held AP
            // is saved with the caster, so its absence here is the save having committed before the start
            lockedAtStart = (await stored.GetCharacterAsync(alia.Id)).ActionPointLocked;
        };
        var unit = Services!.GetRequiredService<IUnitOfWork>();
        await unit.RunAsync(async () =>
        {
            CastTotal(alia, 12);
            bo = await Characters.FetchAsync(bo.Id);
            var done = await Completer.CompleteAsync(alia, action.Payload,
                new Dictionary<int, CharacterEdit> { [bo.Id] = bo });
            order.Add("completed");
            StringAssert.Contains(done!.Line, "completes");
            StringAssert.Contains(done.Line, "pumped", "the pump paid stays in the line");
            Assert.AreEqual(0, alia.ActionPoints.Locked, "the completion released the held AP");
            // The caster is saved in the same unit
            alia = await Characters.UpdateAsync(alia);
            order.Add("saved");
            // The unit has not committed yet: the exchange cannot have started
            Assert.IsFalse(order.Contains("exchange"), "the exchange hasn't started: the save hasn't committed");
        });
        await WaitForExchangesAsync(bo.Id);

        Assert.IsNotNull(Targeting.GetActiveInteractionForDefender(bo.Id), "the exchange starts");
        Assert.AreEqual(0, lockedAtStart,
            "the exchange starts only after the caster is saved: as it starts, the stored character carries the completion");
        Assert.IsTrue(order.IndexOf("exchange") > order.IndexOf("saved"),
            $"the exchange starts after the save: {string.Join(", ", order)}");
    }

    [TestMethod]
    public async Task AgentView_TheSchoolsReadFailing_ThePowersComeWithoutTheirAnySchoolDamage()
    {
        // The NPC agent's get_npc survives the schools' read failing: the sheet still comes, the powers
        // without their any-school colors (every power's damage type stands as its own), logged and never thrown
        var brigand = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            skillId: "anyblast", skillName: "Any Blast", name: "Brigand", npc: true,
            moreSkills: [("Life Mana", 5)]);

        // The character the sheet is built from is fetched first, and the fetch reads the schools once
        // for its pools: the powers list's read is the second one, and it is the one that fails
        _failSchoolReadFromCall = 2;
        var detail = await Services!.GetRequiredService<NpcAgentView>().GetNpcAsync(_tableId, brigand.Id);
        var power = detail.Powers!.Single(p => p.Id == "anyblast");
        Assert.IsNull(power.AnySchoolDamage, "the schools read failed: the power lists no any-school colors");
        Assert.AreEqual("Energy, 3 base", power.Damage, "the power's own damage type stands");
    }
}
