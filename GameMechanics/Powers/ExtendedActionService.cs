using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// The fields the GM sets for an extended action (design/POWERS.md "Extended actions", decision 25). The defaults
/// a new action starts with are <see cref="ExtendedActions.Defaults"/>.
/// </summary>
public sealed record ExtendedActionSettings
{
    public string Name { get; init; } = string.Empty;

    public ExtendedActionKind Kind { get; init; }

    /// <summary>The skills its steps may roll (names); empty: any skill the participant has.</summary>
    public List<string> Skills { get; init; } = [];

    /// <summary>The TV a step is rolled against (default <see cref="GameRules.StandardTV"/>).</summary>
    public int StepTV { get; init; } = GameRules.StandardTV;

    /// <summary>How much the step TV rises after each step taken (opposition; default 0).</summary>
    public int StepTVRise { get; init; } = 0;

    /// <summary>The action's TV: the outcome is SV = running AV - this (default <see cref="GameRules.StandardTV"/>).</summary>
    public int TV { get; init; } = GameRules.StandardTV;

    /// <summary>How long one step takes in game seconds (default 60, a minute).</summary>
    public int StepSeconds { get; init; } = GameRules.SecondsPerMinute;

    /// <summary>The pool costs of each step, paid by whoever takes it.</summary>
    public List<PowerPoolCost> StepCosts { get; init; } = [];

    /// <summary>The components each step uses up, from the stepping character's items.</summary>
    public List<PowerComponent> StepComponents { get; init; } = [];

    /// <summary>How much risk a failed step adds (default 1).</summary>
    public int RiskPerFailure { get; init; } = 1;

    /// <summary>How much risk each multiple of the power held adds (decisions 27 and 60; default 5, 0: the power
    /// adds no risk). A ritual begun from a power takes it from its <see cref="PowerRitual"/>.</summary>
    public int PowerPerRisk { get; init; } = 5;

    /// <summary>Whether the action's TV is hidden from players (default false).</summary>
    public bool HideTV { get; init; } = false;

    /// <summary>Whether a broken concentration ruins it; null: the kind's default (true for a ritual, false for
    /// the other kinds, <see cref="ExtendedActions.RuinedByBreakDefault"/>).</summary>
    public bool? RuinedByBreak { get; init; } = null;
}

/// <summary>
/// What a step is taken with: the skill rolled, the action's cost type and boost, the casting option that skips
/// the step's components for +1 TV (decision 60), and the power poured in (a ritual's, decision 59: an amount paid
/// with <see cref="PowerPaying.Pay"/>, pool null = FAT, Driving when FAT runs short).
/// </summary>
public sealed record ExtendedActionStepRequest
{
    /// <summary>The skill's name or id (one of the action's skills when it lists some).</summary>
    public string Skill { get; init; } = string.Empty;

    /// <summary>The step's action cost: 1 AP + 1 FAT, or 2 AP.</summary>
    public ActionCostType CostType { get; init; } = ActionCostType.OneAPOneFat;

    /// <summary>The boost: +1 AS per point, paid with the action's cost (as AP).</summary>
    public int Boost { get; init; } = 0;

    /// <summary>Skip this step's components for +1 TV (decision 60).</summary>
    public bool SkipComponents { get; init; } = false;

    /// <summary>The school (its id) the step costs' any-one-school mana (<c>mana:any</c>, decision 51) is paid from:
    /// the participant chooses ONE school for all of it, as a cast's <see cref="CastRequest.AnySchool"/>. Null: the one
    /// school that can pay it is chosen (refused asking which when none can or more than one can and none was named).</summary>
    public string? AnySchool { get; init; } = null;

    /// <summary>The power poured into the step (a ritual's; decision 59). Goes to the action's power held.</summary>
    public int Power { get; init; } = 0;

    /// <summary>The pool the power is paid from (a school's mana, <c>"mana:fire"</c>, or an outside source,
    /// <c>"source:&lt;id&gt;"</c> - stage 8b, all or nothing, never Driven); null: FAT.</summary>
    public string? PowerPool { get; init; } = null;

    /// <summary>How much VIT one Drive converts to FAT when FAT runs short (0: no Driving).</summary>
    public int DriveVitality { get; init; } = 0;

    /// <summary>At most how many Drive rolls the step makes in all.</summary>
    public int MaxDrives { get; init; } = 0;
}

/// <summary>What taking a step did: the table's log line, the step's SV and the action's running AV after it.</summary>
public sealed record ExtendedActionStepResult(string Message, int SuccessValue, int RunningAV);

/// <summary>
/// What an enchanting begins with (design/POWERS.md decision 24, "Built (stage 9)"): the item the power is
/// bound into (the caster's own), the feed (an outside source's id, null: the enchantment holds charges),
/// the recharge of a charged one, and the optional use override.
/// </summary>
public sealed record EnchantingRequest
{
    /// <summary>The item to enchant: the caster's own, loose or in a socket that isn't in use.</summary>
    public Guid ItemId { get; init; }

    /// <summary>The outside source the enchantment draws on (its id), or null: it holds charges.</summary>
    public string? SourceId { get; init; }

    /// <summary>How a charged enchantment's charges come back (never by default).</summary>
    public ItemPoolRecharge Recharge { get; init; } = ItemPoolRecharge.Never;

    /// <summary>How much comes back each <see cref="RechargeSeconds"/> (over time).</summary>
    public int RechargeAmount { get; init; }

    /// <summary>Every how many game seconds (over time).</summary>
    public int RechargeSeconds { get; init; }

    /// <summary>The source a charged enchantment's charges recharge from, or null.</summary>
    public string? RechargeSource { get; init; }

    /// <summary>How the bound power is used, overriding the power's lasting (null: it decides).</summary>
    public EnchantUse? Use { get; init; }
}

/// <summary>
/// Extended actions at a game table (design/POWERS.md "Extended actions: rituals, hacking and other long
/// undertakings", decision 25; stage 8a): the GM sets one up, characters at the table join it (holding its
/// concentration), and participants take steps - each a roll of a skill against the step TV whose SV adds to the
/// action's running AV - until the GM completes it (the outcome is SV = running AV - the action's TV, decision 26)
/// or abandons it, or a broken concentration ruins it (decision 28). Every change runs in one unit of work on the
/// stored characters and the action; the table's clock (<see cref="Time.TableTimeService"/>) settles broken
/// concentrations through <see cref="CheckBreaksAsync"/>.
/// </summary>
public class ExtendedActionService
{
    /// <summary>Who the GM's actions are logged under.</summary>
    public const string GmSource = "GM";

    private readonly IExtendedActionDal _actions;
    private readonly ITableDal _tables;
    private readonly ICharacterDal _characters;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly ICharacterItemDal _itemDal;
    private readonly IItemTemplateDal _itemTemplateDal;
    private readonly ItemManagementService _items;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IActivityLogService _activityLog;
    private readonly ITimeEventPublisher _publisher;
    private readonly ApplicationContext _applicationContext;
    private readonly IDiceRoller _dice;
    private readonly IChildDataPortal<EffectRecord> _effectPortal;
    private readonly PowerCastResolver _castResolver;
    private readonly PowerOfferTracker _offers;
    private readonly IEffectTemplateDal _templateDal;
    private readonly PowerPoolPayment _pools;
    private readonly IPowerSourceDal _sources;
    private readonly ILogger<ExtendedActionService> _logger;

    public ExtendedActionService(IExtendedActionDal actions, ITableDal tables, ICharacterDal characters,
        IDataPortal<CharacterEdit> characterPortal, ICharacterItemDal itemDal, IItemTemplateDal itemTemplateDal,
        ItemManagementService items, IUnitOfWork unitOfWork, IActivityLogService activityLog,
        ITimeEventPublisher publisher, ApplicationContext applicationContext, IDiceRoller dice,
        IChildDataPortal<EffectRecord> effectPortal, PowerCastResolver castResolver, PowerOfferTracker offers,
        IEffectTemplateDal templateDal, PowerPoolPayment pools, IPowerSourceDal sources,
        ILogger<ExtendedActionService> logger)
    {
        _actions = actions;
        _tables = tables;
        _characters = characters;
        _characterPortal = characterPortal;
        _itemDal = itemDal;
        _itemTemplateDal = itemTemplateDal;
        _items = items;
        _unitOfWork = unitOfWork;
        _activityLog = activityLog;
        _publisher = publisher;
        _applicationContext = applicationContext;
        _dice = dice;
        _effectPortal = effectPortal;
        _castResolver = castResolver;
        _offers = offers;
        _templateDal = templateDal;
        _pools = pools;
        _sources = sources;
        _logger = logger;
    }

    #region A line for the table's log

    /// <summary>A line for the table's activity log, with its source and whether it's the GM's only (a hidden
    /// NPC's is; <see cref="ActivityLogVisibility"/>).</summary>
    private sealed record LogLine(string Message, string Source, bool GmOnly,
        ActivityCategory Category = ActivityCategory.General);

    // One change's unit of work: the lines for the log, or why nothing was changed. The unit still commits what
    // the break check settled, so the lines are logged and then the refusal thrown
    private sealed record ChangeOutcome(List<LogLine>? Lines, string? Refusal)
    {
        public static ChangeOutcome Done(params LogLine[] lines) => new([.. lines], null);
        public static ChangeOutcome Refuse(string refusal, List<LogLine>? lines = null) => new(lines, refusal);
    }

    private sealed record StepOutcome(ExtendedActionStepResult? Result, List<LogLine>? Lines, string? Refusal,
        IReadOnlyList<string>? SourcesChanged = null)
    {
        public static StepOutcome Done(ExtendedActionStepResult result, List<LogLine> lines,
            IReadOnlyList<string>? sourcesChanged = null) => new(result, lines, null, sourcesChanged);
        public static StepOutcome Refuse(string refusal, List<LogLine>? lines = null) => new(null, lines, refusal);
    }

    #endregion

    #region Setting up and reading

    /// <summary>
    /// GM: sets up an extended action at the table (the rules are <see cref="ExtendedActions"/>). Returns the stored
    /// action with its id.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller doesn't run the table.</exception>
    /// <exception cref="InvalidOperationException"><see cref="ExtendedActions.SettingsRefusal"/> refuses it.</exception>
    public async Task<ExtendedAction> CreateAsync(Guid tableId, ExtendedActionSettings settings)
    {
        if (!await IsGmAsync(tableId))
            throw new UnauthorizedAccessException("Only the table's GM can set up an extended action.");
        if (ExtendedActions.SettingsRefusal(settings) is { } refusal)
            throw new InvalidOperationException(refusal);

        var table = await _tables.GetTableAsync(tableId);
        var action = new ExtendedAction
        {
            TableId = tableId,
            Name = settings.Name.Trim(),
            Kind = settings.Kind,
            Status = ExtendedActionStatus.Running,
            Skills = [.. settings.Skills.Select(s => s.Trim()).Where(s => s.Length > 0)],
            StepTV = settings.StepTV,
            StepTVRise = settings.StepTVRise,
            TV = settings.TV,
            StepSeconds = settings.StepSeconds,
            StepCosts = ExtendedActions.MergeStepCosts(settings.StepCosts),
            StepComponents = [.. settings.StepComponents],
            RiskPerFailure = settings.RiskPerFailure,
            PowerPerRisk = settings.PowerPerRisk,
            HideTV = settings.HideTV,
            RuinedByBreak = settings.RuinedByBreak ?? ExtendedActions.RuinedByBreakDefault(settings.Kind),
            StartedAtSeconds = CharacterChronicle.TableTime(table)
        };
        action = await _actions.AddAsync(action);
        Log(tableId, new LogLine($"{action.Name} is set up: a {ExtendedActions.KindWord(action.Kind)}.", GmSource, false));
        await PublishAsync(tableId);
        return action;
    }

    /// <summary>
    /// GM: changes the action's settings. The risk track is not one of them: what the steps added stands until
    /// the GM sets it with <see cref="SetRiskAsync"/>. Returns the stored action.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller doesn't run the table.</exception>
    /// <exception cref="InvalidOperationException">The settings are refused, or the action isn't running.</exception>
    public async Task<ExtendedAction> UpdateSettingsAsync(int actionId, ExtendedActionSettings settings)
    {
        var existing = await _actions.GetAsync(actionId);
        if (!await IsGmAsync(existing.TableId))
            throw new UnauthorizedAccessException("Only the table's GM can change an extended action.");
        if (ExtendedActions.SettingsRefusal(settings) is { } refusal)
            throw new InvalidOperationException(refusal);

        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var action = await _actions.GetAsync(actionId);
            var table = await _tables.GetTableAsync(action.TableId);
            var now = CharacterChronicle.TableTime(table);
            var lines = await HandleBreaksAsync(action, now);
            if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
                return ChangeOutcome.Refuse(notRunning, lines);

            action.Name = settings.Name.Trim();
            action.Kind = settings.Kind;
            action.Skills = [.. settings.Skills.Select(s => s.Trim()).Where(s => s.Length > 0)];
            action.StepTV = settings.StepTV;
            action.StepTVRise = settings.StepTVRise;
            action.TV = settings.TV;
            action.StepSeconds = settings.StepSeconds;
            action.StepCosts = ExtendedActions.MergeStepCosts(settings.StepCosts);
            action.StepComponents = [.. settings.StepComponents];
            action.RiskPerFailure = settings.RiskPerFailure;
            action.PowerPerRisk = settings.PowerPerRisk;
            action.HideTV = settings.HideTV;
            action.RuinedByBreak = settings.RuinedByBreak ?? ExtendedActions.RuinedByBreakDefault(settings.Kind);
            await _actions.UpdateAsync(action);
            return ChangeOutcome.Done(lines.ToArray());
        });
        await FinishChangeAsync(existing.TableId, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    /// <summary>
    /// GM: sets the action's risk track (decision 27): the settings don't carry it, so what the failed steps added
    /// stands until the GM sets it here. Refuses a negative amount. Returns the stored action.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller doesn't run the table.</exception>
    /// <exception cref="InvalidOperationException">The risk is negative.</exception>
    public async Task<ExtendedAction> SetRiskAsync(int actionId, int risk)
    {
        var existing = await _actions.GetAsync(actionId);
        if (!await IsGmAsync(existing.TableId))
            throw new UnauthorizedAccessException("Only the table's GM can set an extended action's risk.");
        if (risk < 0)
            throw new InvalidOperationException("The risk can't be negative.");

        await _unitOfWork.RunAsync(async () =>
        {
            var action = await _actions.GetAsync(actionId);
            action.Risk = risk;
            await _actions.UpdateAsync(action);
        });
        Log(existing.TableId, new LogLine($"The GM sets the risk of {existing.Name} to {risk}.", GmSource, true));
        await PublishAsync(existing.TableId);
        return await _actions.GetAsync(actionId);
    }

    /// <summary>
    /// GM: the table's extended actions, newest first, with everything (ended ones only with
    /// <paramref name="includeEnded"/>).
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller doesn't run the table.</exception>
    public async Task<List<ExtendedAction>> GetForTableAsync(Guid tableId, bool includeEnded = false)
    {
        // The table's GM, and its NPC agent (stage 12, design/NPC_AGENT_MCP.md "7. Powers": the agent acts for the
        // GM, so it sees the GM's view of the table's extended actions, the risk included)
        if (!await IsGmAsync(tableId) && ThreaPrincipal.AgentTableId(_applicationContext.User) != tableId)
            throw new UnauthorizedAccessException("Only the table's GM can see an extended action's details.");
        return await _actions.GetForTableAsync(tableId, includeEnded);
    }

    /// <summary>
    /// The table's running actions as the players see them: a copy with the action's TV left out when it's hidden,
    /// the risk (and its per-failure amount) zeroed, and the participants and steps of the NPCs the players can't
    /// see out of it. Never saved.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller may not read the table.</exception>
    public async Task<List<ExtendedAction>> GetForPlayersAsync(Guid tableId)
    {
        if (!await AccessChecks.CanReadTableAsync(_applicationContext, tableId))
            throw new UnauthorizedAccessException("Only those at the table can see its extended actions.");
        var running = await _actions.GetForTableAsync(tableId);

        // A hidden NPC's work is the GM's to show, so their participants and steps are out of the players' copy
        // too. Every character the actions name is read once (the answer cached for this call); a gone
        // character's entries are kept, as they are (nothing says they were hidden)
        var named = new List<int>();
        foreach (var action in running)
        {
            named.AddRange(action.Participants.Select(p => p.CharacterId));
            named.AddRange(action.Steps.Select(s => s.CharacterId));
            if (action.CalledCharacterId is int called)
                named.Add(called);
        }
        var hidden = new HashSet<int>();
        foreach (var characterId in named.Distinct())
        {
            try
            {
                var row = await _characters.GetCharacterAsync(characterId);
                if (row.IsNpc && !row.VisibleToPlayers)
                    hidden.Add(characterId);
            }
            catch (NotFoundException)
            {
                // The character is gone: its entries stay, by name as they are
            }
        }

        return [.. running.Select(a => ForPlayers(a, hidden))];
    }

    // A copy for the players' view: the TV out when hidden, the risk zeroed (the GM decides on it, decision 27),
    // and the participants and steps of the characters in <paramref name="hidden"/> out
    private static ExtendedAction ForPlayers(ExtendedAction action, HashSet<int> hidden)
    {
        var copy = DtoCopy.Clone(action);
        if (action.HideTV)
            copy.TV = 0;
        copy.Risk = 0;
        copy.RiskPerFailure = 0;
        copy.Participants = [.. copy.Participants.Where(p => !hidden.Contains(p.CharacterId))];
        copy.Steps = [.. copy.Steps.Where(s => !hidden.Contains(s.CharacterId))];
        // The step TV now still counts the steps taken out (it rises with every step), so ExtendedActions.StepTVNow
        // reads the same on the players' copy
        copy.StepTV += copy.StepTVRise * (action.Steps.Count - copy.Steps.Count);
        if (copy.CalledCharacterId is int called && hidden.Contains(called))
            copy.CalledCharacterId = null;
        return copy;
    }

    #endregion

    #region Joining and leaving

    /// <summary>
    /// A character at the table joins the action: the player for their own character, the GM for anyone at it.
    /// Joining ends the character's other concentration (as any action's does) and puts on them the action's
    /// sustained concentration (no drain); a character can be in only one running extended action at a time.
    /// Returns the stored action.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Neither the table's GM nor the character's player.</exception>
    /// <exception cref="InvalidOperationException">The join is refused (the action isn't running, the character
    /// is already in it or in another extended action, can't act, or isn't at the table).</exception>
    public async Task<ExtendedAction> JoinAsync(int actionId, int characterId)
    {
        var existing = await _actions.GetAsync(actionId);
        await RequireMayActAsync(existing.TableId, characterId, "join");

        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var action = await _actions.GetAsync(actionId);
            var table = await _tables.GetTableAsync(action.TableId);
            var now = CharacterChronicle.TableTime(table);
            var lines = await HandleBreaksAsync(action, now);
            if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
                return ChangeOutcome.Refuse(notRunning, lines);
            if (action.Participants.FirstOrDefault(p => p.CharacterId == characterId) is { } already)
                return ChangeOutcome.Refuse($"{already.Name} is already working on {action.Name}.", lines);

            var character = await _characterPortal.FetchAsync(characterId);
            if (!(await _tables.GetTableCharactersAsync(action.TableId)).Any(tc => tc.CharacterId == characterId))
                return ChangeOutcome.Refuse($"{character.Name} isn't at the table.", lines);
            var joined = await JoinCoreAsync(action, character, now, lines);
            if (joined.Refusal != null)
                return ChangeOutcome.Refuse(joined.Refusal!, lines);
            lines.Add(new LogLine($"{character.Name} joins {action.Name}.", GmSource,
                ActivityLogVisibility.HiddenFromPlayers(character)));
            return ChangeOutcome.Done(lines.ToArray());
        });
        await FinishChangeAsync(existing.TableId, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    // The join itself, shared with BeginRitualAsync (stage 8b), inside the caller's unit of work on the stored
    // action and the fetched character: the checks, the concentration (the character's other one ends, the
    // action's goes on) and the participation. No line is logged here; the caller adds its own.
    private async Task<ChangeOutcome> JoinCoreAsync(ExtendedAction action, CharacterEdit character, long now,
        List<LogLine> lines)
    {
        if (character.CurrentGameTimeSeconds < now)
            character.CurrentGameTimeSeconds = now;
        if (character.CannotActReason is { } cannotAct)
            return ChangeOutcome.Refuse($"{cannotAct}: {character.Name} can't join {action.Name}.", lines);
        if (character.GetConcentrationType() == ExtendedActions.ConcentrationType)
            return ChangeOutcome.Refuse($"{character.Name} is already taking part in another extended action.", lines);

        // Joining is an action's start: it ends the character's other concentration (the usual break of it)
        CombatService.EndConcentrationForAction(character, $"Joined {action.Name}");
        var state = new ConcentrationState
        {
            ConcentrationType = ExtendedActions.ConcentrationType,
            DeferredActionType = ExtendedActions.ConcentrationType,
            // The action's id, for the pages and the NPC agent to read back
            DeferredActionPayload = action.Id.ToString(CultureInfo.InvariantCulture),
            SpellName = ExtendedActions.ConcentrationName(action)
        };
        var effect = _effectPortal.CreateChild(EffectType.Concentration, ExtendedActions.ConcentrationName(action),
            null, (int?)null, state.Serialize());
        if (!character.Effects.AddEffect(effect))
            return ChangeOutcome.Refuse($"{character.Name} can't hold {action.Name}'s concentration.", lines);
        character = await character.SaveAsync();

        action.Participants.Add(new ExtendedActionParticipant
        {
            CharacterId = character.Id,
            Name = character.Name,
            ConcentrationId = effect.Id,
            JoinedAtSeconds = now
        });
        await _actions.UpdateAsync(action);
        return ChangeOutcome.Done(lines.ToArray());
    }

    /// <summary>
    /// Begins a ritual power as an extended action (design/POWERS.md decision 59; stage 8b): the character's
    /// player or the table's GM. The caster must be at a table, able to act and have the power, and the power must
    /// be a ritual (<see cref="PowerCasting.IsRitual"/>). A Self ritual's target is the caster; an Other ritual's
    /// target must be at the table, alive, and (for a player) one the players see, as a cast refuses it. Creates
    /// the action from the power - its name, its skill, its step settings from <see cref="PowerRitual"/>, its
    /// check TV, its pool costs and components as each step's - and the caster joins it at once, holding its
    /// concentration. Nothing else is paid to begin. Every join check runs before the action is saved, and a
    /// refusal of the join itself rolls the begin back: a failed begin leaves no action behind.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Neither the table's GM nor the caster's player.</exception>
    /// <exception cref="InvalidOperationException">The begin is refused (no table to begin at, the caster can't
    /// act, doesn't have the power or it isn't a ritual, the target isn't one, or the join refuses).</exception>
    public async Task<ExtendedAction> BeginRitualAsync(int casterId, string skillId, int? targetId)
    {
        var table = await _tables.GetTableForCharacterAsync(casterId)
            ?? throw new InvalidOperationException("There's no table to begin a ritual at.");
        await RequireMayActAsync(table.Id, casterId, "begin a ritual");

        int actionId = 0;
        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var caster = await _characterPortal.FetchAsync(casterId);
            var power = PowerCasting.Find(caster, skillId);
            if (power == null)
                return ChangeOutcome.Refuse($"{caster.Name} has no such power to begin.");
            if (!PowerCasting.IsRitual(power.Power))
                return ChangeOutcome.Refuse($"{power.Name} isn't a ritual: cast it as any power.");
            if (caster.CannotActReason is { } cannotAct)
                return ChangeOutcome.Refuse($"{cannotAct}: {caster.Name} can't begin {power.Name}.");
            // At a table everything is timed from the table's clock (a character's can lag it): the clock comes
            // up first, so the suppression check reads the cut-offs at the table's time (the third review's finding 3)
            var now = CharacterChronicle.TableTime(table);
            if (caster.CurrentGameTimeSeconds < now)
                caster.CurrentGameTimeSeconds = now;
            // Suppressed on the character (stage 11): a ritual begun from it can't be worked while suppressed.
            // The source is said by its name: what the character carries, and the library's for any it doesn't
            // (the third review's finding 6)
            if (PowerSuppression.Refusal(caster, power.Name, power.Power,
                    await PowerSuppression.MissingSourceNamesAsync(caster, power.Power, _sources.GetSourceAsync))
                    is { } suppressed)
                return ChangeOutcome.Refuse(suppressed);
            // The join's own check before the action is set up, so a refusal leaves no half-set-up action
            if (caster.GetConcentrationType() == ExtendedActions.ConcentrationType)
                return ChangeOutcome.Refuse($"{caster.Name} is already taking part in another extended action.");

            // Whom the ritual is for (rule 3): a Self ritual's is the caster; an Other ritual's must be at the
            // table and alive; an attack, area, chain or place ritual needs no character target - its outcome is
            // reported for the GM to apply
            var delivery = power.Power.Delivery.Kind;
            int? targetCharacterId = null;
            string? targetName = null;
            if (delivery == PowerDeliveryKind.Self)
            {
                targetCharacterId = caster.Id;
                targetName = caster.Name;
            }
            else if (delivery == PowerDeliveryKind.Other)
            {
                if (targetId is not int chosen)
                    return ChangeOutcome.Refuse($"{power.Name} reaches someone else: pick who it is begun for.");
                if (chosen == caster.Id)
                {
                    targetCharacterId = caster.Id;
                    targetName = caster.Name;
                }
                else
                {
                    // As a cast refuses a target (PowerCastingService): one not at the table, an unknown id and a
                    // hidden NPC (unless the caller is staff) are one refusal, so a player learns no names, and
                    // dead is checked only after them
                    var notHere = $"That character isn't at {caster.Name}'s table.";
                    if (!(await _tables.GetTableCharactersAsync(table.Id)).Any(tc => tc.CharacterId == chosen))
                        return ChangeOutcome.Refuse(notHere);
                    Character row;
                    try
                    {
                        row = await _characters.GetCharacterAsync(chosen);
                    }
                    catch (NotFoundException)
                    {
                        return ChangeOutcome.Refuse(notHere);
                    }
                    // The table's GM and its NPC agent (stage 12: the agent acts for the GM) may begin it for a hidden NPC
                    if (row.IsNpc && !row.VisibleToPlayers && !ThreaPrincipal.IsStaff(_applicationContext.User)
                        && ThreaPrincipal.AgentTableId(_applicationContext.User) != table.Id)
                        return ChangeOutcome.Refuse(notHere);
                    if (row.DiedAtGameTime != null)
                        return ChangeOutcome.Refuse($"{row.Name} is dead: {power.Name} can't be begun for them.");
                    targetCharacterId = row.Id;
                    targetName = row.Name;
                }
            }

            var ritual = power.Power.Ritual!;

            var action = new ExtendedAction
            {
                TableId = table.Id,
                Name = power.Name,
                Kind = ExtendedActionKind.Ritual,
                Status = ExtendedActionStatus.Running,
                Skills = [power.Skill.Name],
                StepTV = ritual.StepTV,
                StepTVRise = ritual.StepTVRise,
                TV = power.Power.Check.TV,
                StepSeconds = ritual.StepSeconds,
                StepCosts = ExtendedActions.MergeStepCosts(power.Power.PoolCosts),
                StepComponents = [.. power.Power.Requirements.Components],
                RiskPerFailure = ritual.RiskPerFailure,
                PowerPerRisk = ritual.PowerPerRisk,
                HideTV = false,
                RuinedByBreak = true,
                StartedAtSeconds = now,
                PowerSkillId = power.Skill.Id,
                LeaderId = caster.Id,
                TargetId = targetCharacterId,
                TargetName = targetName
            };
            var begun = await BeginTailAsync(action, caster, now);
            actionId = action.Id;
            return begun;
        });
        await FinishChangeAsync(table.Id, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    // The begin's tail shared by the ritual, the enchanting and the gem move (stage 8b, stage 9), inside the
    // caller's unit of work on the stored action and the fetched character: the character's clock up to the
    // table's first, the way cleared for the action's concentration - the join ends the character's other
    // concentration first (as any action's does), and it is a concentration effect standing in the way that
    // refuses the addition (ConcentrationBehavior.OnAdding), so the ending runs here and the way is checked:
    // a character the ending can't clear is refused before any action is saved - the action saved and its
    // leader joined at once, and the begin line logged. A refusal of the join itself throws inside the unit
    // of work so it rolls back: a failed begin leaves no action behind.
    private async Task<ChangeOutcome> BeginTailAsync(ExtendedAction action, CharacterEdit character, long now,
        string? note = null)
    {
        if (character.CurrentGameTimeSeconds < now)
            character.CurrentGameTimeSeconds = now;
        CombatService.EndConcentrationForAction(character, $"Joined {action.Name}");
        if (character.Effects.Any(e => e.EffectType == EffectType.Concentration))
            return ChangeOutcome.Refuse($"{character.Name} can't hold {action.Name}'s concentration.");
        await _actions.AddAsync(action);
        var lines = new List<LogLine>();
        var joined = await JoinCoreAsync(action, character, now, lines);
        if (joined.Refusal != null)
            // The join still refuses (its own checks, or the concentration's addition): throw inside the
            // unit of work so it rolls back - no action is left saved with no participant in it
            throw new InvalidOperationException(joined.Refusal);
        // A note (a gem move begun without its enchantment's skill, say) follows the begin line
        var line = ExtendedActions.BeginLine(action, character.Name);
        if (note is { Length: > 0 })
            line = $"{line} {note}";
        lines.Add(new LogLine(line, GmSource,
            ActivityLogVisibility.HiddenFromPlayers(character)));
        return ChangeOutcome.Done(lines.ToArray());
    }

    /// <summary>
    /// Begins an enchanting (design/POWERS.md decision 24; stage 9): the character's player or the table's GM
    /// binds a power - one that puts an effect on someone (<see cref="ItemEnchantments.PowerRefusal"/>) - into
    /// one of the caster's items, with its charges or an outside source. The caster must be at a table, able
    /// to act and have the power (its skill at level 1 or more), and the item must be the caster's own, a
    /// single one, not already enchanted and not in use; a charged enchantment's item must not already hold
    /// charges of its own, a source must exist, and an enchanting of the same item must not already be
    /// running at the table. It makes the extended action the way a ritual's is made
    /// (<see cref="BeginRitualAsync"/>, sharing its tail) - Kind Ritual, its one skill the power's, ruined by
    /// a broken concentration, the leader joining at once - and the step TV, rise, step time, risk per failure
    /// and power per risk come from the power's <see cref="PowerRitual"/> if it has them, else the
    /// <see cref="PowerRitual"/> defaults (8, 0, a minute, 1, 5); the action's TV is the power's own (its
    /// fixed-TV check's TV; the standard TV 8 if it has no fixed TV). Steps pour power exactly as a ritual's
    /// do. Completing it binds the enchantment into the item - or gives the leader the power's fail penalty,
    /// as a failed ritual does - instead of delivering the power's outcome (stage 8b's
    /// <see cref="DeliverRitualOutcomeAsync"/> is not run for it).
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Neither the table's GM nor the caster's player.</exception>
    /// <exception cref="InvalidOperationException">The begin is refused (no table to begin at, the caster can't
    /// act, doesn't have the power or it can't be bound, the item isn't the caster's or can't take the
    /// enchantment, the source doesn't exist, or the join refuses).</exception>
    public async Task<ExtendedAction> BeginEnchantingAsync(int casterId, string skillId, EnchantingRequest request)
    {
        var table = await _tables.GetTableForCharacterAsync(casterId)
            ?? throw new InvalidOperationException("There's no table to begin an enchanting at.");
        await RequireMayActAsync(table.Id, casterId, "begin an enchanting");

        int actionId = 0;
        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var caster = await _characterPortal.FetchAsync(casterId);
            var power = PowerCasting.Find(caster, skillId);
            if (power == null)
                return ChangeOutcome.Refuse($"{caster.Name} doesn't have that power at level 1 or more: it can't be bound into an item.");
            if (ItemEnchantments.PowerRefusal(power.Power) is { } notBound)
                return ChangeOutcome.Refuse(notBound);

            // The item, before anything changes
            CharacterItem item;
            try
            {
                item = await _itemDal.GetItemAsync(request.ItemId);
            }
            catch (NotFoundException)
            {
                return ChangeOutcome.Refuse("That item no longer exists.");
            }
            var itemName = ItemEnchantments.NameOf(item, item.Template);
            if (item.OwnerCharacterId != caster.Id)
                return ChangeOutcome.Refuse("That item doesn't belong to this character.");
            if (item.Template == null)
                return ChangeOutcome.Refuse($"{itemName} has no template any more: the GM fixes the item.");
            if (item.StackSize > 1)
                return ChangeOutcome.Refuse($"{itemName} is a stack of {item.StackSize}: only one item can be enchanted at a time.");
            if (item.Enchantment != null)
                return ChangeOutcome.Refuse($"{itemName} is already enchanted: the GM removes the enchantment first.");
            var owned = await _itemDal.GetCharacterItemsAsync(caster.Id);
            if (ItemSockets.IsInUse(item, owned))
                return ChangeOutcome.Refuse($"{itemName} is in use: it has to be loose, or in a socket of something put away, to be enchanted.");
            if (request.SourceId == null && item.Template.Pools.Find(ItemPoolKinds.Charges) != null)
                return ChangeOutcome.Refuse($"{itemName} already holds charges of its own.");

            // The feed and the recharge, refused before anything changes
            if (request.SourceId is { } source)
            {
                if (PowerSources.IdRefusal(source) is { } idRefusal)
                    return ChangeOutcome.Refuse(idRefusal);
                if (await _sources.GetSourceAsync(source) == null)
                    return ChangeOutcome.Refuse($"There's no outside source \"{source}\".");
            }
            else if (ItemPools.Refusal([new ItemPoolDefinition
                         {
                             Kind = ItemPoolKinds.Charges,
                             Max = 1,
                             Recharge = request.Recharge,
                             RechargeAmount = request.RechargeAmount,
                             RechargeSeconds = request.RechargeSeconds,
                             RechargeSource = request.RechargeSource
                         }]) is { } rechargeRefusal)
                return ChangeOutcome.Refuse(rechargeRefusal);

            if (caster.CannotActReason is { } cannotAct)
                return ChangeOutcome.Refuse($"{cannotAct}: {caster.Name} can't begin {power.Name}.");
            // At a table everything is timed from the table's clock (a character's can lag it): the clock comes
            // up first, so the suppression check reads the cut-offs at the table's time (the third review's finding 3)
            var now = CharacterChronicle.TableTime(table);
            if (caster.CurrentGameTimeSeconds < now)
                caster.CurrentGameTimeSeconds = now;
            // Suppressed on the character (stage 11): an enchanting begun from it can't be worked while suppressed.
            // The source is said by its name: what the character carries, and the library's for any it doesn't
            // (the third review's finding 6)
            if (PowerSuppression.Refusal(caster, power.Name, power.Power,
                    await PowerSuppression.MissingSourceNamesAsync(caster, power.Power, _sources.GetSourceAsync))
                    is { } suppressed)
                return ChangeOutcome.Refuse(suppressed);
            if (caster.GetConcentrationType() == ExtendedActions.ConcentrationType)
                return ChangeOutcome.Refuse($"{caster.Name} is already taking part in another extended action.");
            var running = await _actions.GetForTableAsync(table.Id);
            if (running.Any(a => a.Enchanting is { } e && e.ItemId == request.ItemId))
                return ChangeOutcome.Refuse($"{itemName} is already being enchanted.");

            var ritual = power.Power.Ritual ?? new PowerRitual();
            var action = new ExtendedAction
            {
                TableId = table.Id,
                Name = $"Enchanting: {power.Name} into {itemName}",
                Kind = ExtendedActionKind.Ritual,
                Status = ExtendedActionStatus.Running,
                Skills = [power.Skill.Name],
                StepTV = ritual.StepTV,
                StepTVRise = ritual.StepTVRise,
                TV = power.Power.Check.Kind == PowerCheckKind.FixedTV ? power.Power.Check.TV : GameRules.StandardTV,
                StepSeconds = ritual.StepSeconds,
                StepCosts = ExtendedActions.MergeStepCosts(power.Power.PoolCosts),
                StepComponents = [.. power.Power.Requirements.Components],
                RiskPerFailure = ritual.RiskPerFailure,
                PowerPerRisk = ritual.PowerPerRisk,
                HideTV = false,
                RuinedByBreak = true,
                StartedAtSeconds = now,
                PowerSkillId = power.Skill.Id,
                LeaderId = caster.Id,
                Enchanting = new ExtendedActionEnchanting
                {
                    ItemId = item.Id,
                    ItemName = itemName,
                    SkillId = power.Skill.Id,
                    SourceId = request.SourceId,
                    Recharge = request.Recharge,
                    RechargeAmount = request.RechargeAmount,
                    RechargeSeconds = request.RechargeSeconds,
                    RechargeSource = request.RechargeSource,
                    Use = request.Use
                }
            };
            var begun = await BeginTailAsync(action, caster, now);
            actionId = action.Id;
            return begun;
        });
        await FinishChangeAsync(table.Id, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    /// <summary>
    /// Begins moving an enchanted gem (design/POWERS.md decision 24; stage 9): every socket change of an
    /// enchanted item - setting it into a socket, taking it out, or moving it from one host to another - is
    /// this process, and the socket paths refuse it outside (<see cref="ItemEnchantments.SocketChangeRefusal"/>).
    /// <paramref name="toHostId"/> null: take it out to the inventory. The gem must be the character's and
    /// enchanted, not in a permanent socket, fitting the host asked for (or out of its socket), not already
    /// there, and neither the gem nor the new host in use (the stage's default: unequip first). The action is
    /// a crafting project named for the move - its skills the enchantment's power skill, resolved by id from
    /// the skill definitions (its definition gone, the action takes any skill the participant has - the GM can
    /// edit the skills, to narrow it or let someone else do it - and the begin line says so), the standard
    /// step settings, ruined by a broken concentration, no power - and the character joins at once and leads
    /// it, as a ritual's leader does.
    /// Completing it moves the gem (SV >= 0, the enchantment whole) or moves it and loses the enchantment
    /// (SV < 0); ruined or abandoned, nothing moves and the enchantment is whole.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Neither the table's GM nor the character's player.</exception>
    /// <exception cref="InvalidOperationException">The begin is refused (no table to move a gem at, the
    /// character can't act, the gem isn't the character's or can't be moved, or the join refuses).</exception>
    public async Task<ExtendedAction> BeginGemMoveAsync(int characterId, Guid gemId, Guid? toHostId)
    {
        var table = await _tables.GetTableForCharacterAsync(characterId)
            ?? throw new InvalidOperationException("There's no table to move a gem at.");
        await RequireMayActAsync(table.Id, characterId, "begin a gem move");

        int actionId = 0;
        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var character = await _characterPortal.FetchAsync(characterId);
            CharacterItem gem;
            try
            {
                gem = await _itemDal.GetItemAsync(gemId);
            }
            catch (NotFoundException)
            {
                return ChangeOutcome.Refuse("That gem no longer exists.");
            }
            var gemName = ItemEnchantments.NameOf(gem, gem.Template);
            if (gem.OwnerCharacterId != character.Id)
                return ChangeOutcome.Refuse("That gem doesn't belong to this character.");
            if (gem.Enchantment is not { } enchantment)
                return ChangeOutcome.Refuse($"{gemName} isn't enchanted: moving it is no longer the enchantment's process.");
            var gemTemplate = gem.Template;
            if (gemTemplate == null)
                return ChangeOutcome.Refuse($"{gemName} has no template any more: the GM fixes the item.");

            var owned = await _itemDal.GetCharacterItemsAsync(character.Id);
            var fromHost = ItemSockets.HostOf(gem, owned);
            if (fromHost != null && ItemSockets.IsPermanent(fromHost.Template, ItemSockets.KindOf(gemTemplate)))
                return ChangeOutcome.Refuse($"{gemName} is set in a socket for good: nothing takes it out, not even the enchantment's process.");
            // The host asked for: it fits the gem (or the gem comes out to the inventory), and isn't already there
            CharacterItem? host = null;
            if (toHostId is { } targetId)
            {
                host = owned.FirstOrDefault(i => i.Id == targetId);
                if (host == null || host.OwnerCharacterId != character.Id)
                    return ChangeOutcome.Refuse("That socket doesn't belong to this character.");
                var hostTemplate = host.Template;
                if (hostTemplate == null)
                    return ChangeOutcome.Refuse($"{ItemEnchantments.NameOf(host, null)} has no template any more: the GM fixes it.");
                if (targetId == gem.ContainerItemId)
                    return ChangeOutcome.Refuse($"{gemName} is already in that socket.");
                var socketed = await _itemDal.GetContainerContentsAsync(host.Id);
                if (ItemSockets.Refusal(host, hostTemplate, gem, gemTemplate, socketed) is { } noFit)
                    return ChangeOutcome.Refuse(noFit);
            }
            else if (fromHost == null)
                // Not in a socket to take out of: loose, equipped, or in a container that isn't a host (a bag)
                return ChangeOutcome.Refuse($"{gemName} isn't set in anything.");
            // Neither the gem nor the new host in use (the stage's default: unequip first)
            if (ItemSockets.IsInUse(gem, owned))
                return ChangeOutcome.Refuse($"{gemName} is in use: unequip it (or what holds it) first.");
            if (host != null && ItemSockets.IsInUse(host, owned))
                return ChangeOutcome.Refuse($"{ItemEnchantments.NameOf(host, host.Template)} is in use: unequip it first.");
            if (character.GetConcentrationType() == ExtendedActions.ConcentrationType)
                return ChangeOutcome.Refuse($"{character.Name} is already taking part in another extended action.");
            var running = await _actions.GetForTableAsync(table.Id);
            if (running.Any(a => a.GemMove is { } m && m.GemId == gemId))
                return ChangeOutcome.Refuse($"{gemName} is already being moved.");

            // The enchantment's power skill, by id from the skill definitions the character was fetched
            // with (the GM can edit the action's skills to let someone else do it); its definition gone, the
            // action takes no skill of its own - any skill the participant has (the GM can narrow it) - and
            // the begin line says so
            var skillName = character.SkillDefinitions.FirstOrDefault(s => s.Id == enchantment.SkillId)?.Name;
            var fromHostName = fromHost == null ? null : ItemEnchantments.NameOf(fromHost, fromHost.Template);
            var toHostName = host == null ? null : ItemEnchantments.NameOf(host, host.Template);
            var now = CharacterChronicle.TableTime(table);
            var action = new ExtendedAction
            {
                TableId = table.Id,
                Name = toHostId.HasValue
                    ? $"Moving {gemName} to {toHostName}"
                    : $"Taking {gemName} out of {fromHostName ?? "its socket"}",
                Kind = ExtendedActionKind.Craft,
                Status = ExtendedActionStatus.Running,
                Skills = skillName == null ? [] : [skillName],
                StepTV = GameRules.StandardTV,
                StepTVRise = 0,
                TV = GameRules.StandardTV,
                StepSeconds = GameRules.SecondsPerMinute,
                RiskPerFailure = 1,
                PowerPerRisk = 0,
                HideTV = false,
                RuinedByBreak = true,
                StartedAtSeconds = now,
                LeaderId = character.Id,
                GemMove = new ExtendedActionGemMove
                {
                    GemId = gem.Id,
                    GemName = gemName,
                    FromHostId = fromHost?.Id,
                    FromHostName = fromHostName,
                    ToHostId = toHostId,
                    ToHostName = toHostName
                }
            };
            var begun = await BeginTailAsync(action, character, now,
                skillName == null
                    ? "Its enchantment's skill is no longer defined: any skill will do for the steps (the GM can edit them)."
                    : null);
            actionId = action.Id;
            return begun;
        });
        await FinishChangeAsync(table.Id, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    /// <summary>
    /// A participant leaves: their concentration comes off, with no interruption penalty. On an action a broken
    /// concentration would ruin (decision 28), leaving before it ends ruins it (<see cref="ExtendedActions.LeavingRuins"/>
    /// says so, for the leaving screen's warning); otherwise they just leave. Returns the stored action.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Neither the table's GM nor the character's player.</exception>
    /// <exception cref="InvalidOperationException">The leave is refused (the action isn't running, or the character
    /// isn't in it).</exception>
    public async Task<ExtendedAction> LeaveAsync(int actionId, int characterId)
    {
        var existing = await _actions.GetAsync(actionId);
        await RequireMayActAsync(existing.TableId, characterId, "leave");

        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var action = await _actions.GetAsync(actionId);
            var table = await _tables.GetTableAsync(action.TableId);
            var now = CharacterChronicle.TableTime(table);
            var lines = await HandleBreaksAsync(action, now);
            if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
                return ChangeOutcome.Refuse(notRunning, lines);

            CharacterEdit character;
            try
            {
                character = await _characterPortal.FetchAsync(characterId);
            }
            catch (Exception ex) when (IsGone(ex))
            {
                return ChangeOutcome.Refuse($"There's no character {characterId}.", lines);
            }
            var participant = action.Participants.FirstOrDefault(p => p.CharacterId == characterId);
            if (participant == null)
                return ChangeOutcome.Refuse($"{character.Name} isn't working on {action.Name}.", lines);

            if (character.CurrentGameTimeSeconds < now)
                character.CurrentGameTimeSeconds = now;
            // The action ending isn't an interruption: the concentration comes off with no penalty
            character.Effects.RemoveEffect(participant.ConcentrationId, interruptionPenalty: false);
            character.LastConcentrationResult = null;
            character = await character.SaveAsync();
            action.Participants.Remove(participant);

            var hidden = ActivityLogVisibility.HiddenFromPlayers(character);
            if (action.RuinedByBreak)
            {
                action.Status = ExtendedActionStatus.Ruined;
                action.EndedAtSeconds = now;
                lines.Add(new LogLine(ExtendedActions.RuinLine(action, $"{participant.Name} left"), GmSource, hidden));
                if (ExtendedActions.BacklashLine(action) is { } backlash)
                    lines.Add(new LogLine(backlash, GmSource, true));
                await RemoveConcentrationsAsync(action, now);
            }
            else
            {
                lines.Add(new LogLine($"{participant.Name} leaves {action.Name}.", GmSource, hidden));
            }
            await _actions.UpdateAsync(action);
            return ChangeOutcome.Done(lines.ToArray());
        });
        await FinishChangeAsync(existing.TableId, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    #endregion

    #region Steps

    /// <summary>
    /// A participant takes a step, from the Play page: the player of the character (or its table's agent, or staff).
    /// The GM rolls for a character with <see cref="RollStepForAsync"/>.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller may not change the character.</exception>
    /// <exception cref="InvalidOperationException">The step is refused (<see cref="ExtendedActions.StepRefusal"/>,
    /// the components not to hand, or the action isn't running).</exception>
    public async Task<ExtendedActionStepResult> TakeStepAsync(int actionId, int characterId, ExtendedActionStepRequest request)
    {
        var existing = await _actions.GetAsync(actionId);
        if (!await AccessChecks.CanAccessCharacterAsync(_applicationContext, characterId, write: true))
            throw new UnauthorizedAccessException("Only the character's player or the table's GM can take a step.");
        return await RunStepAsync(actionId, characterId, request, byGm: false, existing.TableId);
    }

    /// <summary>
    /// GM: rolls a step for a participant (as a called roll's GM roller, decision 29): without a boost for a
    /// player's character, with one for an NPC.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller doesn't run the table.</exception>
    /// <exception cref="InvalidOperationException">The step is refused, as <see cref="TakeStepAsync"/> refuses it.</exception>
    public async Task<ExtendedActionStepResult> RollStepForAsync(int actionId, int characterId, ExtendedActionStepRequest request)
    {
        var existing = await _actions.GetAsync(actionId);
        if (!await IsGmAsync(existing.TableId))
            throw new UnauthorizedAccessException("Only the table's GM can roll a step for a character.");
        return await RunStepAsync(actionId, characterId, request, byGm: true, existing.TableId);
    }

    private async Task<ExtendedActionStepResult> RunStepAsync(int actionId, int characterId,
        ExtendedActionStepRequest request, bool byGm, Guid tableId)
    {
        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var action = await _actions.GetAsync(actionId);
            var table = await _tables.GetTableAsync(action.TableId);
            var now = CharacterChronicle.TableTime(table);
            var lines = await HandleBreaksAsync(action, now);
            if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
                return StepOutcome.Refuse(notRunning, lines);

            CharacterEdit character;
            try
            {
                character = await _characterPortal.FetchAsync(characterId);
            }
            catch (Exception ex) when (IsGone(ex))
            {
                return StepOutcome.Refuse($"There's no character {characterId}.", lines);
            }
            var participant = action.Participants.FirstOrDefault(p => p.CharacterId == characterId);
            if (participant == null)
                return StepOutcome.Refuse($"{character.Name} isn't working on {action.Name}.", lines);
            // As a called roll's GM roller: the GM rolls for a player's character without a boost
            if (byGm && !character.IsNpc && request.Boost > 0)
                return StepOutcome.Refuse("The GM rolls for a player's character without a boost.", lines);

            // At a table everything is timed from the table's clock (a character's can lag it). The step's
            // suppression check reads it (a source's cut-off runs on the clock), so it comes first (the third
            // review's finding 3)
            if (character.CurrentGameTimeSeconds < now)
                character.CurrentGameTimeSeconds = now;

            // The step of a power begun from it (a ritual's, an enchanting's; stage 11): the power suppressed on
            // the character can't be worked on - the step is refused before anything is paid. A participant who
            // doesn't have the power (a helper stepping with a skill of their own) has none of its to be suppressed.
            // The source is said by its name: what the character carries, and the library's for any it doesn't
            // (the third review's finding 6)
            if (action.PowerSkillId is { Length: > 0 } powerSkillId
                && PowerCasting.Find(character, powerSkillId) is { } stepPower
                && PowerSuppression.Refusal(character, stepPower.Name, stepPower.Power,
                    await PowerSuppression.MissingSourceNamesAsync(character, stepPower.Power, _sources.GetSourceAsync))
                    is { } suppressed)
                return StepOutcome.Refuse(suppressed, lines);

            // The step's payment, planned the one way (PowerPoolPayment): its pool costs - a school's mana and an
            // outside source together, two on one pool one cost of the sum - and the power poured in from an
            // outside source (all or nothing; FAT and mana power is paid by PowerPaying below). Its refusal is the
            // step's, checked before the roll and before anything is paid (as a cast's pools are)
            PoolPayment? payment = null;
            var spends = ExtendedActions.StepSpends(action, request, character);
            if (spends.Count > 0)
            {
                try
                {
                    payment = await _pools.PlanAsync(character, table, now, spends, action.Name);
                }
                catch (InvalidOperationException ex)
                {
                    // A source the step draws on no longer exists (the GM deleted it): the step is refused, as a cast's is
                    return StepOutcome.Refuse(ex.Message, lines);
                }
            }
            if (ExtendedActions.StepRefusal(action, participant, character, request, now, payment) is { } refusal)
                return StepOutcome.Refuse(refusal, lines);

            var skill = SkillCheckContext.Find(character, request.Skill.Trim())!;
            var skipped = request.SkipComponents && ExtendedActions.HasComponents(action);
            var tv = ExtendedActions.StepTVNow(action, skipped);
            // The multiple-action penalty is read before the action is paid, as any action reads it
            var penalty = ActionAbilityScore.MultipleActionPenalty(character);
            var abilityScore = skill.AbilityScore + request.Boost + penalty;

            // The components, found and checked before anything is paid (the refusal offers the skip, +1 TV)
            var components = skipped ? new Dictionary<int, int>() : ExtendedActions.Components(action);
            var componentItems = new List<CharacterItem>();
            if (components.Count > 0)
            {
                var owned = await _itemDal.GetCharacterItemsAsync(character.Id);
                // In use: equipped, or socketed in something (a gem in a sword is never a component), as a cast's are
                var inUse = ItemSockets.InUse(owned).Select(i => i.Id).ToHashSet();
                foreach (var item in owned
                             .Where(i => !inUse.Contains(i.Id) && ItemSockets.HostOf(i, owned) == null
                                         && components.ContainsKey(i.ItemTemplateId) && i.StackSize > 0))
                    // A component that holds other items isn't used up (its contents would be left nowhere)
                    if ((await _itemDal.GetContainerContentsAsync(item.Id)).Count == 0)
                        componentItems.Add(item);
                var onHand = componentItems.GroupBy(i => i.ItemTemplateId).ToDictionary(g => g.Key, g => g.Sum(i => i.StackSize));
                var missing = new List<string>();
                foreach (var c in components.Where(c => onHand.GetValueOrDefault(c.Key) < c.Value))
                    missing.Add($"{c.Value} {await TemplateNameAsync(c.Key)}");
                if (missing.Count > 0)
                    return StepOutcome.Refuse($"{character.Name} doesn't have {string.Join(", ", missing)} to hand: " +
                                              $"skip the components (+{GameRules.PowerOptionTV} TV).", lines);
            }

            // Paid whatever the roll (decision 3): the action's cost and boost (an action, as any action's - but it
            // does not end the participant's own extended action concentration), then the step's payment (its pool
            // costs and the power poured in from an outside source, as planned above), then the power paid in mana
            // or FAT, then the components
            CombatService.Charge(character, ActionCost.For(request.CostType, request.Boost));
            IReadOnlyList<string> sourcesChanged = [];
            if (payment != null)
                sourcesChanged = await payment.PayAsync();
            // Power from an outside source is all or nothing (the plan's Refusal checked it; no Drive: Drive only
            // turns VIT into FAT); mana and FAT power goes through PowerPaying as before
            var fromSource = request.Power > 0 && PowerPools.SourceOf(request.PowerPool ?? string.Empty) != null;
            PowerPaid paid = new(0, 0, []);
            if (request.Power > 0 && !fromSource)
                paid = PowerPaying.Pay(character, request.Power, request.PowerPool, request.DriveVitality,
                    request.MaxDrives, drivesBefore: 0, _dice, _effectPortal);
            var powerAdded = paid.Amount + (fromSource ? request.Power : 0);
            var powerSourceName = fromSource ? payment!.SourceNameOf(request.PowerPool!) : null;
            foreach (var (templateId, needed) in components)
            {
                var left = needed;
                foreach (var item in componentItems.Where(i => i.ItemTemplateId == templateId))
                {
                    if (left <= 0)
                        break;
                    var take = Math.Min(left, item.StackSize);
                    item.StackSize -= take;
                    left -= take;
                    var used = await _items.UpdateItemAsync(character.Id, item);
                    if (!used.Success)
                        // Not a refusal once paying has begun: it fails the unit of work, so nothing paid stays
                        throw new InvalidOperationException(used.ErrorMessage ?? $"{action.Name}'s components couldn't be used up.");
                }
            }

            // The roll: AS + 4dF+ vs the step's TV; the SV, good or bad, joins the running AV (decision 26)
            var roll = _dice.Roll4dFPlus();
            var sv = abilityScore + roll - tv;
            action.Steps.Add(new ExtendedActionStep
            {
                CharacterId = characterId,
                CharacterName = character.Name,
                Skill = skill.Name,
                AbilityScore = abilityScore,
                Roll = roll,
                TV = tv,
                SV = sv,
                AtSeconds = now,
                SkippedComponents = skipped,
                PowerAdded = powerAdded,
                PowerSourceName = powerSourceName,
                ByGm = byGm
            });
            action.RunningAV += sv;
            var oldPowerHeld = action.PowerHeld;
            var oldSourcePowerHeld = action.SourcePowerHeld;
            action.PowerHeld += powerAdded;
            action.SourcePowerHeld += fromSource ? request.Power : 0;
            // The risk the power held adds (decisions 27 and 60): every time it passes another multiple of
            // PowerPerRisk (outside-source power counted twice), as well as the failed step's RiskPerFailure
            var powerRiskRise = ExtendedActions.PowerRiskRise(oldPowerHeld, oldSourcePowerHeld,
                action.PowerHeld, action.SourcePowerHeld, action.PowerPerRisk);
            if (powerRiskRise > 0)
                action.Risk += powerRiskRise;
            if (sv < 0)
                action.Risk += action.RiskPerFailure;
            participant.LastStepAtSeconds = now;
            if (action.CalledCharacterId == characterId)
                action.CalledCharacterId = null;

            character = await character.SaveAsync();
            await _actions.UpdateAsync(action);

            // The step TV is always shown (only the action's final TV can be hidden); the risk is the GM's (decision 27)
            var message = ExtendedActions.StepLine(action, character.Name, skill.Name, abilityScore, roll, tv, sv,
                powerAdded, skipped, action.RunningAV, powerSourceName);
            lines.Add(new LogLine(message, byGm ? GmSource : character.Name,
                ActivityLogVisibility.HiddenFromPlayers(character), ActivityCategory.Action));
            // One risk line: a failed step and the power held raising the risk together is the one line, the
            // power's ("The risk of X is N (power held P).")
            if (powerRiskRise > 0)
                lines.Add(new LogLine($"The risk of {action.Name} is {action.Risk} (power held {ExtendedActions.RiskPower(action.PowerHeld, action.SourcePowerHeld)}).",
                    GmSource, true, ActivityCategory.Action));
            else if (sv < 0 && action.Risk > 0)
                lines.Add(new LogLine($"The risk of {action.Name} is {action.Risk}.", GmSource, true, ActivityCategory.Action));
            return StepOutcome.Done(new ExtendedActionStepResult(message, sv, action.RunningAV), lines, sourcesChanged);
        });
        await FinishChangeAsync(tableId, outcome.Lines, outcome.Refusal);
        // A limited source's amount went down: the pages follow its amount, as they do a cast's
        if (outcome.SourcesChanged is { Count: > 0 })
            await PublishSourceChangesAsync(tableId);
        return outcome.Result!;
    }

    /// <summary>
    /// GM: calls on a participant to take their next step (decision 29): the action records whose step it is,
    /// cleared when that character steps, and counts the call (<see cref="ExtendedAction.CallCount"/>: each new
    /// call raises it, so a key built on it changes only when the GM makes a new call). A null
    /// <paramref name="characterId"/> clears the call.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller doesn't run the table.</exception>
    /// <exception cref="InvalidOperationException">The action isn't running, or the character isn't in it.</exception>
    public async Task<ExtendedAction> CallStepAsync(int actionId, int? characterId)
    {
        var existing = await _actions.GetAsync(actionId);
        if (!await IsGmAsync(existing.TableId))
            throw new UnauthorizedAccessException("Only the table's GM can call for a step.");

        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var action = await _actions.GetAsync(actionId);
            var table = await _tables.GetTableAsync(action.TableId);
            var now = CharacterChronicle.TableTime(table);
            var lines = await HandleBreaksAsync(action, now);
            if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
                return ChangeOutcome.Refuse(notRunning, lines);

            if (characterId is int id)
            {
                var participant = action.Participants.FirstOrDefault(p => p.CharacterId == id);
                if (participant == null)
                    return ChangeOutcome.Refuse($"Character {id} isn't working on {action.Name}.", lines);
                action.CalledCharacterId = id;
                // Task C finding 6: every new call raises the count, so a key built on it (the turn watcher's
                // CalledStep key) changes only when the GM makes a new call - not when a step is taken
                action.CallCount++;
                lines.Add(new LogLine($"The GM calls for {participant.Name}'s step in {action.Name}.", GmSource,
                    await HiddenAsync(id)));
            }
            else
            {
                action.CalledCharacterId = null;
            }
            await _actions.UpdateAsync(action);
            return ChangeOutcome.Done(lines.ToArray());
        });
        await FinishChangeAsync(existing.TableId, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    #endregion

    #region Ending

    /// <summary>
    /// GM: completes the running action. The outcome is SV = running AV - the action's TV (decision 26); the
    /// participants' concentrations come off (no penalty). A ritual begun from a power (stage 8b) delivers its
    /// outcome as the power's; any other action's outcome is reported for the GM to apply. Returns the stored action.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller doesn't run the table.</exception>
    /// <exception cref="InvalidOperationException">The action isn't running.</exception>
    public async Task<ExtendedAction> CompleteAsync(int actionId)
    {
        var existing = await _actions.GetAsync(actionId);
        if (!await IsGmAsync(existing.TableId))
            throw new UnauthorizedAccessException("Only the table's GM can complete an extended action.");
        return await CompleteCoreAsync(actionId, null);
    }

    /// <summary>
    /// The action's leader completes it (stage 8b, rule 5; stage 9's enchanting and gem move likewise): the
    /// character's player, and only the leader. A ritual's outcome is the cast's, delivered as the GM's
    /// completion delivers it; an enchanting binds and a gem move moves (stage 9). Returns the stored action.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller can't act for the character.</exception>
    /// <exception cref="InvalidOperationException">The action isn't running, the character isn't its leader,
    /// or it is no longer taking part in it.</exception>
    public async Task<ExtendedAction> CompleteAsLeaderAsync(int actionId, int characterId)
    {
        if (!await AccessChecks.CanAccessCharacterAsync(_applicationContext, characterId, write: true))
            throw new UnauthorizedAccessException("Only the ritual's leader can complete it.");
        return await CompleteCoreAsync(actionId, characterId);
    }

    // The completion itself, shared by the GM's CompleteAsync and the leader's CompleteAsLeaderAsync (stage 8b).
    // `leaderCompleting` null: the GM; a character id: the leader, who must be the action's leader. A ritual begun
    // from a power delivers its outcome as the power's (rule 5); any other action just reports (stage 8a).
    private async Task<ExtendedAction> CompleteCoreAsync(int actionId, int? leaderCompleting)
    {
        var existing = await _actions.GetAsync(actionId);
        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var action = await _actions.GetAsync(actionId);
            var table = await _tables.GetTableAsync(action.TableId);
            var now = CharacterChronicle.TableTime(table);
            var lines = await HandleBreaksAsync(action, now);
            if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
                return ChangeOutcome.Refuse(notRunning, lines);
            if (leaderCompleting is int leaderId)
            {
                if (action.LeaderId is null)
                    return ChangeOutcome.Refuse($"{action.Name} has no leader: only the GM can complete it.", lines);
                if (action.LeaderId != leaderId)
                    return ChangeOutcome.Refuse($"Only {await LeaderNameAsync(action)} can complete {action.Name}.", lines);
                // A leader who left the action, or whose concentration dropped them from it, can't complete it
                if (!action.Participants.Any(p => p.CharacterId == leaderId))
                    return ChangeOutcome.Refuse($"{await LeaderNameAsync(action)} is no longer taking part in {action.Name}.", lines);
            }

            action.Status = ExtendedActionStatus.Completed;
            action.EndedAtSeconds = now;
            action.OutcomeSV = ExtendedActions.OutcomeSV(action);

            // The ritual's own concentration comes off first (the action ending isn't an interruption), so a
            // sustained power's fresh concentration can go on the leader. A ritual begun from a power (stage 8b,
            // rule 5) then delivers its outcome as the cast's; any other action just reports (stage 8a)
            await RemoveConcentrationsAsync(action, now);
            List<string>? what = null;
            var completionGmOnly = action.HideTV;
            string? line = null;
            if (action.Enchanting != null)
            {
                // An enchanting binds the power into the item instead of delivering the power's outcome
                // (stage 9); the lines are the enchanting's own
                var delivery = await CompleteEnchantingAsync(action, now);
                completionGmOnly = completionGmOnly || delivery.GmOnly;
                line = delivery.Line;
            }
            else if (action.GemMove != null)
            {
                // A gem move's completion is the move itself (stage 9), the enchantment risking with it
                var delivery = await CompleteGemMoveAsync(action, now);
                completionGmOnly = completionGmOnly || delivery.GmOnly;
                line = delivery.Line;
            }
            else if (action.PowerSkillId is { Length: > 0 })
            {
                var delivery = await DeliverRitualOutcomeAsync(action, now);
                what = delivery.Parts;
                // A hidden NPC leader's or target's completion is the GM's line only, as its offer is
                completionGmOnly = completionGmOnly || delivery.GmOnly;
                // The GM's eyes only (the third review's finding 2): the delivery's GM notes (a dispel's "still
                // sustains"), each its own GM-only line
                foreach (var note in delivery.GmNotes ?? [])
                    lines.Add(new LogLine(note, GmSource, true));
            }
            line ??= action.PowerSkillId is { Length: > 0 }
                ? ExtendedActions.RitualCompleteLine(action, what)
                : ExtendedActions.CompleteLine(action);

            await _actions.UpdateAsync(action);
            // A hidden TV's completion is the GM's line only (the players never see the TV)
            lines.Add(new LogLine(line, GmSource, completionGmOnly));
            return ChangeOutcome.Done(lines.ToArray());
        });
        await FinishChangeAsync(existing.TableId, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    // The leader's name for the completion refusal lines: from the participants, else the character row, else a
    // generic (a leader gone from the table is still the one whose ritual it is)
    private async Task<string> LeaderNameAsync(ExtendedAction action)
    {
        if (action.Participants.FirstOrDefault(p => p.CharacterId == action.LeaderId) is { } p)
            return p.Name;
        if (action.LeaderId is int id)
        {
            try
            {
                return (await _characters.GetCharacterAsync(id)).Name;
            }
            catch (NotFoundException)
            {
                // gone: the generic stands
            }
        }
        return "the leader";
    }

    // What a ritual's completion delivers (stage 8b, rule 5): the parts of the completion line, or null when the
    // outcome is reported for the GM (rule 3: an attack, area, chain or place delivery, or a check against the
    // target's defense or resistance; or the leader, the power or the target gone, dead or off the table),
    // whether the completion line is the GM's only (a hidden NPC leader's or target's is, as its offer is), and
    // the notes for the GM's eyes only (the third review's finding 2: a dispel's "still sustains", as GM-only
    // lines, never in the completion line the players see)
    private sealed record RitualDelivery(List<string>? Parts, bool GmOnly, IReadOnlyList<string>? GmNotes = null);

    // A ritual begun from a power (stage 8b, rule 5): the outcome is the cast's roll stand-in - SV = running AV -
    // TV - and the power poured in is the action's power held. The leader (the caster, as stored) is loaded here
    // and the power found with it; gone or without the power, the outcome is reported for the GM as stage 8a does.
    // A hidden NPC leader's completion line is the GM's only on every path - landed, offered, failed and reported
    // for the GM - as its target's is (the stored row's IsNpc and VisibleToPlayers when the leader couldn't be
    // loaded, ActivityLogVisibility.HiddenFromPlayers when it could).
    private async Task<RitualDelivery> DeliverRitualOutcomeAsync(ExtendedAction action, long now)
    {
        CharacterEdit leader;
        bool leaderHidden;
        try
        {
            leader = await _characterPortal.FetchAsync(action.LeaderId!.Value);
            leaderHidden = ActivityLogVisibility.HiddenFromPlayers(leader);
        }
        catch (Exception ex) when (IsGone(ex))
        {
            // the leader is gone: the GM applies the outcome, as stage 8a reports - the stored row says whether
            // the players could see it
            return new RitualDelivery(null, await HiddenAsync(action.LeaderId!.Value));
        }
        var power = PowerCasting.Find(leader, action.PowerSkillId!);
        if (power == null)
            return new RitualDelivery(null, leaderHidden); // the leader no longer has the power: the GM applies the outcome

        var settings = power.Power;
        if (!PowerCasting.RitualDelivers(settings))
            return new RitualDelivery(null, leaderHidden); // rule 3: an attack, area, chain or place, or a check against the target's defense

        // Whom it's for: a Self ritual's (or one begun for its own leader) is the leader; someone else's target
        // must still be at the table and alive, or the outcome is reported for the GM
        var targetId = action.TargetId ?? leader.Id;
        var self = targetId == leader.Id;
        Character? targetRow = null;
        // A hidden NPC's lines are the GM's only, whether it was hidden at the begin or became one since
        var targetHidden = self && leaderHidden;
        if (!self)
        {
            // The target left the table since the begin: the GM applies the outcome, as for a gone one
            if (!(await _tables.GetTableCharactersAsync(action.TableId)).Any(tc => tc.CharacterId == targetId))
                return new RitualDelivery(null, leaderHidden);
            try
            {
                targetRow = await _characters.GetCharacterAsync(targetId);
            }
            catch (NotFoundException)
            {
                return new RitualDelivery(null, leaderHidden); // the target is gone: the GM applies the outcome
            }
            if (targetRow.DiedAtGameTime != null)
                return new RitualDelivery(null, leaderHidden); // the target died since: the GM applies the outcome
            targetHidden = targetRow.IsNpc && !targetRow.VisibleToPlayers;
        }

        var sv = ExtendedActions.OutcomeSV(action);
        var roll = new CastRoll(sv >= 0, sv,
            $"ritual AV {action.RunningAV} vs TV {action.TV}, SV {ExtendedActions.Signed(sv)}", action.RunningAV);
        var points = Math.Max(0, action.PowerHeld);

        // At a table everything is timed from the table's clock (a character's can lag it)
        if (leader.CurrentGameTimeSeconds < now)
            leader.CurrentGameTimeSeconds = now;

        var parts = new List<string>();
        // The GM's eyes only (the third review's finding 2): a dispel's "still sustains" notes from the landing
        var gmNotes = new List<string>();
        var (onCaster, sustainId) = _castResolver.OnCaster(leader, power, roll, targetId,
            self ? leader.Name : targetRow!.Name, PowerCasting.FailPenaltyRounds(settings));
        parts.AddRange(onCaster);

        if (roll.Succeeded)
        {
            if (self)
            {
                // It lands on the leader, as a cast on oneself does; the power held buys what the pump buys
                var landing = await _castResolver.LandAsync(leader, power, leader.Name, roll, sustainId, now, points);
                parts.InsertRange(0, landing.All);
                gmNotes.AddRange(landing.GmNotes);
                if (sustainId != null)
                    parts.Add(landing.EffectLanded
                        ? PowerCastResolver.SustainNote(power)
                        : PowerCastResolver.DropSustain(leader, sustainId) ?? "nothing to sustain");
            }
            else if (PowerOffers.Holds(settings))
            {
                // On someone else (stage 5c, decision 76): the offer waits for the target's answer; it is added
                // to the tracker once the unit of work commits (as a full-round cast's offer is)
                string? effectName = settings.Outcome.EffectTemplateId is int templateId
                    ? (await _templateDal.GetTemplateAsync(templateId))?.Name
                    : null;
                var gmOnly = ActivityLogVisibility.GmOnly(leader) || targetHidden;
                var offer = PowerOffers.Make(action.TableId, leader, targetRow!, power, roll, sustainId, now, points,
                    0, false, effectName, gmOnly);
                _unitOfWork.AfterCommit(() => _offers.Add(offer));
                parts.Add($"waiting for {targetRow!.Name} to accept or resist it");
                if (sustainId != null)
                    parts.Add(PowerCastResolver.SustainNote(power));
            }
            else if (sustainId != null)
                parts.Add(PowerCastResolver.DropSustain(leader, sustainId) ?? "nothing to sustain");
        }

        leader = await leader.SaveAsync();
        return new RitualDelivery(parts, targetHidden || leaderHidden, gmNotes);
    }

    // What a stage 9 completion (an enchanting or a gem move) delivers: the table's line, and whether it's
    // the GM's only (a hidden NPC leader's is, as its offer is)
    private sealed record Stage9Delivery(string Line, bool GmOnly);

    // An enchanting's completion (stage 9): SV >= 0 binds the power into the item, if the item still exists,
    // is still the leader's, isn't a stack, isn't enchanted, isn't in use, the leader still has the power and
    // its settings still bind it, its effect template still exists and - source-fed - its source still
    // exists; otherwise nothing is bound and the completion line says why (the GM decides what happens
    // instead, decision 27's call, as for any ritual). SV < 0: nothing is bound, the item is unharmed, and
    // the leader gets the power's fail penalty, as a failed ritual does (8b); any worse backlash is the GM's
    // call (decision 27). Ruined or abandoned (elsewhere): the item is unharmed, as any ritual's.
    private async Task<Stage9Delivery> CompleteEnchantingAsync(ExtendedAction action, long now)
    {
        var enchanting = action.Enchanting!;
        CharacterEdit leader;
        bool leaderHidden;
        try
        {
            leader = await _characterPortal.FetchAsync(action.LeaderId!.Value);
            leaderHidden = ActivityLogVisibility.HiddenFromPlayers(leader);
        }
        catch (Exception ex) when (IsGone(ex))
        {
            // The enchanter is gone: the GM applies it, as a ritual whose leader is gone reports (stage 8b)
            return new Stage9Delivery($"{action.Name} is complete: nothing is bound: the enchanter is gone.",
                await HiddenAsync(action.LeaderId!.Value));
        }
        var power = PowerCasting.Find(leader, enchanting.SkillId);
        var sv = ExtendedActions.OutcomeSV(action);
        var rollLine = $"AV {action.RunningAV} vs TV {action.TV}, SV {ExtendedActions.Signed(sv)}";

        if (sv < 0)
        {
            // The leader gets the power's fail penalty, as a failed ritual does (8b); the item is unharmed
            var parts = new List<string>();
            if (power != null)
            {
                if (leader.CurrentGameTimeSeconds < now)
                    leader.CurrentGameTimeSeconds = now;
                var roll = new CastRoll(false, sv, $"enchanting {rollLine}", action.RunningAV);
                var (penalty, _) = _castResolver.OnCaster(leader, power, roll, leader.Id, leader.Name,
                    PowerCasting.FailPenaltyRounds(power.Power));
                parts.AddRange(penalty);
                leader = await leader.SaveAsync();
            }
            parts.Add("the item is unharmed");
            return new Stage9Delivery($"{action.Name} is complete: {rollLine}; {string.Join("; ", parts)}.",
                leaderHidden);
        }

        // A success binds it, if the item still can take the enchantment
        CharacterItem item;
        try
        {
            item = await _itemDal.GetItemAsync(enchanting.ItemId);
        }
        catch (NotFoundException)
        {
            return NothingBound(action, rollLine, "the item is gone", leaderHidden);
        }
        if (item.OwnerCharacterId != leader.Id)
            return NothingBound(action, rollLine, $"the item is no longer {leader.Name}'s", leaderHidden);
        // The begin's checks on the item and the power, again as they stand now (the second review's
        // findings 4 and 6): the item may have become a stack, and the power's settings may no longer bind
        if (item.StackSize > 1)
            return NothingBound(action, rollLine,
                $"the item is a stack of {item.StackSize}: only one item can be enchanted at a time", leaderHidden);
        if (item.Enchantment != null)
            return NothingBound(action, rollLine, "the item is already enchanted", leaderHidden);
        if (ItemSockets.IsInUse(item, await _itemDal.GetCharacterItemsAsync(leader.Id)))
            return NothingBound(action, rollLine, "the item is in use", leaderHidden);
        if (power == null)
            return NothingBound(action, rollLine, $"{leader.Name} no longer has the power", leaderHidden);
        if (ItemEnchantments.PowerRefusal(power.Power) is { } notBound)
            return NothingBound(action, rollLine, notBound, leaderHidden);
        if (power.Power.Outcome.EffectTemplateId is not int templateId
            || await _templateDal.GetTemplateAsync(templateId) is not { IsActive: true } template)
        {
            return NothingBound(action, rollLine, "the power's effect template is gone", leaderHidden);
        }
        if (enchanting.SourceId is { } feedId && await _sources.GetSourceAsync(feedId) == null)
            return NothingBound(action, rollLine, $"the outside source \"{feedId}\" is gone", leaderHidden);

        // The enchantment: the power's effect template at binding time, made into an inline item effect,
        // with its charges or its source's feed (the stage's defaults: no roll, the power's tags)
        if (leader.CurrentGameTimeSeconds < now)
            leader.CurrentGameTimeSeconds = now;
        var cost = enchanting.SourceId is { } sourceId
            ? PowerPools.Source(sourceId)
            : PowerPools.Item(ItemPoolKinds.Charges);
        var effect = ItemEnchantments.BindEffect(template, power.Power.Lasting.Kind,
            enchanting.Use ?? EnchantUse.FromPower, cost, power.Power.Tags);
        // A charged enchantment holds the power held, at least 1 (the stage's default); a source-fed one has
        // no charges (the power held only fed the risk)
        var pool = enchanting.SourceId == null
            ? ItemEnchantments.ChargesPool(enchanting, action.PowerHeld)
            : null;
        if (ItemPowers.SettingsRefusal(effect.Power!,
                pool != null ? [.. item.Template!.Pools, pool] : item.Template!.Pools,
                effect.IsToggleable) is { } refused)
            return NothingBound(action, rollLine, $"the bound power's settings are refused: {refused}", leaderHidden);

        item.Enchantment = new ItemEnchantment
        {
            SkillId = enchanting.SkillId,
            Name = power.Name,
            Effect = effect,
            Pool = pool,
            SourceId = enchanting.SourceId,
            EnchanterId = leader.Id,
            EnchanterName = leader.Name,
            BoundAtSeconds = now,
            OutcomeSV = sv
        };
        if (pool != null)
            item.Pools[pool.Kind] = ItemPools.Level(pool.Max, leader.CurrentGameTimeSeconds);
        await _itemDal.UpdateItemAsync(item);

        var bound = enchanting.SourceId is { } feed
            ? $"{leader.Name} binds {power.Name} into {enchanting.ItemName}, drawing on " +
              $"{(await _sources.GetSourceAsync(feed))?.Name ?? feed}."
            : $"{leader.Name} binds {power.Name} into {enchanting.ItemName} ({pool!.Max} charges).";
        return new Stage9Delivery(bound, leaderHidden);
    }

    // The completion line when an enchanting's success bound nothing: the GM decides what happens instead
    private static Stage9Delivery NothingBound(ExtendedAction action, string rollLine, string why, bool gmOnly) =>
        new($"{action.Name} is complete: {rollLine}; nothing is bound: {why}.", gmOnly);

    // A gem move's completion (stage 9): SV >= 0 moves the gem with its enchantment whole, if it still can
    // (the fit and the ownership checked again then; if it no longer fits, nothing moves and the line says
    // why). SV < 0: the gem still moves but its enchantment is lost - through the one removal the GM's is
    // (ItemManagementService.TakeEnchantmentOffAsync): its effect off the leader if the move's in-use effects
    // put it on (the gem set into a host in use comes into use with it), Enchantment set to null, and its
    // charges level removed only when the enchantment held one. The move costs no action of its own - the
    // steps were the work - and goes through the one socket path (ItemManagementService.MoveToContainerAsync,
    // as EquipmentService's is), which checks the fit, the ownership and the host's while-equipped effects.
    private async Task<Stage9Delivery> CompleteGemMoveAsync(ExtendedAction action, long now)
    {
        var move = action.GemMove!;
        var sv = ExtendedActions.OutcomeSV(action);
        CharacterEdit leader;
        bool leaderHidden;
        try
        {
            leader = await _characterPortal.FetchAsync(action.LeaderId!.Value);
            leaderHidden = ActivityLogVisibility.HiddenFromPlayers(leader);
        }
        catch (Exception ex) when (IsGone(ex))
        {
            return new Stage9Delivery($"{action.Name} is complete: nothing moves: the character is gone.",
                await HiddenAsync(action.LeaderId!.Value));
        }

        // The move, through the one socket path: the gem move is the process itself, so its own socket-change
        // refusal doesn't stand in the way; every other check does
        var result = await _items.MoveToContainerAsync(leader, move.GemId, move.ToHostId, throughGemMove: true);
        if (!result.Success)
            return new Stage9Delivery($"{action.Name} is complete: nothing moves: {result.ErrorMessage}", leaderHidden);

        if (sv < 0)
        {
            // The enchantment is lost with the move: the one removal the GM's is - its effect off the leader
            // if the move put it on, off the item, and its charges level with it only when the enchantment
            // held one. Before the leader's save below, so the effect's removal is saved with it
            var gem = await _itemDal.GetItemAsync(move.GemId);
            if (gem.Enchantment is { } lost)
                await _items.TakeEnchantmentOffAsync(leader, gem, lost);
        }
        if (leader.IsDirty)
            leader = await leader.SaveAsync();

        var where = move.ToHostId.HasValue
            ? $"to {move.ToHostName ?? "its new socket"}"
            : $"out of {move.FromHostName ?? "its socket"}";
        var line = sv < 0
            ? $"{move.GemName} moves {where}, but its enchantment is lost."
            : $"{move.GemName} moves {where}.";
        return new Stage9Delivery(line, leaderHidden);
    }

    /// <summary>
    /// GM: abandons the running action: nothing else happens (the participants' concentrations come off). Returns
    /// the stored action.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller doesn't run the table.</exception>
    /// <exception cref="InvalidOperationException">The action isn't running.</exception>
    public async Task<ExtendedAction> AbandonAsync(int actionId)
    {
        var existing = await _actions.GetAsync(actionId);
        if (!await IsGmAsync(existing.TableId))
            throw new UnauthorizedAccessException("Only the table's GM can abandon an extended action.");

        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var action = await _actions.GetAsync(actionId);
            var table = await _tables.GetTableAsync(action.TableId);
            var now = CharacterChronicle.TableTime(table);
            var lines = await HandleBreaksAsync(action, now);
            if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
                return ChangeOutcome.Refuse(notRunning, lines);

            action.Status = ExtendedActionStatus.Abandoned;
            action.EndedAtSeconds = now;
            await RemoveConcentrationsAsync(action, now);
            await _actions.UpdateAsync(action);
            lines.Add(new LogLine(ExtendedActions.AbandonLine(action), GmSource, false));
            return ChangeOutcome.Done(lines.ToArray());
        });
        await FinishChangeAsync(existing.TableId, outcome.Lines, outcome.Refusal);
        return await _actions.GetAsync(actionId);
    }

    #endregion

    #region The table's clock

    /// <summary>
    /// Settles every running action at the table whose participants' concentrations broke (design/POWERS.md
    /// "Extended actions", decision 28): each participant is checked (their concentration effect by id, the
    /// character dead or gone). A ruin-on-break action becomes Ruined (the GM's line adds the power held and the
    /// risk, decision 27); otherwise the participant is simply dropped. An action that ends has every remaining
    /// participant's concentration taken off, with no interruption penalty. Called by <see cref="Time.TableTimeService"/>
    /// as the clock moves; never throws (a failure is logged, like <see cref="PowerPlaces.EndAsync"/>). Returns the
    /// lines logged.
    /// </summary>
    public async Task<IReadOnlyList<string>> CheckBreaksAsync(Guid tableId)
    {
        var lines = new List<string>();
        try
        {
            var table = await _tables.GetTableAsync(tableId);
            if (table == null)
                return lines;
            var now = CharacterChronicle.TableTime(table);
            foreach (var listed in await _actions.GetForTableAsync(tableId))
            {
                var settled = await _unitOfWork.RunAsync(async () =>
                {
                    var action = await _actions.GetAsync(listed.Id);
                    return await HandleBreaksAsync(action, now);
                });
                if (settled.Count == 0)
                    continue;
                LogAll(tableId, settled);
                lines.AddRange(settled.Select(l => l.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The extended actions at table {TableId} weren't checked for broken concentrations", tableId);
        }
        return lines;
    }

    // Checks every participant of the running action: their concentration effect (by id) gone, the character dead
    // or no longer exists. A ruin-on-break action becomes Ruined and ends (every remaining participant's
    // concentration comes off); otherwise each broken participant is dropped. Saves the action when it changed.
    private async Task<List<LogLine>> HandleBreaksAsync(ExtendedAction action, long now)
    {
        var lines = new List<LogLine>();
        if (action.Status != ExtendedActionStatus.Running)
            return lines;

        var broken = new List<(ExtendedActionParticipant Participant, string Reason, string Cause, bool GmOnly)>();
        foreach (var participant in action.Participants)
        {
            Character row;
            try
            {
                row = await _characters.GetCharacterAsync(participant.CharacterId);
            }
            catch (NotFoundException)
            {
                broken.Add((participant, $"{participant.Name} is gone", "gone", false));
                continue;
            }
            if (row.DiedAtGameTime != null)
                broken.Add((participant, $"{participant.Name} died", "died", row.IsNpc && !row.VisibleToPlayers));
            else if (!row.Effects.Any(e => e.Id == participant.ConcentrationId))
                broken.Add((participant, $"{participant.Name}'s concentration broke", "broke", row.IsNpc && !row.VisibleToPlayers));
        }
        if (broken.Count == 0)
            return lines;

        if (action.RuinedByBreak)
        {
            action.Status = ExtendedActionStatus.Ruined;
            action.EndedAtSeconds = now;
            var (first, reason, _, gmOnly) = broken[0];
            lines.Add(new LogLine(ExtendedActions.RuinLine(action, reason), GmSource, gmOnly));
            if (ExtendedActions.BacklashLine(action) is { } backlash)
                lines.Add(new LogLine(backlash, GmSource, true));
            await RemoveConcentrationsAsync(action, now);
        }
        else
        {
            foreach (var (participant, _, cause, gmOnly) in broken)
            {
                action.Participants.Remove(participant);
                lines.Add(new LogLine($"{participant.Name} is out of {action.Name} ({cause}).", GmSource, gmOnly));
            }
        }
        await _actions.UpdateAsync(action);
        return lines;
    }

    // When an action ends (ruined, completed, abandoned), every remaining participant's concentration comes off,
    // with no interruption penalty (the action ending isn't an interruption)
    private async Task RemoveConcentrationsAsync(ExtendedAction action, long now)
    {
        foreach (var participant in action.Participants)
        {
            CharacterEdit character;
            try
            {
                character = await _characterPortal.FetchAsync(participant.CharacterId);
            }
            catch (Exception ex) when (IsGone(ex))
            {
                continue; // the character is gone; there's nothing to take off
            }
            if (character.CurrentGameTimeSeconds < now)
                character.CurrentGameTimeSeconds = now;
            if (!character.Effects.RemoveEffect(participant.ConcentrationId, interruptionPenalty: false))
                continue;
            character.LastConcentrationResult = null;
            character = await character.SaveAsync();
        }
    }

    #endregion

    #region Helpers

    private Task<bool> IsGmAsync(Guid tableId) => AccessChecks.IsTableGameMasterAsync(_applicationContext, tableId);

    // A player may act for their own character; the table's GM for anyone at it (as a called roll's GM roller)
    private async Task RequireMayActAsync(Guid tableId, int characterId, string what)
    {
        if (await IsGmAsync(tableId)
            || await AccessChecks.CanAccessCharacterAsync(_applicationContext, characterId, write: true))
            return;
        throw new UnauthorizedAccessException($"Only the table's GM or the character's player can {what}.");
    }

    // Whether the exception is (or wraps) a <see cref="NotFoundException"/>: the shared helper (review finding 5:
    // shared rather than copied, so the watcher and the agent's views catch a gone character the same way)
    private static bool IsGone(Exception ex) => Gone.IsGone(ex);

    // Whether a line about the character is the GM's only (a hidden NPC's is; <see cref="ActivityLogVisibility"/>)
    private async Task<bool> HiddenAsync(int characterId)
    {
        try
        {
            var row = await _characters.GetCharacterAsync(characterId);
            return row.IsNpc && !row.VisibleToPlayers;
        }
        catch (NotFoundException)
        {
            return false;
        }
    }

    private async Task<string> TemplateNameAsync(int itemTemplateId) =>
        (await _itemTemplateDal.GetTemplateAsync(itemTemplateId))?.Name ?? $"item #{itemTemplateId}";

    private void Log(Guid tableId, LogLine line) =>
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = line.Message,
            Source = line.Source,
            Category = line.Category,
            GmOnly = line.GmOnly
        });

    private void LogAll(Guid tableId, IEnumerable<LogLine> lines)
    {
        foreach (var line in lines)
            Log(tableId, line);
    }

    // The end of a change: the unit of work's lines are logged, then the refusal is thrown when there is one -
    // published first when it settled break lines, so the pages read the settled state too. With no refusal the
    // table update is published as usual
    private async Task FinishChangeAsync(Guid tableId, List<LogLine>? lines, string? refusal)
    {
        LogAll(tableId, lines ?? []);
        if (refusal != null)
        {
            if (lines is { Count: > 0 })
                await PublishAsync(tableId);
            throw new InvalidOperationException(refusal);
        }
        await PublishAsync(tableId);
    }

    // Tells the pages showing the table to read its extended actions again (a failure only logs)
    private async Task PublishAsync(Guid tableId)
    {
        try
        {
            if (!_publisher.IsConnected)
                await _publisher.ConnectAsync();
            await _publisher.PublishTableUpdateAsync(new TableUpdateMessage
            {
                TableId = tableId,
                UpdateType = ExtendedActions.UpdateType,
                Description = "An extended action changed"
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The table update for an extended action change at table {TableId} wasn't published", tableId);
        }
    }

    // Tells the pages showing the table to read the outside sources again (a step drew on one: a limited source's
    // card follows its amount, as a cast's does); a failure only logs
    private async Task PublishSourceChangesAsync(Guid tableId)
    {
        try
        {
            if (!_publisher.IsConnected)
                await _publisher.ConnectAsync();
            await _publisher.PublishTableUpdateAsync(new TableUpdateMessage
            {
                TableId = tableId,
                UpdateType = GameMechanics.GamePlay.PowerSourceChanges.UpdateType,
                Description = "An outside source was drawn on"
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The table update for an outside source change at table {TableId} wasn't published", tableId);
        }
    }

    #endregion
}
