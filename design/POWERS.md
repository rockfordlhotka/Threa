# Powers: Magic, Psionics, Prayers and Activated Items

**Status: plan, not built.** Nothing here is wired into the app yet. The questions in
[Questions for Rocky](#questions-for-rocky) come first; the [stages](#stages-one-pr-each) start once they're
answered. This replaces the plan in [MAGIC_SYSTEM_IMPLEMENTATION.md](MAGIC_SYSTEM_IMPLEMENTATION.md), whose
three "completed" phases were built before the targeted exchange, effect templates, chained effects, full-round
actions and the battle map existed, and never reached the app.

## The goal

Rocky 2026-12-12: **no duplicate code for similar capabilities.** Magic comes first; psionics (and prayers) may
come someday and work much like magic; implants and other activated items already overlap with both. So this is
not a magic system: it is one shared foundation for anything a character *activates* to put an effect on someone,
which this document calls a **power**, with magic as its first user. Adding psionics later should be data (a pool
kind, a skill category, its powers) and its own few rules, not another casting system.

A power is a spell, a psionic power, a prayer, or an item's activated effect (an implant's wired reflexes, a
gadget's cloak, an enchanted sword's flame), and someday a superhero's power (flight, an energy blast). Ability
score (AS) keeps its meaning; "ability" isn't used for powers to avoid the clash.

**Enchantment** (Rocky 2026-12-12) is the fantasy side of implants: in the fantasy setting an enchantment is
usually bound to a gem or rune set into an item as it is enchanted; some have a number of charges, others draw on
a mystical source such as another plane of existence. So enchantments are item powers like an implant's, the gem or
rune is a socketed item (as a skill chip is slotted into a Skillwire), and charges and outside sources are pools
(see [Sockets](#sockets) and [Pools](#pools)).

## Decisions (Rocky)

1. **Scope and name (2026-12-12):** yes, one foundation called **powers**. Rocky: "I like that, because I suppose
   someone might do superheroes someday too." So nothing in the foundation may assume a power is magical, needs a
   pool, comes from a school, or is a skill: a superhero's power is one more source (a skill in a powers category,
   say, or a trait), with its own pool kind or none.

Questions 2-30 below are still open.

## What exists today

Surveyed 2026-12-12. The live database has no spells, no mana skills and no mana pools; the four schools (Fire,
Water, Light, Life) are seeded.

**Live, and the foundation builds on it:**

| Piece | What it already does |
|---|---|
| Effect templates and `EffectRecord` | What any power does: behaviors, the character's clock, `NextEffect` chains, light (`EffectState.Light`) and sight (`EffectState.Vision`: far sight from binoculars, cyber optics or a spell is already one sense; invisibility, darkvision, magical darkness) |
| `ItemActivationService` | An item's toggleable effect switched on or off (`ToggleApCost`, not an action) and an item used (an action, its On Use effects; `UseTakes`/`ToggleTakes` full-round), for players and the NPC agent |
| Fuel (`ItemFuel`, `BurnSeconds`) | A charge on an item, spent while its light effect is on, written back on save: the one resource pool that exists |
| `CombatService.UseSkill` | A skill as an action: refusals, payment, AS, multiple-action penalty, roll, pre-use concentration, post-use concentration, full-round actions |
| Concentration | Casting time, sustained effects with FAT/VIT drain, linked effects removed when it ends |
| Targeted exchange | Attack and defense, payment and refunds, map facts, on-hit effects, bonus damage, damage through armor (`MultiDamageResolver`; `DamageType` includes Energy) |
| Battle map | Area templates, regions with triggers (damage, effects, darkness), map effects |
| Skill chips in a Skillwire | A host item with a number of slots (`MaxChipSlots`) that takes one item type (skill chips; `ItemManagementService.MoveToContainerAsync` enforces it); what's slotted works while the host is equipped (`CharacterEdit` sets chip-granted skills from equipped Skillwires). Today it passes through only a granted skill |
| Magic schools | `MagicSchools` table and admin pages (the list's Delete link goes to a page that doesn't exist) |

**Mock or unwired, and why it can't be switched on:**
- The Play page's Magic tab (`TabPlayMagic`) is a mock: mana 0 of `Level * 2`, Gather and Cast do nothing. Spell
  skills can only be "used" as plain skill checks from the Actions tab, with no mana and no effect.
- `SpellCastingService`, `ManaManager`, four spell-type resolvers, a second "spell effect" pipeline (`ISpellEffect`
  with its own damage and healing tables and "pump"), `EffectManager` and its tables (`CharacterEffects`,
  `EffectDefinitions`), `SpellDefinitions`, `CharacterMana`, `SpellLocations`/`LocationEffects`: tests only. They
  apply effects to a table the app doesn't read (and the one call would throw: wrong overload), pay no AP or FAT,
  skip the real AS, never apply damage, use narrative locations instead of the map, and hold four different mana
  models and a fixed school enum that GM-made schools can't use.
- The implants design (IMPLANTS_SYSTEM.md) describes power (batteries, recharge on rest), EMP and conditional
  activation; none of that exists in code.

## The shared model

### A power's settings

One settings type, used wherever a power is defined:
- on a **skill definition** for spells, psionic powers and prayers (`Category` Spell / Psionic / Theology): the
  skill editor's Power section;
- on an **item effect definition** for implants and gadgets: the item effect dialog's matching fields.

| Setting | Meaning |
|---|---|
| Cost | The action (an ordinary action, a cost that isn't an action, free), and what it takes from pools (e.g. 2 Fire mana, 1 psi, battery charge) |
| Check | None (an item just works), a skill roll vs a fixed TV, or a roll against the target (their defense, or a resistance roll) |
| Delivery | Self, someone else (touch or range), an attack, an area, or a place |
| What it does | An effect template, and/or damage (type and base) or healing; the check's SV scales it where the power says so |
| Timing | The existing `Takes` settings and pre-use concentration (instant, full round, N rounds) |
| Lasting | Instant, a duration, sustained by concentration (drain per round from FAT/VIT or a pool), or switched on until switched off (drain per time from a pool) |
| Range, area | Range values like a weapon's; the area template's shape and size |
| Tags | What kind of power it is (magical, psionic, divine, powered): what can stop it |

### Pools

One pool mechanic for every resource a power spends:
- **On the character:** mana (one per school), and later psi, favor. A pool has a kind, current and max (from a
  skill's level, an attribute, or fixed), and how it recovers (an action with a skill roll on a result table, rest,
  a rate over time).
- **On an item:** an implant's battery, a power cell, a torch's fuel, an enchantment's **charges**. The existing
  fuel becomes the first item pool rather than staying a special case. Recovery is the pool's own: never (used up,
  as a wand's last charge), on rest (a battery), by a power (a recharge spell), over time.
- **A source outside both:** another plane of existence, a deity (a prayer's), a power grid. The GM defines a
  source; any number of items or characters draw on it; it may be unlimited, or limited and shared with its own
  recovery; and it can be cut off (a planar disruption, a lost faith, a blackout), which stops what draws on it,
  as suppression does.
A pool on a character or an item is saved with it, so clone-on-save, concurrency and units of work work as for
everything else; a source is its own record.

### Sockets

The Skillwire generalized. An item can have **sockets** that take certain item types: skill chips in a Skillwire,
gems or runes in a sword or a shield, later a mod in a gun. What's socketed works through its host: while the host
is equipped, the socketed item's granted skills, bonuses, item effects (while equipped, on hit for a weapon,
toggles) and powers work as if it were equipped. Moving something in or out goes through `ItemManagementService`
and `EquipmentService` as slotting a chip does now (free out of combat, an action in combat). The Skillwire becomes
the first host on this, with no change in how chips play.

### One activation path

`CombatService` (with a `PowerService` behind it if it grows) activates any power the same way:
refusals (`CanAct`, AP, pools, suppression) → pay (`ActionPoints` and pools, one unit of work on the stored
character) → the check, if any (`SkillEdit.AbilityScore` + boost + multiple-action penalty, the injected
`IDiceRoller`) → delivery:
- self or someone else: the effect template onto the target (`EffectRecord`), healing through the healing path;
- an attack: the targeted exchange, the power building an attack the way a weapon does (damage type, range
  values, on-hit effect), so armor, defense, the map's facts, payments and refunds are the exchange's;
- an area: the battle map's area template picks the targets; one roll, each target defends;
- a place: a scene region with its triggers and effects, lasting its duration or the concentration.

`ItemActivationService`'s toggle and use move onto this path (an item's power has no check and a battery or no
pool), so there is one way to activate anything. Casting time, full-round powers and sustaining use the existing
concentration and full-round actions; nothing new.

### Suppression

A condition can stop powers with a tag: silence or an anti-magic field (magical), a null field (psionic), an EMP
(powered). A suppressed power can't be activated, and its lasting effects pause while suppressed. Dispel is a
power whose effect removes effects with a tag.

### Extended actions: rituals, hacking and other long undertakings

Rocky 2026-12-12: ritual magic has many steps over a long time but major outcomes, and is perhaps most similar
to hacking. Both have the same shape, and so do crafting a masterwork, enchanting an item (question 24),
installing an implant and, in sci-fi, a long repair: one mechanic, built once.

An **extended action** is:
- **Steps**, each a check (a skill or attribute against a TV) that takes time: rounds in a fight, minutes or hours
  out of one, played out with the table's game time (time skips run it). A step may be anyone's: several
  participants (a coven, a netrunner and a rigger) each take steps or help.
- **Progress** toward a goal: each step's SV adds to it (or a step passes or fails, per the action); the action
  succeeds when progress reaches its target.
- **Opposition** that pushes back: a ward's strength, ICE, a rival caster or sysop, as a TV that may rise step by
  step, or an opponent who acts.
- **Risk** that builds with failed steps: a ritual destabilising, a hack's trace or alarm. Past a threshold, a
  **complication** or **backlash** happens: an effect on the participants (magical backlash, biofeedback), lost
  progress, the alarm raised, the action ruined.
- **Costs**: pools spent along the way (mana from every participant, a battery), components used up (items
  consumed, as ammunition is), concentration held throughout (breaking it pauses or ruins the action).
- **The outcome**, when it succeeds: a power's delivery like any other (an effect template on someone, a scene
  region on a place, a summoned NPC, an enchanted item), or for a hack or a craft its own result (a door opened,
  data, an item made), scaled by the progress beyond the target where the action says so.

#### Example: a hack (a proposal, to compare with Rocky's existing hacking system)

The netrunner jacks into a corporate system while the team works the building on the battle map, in the same
rounds: the hack's clock and the fight's are one clock.

- **The system** (set up by the GM): layers, each a step to get through: *Perimeter* (TV 8, target progress 4),
  *Gateway* (TV 10, target 6), *Core* (TV 12, target 8). Some layers have ICE: a *Watchdog* that raises the alarm
  by 1 each round it isn't dealt with, *Black ICE* that attacks the runner (biofeedback: FAT/VIT damage through the
  ordinary damage path).
- **Each round the runner picks an approach**, the choice that makes it a game: *Quiet* (AS -1, a failed step adds
  1 alarm), *Fast* (normal AS, a failed step adds 2), *Brute force* (AS +2, every step adds 1 alarm, success or
  not). The step's SV adds to the layer's progress; overflow carries into the next layer.
- **Programs are powers on the runner's deck**: the cyberdeck is a host with sockets (sockets above), its programs
  socketed chips, each a power spending the deck's battery (pools above): *Icebreaker* (an attack on ICE),
  *Decoy* (alarm -2), *Cloak* (the next failed step adds no alarm). So hacking adds no activation code of its own.
- **The alarm track**: 3 a sysop notices (the system gets a turn: it may lock a layer, add ICE, or call security,
  which shows up on the battle map); 6 a trace starts (the runner's real location is found in N rounds unless they
  jack out); 9 lockout: the runner is thrown out, taking biofeedback.
- **Payoffs at the Core** are ordinary app actions: open a door on the scene (`DoorSetter`), loop the cameras
  (the guards' sight on the map), turn a turret (an object token) against its owners, take data (a GM note or an
  item).
- **Helping**: a rigger with Electronics gives the runner +1; a teammate in meatspace protecting the runner's body
  matters, because the body is on the map.

#### Example: a ritual (the same mechanic)

A coven raises a ward around a keep before the siege.

- **Setup**: the GM's ritual (or a ritual power): *Preparation* (components consumed: silver dust, a heartstone;
  the circle drawn as a scene region), then *Invocation* steps, then the *Binding*.
- **Each step** a participant rolls the ritual's skill; SV adds to progress (target 15 for the whole ward); every
  step spends 1 mana from whoever takes it; all participants hold concentration.
- **Opposition**: the Veil's resistance, TV 8 rising by 1 each step (the longer it goes, the harder it gets), or a
  rival caster's counter-ritual (an opponent taking steps of their own).
- **Instability** (the alarm track's twin): each failed step adds 1; at 3 a complication (a spirit drawn by the
  power manifests: an NPC appears; or a wild effect lands on a participant); at 6 backlash: the power turns on the
  circle (damage or an effect on every participant), and the ritual is ruined.
- **Interruption**: a participant whose concentration breaks drops out; the others can go on at a higher TV, or
  stop and keep their progress for one turn.
- **The payoff**: the ward is a scene region with its effects (a barrier, darkness against intruders) lasting days;
  more progress past the target makes it last longer.

Rituals are powers whose activation is an extended action instead of one check; the rest of the power (pools,
tags, suppression, delivery) is the same. Called rolls (the GM asking characters for a roll) already give the GM a
way to ask each participant for a step, and concentration, full-round actions and the time system already carry
long actions; an extended action ties them together rather than replacing them.

### What stays specific

- **Magic:** schools, a mana pool per school, the spell XP tiers (SKILL_PROGRESSION.md).
- **Psionics, prayers (later):** their pool kinds and anything genuinely their own (e.g. psionics spending FAT).
- **Implants:** installation surgery, rejection, grades, maintenance; skill chips.
- **Enchanting:** how an item becomes enchanted (the GM simply sets it up, or a process: a ritual power with time,
  cost and a check, as installing an implant is a procedure); whether a gem or rune can be moved to another item.

## Questions for Rocky

Nothing below is decided; each has the current docs' or code's answer where there is one.

**Shared**
1. ~~Is the shared foundation the right scope: spells, psionics, prayers and item activations all as "powers" with
   one settings type, one pool mechanic and one activation path?~~ Decided: yes, and superheroes someday too
   ([Decisions](#decisions-rocky) 1).
2. Pool recovery in general: an active "gather" action (a skill roll on a result table, taking minutes) and/or a
   refill on rest or sleep (all of it, or a rate)? Per pool kind?
3. Is a pool spent whatever the roll (like AP and FAT), or only on a success?
4. A power's cost: an ordinary action (1 AP + 1 FAT or 2 AP, ends concentration and parry mode) plus its pool
   cost, unless the power says otherwise (an item toggle that isn't an action, as now)?
5. What a check rolls against, per power: a fixed TV (default 8) on yourself, an ally or an object; against an
   unwilling target (a) their defense as against an attack, (b) a resistance roll (WIL/Focus), or (c) either,
   chosen per power?
6. "Pump": spending more for a stronger power. The existing boost (AP/FAT added to the roll), extra pool spent for
   +SV, or both, per power?
7. Damage powers through the weapon damage tables with a damage type (mostly Energy) and armor absorbing as for
   weapons, not a separate spell damage table?
8. Healing powers: heal by SV at once, or like medical treatment (heals when a concentration completes)?
9. Sustained powers' drain: per power, using the concentration doc's tiers (minor 1 FAT, moderate 2 FAT, major
   1 FAT + 1 VIT, epic 2 FAT + 2 VIT) or a pool?
10. Area powers: one roll by the caster compared with each target's defense?
11. Lasting powers on a place (wall of fire, fog, silence): battle map regions ending with their duration or the
    caster's concentration; without a map, a note to the GM?
12. Suppression by tag (silence/anti-magic, EMP, null field) as above?

**Magic**
13. A mana pool per school (the docs), and its max the school's mana skill level (not the mock's `Level * 2`)?
14. Can a spell need mana from more than one school (`ManaRequirements` is a list)? I'd say no.
15. Can a GM add schools that get mana and spells (the old enum couldn't)? I'd say yes.
16. Who writes spells: the GM in the skill editor; and a small starter set per school (fire bolt, heal, light,
    shield...)? The live database has none.

**Implants and items**
17. Should implant power be tracked at all (the implants doc's batteries: hours of use, recharge on 8 hours'
    rest), as a pool on the item? And energy weapons' power cells, now ammunition, the same pool?
18. Conditional activation (an implant that switches on when its wearer is hurt, at low health, when combat
    starts): wanted, and later?

**Psionics and prayers**
19. Later, as data on this foundation; is psionics' resource a psi pool, FAT, or both? (Only so the pool design
    doesn't rule it out.)

**The old code**
20. Once the stages cover what the old unwired magic code did, may it be retired with its tables
    (`SpellCastingService`, resolvers, `ISpellEffect`, `EffectManager`, `CharacterEffects`, `EffectDefinitions`,
    `SpellLocations`, `LocationEffects`, `CharacterMana`, `SpellDefinitions`)? You said never delete the magic work
    while it was in progress. Retiring it also settles the review's "effect stacking and DoT ticks in the DAL"
    item: those rules live only in `CharacterEffectDal`/`ItemEffectDal`, used only by `EffectManager`.

**Enchantment** (added after Rocky's note on enchantment, 2026-12-12)
21. Sockets as a generalized Skillwire: a host item with sockets for certain item types (gems, runes, chips),
    whose socketed items' effects, bonuses, granted skills and powers work while the host is equipped?
22. Charges: does a charged enchantment recharge (never, on rest, by a recharge power, over time), set per
    enchantment? Does an empty one crumble or stay as an inert gem?
23. Outside sources (a plane, a deity, a power grid): unlimited, or limited and shared by everything drawing on
    them? Can the GM cut one off for a time (planar disruption), stopping its enchantments and prayers?
24. Enchanting: does the GM just set an item up as enchanted, or is enchanting a process (a ritual power: time,
    cost, a check, as an implant is installed)? Can a gem or rune be pried out and set into another item?

**Extended actions: rituals and hacking** (added after Rocky's note on ritual magic, 2026-12-12)
25. One extended-action mechanic for rituals, hacking, crafting projects, enchanting and implant installation, as
    above?
26. Progress: each step's SV adds up toward a target (degrees of success matter), or each step simply passes or
    fails toward a number of successes? Per action?
27. Risk and backlash: failed steps build risk (instability, trace) and past a threshold a complication or
    backlash hits the participants; and what does a ritual's backlash typically do (FAT/VIT damage, an effect,
    something the GM decides)?
28. Participants: several characters taking steps, and helping each other (a bonus to another's step)? Does
    every participant spend their own mana, and if one breaks concentration is the ritual paused, ruined, or does
    it go on with the others?
29. Who runs it: the GM steps it along (calling for each step's roll, as called rolls do), or the participants
    take steps themselves, or both?
30. Components: rituals that consume items (a rare herb, a gem), used up when the ritual starts, or as it goes?

## Stages (one PR each)

A first sketch; it changes with the answers. Each stage leaves the app working, and each shared piece is built
once and used by everything after it.

1. **Power settings.** The one settings type; the skill editor's Power section (spells first); schools with their
   mana skills; the schools list's Delete fixed. No activation yet.
2. **Pools.** The pool mechanic on characters (mana per school first), on items (fuel moved onto it; charges) and
   outside sources; recovery by action, rest and time; the Play page shows a character's pools (the Magic tab mock
   goes); NPC agents see them.
3. **Activation on yourself or someone else.** The one activation path (refusals, pay, check, effect, healing,
   casting time, sustaining); casting spells; item toggle and use moved onto it with no change in how items play.
   Logged at the table.
4. **Sockets.** The Skillwire generalized: hosts, socketable item types, what a socketed item passes through its
   host (effects, bonuses, granted skills, powers); gems and runes; the Skillwire moved onto it with no change in
   how chips play.
5. **Power attacks.** Through the targeted exchange, built like a weapon attack; damage through armor; on-hit
   effects; the map's facts.
6. **Area powers.** Map area templates pick targets; one roll, each target defends; map effects play.
7. **Powers on a place.** Scene regions with triggers and effects, lasting a duration or the concentration.
8. **Extended actions.** Steps, progress, opposition, risk and backlash, participants, costs and components, over
   game time; rituals as powers activated this way. Built so hacking, crafting projects, enchanting and implant
   installation can use it later without a second mechanic.
9. **Suppression.** Tags and the conditions that stop them (silence, EMP); a source cut off; dispel.
10. **NPC agents.** `activate_power` (a proposal like `attack`; covers spells and items), `recover_pool`, and
    taking a step in an extended action.
11. **Retire the old magic code** (if question 20 says so), with its tables in a migration, which also takes the
    effect rules out of the DAL.

Psionics or prayers later: a pool kind, a skill category's Power section, their powers as data, and only what is
genuinely theirs; a test then proves a psionic power runs through the same path as a spell.
