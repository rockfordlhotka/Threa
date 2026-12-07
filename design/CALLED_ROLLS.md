# Called Rolls

**Status: proposal.** Nothing here is built. Points marked **Open** need Rocky's answer before the
stage that depends on them; each has a proposed default the stage would build if he agrees.

The GM **calls for a roll**: picks one or more characters at the table and a skill (or attribute),
say "everyone make a Focus roll" or "Alice and Bob, Awareness vs TV 10". Each player's Play page
shows the call at once as a modal over whatever they are doing. They choose a boost as they would for
any other action, roll, and the result goes back to the GM and into the activity log. The GM rolls
the NPCs in the call from the GM table; NPCs run by an agent answer through MCP.

## What exists today

| Need | Today | Gap |
|------|-------|-----|
| GM asks for a roll | Said out loud, or an announcement (`AnnouncementPanel` → activity log text) | Nothing tracks who was asked or who has answered |
| Player rolls a skill | Play page → Actions → Use Skill (`SkillCheckMode` → `CombatService.UseSkill`), player types the TV | Always a paid action; nothing links the roll to the GM's request; the result is only a log line |
| Boost UI | `BoostSelector`, `ActionCostSelector` (used by every action mode) | Reusable as is |
| Standard skills anyone can roll | `StandardSkills.CheckContexts`, `SkillCheckContext.ForAnyone` (unlearned = level 0, attribute - 5) | Reusable as is |
| Something pops up on a player's page | The defender's targeting request: a badge (`TargetingNotificationBadge`) the player clicks to open `TargetingModal` | Not forced; per exchange; combat-specific |
| GM acts on several characters | `SelectionBar` batch actions (damage, healing, effects, visibility, dismiss) | No "call for a roll" |
| GM sees results | `ActivityLogPanel` (in memory, last 100 lines per page) | No per-call view of who rolled what |
| Server-side state shared by GM and players | `RoundPhaseTracker` (singleton, `Changed(tableId)` event), `NpcProposalQueue` | The pattern to follow |
| Agent NPCs wake on table events | `NpcTurnWatcher` keys + `wait_for_npc_turn` | No roll-call key or answer tool |

## The roll

A called roll is the ordinary check from ACTIONS.md, with the GM supplying the skill and TV:

`AS + boost (+ multiple-action penalty, only if it counts as an action) + 4dF+` vs TV → SV.

- **What is rolled**: a skill by name or id, resolved per character with
  `SkillCheckContext.ForAnyone` (own skill, else a chip-granted one, else level 0 with AS =
  attribute - 5), or an attribute (`ActionAbilityScore.ForAttribute`). The call names it once; each
  character rolls their own version. "Focus" is the standard Focus skill, so a character without it
  rolls at level 0 (as `Consciousness.FocusAbilityScore` does).
- **TV**: set by the GM, default `GameRules.StandardTV` (8). Blank TV is allowed: the result is
  then the roll total (AV) only and the GM judges it (an opposed roll the GM resolves by hand).
- **Boost**: chosen by the player in the modal, paid in AP and/or FAT (`BoostSelector`), +1 AS each.
- **Result**: SV and the general interpretation from `ResultTables.GetResult`. The roll is made on
  the server with the injected `IDiceRoller`, never in the browser.
- The rule lives in GameMechanics as a static resolver taking an `IDiceRoller`
  (`CalledRollResolver`), and the payment and save in a service that runs one unit of work on the
  stored character (`RollCallService.AnswerAsync`), like `ExchangePayments`: nothing a page holds is
  saved, so a player halfway through an attack setup loses nothing.

### Cost and side effects (Open)

**Proposed default: a called roll is a reaction, not an action**, like a defense or a consciousness
Focus check: no base cost, no multiple-action penalty, not counted in `ActionsTakenThisRound`, and it
doesn't end concentration. A boost is still paid, as a cost that isn't an action (through
`CombatService`, the way `RollFreeParry` pays the boost on a free parry: `ActionPoints.Pay`). The GM can tick **"counts as an
action"** on a call ("everyone climb the wall this round"): then it is `CombatService.UseSkill` /
`CheckAttribute` exactly (1 AP + 1 FAT or 2 AP chosen in the modal, the -1 penalty, ends concentration,
counted).

Further proposals under the same question:

- A called roll never **starts** concentration (pre- or post-use): it is a check of the skill, not
  using it. A pre-use skill is rolled at once.
- A character who **can't act** (passed out, dead: `CannotActReason`) isn't shown the modal; the
  GM's panel shows them as "can't roll: passed out" and the GM may roll for them (below). A free
  called roll needs nothing else (FAT 0 doesn't stop a reaction); one that counts as an action
  uses `SkillCheckRefusal`.

## The call

`RollCall` (in memory, held by `RollCallTracker`):

| Field | Meaning |
|-------|---------|
| `CallId` | Guid |
| `TableId`, `CalledAtRound`, `CalledAt` (game time and wall clock) | Where and when |
| `Skill` or `Attribute` | What to roll (display name kept for the log) |
| `TargetValue` | int?, null = AV only |
| `ShowTargetValue` | Players see the TV (default yes) |
| `Secret` | Results go to the GM only (default no) |
| `CountsAsAction` | See "Cost and side effects" (default no) |
| `Note` | Optional text from the GM shown in the modal ("You hear something behind the door...") |
| `Answers` | Per character: `Waiting`, `Rolled` (AS, boost, AP/FAT paid, penalty, dice, total, SV, interpretation, who rolled: player, GM, agent), `CantRoll` (reason), `Cancelled` |

A call is **closed** by the GM (or automatically once every character has an answer); a closed call
stays in the GM's panel until dismissed, or for 12 hours (as `ExchangePayments.ResultRetention`).
There is no timeout on a waiting answer: the GM closes the call or rolls for the character.

A character can be in several open calls; the player answers them one at a time, oldest first.

### Who may do what

- **Call, close, cancel**: the table's GM (`AccessChecks.IsTableGameMasterAsync`), for characters at
  that table.
- **Answer**: whoever may change the character (the player for their PC, an agent for its NPCs,
  the GM for anyone at the table). The answer is checked against the call: the character must be
  `Waiting` in an open call. A second answer is a no-op returning the first (double click, two tabs).
- **GM rolls for someone**: the GM answers a waiting PC (a player who stepped away) or an NPC. For a
  player's PC the GM's roll has no boost (it would spend the player's resources). **Open**: should the
  GM be able to boost on a player's behalf? Proposed: no.

## Player experience

- The Play page subscribes to `RollCallTracker.Changed` (and loads open calls for its character on
  first render, so a call made while the player was on another page or reconnecting shows up when they
  arrive).
- `RollCallModal` opens **over everything** on the Play page, including an open action mode and the
  targeting modal. It has no close button and no backdrop click: the player answers it before
  continuing. Nothing underneath is reset: the action mode, its picks and the targeting modal keep
  their component state and are there when the modal closes.
- The modal shows: who called and the note; the skill or attribute with the character's AS for it;
  the TV (unless hidden); the cost choice (only if it counts as an action); `BoostSelector` with the
  character's AP and FAT; the resulting AS. **Roll** sends the answer; the modal then shows the
  result (dice, total, SV, interpretation; or "rolled for the GM" if secret) with a **Done** button.
- After the answer the page reloads the character through its owner (`ChangeAndReloadAsync`), so AP
  and FAT on the page and in an open action mode are current.
- If the GM cancels the call or rolls for the character while the modal is open, it closes with a
  short note ("The GM cancelled the Focus roll").
- A character that can't act sees a passive notice in the activity log instead of the modal.

## GM experience

- **Calling**: select characters on the GM table (the existing selection: PCs and NPCs, select-all
  per section) → **Call for a roll** on the `SelectionBar` → a dialog: skill (standard skills first,
  then a search over skill definitions) or attribute; TV (default 8, blank = AV only); show TV;
  secret; counts as an action; note. Also reachable for one character from the character's detail.
- **Watching**: a `RollCallsPanel` on the GM table, one card per open or recently closed call:
  each character with a status (waiting, connected or not via the existing connection tracking;
  rolled with the full breakdown; can't roll), and per row **Roll for them** (NPCs with an optional
  boost paid from the NPC; PCs without). Per call: **Close** (waiting answers become "no answer"),
  **Cancel** (nothing is paid by anyone who hasn't answered; answers already made stand, since their
  boosts were spent on a roll that happened), **Dismiss** (closed calls).
- Results are sorted by SV so "who noticed" reads at a glance.

## Logs

| Where | What |
|-------|------|
| Activity log (`IActivityLogService`, category `Action`), seen by the GM table and every Play page at the table | The call: "GM calls for Focus (TV 8): Alice, Bob, Goblin 2". Each answer: "Alice: Focus AS 11 + 2 boost + 4dF+ (+1) = 14 vs TV 8 → SV +6 (success)". A secret call logs "Alice rolled Focus for the GM" and the TV is left out when hidden. The close: "Focus roll closed: 2 rolled, 1 no answer" |
| GM's `RollCallsPanel` | The full per-character breakdown, including secret results, kept after the activity log scrolls away |
| Player's own Play activity log | Their own result, in full even for a secret call (it's their roll; **Open**: or should a secret call hide the player's own SV? Proposed: the player sees their dice and total, not the TV or SV) |
| Server log (`ILogger`) | Call, answer, close, failures |
| Character chronicle | Nothing: it records life events (first played, deaths, revivals), not rolls |

Nothing is persisted to the database except the boost (or action cost) paid on the character. On an
app restart open calls are lost, like targeted exchanges; anything already paid stays paid.

## Messages

`RollCallTracker` is a singleton with `Changed(tableId, callId)` (as `RoundPhaseTracker`); pages
subscribe and re-read. A paid answer also publishes a `CharacterUpdateMessage` for the character
(source `roll-call`), so the GM table and any other page showing the character reload, as
`ExchangePayments` does. No new message-bus types are needed while messaging is in-process.

## NPC agents (MCP)

- `NpcTurnWatcher` gains the key `rollcall:{callId}` for a call naming one of the agent's NPCs that
  is still waiting; `wait_for_npc_turn` returns it in `Needs` with the call's skill, TV (if shown) and
  note.
- New tool `answer_roll_call(callId, npcId, boostAP, boostFAT, costType?)` answers it through
  `RollCallService` and returns the result. **Proposed: no GM approval** (the GM asked for the roll;
  the only choice is the boost). The NPC's SKILL.md gets a short section.
- An NPC with no agent attached is rolled by the GM from the panel, as above.

## Stages (one PR each)

1. **Rules core.** `CalledRollResolver` (static, `IDiceRoller`), `RollCall`/answer records,
   `RollCallTracker` (in-memory, per table, `Changed`), `RollCallService` (call, answer, GM roll,
   close, cancel, dismiss; authorization; one unit of work per answer; activity log lines;
   `CharacterUpdateMessage`). ACTIONS.md gains a "Called Rolls" section with Rocky's answers to the
   Open points. Tests with `DeterministicDiceRoller`: free vs action cost, boosts paid, level-0
   skills, attribute rolls, can't-act characters, double answers, cancel after some answers, access
   checks (player can't answer for another's PC, non-GM can't call).
2. **GM side.** `SelectionBar` button + call dialog, `RollCallsPanel` with roll-for-them, close,
   cancel, dismiss. Browser smoke test (Playwright, GM only, on a DB copy).
3. **Player side.** `RollCallModal` on the Play page, queued calls, load-on-arrive, the modal over an
   open action mode and over the targeting modal, reload through the owner. Browser smoke test with a
   GM and two players on a DB copy: call, both answer with boosts, GM sees results, an action mode
   left open underneath survives.
4. **NPC agents.** Watcher key, `answer_roll_call`, SKILL.md section, `NpcAgentActionTests`-style tests.

Later, if wanted: opposed calls (the GM rolls an NPC's skill and its total becomes the TV for the
players' answers, ACTIONS.md "Opposed TV"); saved call presets ("Perception check").

## Open points (summary)

1. A called roll is a free reaction by default with an optional "counts as an action"? (Proposed yes.)
2. A called roll never starts pre- or post-use concentration? (Proposed yes.)
3. Characters who can't act are skipped and shown to the GM, who may roll for them? (Proposed yes.)
4. The GM rolling for a player's PC: no boost? (Proposed no boost.)
5. Secret calls: what does the rolling player see? (Proposed: dice and total, no TV or SV.)
6. Agent NPCs answer without GM approval? (Proposed yes.)
