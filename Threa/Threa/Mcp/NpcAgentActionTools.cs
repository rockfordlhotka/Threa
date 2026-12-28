using System.ComponentModel;
using GameMechanics;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Powers;
using GameMechanics.Reference;
using GameMechanics.Time;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// MCP tools for an NPC agent's actions: attack, defend, stances, skill checks, medical treatment,
/// rest, reload and unload, equip and unequip, item effects and use, a line of speech, a hidden NPC's
/// reveal, and the round's buy-back and buy-forward declarations. Each is a proposal the GM approves or rejects on the GM table page
/// (<see cref="NpcAgentActions"/>); the call waits for the GM, and for an exchange, until it
/// resolves - except an attack (and a power attack's exchange), which by default returns at lock-in
/// (finding 1: a plain call must not hold the agent's round for the exchange): <c>wait_for_npc_turn</c>
/// reports its result once. They run as Tasks extension tasks when the client opts in (<see cref="NpcAgentCallMode"/>).
/// On the battle map, <c>move</c>, <c>turn</c>, <c>set_posture</c> and <c>set_door</c> aren't proposals: they're done at once.
/// </summary>
/// <remarks>
/// The table comes from the agent key's claims on the MCP request (<see cref="MessageContext.User"/>),
/// not the HTTP context: a task runs in the background after the HTTP request has ended.
/// </remarks>
[McpServerToolType]
public sealed class NpcAgentActionTools(NpcAgentActions actions)
{
    public const string Attack = "attack";
    public const string Defend = "defend";
    public const string BuyBackTime = "buy_back_time";
    public const string ActInNextPhase = "act_in_next_phase";
    public const string SetStance = "set_stance";
    public const string SetDisposition = "set_disposition";
    public const string Reveal = "reveal";
    public const string Say = "say";
    public const string UseSkill = "use_skill";
    public const string TakeAction = "take_action";
    public const string Rest = "rest";
    public const string Reload = "reload";
    public const string Unload = "unload";
    public const string Treat = "treat";
    public const string Equip = "equip";
    public const string Unequip = "unequip";
    public const string ToggleEffect = "toggle_effect";
    public const string UseItem = "use_item";
    public const string ActivatePower = "activate_power";
    public const string CounterPower = "counter_power";
    public const string RecoverPool = "recover_pool";
    public const string JoinExtendedAction = "join_extended_action";
    public const string TakeStep = "take_step";
    public const string LeaveExtendedAction = "leave_extended_action";
    public const string CompleteExtendedAction = "complete_extended_action";
    public const string Move = "move";
    public const string Turn = "turn";
    public const string SetPosture = "set_posture";
    public const string SetDoor = "set_door";

    private const string WaitsForGm =
        " The GM approves or rejects it first: as a task (tasks extension) it stays working until the GM decides" +
        " and, for an exchange, until it resolves; as a plain call it waits just as long.";

    private const string PayWithDescription =
        "How to pay the base cost: \"AP+FAT\" (1 AP + 1 FAT, the default) or \"2AP\".";

    [McpServerTool(Name = Attack, Title = "Attack", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes an attack by one of your NPCs on a character at the table." + WaitsForGm +
                 " Once approved, the NPC pays (1 AP + 1 FAT, or 2 AP, plus boosts), the target defends, and the result " +
                 "comes back (hit or miss, SV, damage). Cancelling before it resolves calls the attack off and refunds it. " +
                 "If you leave out the weapon you may be asked which one; otherwise it's the first melee weapon that reaches the target. " +
                 "With a battle map up, the map decides first (get_surroundings shows it): an NPC can't attack a target " +
                 "with no line of sight, beyond the weapon's Extreme range, or out of the melee weapon's reach (Range 1: 1 m between " +
                 "the tokens' edges, or 2: 4 m for a polearm or spear; get_surroundings' MeleeReach is its longest) (the call fails with the " +
                 "reason before the GM sees it; only the GM can allow those, from the GM table); the range and the moving " +
                 "flag are filled in from the map. Light (get_surroundings' Light per token): a ranged attack on a target in " +
                 "Dim light is at +1 TV; one the NPC only senses in the dark (OnlySensed, Light Unseen) is at +2 TV in melee " +
                 "and +4 TV ranged (firing blind where it senses it); the defender's side starts at that and can change it. " +
                 "A target it doesn't see at all can't be named: fire blind at a spot instead (atX/atY in squares: where it " +
                 "last saw it, from get_surroundings' LastSeen, or a noise): whoever is there is attacked at +4 TV ranged, " +
                 "+2 melee (the spot within reach); if nobody is, the attack is still made (paid, rounds used) and misses, " +
                 "and the GM is told. The target's size (its species': " + SpeciesSizes.TvList + " against a ranged " +
                 "attack; get_surroundings' Size) is filled in on its defense, with a map or without. The map's facts are taken " +
                 "again when the exchange resolves: if the NPC or its target moved meanwhile, a ranged attack counts that side as " +
                 "moving (-2 AV, or +2 TV), and the range and cover follow where they are now (only what the map filled in: " +
                 "a value you named stays yours); a target now out of reach, beyond Extreme range or out of sight calls the " +
                 "attack off and refunds it (unless the GM allowed it). The result's MapChanges says what changed. " +
                 "By default (finding 1) the call does NOT hold your round for the exchange: once the GM approves and the " +
                 "attack is locked in (paid, confirmed) it returns at once with outcome Done, the exchange's InteractionId " +
                 "and a message like \"<npc> attacks <target>: locked in; it resolves when <target> defends or the round " +
                 "ends - wait_for_npc_turn reports the result\". The result arrives later through wait_for_npc_turn as an " +
                 "AttackResolved need carrying the same exchange result this tool used to return (hit or miss, SV, damage, " +
                 "wounds, map changes), or AttackCancelled when it was called off (refunded). waitForResult true keeps the " +
                 "old behaviour - the call waits for the exchange and carries its result (Exchange) - for clients that run " +
                 "tools as tasks.")]
    public async Task<AgentActionResult> AttackAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The attacking NPC's character id.")] int npcId,
        [Description("The target's character id, from get_table_state (one it sees or senses). Leave out to fire blind at atX/atY.")] int? targetId = null,
        [Description("Optional weapon name, from get_npc's equipped items (also \"Punch\" or \"Kick\").")] string? weapon = null,
        [Description(PayWithDescription)] string? payWith = null,
        [Description("Optional AP spent for +1 AV each.")] int apBoost = 0,
        [Description("Optional FAT spent for +1 AV each.")] int fatBoost = 0,
        [Description("Optional called shot (-2 AV): Head, Torso, LeftArm, RightArm, LeftLeg or RightLeg.")] string? calledShot = null,
        [Description("Optional: the NPC is moving (-2 AV). Default: for a ranged attack, whether its token has moved this round on the battle map; else not moving.")] bool? moving = null,
        [Description("Ranged only: Short, Medium, Long or Extreme. Default: from the distance on the battle map when one is up (no line of sight, beyond Extreme and melee out of reach are refused), else Medium.")] string? range = null,
        [Description("Ranged only: Single (default), Burst or Suppression, if the weapon supports it.")] string? fireMode = null,
        [Description("Firing blind: the spot's x in squares (with atY), instead of a target (stage 16: +4 TV ranged, +2 melee).")] double? atX = null,
        [Description("Firing blind: the spot's y in squares (with atX).")] double? atY = null,
        [Description("Wait for the exchange to resolve and carry its result (Exchange), the old behaviour: the call " +
                     "holds your round for it. Default false: the call returns at lock-in and wait_for_npc_turn reports " +
                     "the result (AttackResolved / AttackCancelled).")] bool waitForResult = false,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(async () =>
        {
            if ((atX == null) != (atY == null))
                throw new McpException("Give both atX and atY to fire blind at a spot.");
            GameMechanics.Map.MapPoint? at = atX is { } ax && atY is { } ay ? new GameMechanics.Map.MapPoint(ax, ay) : null;
            if (at == null && targetId == null)
                throw new McpException("Name a target (targetId) or a spot to fire blind at (atX and atY).");
            var choices = new AttackChoices
            {
                CostType = ParseCost(payWith),
                APBoost = NotNegative(apBoost, nameof(apBoost)),
                FATBoost = NotNegative(fatBoost, nameof(fatBoost)),
                CalledShotLocation = ParseEnum<HitLocation>(calledShot, nameof(calledShot)),
                IsMoving = moving ?? false,
                MovingFromMap = moving == null,
                Range = ParseEnum<RangeCategory>(range, nameof(range)),
                FireMode = ParseEnum<FireMode>(fireMode, nameof(fireMode))
            };

            if (string.IsNullOrWhiteSpace(weapon))
            {
                var names = await actions.GetWeaponNamesAsync(tableId, npcId);
                if (names.Count > 1)
                    weapon = await NpcAgentCallMode.AskChoiceAsync(request, "weapon",
                        "Which weapon should the NPC attack with?", "Weapon",
                        [.. names.Select(n => (n, n))], cancellationToken);
            }

            return await actions.AttackAsync(tableId, npcId, targetId ?? 0, weapon, choices, cancellationToken, at, waitForResult);
        });
    }

    [McpServerTool(Name = Defend, Title = "Defend", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes how one of your NPCs defends against an attack on it (an interaction from get_pending_attacks)." +
                 WaitsForGm + " Once approved the defense is locked in (an active defense costs 1 AP + 1 FAT, or 2 AP, " +
                 "plus boosts); when the attacker has confirmed, the exchange resolves, the hit is applied to the NPC " +
                 "and the result comes back. An approved defense goes ahead even if you stop waiting. If you leave out " +
                 "the defense, the NPC's stance picks it when it can (parry mode: Parry, DodgeFocus: Dodge, " +
                 "BlockWithShield: ShieldBlock); otherwise you may be asked, or it's Passive (free). Against an attacker the " +
                 "NPC can't see (in the dark, invisible, out of its sight: the map from its side) only Passive is allowed. " +
                 "The light's TV modifier (light) starts at the map's suggestion: +1 for a ranged attack on it in dim light, " +
                 "+2 for a melee attacker that can't see it, +4 for a shot fired blind. Against a ranged attack prone and crouching (+2 TV each) start at " +
                 "how its token stands on the map (set_posture), and the target size modifier (size) starts at " +
                 "the NPC's species' size (" + SpeciesSizes.TvList + "; get_surroundings and get_npc give it). The map's " +
                 "facts are taken again when the exchange resolves: cover, moving, prone/crouching and light left at the map's " +
                 "suggestion follow where the tokens are (and how the NPC's token lies) then (a value you named stays yours), " +
                 "and the result's MapChanges says what changed. The NPC may also cast an instant as the defense (defense \"Power\", with power): get_pending_attacks' " +
                 "Reactions lists the instants it can cast as a reaction now (its skill id and name); the cast is paid " +
                 "as its cast at lock-in, never refunded - its boosts are the cast's (apBoost/fatBoost, +1 AS each on " +
                 "the cast's roll, paid as its cost pays them) and its any-one-school mana ({M}) is paid from anySchool " +
                 "(as counter_power's). Against a resisted power (get_pending_attacks' ResistWith) " +
                 "the NPC rolls its resistance instead: free, not an action; the defense, boosts, cover and light named are ignored.")]
    public async Task<AgentActionResult> DefendAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The attack's interaction id, from get_pending_attacks.")] Guid interactionId,
        [Description("Optional: Passive, Dodge, Parry (melee only, needs a melee weapon in hand), ShieldBlock (needs a " +
                     "shield) or Power (casts an instant as the defense; name it with power).")]
        string? defense = null,
        [Description(PayWithDescription)] string? payWith = null,
        [Description("Optional, for defense \"Power\": the instant to cast as the defense, its skill id or name from " +
                     "get_pending_attacks' Reactions (the instants the NPC can cast as a reaction now).")] string? power = null,
        [Description("Optional, for defense \"Power\": the one school the instant's any-one-school mana ({M}) is " +
                     "paid from, its id or name (as counter_power's anySchool).")] string? anySchool = null,
        [Description("Optional AP spent for +1 TV each (active defenses; for defense \"Power\": the cast's " +
                     "+1 AS each, paid as its cost pays them).")] int apBoost = 0,
        [Description("Optional FAT spent for +1 TV each (active defenses; for defense \"Power\": the cast's " +
                     "+1 AS each, paid as its cost pays them).")] int fatBoost = 0,
        [Description("Optional, against ranged attacks: the NPC is moving. Default: whether its token has moved this round on the battle map.")] bool? moving = null,
        [Description("Optional, against ranged attacks: the NPC is prone (+2 TV). Default: whether its token is prone on the battle map (set_posture).")] bool? prone = null,
        [Description("Optional, against ranged attacks: the NPC is crouching (+2 TV). Default: whether its token is crouching on the battle map.")] bool? crouching = null,
        [Description("Optional cover: None, Half, ThreeQuarters or Full. Default: what the battle map suggests against a ranged attack " +
                     "(walls, and ½ cover for anyone standing in the line of fire, never someone prone; get_pending_attacks gives it), else None.")] string? cover = null,
        [Description("Optional: the light's TV modifier, 0 to 4. Default: what the battle map suggests (dim +1 ranged, unseen +2 melee, firing blind +4).")] int? light = null,
        [Description("Optional, against ranged attacks: the NPC's size by name, " + SpeciesSizes.NameList + " (not a number). Default: its species' size.")] string? size = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(async () =>
        {
            var defenseType = ParseEnum<DefenseType>(defense, nameof(defense));
            var costType = ParseCost(payWith);
            int ap = NotNegative(apBoost, nameof(apBoost)), fat = NotNegative(fatBoost, nameof(fatBoost));
            var coverType = ParseEnum<CoverType>(cover, nameof(cover)) ?? await actions.GetSuggestedCoverAsync(tableId, interactionId);
            var isMoving = moving ?? await actions.GetSuggestedMovingAsync(tableId, interactionId);
            var lightTV = light ?? await actions.GetSuggestedLightAsync(tableId, interactionId);
            // Stage 21: prone and crouching from the token's posture now (not when the attack was made) unless the agent says
            // (stage 19: the posture they came from is kept on the defense, so a default the agent left follows the token
            // at resolution)
            var (mapProne, mapCrouching, postureFrom) = prone == null || crouching == null
                ? await actions.GetSuggestedPostureAsync(tableId, interactionId)
                : (false, false, null);
            var isProne = prone ?? mapProne;
            var isCrouching = crouching ?? mapCrouching;
            // Stage 20: null keeps the NPC's species' size
            TargetSize? targetSize = ParseSize(size);
            // As on a player's defense panel: the NPC's stance picks the defense when it can be made
            // with these choices
            defenseType ??= await actions.GetPreferredDefenseAsync(tableId, interactionId, new DefenseChoices
            {
                CostType = costType, APBoost = ap, FATBoost = fat,
                IsMoving = isMoving, IsProne = isProne, IsCrouching = isCrouching, MapPostureBuiltFrom = postureFrom,
                Cover = coverType, Size = targetSize, LightTV = lightTV
            });
            if (defenseType is null)
            {
                var available = await actions.GetDefensesAsync(tableId, interactionId);
                if (available.Count > 1)
                {
                    var chosen = await NpcAgentCallMode.AskChoiceAsync(request, "defense",
                        "How should the NPC defend?", "Defense",
                        [.. available.Select(d => (d.ToString(), d.ToString()))], cancellationToken);
                    defenseType = ParseEnum<DefenseType>(chosen, nameof(defense));
                }
            }

            var choices = new DefenseChoices
            {
                DefenseType = defenseType ?? DefenseType.Passive,
                CostType = costType,
                APBoost = ap,
                FATBoost = fat,
                IsMoving = isMoving,
                IsProne = isProne,
                IsCrouching = isCrouching,
                MapPostureBuiltFrom = postureFrom,
                Cover = coverType,
                Size = targetSize,
                LightTV = lightTV
            };
            return await actions.DefendAsync(tableId, interactionId, choices, power, anySchool, cancellationToken);
        });
    }

    [McpServerTool(Name = SetStance, Title = "Set stance", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes a combat stance for one of your NPCs, as a player picks one on the Play page. ParryMode is " +
                 "an action (1 AP + 1 FAT, or 2 AP) and needs a melee weapon in hand: after it, the NPC's parries " +
                 "against melee attacks are free (a boost is still paid) until it takes any other action (an " +
                 "attack, a dodge, a shield block...). DodgeFocus and BlockWithShield (needs a shield) are free and " +
                 "make that defense the default; Normal drops the stance. The stance sets the defense `defend` " +
                 "uses when you don't name one." + WaitsForGm)]
    public async Task<AgentActionResult> SetStanceAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("Normal, ParryMode, DodgeFocus or BlockWithShield.")] string stance,
        [Description(PayWithDescription + " (ParryMode only)")] string? payWith = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() =>
        {
            var chosen = ParseEnum<CombatStance>(stance, nameof(stance))
                ?? throw new McpException("stance must be Normal, ParryMode, DodgeFocus or BlockWithShield.");
            return actions.SetStanceAsync(tableId, npcId, chosen, ParseCost(payWith), cancellationToken);
        });
    }

    [McpServerTool(Name = SetDisposition, Title = "Set disposition", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes an NPC's disposition change: for an NPC that surrenders, switches sides, is won over " +
                 "(bribed or persuaded), turns on the party, or is betrayed. `disposition`: `Hostile` (fights the party), " +
                 "`Neutral` (fights no one unless attacked) or `Friendly` (on the party's side: helps and protects the " +
                 "player characters, fights Hostile NPCs). `reason` (optional) is shown to the GM with the proposal. " +
                 "The GM must approve it first. Refused while the NPC is dead or already has that disposition." +
                 WaitsForGm)]
    public async Task<AgentActionResult> SetDispositionAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("Hostile, Neutral or Friendly (any case).")] string disposition,
        [Description("Optional reason for the turn, shown to the GM with the proposal.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() =>
        {
            var chosen = ParseEnum<Threa.Dal.Dto.NpcDisposition>(disposition, nameof(disposition))
                ?? throw new McpException("disposition must be Hostile, Neutral or Friendly.");
            return actions.SetDispositionAsync(tableId, npcId, chosen, reason, cancellationToken);
        });
    }

    [McpServerTool(Name = Reveal, Title = "Step an NPC out of hiding", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your hidden NPCs steps out of hiding: \"the NPC steps out of hiding: propose " +
                 "making it visible to the players\". " + WaitsForGm +
                 " On approval the NPC is made visible to the players - the GM's own reveal command: its token comes " +
                 "back on the players' maps too, and what players' searches found of it while it hid stays found. " +
                 "Spawned NPCs are hidden until the GM reveals them (finding 5), and a hidden NPC's `say` goes to the " +
                 "GM only - its result says so. Refused at once when the NPC is already visible to the players (or " +
                 "dead, or gone from the table); on approval the state is checked again with fresh state: the GM may " +
                 "have revealed it while the proposal waited - that is done then, and the result says so. Not an " +
                 "action: no AP or FAT, and it doesn't break the NPC's concentration.")]
    public async Task<AgentActionResult> RevealAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id (a hidden one, from get_table_state: VisibleToPlayers false).")] int npcId,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.RevealAsync(tableId, npcId, cancellationToken));
    }

    [McpServerTool(Name = Say, Title = "Have an NPC say a line", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes a line of speech by one of your NPCs: `text` (trimmed, 1 to 500 characters), spoken in " +
                 "character, and optional `toId` (a character at the table it speaks to). " +
                 "The GM approves or rejects it first, and on approval the table's log carries the line (the NPC's " +
                 "name as its source), so the players hear it - a hidden NPC's line is the GM's to see (finding 5: " +
                 "the result of one says so - \"heard by the GM only\" - and points at `reveal`: propose it first " +
                 "if the players should hear the line). Not an " +
                 "action: no AP or FAT, no -1 AS for having acted, and it doesn't break the NPC's concentration. " +
                 "Keep lines short; never let the NPC say what only the GM knows (a GM-only log line, its Notes " +
                 "or TemplateNotes) or what it can't know. A surrender or a parley can go with `set_disposition`. " +
                 "Refused at once while the NPC is dead or passed out (it can't speak) or `toId` isn't at the table." +
                 WaitsForGm)]
    public async Task<AgentActionResult> SayAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("What the NPC says: trimmed, 1 to 500 characters.")] string text,
        [Description("Optional: the character it speaks to (its id, from get_table_state).")] int? toId = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.SayAsync(tableId, npcId, Required(text, nameof(text)), toId, cancellationToken));
    }

    [McpServerTool(Name = UseSkill, Title = "Use a skill or attribute", ReadOnly = false, Destructive = false,
        Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes a skill check (a skill from get_npc, or one a loaded chip grants) or an attribute check " +
                 "(STR, DEX, END, INT, ITT, WIL, PHY or SOC) for one of your NPCs against a TV, as a player's Use Skill " +
                 "or Action: AS + 4dF+ vs TV, success at SV 0+. TV 8 is a standard task; the GM may set another. It's " +
                 "an action (1 AP + 1 FAT, or 2 AP, plus boosts, each +1 AS) and ends any concentration. A skill " +
                 "that needs concentration first starts it instead (the action and boosts are paid now) and is rolled " +
                 "when it completes (its AS then, with the boosts, the -1 AS of a later action and the light as at the start): " +
                 "get_npc's LastConcentrationCheck has that roll; one with " +
                 "concentration after use starts that on a success. A skill that takes a full round or longer (get_npc's " +
                 "TakesRounds: 1 a full round, N rounds) is the NPC's only action that round: refused once it has acted or " +
                 "spent AP this round, paid now, the rest of its AP held; it's rolled at the end of its last round (get_npc's " +
                 "LastConcentrationCheck), and an active defense or a failed Focus check spoils it." + WaitsForGm +
                 " With a battle map up, the light changes the AS by the skill's sight setting (stage 16): uses sight " +
                 "(Awareness, noticing) -2 dim, -4 dark, on what is noticed when you name it (noticeId: also -1 per doubling " +
                 "of its distance past 25 m, halved if it moved this round, its distance divided by a far sight's " +
                 "magnification; get_surroundings' NoticingModifier), else where the NPC stands; fine visual work (lockpicking, " +
                 "first aid) -1 dim, -4 dark where it stands, and reading is refused in the dark; stealth (hiding, sneaking) " +
                 "+1 dim, +2 dark where it stands, or -2 while it carries a lit light. The GM sees the modifier in the " +
                 "proposal. The result has the roll in Check and is logged at the table.")]
    public async Task<AgentActionResult> UseSkillAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The skill's name (or id), from get_npc. Leave out for an attribute check.")] string? skill = null,
        [Description("An attribute for an attribute check: STR, DEX, END, INT, ITT, WIL, PHY or SOC. Leave out for a skill check.")] string? attribute = null,
        [Description("The target value (default 8, a standard task).")] int targetValue = GameRules.StandardTV,
        [Description(PayWithDescription)] string? payWith = null,
        [Description("Optional AP spent for +1 AS each.")] int apBoost = 0,
        [Description("Optional FAT spent for +1 AS each.")] int fatBoost = 0,
        [Description("Optional, for a check that uses sight: the character it notices (its id): the light on it and its distance count.")] int? noticeId = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.UseSkillAsync(tableId, npcId,
            string.IsNullOrWhiteSpace(skill) ? null : skill.Trim(),
            string.IsNullOrWhiteSpace(attribute) ? null : attribute.Trim(),
            targetValue, ParseCost(payWith), NotNegative(apBoost, nameof(apBoost)), NotNegative(fatBoost, nameof(fatBoost)),
            cancellationToken, noticeId));
    }

    [McpServerTool(Name = TakeAction, Title = "Take a named action", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes a named action by one of your NPCs - \"Bar the door\", \"Light the torch\" - as a player's " +
                 "Anonymous Action does (design/ACTIONS.md \"How Long an Action Takes\"). `name` (trimmed, 1 to 80 characters) " +
                 "says what it is; `rounds` says how long it takes: 0 one action (the default), 1 a full round, or N rounds. " +
                 "One action needs an `attribute` to roll (STR, DEX, END, INT, ITT, WIL, PHY or SOC) against `targetValue` " +
                 "(default 8): AS + 4dF+ vs TV, success at SV 0+. A full round or longer rolls nothing and takes effect at " +
                 "the end of its last round, unless you name an `attribute` for it - then it is rolled then (its AS as it " +
                 "stands then, and get_npc's LastConcentrationCheck has the result). A long action is the NPC's only " +
                 "action that round: it holds the round's other AP, and an active defense or a failed Focus check spoils it. " +
                 "It is an action (1 AP + 1 FAT, or 2 AP, plus boosts with an attribute, each +1 AS) and it ends any " +
                 "concentration. Prefer `use_skill` when a skill fits (its own AS, its concentration and its light) and " +
                 "`say` when the NPC is only talking; this is for what no skill covers." + WaitsForGm +
                 " Refused at once (a tool error) on a bad name, rounds or attribute, or when the NPC can't act or pay.")]
    public async Task<AgentActionResult> TakeActionAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("What the action is, in a few words (\"Bar the door\"): trimmed, 1 to 80 characters.")] string name,
        [Description("How long it takes: 0 one action (the default), 1 a full round, or N rounds (2 or more).")] int rounds = 0,
        [Description("An attribute for the roll: STR, DEX, END, INT, ITT, WIL, PHY or SOC. Required for one action; " +
                    "leave out for a full round or longer that rolls nothing.")] string? attribute = null,
        [Description("The target value (default 8, a standard task).")] int targetValue = GameRules.StandardTV,
        [Description(PayWithDescription)] string? payWith = null,
        [Description("Optional AP spent for +1 AS each (with an attribute).")] int apBoost = 0,
        [Description("Optional FAT spent for +1 AS each (with an attribute).")] int fatBoost = 0,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.TakeActionAsync(tableId, npcId, Required(name, nameof(name)), rounds,
            string.IsNullOrWhiteSpace(attribute) ? null : attribute.Trim(), targetValue, ParseCost(payWith),
            NotNegative(apBoost, nameof(apBoost)), NotNegative(fatBoost, nameof(fatBoost)), cancellationToken));
    }

    [McpServerTool(Name = Treat, Title = "Give medical treatment", ReadOnly = false, Destructive = false,
        Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes medical treatment by one of your NPCs, as a player's Medical: its medical skill (First-Aid, " +
                 "Nursing, Doctor...) + 4dF+ vs TV 8, an action (1 AP + 1 FAT, or 2 AP, plus boosts, each +1 AS) that ends " +
                 "any concentration. The healing table turns the SV into FAT/VIT healing. A success starts the NPC's " +
                 "treatment concentration (often many rounds; another action or an active defense breaks it), and the " +
                 "patient, the NPC itself or another character at the table, is healed when it completes." + WaitsForGm +
                 " The roll and the healing are in Check, and it's logged at the table. With a battle map up, another patient must be " +
                 "within the NPC's reach (Range 1: 1 m between the tokens' edges, with a line of sight; get_surroundings' Meters): " +
                 "else the call fails with the reason before the GM sees it (only the GM can allow it, from the GM table). " +
                 "Treating itself is never refused.")]
    public async Task<AgentActionResult> TreatAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The healing NPC's character id.")] int npcId,
        [Description("The patient's character id, from get_table_state; leave out for the NPC itself.")] int? targetId = null,
        [Description("A medical skill's name, from get_npc; leave out for the NPC's best one.")] string? skill = null,
        [Description(PayWithDescription)] string? payWith = null,
        [Description("Optional AP spent for +1 AS each.")] int apBoost = 0,
        [Description("Optional FAT spent for +1 AS each.")] int fatBoost = 0,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.TreatAsync(tableId, npcId, targetId ?? npcId,
            string.IsNullOrWhiteSpace(skill) ? null : skill.Trim(), ParseCost(payWith),
            NotNegative(apBoost, nameof(apBoost)), NotNegative(fatBoost, nameof(fatBoost)), cancellationToken));
    }

    [McpServerTool(Name = Rest, Title = "Rest", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs rests instead of acting this round, as a player's Rest: it rests with " +
                 "1 AP or more (up to the AP it has), each recovering 1 FAT at the end of the round, and the round's " +
                 "other AP is held. Only before the NPC has acted or spent AP this round, and only with FAT to recover " +
                 "(a passed-out or dead NPC can't). It's a full-round action: it ends concentration and parry mode, " +
                 "and an active defense this round spoils it (no FAT recovered), as does failing a passive defense's " +
                 "Focus check against an attack." + WaitsForGm)]
    public async Task<AgentActionResult> RestAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("AP to rest with (1 FAT recovered each).")] int ap = 1,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.RestAsync(tableId, npcId, ap, cancellationToken));
    }

    [McpServerTool(Name = "get_ammo", Title = "Get an NPC's ammo",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists one of your NPCs' ranged weapons with their loaded rounds and capacity, and the ammo the NPC " +
                 "carries that fits each: magazines and loose rounds, with how many rounds a reload from it loads and " +
                 "the game rounds of concentration that takes (0: immediate).")]
    public async Task<WeaponAmmo> GetAmmoAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId)
    {
        try
        {
            return new(await actions.GetAmmoAsync(TableIdOf(request), npcId));
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException)
        {
            throw new McpException(ex.Message);
        }
    }

    /// <summary>Structured output must be an object, so the list is wrapped.</summary>
    public sealed record WeaponAmmo(IReadOnlyList<AgentWeaponAmmo> Weapons);

    [McpServerTool(Name = Reload, Title = "Reload", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs reloads a ranged weapon, as a player's Reload: in combat an action " +
                 "(1 AP + 1 FAT, or 2 AP) that ends any concentration; out of combat it costs nothing (free out of " +
                 "combat). A magazine (or a single loose round) loads at once; more loose rounds take concentration, " +
                 "3 rounds per game round, and load when it completes (another action breaks it; out of combat the " +
                 "rounds still take the game time). get_ammo lists the ammo that fits." + WaitsForGm)]
    public async Task<AgentActionResult> ReloadAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The ranged weapon's name; leave out when the NPC has only one.")] string? weapon = null,
        [Description("The magazine or loose ammo's name, from get_ammo; leave out for the fullest magazine that fits, " +
                     "else the largest stack of loose rounds.")] string? ammo = null,
        [Description(PayWithDescription)] string? payWith = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.ReloadAsync(tableId, npcId,
            string.IsNullOrWhiteSpace(weapon) ? null : weapon.Trim(),
            string.IsNullOrWhiteSpace(ammo) ? null : ammo.Trim(),
            ParseCost(payWith), cancellationToken));
    }

    [McpServerTool(Name = Unload, Title = "Unload", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs unloads rounds from a ranged weapon, as a player's Unload: in " +
                 "combat an action (1 AP + 1 FAT, or 2 AP) that ends any concentration; out of combat it costs " +
                 "nothing (free out of combat). One round comes out at once, into the NPC's loose ammo; more take " +
                 "concentration, 3 rounds per game round." + WaitsForGm)]
    public async Task<AgentActionResult> UnloadAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The ranged weapon's name; leave out when the NPC has only one.")] string? weapon = null,
        [Description("Rounds to take out; leave out for all of them.")] int? rounds = null,
        [Description(PayWithDescription)] string? payWith = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.UnloadAsync(tableId, npcId,
            string.IsNullOrWhiteSpace(weapon) ? null : weapon.Trim(), rounds, ParseCost(payWith), cancellationToken));
    }

    [McpServerTool(Name = "get_inventory", Title = "Get an NPC's inventory",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists everything one of your NPCs carries: each item's id, what's equipped and in which slots, the " +
                 "slots an item goes in (Fits; a one-handed item goes in either hand, a ring on any finger), the " +
                 "container (or Skillwire, for a slotted chip) it's in, whether a curse keeps it on, and what changing " +
                 "it takes in combat (InCombat: Action, or NotInCombat). Pools: the pools the item holds (a battery, " +
                 "charges, a light's fuel; design/POWERS.md \"Built (stage 2c)\"), what an item power's costs draw on " +
                 "(item:battery, item:charges), and how each recharges (Recharge, RechargeSource); PowerCost: what the " +
                 "item's power-setting effects cost, in words (toggle_effect and use_item pay them); NotNow on a " +
                 "toggle and UseNotNow on the item: why switching it on or use_item would be refused now.")]
    public async Task<Inventory> GetInventoryAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId)
    {
        try
        {
            return new(await actions.GetInventoryAsync(TableIdOf(request), npcId));
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException)
        {
            throw new McpException(ex.Message);
        }
    }

    /// <summary>Structured output must be an object, so the list is wrapped.</summary>
    public sealed record Inventory(IReadOnlyList<AgentInventoryItem> Items);

    private const string EquipCosts =
        " Out of combat it's free. In combat, drawing, stowing or swapping what's in hand (weapons, shields), jewelry " +
        "and skill chips is an action (1 AP + 1 FAT, or 2 AP) that ends any concentration and parry mode; armor, " +
        "clothing, implants and other worn gear can't be changed during combat.";

    [McpServerTool(Name = Equip, Title = "Equip an item", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs equips an item it carries (from get_inventory), as a player does on the " +
                 "Play page: it goes in the slot you name (or its own), replacing what's there (not a cursed item), and " +
                 "comes out of a container first. A skill chip is slotted into the NPC's Skillwire instead." + EquipCosts +
                 WaitsForGm)]
    public async Task<AgentActionResult> EquipAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The item's id or name, from get_inventory.")] string item,
        [Description("Optional slot, from the item's Fits (e.g. MainHand, OffHand, FingerLeft2); needed when it may go in " +
                     "several. A one-handed weapon goes in either hand.")] string? slot = null,
        [Description(PayWithDescription + " (in combat)")] string? payWith = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.EquipAsync(tableId, npcId, Required(item, nameof(item)),
            ParseEnum<Threa.Dal.Dto.EquipmentSlot>(slot, nameof(slot)), ParseCost(payWith), cancellationToken));
    }

    [McpServerTool(Name = Unequip, Title = "Unequip an item", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs takes off or stows an equipped item into its inventory (a slotted skill " +
                 "chip comes out of its Skillwire), as on the Play page. A cursed item can't be." + EquipCosts + WaitsForGm)]
    public async Task<AgentActionResult> UnequipAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The item's id or name, from get_inventory.")] string item,
        [Description(PayWithDescription + " (in combat)")] string? payWith = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.UnequipAsync(tableId, npcId, Required(item, nameof(item)),
            ParseCost(payWith), cancellationToken));
    }

    [McpServerTool(Name = ToggleEffect, Title = "Turn an item effect on or off", ReadOnly = false, Destructive = false,
        Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes turning a toggleable effect of one of your NPCs' equipped items on or off (an implant such as " +
                 "wired reflexes, a ring, a visor; lighting or putting out a torch, lantern or flashlight in hand: its light " +
                 "lights the map around the NPC, its cone where the NPC faces, and burns its fuel), as a player does on the Play page. get_inventory lists each item's " +
                 "Toggles with their AP cost and whether they're on. The cost (often free, sometimes 1 AP) isn't an action: " +
                 "no multiple-action penalty, and concentration goes on. Turning one on may take a full round or longer " +
                 "(OnTakesRounds; lighting a torch: 1): then it's the NPC's only action that round (refused once it has acted " +
                 "or spent AP this round; it ends concentration) and the effect comes on at the end of its last round; an " +
                 "active defense or a failed Focus check spoils it. Turning one off is always at once." + WaitsForGm)]
    public async Task<AgentActionResult> ToggleEffectAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The equipped item's id or name, from get_inventory.")] string item,
        [Description("true to turn it on, false to turn it off.")] bool on,
        [Description("The effect's name, from the item's Toggles; leave out when it has only one.")] string? effect = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.ToggleEffectAsync(tableId, npcId, Required(item, nameof(item)),
            string.IsNullOrWhiteSpace(effect) ? null : effect.Trim(), on, cancellationToken));
    }

    [McpServerTool(Name = UseItem, Title = "Use an item", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs uses an item it carries (a potion, a stim, food; get_inventory marks " +
                 "Usable ones), as a player does on the Play page: an action (1 AP + 1 FAT, or 2 AP) that ends any " +
                 "concentration. Its On Use effects apply for their duration, and a consumable is used up (one from its " +
                 "stack). An item with no recorded effects is still used; the GM applies what it does. Using one may take a " +
                 "full round or longer (get_inventory's UseTakesRounds): then it's the NPC's only action that round and its " +
                 "effects apply at the end of its last round; an active defense or a failed Focus check spoils it." + WaitsForGm)]
    public async Task<AgentActionResult> UseItemAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The item's id or name, from get_inventory.")] string item,
        [Description(PayWithDescription)] string? payWith = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.UseItemAsync(tableId, npcId, Required(item, nameof(item)),
            ParseCost(payWith), cancellationToken));
    }

    [McpServerTool(Name = ActivatePower, Title = "Cast a power", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs casts a power (get_npc lists its Powers: Name, Schools, Cost, TV, " +
                 "Check, Speed - instant, sorcery or ritual - and NotCastable: why it can't be cast now), through the " +
                 "same services a player's Magic tab casts with (design/POWERS.md \"Built (stage 12)\")." +
                 " The GM approves or rejects it first: as a task (tasks extension) it stays working until the GM " +
                 "decides; as a plain call it waits just as long - but a power attack's exchange no longer holds the " +
                 "call by default (see waitForResult)." +
                 " The cast's refusals come back at once, before the GM sees anything (nothing is queued); a ritual's " +
                 "begin pre-checks (suppression, who it's begun for) come back at once too. A ritual power is never " +
                 "cast: this tool begins it as an extended action instead (the caster joins at once; work it with " +
                 "take_step, others join it with join_extended_action). A cast that offers itself to its target " +
                 "returns once the offer is made (the target answers it later, stage 5c: a PowerOffer need, " +
                 "answer_power_offer). An attack's exchange is reported " +
                 "like the `attack` tool's (finding 1): by default the call returns at lock-in (paid, confirmed) with " +
                 "the exchange's InteractionId, and wait_for_npc_turn carries the result as an AttackResolved (or " +
                 "AttackCancelled) need - waitForResult true waits for it, the old behaviour. An area's or a chain's " +
                 "exchanges are reported, not waited on. A power that takes a full round or longer (get_npc's TakesRounds) starts " +
                 "as a full-round action - the tool returns \"started, it lands when the casting completes\", no " +
                 "exchange yet - and its attack, area, chain or place completes when the casting does (stage 10c); " +
                 "faster steps are an option (+1 TV a step), not a necessity. The NPC acts as the GM's hand " +
                 "(design/NPC_AGENT_MCP.md \"7. Powers\"): what it may do is what the GM's own account may do at " +
                 "the table.")]
    public async Task<AgentActionResult> ActivatePowerAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The power's skill id or name, from get_npc's Powers.")] string power,
        [Description("Optional: the target's character id. Leave out (or name the NPC) for the NPC itself (a Self " +
                     "power's only target). An area's, a place's or a chain's aim goes in areaX/areaY or " +
                     "areaAtCharacterId; a chain's targets in order, or an area's targets without a map, in targets.")] int? targetId = null,
        [Description("Optional, for an area or a place: the aim's spot on the map, in squares (with areaY).")] double? areaX = null,
        [Description("Optional, for an area or a place: the aim's spot's y (with areaX).")] double? areaY = null,
        [Description("Optional, for an area or a place: a character whose token the aim is at, instead of a spot.")] int? areaAtCharacterId = null,
        [Description("Optional: a chain's targets in order, or an area's targets without a map: comma-separated " +
                     "character ids.")] string? targets = null,
        [Description(PayWithDescription)] string? payWith = null,
        [Description("Optional: boost points, +1 AS each, paid as the cost pays them.")] int boost = 0,
        [Description("Optional: how the power's generic points are paid: \"AP\" (2 AP each, the default), \"AP+FAT\" " +
                     "(1 AP + 1 FAT each) or \"mana\" (genericPool).")] string? genericPay = null,
        [Description("Optional, with mana payment: the mana pool the generic points come from, its kind " +
                     "(\"mana:fire\") or a school's name or id (\"fire\", \"Fire\", case-insensitive).")] string? genericPool = null,
        [Description("Optional: the one school the any-one-school mana ({M}) is paid from, its id or name.")] string? anySchool = null,
        [Description("Optional: the power's X, paid before the roll.")] int x = 0,
        [Description("Optional: X's pool, its kind (\"mana:fire\") or a school's name or id; leave out for FAT.")] string? xPool = null,
        [Description("Optional: straight FAT pumped after a success.")] int pump = 0,
        [Description("Optional: the pump's pool, its kind or a school's name or id; leave out for FAT.")] string? pumpPool = null,
        [Description("Optional: VIT driven into FAT when a pool runs short.")] int driveVitality = 0,
        [Description("Optional: the most Drives the cast may make (default 1).")] int maxDrives = 1,
        [Description("Optional: skip the power's gestures.")] bool skipGestures = false,
        [Description("Optional: skip the power's vocals.")] bool skipVocals = false,
        [Description("Optional: skip the power's components.")] bool skipComponents = false,
        [Description("Optional: steps down the casting-time ladder (n rounds to n-1 ... to one action), +1 TV each.")] int fasterSteps = 0,
        [Description("For a power attack's exchange: wait for it to resolve and carry its result (Exchange), the old " +
                     "behaviour. Default false: the call returns at lock-in and wait_for_npc_turn reports the result.")]
        bool waitForResult = false,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.ActivatePowerAsync(tableId, npcId, new NpcAgentActions.AgentPowerCast
        {
            Skill = Required(power, nameof(power)),
            TargetId = targetId,
            AreaX = areaX,
            AreaY = areaY,
            AreaAtCharacterId = areaAtCharacterId,
            TargetIds = ParseIdList(targets, nameof(targets)),
            CostType = ParseCost(payWith),
            Boost = NotNegative(boost, nameof(boost)),
            GenericPayment = ParseGenericPayment(genericPay),
            GenericPool = string.IsNullOrWhiteSpace(genericPool) ? null : genericPool.Trim(),
            AnySchool = string.IsNullOrWhiteSpace(anySchool) ? null : anySchool.Trim(),
            X = NotNegative(x, nameof(x)),
            XPool = string.IsNullOrWhiteSpace(xPool) ? null : xPool.Trim(),
            Pump = NotNegative(pump, nameof(pump)),
            PumpPool = string.IsNullOrWhiteSpace(pumpPool) ? null : pumpPool.Trim(),
            DriveVitality = NotNegative(driveVitality, nameof(driveVitality)),
            MaxDrives = NotNegative(maxDrives, nameof(maxDrives)),
            SkipGestures = skipGestures,
            SkipVocals = skipVocals,
            SkipComponents = skipComponents,
            FasterSteps = NotNegative(fasterSteps, nameof(fasterSteps))
        }, cancellationToken, waitForResult));
    }

    [McpServerTool(Name = CounterPower, Title = "Counter a power", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs counters someone else's waiting power with an instant (design/POWERS.md " +
                 "\"Built (stage 5e)\", decision 33): an offer not yet answered or a power attack whose exchange hasn't " +
                 "resolved. get_npc lists the powers the NPC can counter now (Counters: what it is, who cast it and on " +
                 "whom); the instant it counters with is one of its instants (get_npc's Powers, the ones castable as a " +
                 "reaction). On approval PowerCounterService casts the counter: paid and rolled whatever the roll, its " +
                 "total at least the countered cast's stopping it. The refusals come back at once, before the GM sees " +
                 "anything (a default). A reaction takes no X, pump, Drive or faster steps.")]
    public async Task<AgentActionResult> CounterPowerAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("What is countered: \"Offer\" (a cast waiting for its target's answer) or \"Attack\" (a power " +
                     "attack's exchange), from get_npc's Counters.")] string kind,
        [Description("The countered power's id, from get_npc's Counters.")] Guid counteredId,
        [Description("The instant to counter with, its skill id or name (get_npc lists the NPC's powers).")] string skill,
        [Description(PayWithDescription)] string? payWith = null,
        [Description("Optional: boost points, +1 AS each, paid as the cost pays them.")] int boost = 0,
        [Description("Optional: how the instant's generic points are paid: \"AP\" (2 AP each, the default), \"AP+FAT\" " +
                     "(1 AP + 1 FAT each) or \"mana\" (genericPool).")] string? genericPay = null,
        [Description("Optional, with mana payment: the mana pool the generic points come from, its kind " +
                     "(\"mana:fire\") or a school's name or id (\"fire\", \"Fire\", case-insensitive).")] string? genericPool = null,
        [Description("Optional: the one school the any-one-school mana ({M}) is paid from, its id or name.")] string? anySchool = null,
        [Description("Optional: skip the instant's gestures.")] bool skipGestures = false,
        [Description("Optional: skip the instant's vocals.")] bool skipVocals = false,
        [Description("Optional: skip the instant's components.")] bool skipComponents = false,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.CounterPowerAsync(tableId, npcId,
            ParseEnum<CounterableKind>(kind, nameof(kind)) ?? throw new McpException("kind must be \"Offer\" or \"Attack\"."),
            counteredId, Required(skill, nameof(skill)), ParseCost(payWith), NotNegative(boost, nameof(boost)),
            ParseGenericPayment(genericPay), string.IsNullOrWhiteSpace(genericPool) ? null : genericPool.Trim(),
            string.IsNullOrWhiteSpace(anySchool) ? null : anySchool.Trim(),
            skipGestures, skipVocals, skipComponents, cancellationToken));
    }

    [McpServerTool(Name = RecoverPool, Title = "Gather mana", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs gathers mana for a school (design/POWERS.md \"Built (stage 2b)\"), as " +
                 "the Magic tab's Gather: the school's mana skill is rolled once against its TV plus the place's lean, " +
                 "and the mana comes in over minutes of concentration, 1 FAT each. Refused in combat, as a player's is " +
                 "(the refusal comes back at once, a default). On approval ManaGatheringService starts it: the " +
                 "concentration runs until the mana is in, the pool is full, the FAT would run out, or the table's clock " +
                 "moves it (an action, an active defense or an attack breaks it; what came in stays).")]
    public async Task<AgentActionResult> RecoverPoolAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The pool to gather for, its kind (\"mana:fire\", from get_npc's PowerPools) or a school's name or id " +
                     "(\"fire\", \"Fire\", case-insensitive).")] string pool,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.RecoverPoolAsync(tableId, npcId, Required(pool, nameof(pool)), cancellationToken));
    }

    [McpServerTool(Name = JoinExtendedAction, Title = "Join an extended action", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs joins a running extended action at the table (get_table_state's " +
                 "ExtendedActions: a ritual begun, or another undertaking; design/POWERS.md \"Built (stage 8a)\"). " +
                 "Joining ends its other concentration and puts on it the action's sustained concentration. On approval " +
                 "ExtendedActionService makes it (the service's checks are the NPC's, the agent acting for the GM). The " +
                 "GM's approval comes first (a default); the GM calls whose step it is (AgentExtendedAction's " +
                 "CalledCharacterId) and waits for it (wait_for_npc_turn reports it). Work the action with take_step.")]
    public async Task<AgentActionResult> JoinExtendedActionAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The extended action's id, from get_table_state's ExtendedActions.")] int actionId,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.JoinExtendedActionAsync(tableId, npcId, actionId, cancellationToken));
    }

    [McpServerTool(Name = TakeStep, Title = "Take a step in an extended action", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs takes a step in a running extended action it participates in " +
                 "(design/POWERS.md \"Built (stage 8a)\"): the skill's AS + boost + the multiple-action penalty + 4dF+ " +
                 "against the step TV now (risen for every step taken; get_table_state's ExtendedActions gives it, and " +
                 "the risk track with how much a failed step adds), its SV adding to the running AV. A step is an action " +
                 "(1 AP + 1 FAT, or 2 AP, plus its boost) that doesn't end the NPC's concentration on the action. A " +
                 "ritual's step can pour in power (mana, FAT or an outside source: power, powerPool, anySchool). On " +
                 "approval ExtendedActionService rolls it. The GM's approval comes first (a default); the GM calls whose " +
                 "step it is (wait_for_npc_turn reports it).")]
    public async Task<AgentActionResult> TakeStepAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The extended action's id, from get_table_state's ExtendedActions.")] int actionId,
        [Description("The step's skill, its id or name (the action's Skills when it lists them).")] string skill,
        [Description(PayWithDescription)] string? payWith = null,
        [Description("Optional: boost points, +1 AS each, paid as the cost pays them.")] int boost = 0,
        [Description("Optional: skip the step's components (a ritual step pouring in power).")] bool skipComponents = false,
        [Description("Optional: power poured into the step (a ritual step): points of mana, FAT or an outside source.")] int power = 0,
        [Description("Optional: where the poured power comes from, its kind (\"mana:fire\", \"source:<id>\") or a " +
                     "school's name or id; leave out for FAT.")] string? powerPool = null,
        [Description("Optional: the one school the any-one-school mana ({M}) is paid from, its id or name.")] string? anySchool = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.TakeExtendedStepAsync(tableId, npcId, actionId,
            Required(skill, nameof(skill)), ParseCost(payWith), NotNegative(boost, nameof(boost)), skipComponents,
            NotNegative(power, nameof(power)), string.IsNullOrWhiteSpace(powerPool) ? null : powerPool.Trim(),
            string.IsNullOrWhiteSpace(anySchool) ? null : anySchool.Trim(), cancellationToken));
    }

    [McpServerTool(Name = LeaveExtendedAction, Title = "Leave an extended action", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs leaves a running extended action it takes part in (get_table_state's " +
                 "ExtendedActions): its concentration on the action comes off with no penalty and it stops contributing. " +
                 "On a ruin-on-break action (a ritual's, by default) leaving before it ends ruins it, and the proposal " +
                 "says so for the GM to weigh. On approval ExtendedActionService makes it. The GM's approval comes first " +
                 "(a default).")]
    public async Task<AgentActionResult> LeaveExtendedActionAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The extended action's id, from get_table_state's ExtendedActions.")] int actionId,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.LeaveExtendedActionAsync(tableId, npcId, actionId, cancellationToken));
    }

    [McpServerTool(Name = CompleteExtendedAction, Title = "Complete an extended action", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes that one of your NPCs completes a running extended action it leads (get_table_state's " +
                 "ExtendedActions gives its LeaderId): only the action's leader may (the GM can too, by hand). A ritual " +
                 "begun from a power delivers its outcome as the cast's; any other undertaking just reports. On approval " +
                 "ExtendedActionService makes it. The GM's approval comes first (a default).")]
    public async Task<AgentActionResult> CompleteExtendedActionAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("The extended action's id, from get_table_state's ExtendedActions.")] int actionId,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.CompleteExtendedActionAsync(tableId, npcId, actionId, cancellationToken));
    }

    [McpServerTool(Name = BuyBackTime, Title = "Buy back time", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("While the GM calls for buy-backs (round timeline stage BuyBackCall), proposes how many phases one of " +
                 "your NPCs buys back: n phases gives an extra action at P-n for n × (1 AP + 1 FAT), or 2 AP each, " +
                 "keeping enough for the action. 0 declares no buy-back." + WaitsForGm +
                 " Once approved it's declared, hidden like everyone's until the GM closes the call.")]
    public async Task<AgentActionResult> BuyBackTimeAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("Phases to buy back (0 = none).")] int phases,
        [Description(PayWithDescription)] string? payWith = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() => actions.BuyBackAsync(tableId, npcId, phases, ParseCost(payWith), cancellationToken));
    }

    [McpServerTool(Name = ActInNextPhase, Title = "Act in the next phase", ReadOnly = false, Destructive = false,
        Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("While the GM calls for buy-forwards (round timeline stage BuyForwardCall), proposes that one of your NPCs " +
                 "acts in the called phase: \"held\" uses its regular action held from P (free, once a round, only if it " +
                 "hasn't acted in P), \"extra\" buys another action (1 AP + 1 FAT, or 2 AP, on top of the action)." + WaitsForGm +
                 " Once approved it's declared, hidden until the GM closes the call. An NPC that doesn't act needs no call.")]
    public async Task<AgentActionResult> ActInNextPhaseAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("\"held\" or \"extra\".")] string action,
        [Description(PayWithDescription)] string? payWith = null,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() =>
        {
            var kind = action?.Trim().ToLowerInvariant() switch
            {
                "held" => PhaseSlotKind.Held,
                "extra" => PhaseSlotKind.Extra,
                _ => throw new McpException("action must be \"held\" or \"extra\".")
            };
            return actions.BuyForwardAsync(tableId, npcId, kind, ParseCost(payWith), cancellationToken);
        });
    }

    [McpServerTool(Name = "get_surroundings", Title = "Get an NPC's surroundings on the battle map",
        // Not read-only: looking updates what the NPC remembers seeing (its last-seen records)
        ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("What one of your NPCs sees on the table's battle map, from its own eyes (walls, closed doors and darkness " +
                 "hide things; the GM showing the players the whole map doesn't change what an NPC sees): every token it sees now (character id, name, PlayerCharacter/Npc/Object, position in squares, " +
                 "Meters between the tokens' edges, RangeValue, Bearing in degrees clockwise from north = up the map, Compass, " +
                 "the Cover it has against the NPC's ranged attack (InTheWay: who stands in the line of fire to it, \"Bram in the way\", " +
                 "\"someone\" for a person the NPC doesn't see or only senses: ½ cover unless walls give more), InMeleeReach (within MeleeReach, its longest melee weapon's reach: " +
                 "Range 1 = 1 m, 2 = 4 m for a polearm or spear, MeleeReachMeters with the tolerance), Moving this round, Down, " +
                 "OnlySensed: it isn't " +
                 "seen, only sensed within 1.5 m in the dark). The NPC's own senses count (darkvision, thermal sight, seeing " +
                 "invisible, from its effects); invisible characters and anything in or behind magical darkness aren't listed " +
                 "unless a sense sees them. Sight has no fixed range; the scene's visibility (fog, rain) limits it: brightly " +
                 "lit things to the visibility, dimly lit ones to about 0.6 of it; far sight (binoculars, a spyglass, a spell, from " +
                 "its effects) sees farther through it in its cone, the way the NPC faces. Lights: lights it sees burning (a light " +
                 "is seen farther than what it lights; a torch in the dark may be someone it doesn't see). LastSeen: where it " +
                 "last saw tokens it has lost sight of and how long ago (they may have moved: this isn't where they are); the " +
                 "Doors it sees (Open, Closed, Locked); Hazards: the traps on the map it knows of (an NPC is the GM's and " +
                 "knows what is hidden) - each region with a trigger that fires on its own, nearest first, at most 20: Id, " +
                 "Name, its middle in squares, Meters to its nearest point from the NPC's token edge (0 when it stands in " +
                 "it), Bearing and Compass, Inside, FiresOn (Anyone, PcsOnly or NpcsOnly: whose tokens it fires on), " +
                 "HurtsNpcs (it fires on an NPC, so move steps round it) and the GM's Notes; Regions drawn by a power on a " +
                 "place count too. Its own position and Facing (degrees clockwise from north, with " +
                 "FacingCompass; each character it sees has its Facing too), the map's size in squares and meters per square; in " +
                 "combat its Movement this round (moved, limit, left, the next sprint and whether it can take it). Light in the " +
                 "rules: each token's Light, the light the NPC sees it in (Bright; Dim: ranged attacks +1 TV, noticing -2 AS; " +
                 "Unseen: only sensed, melee +2 TV, ranged fires blind +4 TV, noticing -4 AS) and its NoticingModifier (the AS " +
                 "for noticing it by sight at its distance: -1 per doubling past 25 m, halved if it moved this round, a far " +
                 "sight's magnification in its cone); LightHere, the light where the NPC stands (its stealth: +1 dim, +2 dark, " +
                 "-2 while it carries a lit light) and SeesInHere, the light it sees in there (close work: -1 dim, -4 dark, no " +
                 "reading in the dark). Size (stage 20): each token's SizeMeters, its footprint across (a character's species' size, " +
                 SpeciesSizes.FootprintList + ", unless the GM sized the token: distances and reach are edge " +
                 "to edge), and a character's Size, its species' size (against a ranged attack " + SpeciesSizes.TvList + ", " +
                 "filled in on the target's defense); the NPC's own SizeMeters and Size too. Posture (stage 21): its own and each " +
                 "character's, Standing, Crouching or Prone (crouching or prone: +2 TV against a ranged attack on it, filled in on " +
                 "its defense; prone: it crawls 1 m a round, no sprint; its Movement says Prone and offers no sprint). Without a " +
                 "map, or a token for the NPC, OnMap is false and Message says so: play without positions. Looking updates " +
                 "what the NPC remembers seeing.")]
    public async Task<NpcSurroundings> GetSurroundingsAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId)
    {
        try
        {
            return await actions.GetSurroundingsAsync(TableIdOf(request), npcId);
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = Move, Title = "Move on the battle map", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Moves one of your NPCs on the battle map, at once: it isn't a proposal (the GM sees the move on the map " +
                 "and is told of it). To a point (x and y in squares, as get_surroundings gives positions) or toward a " +
                 "character (toward: its id). Toward a character it sees, it stops within melee reach (its longest melee weapon's, " +
                 "get_surroundings' MeleeReach), on a free square it " +
                 "sees the target from; toward one it has lost sight of, it goes to where it last saw it; a character it hasn't " +
                 "seen can't be moved toward. The server finds the way: a straight line, else round walls and ground " +
                 "that can't be crossed (a chasm; over a bridge if there is one; no way across refuses the move); it never paths " +
                 "through a closed door: open it with set_door first (a closed door in the way refuses the move). In combat the move is metered as a player's: " +
                 "4 m of free positioning a round; when the move needs more, the NPC takes and pays a sprint action (1 AP + 1 " +
                 "FAT, or 2 AP: up to 9 m this round) unless it can't pay or you say sprint \"none\"; \"fullround\" also allows " +
                 "a full-round sprint (25 m, no other action this round). Past what it may move, it stops short. Something on " +
                 "the map can stop it on the way (the result says where it stopped). The result says where it ended, how far it " +
                 "moved and what it paid. A prone NPC crawls: 1 m a round and no sprint, until it stands up (set_posture). " +
                 "It steps round the traps that would fire on it (get_surroundings' Hazards with HurtsNpcs; a region it " +
                 "stands in or one the goal is in is never stepped round), and a way that only goes through one refuses the " +
                 "move saying which: throughTraps true walks through them anyway. One that fires only on PCs is the NPCs' " +
                 "side's trap, safe for them, and is walked over. Refused (a tool error) while the GM has locked tokens, " +
                 "with no movement left this round, or in combat when the NPC can't act.")]
    public async Task<AgentActionResult> MoveAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("Move toward this character (its id): into melee reach if the NPC sees it, else to where it last saw it.")] int? toward = null,
        [Description("Or move to this point: x in squares (with y).")] double? x = null,
        [Description("Or move to this point: y in squares (with x).")] double? y = null,
        [Description("Optional: at most this many meters.")] double? distance = null,
        [Description("Optional sprint when the move needs one, in combat: \"sprint\" (the default: a sprint action), \"none\" " +
                     "(stop where the round's movement ends) or \"fullround\" (a full-round sprint when a sprint action won't do).")]
        string? sprint = null,
        [Description(PayWithDescription + " For a sprint; default: AP+FAT when the NPC has the FAT, else 2AP.")] string? payWith = null,
        [Description("Optional: the way it faces once it has moved, degrees clockwise from north (0 = up the map, 90 = " +
                     "east) or a compass point (N, NE, E, SE, S, SW, W, NW). Left out, it keeps facing as it does: moving " +
                     "doesn't turn it.")] string? facing = null,
        [Description("Optional: walk through the traps that would fire on it (get_surroundings' Hazards with HurtsNpcs) " +
                     "instead of stepping round them. Default false.")] bool throughTraps = false,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() =>
        {
            double? faceTo = null;
            if (!string.IsNullOrWhiteSpace(facing))
                faceTo = MapFacing.Parse(facing) ?? throw new McpException(FacingFormat);
            if (toward != null && (x != null || y != null))
                throw new McpException("Give either toward or x and y, not both.");
            if (toward == null && (x == null || y == null))
                throw new McpException("Say where to: toward (a character id) or x and y (squares).");
            if (x is { } px && !double.IsFinite(px) || y is { } py && !double.IsFinite(py) || distance is { } d && !double.IsFinite(d))
                throw new McpException("x, y and distance must be numbers.");
            var policy = sprint?.Trim().ToLowerInvariant() switch
            {
                null or "" or "sprint" or "auto" => NpcSprintPolicy.Sprint,
                "none" or "no" => NpcSprintPolicy.None,
                "fullround" or "full-round" or "full round" => NpcSprintPolicy.FullRound,
                _ => throw new McpException("sprint must be \"sprint\", \"none\" or \"fullround\".")
            };
            var move = new NpcMoveRequest { ToX = x, ToY = y, TowardCharacterId = toward, MaxMeters = distance, Sprint = policy, Facing = faceTo, ThroughTraps = throughTraps };
            return actions.MoveAsync(tableId, npcId, move, string.IsNullOrWhiteSpace(payWith) ? null : ParseCost(payWith),
                cancellationToken);
        });
    }

    private const string FacingFormat =
        "facing must be degrees clockwise from north (0-360) or a compass point (N, NE, E, SE, S, SW, W, NW).";

    [McpServerTool(Name = Turn, Title = "Turn on the battle map", ReadOnly = false, Destructive = false, Idempotent = true,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Turns one of your NPCs' tokens on the battle map to face a way: degrees clockwise from north (0 = up the " +
                 "map, 90 = east), a compass point, or toward a character (toward: its id; one it sees, or where it last saw " +
                 "one it has lost sight of). Turning is free (no action, never metered) and changes nothing in the rules: it " +
                 "only aims the lights the NPC carries (a flashlight's beam) and its far sight (binoculars, a spyglass: in fog " +
                 "it sees farther the way it looks). It isn't a proposal: it happens at once and the " +
                 "GM sees it on the map. Not while the GM has locked tokens, nor in combat for an NPC that can't act. Moving " +
                 "doesn't turn an NPC (move takes an optional facing). get_surroundings gives the way it and others face.")]
    public async Task<AgentActionResult> TurnAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("Degrees clockwise from north (0-360) or a compass point (N, NE, E, SE, S, SW, W, NW).")] string? facing = null,
        [Description("Or face this character (its id).")] int? toward = null)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() =>
        {
            if (toward != null && !string.IsNullOrWhiteSpace(facing))
                throw new McpException("Give either facing or toward, not both.");
            if (toward == null && string.IsNullOrWhiteSpace(facing))
                throw new McpException("Say which way to face: facing (degrees or a compass point) or toward (a character id).");
            double? degrees = toward == null ? MapFacing.Parse(facing) ?? throw new McpException(FacingFormat) : null;
            return actions.TurnAsync(tableId, npcId, degrees, toward);
        });
    }

    [McpServerTool(Name = SetPosture, Title = "Stand, crouch or go prone on the battle map", ReadOnly = false, Destructive = false,
        Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Sets how one of your NPCs stands on the battle map: Standing, Crouching or Prone. It isn't a proposal: it " +
                 "happens at once and the GM sees it on the map (in combat the table's log says it). Dropping to a crouch or " +
                 "prone is free, and so is rising from a crouch; standing up from Prone (to Standing or Crouching) is an " +
                 "action in combat (1 AP + 1 FAT, or 2 AP; it ends the NPC's concentration and parry mode; refused when it " +
                 "can't pay), free out of combat. Crouching or prone gives +2 TV against ranged attacks on it (filled in on its " +
                 "defense). Prone, it crawls: 1 m a round and no sprint (move stops there) until it stands up; what it moved " +
                 "while prone still counts once it is up. Not while the GM has locked tokens, nor in combat for an NPC that " +
                 "can't act. get_surroundings gives its Posture and that of each character it sees.")]
    public async Task<AgentActionResult> SetPostureAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("Standing, Crouching or Prone.")] string posture,
        [Description(PayWithDescription + " For standing up from Prone in combat; default: AP+FAT when the NPC has the FAT, else 2AP.")] string? payWith = null)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() =>
        {
            var chosen = posture?.Trim().ToLowerInvariant() switch
            {
                "standing" or "stand" or "up" => Threa.Dal.Dto.TokenPosture.Standing,
                "crouching" or "crouch" or "kneeling" or "kneel" => Threa.Dal.Dto.TokenPosture.Crouching,
                "prone" or "lying" or "down" => Threa.Dal.Dto.TokenPosture.Prone,
                _ => throw new McpException("posture must be Standing, Crouching or Prone.")
            };
            return actions.SetPostureAsync(tableId, npcId, chosen, string.IsNullOrWhiteSpace(payWith) ? null : ParseCost(payWith));
        });
    }

    [McpServerTool(Name = SetDoor, Title = "Open or close a door on the battle map", ReadOnly = false, Destructive = false,
        Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Opens or closes a door on the battle map, at once: it isn't a proposal (as move, turn and set_posture " +
                 "are). state: \"Open\" or \"Closed\" (any case); \"Locked\" is refused (only the GM locks or unlocks " +
                 "doors). door: a door's Id from get_surroundings' Doors; left out, the nearest door the NPC can reach " +
                 "(none in reach is refused). The door must be one the NPC sees (get_surroundings lists the doors it sees; " +
                 "a secret door counts: NPCs are the GM's and know what is hidden), its token must reach it (within " +
                 "1.5 m of the token's edge, nothing that stops movement in between) and it " +
                 "must not be locked (\"it's locked: only the GM can unlock it\" is refused). Free, as it is for players: " +
                 "no AP, not an action; the table's log says it (a hidden NPC's door use is the GM's to see). Refused " +
                 "while the GM has locked token movement, or in combat when the NPC can't act. A door already in that " +
                 "state: the result says so and nothing changes.")]
    public async Task<AgentActionResult> SetDoorAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("\"Open\" or \"Closed\" (any case).")] string state,
        [Description("Optional: the door's Id, from get_surroundings' Doors. Left out: the nearest door the NPC can reach.")] Guid? door = null)
    {
        var tableId = TableIdOf(request);
        return await RunAsync(() =>
        {
            var chosen = state?.Trim().ToLowerInvariant() switch
            {
                "open" => Threa.Dal.Dto.MapDoorState.Open,
                "closed" or "close" => Threa.Dal.Dto.MapDoorState.Closed,
                "locked" => throw new McpException(WallMessages.OnlyGmLocks),
                _ => throw new McpException("state must be \"Open\" or \"Closed\".")
            };
            return actions.SetDoorAsync(tableId, npcId, chosen, door);
        });
    }

    [McpServerTool(Name = "get_proposals", Title = "Get proposals waiting for the GM",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists your table's NPC proposals that are waiting for the GM to approve or reject them, oldest first.")]
    public Proposals GetProposals(RequestContext<CallToolRequestParams> request) =>
        new(actions.GetPendingProposals(TableIdOf(request)));

    /// <summary>Structured output must be an object, so the list is wrapped.</summary>
    public sealed record Proposals(IReadOnlyList<AgentProposal> Pending);

    private static Guid TableIdOf(RequestContext<CallToolRequestParams> request) =>
        (request.User ?? throw new McpException("The request isn't authenticated.")).GetAgentTableId();

    /// <summary>Turns the agent-facing failures into tool errors the agent can read.</summary>
    private static async Task<AgentActionResult> RunAsync(Func<Task<AgentActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException)
        {
            throw new McpException(ex.Message);
        }
    }

    private static ActionCostType ParseCost(string? payWith) =>
        payWith?.Replace(" ", "").ToUpperInvariant() switch
        {
            null or "" or "AP+FAT" or "1AP+1FAT" => ActionCostType.OneAPOneFat,
            "2AP" => ActionCostType.TwoAP,
            _ => throw new McpException("payWith must be \"AP+FAT\" or \"2AP\".")
        };

    private static string Required(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new McpException($"{name} is required.") : value.Trim();

    private static int NotNegative(int value, string name) =>
        value >= 0 ? value : throw new McpException($"{name} can't be negative.");

    /// <summary>
    /// An enum value given by name, any case. Names only: <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/>
    /// would also take a number ("2") or a signed one ("+1") as the value with that ordinal.
    /// </summary>
    private static T? ParseEnum<T>(string? value, string name) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        foreach (var candidate in Enum.GetNames<T>())
        {
            if (candidate.Equals(text, StringComparison.OrdinalIgnoreCase))
                return Enum.Parse<T>(candidate);
        }
        throw new McpException($"{name} must be one of: {string.Join(", ", Enum.GetNames<T>())}.");
    }

    /// <summary>
    /// The defense's size (stage 20): null for none given (the NPC's species' size), else a size's name
    /// (<see cref="SpeciesSizes.TryParseName"/>); a number or anything else is refused.
    /// </summary>
    // "AP" (2 AP a point, the default), "AP+FAT" (1 AP + 1 FAT) or "mana" (a school's mana pool)
    private static GenericPayment ParseGenericPayment(string? genericPay) =>
        genericPay?.Replace(" ", "").ToUpperInvariant() switch
        {
            null or "" or "AP" or "2AP" => GenericPayment.TwoAP,
            "AP+FAT" or "1AP+1FAT" or "APFAT" => GenericPayment.APAndFAT,
            "MANA" => GenericPayment.Mana,
            _ => throw new McpException("genericPay must be \"AP\", \"AP+FAT\" or \"mana\".")
        };

    // Comma-separated character ids (a chain's targets in order, an area's targets without a map)
    private static IReadOnlyList<int> ParseIdList(string? ids, string name)
    {
        if (string.IsNullOrWhiteSpace(ids))
            return [];
        var parsed = new List<int>();
        foreach (var part in ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, out var id))
                throw new McpException($"{name} must be comma-separated character ids.");
            parsed.Add(id);
        }
        return parsed;
    }

    private static TargetSize? ParseSize(string? size)
    {
        if (string.IsNullOrWhiteSpace(size))
            return null;
        return SpeciesSizes.TryParseName(size, out var parsed)
            ? parsed
            : throw new McpException($"size must be a size's name: {SpeciesSizes.NameList}.");
    }
}
