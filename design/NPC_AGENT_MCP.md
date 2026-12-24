# NPC Agents over MCP

AI agents can run a table's NPCs through an MCP endpoint in the Threa web app. Threa has its own agent for
this, `Threa.NpcAgent` (stage 14).
The game master stays in charge: agents read the table freely, but every action an NPC takes is a
**proposal the GM approves** before it happens, except moving and turning on the battle map (stage 6),
which the agent does at once and the GM watches.

## Decisions

| Topic | Decision |
|-------|----------|
| Auth | One **agent key per table**, issued by the GM on the GM table page |
| Control | Agents **propose**; the GM **approves or rejects** each NPC action. No editing a proposal: with buy-back timing in play there's no simple edit UI. **Except `move`, `turn` and `set_posture`** on the battle map: done at once (Rocky 2026-12-07: "an agent should be able to move an npc it controls"); the GM sees them on the map, gets a notice of each move, and moves or turns the token back by hand |
| Protocol | MCP **2026-07-28**, stateless streamable HTTP (SDK 2.2.0). Use MRTR for mid-call choices and the Tasks extension for anything that waits on people |
| Turn order | The round timeline, see [Round Phases](TIME_SYSTEM.md#round-phases): phases around a primary phase P. Every character has a regular action at P (or held later, free); in phase 0 everyone declares at once how far they buy back for an extra earlier action (n phases = n × (1 AP + 1 FAT), at P−n); actions after the regular one go in later phases for 1 AP + 1 FAT extra. An NPC's buy-back is a proposal like any other action |
| Player characters | Agents see what can be **observed**: appearance (height, weight, skin, hair, description, portrait), visible wounds (wounded locations and the wounds themselves apart), the condition anyone at the table could see (dead / passed out / unable to act), worn or held gear. Not the sheet, not implants, not exact FAT/VIT |
| Powers | Stage 7: the NPC agent casts, counters, gathers and works extended actions **through the same services a player uses**, as proposals the GM approves (no second casting path). The agent acts for the GM on visibility, and a refusal that stops a proposal comes back at once, before anything is queued **(default)** |
| Combat results | Stage 13: `attack` and a power attack **return at lock-in** - they no longer hold the agent's tool call until the round ends; the exchange's result arrives through `wait_for_npc_turn` (`AttackResolved` / `AttackCancelled`). `waitForResult: true` keeps the old wait for task-mode clients |
| Hidden NPCs | Stage 13: the agent can propose **`reveal`** (GM-approved) to bring one of its NPCs out of hiding; a hidden NPC's `say` is told to the agent as GM-only until then |

## Endpoint

- `POST /mcp` in the Threa host (`Threa/Threa/Program.cs`). It has to run in the web app's process,
  because combat state (`TargetingInteractionManager`, messaging) lives in in-memory singletons there.
- Stateless: no `Mcp-Session-Id`. Anything that spans calls is either in the game (tables, characters,
  targeting interactions, the GM's proposal queue) or in the in-memory task store.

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

## Trying a real agent locally

The development-only endpoints make a disposable test table, so a real LLM agent can be pointed at
a local server. **They exist only in Development** (`Program.cs` maps them then; outside it the
routes do not exist at all), they refuse any request that is not from the loopback interface, and
they ask for no authentication - so they never answer on a deployed server. The table is built by
GameMechanics' `DevTestTableService` (never an MCP tool); the endpoints live in
`Threa/Threa/Services/DevTestTableEndpoints.cs`.

1. Run the web app in Development against a **copy** of a database (never the live one):
   `ConnectionStrings__Sqlite=<path to the copy>` and `ASPNETCORE_ENVIRONMENT=Development`.
2. Make a table: `curl -X POST http://localhost:<port>/dev/test-tables -H 'Content-Type: application/json'`
   - optionally with a JSON body (`pcCount`, `theme` - matched case-insensitively and stored in its
   canonical form, `withScene`; the header matters: a body sent with any other content type -
   `curl -d` without it, for instance - is refused with 415). The answer carries the table id, the
   dev GM's player name, sign-in email and password, the PCs (each with its own sign-in email and
   password), the **agent key** and the **MCP URL** to use. The login form takes the email: sign in
   as the GM in the browser with the answer's `gameMaster.email` (`devgm-xxxx@dev.local`) and its
   password.
3. Plug the key into the agent's MCP config as the bearer token for `/mcp` (stateless streamable
   HTTP, as above) and let it run the table: the GM approves the agent's proposals on the GM page,
   or with the same `NpcProposalQueue` the tests use.
4. Clean up: `curl -X DELETE http://localhost:<port>/dev/test-tables/<tableId>` (204; a table the
   builder did not make is refused with 400). It removes the table, its dev players, their
   characters, the NPCs spawned there and the templates those batches created.

`GameMechanics.Test/McpScriptedClientTests.cs` drives the same flow end to end with a real MCP
client and no LLM (the scripted session: read the table, propose NPCs, speak, open the door, move,
fight), which is also how the endpoints are tested.

## What an agent can see

- The table: status, combat, round, game time.
- The table's NPCs in full: pools, AP, wounds, effects, and on request the whole sheet (attributes,
  skills with AS, equipped items, active effects).
- Player characters: in brief on the table state, and in full through `observe_character`: what can
  be seen of them (appearance, visible wounds, worn or held gear). Their sheets (attributes,
  skills, pools, notes) and implants stay private.
- Attacks on NPCs that are still in progress.
- The NPCs' powers and the table's extended actions (stage 7): what each NPC can cast and counter, the pools its
  items hold and what their powers cost, the extended actions running, and the instants an NPC can cast as a defense.
  The agent acts for the GM, so these are the GM's view (design/POWERS.md "Built (stage 12)").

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

### 4. GM approval queue, `attack` and `defend` (done)

Every NPC action is a proposal the GM approves or rejects. Nothing happens until the GM approves.
(Stage 6's `move` and `turn` on the battle map are the exceptions: done at once; so is `set_posture`, battle map stage 21.)

- `NpcProposalQueue` (singleton, in memory) holds each table's pending proposals. The GM table
  page shows them in an **NPC Agent Proposals** card (only while something is waiting), each
  with Approve and Reject. Proposals never go to the shared activity log: players would see
  what the NPCs are about to do.
- `NpcAgentActions` (GameMechanics) checks each action before the GM sees it (the NPC is the
  table's, the target is at the table, the weapon or defense exists, the NPC can pay), and again
  when the GM approves, since the table may have moved on (an approved action that can no longer
  happen ends `Failed`). Then it runs the action as the GM page would:
  - **attack**: the NPC pays, confirms, the target defends (a player on the Play page, the GM,
    or an agent's `defend` for an NPC), and the result comes back. The attacker's aftermath (ammo,
    a poor Physicality check's AV penalty) is applied. Cancelling before the exchange resolves,
    or nobody answering within `ExchangeTimeout`, calls it off and refunds the cost. Since stage 13
    the tool **returns at lock-in** (it no longer holds the agent's round until the exchange
    resolves): the result arrives through `wait_for_npc_turn` (`AttackResolved`/`AttackCancelled`),
    or at once with `waitForResult: true` (the old wait, for task-mode clients).
  - **defend**: the NPC pays for an active defense, locks it in, and when the attacker has
    confirmed, the exchange resolves and the hit is applied to the NPC (as the GM's "accept
    damage" does). An approved defense goes ahead even if the agent stops waiting; if the
    attacker never confirms within `ExchangeTimeout`, the defense stays locked in (the attack can
    still resolve, at the latest when the round ends, and its hit lands on the NPC automatically)
    and the agent is told so (`Withdrawn`).
  - The payments, refunds and the result are the exchange's, as for pages
    (TARGETED_EXCHANGE.md): the agent asks `TargetedExchange` to lock in and cancel. The result
    lands when the exchange resolves (the exchange applies and logs it); the agent only makes sure.
    An exchange still open when the round ends resolves (an attack locked in, against a passive
    defense if needed) or is called off and refunded.
  - **buy_back_time** / **act_in_next_phase**: the declaration is made through `RoundPhaseService`,
    hidden until the GM closes the call like everyone's.
- One pending proposal per NPC per kind (per attack, for defenses). A proposal waits up to an
  hour for the GM, then it's withdrawn; so is one whose call or task the agent cancels.
- Tools (`Threa/Threa/Mcp/NpcAgentActionTools.cs`): `attack`, `defend`, `buy_back_time`,
  `act_in_next_phase`, `set_stance` (stage 4a), `use_skill` (stage 4b), `take_action` (4b-2), `rest`, `reload` and
  `unload` (stage 4c), `treat` (stage 4d), `equip` and `unequip` (stage 4e), `toggle_effect` and `use_item` (stage 4f), `move` (stage 6), `activate_power`, `counter_power`, `recover_pool`, `join_extended_action`, `take_step`, `leave_extended_action` and `complete_extended_action` (stage 7), and the read tools `get_proposals`, `get_ammo`, `get_inventory` and `get_surroundings` (stage 6). Results are `AgentActionResult`:
  `Outcome` (Done, Rejected, Withdrawn, Failed, Cancelled), a message, and for an exchange the
  resolution (hit, AV, TV, SV, location, FAT/VIT damage, wounds).
- The action tools run as **Tasks** when the client opts in (`WithTasks` with an
  `InMemoryMcpTaskStore`, 2 h TTL; `NpcAgentCallMode.Select`); as plain calls they wait just as
  long. SDK 2.2.0 gives a tool no way to set the task's status message, so "waiting for the GM"
  shows in `get_proposals` instead.
- Choices left open (attack without a weapon, defend without a defense) are asked with
  `ElicitAsync` inside a task and **MRTR** outside one (`NpcAgentCallMode.AskChoiceAsync`, the
  ResearchCallMode approach). If the client can't answer: the first melee weapon, or Passive.
- A task's tool runs after the HTTP request has ended, but would inherit its `HttpContext`, and
  CSLA's ASP.NET Core context manager would use the disposed context. The call-tool filter
  `NpcAgentCallMode.DetachTasks` runs task-mode action tools without the request's execution
  context. The table id comes from the MCP request's user claims, not `HttpContext`.

### 4a. Stances (done)

NPCs have a character's combat stances (Rocky: "NPCs should have the full range of behaviors
like a character"):

- **`set_stance`** proposes `Normal`, `ParryMode`, `DodgeFocus` or `BlockWithShield`, like the
  Play page's stance chips. Both go through `CombatService.SetStance` (checked by
  `StanceRefusal`): parry mode is an action (1 AP + 1 FAT, or 2 AP) and needs a melee weapon in
  hand; Block with Shield needs a shield; the others are free. A proposal of kind `Stance`, one
  pending per NPC.
- **The stance is the default defense.** `defend` without a defense uses
  `DefenseOptions.PreferredDefense` (parry mode: Parry, Dodge Focus: Dodge, Block with Shield:
  ShieldBlock, when available against that attack), as the player's defense panel and the Play
  page's Defend screen do; otherwise it asks, or defends passively.
- Parry mode ends when the NPC pays for another action (its attack, a dodge, a block), and a
  refund of a cancelled one gives it back, as for characters (COMBAT_SYSTEM.md "Active Defense:
  Parry"). `get_npc` returns the NPC's `Stance`.

### 4b. Skill and attribute checks (done)

- **`use_skill`** proposes a skill check (`skill`: one of the NPC's skills by name or id, or one a
  loaded chip grants, `SkillCheckContext.Find`) or an attribute check (`attribute`), against a
  `targetValue` (default 8), with cost and boosts, as a player's Use Skill and Action on the Play
  page. Both run `CombatService.UseSkill` / `CheckAttribute`: an action that ends concentration;
  a skill with pre-use concentration starts it instead of rolling (`SkillCheckRefusal` refuses a
  second start while it runs; the action and boosts are paid then) and the time system rolls it when
  the concentration completes (`CombatService.CompletePreUseSkill`: its AS then, the TV, boosts,
  multiple-action penalty and light stored at the start); a success with post-use concentration
  starts that.
- A proposal of kind `SkillCheck`, re-planned on approval. The result carries `Check` (AS, roll,
  total, TV, SV, success, concentration started) and the roll is logged at the table. For a
  pre-use skill the result says concentration began (no roll yet); the completion roll is logged
  for the GM only when the NPC is hidden from the players (`ActivityLogVisibility`; the start line too) and kept on the NPC, where the agent reads it: `get_npc`'s
  `LastConcentrationCheck` (the roll as logged, or why it wasn't rolled, interrupted included, with its game time; cleared when the next pre-use concentration starts).

### 4b-2. Named actions: `take_action` (done)

Players have an "Anonymous Action" (`AnonymousActionMode.razor`): a **named** action - "Light the
torch", "Bar the door" - that takes one action, a full round or N rounds, with an optional attribute
check (design/ACTIONS.md "How Long an Action Takes"). NPCs had only `use_skill`, which needs a skill
or an attribute and no name.

- **`take_action`** (`npcId`, `name` - trimmed, 1-80 characters -, `rounds`: 0 one action (the
  default), 1 a full round, N >= `ActionDuration.MinRounds` N rounds, an optional `attribute` with
  `targetValue` (8), `payWith`, `apBoost`/`fatBoost` - a boost needs the attribute) proposes the
  action with the **same rules as that screen**:
  - one action needs an attribute to roll, as the screen does;
  - a long action with no attribute rolls nothing: `CombatService.TakeLongAction(npc, name, rounds,
    cost)`, and what it did to the concentration it ended is the second log line;
  - a long action with an attribute starts now and is rolled when its last round ends
    (`CombatService.CheckAttribute(..., rounds, name)`, the name in the log line);
  - one action with an attribute: `CombatService.CheckAttribute(npc, attribute, tv, cost, boost)`,
    the log line naming the action in front of the attribute.
- The screen's own refusals come back **before the GM sees the proposal** (`ActionDuration.Refusal`,
  `CombatService.LongActionRefusal`, can't act, `CombatService.CannotPay`), as everywhere else. It is
  an action (1 AP + 1 FAT, or 2 AP, plus boosts) and ends concentration, as the screen warns.
- A proposal of kind `Action` ("named action", the panel's "Action"), summary
  `{NPC}: {name} ({attribute} vs TV {tv}[, takes a full round], {cost})`; re-planned with fresh state
  on approval (Failed "Approved, but the action can't be taken now: ..."). The result carries
  `Check` with `TakesRounds` set for a long action (nothing rolled yet then), and the log line is
  GM-only for a hidden NPC (`ActivityLogVisibility`), as the screen's is.

### 4c. Rest, reload and unload (done)

- **`rest`** proposes resting with `ap` AP instead of acting, as the Play page's Rest. Both go
  through `CombatService.Rest` (checked by `RestRefusal`): not dead or passed out (0 FAT may
  rest), FAT to recover, nothing spent and no action this round (`ActionPoints.CanRest`). Each AP
  rested recovers 1 FAT at the end of the round; resting ends parry mode. Kind `Rest`.
- **`get_ammo`** lists the NPC's ranged weapons (loaded, capacity, ammo type) and the ammo it
  carries that fits each, with the rounds a reload from it loads and its concentration rounds,
  and where it's stowed (`StowedIn`) with the extra AP to get it out (`RetrievalAP`).
- **`reload`** (weapon, optional `ammo`: else the magazine that fits within easiest reach, then the
  fullest, else loose rounds the same way; a stowed source adds its retrieval AP to the cost) and **`unload`** (weapon, optional `rounds`: else all) run `WeaponReloadService`,
  as the Play page's Reload and Unload modes do: an action that ends concentration. A magazine
  swap or a single loose round is immediate (the weapon and the source are saved through
  `ItemManagementService`, in the same transaction as the NPC's save); more loose rounds take
  concentration (3 rounds per game round) and the time system moves them when it completes.
  Kinds `Reload` and `Unload`, re-planned on approval with fresh state.

### 4d. Medical treatment (done)

- **`treat`** proposes treatment with a medical skill (`skill`, else the NPC's best; First-Aid,
  Nursing, Doctor...) on the NPC itself or another character at the table (`targetId`), with cost
  and boosts, as the Play page's Medical. Both run `CombatService.Treat` (refusals from
  `TreatmentRefusal`): an action that ends concentration, rolled by `MedicalResolver` (AS + boost +
  multiple-action penalty + 4dF+ vs TV 8, plus the skill's SV bonus; the healing table gives the
  amount). A success starts the NPC's treatment concentration (the skill's post-use rounds, at
  least 1), and the time system heals the patient, itself or another character, when it completes
  (Rocky 2026-12-03).
- A proposal of kind `Medical`, re-planned on approval. The result's `Check` carries the roll,
  the SV, `Healing` and the treatment rounds; it's logged at the table.
- With a battle map up (design/BATTLE_MAP.md "Built (stage 17)", Rocky 2026-12-08), another patient must be
  within the NPC's Range 1 reach (1 m edge to edge, with the tolerance; in a line of sight): else the call
  fails with the reason before the GM sees it ("(The GM can allow it from the GM table.)"), and again on
  approval. Treating itself never is refused.

### 4e. Equipment (done)

- **`get_inventory`** lists everything the NPC carries, with item ids: equipped slots, the slots an
  item goes in, its container (or Skillwire), curses, and what changing it takes in combat.
- **`equip`** (`item` by id or name, optional `slot`) and **`unequip`** (`item`) run
  `EquipmentService`, as the Play page's inventory does (EQUIPMENT_SYSTEM.md "Changing Equipment in
  Combat", Rocky 2026-12-03): free out of combat; in combat drawing, stowing or swapping what's in
  hand, jewelry and skill chips is an action (1 AP + 1 FAT, or 2 AP) that ends concentration, and
  armor, clothing, implants and other worn gear can't be changed. A skill chip `equip`s into the
  NPC's Skillwire and `unequip`s out of it. An item in a container comes out first; what the item
  replaces comes off (not a cursed item). The check, payment, item changes and the NPC's save are
  one unit of work.
- Kinds `Equip` and `Unequip`, checked again on approval with fresh state (combat may have started).
### 4f. Item activation (done)

- **`toggle_effect`** (`item`, optional `effect`, `on`) turns a toggleable effect of an equipped item
  on or off, and **`use_item`** (`item`, cost) uses an item, as the Play page's Activate screen and
  inventory Use do, both through `ItemActivationService` (ITEM_EFFECTS_SYSTEM.md "Activating Items",
  Rocky 2026-12-03): a toggle costs its AP and isn't an action; using an item is an action that
  applies its On Use effects, and a consumable is used up. `get_inventory` lists each item's
  `Toggles` (AP cost, on or off) and whether it's `Usable`. Stage 14 (BATTLE_MAP.md "Carried lights"):
  lighting a torch, lantern or flashlight in hand is such a toggle; its light lights the map around the
  NPC (a cone where it faces), so players, and other NPCs' sight, see by it, and it burns its fuel while lit.
  A light item is equippable whatever its type (`get_inventory`'s slots).
  How long it takes (issue #309 stage 2, ACTIONS.md "How Long an Action Takes"): a use or a switch-on may
  take a full round or longer (`get_inventory`'s `UseTakesRounds`, each toggle's `OnTakesRounds`), and a
  skill may (`get_npc` skills' `TakesRounds`). Then `use_item`, `toggle_effect` and `use_skill` start a
  full-round action (the NPC's only action that round), and it happens at the end of its last round: a
  skill is rolled then (`get_npc`'s `LastConcentrationCheck`). An active defense or a failed Focus check
  spoils it. Switching off is always at once.
- Kinds `Toggle` and `UseItem`, checked again on approval with fresh state.
### 5. Waiting for the NPCs' turn (done)

- `wait_for_npc_turn` (`Threa/Threa/Mcp/NpcAgentTurnTools.cs`, a task when the client opts in,
  like the action tools) returns when an NPC has something to decide. `NpcTurnWatcher`
  (GameMechanics) reports each kind of need with a key:

  | Need | Key | When |
  |------|-----|------|
  | `CombatStarted` / `CombatEnded` | `combat:on` / `combat:off` | Combat starts or ends |
  | `BuyBackCall` | `buyback:{round}` | The GM calls for buy-backs (lists NPCs that haven't declared) |
  | `NpcPhase` | `phase:{round}:{phase}` | The GM plays P (every NPC), or a phase an NPC bought back or forward to |
  | `BuyForwardCall` | `buyforward:{round}:{phase}` | The GM calls for buy-forwards |
  | `Attacked` | `attack:{interaction}` | An attack on an NPC is waiting for its defense |
  | `RollCall` | `rollcall:{call}` | The GM's call for a roll is waiting for NPCs that can roll (design/CALLED_ROLLS.md "Built (stage 4)"); in or out of combat; `CallId` for `answer_roll_call` |
  | `PowerOffer` | `offer:{offer}` | A power cast on a living NPC is waiting for it to accept or resist it (design/POWERS.md "Built (stage 5c)"); `OfferId` for `answer_power_offer` (accept, or resist: a resisted power attack the NPC then defends) |
  | `SideChanged` | `side:{npcId}:{disposition}` | An NPC's disposition changed (stage 8): an event, listed only when it's new |
  | `Announcement` | `announce:{sequence}` | A GM announcement posted since the cursor's `logseq:{n}` (stage 9): an event, listed only when it's new |
  | `Sighted` | `sees:{npcId}:{pcId}` | Out of combat, a player character walked into an NPC's sight (stage 10): an event, listed only when it's new |

- The result's **cursor** holds the keys open at the time; the next wait returns only when a key
  it doesn't hold appears (or combat ends). So the agent isn't woken twice for the same phase or
  attack, and declarations or resolved exchanges don't wake it. Without a cursor, whatever is open
  now is returned at once, except that being out of combat isn't news. `Needs` lists everything
  open, with `IsNew` on what woke the agent.
- It wakes on `RoundPhaseTracker.Changed` (every timeline step; combat starting or ending and a
  new round reset the timeline), `RollCallTracker.Changed`, `NpcDispositionNotifier.Changed` (stage 8), the table's
  activity log (a GM announcement, stage 9) and the table's map updates (an out-of-combat wait, stage 10), checks attacks on NPCs (in memory) every 0.5 s, and reads the
  table again every 15 s. It waits up to `waitMinutes` (default 30, at most 110, under the task
  store's 2 h TTL), then returns `TimedOut`.
- The guide for the NPC agent (`Threa.NpcAgent`, or any other) is `Threa/Threa/Mcp/SKILL.md`: conventions, the tools, the loop (orient,
  wait, decide and propose, wait again) with what to do for each need, and defaults for playing
  the NPCs. The server's `initialize` instructions are its short version.

### 6. The battle map (done)

With a battle map up at the table (design/BATTLE_MAP.md, "Built (stage 10)"), an NPC sees for itself:

- **`get_surroundings`** (read only): what one NPC sees from its own token (walls, closed doors and
  darkness hide things): each token with distance, range value, bearing, cover, melee reach, moving
  and down; where it last saw tokens it lost sight of (never where they are now); the doors it sees;
  its position and, in combat, its movement left this round and the next sprint. `OnMap` false without
  a map or a token for the NPC: play as before. Stage 15 (design/BATTLE_MAP.md "Built (stage 15)"): the
  NPC's own senses count (darkvision, thermal sight, seeing invisible, from its effects); an invisible
  character, or one in or behind magical darkness, isn't listed unless a sense sees it; a token it only
  senses within 1.5 m in the dark is listed with `OnlySensed` (unseen for the rules, stage 16). Sight has no
  fixed range (Rocky 2026-12-07); the scene's visibility limits it (bright to it, dim to 0.6 of it), and
  `Lights` lists the lights the NPC sees burning (seen farther than what they light: to the visibility, or
  at any distance in clear air). Far sight (design/BATTLE_MAP.md "Far sight": binoculars or a spyglass raised,
  a far-sight spell, from its effects) sees farther through the visibility in its cone, the way the NPC faces,
  so `turn` aims it; noticing at range (`MapNoticing`) is reported with stage 16. Stage 17 (design/BATTLE_MAP.md
  "Built (stage 17)"): `MeleeReach` is the NPC's longest melee weapon's reach (Range 1, or 2 with a polearm or spear;
  `MeleeReachMeters` with the 0.25 m tolerance), and `InMeleeReach` is within it, by distance only. Stage 20 (design/BATTLE_MAP.md
  "Built (stage 20)"): each token's `SizeMeters` (its footprint, a character's species' size unless the GM sized the
  token) and a character's `Size` (its species'), and the NPC's own; `get_npc` gives the NPC's `Size`, and `defend`
  takes an optional `size` against ranged attacks, by name only (Tiny, Small, Medium or Normal, Large, Huge; a number is refused), default the species' (as every defense is filled in). The GM's "players see the
  whole map" switch (design/BATTLE_MAP.md "Built (stage 23)") changes only what players are shown: an NPC
  still sees for itself, and its attacks go by that.
  Stage 18 (design/BATTLE_MAP.md "Built (stage 18)"): a character the NPC sees has `InTheWay` when someone stands in the
  NPC's line of fire to it ("Bram in the way"; "someone" for a person the NPC doesn't see or only senses in the dark):
  ½ cover, in its `Cover` unless walls give more; an NPC the GM hid from players never counts, nor does anyone prone
  (stage 21: lying flat, they aren't in the way). The NPC's attacks carry the
  same facts (the GM's summary names who is in the way, as the NPC sees them: "someone" for one it doesn't), and
  `get_pending_attacks` gives each attack on an NPC its `SuggestedCover` (`defend`'s default) and `CoverNote`.
  Stage 19 (design/BATTLE_MAP.md "Built (stage 19)"): an NPC's exchanges resolve as everyone's: the map's facts are taken
  again as one resolves, so a ranged attack's side that moved meanwhile counts as moving (-2 AV / +2 TV) and the range,
  cover, prone/crouching and light the map filled in follow where the tokens are (and how the defender's lies) then (a
  value the agent named stays its own; one equal to the map's counts as the map's); a target out of reach, beyond Extreme
  or out of sight calls it off, refunded. `attack`'s and `defend`'s results say what changed (`Exchange.MapChanges`, and
  "On the map as it resolved: ..." in the message) or why it was called off ("...was called off as it resolved:
  <reason>"; a refund is mentioned only when the NPC's defense cost something); the tool descriptions say so.
  Stage 21 (design/BATTLE_MAP.md
  "Prone and crouching (stage 21)"): the NPC's own `Posture` and each character's (Standing, Crouching, Prone), and in combat
  `Movement.Prone` (it crawls: a 1 m limit and no next sprint); `defend`'s `prone` and `crouching` default to its token's posture
  as it stands when it defends (against a ranged attack, +2 TV each; set_posture Prone first and the defense gets it), as a
  player's defense panel starts them.
- **`set_posture`** (stage 21; **not a proposal**, as `turn` isn't): `Standing`, `Crouching` or `Prone`, at once through
  `TokenPostureSetter` as the agent (`NpcAgentActions.SetPostureAsync`, `NpcMapQueries.PlanPostureAsync`). Going down and
  rising from a crouch are free; standing up from prone in combat is an action the NPC pays (`payWith`, default 1 AP + 1 FAT
  when it has the FAT; `CombatService.StandUp`: ends concentration and parry mode; refused as a player's is). Refused while
  the GM has locked tokens or, in combat, when the NPC can't act. A prone NPC's `move` crawls (1 m a round, no sprint: the
  plan stops there and says why).
- **`set_door`** (**not a proposal**, as `move` is): opens or closes a door on the battle map at once through
  `DoorSetter`'s agent path (`NpcAgentActions.SetDoorAsync`, `NpcMapQueries.PlanDoorAsync`): `state` `"Open"` or
  `"Closed"` (any case; `"Locked"` is refused: only the GM locks or unlocks doors), optional `door` (a door `Id` from
  `get_surroundings`' `Doors`; left out, the nearest door the NPC can reach - none in reach is refused). The door must
  be one the NPC sees now (a **secret** door counts: NPCs are the GM's and know what is hidden), its token must reach
  it (`DoorSetter.Reach` with `DoorSetter.ReachMeters`: too far, or a wall in between, refuse it with different
  messages), it must not be locked ("only the GM can unlock it") and token movement must not be locked; in combat an
  NPC that can't act is refused, as for a turn. Opening or closing is free, as it is for players: no AP, not an
  action. The table's log says it ("Goblin opens the door."), GM-only for a hidden NPC
  (`ActivityLogVisibility`). The command re-checks inside its unit of work that the token is an NPC token of the
  table and re-checks reach, locked and tokens locked; the type rule is the players' (`TableAccess.Member`, the
  table's agent included - as `TokenMoveRule` lets the agent move), and the player path never runs for the agent
  (it has no token of its own). The same `WallsChanged` map update is published.
- **`move`** (**not a proposal**, Rocky 2026-12-07: "an agent should be able to move an npc it
  controls"; until then it was a proposal of kind `Move`, now gone): `toward` a character (into melee
  reach, its longest weapon's since stage 17, if the NPC sees it, else to where it last saw it) or to `x`,`y` in squares, at most `distance` m.
  The server finds the way round walls; it never paths through a closed door (`set_door` opens it), and in combat meters it as a
  player's move: past 4 m the NPC takes and pays a sprint action (`sprint`: `"sprint"` by default,
  `"none"`, or `"fullround"`); past what it may move it stops short. The move is made at once through
  `TokenMover` as the agent (checked, metered and region-triggered as a player's, not the GM's free
  move; refused while tokens are locked, with no movement left, or when the NPC can't act), and the
  result says where it ended, the meters, the sprint paid and, if something on the map stopped it,
  "stopped at (x, y)" with a player's words ("Something stops the move here."). The GM sees it on the
  map and gets a notice on the map panel ("Goblin (agent) moved: 9 m east toward Alia, sprinted (1 AP +
  1 FAT)"; an NPC's moves on a scene merge into one notice), never the table's log. It isn't a task
  tool any more (it doesn't wait).
- **`attack`** refuses a target the NPC doesn't see, before the GM sees anything, as it refuses no line
  of sight, out of range and out of reach (stage 7; since stage 17 the weapon's reach: without a weapon named, it
  strikes with one that reaches).
- **Region triggers** (design/BATTLE_MAP.md "Built (stage 24)"): agents still never see regions or
  triggers. A trigger's damage on an NPC goes into its pending pools and wounds as any hit's does, so
  `get_npc` shows it; stairs that take an NPC's token to a scene that isn't up at the table leave it off
  the map for the agent (`OnMap` false) until the GM puts that scene up.
- **No search** (design/BATTLE_MAP.md "Built (stage 22)"; Rocky 2026-12-08): NPCs are the GM's, who
  knows what is hidden, so there is no `search` tool and the server's Search (`MapSearch`) refuses an
  NPC. Notice TVs and what players' characters found never reach the agent; `get_surroundings` lists
  secret doors as Secret, as before.
- **Hazards** (stage 11): "knows what is hidden" is now shown, not just assumed. `get_surroundings`
  lists `Hazards` - each region on the active scene, on a layer in play (`MapLayers.RegionsInPlay`,
  the map's own rule for what works; a region a power drew on a place counts), with at least one
  trigger whose `When` isn't `Manual` (`MapHazards`): `Id`, `Name`, its middle in squares
  (`RegionTriggers.Middle`), `Meters` to its nearest point from the NPC's token edge (0 when it stands
  in it), `Bearing`/`Compass`, `Inside` (`RegionTriggers.Inside`), `FiresOn` (the `Who` its own
  triggers agree on, `Anyone` when they differ), `HurtsNpcs` (a trigger for `Anyone` or `NpcsOnly`)
  and the GM's `Notes`. Nearest first, at most 20.
  **`move` steps round them**: by default the path search treats each region that fires on an NPC's
  outline as blocking (`MapHazards.Outline`: a polygon's edges, a circle's as a 16-sided polygon),
  except one the NPC is already inside or one that contains the goal point; a way that only goes
  through one refuses the move naming the traps and saying `throughTraps: true` walks through anyway.
  A region that fires only on PCs is never avoided: it is the NPCs' side's trap, safe for them, and a
  place to lure PCs over. `throughTraps` (default false) skips the avoidance.

### 7. Powers (done)

An NPC agent uses powers the way a player does (design/POWERS.md "Built (stage 12)"): through the same services, as
GM-approved proposals like `attack`. There is no second casting path: `activate_power` casts through
`PowerCastingService.CastAsync`, `counter_power` through `PowerCounterService.CounterAsync`, `recover_pool` through
`ManaGatheringService.StartAsync`, and `join_extended_action` / `take_step` through `ExtendedActionService.JoinAsync` /
`TakeStepAsync`. A ritual power is never cast: it is begun as an extended action
(`ExtendedActionService.BeginRitualAsync`, the caster joining at once), its steps pouring the power in.

**What the agent sees:**

- **`get_npc`**: `Powers` (each power via `PowerCasting.Powers`/`Find`: name, skill, school(s), cost in words
  (`PowerCasting.DescribeCost`), the check (`DescribeCheck`: AS, TV, speed), reach (`DescribeReach`), damage, healing,
  dispel tags, `Ritual`, and `NotCastable` when it can't be cast now), `ItemPools` (the pools its items hold:
  `ItemPools.Of`), `Counters` (the powers it can counter now, `PowerCounterService.CounterableAsync`: what they are,
  who cast them and on whom; the counter is rolled first, its total isn't shown) and `Sources` (the outside sources it
  can draw on - the ones its powers' costs and its items' recharge name, design/POWERS.md "Built (stage 2d)": library
  name, limit left, cut off for it).
- **`get_table_state`**: `ExtendedActions`, the extended actions running at the table (`ExtendedActionService.
  GetForTableAsync`: id, name, kind, participants, the step TV now, the risk track with how much a failed step adds,
  and whose step the GM has called for). The agent acts for the GM (a default): it sees the GM's view, the TV even when
  it's hidden from players.
- **`get_pending_attacks`**: `Reactions`, the instants the NPC can cast as the defense now
  (`DefenseOptions.Reactions`); `defend` takes `defense "Power"` and `power` (the instant's skill id or name): the cast
  is paid as its cast at lock-in, never refunded.
- **`get_inventory`**: each item's `Pools` (a battery, charges, a light's fuel; what an item power's costs draw on)
  and `PowerCost` (what the item's power-setting effects cost, in words; `toggle_effect` and `use_item` pay them, and
  their refusals reach the agent before the GM sees the proposal).

**The tools** (all proposals, kind `Power`, `Counter`, `Gather`, `ExtendedStep`, `LeaveExtended` or
`CompleteExtended`, in the GM's approval queue like every other NPC action, `NpcProposalsPanel`):

- **`activate_power`**: a target, an area's, a place's or a chain's aim (`areaX`/`areaY` or `areaAtCharacterId`;
  `targets`, comma-separated character ids), the action's cost and boost, generic points (2 AP, 1 AP + 1 FAT or a
  school's mana), the one school's `{M}` (`anySchool`), X and the pump (`xPool`, `pumpPool`: mana or FAT), Drive
  (`driveVitality`, `maxDrives`), skipping gestures, vocals or components, and faster steps (an option, +1 TV a step,
  not a necessity). The same `CastRequest`
  the Magic tab builds; `PowerCasting.Refusal`/`ReactionRefusal` checked before the queue. A power attack's exchange is
  waited for, as an `attack`'s is; an offer to a target waits for the target's answer (stage 5c); an area's or a
  chain's exchanges are reported, not waited on. A power that takes a full round or longer starts as a full-round
  action (`activate_power` returns "started, it lands when the casting completes", no exchange yet) and its attack,
  area, chain or place completes when the casting does (design/POWERS.md "Built (stage 10c)").
- **`counter_power`** (design/POWERS.md "Built (stage 5e)", decision 33): an offer not yet answered or a power attack's
  exchange (`kind`, `counteredId`, from `get_npc`' `Counters`), countered with one of the NPC's instants. Paid and
  rolled whatever the roll, its total at least the countered cast's stopping it. A reaction takes no X, pump, Drive or
  faster steps.
- **`recover_pool`** (design/POWERS.md "Built (stage 2b)"): the pool to gather for (its kind, "mana:fire", or a
  school's name). Refused in combat, as a player's Gather is; the concentration runs until the mana is in, the pool is
  full, the FAT would run out, or the table's clock moves it.
- **`join_extended_action`** and **`take_step`** (design/POWERS.md "Built (stage 8a)"): the action's id, from
  `get_table_state`' `ExtendedActions`; a step's skill, cost and boost, skipped components, and for a ritual the power
  poured in (`power`, `powerPool`, `anySchool`: mana, FAT or an outside source, all or nothing). Both go through the
  GM's approval (a default).
- **`leave_extended_action`** and **`complete_extended_action`** (stage 11; design/POWERS.md "Built (stage 8a)",
  "8b, rule 5"): the action's id. **Leave** goes through `ExtendedActionService.LeaveAsync` - the concentration comes
  off with no penalty - and its proposal's summary warns when leaving ruins the action
  (`ExtendedActions.LeavingRuins`: a ruin-on-break action's leaving is a break of it), as the leaving screen does.
  **Complete** goes through `CompleteAsLeaderAsync`, so only the action's leader may (`get_table_state`'
  `ExtendedActions` gives its `LeaderId`; the GM can too, by hand). The service's refusals (not in it, not running,
  not the leader) come back at once where they can be read before the GM sees the proposal. Both are proposals, of
  their own kinds (`LeaveExtended` and `CompleteExtended`: the queue holds one pending proposal per NPC per kind, and
  a step waiting for the GM must not block a leave or a completion), and the service's authorization is the one
  `JoinAsync` already uses (the table's GM, or the
  character's player; an agent's principal acts for the NPCs at its table - `AccessChecks.CanAccessCharacterAsync` -
  and is no wider for players).
- **`defend`** with `defense "Power"` and `power`: the instant from `get_pending_attacks`' `Reactions`, cast as the
  defense.
- **`wait_for_npc_turn`** reports what powers need: `Gathering` (an NPC gathers mana) and `ExtendedConcentration` (an
  NPC holds an extended action's concentration), reported so the agent isn't surprised by what an NPC is doing,
  nothing to answer; and `CalledStep` (the GM calls for an NPC's step in a running extended action, decision 29:
  answer with `take_step`).

**Decisions taken (defaults, Rocky to confirm):**

- **(default)** Refusals before the queue: a cast, a counter or a gathering that can't be proposed now (the pools, the
  action's cost, combat, the power not known) comes back at once as the tool's error, nothing queued for the GM, as
  `attack`'s map refusals are (stage 6).
- **(default)** The agent acts for the GM on visibility (as it already does for the map and the proposals): the powers
  and extended actions it sees are the GM's view (hidden NPCs, hidden TVs), because the NPCs are the GM's.
- **(default)** A ritual is begun by the NPC itself (`activate_power` on a ritual power, `BeginRitualAsync`), the
  caster joining at once; its steps pour the power in.

### 8. Dispositions in play (done)

An NPC's disposition (its side: Hostile, Neutral, Friendly — design/NPC_DISPOSITION.md) can change
in play. The agent proposes a switch with **`set_disposition`** (`npcId`, `disposition`, optional
`reason` for the GM): a proposal the GM approves or rejects like every other NPC action (Rocky's
standing ruling: agents propose, the GM decides), kind `Disposition` in the approval queue, refused
before the queue for a dead NPC or one that already has the disposition. On approval the
disposition is saved through `NpcDispositionService` (the GM's own changes go through the same
service) and the table's log says it, naming "agent, GM approved".

The agent **hears about switches** through `wait_for_npc_turn`'s new need kind **`SideChanged`**:
every NPC's side is reported with the key `side:{npcId}:{disposition}`, and the item is news only
when the NPC changed side since the cursor (an event, not an open decision; an NPC with no side key
in the cursor isn't news). `NpcDispositionNotifier` wakes a waiting call at once when a disposition
changes. `get_table_state`/`get_npc` give the NPC's `Side` ("Party", "None" or "Against party")
besides its `Disposition`.

**Decisions taken (defaults, Rocky to confirm):**

- **(default)** The activity-log line for a change is GM-only when the NPC is hidden from players
  (`ActivityLogVisibility`), else the table's: a visible NPC's disposition icon is already public.
- **(default)** The map colours an NPC token's ring by its disposition (hostile red, neutral grey,
  friendly green; the grey and green are defaults) — design/NPC_DISPOSITION.md "The map".

### 9. The table's log, a voice, and the GM's announcements (done)

The activity log was pub/sub only; the agent now has the table's recent history and a voice, and
the GM's announcements wake it.

- **The log keeps a recent history** (design stage of its own, `GameMechanics/Messaging`): every
  `ActivityLogMessage` carries a `Sequence`, set by `IActivityLogService.Publish` when the line is
  published and increasing across the whole process, and `IActivityLogService.GetRecent(tableId,
  afterSequence, max)` returns the table's most recent lines with a higher sequence, oldest first,
  at most `max`. `InMemoryActivityLogService` keeps the last 200 lines per table in memory
  (thread-safe); a restart loses them, and the doc comment says so. It is the one implementation.
- **`get_table_log`** (read only): `afterSequence` (optional) and `max` (default 30, at most 100);
  each line comes back with `Sequence`, `Time` (the message's timestamp), `Source`, `Category`,
  `Message` and `GmOnly`. The agent works for the GM, so it gets GM-only lines too, flagged: the
  players didn't see those, and an NPC mustn't act on or say what only the GM knows.
- **`say`** (`npcId`, `text` - trimmed, 1 to 500 characters - and optional `toId`, a character at
  the table it speaks to): a **proposal** the GM approves (kind `Speech`, "line of speech"), waited
  for as a task like `set_disposition`; the proposal's summary is `{NPC} says to {Name}: "{text}"`
  or `{NPC} says: "{text}"`. **Not an action**: no AP or FAT, no -1 AS for having acted, and it
  doesn't break concentration. Refused at once when the NPC is dead or passed out (it can't speak)
  or `toId` isn't at the table; on approval the dead/passed-out check runs again with fresh state
  (Failed "Approved, but ..."). On approval one activity line is published: `Source` the NPC's name,
  the new `ActivityCategory.Speech` (italic on every screen: the GM table, the Play page and the
  character modal), `Message` `"{text}"` or `To {Name}: "{text}"`, and `GmOnly =
  ActivityLogVisibility.GmOnly(npc)` - a hidden NPC is heard only by the GM.
- **`Announcement` wake** (`wait_for_npc_turn`): a GM announcement posted since the cursor - an
  activity line marked `IsGmNarration` (what `GmTable.razor`'s `SendAnnouncement` publishes when the
  GM types into the announcement box; not the app's own Announcement lines in the GM's name, such as a
  disposition change, which has its own `SideChanged`, or "X appears!") - is an event, like `SideChanged`: listed only when new. The cursor
  gets a `logseq:{n}` key with the table's highest log sequence at the read (0 when none); an
  announcement item's key is `announce:{sequence}` and its message `The GM announces: "{text}"`. It
  is news only when the cursor holds a `logseq:` key whose number is lower than its sequence (no
  `logseq:` key, as on the first call, means none is news), read from `GetRecent(tableId,
  cursorSeq)`. While waiting, the watcher also subscribes to the table's activity log and wakes only
  on a GM announcement, so the table's other log lines don't churn the agent.

### 10. Sighted out of combat (done)

Out of combat nothing woke the agent when a player character walked into an NPC's view. The watcher
now reports it as the need kind **`Sighted`**: out of combat only, with a battle map up, each NPC at
the table that is alive, not passed out and has a token on the active scene reads what it sees
(`NpcMapQueries.GetSurroundingsAsync`, injected into the watcher; its reach argument stays the
default), and for each seen token with `Kind == "PlayerCharacter"`, a `CharacterId` and
`OnlySensed == false` there is an item with key `sees:{npcId}:{pcId}`, kind `Sighted`, `NpcIds` =
[npcId] and message `{NPC} sees {PC} {meters} m to the {compass}` (meters rounded to whole numbers).

- An **event**: listed only when new (its key not in the cursor). A PC that leaves sight drops its
  key, so seeing it again is news again. With no cursor (the first call) every current sighting is
  new: the agent's starting picture.
- The wait also subscribes to the table's map updates (`IMapUpdateService.Subscribe`) and releases
  its signal on any update while out of combat (the flag follows the last read: in combat the sight
  read is skipped, so map updates there wake nothing). Cost: the whole sight read is skipped in
  combat, with no map, or with no NPC tokens; a failure reading one NPC's surroundings skips that
  NPC, and nothing goes to the table's log.
- The advice in `SKILL.md` is accurate to what the tools allow: a fight is the GM's to start -
  `attack` out of combat is still a proposal the GM approves or rejects (there is no combat-state
  refusal in the attack path), so a `Sighted` need says hail (`say`), hide or flee (`move`,
  `set_posture`) or raise the alarm (`say`), not "attack".

### 11. Follow-ups: named actions, the lair's traps, leaving or finishing an undertaking (done)

Three gaps a table ran into, each filled the way the rest of the agent is filled (a GM-approved
proposal, the same services the screens use, the refusal before the queue):

- **`take_action`** (4b-2): a named action, as a player's Anonymous Action is - the rules of that
  screen, through `CombatService.TakeLongAction` / `CheckAttribute`, kind `Action`.
- **The lair's traps** (stage 6): `get_surroundings`' `Hazards` and `move` stepping round the ones
  that would fire on the NPC (`MapHazards`), with `throughTraps` to walk through anyway. An NPC is
  the GM's and "knows what is hidden"; now it is told where they are.
- **`leave_extended_action` / `complete_extended_action`** (stage 7): an NPC can leave an extended
  action it is in, and - as its leader - complete one. `get_table_state`' `ExtendedActions` carries
  the `LeaderId` so the agent knows whose to complete.

Guidance with them (`SKILL.md`, and the server's `initialize` instructions in `Program.cs`): the
`NpcPhase` need now lists what an NPC may do with its action instead of saying "attack"; a
"Choosing an action" section says who does what (a caster casts, a fighter closes and strikes, the
wounded fall back, spend AP knowing a defense may need some); and "NPCs know their lair" says to
lure PCs over a `PcsOnly` trap and never say where one is unless the NPC would.


### 12. NPC generation: catalogs, the batch proposal, and the agent-controlled flag (done)

The GM asks the agent for a batch ("5 human bandits and one leader"); the agent designs it and
proposes the whole thing at once. The decisions Rocky made:

- **New MCP tools on the existing server** (`Threa/Threa/Mcp/NpcAgentCreationTools.cs`), authorised
  by the existing per-table agent key: no new key type, no LLM inside Threa. `get_npc_catalog`
  (read-only: overview/skills/items/templates) and `create_npcs` (a waiting tool, task-capable like
  `say`).
- **One proposal for the whole batch** (`ProposalKind.CreateNpcs`, `NpcId` 0): the summary is a
  compact multi-line stat block per archetype the GM reads on the GM table page
  (`NpcProposalsPanel.razor` renders it with `white-space: pre-line`). Approve → create + spawn
  hidden; reject → nothing.
- **On approval the server works as the table's GM**: `ThreaPrincipal.ForTableGameMaster` (a
  server-made principal with the GM's own player id and role, made only by GameMechanics after the
  GM approved on their own screen) in its own DI scope (`PowerCastingService`'s pattern). One
  **reusable template per archetype** through `CharacterEdit` (Category `"Generated"` unless the
  agent gives one), and the requested NPCs **spawned from it** with the existing `NpcSpawner`
  (hidden, as it does), each with its own name (a taken name gets the next free number) and, by
  default, a small variation (`Vary`: ±1 on up to two random attributes within the tier's max).
  `WeaponOptions`: instance i gets option i % n, equipped in its main hand in place of the
  template's. `ReuseTemplateId` spawns from an existing template instead (then only Count, Names,
  AgentControlled, Disposition and WeaponOptions are read). A part-way failure stops where it was
  and the result says what was created and what failed - no rollback.
- **Gear: only existing (non-virtual) item templates** from the catalog, added and equipped through
  `ItemManagementService` as the item editor does. **Item templates are never created**; unknown
  items are refused with a clear error naming them (all problems of a batch at once, before the
  proposal).
- **Powers only when the request asks for them**: magic/power skills that exist in the skill
  catalog; no special support beyond that.
- **Tiers** cap the attributes' base values (before species modifiers) and the skill levels:
  Minion 11/3, Regular 13/4, Veteran 14/5, Elite 14/6, Boss 15/8; floors 1 and 0. The guidance
  column lives in `SKILL.md`, not in the code. A generated template's `DifficultyRating` is its
  tier's place (Minion 1 ... Boss 5).
- **The agent-controlled flag**: every NPC (and template) carries `AgentControlled` (true by
  default, so the rows stored before it stay agent-run): the table's NPC agent runs the NPC, or the
  GM does. The GM flips it per NPC on the GM table (an `Agent`/`GM` toggle next to the visibility
  one) and per template in the template editor. A GM-run NPC is not the agent's: every action tool
  that acts for an NPC refuses it (`FetchNpcAsync`'s `forAction`; roll-call and power-offer answers
  refuse too), while reads stay allowed; the turn watcher never wakes the agent for one (its turn,
  attacks on it, roll calls, power offers, Sighted, side changes); `get_table_state` carries the
  flag on each NPC row (false for player characters). The spawner copies it from the template and
  the save-as-template from the NPC.

### 13. What a real agent ran into in a combat test (done)

A real LLM agent (Claude Code, plain tool calls only - no MCP Tasks extension) ran an 8-round
ambush. Five findings, five fixes:

- **Attacks no longer hold the agent's round.** `AttackAsync` (and a power attack's exchange in
  `ActivatePowerAsync`) used to wait after lock-in until the exchange resolved - the defender's
  lock-in or the GM ending the round - so as a plain call the agent's five round-2 attacks ran one
  per round across rounds 2-6, and an archer shot a PC who had died meanwhile. Now, once the GM
  approves and the attack is locked in (paid, confirmed) the tool returns at once with outcome
  `Done`, the exchange's `InteractionId` and a "locked in; it resolves when the target defends or
  the round ends - wait_for_npc_turn reports the result" message. The result arrives later through
  `wait_for_npc_turn` as a new need kind: **`AttackResolved`** carrying the same
  `AgentExchangeResult` the tool used to return (`IsHit`, `SuccessValue`, `FatigueDamage`,
  `VitalityDamage`, `WoundsDealt`, `MapChanges`), or **`AttackCancelled`** when it is called off
  (refunded). Nothing is lost when no tool call waits: the exchange's own resolution applies the
  hit and the attacker's aftermath exactly once (they were already exchange-driven and idempotent),
  and the new `NpcExchangeTracker` (singleton, in memory - `TargetingInteractionManager` keeps
  finished interactions for only 5 minutes, `ExchangePayments` for 12 hours, so the tracker keeps
  its own 12-hour list) remembers which locked-in exchanges to report; `NpcTurnWatcher` subscribes
  to its `Changed` event, turns finished exchanges into needs (key `attackresult:{id:N}` so each
  resolves once) and forgets them when reported. A boolean `waitForResult` argument (default
  `false`) on `attack` and `activate_power` keeps the old behaviour - the call waits for the
  exchange and carries its result in `Exchange` - for clients that run tools as tasks; the tool
  descriptions and `SKILL.md` say so.
- **Wounds: locations and wounds apart.** An exchange result said "4 wounds" while
  `get_table_state` showed `woundCount 1`: both were right but counted different things - the
  exchange counts the wounds the hit dealt (a wound effect on one body location can carry several
  wounds), while the table state counted wound records, one per location. No wounds were lost. The
  agent-facing fields now say which they count: the exchange result's `Wounds` is renamed
  **`WoundsDealt`**, and `get_table_state`/`get_npc`/`observe_character` carry **`WoundedLocations`**
  (locations carrying wounds) and **`TotalWounds`** (the wounds themselves, from each location's
  wound effect).
- **Condition on the table.** `AgentPlayerCharacter` had only Id, Name, Species, WoundCount; the
  agent couldn't tell a dead PC from a wounded one (the archer shot a corpse). It (and
  `observe_character`'s view, and the NPC rows) now carry `IsDead`, `IsPassedOut` and `CanAct`
  (`CharacterEdit.CannotActReasonFor`), the condition anyone at the table could see - never exact
  FAT/VIT or other players' secrets.
- **`reveal`: the agent can bring an NPC out of hiding.** Spawned NPCs are hidden until the GM
  reveals them, so the leader's spoken demand went to the GM only. New GM-approved proposal
  (`ProposalKind.Reveal`, `NpcAgentActions.RevealAsync`): on approval it runs the GM's own reveal
  (`NpcVisibilitySetter` - the token comes back on the players' maps too), authorised by the new
  `NpcRevealRule` (the table's GM/admin, or the table's NPC agent revealing - never hiding - one of
  its own NPCs). Refused at once when the NPC is already visible, dead or gone; on approval the
  state is checked again (the GM may have revealed it while the proposal waited: that is done).
  `say` from a hidden NPC now says so in its result ("heard by the GM only: <npc> is hidden;
  propose reveal first if the players should hear it"). GM proposals panel label: "Reveal".
- **Catalog data.** `data/skills.csv` held a cp1252 apostrophe (0x92) in the reading skill's name -
  an import stored "Reading (don\uFFFDt speak)" (U+FFFD) - and a second "General comp" (id
  `general-comp`, category Other) beside the live one (`General comp`, category Knowledge,
  ActionType 7, DefaultTV 8; a 2026-11-30 cleanup deleted it once and an import brought it back).
  The CSV is now plain ASCII with one `General comp` row carrying the kept definition, and
  **migration 36** repairs stored databases: the name (row and JSON) and, repointing every stored
  reference to `general-comp` first - character skills, item templates' `RelatedSkill`/skill
  bonuses, character items, opposed skills, extended actions (whatever casing) - it removes the
  duplicate. Idempotent; a no-op where neither exists. See `Threa.Dal.SqlLite/MIGRATIONS.md`.

### 14. The table agent: `Threa.NpcAgent` (in progress)

The program that plays a table's NPCs (Rocky, 2026-12-23: a small .NET program here, not on RockBot;
it runs on the GM's PC first; `Threa.NpcAgent/README.md` says how to use it). Its own stages: the
playable agent (done), outages and spending (done), plans (done, section 15), the GM page (done,
section 16), and a container on the cluster if wanted.

- **The model is a setting.** Named models, each `OpenAICompatible` (a local server, Azure Foundry) or
  `Anthropic`, behind `IChatClient`; chosen at the start and changeable between any two decisions.
- **The program waits, the model decides.** `AgentRunner` calls `wait_for_npc_turn` itself; the model
  isn't offered it. News that needs no decision (an attack resolved, combat started) is kept for the
  next decision instead of asking the model (`Inbox`).
- **Each decision is a new conversation**: the prompt and `SKILL.md` (embedded from the server's copy),
  the GM's instructions, the model's notes from last time, what happened, `get_table_state`, and the
  sheet and surroundings of the NPCs concerned. Nothing piles up over a long fight, and a model that
  takes over needs no history.
- **`end_turn`** is the agent's own tool: it ends the decision and leaves the notes. Called along with
  the last actions it saves asking the model once more; if one of those was refused, the model sees
  why first.
- **A proposal doesn't hold the agent.** Calls are plain calls, not tasks. One that isn't answered
  within 2 seconds goes on in the background (`ProposalDesk`); its outcome goes into the next decision,
  and a rejection or a failure calls for one. So does any outcome of what the GM
  asked for, since the next step may have waited for it.
- **Calls in one answer** run side by side for different NPCs and in order for one NPC (move, then
  attack). Calls from an answer that was cut off never run.
- **A model that fails is replaced by its fallback** (`ModelLine`; the local model falls back to Azure
  Foundry), which is told what the first had already done. The failed one is asked a small question now
  and then and takes over again once it answers, so a hanging server holds up the table only once.
- **NPCs that follow a plan** (section 15) are played before the model is asked (`PlanPlay`): the agent calls
  `follow_plan` for each, and the model decides only for the others and for those whose plan leaves the
  turn to it. A new instruction from the GM goes to the model first.
- **When no model decides, the NPCs play safe** (`SafePlay`): a passive defense, no buy-back, called rolls
  without a boost. Everything else waits. What is over by the time a model is back is dropped, and the
  model is told what was done for it. What the models refuse three times is let go.
- **Spending** (`SpendMeter`) is counted from the prices in the settings. At the limit, models with a
  price are no longer asked. Each run has a log file with every decision and its cost.
- **Threa lost** (or 90 seconds without a sign of life from it): the wait starts over without its cursor.
  A refused key ends the run.

### 15. NPC plans (done)

Rocky, 2026-12-23: NPCs should be able to take several steps, with choices in between, without the model
deciding (and the GM approving) each. An agent proposes a **plan** for one or more NPCs; the GM approves it once.

- **Structured, not a script.** A plan is an ordered list of rules, each with conditions and one action
  (`NpcPlanRule`); the first that holds and can be done is what the NPC does. The set of actions is small, and
  a script would need a sandbox, since what players say reaches the model that would write it.
- **Threa works the rules out, not the agent** (`NpcPlans.FollowAsync`, tool `follow_plan`). So "approved" means
  exactly what the GM read: `NpcAgentActions.Submit` counts a proposal as approved only while a plan is being
  followed (`UnderPlanAsync`), for an NPC that still follows it. The same action called by the agent itself goes
  to the GM as always. All the actions' own checks still apply.
- **The GM reads what the server wrote** (`NpcPlan.Describe`), from the rules themselves. The agent's own words
  in it (the goal, spoken lines) are kept to one line each, so they can't pass for a rule.
- **What it can't do**: cast powers, buy time, use skills or items, answer called rolls. The agent decides those.
- **The agent is asked again** when no rule can be followed, when a rule says so (`AskAgent`), and when the plan
  ends: its rounds are over, combat ends, the GM stops it on the table page (**NPC Plans in Play**), or for an NPC
  that changed sides. An NPC that can't pay for any action just holds.
- **Approved for what the GM saw**: an NPC named as a target is left alone once it changes sides, and a plan approved
  after the combat it was proposed in has ended doesn't start.
- **Once a phase**: `follow_plan` can be called again after a lost connection without acting twice.
- **In memory** (`NpcPlanBook`), as the proposals are: a server restart ends the plans, and the agent decides again.
- Judgment calls ("is this threat credible?") would suit a small decision model as a further condition; not built.

### 16. The agent on the GM page (done)

The GM table page has an **NPC Agent** panel while the table has an agent key: is the agent there, what it says
of itself, and a private line to it.

- **Connected** means that one of its tool calls runs now (it nearly always waits in `wait_for_npc_turn`) or ended
  less than a minute ago (`NpcAgentDesk.Enter`, from a call-tool filter). A task runs on without its agent, so for
  an agent that uses tasks its requests count instead.
- **Status is the agent's own word** (tool `report_status`): its model, what it is doing, a message, its cost.
  `Threa.NpcAgent` reports by itself (`StatusReporter`), and its model isn't offered the tool; what the model
  says when it ends its turn is the message.
- **An instruction is a need** of `wait_for_npc_turn` (`Instruction`, the GM's own words): it wakes the wait, the
  cursor keeps it from coming twice, and it is open until the agent names it in `report_status`. An agent that
  connects later still gets it. The page shows it as waiting, read (a cursor that holds it came back) or done.
- **Private**: it never goes to the table's log, and only the GM page can give one. Announcements, names and
  what players say stay part of the game and are no instructions.
- **The page shows what holds.** `Threa.NpcAgent` drops an instruction the GM removed the next time its wait returns.
- **In memory**, as proposals and plans are: a server restart forgets the instructions, for the agent too. The
  agent reports itself again.
