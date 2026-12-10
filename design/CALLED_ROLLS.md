# Called Rolls

**Status: built** (all four [stages](#stages-one-pr-each); the "Built" sections say what exists). The decisions are Rocky's
(2026-12-10); no rules points are open.

The GM often needs a quick roll from one or more characters: "everyone make a Focus roll", "Alice and
Bob, Awareness". The GM **calls for a roll**: picks the characters and the skill (or attribute) and a
TV. Each player's Play page shows the call at once as a modal over whatever they are doing. They
boost it as they would any action, roll, and the result goes back to the GM and into the activity
log. The GM rolls the NPCs in the call from the GM table; NPCs run by an agent answer through MCP.

## Decisions (Rocky 2026-12-10)

- **Not an action.** A called roll has no base cost, takes no multiple-action penalty, isn't counted
  in `ActionsTakenThisRound` and doesn't end concentration. There is no "counts as an action" option.
- **Boosts as normal.** The player boosts the roll exactly as for an action: 1 AP or 1 FAT per +1 AS,
  mixed freely (ACTIONS.md "Boost Mechanic"). The boost is paid as a cost that isn't an action.
- **No concentration skills.** A skill with pre-use or post-use concentration can't be called; the
  GM's picker leaves them out. So a called roll never starts or ends concentration. (Skills that take
  a full round or longer are left out too; see "The roll".)
- **Dead or passed-out characters are skipped.** They get no modal; the GM's panel lists them as
  skipped, with the reason.
- **The GM can hide the TV.** Players then roll without knowing it, and only the GM sees whether
  they succeeded.
- **Agent-run NPCs roll as their agent decides**, boost included, without GM approval.
- **The GM rolling for a player's character uses no boost** (a player who has stepped away). An
  NPC the GM rolls for may be boosted, paid from the NPC.

## What exists today

| Need | Today | Gap |
|------|-------|-----|
| GM asks for a roll | Said out loud, or an announcement (`AnnouncementPanel` → activity log text) | Nothing tracks who was asked or who has answered |
| Player rolls a skill | Play page → Actions → Use Skill (`SkillCheckMode` → `CombatService.UseSkill`), player types the TV | Always a paid action; nothing links the roll to the GM's request; the result is only a log line |
| Boost UI | `BoostSelector` (used by every action mode) | Reusable as is |
| Standard skills anyone can roll | `StandardSkills.CheckContexts`, `SkillCheckContext.ForAnyone` (unlearned = level 0, attribute - 5) | Reusable as is |
| Something pops up on a player's page | The defender's targeting request: a badge (`TargetingNotificationBadge`) the player clicks to open `TargetingModal` | Not forced; per exchange; combat-specific |
| GM acts on several characters | `SelectionBar` batch actions (damage, healing, effects, visibility, dismiss) | No "call for a roll" |
| GM sees results | `ActivityLogPanel` (in memory, last 100 lines per page) | No per-call view of who rolled what |
| Server-side state shared by GM and players | `RoundPhaseTracker` (singleton, `Changed(tableId)` event), `NpcProposalQueue` | The pattern to follow |
| Agent NPCs wake on table events | `NpcTurnWatcher` keys + `wait_for_npc_turn` | No roll-call key or answer tool |

## The roll

A called roll is the ordinary check from ACTIONS.md, with the GM supplying the skill and TV, minus
the action:

`AS + boost + 4dF+` vs TV → SV.

- **What is rolled**: a skill by name or id, or an attribute (`ActionAbilityScore.ForAttribute`).
  The call names it once; each character rolls their own version, resolved with
  `SkillCheckContext.ForAnyone` (own skill, else a chip-granted one, else level 0 with AS =
  attribute - 5). "Focus" is the standard Focus skill, so a character without it rolls at level 0
  (as `Consciousness.FocusAbilityScore` does).
- **Only skills without concentration**: the GM's picker offers the standard skills and every skill
  definition whose pre-use and post-use concentration rounds are both 0, plus the attributes. A skill
  that takes a full round or longer (`Skill.Takes` other than OneAction, ACTIONS.md "How Long an
  Action Takes") is left out too: it runs as a `FullRoundAction` concentration, so it falls under the
  same ruling. The service checks again against the skill's definition (a chip-granted skill carries
  no concentration settings of its own, so the definition decides) and refuses a call naming one.
- **TV**: set by the GM, default `GameRules.StandardTV` (8). Blank TV is allowed: the result is then
  the roll total (AV) only and the GM judges it (an opposed roll the GM resolves by hand).
- **Boost**: chosen in the modal (`BoostSelector`, AP and/or FAT), paid as a cost that isn't an action
  (through `CombatService`, the way `RollFreeParry` pays the boost on a free parry:
  `ActionPoints.Pay`). With no boost the roll costs nothing.
- **Who can roll**: anyone at the table who isn't dead or passed out (`IsPassedOut`, `DiedAtGameTime`).
  Low FAT or VIT doesn't stop a roll that isn't an action; it only limits what can be paid for a boost
  (`ActionPoints.CanPay` on the boost's cost, and spending the last FAT has its usual consequence,
  `Fatigue.Spend`).
- **Result**: SV and the general interpretation from `ResultTables.GetResult`. The roll is made on
  the server with the injected `IDiceRoller`, never in the browser.
- The rule lives in GameMechanics as a static resolver taking an `IDiceRoller`
  (`CalledRollResolver`), and the payment and save in a service that runs one unit of work on the
  stored character (`RollCallService.AnswerAsync`), like `ExchangePayments`: nothing a page holds is
  saved, so a player halfway through an attack setup loses nothing.

## The call

`RollCall` (in memory, held by `RollCallTracker`):

| Field | Meaning |
|-------|---------|
| `CallId` | Guid |
| `TableId`, `CalledAtRound`, `CalledAt` (game time and wall clock) | Where and when |
| `Skill` or `Attribute` | What to roll (display name kept for the log) |
| `TargetValue` | int?, null = AV only |
| `HideTargetValue` | Players don't see the TV, and nobody but the GM sees the SV (default: shown) |
| `Note` | Optional text from the GM shown in the modal ("You hear something behind the door...") |
| `Answers` | Per character: `Waiting`, `Rolled` (AS, boost, AP/FAT paid, dice, total, SV, interpretation, who rolled: player, GM, agent), `Skipped` (dead or passed out, at the call or before answering), `NoAnswer` (the call closed first), `Cancelled` |

A call is **closed** by the GM (or automatically once every character has an answer); a closed call
stays in the GM's panel until dismissed, or for 12 hours (as `ExchangePayments.ResultRetention`).
There is no timeout on a waiting answer: the GM closes the call or rolls for the character. A
character who passes out or dies while their answer is waiting becomes `Skipped` and their modal
closes.

A character can be in several open calls; the player answers them one at a time, oldest first.

### Who may do what

- **Call, close, cancel**: the table's GM (`AccessChecks.IsTableGameMasterAsync`), for characters at
  that table.
- **Answer**: whoever may change the character (the player for their PC, an agent for its NPCs, the
  GM for anyone at the table). The answer is checked against the call: the character must be
  `Waiting` in an open call. A second answer is a no-op returning the first (double click, two tabs).
- **GM rolls for someone**: the GM answers a waiting NPC (with an optional boost paid from the NPC)
  or a waiting PC whose player has stepped away, with **no boost** (decided: it would spend the
  player's AP and FAT without them).

## Player experience

- The Play page subscribes to `RollCallTracker.Changed` (and loads open calls for its character on
  first render, so a call made while the player was on another page or reconnecting shows up when they
  arrive).
- `RollCallModal` opens **over everything** on the Play page, including an open action mode and the
  targeting modal. It has no close button and no backdrop click: the player answers it before
  continuing. Nothing underneath is reset: the action mode, its picks and the targeting modal keep
  their component state and are there when the modal closes.
- The modal shows: who called and the note; the skill or attribute with the character's AS for it;
  the TV unless hidden; `BoostSelector` with the character's AP and FAT; the resulting AS. **Roll**
  sends the answer; the modal then shows the result with a **Done** button: dice, total, and SV with
  its interpretation, or with a hidden TV only the dice and total ("The GM will tell you what
  happens").
- After the answer the page reloads the character through its owner (`ChangeAndReloadAsync`), so AP
  and FAT on the page and in an open action mode are current.
- If the GM cancels the call, rolls for the character, or the character is skipped while the modal is
  open, it closes with a short note ("The GM cancelled the Focus roll").

## GM experience

- **Calling**: select characters on the GM table (the existing selection: PCs and NPCs, select-all
  per section) → **Call for a roll** on the `SelectionBar` → a dialog: skill (the standard skills
  first, then a search over skill definitions without concentration) or attribute; TV (default 8,
  blank = AV only); hide TV; note. Also reachable for one character from the character's detail.
  The dialog says which selected characters will be skipped (dead or passed out) before the GM sends.
- **Watching**: a `RollCallsPanel` on the GM table, one card per open or recently closed call: each
  character with a status (waiting, with whether their player is connected via the existing
  connection tracking; rolled with the full breakdown including the SV when the TV is hidden;
  skipped with the reason), and per waiting row **Roll for them** (see "Who may do what"). Per call:
  **Close** (waiting answers become "no answer"), **Cancel** (nothing is paid by anyone who hasn't
  answered; answers already made stand, since their boosts were spent on a roll that happened),
  **Dismiss** (closed calls).
- Results are sorted by SV (or total, with no TV) so "who noticed" reads at a glance.

## Logs

| Where | What |
|-------|------|
| Activity log (`IActivityLogService`, category `Action`), seen by the GM table and every Play page at the table | The call: "GM calls for Focus (TV 8): Alice, Bob, Goblin 2" (skipped characters named as skipped). Each answer: "Alice: Focus AS 11 + 2 boost + 4dF+ (+1) = 14 vs TV 8 → SV +6 (success)". With a hidden TV: "Alice: Focus AS 11 + 2 boost + 4dF+ (+1) = 14" (no TV, SV or outcome), plus a GM-only line with the TV and SV (`ActivityLogMessage.GmOnly`, which the Play page skips). An NPC players can't see is named only in GM-only lines (`ActivityLogVisibility.GmOnly`), in the call line and its answer. The close: "Focus roll closed: 2 rolled, 1 no answer" |
| GM's `RollCallsPanel` | The full per-character breakdown, including the SV of a hidden-TV call, kept after the activity log scrolls away |
| Player's own Play activity log | Their own result, as the modal showed it |
| Server log (`ILogger`) | Call, answer, close, failures |
| Character chronicle | Nothing: it records life events (first played, deaths, revivals), not rolls |

Nothing is persisted to the database except the boost paid on the character. On an app restart open
calls are lost, like targeted exchanges; anything already paid stays paid.

## Messages

`RollCallTracker` is a singleton with `Changed(tableId, callId)` (as `RoundPhaseTracker`); pages
subscribe and re-read. A paid answer also publishes a `CharacterUpdateMessage` for the character
(source `roll-call`), so the GM table and any other page showing the character reload, as
`ExchangePayments` does. No new message-bus types are needed while messaging is in-process.

## NPC agents (MCP)

- `NpcTurnWatcher` gains the key `rollcall:{callId}` for a call naming one of the agent's NPCs that
  is still waiting; `wait_for_npc_turn` returns it in `Needs` with the call's skill, the TV unless
  hidden, and the note.
- New tool `answer_roll_call(callId, npcId, boostAP, boostFAT)` answers it through `RollCallService`
  and returns the result (without the SV when the TV is hidden). **Decided: no GM approval**: the
  agent picks the boost and the roll goes through. The NPC's SKILL.md gets a short section.
- An NPC with no agent attached is rolled by the GM from the panel, as above.

## Built (stage 1)

`GameMechanics/RollCalls`: `RollCallSubject` (a skill by name, or an attribute by code; `DisplayName`),
`CalledRoll` (`Total`, `SuccessValue`, `Result` on the skill definition's result table, `Describe`,
`WithoutTargetValue`), `RollCallAnswer`, `RollCall` (`AsSeenByPlayers`: no TV or SV when hidden, no
hidden NPCs), `CalledRollResolver.Roll`, the singleton `RollCallTracker` (`Changed(tableId, callId)`;
`TryBeginAnswer` / `Finish` / `Abandon` make each answer happen once, and one being made when the GM
closes or cancels still lands; closed calls kept 12 hours or until dismissed) and the scoped
`RollCallService`:

| Method | Who | What |
|--------|-----|------|
| `CallableAsync` | anyone | The standard skills, other skills without concentration, then the attributes |
| `CallAsync(RollCallRequest)` | table GM | Makes the call; skips the dead, the passed out and anyone whose own skill needs concentration |
| `GetTableCallsAsync` | table GM | The table's calls with everything |
| `GetWaitingForAsync(characterId)` | who may change the character | Open calls waiting for them, as players see them; skips a character who has passed out or died since |
| `AnswerAsync(callId, characterId, boostAP, boostFAT)` | the character's player, or the table's agent for an NPC | Rolls, paying the boost on the stored character in one unit of work |
| `RollForAsync(...)` | table GM | Rolls for an NPC (boost allowed) or a player's character (no boost) |
| `CloseAsync`, `CancelAsync`, `DismissAsync` | table GM | Waiting answers become no answer / cancelled; a closed call leaves the list |

A paid answer publishes a `CharacterUpdateMessage` (source `roll-call`). Tests: `RollCallTests.cs`.

Open calls are brought up to date from the table's roster when they are read (no character is loaded;
`TableCharacterInfo.IsPassedOut` was added for it): the GM's list (`GetTableCallsAsync`) and a player's
read skip characters who died, passed out or left the table while waiting, and re-read which NPCs are
hidden. An answer from a character who has left the table is skipped, with nothing paid. A call with only hidden NPCs in it never reaches the table's log, its
close and cancel included.

**My calls, not rulings:**

- The battle map's light doesn't change a called roll (the Use Skill screen suggests a light modifier
  from the map; a called roll has no such step). The GM sets the TV with the conditions in mind.
- A medical skill can be called: its post-use rounds are its treatment time, and a plain check with it
  starts no concentration (as Use Skill has it), so "everyone roll First Aid" works.

## Built (stage 2)

The GM side, in `Threa.Client`:

- **Calling**: the `SelectionBar`'s **Call for a Roll** opens `CallForRollModal`
  (`Components/Shared`). The dialog has a select with Skills and Attributes groups, filled from
  `CallableAsync`; Focus is picked first. It also has "Against a TV" (on by default, TV 8; off means
  the GM judges each total), "Hide the TV from players", a note, and a line naming the selected
  characters who will be skipped (dead or passed out, read from the table's roster). It returns its
  choices, and the bar calls `CallAsync`; a refusal shows under the bar.
- **Watching**: `GmTableParts/RollCallsPanel` sits on the GM table's right side, under the NPC agents'
  proposals. It shows only while the table has calls: open calls first, newest first. Each call shows:
  - its title and the round, a "TV hidden" badge and the note;
  - every character, rolled ones first (highest total first), then waiting, then the rest. A rolled
    character shows the total, the SV and its result, and the full breakdown (with the SV even when
    the TV is hidden), noting a roll made by the GM or the agent. A waiting player's character shows
    its connection status. A skipped character shows the reason. A hidden NPC has an eye-slash
    mark.
  - **Roll** on each waiting row. An NPC's row also has AP and FAT boost inputs; a player's
    character never gets a boost.
  - **NPCs** (rolls for every waiting NPC without a boost; shown when two or more are waiting),
    **Close** and **Cancel** on an open call, and dismiss (×) on a closed one.

  The panel re-reads `GetTableCallsAsync` on `RollCallTracker.Changed` for its table. It does one
  read at a time; a change that arrives during a read triggers one more read afterwards.

Not done from the plan above: the skill list is a plain select (every callable skill), not a search,
and there's no call from one character's detail. Selecting one character and using the bar does the
same.

## Built (stage 3)

The player side, `PlayParts/RollCallModal` on the Play page (at a table only; solo play has no calls):

- It reads the calls waiting for the page's character at this table (`GetWaitingForAsync`) when the
  page opens and on every `RollCallTracker.Changed` for the table, one read at a time. A call made
  while the player was away shows when they arrive. Calls queue oldest first ("1 of 2").
- It covers the whole page on top of everything (z-index 2000), the targeting modal and Radzen
  dialogs included, and has no close button. What's open underneath (an action screen, a dialog) is
  left alone and is still there afterwards.
- **Asking**: the skill or attribute, the GM's note, the character's AS for it
  (`RollCallService.AbilityScoreFor`), the TV ("hidden", or "none: the GM judges the total"), and
  `BoostSelector` with the character's AP and FAT (1 AP or 1 FAT per +1). **Roll** answers through
  the page's owner (`ChangeAndReloadAsync`), so the page's AP and FAT are current afterwards; a
  refusal (a boost the character can't pay) shows in the modal and the call stays.
- **The result**: the breakdown and total, and the SV with its result, or with a hidden TV "The GM
  will tell you what happens". **Done** goes on to the next call.
- **A call that ends without the player's answer** shows why, read with the new
  `RollCallService.GetCallForAsync(callId, characterId)` (the call as the player sees it, open or
  closed; same callers as `GetWaitingForAsync`):
  - "The GM rolled Focus for you: …";
  - "The GM cancelled the Focus roll." or "The GM closed the Focus roll.";
  - "You don't roll Focus: passed out.".

The log line of a character's own answer now names the character only as its source ("Ligo: Focus
AS 6 + 1 boost + 4dF+ (+1) = 8", not "Ligo: Ligo: Focus ..."). An answer the GM rolled keeps the name
in the message, with the source "GM".

## Built (stage 4)

NPC agents (design/NPC_AGENT_MCP.md, stage 5's table):

- `NpcTurnWatcher` wakes on `RollCallTracker.Changed` as well. In or out of combat, each open call
  still waiting for one of the table's NPCs that can roll (not dead or passed out) is a `RollCall`
  need with the key `rollcall:{callId}`. Its `NpcIds` are the NPCs still to answer, and
  `AgentTurnNeed.CallId` is new. Its message names:
  - the roll, with the TV as players see it ("the TV is hidden", or "no TV: the GM judges the
    total");
  - the NPCs;
  - the GM's note.

  A call for player characters only doesn't wake the agent. An answered NPC drops out of the need,
  and the need goes once none are left.
- `answer_roll_call(callId, npcId, apBoost, fatBoost)` (`Threa/Mcp/NpcAgentRollCallTools.cs`) answers
  through `RollCallService.AnswerAsync`, as the table's agent. It is a plain call: not a proposal and
  not a task. Decided: no GM approval. It returns:
  - the roll, total, SV and result (no SV with a hidden TV or none);
  - or "Skipped" with the reason.

  A refusal (a boost it can't pay, an answer already made) is a tool error.
- SKILL.md has the tool in its table and the `RollCall` need in the loop's.

## Stages (one PR each)

1. **Rules core** (built, above). `CalledRollResolver` (static, `IDiceRoller`), `RollCall`/answer records,
   `RollCallTracker` (in-memory, per table, `Changed`), `RollCallService` (call, answer, GM roll,
   close, cancel, dismiss; authorization; one unit of work per answer; activity log lines;
   `CharacterUpdateMessage`). ACTIONS.md gains a "Called Rolls" section with the decisions above.
   Tests with `DeterministicDiceRoller`: no action cost, penalty or action count; concentration kept;
   boosts paid as non-action costs and refused when unaffordable; level-0 skills; attribute rolls;
   concentration skills refused; dead and passed-out characters skipped (at the call, and passing out
   while waiting); hidden TV results; double answers; cancel after some answers; access checks
   (a player can't answer for another's PC, a non-GM can't call).
2. **GM side** (built, above). `SelectionBar` button + call dialog, `RollCallsPanel` with roll-for-them, close,
   cancel, dismiss. Browser smoke test (Playwright, GM only, on a DB copy).
3. **Player side** (built, above). `RollCallModal` on the Play page, queued calls, load-on-arrive, the modal over an
   open action mode and over the targeting modal, reload through the owner. Browser smoke test with a
   GM and two players on a DB copy: call, both answer with boosts, GM sees results, an action mode
   left open underneath survives, a hidden-TV call shows no SV to the players.
4. **NPC agents** (built, above). Watcher key, `answer_roll_call`, SKILL.md section, `NpcAgentActionTests`-style tests.

Later, if wanted: opposed calls (the GM rolls an NPC's skill and its total becomes the TV for the
players' answers, ACTIONS.md "Opposed TV"); fully secret calls (other players don't see the answer at
all); saved call presets ("Perception check").

