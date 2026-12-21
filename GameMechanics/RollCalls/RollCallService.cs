using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.RollCalls;

/// <summary>The GM's call for a roll: who rolls what, against which TV.</summary>
/// <param name="What">A skill's name or id, or an attribute's code (STR, DEX, ...).</param>
/// <param name="TargetValue">The TV, or null for the total only (the GM judges it).</param>
/// <param name="HideTargetValue">Players don't see the TV (or their SV).</param>
/// <param name="Note">The GM's words to the players, shown with the call.</param>
public sealed record RollCallRequest(
    Guid TableId,
    string What,
    IReadOnlyCollection<int> CharacterIds,
    int? TargetValue = GameRules.StandardTV,
    bool HideTargetValue = false,
    string? Note = null);

/// <summary>A call, or why it wasn't made or changed.</summary>
public sealed record RollCallResult(RollCall? Call, string? Error)
{
    public bool Succeeded => Error == null;
}

/// <summary>An answer: the call and the character's place in it as the caller may see them, or why it failed.</summary>
public sealed record RollCallAnswerResult(RollCall? Call, RollCallAnswer? Answer, string? Error)
{
    public bool Succeeded => Error == null;
}

/// <summary>
/// Calls for a roll (design/CALLED_ROLLS.md; Rocky 2026-12-10): the table's GM asks characters for a skill or
/// attribute roll, each answers once (the player, the NPC's agent, or the GM rolling for them), and the call
/// closes when everyone has answered or the GM closes it. A called roll isn't an action: no base cost, no
/// multiple-action penalty, nothing counted, concentration kept; a boost is paid as a cost that isn't an action
/// (<see cref="ActionPoints.Pay"/>). Skills with concentration (or that take a full round or longer) can't be
/// called; dead and passed-out characters are skipped. Each answer is one unit of work on the stored character.
/// </summary>
public class RollCallService
{
    /// <summary>The <see cref="TimeMessageBase.SourceId"/> of a called roll's character update.</summary>
    public const string SourceId = "roll-call";

    /// <summary>The longest note the GM can send with a call.</summary>
    public const int MaxNoteLength = 500;

    private const string GmSource = "GM";

    private readonly RollCallTracker _tracker;
    private readonly ApplicationContext _applicationContext;
    private readonly IDataPortal<TableEdit> _tablePortal;
    private readonly IDataPortal<TableCharacterList> _rosterPortal;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly ISkillDal _skillDal;
    private readonly IDiceRoller _dice;
    private readonly ITimeEventPublisher _publisher;
    private readonly IActivityLogService _activityLog;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<RollCallService> _logger;

    public RollCallService(
        RollCallTracker tracker,
        ApplicationContext applicationContext,
        IDataPortal<TableEdit> tablePortal,
        IDataPortal<TableCharacterList> rosterPortal,
        IDataPortal<CharacterEdit> characterPortal,
        ISkillDal skillDal,
        IDiceRoller dice,
        ITimeEventPublisher publisher,
        IActivityLogService activityLog,
        IUnitOfWork unitOfWork,
        ILogger<RollCallService> logger)
    {
        _tracker = tracker;
        _applicationContext = applicationContext;
        _tablePortal = tablePortal;
        _rosterPortal = rosterPortal;
        _characterPortal = characterPortal;
        _skillDal = skillDal;
        _dice = dice;
        _publisher = publisher;
        _activityLog = activityLog;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    #region What can be called

    /// <summary>
    /// What the GM can call for: the standard skills, then every other skill without concentration (in name order),
    /// then the attributes.
    /// </summary>
    public async Task<IReadOnlyList<RollCallSubject>> CallableAsync()
    {
        var definitions = await _skillDal.GetAllSkillsAsync();
        var subjects = new List<RollCallSubject>();
        foreach (var (name, attribute) in StandardSkills.All)
        {
            var definition = definitions.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (definition == null)
                subjects.Add(new RollCallSubject(name, attribute, IsAttribute: false));
            else if (Refusal(definition) == null)
                subjects.Add(ForSkill(definition));
        }
        subjects.AddRange(definitions
            .Where(d => !subjects.Any(s => s.Name.Equals(d.Name, StringComparison.OrdinalIgnoreCase)) && Refusal(d) == null)
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ForSkill));
        subjects.AddRange(RollCallSubject.Attributes.Select(a => RollCallSubject.ForAttribute(a.Code)!));
        return subjects;
    }

    /// <summary>
    /// Why a skill can't be called, or null: it needs concentration before or after it's used, or takes a full round
    /// or longer (which runs as a concentration too). A medical skill's post-use rounds are its treatment time, not a
    /// check's concentration (<see cref="SkillCheckContext.For(SkillEdit, SkillSight, int)"/>: a plain check with it
    /// starts none), so they don't keep it from being called.
    /// </summary>
    public static string? Refusal(Skill definition)
    {
        bool medical = MedicalSkills.IsMedical(definition.Id, definition.Name, definition.Category);
        if (definition.RequiresPreUseConcentration || definition.PreUseConcentrationRounds > 0
            || !medical && (definition.RequiresPostUseConcentration || definition.PostUseConcentrationRounds > 0))
            return $"{definition.Name} needs concentration, so it can't be called for.";
        if (ActionDuration.Rounds(definition.Takes, definition.TakesRounds) > 0)
            return $"{definition.Name} takes a full round or longer, so it can't be called for.";
        return null;
    }

    /// <summary>What a call names: an attribute's code, else a skill by name or id, else a standard skill.</summary>
    public static (RollCallSubject? Subject, string? Error) Resolve(string what, IEnumerable<Skill> definitions)
    {
        what = what.Trim();
        if (what.Length == 0)
            return (null, "Pick a skill or attribute to roll.");
        if (RollCallSubject.ForAttribute(what) is { } attribute)
            return (attribute, null);
        var definition = definitions.FirstOrDefault(d => d.Name.Equals(what, StringComparison.OrdinalIgnoreCase))
            ?? definitions.FirstOrDefault(d => d.Id.Equals(what, StringComparison.OrdinalIgnoreCase));
        if (definition != null)
            return Refusal(definition) is { } refusal ? (null, refusal) : (ForSkill(definition), null);
        var standard = StandardSkills.All.FirstOrDefault(s => s.Name.Equals(what, StringComparison.OrdinalIgnoreCase));
        return standard.Name != null
            ? (new RollCallSubject(standard.Name, standard.PrimaryAttribute, IsAttribute: false), null)
            : (null, $"There's no skill or attribute called {what}.");
    }

    private static RollCallSubject ForSkill(Skill definition) =>
        new(definition.Name, definition.PrimaryAttribute, IsAttribute: false, definition.ResultTable);

    #endregion

    #region GM

    /// <summary>
    /// GM: calls for a roll from characters at the table. Dead and passed-out characters (and anyone whose own
    /// version of the skill needs concentration) are skipped; a call nobody can answer is made closed.
    /// </summary>
    public async Task<RollCallResult> CallAsync(RollCallRequest request)
    {
        if (!await IsGmAsync(request.TableId))
            return Fail("Only the table's GM can call for a roll.");
        var ids = request.CharacterIds.Distinct().ToList();
        if (ids.Count == 0)
            return Fail("Pick who rolls.");
        string? note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note?.Length > MaxNoteLength)
            return Fail($"Keep the note under {MaxNoteLength} characters.");

        var (subject, error) = Resolve(request.What, await _skillDal.GetAllSkillsAsync());
        if (subject == null)
            return Fail(error!);

        var table = await _tablePortal.FetchAsync(request.TableId);
        var roster = await _rosterPortal.FetchAsync(request.TableId);
        var notHere = ids.Except(roster.Select(c => c.CharacterId)).ToList();
        if (notHere.Count > 0)
            return Fail($"Character {notHere[0]} isn't at this table.");

        var answers = new List<RollCallAnswer>();
        foreach (int id in ids)
        {
            var character = await _characterPortal.FetchAsync(id);
            string? skip = SkipReason(character) ?? AbilityScoreFor(character, subject).Skip;
            answers.Add(new RollCallAnswer(id, character.Name, character.PlayerId, character.IsNpc,
                ActivityLogVisibility.HiddenFromPlayers(character),
                skip == null ? RollCallAnswerStatus.Waiting : RollCallAnswerStatus.Skipped, Reason: skip));
        }

        var call = _tracker.Add(new RollCall(Guid.NewGuid(), request.TableId, subject, request.TargetValue,
            request.HideTargetValue && request.TargetValue != null, note, table.CurrentRound, DateTime.UtcNow, answers));
        LogCall(call);
        return new RollCallResult(call, null);
    }

    /// <summary>
    /// GM: the table's calls (open, and closed ones not dismissed), with everything the GM may see. Open calls are
    /// brought up to date first from the table's roster (one read, no character loaded): NPCs hidden or revealed
    /// since, and characters who have died, passed out or left the table while they were waiting (skipped).
    /// </summary>
    public async Task<IReadOnlyList<RollCall>> GetTableCallsAsync(Guid tableId)
    {
        if (!await IsGmAsync(tableId))
            return [];
        var open = _tracker.ForTable(tableId).Where(c => !c.IsClosed).ToList();
        if (open.Count > 0)
        {
            var roster = await _rosterPortal.FetchAsync(tableId);
            foreach (var call in open)
                Refresh(call, roster);
        }
        return _tracker.ForTable(tableId);
    }

    /// <summary>
    /// GM: rolls for a waiting character: an NPC (with a boost paid from the NPC, if wanted), or a player's character
    /// whose player isn't there (never with a boost: it would spend the player's AP and FAT without them).
    /// </summary>
    public async Task<RollCallAnswerResult> RollForAsync(Guid callId, int characterId, int boostAP = 0, int boostFAT = 0)
    {
        if (_tracker.Get(callId) is not { } call)
            return AnswerFail("That call for a roll is no longer open.");
        if (!await IsGmAsync(call.TableId))
            return AnswerFail("Only the table's GM can roll for a character.");
        if (call.AnswerFor(characterId) is not { } answer)
            return AnswerFail("That character wasn't called to roll.");
        if (!answer.IsNpc && (boostAP > 0 || boostFAT > 0))
            return AnswerFail("The GM rolls for a player's character without a boost.");
        return await RollAsync(call, answer, boostAP, boostFAT, RollCallRoller.GameMaster);
    }

    /// <summary>GM: closes a call; whoever hasn't answered gets no answer.</summary>
    public async Task<RollCallResult> CloseAsync(Guid callId)
    {
        if (_tracker.Get(callId) is not { } call)
            return Fail("That call for a roll is gone.");
        if (!await IsGmAsync(call.TableId))
            return Fail("Only the table's GM can close a call for a roll.");
        if (_tracker.Close(callId) is not { } closed)
            return new RollCallResult(call, null);
        closed = Refresh(closed, await _rosterPortal.FetchAsync(closed.TableId));
        // A call the players never saw (only hidden NPCs in it) closes in the GM's lines only
        bool unseen = closed.AsSeenByPlayers().Answers.Count == 0;
        var counted = unseen ? closed.Answers : closed.AsSeenByPlayers().Answers;
        // (An answer still being rolled when the call closed is still Waiting: it lands when it's done)
        var parts = counted.GroupBy(a => a.Status).OrderBy(g => g.Key).Select(g => $"{g.Count()} {Describe(g.Key)}").ToList();
        Log(closed.TableId, parts.Count == 0
                ? $"{closed.Subject.DisplayName} roll closed"
                : $"{closed.Subject.DisplayName} roll closed: {string.Join(", ", parts)}",
            GmSource, gmOnly: unseen);
        return new RollCallResult(closed, null);
    }

    /// <summary>GM: cancels a call; whoever hasn't answered is let off (rolls already made stand).</summary>
    public async Task<RollCallResult> CancelAsync(Guid callId)
    {
        if (_tracker.Get(callId) is not { } call)
            return Fail("That call for a roll is gone.");
        if (!await IsGmAsync(call.TableId))
            return Fail("Only the table's GM can cancel a call for a roll.");
        if (_tracker.Cancel(callId) is not { } cancelled)
            return new RollCallResult(call, null);
        cancelled = Refresh(cancelled, await _rosterPortal.FetchAsync(cancelled.TableId));
        Log(cancelled.TableId, $"GM cancelled the {cancelled.Subject.DisplayName} roll", GmSource,
            gmOnly: cancelled.AsSeenByPlayers().Answers.Count == 0);
        return new RollCallResult(cancelled, null);
    }

    /// <summary>GM: takes a closed call off the list.</summary>
    public async Task<RollCallResult> DismissAsync(Guid callId)
    {
        if (_tracker.Get(callId) is not { } call)
            return new RollCallResult(null, null);
        if (!await IsGmAsync(call.TableId))
            return Fail("Only the table's GM can dismiss a call for a roll.");
        return _tracker.Dismiss(callId) is { } refusal ? Fail(refusal) : new RollCallResult(call, null);
    }

    #endregion

    #region Players and agents

    /// <summary>
    /// The open calls waiting for <paramref name="characterId"/>'s roll, oldest first, as its player sees them (no TV
    /// when hidden). Each is brought up to date from its table's roster first, so a character who has died, passed
    /// out or left the table is taken out of it (and gets none).
    /// </summary>
    /// <param name="ownOnly">
    /// Only calls the caller can answer with <see cref="AnswerAsync"/> (the character's player, or the table's agent
    /// for its NPC), not those a GM sees for any character at their table: the Play page's modal asks for these, so a
    /// GM looking at someone else's character isn't shown a roll only its player can make.
    /// </param>
    public async Task<IReadOnlyList<RollCall>> GetWaitingForAsync(int characterId, bool ownOnly = false)
    {
        var waiting = _tracker.WaitingFor(characterId);
        if (waiting.Count == 0
            || !await AccessChecks.CanAccessCharacterAsync(_applicationContext, characterId, write: true))
            return [];

        // The character's player (or the table's agent, for its NPC) sees their calls; anyone else who may change the
        // character (a GM) only the calls at tables they run
        var seen = new List<RollCall>();
        foreach (var call in waiting)
        {
            if (!IsOwn(call, call.AnswerFor(characterId)!) && (ownOnly || !await IsGmAsync(call.TableId)))
                continue;
            if (await TryRosterAsync(call.TableId) is not { } roster)
            {
                // A player who may no longer read the table: their character has left it
                if (_tracker.Skip(call.CallId, characterId, NotAtTable) is { } skipped)
                    LogSkip(skipped, skipped.AnswerFor(characterId)!);
                continue;
            }
            var current = Refresh(call, roster);
            if (current.IsWaitingFor(characterId))
                seen.Add(current.AsSeenByPlayers(characterId));
        }
        return seen;
    }

    /// <summary>
    /// One call as <paramref name="characterId"/>'s player sees it (no TV when hidden), open or closed, or null when
    /// it's gone, the character isn't in it, or the caller may not see it. The Play page uses it to say why a call it
    /// was showing has ended (the GM rolled, closed or cancelled it, or the character was skipped). The same callers
    /// as <see cref="GetWaitingForAsync"/>.
    /// </summary>
    public async Task<RollCall?> GetCallForAsync(Guid callId, int characterId)
    {
        if (_tracker.Get(callId) is not { } call || call.AnswerFor(characterId) is not { } answer
            || !await AccessChecks.CanAccessCharacterAsync(_applicationContext, characterId, write: true))
            return null;
        return IsOwn(call, answer) || await IsGmAsync(call.TableId) ? call.AsSeenByPlayers(characterId) : null;
    }

    // The character's player, or the table's agent for its NPC
    private bool IsOwn(RollCall call, RollCallAnswer answer) =>
        ThreaPrincipal.AgentTableId(_applicationContext.User) is { } agentTable
            ? agentTable == call.TableId && answer.IsNpc
            : !answer.IsNpc && ThreaPrincipal.PlayerId(_applicationContext.User) == answer.PlayerId;

    /// <summary>
    /// A character's own answer: its player for a player's character, the table's agent for an NPC. Rolls with the
    /// boost given (1 AP or 1 FAT per +1 AS, paid as a cost that isn't an action).
    /// </summary>
    public async Task<RollCallAnswerResult> AnswerAsync(Guid callId, int characterId, int boostAP = 0, int boostFAT = 0)
    {
        if (_tracker.Get(callId) is not { } call)
            return AnswerFail("That call for a roll is no longer open.");
        if (call.AnswerFor(characterId) is not { } answer)
            return AnswerFail("That character wasn't called to roll.");

        var user = _applicationContext.User;
        RollCallRoller roller;
        if (ThreaPrincipal.AgentTableId(user) is { } agentTable)
        {
            if (agentTable != call.TableId || !answer.IsNpc)
                return AnswerFail("An agent answers only for its table's NPCs.");
            // A GM-run NPC (AgentControlled false) is not the agent's to answer for (design/NPC_AGENT_MCP.md
            // "NPC generation"): the GM answers for it, as for any NPC it runs
            if (await GmRunRefusalAsync(answer.CharacterId) is { } refusal)
                return AnswerFail(refusal);
            roller = RollCallRoller.Agent;
        }
        else if (ThreaPrincipal.PlayerId(user) is { } me && !answer.IsNpc && answer.PlayerId == me)
        {
            roller = RollCallRoller.Player;
        }
        else
        {
            return AnswerFail("Only the character's player can answer this roll; the GM can roll for them.");
        }
        return await RollAsync(call, answer, boostAP, boostFAT, roller);
    }

    #endregion

    // Why an agent may not answer for the character (null when it may, or when the character is gone -
    // the roll then skips it with its own reason, as it always has)
    private async Task<string?> GmRunRefusalAsync(int characterId)
    {
        CharacterEdit character;
        try
        {
            character = await _characterPortal.FetchAsync(characterId);
        }
        catch (Exception ex) when (Gone.IsGone(ex))
        {
            return null;
        }
        return character.AgentControlled ? null : $"{character.Name} is run by the GM, not the agent.";
    }

    private async Task<RollCallAnswerResult> RollAsync(RollCall call, RollCallAnswer answer, int boostAP, int boostFAT,
        RollCallRoller roller)
    {
        if (boostAP < 0 || boostFAT < 0)
            return AnswerFail("A boost can't be negative.");
        if (_tracker.TryBeginAnswer(call.CallId, answer.CharacterId) is { } refusal)
            return AnswerFail(refusal);

        CalledRoll? roll = null;
        string? skip = null;
        string? boostRefusal = null;
        bool paid = false;
        var current = answer;
        try
        {
            // Someone who has left the table since the call doesn't roll (or pay) for it
            var roster = await TryRosterAsync(call.TableId);
            if (roster == null || roster.All(c => c.CharacterId != answer.CharacterId))
                skip = NotAtTable;
            // The boost is paid on the character as stored, in one unit of work with its load
            else await _unitOfWork.RunAsync(async () =>
            {
                var character = await _characterPortal.FetchAsync(answer.CharacterId);
                current = current with
                {
                    CharacterName = character.Name,
                    HiddenFromPlayers = ActivityLogVisibility.HiddenFromPlayers(character)
                };
                var (abilityScore, concentration) = AbilityScoreFor(character, call.Subject);
                skip = SkipReason(character) ?? concentration;
                if (skip != null)
                    return;

                var cost = new ActionCost(boostAP, boostFAT);
                if (boostAP > 0 || boostFAT > 0)
                {
                    if (!character.ActionPoints.CanPay(cost))
                    {
                        boostRefusal = character.CannotActReason is { } cannotAct
                            ? $"{cannotAct}, so no boost is possible."
                            : CombatService.CannotPay(character, cost);
                        return;
                    }
                    character.ActionPoints.Pay(cost);
                    paid = true;
                }
                roll = CalledRollResolver.Roll(abilityScore!.Value, boostAP, boostFAT, call.TargetValue, _dice,
                    call.Subject.ResultTable);
                if (paid)
                    await _characterPortal.UpdateAsync(character);
            });
        }
        catch (Exception ex)
        {
            _tracker.Abandon(call.CallId, answer.CharacterId);
            _logger.LogWarning(ex, "Rolling {CharacterId}'s answer to call {CallId} failed", answer.CharacterId, call.CallId);
            throw;
        }
        if (boostRefusal != null)
        {
            _tracker.Abandon(call.CallId, answer.CharacterId);
            return AnswerFail(boostRefusal);
        }

        var finished = skip != null
            ? current with { Status = RollCallAnswerStatus.Skipped, Reason = skip }
            : current with { Status = RollCallAnswerStatus.Rolled, Roll = roll, RolledBy = roller };
        var updated = _tracker.Finish(call.CallId, finished) ?? call;
        if (skip != null)
            LogSkip(updated, finished);
        else
            LogAnswer(updated, finished);
        if (paid)
            await PublishAsync(call.TableId, answer.CharacterId);

        // Players and agents see the call as players do; the GM sees it all
        return roller == RollCallRoller.GameMaster
            ? new RollCallAnswerResult(updated, finished, null)
            : new RollCallAnswerResult(updated.AsSeenByPlayers(answer.CharacterId), AsSeenByPlayers(updated, finished), null);
    }

    /// <summary>
    /// Brings a call up to date from the table's <paramref name="roster"/> (no character is loaded): who is hidden
    /// from the players now, and, while it is open, characters who died, passed out or left the table while waiting
    /// (skipped). Changes only what differs, so reading again on the tracker's <c>Changed</c> settles.
    /// </summary>
    private RollCall Refresh(RollCall call, TableCharacterList roster)
    {
        var hidden = roster
            .Where(c => call.AnswerFor(c.CharacterId) != null)
            .ToDictionary(c => c.CharacterId, c => c.IsNpc && !c.VisibleToPlayers);
        call = _tracker.SetHidden(call.CallId, hidden) ?? call;
        if (call.IsClosed)
            return call;

        foreach (var waiting in call.Answers.Where(a => a.Status == RollCallAnswerStatus.Waiting).ToList())
        {
            if (RosterSkipReason(roster.FirstOrDefault(c => c.CharacterId == waiting.CharacterId)) is { } reason
                && _tracker.Skip(call.CallId, waiting.CharacterId, reason) is { } skipped)
            {
                call = skipped;
                LogSkip(call, call.AnswerFor(waiting.CharacterId)!);
            }
        }
        return call;
    }

    /// <summary>
    /// The table's roster as the caller may read it, or null when they may not: a player none of whose characters is
    /// at the table (their character has left it since the call).
    /// </summary>
    private async Task<TableCharacterList?> TryRosterAsync(Guid tableId)
    {
        try
        {
            return await _rosterPortal.FetchAsync(tableId);
        }
        catch (Csla.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>Why a character in a call can't roll now, from their roster row (null: not at the table).</summary>
    private static string? RosterSkipReason(TableCharacterInfo? row) =>
        row == null ? NotAtTable : row.IsDead ? "dead" : row.IsPassedOut ? "passed out" : null;

    private const string NotAtTable = "no longer at the table";

    private static string Describe(RollCallAnswerStatus status) => status switch
    {
        RollCallAnswerStatus.Rolled => "rolled",
        RollCallAnswerStatus.NoAnswer => "no answer",
        RollCallAnswerStatus.Skipped => "skipped",
        RollCallAnswerStatus.Cancelled => "cancelled",
        _ => "waiting"
    };

    // The answer without its TV (and SV) when the call hides it
    private static RollCallAnswer AsSeenByPlayers(RollCall call, RollCallAnswer answer) =>
        call.HideTargetValue && answer.Roll != null ? answer with { Roll = answer.Roll.WithoutTargetValue() } : answer;

    /// <summary>Why a character can't be called on at all: dead or passed out (else null).</summary>
    public static string? SkipReason(CharacterEdit character) =>
        character.IsDead ? "dead" : character.IsPassedOut ? "passed out" : null;

    /// <summary>
    /// The character's AS for what the call names (a skill as <see cref="SkillCheckContext.ForAnyone"/> gives it, or
    /// an attribute), or why their version of the skill can't be rolled (it needs concentration).
    /// </summary>
    public static (int? AbilityScore, string? Skip) AbilityScoreFor(CharacterEdit character, RollCallSubject subject)
    {
        if (subject.IsAttribute)
            return (ActionAbilityScore.ForAttribute(character, subject.Name), null);
        var skill = SkillCheckContext.ForAnyone(character, subject.Name, subject.PrimaryAttribute);
        if (skill.PreUseConcentrationRounds > 0 || skill.PostUseConcentrationRounds > 0 || skill.TakesRounds > 0)
            return (null, $"{character.Name}'s {skill.Name} needs concentration");
        return (skill.AbilityScore, null);
    }

    private Task<bool> IsGmAsync(Guid tableId) => AccessChecks.IsTableGameMasterAsync(_applicationContext, tableId);

    private static RollCallResult Fail(string error) => new(null, error);

    private static RollCallAnswerResult AnswerFail(string error) => new(null, null, error);

    #region Log

    private void LogCall(RollCall call)
    {
        string Names(IEnumerable<RollCallAnswer> answers) => string.Join(", ", answers.Select(a =>
            a.Status == RollCallAnswerStatus.Skipped ? $"{a.CharacterName} (skipped: {a.Reason})" : a.CharacterName));

        var visible = call.Answers.Where(a => !a.HiddenFromPlayers).ToList();
        var hidden = call.Answers.Where(a => a.HiddenFromPlayers).ToList();
        if (visible.Count > 0)
            Log(call.TableId, $"GM calls for {call.Describe(forPlayers: true)}: {Names(visible)}", GmSource, gmOnly: false);
        if (hidden.Count > 0 || (call.HideTargetValue && visible.Count > 0))
            Log(call.TableId, hidden.Count > 0
                    ? $"GM calls for {call.Describe(forPlayers: false)} (hidden from players): {Names(hidden)}"
                    : $"The {call.Subject.DisplayName} roll's TV is {call.TargetValue} (hidden from players)",
                GmSource, gmOnly: true);
    }

    private void LogAnswer(RollCall call, RollCallAnswer answer)
    {
        var roll = answer.Roll!;
        // The line's source is whoever rolled: the character (named by the source), or the GM ("Kara: Focus ...")
        bool byGm = answer.RolledBy == RollCallRoller.GameMaster;
        string what = byGm ? $"{answer.CharacterName}: {call.Subject.DisplayName}" : call.Subject.DisplayName;
        string by = byGm ? " (rolled by the GM)" : "";
        string source = byGm ? GmSource : answer.CharacterName;
        if (answer.HiddenFromPlayers)
        {
            Log(call.TableId, $"{what} {roll.Describe()}{by}", source, gmOnly: true);
        }
        else if (call.HideTargetValue)
        {
            Log(call.TableId, $"{what} {roll.WithoutTargetValue().Describe()}{by}", source, gmOnly: false);
            Log(call.TableId, $"{what} {roll.Describe()} (TV hidden from players)", source, gmOnly: true);
        }
        else
        {
            Log(call.TableId, $"{what} {roll.Describe()}{by}", source, gmOnly: false);
        }
    }

    private void LogSkip(RollCall call, RollCallAnswer answer) =>
        Log(call.TableId, $"{answer.CharacterName} can't roll {call.Subject.DisplayName}: {answer.Reason}", GmSource,
            gmOnly: answer.HiddenFromPlayers);

    private void Log(Guid tableId, string message, string source, bool gmOnly) =>
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = message,
            Source = source,
            Category = ActivityCategory.Action,
            GmOnly = gmOnly
        });

    #endregion

    // Tells the pages showing the character to reload it after a paid boost (a failure only logs)
    private async Task PublishAsync(Guid tableId, int characterId)
    {
        try
        {
            if (!_publisher.IsConnected)
                await _publisher.ConnectAsync();
            await _publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = characterId,
                UpdateType = CharacterUpdateType.StatsChanged,
                CampaignId = tableId.ToString(),
                Description = "Boosted a called roll",
                SourceId = SourceId
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Publishing the update of character {CharacterId} failed", characterId);
        }
    }
}
