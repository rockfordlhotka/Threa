# NPC Agents over MCP

AI agents (built with RockBot) can run a table's NPCs through an MCP endpoint in the Threa web app.
The game master stays in charge: agents read the table freely, but every action an NPC takes is a
**proposal the GM approves** before it happens.

## Decisions

| Topic | Decision |
|-------|----------|
| Auth | One **agent key per table**, issued by the GM on the GM table page |
| Control | Agents **propose**; the GM **approves or rejects** each NPC action. No editing a proposal: with buy-back timing in play there's no simple edit UI |
| Protocol | MCP **2026-07-28**, stateless streamable HTTP (SDK 2.2.0). RockBot is the client, so use MRTR for mid-call choices and the Tasks extension for anything that waits on people |
| Turn order | The round timeline, see [Round Phases](TIME_SYSTEM.md#round-phases): phases around a primary phase P. Every character has a regular action at P (or held later, free); in phase 0 everyone declares at once how far they buy back for an extra earlier action (n phases = n × (1 AP + 1 FAT), at P−n); actions after the regular one go in later phases for 1 AP + 1 FAT extra. An NPC's buy-back is a proposal like any other action |
| Player characters | Agents see what can be **observed**: appearance (height, weight, skin, hair, description, portrait), visible wounds, worn or held gear. Not the sheet, not implants |

## Endpoint

- `POST /mcp` in the Threa host (`Threa/Threa/Program.cs`). It has to run in the web app's process,
  because combat state (`TargetingInteractionManager`, messaging) lives in in-memory singletons there.
- Stateless: no `Mcp-Session-Id`. Anything that spans calls is either in the game (tables, characters,
  targeting interactions) or, later, in a task store.

## Agent key

- Format: `threa_{tableId:N}_{secret}`, where `secret` is 32 random bytes in base64url.
- Sent as `Authorization: Bearer <key>`. The `AgentKey` authentication scheme
  (`Threa/Threa/Mcp/AgentKeyAuthentication.cs`) validates it with `TableAgentKeyService` and puts
  the table id in the `threa:table_id` claim. The `NpcAgent` policy on `/mcp` requires it.
- Only a SHA-256 hash is stored (`GameTable.AgentKeyHash`, inside the table's JSON, so there is no
  schema change). The GM sees the key once, when it is created.
- One key per table: creating a new key replaces the old one; revoking removes it. Keys stop
  working when the table ends.
- **Every tool is scoped to the key's table.** No tool takes a table id. Character ids are checked
  against the table (and, for NPC tools, against `IsNpc`).

## What an agent can see

- The table: status, combat, round, game time.
- The table's NPCs in full: pools, AP, wounds, effects, and on request the whole sheet (attributes,
  skills with AS, equipped items, active effects).
- Player characters: in brief on the table state, and in full through `observe_character`: what can
  be seen of them (appearance, visible wounds, worn or held gear). Their sheets (attributes,
  skills, pools, notes) and implants stay private.
- Attacks on NPCs that are still in progress.

## Stages

One PR each.

### 1. Endpoint, key, read-only tools (done)

- `TableAgentKeyService` and the GM page's **NPC Agent Access** card (create, replace, revoke, copy once).
- `NpcAgentView` (GameMechanics): the read models.
- Tools: `get_table_state`, `get_npc`, `observe_character`, `get_pending_attacks`. Results are
  structured content with output schemas.

### 2. Headless attack and defense options (done)

The targeting UI and agents build an exchange's data with the same GameMechanics code
(`GameMechanics/Combat`, tests in `CombatOptionsTests`):

- `AttackOptions.ForCharacterAsync(character, itemDal, templateDal, skillDal)`: the melee weapons (equipped,
  then unarmed Punch/Kick, never empty), the ranged weapons with their loaded ammo, and the medical
  skill. A weapon skill the character hasn't learned is used at level 0 (`SkillLookup.Resolve`). `BuildMelee(weapon?, choices?)`, `BuildRanged(weapon, choices?)`, `BuildMedical()` give the
  `TargetingAttackerData`; a melee attack uses the chosen weapon's own skill.
- `AttackChoices` (movement, cost type, boosts, called shot, Physicality, range, fire mode) and
  `TargetingAttackerData.With(choices, meleeWeapon?)`, which the attacker panel also uses when the
  player changes weapon or options.
- `DefenseOptions.For(character)` / `ForCharacterAsync(character, itemDal, skillDal)`: Dodge AS, the parry
  weapon (first melee weapon in hand: main hand, then off hand; shields don't parry) and its skill, at level 0 when unlearned, the shield and
  Shield AS, parry mode, AP/FAT. `GetAvailable(attackType)` lists the usable defenses (parry against
  melee only), `Validate(choices, attackType)` explains why a choice can't be used (unavailable,
  can't pay the cost and boosts), and `Build(DefenseChoices)` gives the `TargetingDefenderData`.
- The defender panel takes a `DefenseOptions` instead of separate values from each page, and now
  offers **Shield Block** when a shield is equipped. Play, the GM table and the character detail
  modal no longer each compute dodge/parry values.

Stage 4's `attack` and `defend` tools build on these: an agent's weapon is a `FindMeleeWeapon` /
`FindRangedWeapon` name, and a defense is a `DefenseChoices` checked with `Validate`.

### 3. Round phases on the table (done)

The table tracks the round timeline from [The Round Timeline](TIME_SYSTEM.md#the-round-timeline),
step by step as the GM runs it: call for buy-backs, play P−n ... P, call for buy-forwards before
each later phase, end the round.

- `RoundPhaseTracker` (singleton, in memory) holds each table's timeline; `RoundPhaseService`
  checks declarations against what the character can pay, charges AP and FAT when a call closes,
  and logs each step. `TableTimeService` starts a fresh timeline when combat starts or ends
  and when a round advances.
- The GM table's time controls show the timeline and the GM's next step, and let the GM declare
  for any character (players who announce out loud, and NPCs). The Play page shows the current
  phase, whether it's the character's, and the declaration form during a call.
- Declarations are hidden from everyone, the GM included, until the call closes.
- `get_table_state` includes the timeline (`Timeline`: stage, current and next phase, call
  phase, which NPCs have declared, and the revealed schedule).
- Acting outside your phase is **not blocked**: the GM runs the phases, and everyone can see
  whose phase it is (Rocky, 2026-12-01: the GM advances the phases).
- The old test-only `InitiativeCalculator`, `RoundManager` and `TimeManager` are gone.

### 4. GM approval queue, `attack` and `defend`

- An in-memory approval queue (singleton) of proposed NPC actions. It shows on the GM table page,
  where the GM can approve or reject each one.
- `attack(npcId, targetId, weapon?)` and `defend(interactionId, defense?)` run as **Tasks**: the task
  sits at *working: awaiting GM approval*, then the exchange runs through `TargetingInteractionManager`
  and `CombatService`, and the task completes with the resolution (or with the GM's rejection).
- Choices the agent left open (which weapon, which defense) are asked with **MRTR** outside a task,
  or `ElicitAsync` inside one. RockBot's `ResearchCallMode` shows how to tell the two apart in SDK 2.2.0.
- `buy_back_time(npcId, phases)` and `act_in_next_phase(npcId, held|extra)`: an NPC's declarations in a call, also proposals the GM approves (`RoundPhaseService.DeclareBuyBackAsync` / `DeclareBuyForwardAsync`).
- Server setup: `WithTasks(new InMemoryMcpTaskStore { ... }, t => t.ExecutionModeSelector = ...)`, as RockBot's ResearchAgent does.

### 5. Waiting for the NPCs' turn

- `wait_for_npc_turn`, a task that completes when something needs an NPC decision: a call for
  buy-backs or buy-forwards, a phase an NPC acts in (`RoundPhaseTracker.Changed`), a player attacking an NPC, or combat starting or ending.
- A RockBot guide (skill) for running NPCs: read state, decide, propose, wait.
