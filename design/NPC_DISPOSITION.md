# NPC Dispositions

**Status: built.** An NPC's disposition is its **side** in the fight, and it can change in play: the
GM turns an NPC at their table, or an NPC agent proposes the turn and the GM approves it. The
sides were already read by the battle map (design/BATTLE_MAP.md "Leaving Melee Range") and the
GM dashboard's grouping; this is what makes them movable.

## The three dispositions

`Threa.Dal/Dto/NpcDisposition.cs` — `Hostile`, `Neutral`, `Friendly`. What they mean at the table:

- **Hostile** — against the party. The default for spawned enemies: PCs and Friendly NPCs are on
  one side, Hostile NPCs on the other (`SceneCommands.Opposed`: PCs + Friendly NPCs vs Hostile
  NPCs; a neutral NPC is nobody's).
- **Neutral** — on nobody's side. Fights no one unless attacked; then it defends, flees, or — if
  provoked — proposes a switch to Hostile (the agent's `set_disposition`).
- **Friendly** — on the party's side: it helps and protects the player characters, fights Hostile
  NPCs, and never attacks a PC unless the GM says so.

Nothing **enforces** the sides: nothing stops a PC or an NPC attacking a Friendly or Neutral NPC —
it's the GM's table, and a betrayal mid-fight is a story beat, not a rules refusal. The map's
leave-reach rule reads the sides (an opponent is the other side's character token), and the GM
dashboard groups the NPCs by their disposition.

## Where it's stored

`Character.DefaultDisposition` (the DTO) / `CharacterEdit.DefaultDisposition`. For a **spawned NPC
that field IS its current disposition**; on an NPC template it's the default for spawning
(`NpcSpawner` copies it). No separate field, no schema change: the GM dashboard
(`TableCharacterInfo.Disposition`), the NPC agent view (`AgentNpcSummary.Disposition` and its
`Side`: "Party", "None" or "Against party"), the map's token info (`SceneView`'s `Disposition`,
read live from the character JSON) and the watcher all read it.

## Changing it in play

- **The GM**: the character modal's disposition select (next to Hide/Reveal, GM only, NPCs only)
  runs the `NpcDispositionSetter` command (the table GM only, like the other GM character commands;
  the character must be at the table). The service publishes a `CharacterUpdateMessage`
  ("Now {disposition}") and a map characters-changed update, so the GM dashboard's groups, the icons
  and the map follow, whether the GM or an approved agent proposal made the change.
- **The NPC agent** (`set_disposition`): a **proposal the GM approves or rejects** — Rocky's standing
  ruling: agents propose, the GM decides; no editing. The proposal's summary says the turn and the
  agent's reason ("{Name} turns Friendly: {reason}"); on approval the disposition is set through the
  same service (checked again with fresh state: a dead or already-turned NPC fails it), and the log
  line names "agent, GM approved". Refused before the queue: a dead NPC, one that already has the
  disposition, or one not at the table.
- Both go through one operation, `NpcDispositionService.SetAsync(tableId, characterId, disposition,
  byWhom)` (`GameMechanics/GamePlay/`): it refuses a non-NPC or a character not at the table, is a
  no-op (reported unchanged) when the disposition is already that value, saves, writes the log line
  and wakes the watcher (`NpcDispositionNotifier`).

## The activity log

The change is logged as **"{Name} is now {Hostile|Neutral|Friendly}"** (plus " ({byWhom})" when
there's a by-whom, e.g. the agent's approval). **(default — Rocky to confirm)** the entry is
**GM-only when the NPC is hidden from players** (`ActivityLogVisibility.HiddenFromPlayers`, the
same rule as the other hidden-NPC lines), otherwise table-wide: players can already see a visible
NPC's disposition icon, so the line reveals nothing new.

## Hearing about a switch (the agent)

`NpcTurnWatcher` reports every NPC's side as a `SideChanged` need (key `side:{npcId}:{disposition}`,
message "{Name} is now {Disposition}: {meaning}" — "on the party's side", "on nobody's side",
"against the party"). Like `CombatOn`/`CombatOff` it's an **event, not an open decision**: it counts
as news only when the NPC changed side since the cursor (the cursor holds `side:{npcId}:*` with the
old value); an NPC with no side key in the cursor — the first call, a newly spawned NPC, an old
cursor — is not news. The service's change also wakes a waiting `wait_for_npc_turn` at once
(`NpcDispositionNotifier.Changed`, subscribed alongside the round timeline). The agent re-reads the
table and plays the NPC's new side.

## The map

An NPC token's ring is coloured by its disposition (`SceneView`'s `Disposition`, passed to the
canvas as `disposition`; `threa-map.js`'s `npcColor`). The defaults are the Okabe-Ito
colour-blind-safe palette (red vs green is the classic problem for red-green colour blindness, the
most common kind): **Hostile vermilion** (`COLORS.npc` `0xd55e00`, replacing the old red),
**(default — Rocky to confirm)** Neutral grey (`npcNeutral` `0xb8b8b8`) and
**Friendly bluish green** (`npcFriendly` `0x009e73`). A disposition change redraws the ring.

**The ring's style says the disposition too, a cue that isn't colour** (design/BATTLE_MAP.md
points here): **Hostile a solid ring** (as always), **Neutral a dotted ring** (24 short
dashes, unlike the 12 long dashes of a last-seen marker) and **Friendly a double ring** (the ring
plus a thinner second ring inside it, at least 3 px apart). PCs, objects and the viewer's own tokens keep their plain solid ring. Last-seen
ghost markers are always dashed; only their colour follows the disposition.

The GM map panel's NPC badge is red for Hostile, green for Friendly and **(default — Rocky to
confirm)** light blue for Neutral, since grey already marks a hidden token there, and now carries a
small icon before the name by disposition — the same ones the GM dashboard cards use
(`NpcStatusCard.razor`): angry face, circle, heart — so the side reads without colour there too. (The skull icons used before don't exist in the Bootstrap Icons version the app loads, 1.11.3, so hostile showed no icon anywhere; now `bi-emoji-angry` everywhere.)

### Per-player colours

Each player picks their own colours for their own view (the profile page's "Map colours" section:
a colour picker per role — player character, my tokens, hostile, neutral, friendly — a "Default"
button per row and "Reset all"). They are stored on the player (`Player.MapColors`, the JSON row:
`PlayerMapColors`, five nullable `#rrggbb` strings, null = the default; `PlayerEdit`'s
`MapColorPc`/`MapColorMine`/`MapColorHostile`/`MapColorNeutral`/`MapColorFriendly`, empty string =
null, each validated empty or `#rrggbb`). No schema change. The map canvas takes them in its
`create` options (`colors`) and overrides its defaults with them (`ThreaMap.colors`; an invalid hex
is ignored), so they change **only what that player sees** — nobody else's tokens move for them.
The GM is a player too: the GM's own settings apply on the GM table's map. A change on the profile
page applies the **next time the map opens**. The defaults shown in the UI are
`PlayerMapColors.Defaults`, the one C# source of truth; the canvas defaults (`COLORS` in
`threa-map.js`) are the same hex values. The map reads them through `PlayerMapColorsInfo`
(a read-only object fetched by the caller's own player id).

## What is NOT enforced

- Nothing stops anyone attacking a Friendly or Neutral NPC (or a Friendly NPC attacking a PC):
  the sides are a reading of the story, and the GM's table decides what happens when they're crossed.
- The leave-reach rule (design/BATTLE_MAP.md "Built (stage 17)") uses the sides only for **who is
  an opponent** when a token leaves a melee reach; it doesn't gate attacks.
- A template's `DefaultDisposition` is the spawning default only; changing a spawned NPC's doesn't
  touch its template, and spawning again still uses the template's.
