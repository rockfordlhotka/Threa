# NPC Agents over MCP

AI agents (built with RockBot) can run a table's NPCs through an MCP endpoint in the Threa web app.
The game master stays in charge: agents read the table freely, but every action an NPC takes is a
**proposal the GM approves** before it happens.

## Decisions

| Topic | Decision |
|-------|----------|
| Auth | One **agent key per table**, issued by the GM on the GM table page |
| Control | Agents **propose**; the GM approves or rejects each NPC action |
| Protocol | MCP **2026-07-28**, stateless streamable HTTP (SDK 2.2.0). Use MRTR for mid-call choices and the Tasks extension for anything that waits on people |
| Turn order | Undecided. There is no live initiative; the GM approval is the gate |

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
- Player characters: **names, species and wound count only**, roughly what the NPCs could see.
  Their sheets stay private.
- Attacks on NPCs that are still in progress.

## Stages

One PR each.

### 1. Endpoint, key, read-only tools (done)

- `TableAgentKeyService` and the GM page's **NPC Agent Access** card (create, replace, revoke, copy once).
- `NpcAgentView` (GameMechanics): the read models.
- Tools: `get_table_state`, `get_npc`, `get_pending_attacks`. Results are structured content with output schemas.

### 2. Headless attack and defense options

Building an attack is UI code today: `CombatContent.razor` (`BuildAttackerData`, weapon lists,
ammo) and `TargetingDefenderPanel.razor` (`DodgeAS`, parry, shield). Move that into GameMechanics,
for example `AttackOptions.ForCharacterAsync(character)` (the weapons and attacks a character can make,
each able to build `TargetingAttackerData`) and `DefenseOptions` (dodge, parry, shield, passive). Have the
Razor components use them, so the UI and agents build identical data. This is a refactor plus tests,
with no new tools.

### 3. GM approval queue, `attack` and `defend`

- An in-memory approval queue (singleton) of proposed NPC actions. It shows on the GM table page,
  where the GM can approve or reject each one.
- `attack(npcId, targetId, weapon?)` and `defend(interactionId, defense?)` run as **Tasks**: the task
  sits at *working: awaiting GM approval*, then the exchange runs through `TargetingInteractionManager`
  and `CombatService`, and the task completes with the resolution (or with the GM's rejection).
- Choices the agent left open (which weapon, which defense) are asked with **MRTR** outside a task,
  or `ElicitAsync` inside one. RockBot's `ResearchCallMode` shows how to tell the two apart in SDK 2.2.0.
- Server setup: `WithTasks(new InMemoryMcpTaskStore { ... }, t => t.ExecutionModeSelector = ...)`, as RockBot's ResearchAgent does.

### 4. Waiting for the NPCs' turn

- `wait_for_npc_turn`, a task that completes when something needs an NPC decision: a player attacks
  an NPC, a round advances, or combat starts or ends.
- A RockBot guide (skill) for running NPCs: read state, decide, propose, wait.

## Open questions

- Initiative / turn order: does an agent act whenever it likes (GM-gated), or only on an NPC's turn?
- Should agents see more of the player characters (for example a rough health band)?
- Should the GM be able to edit a proposal before approving it (RockBot #879 style), or only approve/reject?
