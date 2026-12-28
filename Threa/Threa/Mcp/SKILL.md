# Threa NPC Agent — Skill Document

## Overview

Threa is a tabletop RPG assistant. Your agent key belongs to **one game table**, and you run that
table's NPCs for its game master (GM). You can read the table freely, but **everything an NPC does
is a proposal the GM approves or rejects** on their screen. Nothing happens until they approve, and
they can't edit a proposal, only approve or reject it. Exceptions, on the battle map: **`move`,
`turn`, `set_posture` and `set_door` happen at once** (the GM sees them on the map and is told of each move).

> **Source of truth:** this document lives in the Threa repo at `Threa/Threa/Mcp/SKILL.md`. It is
> written for an agent that runs a table's NPCs. Threa's own (`Threa.NpcAgent`) has it built in; give
> it to any other as its guide or skill, and update that copy after editing it here. The
> server's `initialize` instructions are a short version of it.

## Conventions (read these first)

- **Every tool is scoped to your key's table.** No tool takes a table id. Character ids come from
  `get_table_state`; NPC tools only accept your table's NPCs.
- **Call the waiting tools as tasks.** `wait_for_npc_turn`, `attack`, `defend`, `set_stance`, `set_disposition`,
  `reveal`, `say`, `use_skill`, `take_action`, `treat`, `rest`, `reload`, `unload`, `equip`, `unequip`, `toggle_effect`, `use_item`, `activate_power`, `counter_power`, `recover_pool`, `join_extended_action`, `take_step`, `leave_extended_action`, `complete_extended_action`, `buy_back_time`, `act_in_next_phase` and `create_npcs` can take minutes (the GM has to decide, a player has to defend). As
  tasks they stay `working` until done; as plain calls they hold the request open just as long - except
  `attack` and `activate_power`, which return at lock-in even as plain calls (the exchange's result
  comes through `wait_for_npc_turn`; `waitForResult: true` makes them wait for it, the old behaviour).
- **Phases are named around the primary phase P:** `"P-2"`, `"P-1"`, `"P"`, `"P+1"`.
- **Costs:** an attack, a power cast, a step in an extended action or an active defense costs **1 AP + 1 FAT**, or **2 AP** (`payWith: "2AP"`),
  plus any boosts (each AP or FAT boost is +1). A power cast also pays its mana, X, pump, generic points and Drive. Buying time costs the same per phase. Every action
  after a character's first in a round takes −1 AS. Check an NPC's AP and FAT in
  `get_table_state` before proposing; a proposal it can't pay for is refused at once.
- **Errors are tool errors** with a message that says why (wrong phase, can't pay, no such
  weapon). Read it, fix the call or drop the idea; don't retry the same call unchanged.
- **Action results** have `Outcome`: `Done`, `Rejected` (the GM said no), `Withdrawn` (nobody
  decided within an hour, or you cancelled), `Failed` (approved, but the table moved on and it
  can't happen now) or `Cancelled` (the exchange was called off). An exchange also returns the
  hit, AV, TV, SV, location and damage - for `attack` and a power attack that is no longer by the
  call (it returns at lock-in with the exchange's `InteractionId`): `wait_for_npc_turn` reports it
  once as `AttackResolved` (the exchange in the need's `Exchange`) or `AttackCancelled`.
  `move`, `turn`, `set_posture` and `set_door` are `Done` at once (or a tool error).

## Tools

| Tool | Use it to |
|------|-----------|
| `get_table_state` | The table: combat, round, game time, every NPC (FAT/VIT, AP, `WoundedLocations` (body locations carrying wounds) and `TotalWounds` (the wounds themselves, several of which can sit on one location), `IsDead`, `IsPassedOut`, effects, disposition and its `Side`: `Party`, `None` or `Against party`), the player characters in brief - `WoundedLocations`, `TotalWounds`, and their condition `IsDead`, `IsPassedOut` and `CanAct` (what anyone at the table could see: dead, passed out or unable to act; never their exact FAT/VIT) - attacks waiting on NPCs, and in combat the round timeline (stage, current/next phase, who acts when). `ExtendedActions`: the extended actions running at the table (id, name, kind, participants, the step TV now, the risk track with how much a failed step adds, `LeaderId` - whose to complete - and whose step the GM has called for): `take_step` works them, `join_extended_action` joins them, `leave_extended_action` leaves one and `complete_extended_action` finishes one its NPC leads. |
| `get_npc` | One NPC's full sheet: attributes, skills with AS, equipped items, active effects, combat stance, `LastConcentrationCheck` (the roll made when its last pre-use concentration completed), `Size` (its species' size: Tiny, Small, Medium, Large, Huge), `Powers` (the powers it knows: `Name`, `Schools` (the schools whose mana its costs draw on, their ids), `Cost` in words, `TV` (null: no roll; `Check` says it in words), `Speed` - instant, sorcery or ritual -, `TakesRounds` (how long it takes), `Delivery` and `Reach`, what it does (`Effect`, `Damage`, `Healing`, `DispelTags`), `Ritual` (begun as an extended action, not cast), and `NotCastable`: why it can't be cast now; `activate_power` casts them), `ItemPools` (the pools its items hold: a battery, charges, a light's fuel; `Recharge`/`RechargeSource`: how it recharges and from which outside source), `Counters` (the powers it can counter now: what they are, who cast them and on whom; `counter_power`) and `Sources` (the outside sources it can draw on: name, limit left, cut off, `Recharge`: how the table's state recharges it, `DrawnBy`: what of the NPC's draws on it). `Aliases`, `Notes` and `TemplateNotes`: the GM's notes - the NPC's aliases, the GM's session notes, and the GM's tactics and spawn conditions (for an NPC spawned from a template, the source template's): play the NPC from them, follow the `TemplateNotes`' tactics, never say them aloud. |
| `observe_character` | What your NPCs can see of a player character: appearance, visible wounds (`WoundedLocations`, `TotalWounds`), the condition anyone at the table could see (`IsDead`, `IsPassedOut`, `CanAct`), worn and held gear. Never their sheet. |
| `get_pending_attacks` | Attacks on your NPCs that haven't resolved, with interaction ids for `defend`, and the cover the map suggests for the NPC (`SuggestedCover`, `defend`'s default; `CoverNote` names who is in the line of fire when that is why). These are the facts as the attack was set up: they are taken again when it resolves. `Reactions`: the instants the NPC can cast as the defense now (`defend` with `defense: "Power"` and `power`). |
| `get_proposals` | Your proposals still waiting for the GM. |
| `get_table_log` | The table's recent activity log lines, oldest first: what the GM and the system posted (announcements, time, combat), what characters did (attacks, skills, powers) and what NPCs said (`Speech`). Each line: `Sequence` (pass the highest back as `afterSequence` for the lines since), `Time`, `Source`, `Category`, `Message` and `GmOnly`. **You work for the GM, so you get the GM-only lines too, flagged**: the players didn't see those, and an NPC mustn't act on or say what only the GM knows. Only the lines the table keeps are there (the most recent ones; a server restart loses them). `wait_for_npc_turn` wakes you on a GM announcement (`Announcement`); this is the rest. |
| `wait_for_npc_turn` | **Waits until an NPC has something to decide**, and says what. The heart of the loop below. Out of combat it is woken by `Sighted`, `Announcement`, `RollCall`, `PowerOffer` and `SideChanged` too - events, listed only when they're new. An attack your own NPC made (which `attack`/`activate_power` returned at lock-in instead of waiting for) is reported here once it resolves: `AttackResolved` carrying the exchange (hit or miss, SV, damage, wounds, map changes) or `AttackCancelled` (called off, refunded). |
| `get_surroundings` | With a battle map up: what one NPC sees **from its own eyes** (walls, closed doors and darkness hide things): each token it sees (character id, PC/NPC/object, position in squares, meters edge to edge, range value, bearing clockwise from north = up, the cover it has from the NPC (`InTheWay`: who stands in the line of fire to it, "Bram in the way", ½ cover; never someone prone), in melee reach, moving, down, `OnlySensed`: not seen, only sensed within 1.5 m in the dark; its own senses count: darkvision, thermal sight, seeing invisible; invisible characters and anything in or behind magical darkness aren't listed unless a sense sees them; sight has no fixed range, but fog, rain or a blizzard (the scene's visibility) limits it: brightly lit things to the visibility, dimly lit ones to about 0.6 of it; far sight from its effects, binoculars or a spyglass raised or a far-sight spell, sees farther through it in its cone, the way the NPC faces), `Lights` it sees burning (a light is seen farther than what it lights: a torch in the fog or the dark may be someone it doesn't see), `LastSeen` markers for tokens it lost sight of (where it last saw them and how long ago, **not** where they are now), the doors it sees, **`Hazards`**: the traps on the map it knows of (an NPC is the GM's and knows what is hidden) - each region with a trigger that fires on its own, nearest first, at most 20: `Id`, `Name`, its middle in squares, `Meters` to its nearest point from the NPC's token (0 when it stands in it), `Bearing`/`Compass`, `Inside`, `FiresOn` (`Anyone`, `PcsOnly` or `NpcsOnly`: whose tokens it fires on), `HurtsNpcs` (it fires on an NPC, so `move` steps round it) and the GM's `Notes`; a region a power drew on a place counts too, its own position and `Facing` (degrees clockwise from north, with `FacingCompass`; each character it sees has its `Facing` too), its own `Posture` and each character's (`Standing`, `Crouching` or `Prone`: crouching or prone is +2 TV against a ranged attack on it) and in combat its movement left this round (`Prone: true`: it crawls, 1 m, no sprint offered). **Light**: each token's `Light` (the light the NPC sees it in: `Bright`; `Dim`: ranged attacks +1 TV, noticing −2 AS; `Unseen`: only sensed, melee +2 TV, ranged fires blind +4 TV, noticing −4 AS) and `NoticingModifier` (the AS for noticing it by sight at its distance: −1 per doubling past 25 m, halved if it moved this round, divided by a far sight's magnification in its cone); `LightHere` (the light where the NPC stands: its stealth) and `SeesInHere` (the light it sees in there: close work, reading). **Size**: each token's `SizeMeters` (its footprint: a character's species' size, Tiny 0.5 m to Huge 3 m, unless the GM sized the token; distances and reach are edge to edge) and a character's `Size` (its species': against a ranged attack Tiny +2, Small +1, Large −1, Huge −2 TV, filled in on the defense), and the NPC's own. `OnMap: false` when there's no map or no token for it: play without positions. |
| `move` | Move an NPC on the battle map **at once** (not a proposal; the GM sees it on the map and is told): `toward` a character (into melee reach if it sees it, else to where it last saw it) or to `x`,`y` (squares), at most `distance` m. The server finds the way round walls and ground that can't be crossed (a chasm, lava; over a bridge if there is one, and with no way across the move is refused saying so); it never paths through a closed door: open it with `set_door` first. In combat 4 m a round are free; a move that needs more takes and pays a sprint action (1 AP + 1 FAT, or 2 AP: 9 m this round) unless `sprint: "none"`; `sprint: "fullround"` allows a full-round sprint (25 m, no other action). Past that it stops short. Out of combat moving is free. Something on the map (a trap, say) can stop it on the way: the result then says "stopped at (x, y)". **It steps round the traps that would fire on it** (`get_surroundings`' `Hazards` with `HurtsNpcs`; never round one it stands in or one the goal is in), and a way that only goes through one refuses the move saying which: `throughTraps: true` walks through them anyway. One that fires only on PCs (`PcsOnly`) is the NPCs' side's trap, safe for them, and is walked over. The result says where it ended, how far it moved, what it paid and how much movement is left this round. Refused (a tool error) while the GM has locked tokens, with no movement left, or in combat when the NPC can't act. Moving doesn't turn the NPC: give `facing` (degrees or a compass point) to face a way once it has moved. A **prone** NPC crawls: 1 m a round and no sprint, until it stands up (`set_posture`). |
| `turn` | Turn an NPC's token to face a way: `facing` (degrees clockwise from north, or `N`, `NE`, `E`...) or `toward` a character (one it sees, or where it last saw one). **Not a proposal**: turning is free (no action, never metered) and does nothing in the rules, it only aims the lights the NPC carries and its far sight (binoculars, a spyglass: in fog it sees farther the way it looks), so it happens at once. Refused while the GM has locked tokens. |
| `set_posture` | How an NPC stands on the battle map: `posture` `Standing`, `Crouching` or `Prone`. **Not a proposal**: done at once (in combat the table's log says it). Dropping to a crouch or prone is free, and so is rising from a crouch; **standing up from prone** (to standing or a crouch) is an **action in combat** (1 AP + 1 FAT, or 2 AP with `payWith: "2AP"`; it ends concentration and parry mode; refused when it can't pay, as while a full-round action holds its AP), free out of combat. Crouching or prone: +2 TV against ranged attacks on it (filled in on its defense; `defend`'s `prone`/`crouching` default to it). Prone: it crawls, 1 m a round, no sprint; what it moved still counts once it stands. Refused while the GM has locked tokens. |
| `set_door` | Open or close a door on the battle map **at once** (not a proposal, as `move` is): `state` `"Open"` or `"Closed"` (any case; `"Locked"` is refused - only the GM locks or unlocks doors), optional `door` (a door `Id` from `get_surroundings`' `Doors`; left out, the nearest door the NPC can reach - none in reach is refused). The door must be one the NPC sees (a **secret** door counts: NPCs are the GM's and know what is hidden), its token must reach it (within 1.5 m of its edge, nothing in between), and it must not be locked. Free, as it is for players: no AP, not an action; the table's log says it (a hidden NPC's door use is the GM's to see). Refused while the GM has locked tokens, or in combat when the NPC can't act. A door already in that state: the result says so. |
| `attack` | Propose an attack by an NPC on a character: weapon (name from `get_npc`, or `Punch`/`Kick`), cost, boosts, called shot, moving, range and fire mode for ranged weapons. With a map up, a target out of melee reach, out of range or without line of sight is refused before the GM sees it. Nothing refuses an attack on a character who is dead or down (`get_table_state`'s `IsDead`/`IsPassedOut`/`CanAct`): normally move on to a target still fighting, and go on hitting a downed one only as a deliberate choice that fits the NPC. The attack that kills deals its wounds as hits do - no overflow wounds come of the damage that kills (GAME_RULES_SPECIFICATION.md "Death and the chronicle"). Light: a ranged attack on a target in dim light is at +1 TV, one the NPC only senses in the dark at +2 TV melee and +4 TV ranged (the defender's side starts there). A target it doesn't see at all can't be named: **fire blind** at a spot with `atX`,`atY` (squares; where it last saw it, from `LastSeen`): whoever is there is attacked at +4 TV ranged (+2 melee, the spot in reach); if nobody is, the attack is still made (paid, rounds used) and misses, and the GM is told. The map is read again when the exchange resolves: if either token moved meanwhile, a ranged attack counts that side as moving (-2 AV / +2 TV) and the range and cover follow where they are (only what the map filled in; a value you named stays yours); a target now out of reach, beyond Extreme or out of sight calls it off and refunds it. The result's `MapChanges` lists what changed. **The call does not hold your round for the exchange** (a real agent's five attacks ran one per round across five rounds): once the GM approves and the attack is locked in (paid, confirmed) it returns at once with outcome `Done`, the exchange's `InteractionId` and a "locked in" message; the result arrives through `wait_for_npc_turn` once it resolves - `AttackResolved` carrying the exchange (`IsHit`, `SuccessValue`, `FatigueDamage`, `VitalityDamage`, `WoundsDealt`, `MapChanges`), or `AttackCancelled` when it is called off (refunded). `waitForResult: true` keeps the old behaviour - the call waits for the exchange and carries its result (`Exchange`) - for clients that run tools as tasks. |
| `defend` | Propose an NPC's defense against an attack: `Passive` (free), `Dodge`, `Parry` (melee only, needs a melee weapon in hand) or `ShieldBlock` (needs a shield); cost, boosts, cover, prone/crouching/moving against ranged attacks, `light` (the light's TV modifier; default the map's: +1 dim ranged, +2 unseen melee, +4 fired blind), and `size` against ranged attacks, a size's name (a number is refused; default its species': Tiny +2, Small +1, Large -1, Huge -2 TV). Leave the defense out and the NPC's stance picks it. Against an attacker the NPC can't see, only `Passive`. Cover, moving, prone/crouching and light left at the map's suggestion follow where the tokens are (and how the NPC's token lies) when it resolves (`MapChanges` in the result). The NPC may also cast an instant as the defense (`defense: "Power"` with `power`, the instant from `get_pending_attacks`' `Reactions`): it's paid as its cast at lock-in, never refunded, once the attacker has locked in; its boosts are the cast's (`apBoost`/`fatBoost`, +1 AS each), and its {M} school is `anySchool`. |
| `use_skill` | Propose a skill check (a skill from `get_npc`) or an attribute check (`STR`, `DEX`, `END`, `INT`, `ITT`, `WIL`, `PHY`, `SOC`) against a TV (8 = standard): sneaking, climbing, noticing, persuading. An action; the roll comes back in `Check` and is logged. A skill that needs concentration first starts it instead (paid now) and is rolled when it completes: `get_npc`'s `LastConcentrationCheck` has that roll. With a map up, light changes the AS by the skill's sight setting (the GM sees it in the proposal): noticing −2 dim, −4 dark (`noticeId`: on that character, with its `NoticingModifier`), close work −1 dim, −4 dark (reading refused in the dark), stealth +1 dim, +2 dark, −2 while carrying a lit light. |
| `take_action` | Propose a **named action** by an NPC, as a player's "Anonymous Action" does: `name` ("Bar the door", "Light the torch"; 1-80 characters), `rounds` (0 = one action, the default; 1 = a full round; 2 or more = N rounds), an optional `attribute` (`STR`, `DEX`, `END`, `INT`, `ITT`, `WIL`, `PHY`, `SOC`) with `targetValue` (8 = standard), `payWith`, `apBoost`/`fatBoost` (a boost needs the attribute). One action needs an attribute to roll; a long action rolls nothing unless it names one, and is then rolled when its last round ends (`get_npc`'s `LastConcentrationCheck` has that roll). It is an action (1 AP + 1 FAT, or 2 AP) and **ends the NPC's concentration**, as the screen warns; a full round is its only action that round. Prefer `use_skill` when a skill fits (it uses the skill's AS and its concentration rules) and `say` for talking. |
| `treat` | Propose medical treatment by an NPC with its medical skill (First-Aid, Nursing, Doctor...): on itself (the default), or on another character at the table (`targetId`). An action, vs TV 8; the SV gives the healing. A success starts the NPC's treatment concentration, and the patient is healed when it completes. Treatment takes many rounds (First aid 10, a doctor 40): it's mostly for after a fight. |
| `rest` | Propose that an NPC rests instead of acting this round: `ap` AP (1 up to what it has), each recovering 1 FAT at the end of the round. Only before it has acted or spent AP this round. A rest (like a full-round sprint) is a **full-round action**: the NPC can't act again this round, and an active defense spoils it (no FAT recovered; a full-round sprint stops moving). A passive defense makes the usual concentration check (Focus vs the attacker's AV): failing it spoils the action too. |
| `get_ammo` | An NPC's ranged weapons (loaded / capacity) and the magazines and loose rounds it carries that fit each, with what a reload from each loads and how long it takes. `LoadedRounds` says which kind of round is loaded, next one first, and a magazine's `Contents` the same for what it holds. |
| `reload` | Propose reloading a ranged weapon: in combat an action - a magazine loads at once; more than one loose round takes concentration (3 rounds per game round). Out of combat it's **free** (no AP, no FAT). Leave `ammo` out for the fullest magazine that fits. |
| `unload` | Propose taking rounds out of a ranged weapon: in combat an action (all of them unless `rounds`): one round at once, more take concentration. Out of combat it's **free** (no AP, no FAT). |
| `get_inventory` | Everything an NPC carries, with item ids: what's equipped where, the slots each item goes in (`Fits`), what it's inside, curses, what changing it takes in combat (`InCombat`: `Action` or `NotInCombat`), its `Toggles` (each with `NotNow`: why switching it on would be refused now) and whether it's `Usable`, its `Pools` (a battery, charges, a light's fuel: what an item power's costs draw on; each with `Recharge`/`RechargeSource`: how it recharges and from which outside source), `PowerCost` (what the item's power-setting effects cost, in words; `toggle_effect` and `use_item` pay them) and `UseNotNow` (why `use_item` would be refused now). |
| `equip` | Propose equipping an item (`item`: id or name from `get_inventory`; `slot` when it may go in several, e.g. `OffHand`), replacing what's there; a skill chip goes into the NPC's Skillwire. Free out of combat; in combat drawing or swapping what's in hand, jewelry and chips is an action, and armor, clothing, implants and other worn gear can't be changed. |
| `unequip` | Propose stowing or taking off an equipped item (a chip comes out of its Skillwire). Same costs as `equip`; a cursed item stays on. |
| `toggle_effect` | Propose turning a toggleable effect of an equipped item on or off (`on: true/false`; `effect` when the item has several): wired reflexes, a ring's power, a visor's thermal mode, a torch or lantern in hand (its light lights the map around the NPC, a cone points where it faces, and it burns fuel while lit; others see the NPC by it). It costs the effect's AP (often free) and isn't an action. `get_inventory` lists each item's `Toggles`. |
| `use_item` | Propose using an item (a potion, a stim; `Usable` in `get_inventory`): an action that ends concentration; its On Use effects apply for their duration, and a consumable is used up. |
| `activate_power` | Propose that an NPC casts a power (`power`: skill id or name from `get_npc`' `Powers`): `targetId` (or the NPC itself), an area's or a place's aim (`areaX`/`areaY`, or `areaAtCharacterId`), a chain's targets in order (`targets`, comma-separated ids), `payWith`, `boost`, generic payment (`genericPay`: "AP", "AP+FAT" or "mana", with `genericPool`), the one school's {M} (`anySchool`), X and the pump (`x`, `xPool`, `pump`, `pumpPool`: a pool kind or a school's name, FAT when left out), Drive (`driveVitality`, `maxDrives`), `skipGestures`/`skipVocals`/`skipComponents` and `fasterSteps`. A ritual power is begun as an extended action instead (its pre-checks - suppression, who it's begun for - come back at once too). A power attack's exchange is reported as `attack`'s is: the call returns at lock-in (paid, confirmed) and `wait_for_npc_turn` carries the result (`AttackResolved`/`AttackCancelled`; `waitForResult: true` waits for it, the old behaviour); an offer to a target returns once made (the target answers it later: a `PowerOffer` need, `answer_power_offer`). The refusals (pools, the action's cost, suppression, the power not known) come back at once, before the GM sees anything. |
| `counter_power` | Propose that an NPC counters someone else's waiting power with an instant: `kind` ("Offer" or "Attack") and `counteredId` from `get_npc`' `Counters`, `skill` the instant (from its `Powers`). Paid and rolled whatever the roll, its total at least the countered cast's stopping it. A reaction takes no X, pump, Drive or faster steps. |
| `recover_pool` | Propose that an NPC gathers mana for a school (`pool`: its kind "mana:fire", from `get_npc`' `PowerPools`, or a school's name or id, case-insensitive). Out of combat only (refused in combat at once): the school's mana skill is rolled once against its TV, and the mana comes in over minutes of concentration, 1 FAT each; an action, an active defense or an attack breaks it (what came in stays). |
| `join_extended_action` | Propose that an NPC joins a running extended action (`actionId` from `get_table_state`' `ExtendedActions`): joining ends its other concentration and puts on the action's sustained concentration. |
| `take_step` | Propose that an NPC takes a step in a running extended action it participates in (`actionId`, `skill`, `payWith`, `boost`, `skipComponents`, and for a ritual the power poured in: `power`, `powerPool`, `anySchool`): the step's AS + boost + the multiple-action penalty + 4dF+ against the step TV now, its SV adding to the running AV. An action that doesn't end the NPC's concentration on the action. |
| `leave_extended_action` | Propose that an NPC leaves a running extended action it takes part in (`actionId`): its concentration on the action comes off with no penalty and it stops contributing. On a ruin-on-break action (a ritual's, by default) leaving before it ends **ruins it**, and the proposal says so for the GM to weigh. |
| `complete_extended_action` | Propose that an NPC **completes** a running extended action it leads (`actionId`; `get_table_state`' `ExtendedActions` gives its `LeaderId`): only the leader may (the GM can too, by hand). A ritual begun from a power delivers its outcome as the cast's; any other undertaking just reports. |
| `set_stance` | Propose an NPC's combat stance: `ParryMode` (an action, 1 AP + 1 FAT or 2 AP; then its parries against melee are free until it takes any other action), `DodgeFocus` or `BlockWithShield` (free; that defense becomes the default), or `Normal`. |
| `set_disposition` | Propose an NPC's disposition change: `Hostile`, `Neutral` or `Friendly` (any case), with an optional `reason` shown to the GM. For an NPC that surrenders, switches sides, is won over, turns on the party, or is betrayed. **The GM must approve it** (refused while the NPC is dead or already has that disposition). A Friendly NPC is on the party's side: it helps and protects the player characters, fights Hostile NPCs, and never attacks a PC unless the GM says so; a Neutral one fights no one unless attacked. |
| `say` | Propose a line of speech by an NPC: `text` (trimmed, 1 to 500 characters), spoken in character, and optional `toId` (a character at the table it speaks to). **The GM must approve it**, and on approval the table's log carries the line (the NPC's name as its source), so the players hear it - a hidden NPC's line is the GM's to see (its result says so - "heard by the GM only" - and points at `reveal`: propose that first if the players should hear the line). **Not an action**: no AP or FAT, no −1 AS for having acted, and it doesn't break the NPC's concentration. Keep lines short; never let the NPC say what only the GM knows (a GM-only log line, its `Notes` or `TemplateNotes`) or what it can't know. Refused while the NPC is dead or passed out (it can't speak) or `toId` isn't at the table. A surrender or a parley can go with `set_disposition`. |
| `reveal` | Propose that one of your **hidden** NPCs steps out of hiding: "the NPC steps out of hiding: propose making it visible to the players". **The GM must approve it**, and on approval the NPC is made visible to the players - the GM's own reveal command: its token comes back on the players' maps too. Spawned NPCs are hidden until the GM reveals them, and a hidden NPC's `say` goes to the GM only - its result says so. Refused at once when the NPC is already visible (or dead, or gone from the table); on approval the state is checked again (the GM may have revealed it while the proposal waited: that is done, the result says so). Not an action: no AP or FAT. |
| `buy_back_time` | During a buy-back call: phases an NPC buys back for an extra, earlier action (0 = none). |
| `act_in_next_phase` | During a buy-forward call: an NPC acts in the called phase with its `"held"` regular action (free, once a round, only if it hasn't acted in P) or an `"extra"` action. |
| `answer_power_offer` | Answer a **power cast on one of your NPCs** (`offerId` from a `PowerOffer` need, `choice` `"accept"` or `"resist"`). **Not a proposal.** Accept: it lands at once (its effect, its healing). Resist: the NPC fights it off as if it were an attack: a resisted power attack starts (its resistance roll, WIL unless the power names another, against the cast's total), reported next as `Attacked`: answer it with `defend` (the roll is made for you). A hit lands what accepting would have. There is no free decline. Accept what helps the NPC (a friend's heal or ward); resist what an enemy casts on it. |
| `answer_roll_call` | Answer the GM's **call for a roll** for one NPC (`callId` from a `RollCall` need, `npcId`, optional `apBoost`/`fatBoost`). **Not a proposal**: it rolls at once (AS + 4dF+ vs the call's TV) and comes back with the total, and the SV and its result unless the TV is hidden or there is none. **Not an action**: no base cost, no −1 AS for having acted, nothing counted, concentration and parry mode kept; each AP or FAT of boost is +1 AS, paid from the NPC (refused if it can't pay). Logged at the table (a hidden NPC only in the GM's lines). An NPC that is dead, passed out or no longer at the table is skipped (`Status: "Skipped"`, with the reason). |
| `propose_plan` | Propose what one or more NPCs do for the next rounds of a fight: rules in order ("Plans" below). The GM approves it **once**; after that Threa carries it out without asking again. |
| `follow_plan` | Have an NPC that follows a plan do what it says now (its phase, a buy-back call, or an attack on it: `interactionId`). |
| `cancel_plan` | Have NPCs stop following their plan, at once. |
| `report_status` | Tell the GM, on their page only, how you are: your model, what you're doing, a `message`; and mark their `Instruction`s you have carried out (`doneInstructions`). No approval. |
| `get_npc_catalog` | The catalogs you design a batch of NPCs from (`create_npcs`). `section`: `"overview"` (the default) - the table's setting, its currency denominations (code, name, value in the smallest unit), the power tiers with their attribute and skill maxima, the species (id, name, attribute modifiers, size) and the catalog counts; `"skills"` - every skill (id, name, category, primary attribute, magic/theology/psionic, whether it's a standard skill every character has), filtered by `search` (name contains, any case); `"items"` - the real (non-virtual) item templates, the only gear `create_npcs` can give (id, name, type, short description, tags, equipment slots, weapon skill, damage class, value, weight), filtered by `search`, `itemType` and `tag`, at most 100 rows (`ItemMatches` says how many matched); `"templates"` - the GM's existing NPC templates (id, name, category, tags, species, `AgentControlled`) to reuse with `reuseTemplateId` instead of making a new one. Call it before `create_npcs`. |
| `create_npcs` | Propose a whole batch of new NPCs to the GM - **one proposal for the batch**, with a stat-block preview the GM reads; the GM approves or rejects it on the GM table page. On approval the server creates one reusable NPC template per archetype (category `"Generated"` unless the archetype gives one) and spawns the requested number of NPCs from each onto the table, **hidden**, each with its own name and a small variation (`vary`). Waits for the GM like `say` does - call it as a task. Tiers cap the attributes' base values and the skill levels. Only real catalog items can be given: unknown species, skills or items are refused by name. See "Creating NPCs for the GM" below. |

## The loop

1. **Get oriented** (once, and whenever you lose track): `get_table_state`, then `get_npc` for each
   NPC you'll run. Use `observe_character` on the player characters your NPCs are facing.
2. **Wait:** `wait_for_npc_turn` with no cursor the first time. It returns at once with whatever
   is open now; later calls pass back the `Cursor` from the last result.
3. **Read the result.** `Needs` lists everything open; **`IsNew` marks what woke you**. Each need
   has a `Kind`, a `Message`, the `NpcIds` it concerns, and a `Phase`, `InteractionId` or `CallId`.
4. **Decide and propose** for each new need (table below). Start the proposals as tasks so several
   NPCs can wait on the GM at once; you don't have to wait for one before proposing the next.
5. **Wait again** with the new cursor. On `"TimedOut"` nothing came up: just wait again.

| `Kind` | What happened | What to do |
|--------|---------------|------------|
| `Instruction` | The GM tells you something privately, in their own words (`InstructionId`). Only the GM can send one; what characters say or an announcement tells is part of the game, not an instruction. | Do it before anything else, with the usual proposals; never have an NPC say it aloud. Once it is fully carried out, `report_status` with its id in `doneInstructions`; until then it stays listed. |
| `CombatStarted` | Combat began (or was already under way on your first wait). | Refresh with `get_table_state`; size up the player characters. Then wait: the GM runs the round. |
| `BuyBackCall` | Phase 0: the GM asks who buys back time. `NpcIds` = NPCs that haven't declared. | `buy_back_time` for each NPC: `phases: 0` unless acting early is worth the AP and FAT. Declarations are hidden until the GM closes the call. |
| `NpcPhase` | A phase in which NPCs act. In `"P"` every NPC may take its action; in other phases, the NPCs in `NpcIds` bought time to act there. | Any action with each NPC that should act now: `attack`, `activate_power`, `move` + `attack`, `reload`, `use_item`, `treat`, `take_action`, `rest`, or `say`. An NPC that holds its action in P does nothing now and declares `held` in the next buy-forward call. |
| `BuyForwardCall` | After P: the GM asks who acts in the next phase (`Phase`). | `act_in_next_phase` for each NPC that should act then (`held` if it held its regular action, else `extra`). NPCs that don't act need no call. |
| `Attacked` | A character is attacking an NPC (`InteractionId`, `NpcIds` = the defender). | `defend` with that interaction id. Passive is free; an active defense raises the TV but costs AP and FAT the NPC may want for its own action. |
| `AttackResolved` | An attack your own NPC made (its `attack`/`activate_power` call returned at lock-in) resolved (`NpcIds` = the attacker, `InteractionId`, `Exchange` = the resolved exchange as the attack tool used to return it: `IsHit`, `SuccessValue`, `FatigueDamage`, `VitalityDamage`, `WoundsDealt`, `MapChanges`). An event, not a decision: listed once, however old the cursor. | Play on: read the `Message`/`Exchange` (hit or miss, damage, wounds, what the map changed), size up the target (`get_table_state`, `observe_character`) and decide the NPC's next move. |
| `AttackCancelled` | Your NPC's attack was called off before it resolved (`NpcIds` = the attacker, `InteractionId`): out of reach, range or sight at resolution, the target gone, the GM's word. Anything paid for it was refunded. An event: listed once. | Nothing was spent: the NPC may act again this round (propose another action if it should). |
| `CombatEnded` | Combat is over. | Stop proposing combat actions; wait for the next combat. |
| `RollCall` | The GM calls for a skill or attribute roll from NPCs (`CallId`, `NpcIds` = NPCs still to answer), in or out of combat: "everyone roll Awareness". The `Message` names the roll, the TV (or that it's hidden, or none) and the GM's note. | `answer_roll_call` for **each** NPC in `NpcIds`. The need stays listed (no longer new) while any NPC is still to answer, and doesn't wake you again: if one is still listed, answer the NPCs it names. Boost only when it matters (noticing an ambush, resisting a spell): the AP and FAT spent are gone for the NPC's own actions this round. |
| `PowerOffer` | Someone cast a power on one of your NPCs that waits for its answer (`OfferId`, `NpcIds` = the target). The `Message` says what it does if accepted ("Someone" for a subtle cast or a caster hidden from the players) and what resisting rolls. | `answer_power_offer`: accept or resist. A resisted one comes back as `Attacked`: `defend` it. |
| `Gathering` | An NPC is gathering mana: a concentration under way (`NpcIds` = the NPC). | Nothing to answer: it ends when the mana is in, the pool is full, the FAT would run out, or the table's clock moves it; an action, an active defense or an attack breaks it (what came in stays). |
| `ExtendedConcentration` | An NPC holds an extended action's concentration (`NpcIds` = the NPC). | Nothing to answer: it may `take_step` in it, `leave_extended_action` it, or - as its leader - `complete_extended_action` it (a broken concentration ends it). |
| `CalledStep` | The GM calls for an NPC's step in a running extended action (`NpcIds` = the NPC). | `take_step` for that NPC: the GM's call whose step it is, not a called roll. |
| `SideChanged` | An NPC's disposition changed since your last cursor (`NpcIds` = the NPC): "is now Friendly: on the party's side", "is now Neutral: on nobody's side" or "is now Hostile: against the party". An event, not an open decision: listed only when it's new. | Nothing to answer: re-read the table (`get_table_state`) and play the NPC's new side. When the story calls for the turn (an NPC surrenders, is bribed or persuaded, is betrayed), propose it with `set_disposition` and let the GM decide. |
| `Announcement` | The GM announced or narrated something to the table since your last cursor ("The GM announces: ..."). An event, not an open decision: listed only when it's new. | Read it and let your NPCs react: `say` a line, `move`, propose actions. `get_table_log` has the rest. |
| `Sighted` | Out of combat, a player character walked into one of your NPCs' sight it didn't see at the last wait (`NpcIds` = the NPC): "Brigand sees Guard 5 m to the E". An event: listed only when it's new; a PC that leaves sight drops its key, so seeing it again is news again. | Decide how it reacts: hail them (`say`), hide or flee (`move`, `set_posture`), raise the alarm (`say`); a fight is the GM's to start (`attack` out of combat is still a proposal the GM approves or rejects). |

## Playing the NPCs

These are defaults; the GM's word (in their instructions to you, or a rejected proposal) wins.

- **Play each NPC as the character it is.** Its disposition (`Side`: `Party`, `None` or
  `Against party`), description, wounds and gear say how it behaves. **Hostile** NPCs fight the
  party. **Friendly NPCs are on the party's side: they help and protect the player characters,
  fight Hostile NPCs, and never attack a PC unless the GM says so.** **Neutral** NPCs fight no one
  unless attacked — then they defend, flee, or — if provoked — propose a switch to Hostile. With a
  battle map up an NPC can `move` (close in, fall back, flee).
- **An NPC speaks in character with `say`** (a proposal the GM approves): short lines, as the
  character would say them, to the whole table or to one character (`toId`). Never let it reveal
  GM-only knowledge (a GM-only line in `get_table_log`, its `Notes` or `TemplateNotes`) or say what
  it can't know. A surrender or a parley can go with `set_disposition`: propose the switch and let
  the GM decide. An NPC that shouldn't fight on (badly wounded, outmatched, not hostile) doesn't
  attack: it says so (`say`), moves away, and defends passively or not at all.
- **Play each NPC from the GM's notes too.** Its `Description`, `Aliases`, `Notes` and `TemplateNotes`
  (`get_npc`) say who it is and what the GM wants of it: follow the `TemplateNotes`' tactics and spawn
  conditions. These are the GM's notes, never something the NPC says aloud.
- **Dispositions change in play.** A `SideChanged` need says an NPC turned: re-read the table
  (`get_table_state`) and play the NPC's new side. When the story calls for it (an NPC surrenders,
  is bribed or persuaded, is betrayed), propose the switch with `set_disposition` (a `reason` for
  the GM) and let the GM decide — they approve or reject it like every other NPC action.
- **NPCs know their lair.** `get_surroundings`' `Hazards` lists the traps on the map (a region with a
  trigger that fires on its own); `move` steps round the ones that would fire on the NPC, and a way
  that only goes through one is refused saying which (`throughTraps: true` walks through anyway).
  Lure the PCs over a `PcsOnly` one - it is safe for your side. Never say where a trap is unless the
  NPC would (its GM's `Notes` are the GM's, not the NPC's to blurt out).
- **Look before you act on a map.** `get_surroundings` first: an NPC knows only what it sees and
  what it last saw. A target behind a wall or round a corner can't be attacked; `move` toward it
  (or toward where it was last seen) first. Moving and attacking in one round is fine: 4 m of
  positioning is free, a sprint is an action of its own (−1 AS on the attack that follows), and a
  ranged attack after moving counts as moving (−2 AV). Under fire with nowhere to go, crouch or
  drop prone (`set_posture`, free: +2 TV against ranged attacks), but a prone NPC crawls 1 m a
  round and standing up again costs an action.
- **Mind the pools.** AP pays for actions and defenses for the whole round, and FAT damage hurts.
  Don't spend an NPC's last AP buying back time if it then can't defend.
- **Check before an item power.** An item's pools, the toggles' `NotNow` and `UseNotNow`, and the `Sources`
  (cut off, amount left) say now whether `toggle_effect`, `use_item` or an item power would be refused;
  a battery that recharges from a cut-off source won't refill.
- **In the dark, fire blind or close in.** A token the NPC only senses (`OnlySensed`) can be struck at +2 TV; one it doesn't see at all can only be fired at blind (`attack` with `atX`,`atY` at its `LastSeen` spot: +4 TV, and it may have moved). Sneak where it's dark and put the torch out first (a lit light is −2 to stealth).
- **Target what the NPC can see and reach.** Use `observe_character` for the gear and wounds
  that are visible; never assume knowledge of a player's sheet.
- **A concentrating NPC** (its effects show a Concentration) loses its concentration if it
  attacks or defends actively; a passive defense makes a Focus check against the attacker's AV
  instead, so defend passively to keep concentrating.
- **Parry mode pays off for an NPC that expects several melee attacks and won't act itself.**
  Entering it costs an action; then each parry is free (a boost is still paid). Any other action
  (an attack, a dodge, a shield block) ends it. An NPC that will attack this round gains little.
- **Reload before the magazine runs dry.** An attack that needs more rounds than are loaded is
  refused. In combat a magazine swap is quick; loading loose rounds is concentration, and any
  other action (an attack, an active defense) breaks it. Out of combat reloading and unloading
  cost nothing, so load before the fight starts.
- **Heal with `treat`, not `use_skill`.** `use_skill` with a medical skill is a plain check
  (diagnosing, say): it heals nothing.
- **Treat the wounded after the fight.** Treatment is concentration over many rounds: another
  action, or an active defense, breaks it and the healing is lost.
- **Draw and load before the fight when you can.** Out of combat equipping is free, and so is
  loading or unloading a weapon; in combat each draw, stow or swap of a weapon or shield is an
  action (armor can't be changed at all) and so is reloading. An NPC that expects trouble should
  have its weapon in hand and loaded before combat starts.
- **Switch on what helps before it's needed.** A toggle such as wired reflexes isn't an action, but a
  paid one still spends AP the NPC may want for a defense; a stim is an action of its own.
- **Rest a tired NPC that won't act this round.** Resting is instead of acting: decide it before
  the NPC spends anything this round.
- **One exchange at a time per NPC.** An NPC that's already attacking can't start another attack
  until that one resolves.
- **A rejection is information.** Don't re-propose the same thing; adjust, or let the NPC hold.

### Plans

An NPC whose next rounds follow a pattern doesn't need a decision and an approval for every action.
`propose_plan` gives the GM the whole pattern to approve once: `npcIds`, a `goal` in a few words,
`rules`, how they defend (`defense`) and for how many `rounds`.

```json
propose_plan({ "npcIds": [12, 13], "goal": "Hold the door", "defense": "Dodge", "rounds": 5, "rules": [
  { "do": "Surrender", "vitBelow": 50, "alliesDown": 1, "say": "Enough! We yield." },
  { "do": "Reload", "outOfAmmo": true, "weapon": "Crossbow" },
  { "do": "Attack", "enemyWithin": 3, "weapon": "Club", "stayPut": true },
  { "do": "Attack", "weapon": "Crossbow", "toX": 8.5, "toY": 4.5 } ] })
```

- Each turn an NPC does the **first** rule whose conditions all hold and that can be done now. Put the
  exceptions first and the usual action, without conditions, last.
- `do`: `Attack` (the nearest enemy it sees, or `targetId`; it closes in for melee unless `stayPut`; with
  `toX`/`toY` it goes to that post and attacks from there), `Move`, `Flee`, `Hold`, `Reload`, `Rest`,
  `Surrender` (it turns Neutral and leaves the plan) or `AskAgent` (you decide that turn).
- Conditions: `vitBelow` and `fatBelow` (percent; VIT is real injury, FAT also falls with the NPC's own
  actions), `enemyWithin` (meters), `enemySeen`, `outOfAmmo`, `alliesDown`, `afterRounds`.
- An NPC named as `targetId` is left alone once it changes sides or gives up. A reload under way goes on.
- Give NPCs with different weapons plans of their own. `say` is said once in the whole plan.
- `get_table_state` shows the `Plan` an NPC follows. When a need names such an NPC, call `follow_plan`
  for it instead of deciding. `AskAgent` or `NoPlan` in the answer: decide as usual.
- A plan buys no time, casts no powers and answers no called rolls: those stay yours.
- It ends after its rounds, with the combat, when the GM stops it, and for an NPC that changes sides. When
  the fight turns, propose another; it takes the old one's place once the GM approves it.
- Plan the routine, not the drama: a boss, a parley or a last stand deserves your own decisions.

### Choosing an action

- **A caster casts.** Check the power's `NotCastable` in `get_npc` (suppression, no mana, the
  components), its cost and the pools before choosing; an instant can be kept for a reaction
  (`Reactions` in `get_pending_attacks`, and `counter_power`).
- **A fighter closes and strikes.** `move` into reach (4 m of positioning is free) and `attack`;
  a ranged one keeps its range and fires.
- **The wounded or outmatched fall back.** `move` away, defend passively, and say so (`say` with
  `set_disposition` to surrender or change sides).
- **Spend AP knowing a defense may need some this round.** An active defense costs 1 AP + 1 FAT (or
  2 AP); an NPC with its last AP spent can only defend passively.
- **No skill fits, and it isn't talking?** `take_action` a named one ("Bar the door", "Light the
  torch"): one action with an attribute check, or a full round or more that rolls nothing.

## Common workflows

**Phase P: two NPCs attack** (start both as tasks, then wait; each `attack` returns at lock-in - the results come through `wait_for_npc_turn` as `AttackResolved`/`AttackCancelled`)
```json
attack({ "npcId": 12, "targetId": 7, "weapon": "Arming sword" })
attack({ "npcId": 13, "targetId": 7, "weapon": "Short bow", "range": "Short" })
wait_for_npc_turn({ "cursor": "<from the last result>" })
```

**On the battle map: look, close in, strike** (`move` returns once the NPC has moved; then propose the attack)
```json
get_surroundings({ "npcId": 12 })
set_door({ "npcId": 12, "state": "Open" })
move({ "npcId": 12, "toward": 7 })
attack({ "npcId": 12, "targetId": 7, "weapon": "Arming sword" })
move({ "npcId": 13, "x": 14.5, "y": 3.5, "sprint": "none", "facing": "N" })
turn({ "npcId": 14, "toward": 7 })
set_posture({ "npcId": 15, "posture": "Prone" })
set_posture({ "npcId": 15, "posture": "Standing", "payWith": "2AP" })
```

**The GM announces something; a guard hails the party** (an `Announcement` or `Sighted` need woke the wait)
```json
get_table_log({ "max": 10 })
say({ "npcId": 12, "text": "Halt! Who goes there?", "toId": 7 })
move({ "npcId": 13, "toward": 7 })
```

**A player attacks an NPC**
```json
defend({ "interactionId": "<InteractionId from the need>", "defense": "Dodge" })
```

**A guard bars the door, and another lights the torch** (named actions: one action with a check, or a full round)
```json
take_action({ "npcId": 12, "name": "Bar the door", "rounds": 1 })
take_action({ "npcId": 13, "name": "Light the torch", "attribute": "DEX", "targetValue": 6 })
```

**An NPC tries to sneak past** (the GM may ask for another TV)
```json
use_skill({ "npcId": 12, "skill": "Stealth", "targetValue": 8 })
use_skill({ "npcId": 13, "attribute": "DEX", "targetValue": 6 })
```

**An NPC with a sword holds the line** (then its parries are free and `defend` picks Parry)
```json
set_stance({ "npcId": 12, "stance": "ParryMode" })
defend({ "interactionId": "<InteractionId from the need>" })
```

**A gunman reloads, and a tired NPC rests instead of acting**
```json
get_ammo({ "npcId": 12 })
reload({ "npcId": 12, "weapon": "Pistol" })
rest({ "npcId": 13, "ap": 2 })
```

**A guard draws its sword and slots a chip** (in combat each is an action)
```json
get_inventory({ "npcId": 12 })
equip({ "npcId": 12, "item": "Arming sword", "slot": "MainHand" })
equip({ "npcId": 13, "item": "Pilot chip" })
unequip({ "npcId": 13, "item": "Short bow" })
```

**A wounded NPC patches itself up; another treats the Brigand**
```json
treat({ "npcId": 12 })
treat({ "npcId": 13, "targetId": 12, "skill": "First-Aid" })
```

**Buy-back call: one NPC acts early, the other doesn't**
```json
buy_back_time({ "npcId": 12, "phases": 1 })
buy_back_time({ "npcId": 13, "phases": 0 })
```

**Buy-forward call: an NPC that held its action in P acts in P+1**
```json
act_in_next_phase({ "npcId": 12, "action": "held" })
```


## Creating NPCs for the GM

The GM asks for a batch ("5 human bandits and one leader"); you design it and propose the whole
batch with one `create_npcs` call. The workflow:

1. **Read the request** and `get_npc_catalog` (`"overview"`): the table's setting, its currencies,
   the tiers, the species and the catalog counts.
2. **Then `get_npc_catalog` `"items"` and `"skills"`** for what the setting actually has: the gear
   and the skills you design with. **Use only catalog items; if something fitting is missing, say
   so to the GM instead of substituting silently** - the generator never creates item templates, and
   an unknown item is refused by name.
3. **Design each archetype**: species, tier, attributes and skills within the tier's limits (below),
   weapons + armor + a little everyday kit, money by tier, and a short appearance description with
   the tactics and personality in `templateNotes` (the GM and the NPC agent read them; the NPC never
   says them aloud). Weapons spawn **unloaded** - out of combat loading is free, so an NPC that
   expects trouble can be loaded before the fight.
4. **`create_npcs`** with the whole batch (1-6 archetypes, 1-30 NPCs between them), as a task: the
   GM reads the stat-block preview and approves or rejects. On approval the templates are created
   and the NPCs spawn hidden; the result says what was made (per archetype: `TemplateId`,
   `SpawnedNpcs` with ids and names). **Report what was made** to the GM. They stay hidden until the
   GM reveals them: when the story calls for it (the ambush breaks, the leader steps forward), propose
   `reveal` for each - on approval it is the GM's own reveal, and a hidden NPC's `say` reaches the GM
   only until then (its result says so).
5. **Powers only when the request asks for them**: the archetype's `skills` may include magic/power
   skills that exist in the skill catalog; nothing beyond that is special.

The tiers (the limits are **maxima**; the floors are 1 for attributes and 0 for skills; the
attribute limit applies to the **base** values, before species modifiers):

| Tier | Attribute max | Skill max | Guidance |
|------|---------------|-----------|----------|
| Minion | 11 | 3 | attrs 8-11, skills 2-3 |
| Regular | 13 | 4 | attrs ~10 (8-13), main combat skills 4, the rest 3 |
| Veteran | 14 | 5 | main skills 5 |
| Elite | 14 | 6 | main skills 6 |
| Boss | 15 | 8 | main skills 7+, attrs up to 14-15 |

The live "Imperial soldier" template is the Regular example: STR 13, DEX 11, END 11, INT 10,
ITT 10, WIL 10, PHY 8, SOC 8; Armor/Hand to hand/Handgun/Rifle 4, standard skills 3.

**Who runs an NPC**: each spawned NPC (and its template) has an `AgentControlled` flag - the table's
NPC agent runs it, or the GM does. Default `true` (agent-run) unless the GM says they'll run one:
then set the archetype's `agentControlled: false`. A GM-run NPC appears in `get_table_state` with
`AgentControlled: false`: **never act for it** - the action tools refuse it ("is run by the GM, not
the agent"); reads (`get_npc`, `get_surroundings`, `get_inventory`, `get_ammo`) stay allowed, and
the turn watcher never wakes you for one.

A worked example - "5 human bandits and one leader" (fantasy):

```json
get_npc_catalog({ "section": "overview" })
get_npc_catalog({ "section": "items", "search": "sword" })
get_npc_catalog({ "section": "skills", "search": "blades" })
create_npcs({ "archetypes": [
  { "name": "Human Bandit", "species": "Human", "tier": "Regular", "count": 5,
    "attributes": { "STR": 12, "DEX": 11, "END": 11, "INT": 9, "ITT": 10, "WIL": 9, "PHY": 10, "SOC": 8 },
    "skills": [ { "skill": "Light blades", "level": 4 }, { "skill": "Archery", "level": 3 }, { "skill": "Dodge", "level": 3 }, { "skill": "Awareness", "level": 3 }, { "skill": "Hiding", "level": 3 } ],
    "items": [ { "item": "Short sword", "equip": true, "slot": "MainHand" }, { "item": "Short bow" }, { "item": "Arrow", "quantity": 20 }, { "item": "Boiled leather armor", "equip": true } ],
    "money": { "sp": 12 },
    "description": "Weather-beaten outlaws in boiled leather and mail shirts.",
    "templateNotes": "Ambush from the trees, loot and run; never surrender unless outnumbered.",
    "disposition": "Hostile" },
  { "name": "Bandit Leader", "species": "Human", "tier": "Veteran", "count": 1,
    "attributes": { "STR": 13, "DEX": 12, "END": 12, "INT": 11, "ITT": 11, "WIL": 11, "PHY": 10, "SOC": 10 },
    "skills": [ { "skill": "Medium blades", "level": 5 }, { "skill": "Hand to hand", "level": 5 }, { "skill": "Dodge", "level": 4 }, { "skill": "Awareness", "level": 4 }, { "skill": "Influence", "level": 4 } ],
    "items": [ { "item": "Long sword", "equip": true, "slot": "MainHand" }, { "item": "Boiled leather armor", "equip": true } ],
    "money": { "gp": 25 },
    "description": "A scarred veteran of a hundred skirmishes, in well-kept leather.",
    "templateNotes": "Calls the retreat when the band fails; fights on to the death only for his pay.",
    "disposition": "Hostile" }
] })
```

(Design with what the catalogs actually hold: the example's item and skill names are illustrative -
`get_npc_catalog` decides what exists. The bandits spawn as "Human Bandit 1" to "Human Bandit 5"
with a small random variation each; the templates are saved under the category "Generated" and can
be reused later with `reuseTemplateId`.)
