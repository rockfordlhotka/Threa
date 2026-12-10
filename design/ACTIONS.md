# Actions System

## Overview

An **Action** is any use of a skill that requires time and effort. All skill-based activities in Threa follow the same fundamental resolution pattern, whether in combat, exploration, social encounters, or crafting.

This document defines the universal action framework. Specialized documents (Combat, Magic, Movement) provide additional rules for their domains but always build upon this foundation.

---

## Action Resolution Flow

Every action follows this sequence:

```
1. Declare Action     → What skill, what target/goal?
2. Pay Cost          → 1 AP + 1 FAT (or 2 AP)
3. Apply Modifiers   → Boosts, penalties, effects
4. Calculate AS      → Attribute + Skill Level - 5 + modifiers
5. Roll              → AS + 4dF+
6. Determine TV      → Fixed difficulty or opposing roll
7. Calculate SV      → Roll Result - TV
8. Lookup Result     → Success/failure effects based on SV
9. Apply Effects     → Damage, conditions, outcomes
```

---

## 1. Declare Action

The player declares:
- **Which skill** to use
- **What target** (if applicable): a creature, object, or location
- **What goal**: attack, defend, create, persuade, etc.

In the app, this typically happens when the user clicks on a skill or weapon.

---

## 2. Pay Cost

### Standard Action Cost

Every action costs **1 AP** plus an additional resource:

| Payment Option | Cost | When to Use |
|----------------|------|-------------|
| Standard | 1 AP + 1 FAT | Normal choice, conserves AP |
| Fatigue-Free | 2 AP | When FAT is low or critical |

### Free Actions

Some activities don't cost AP/FAT:
- Minor repositioning (Range 0-2, up to 4m)
- Speaking a few words
- Dropping an item
- Automatic reactions (armor absorption)

### Multiple Action Penalty

All actions after the first in a round suffer **-1 AS**.
- The penalty is NOT cumulative (2nd, 3rd, 4th actions all have -1)
- Can be offset with boosts
- Only an action counts: passive defense (and a parry while already in Parry Mode) costs no AP, takes
  no penalty and doesn't count
- The action's AS is fixed **before** its costs are paid: paying the action's own FAT (or AP) doesn't
  change that action's AS (e.g. a low-fatigue penalty the payment would trigger starts with the next
  action). Confirmed by Rocky 2026-12-02

---

## 3. Apply Modifiers

Before rolling, calculate all modifiers to the action:

### Boost Mechanic

Spend additional resources for bonuses:

**1 AP or 1 FAT = +1 AS**

- Boosts stack (3 FAT = +3 AS)
- AP and FAT can be mixed
- Declare before rolling

### Penalty Sources

| Source | Penalty |
|--------|---------|
| Multiple action (not first) | -1 AS |
| Wound (per wound) | -2 AS |
| Effect (varies) | Per effect |
| Equipment (heavy/awkward) | Per item |
| Difficult conditions | GM discretion |

### Bonus Sources

| Source | Bonus |
|--------|-------|
| Boost spending | +1 AS per AP/FAT |
| Aim action (ranged) | +2 AS |
| Equipment bonuses | Per item |
| Effect bonuses | Per effect |
| Favorable conditions | GM discretion |

---

## 4. Calculate Ability Score (AS)

The Ability Score determines the base effectiveness of the action:

```
AS = Related Attribute + Skill Level - 5 + Modifiers
```

### Components

| Component | Source |
|-----------|--------|
| Related Attribute | Base attribute value (STR, DEX, etc.) |
| Skill Level | Current level in the skill |
| Base Offset | -5 (standard offset) |
| Modifiers | Boosts, penalties, effects, equipment |

### Example Calculation

Character with:
- Physicality (STR) attribute: 12
- Swords skill level: 4
- Wound penalty: -2
- Boost spent: +1

```
AS = 12 + 4 - 5 + (-2) + 1 = 10
```

---

## 5. Roll

Roll the dice and add to AS:

```
Roll Result = AS + 4dF+
```

### 4dF+ (Exploding Fudge Dice)

- Roll 4 Fudge dice (each shows +1, 0, or -1)
- Sum the results (range: -4 to +4)
- **On +4**: Roll again, add only the + results, repeat if another +4
- **On -4**: Roll again, add only the - results (making it worse), repeat if another -4

---

## 6. Determine Target Value (TV)

The TV represents the difficulty of the action.

### Fixed TV (vs Environment/Difficulty)

For actions against static difficulties:

| Difficulty | TV | Examples |
|------------|-----|----------|
| Trivial | 2 | Simple tasks with ample time |
| Easy | 4 | Basic skill application |
| Routine | 6 | Standard difficulty |
| Moderate | 8 | Requires competence |
| Challenging | 10 | Tests skilled practitioners |
| Hard | 12 | Pushes expert abilities |
| Very Hard | 14 | Near the limits of skill |
| Extreme | 16 | Legendary difficulty |
| Impossible | 18+ | Beyond normal capability |

### Opposed TV (vs Another Entity)

For actions against creatures or active opposition:

```
TV = Opponent's AS + 4dF+
```

The opponent rolls their relevant skill. Common opposed actions:

| Attacker Skill | Defender Skill |
|----------------|----------------|
| Attack (any weapon) | Dodge or Parry |
| Stealth | Awareness |
| Persuasion | Focus (WIL) |
| Deception | Reasoning (INT) |
| Intimidation | Focus (WIL) |

### Passive TV (No Active Defense)

When the target cannot or does not actively defend:

```
TV = Defender's Skill AS - 1 (no roll)
```

Used when:
- Target is surprised
- Target has no AP for defense
- Target chooses passive defense
- Target is incapacitated

---

## 7. Calculate Success Value (SV)

The difference between roll and TV:

```
SV = Roll Result - TV
```

| SV | Outcome |
|----|---------|
| SV ≥ 0 | Success |
| SV < 0 | Failure |

Higher SV = better success. Lower SV = worse failure.

---

## 8. Lookup Result

The SV determines the outcome. Different action types have different result tables.

### General Success Table

| SV | Result Quality |
|----|----------------|
| 0-1 | Marginal success - barely achieved |
| 2-3 | Standard success - competent result |
| 4-5 | Good success - above average result |
| 6-7 | Excellent success - impressive result |
| 8+ | Outstanding success - exceptional result |

### General Failure Table

| SV | Result Quality |
|----|----------------|
| -1 to -2 | Minor failure - task not completed |
| -3 to -4 | Failure - clear lack of success |
| -5 to -6 | Bad failure - complications arise |
| -7 to -8 | Severe failure - negative consequences |
| -9 or worse | Critical failure - serious problems |

### Combat Damage Table

For attack actions, SV determines damage dice. See [COMBAT_SYSTEM.md](COMBAT_SYSTEM.md) and [GAME_RULES_SPECIFICATION.md](GAME_RULES_SPECIFICATION.md) for damage conversion tables.

### Skill-Specific Tables

Some skills have unique result tables:
- **Crafting**: SV determines item quality
- **Healing**: SV determines HP restored
- **Social**: SV determines influence level
- **Perception**: SV determines information gained

---

## 9. Apply Effects

Based on the result:

### On Success
- Apply intended effect (damage, healing, creation, etc.)
- May trigger secondary effects (Physicality bonus in melee)
- Target may gain conditions/effects
- Skill usage counts toward progression

### On Failure
- Primary goal not achieved
- SV ≤ -3 may trigger negative consequences
- May still cost resources (FAT already spent)
- Skill usage still counts toward progression

---

## Action Categories

### Combat Actions

Combat actions use this framework with additional rules:

| Action | Skill | TV Source | Special Rules |
|--------|-------|-----------|---------------|
| Melee Attack | Weapon skill | Defender's Dodge/Parry | Physicality damage bonus |
| Ranged Attack | Weapon skill | Fixed (6/8/10/12 by range) + modifiers | Cooldowns, ammo |
| Dodge | Dodge | Attacker's roll | Active defense |
| Parry | Weapon | Attacker's roll | Must be in parry mode |
| Shield Block | Shield | Fixed TV 8 | Absorbs damage |

See [COMBAT_SYSTEM.md](COMBAT_SYSTEM.md) for complete combat rules.

### Movement Actions

Movement within combat:

| Action | Cost | Range | Notes |
|--------|------|-------|-------|
| Free positioning | None | 0-2 (0-4m) | Not an action |
| Sprint | 1 AP + 1 FAT | 3 (9m) | Standard action |
| Full-round sprint | Full round | 5 (25m) | No other actions ([How Long an Action Takes](#how-long-an-action-takes)) |

See [MOVEMENT.md](MOVEMENT.md) for complete movement rules.

### Spell Actions

Spellcasting follows the standard action framework:

| Action | Skill | TV Source | Special Rules |
|--------|-------|-----------|---------------|
| Cast spell | Spell skill | Fixed or opposed | Mana cost, effects |
| Maintain spell | Spell skill | May require checks | Concentration |

*See Magic System documentation for complete spell rules.*

### Skill Actions (Non-Combat)

General skill use outside combat:

| Action Type | Examples | TV Typically |
|-------------|----------|--------------|
| Physical | Climbing, jumping, lifting | Fixed difficulty |
| Mental | Recall, analysis, planning | Fixed difficulty |
| Social | Persuasion, intimidation | Opposed (WIL/INT) |
| Perception | Search, listen, detect | Fixed or opposed (Stealth) |
| Crafting | Create, repair, modify | Fixed by item complexity |
| Knowledge | Lore, identification | Fixed by obscurity |

---

## Action Timing

### Within a Round (Combat)

- Multiple actions allowed, limited by AP
- No initiative: actions happen simultaneously on a timeline of phases around the primary phase; everyone has a regular action at the primary phase (or held later, free); buying back n phases (n × (1 AP + 1 FAT), or 2 AP each) adds an earlier action; each action after the regular one costs 1 AP + 1 FAT (or 2 AP) extra (see [Rounds and Timing](GAME_RULES_SPECIFICATION.md#rounds-and-timing))
- -1 AS penalty after first action
- One-action actions resolve immediately; full-round and longer ones at the end of the round (below)

### How Long an Action Takes

Rocky 2026-12-07. Every action **takes** one of:

| Takes | Examples | When it takes effect | Buying back / forward |
|-------|----------|----------------------|-----------------------|
| **One action** (the default) | An attack, a skill check, a sprint | At once, in its phase | Allowed |
| **Full round** | Lighting a torch, a full-round sprint, resting, a one-round spell | At the end of the round | Not allowed: it must be the character's only action this round |
| **N rounds** | A ritual, a 3-round casting | At the end of its last round | Not in its first round; later rounds are concentration |

**Full round:**

- Refused once the character has acted, bought back time (phase 0) or spent AP this round.
- Declared at the character's regular phase (P, or later if they hold it); its cost is paid then.
- After it, the rest of the character's AP is **held** until the round ends (it comes back in full
  then, as a rest's does): no buying forward, no other paid action.
- It **takes effect at the end of the round**, as a casting time of one round does: the app makes it
  a one-round casting-time concentration ([CONCENTRATION_SYSTEM.md](CONCENTRATION_SYSTEM.md)) that
  carries out the action when it completes.
- **Still allowed** (they cost no AP): free positioning (up to 4 m), passive defense, toggles that
  cost 0 AP, dropping the action.
- **A failed Focus check spoils it** (Rocky 2026-12-08): attacked while defending passively, the
  character makes the usual concentration check (Focus vs the attacker's AV, CONCENTRATION_SYSTEM.md
  "Concentration Checks"), and a failure spoils the action as it breaks any concentration.
- **Active defense spoils it**: a dodge, parry or shield block is still allowed, paid from the held
  AP, and the action fails (no refund), as an active defense breaks concentration. Any other AP-paid
  action is refused while the held AP is held (the player can drop the action first, which spoils it).

**N rounds:** the first round is a full round as above; the action then continues as **casting-time
concentration** for the remaining rounds and takes effect at the end of its last round. In the later
rounds the character's AP recovers as usual, but any action that costs AP, an active defense
included, breaks the concentration and the action fails (CONCENTRATION_SYSTEM.md "Voluntary
Breaking").

**Where it's set** (never a fixed list in code): a skill definition (spells are skills: `Takes`,
`TakesRounds`), an item's use and an item effect's toggle (lighting a torch: a full round), and the
GM's ad hoc actions (Action on the Play page, the GM's character modal). The full-round sprint and
resting are full-round actions under this rule instead of rules of their own.

**Two exceptions** (defaults, see the questions in the PR):

- **Full-round sprint**: the movement *is* the action, so the token moves during the round as it is
  moved; spoiling it (an active defense, a failed Focus check) ends its movement for the round.
- **Rest**: its FAT healing comes at the end of the round anyway; spoiling it drops the healing.

**Built (stage 1, issue #309).** The rule is `GameMechanics/Combat/FullRoundActions.cs`:

- A full-round action is a casting-time concentration of type `FullRoundAction`, 1 round long (N for
  N rounds), whose deferred action is a `FullRoundActionPayload` (kind `Sprint`, `Rest` or `Action`,
  name, rounds, a rest's AP). `CombatService` starts one (`Sprint` with `SprintKind.FullRound`,
  `Rest`, and `TakeLongAction(character, name, rounds, cost)`, which stage 2 wires to the screens):
  refused by `FullRoundActions.Refusal` (can't act; acted, bought back or spent AP this round); it ends
  any other concentration and parry mode, adds the concentration, pays, then holds the rest of the AP
  (`ActionPoints.HoldRestOfRound`).
- It completes inside the effects' end of round (`ConcentrationBehavior.OnExpire`), before the pools
  apply: a rest's FAT goes into the pending pool there, so it starts landing that round. The time
  system logs a generic action as "X's name takes effect" (GM-only for a hidden NPC); a sprint or rest
  says nothing more. Solo play logs it the same way.
- A passive defense makes the usual Focus check against the attacker's AV
  (`CombatService.CheckConcentrationUnderAttack`); a failure spoils it (Rocky 2026-12-08).
- Any removal of the concentration spoils it (a drop, the GM's removal, an active defense, a failed
  Focus check, incapacitation): the held AP comes back (`ActionPoints.ReleaseHeld`), the cost stays spent, the
  action doesn't happen.
- While the AP is held, other AP-paid actions are refused with "X is taking a full-round action
  (Rest): drop it first, which spoils it" (`FullRoundActions.HeldRefusal`, wherever "no AP" was said).
- An active defense may be paid from the held AP (`CombatService.CanPayActiveDefense`; `DefenseOptions`
  counts it). In a targeted exchange the AP is taken from the hold when the defense locks in
  (`TargetingDefenderData.PaidFromHeldAP`), and the action is spoiled when the exchange resolves (an
  active defense breaks concentration then); a called-off defense's refund goes back to the hold. The
  Play page's local Defend screen spoils it at once, after its usual confirmation
  (`CombatService.SpoilFullRoundActionForDefense`).
- The round timeline shows who is taking one and until when (`TableCharacterInfo.FullRoundAction`,
  `FullRoundUntil`: "until the end of the round", "round 2 of 3, until the end of round 3"); the
  concentration indicator says the same, with its Drop button.
- On the battle map, a token whose full-round sprint was spoiled moves no further that round.

Defaults taken in stage 1 (questions on the PR): a rest, like a full-round sprint, ends any other
concentration (a post-use one with its interruption penalty); End Combat gives the held AP back
(`ClearRoundState`) while the concentration runs on and completes at the next round or time skip; a
rest or sprint taken before this was deployed keeps the old way (AP held, no concentration) until the
round ends.

**Built (stage 2, issue #309): the settings.** `ActionTakes` (`Threa.Dal/Dto/ActionTakes.cs`: OneAction,
FullRound, Rounds) and its rounds are stored in the JSON documents, so no migration: anything stored before
takes one action. `ActionDuration.Rounds(takes, rounds)` turns a setting into the rounds a full-round action
runs (0 one action, 1 a full round, N; N rounds is 2 or more, `ActionTakesRule`).

- **Skill definitions**: `Skill.Takes`/`TakesRounds`, set in the GM's skill editor ("Using it takes"). A
  skill that takes a full round or longer has no pre-use concentration (`SkillDefinitionEdit` refuses both:
  its rounds are that concentration), nor a combat or medical skill (attacks and treatment don't honor it, so
  those take one action). A check reads it from the definition (`SkillCheckContext.TakesRounds`,
  `TakesRoundsOf`: a learned, chip-granted or untrained skill alike). `CombatService.UseSkill` then starts a
  full-round action of kind `Check` (refusals from `SkillCheckRefusal`, `FullRoundActions.Refusal`) carrying
  the roll as set up (`FullRoundActionPayload.Check`, a `SkillUsePayload`: TV, boost, multiple-action
  penalty, light), and it is rolled when it completes, as a completed pre-use concentration is
  (`CombatService.CompleteFullRoundCheck`: the AS as it stands then; "Alia's Ritual, takes effect: AS 10 +
  4dF+ (+2) = 12 vs TV 8, success (SV +4)"; kept in `LastConcentrationCheck` for an NPC agent).
- **An item's use**: `ItemTemplate.UseTakes`/`UseTakesRounds` (the item editor's Basic tab, "Using it
  takes"). `ItemActivationService` starts a full-round action of kind `ItemUse`; the On Use effects apply,
  and a consumable is used up, when it completes.
- **An item effect's toggle**: `ItemEffectDefinition.ToggleTakes`/`ToggleTakesRounds` (the item effect
  dialog, "Switching it on takes"; lighting a torch: a full round). It applies to switching **on**;
  switching off is always at once. The toggle's AP (`ToggleApCost`) is paid when it starts, still not as an
  action, but it is a full-round action: refused after acting or spending AP this round, it ends
  concentration, holds the round, and the effect comes on (a fuel light timed by its fuel then) when it
  completes (kind `ItemToggle`).
- **The GM's ad hoc actions**: the Action screen (the Play page and the GM's character modal) takes a name
  and how long it takes. With an attribute it is an attribute check rolled when it completes
  (`CombatService.CheckAttribute` with `takesRounds` and a name); with no attribute ("No roll") it simply
  takes effect (`TakeLongAction`).
- **Completion**: `FullRoundActionCompleter.CompleteAsync` carries out a completed full-round action, for
  the time system (`TimeAdvancementService`, logged at the table, a hidden NPC's GM-only) and solo play: a
  plain action takes effect, a check is rolled, an item use or toggle happens
  (`ItemActivationService.CompleteAsync`, which checks the item again: gone, no longer the character's, no
  longer equipped, already on, out of fuel: "X's Use Healing salve is done, but not carried out: the item no
  longer exists."). A sprint or a rest says nothing more.
- **Screens and the agent**: Use Skill shows "Takes: a full round: rolled at the end of the round" and a
  Begin button, with the refusal under it; Activate shows the switch-on time and asks before ending
  concentration; the inventory's Use button names it. The NPC agent sees it (`get_npc` skills'
  `TakesRounds`, `get_inventory`'s `UseTakesRounds` and each toggle's `OnTakesRounds`), its proposals say
  "taking a full round", and `use_skill`, `use_item` and `toggle_effect` go through the same services.

### Outside Combat

- Actions still cost AP/FAT (if tracking)
- Time taken varies by action complexity
- May skip AP tracking for routine activities

### Cooldowns

Some actions have cooldowns before they can be repeated:

| Cooldown Type | Examples |
|---------------|----------|
| Instant | Most melee attacks, movement |
| Skill-based | Ranged weapons (by skill level) |
| Fixed | Aim (1 round), some spells |
| Prep-required | Loading, readying |

See [TIME_SYSTEM.md](TIME_SYSTEM.md) for cooldown mechanics.

### Called Rolls

The GM often asks one or more characters for a quick roll ("everyone make a Focus roll"). In the app the GM
**calls for a roll** (design/CALLED_ROLLS.md); the rules are Rocky's (2026-12-10):

- **It isn't an action.** No base cost, no multiple-action penalty, not counted as an action, and it doesn't
  end concentration (or parry mode).
- **Boosts as normal**: 1 AP or 1 FAT per +1 AS, mixed freely, paid as a cost that isn't an action.
- The roll is `AS + boost + 4dF+` vs the GM's TV (none: the GM judges the total). The AS is the skill's
  (a skill the character hasn't learned at level 0, attribute − 5) or the attribute's.
- **No concentration skills**: a skill with pre-use or post-use concentration, or one that takes a full round
  or longer, can't be called. A called roll never starts or ends concentration. A medical skill's post-use rounds
  are its treatment time, not concentration for a check, so a medical skill can be called (a plain check with it
  starts nothing).
- **Dead or passed-out characters are skipped.**
- **The GM can hide the TV**: players then see their dice and total, not the TV or SV.
- An NPC's agent answers for its NPC, boost included, without the GM's approval. The GM may roll for an NPC
  (with a boost paid from the NPC) or for a player's character whose player isn't there (never with a boost).
- The battle map's light doesn't change a called roll: the GM sets the TV with the conditions in mind.

---

## App Implementation

### Action Trigger Flow

When a user clicks on a skill:

1. **Identify action type** from skill definition
2. **Check resources** (AP, FAT, mana if applicable)
3. **Gather modifiers** (effects, equipment, wounds)
4. **Prompt for target** if needed
5. **Prompt for boosts** (optional AP/FAT spending)
6. **Calculate AS** with all modifiers
7. **Roll 4dF+** (automated)
8. **Determine TV** (automated or prompt)
9. **Calculate SV** 
10. **Lookup result** from appropriate table
11. **Apply effects** (update character state)
12. **Deduct costs** (AP, FAT, ammo, etc.)
13. **Log for progression** (skill usage event)

### Skill Definition Requirements

Each skill needs:

```
SkillId: unique identifier
Name: display name
RelatedAttribute: STR, DEX, END, INT, ITT, WIL, PHY
ActionType: Attack, Defense, Spell, Social, Craft, Perception, etc.
DefaultTV: fixed TV or "Opposed"
OpposedSkill: if opposed, which skill defends
CooldownType: None, SkillBased, Fixed, PrepRequired
CooldownValue: seconds or rounds
Takes: OneAction, FullRound, Rounds (How Long an Action Takes)
TakesRounds: for Rounds, how many (2 or more)
ResultTable: which table to use for SV lookup
AppliesPhysicalityBonus: bool (for melee/thrown)
RequiresTarget: bool
RequiresLineOfSight: bool
ManaCost: for spells
```

### UI Considerations

- Display calculated AS before rolling
- Show breakdown of modifiers
- Allow boost spending before confirming
- Display roll animation
- Show TV comparison
- Display SV and result interpretation
- Summarize effects applied

---

## Examples

### Example 1: Sword Attack

1. **Declare**: Attack goblin with sword
2. **Cost**: 1 AP + 1 FAT
3. **Modifiers**: Second attack (-1 AS), no boosts
4. **AS**: STR 12 + Swords 4 - 5 - 1 = 10
5. **Roll**: 10 + 4dF+ (+2) = 12
6. **TV**: Goblin dodges: 8 + 4dF+ (-1) = 7
7. **SV**: 12 - 7 = 5
8. **Result**: Consult damage table for SV 5
9. **Effects**: Roll damage dice, apply to goblin

### Example 2: Persuasion

1. **Declare**: Persuade guard to let us pass
2. **Cost**: 1 AP + 1 FAT
3. **Modifiers**: Boost +2 (spend 2 FAT)
4. **AS**: PHY 11 + Persuasion 3 - 5 + 2 = 11
5. **Roll**: 11 + 4dF+ (+1) = 12
6. **TV**: Guard's Focus: 9 + 4dF+ (0) = 9
7. **SV**: 12 - 9 = 3
8. **Result**: Standard success - guard is convinced
9. **Effects**: Guard allows passage

### Example 3: Crafting

1. **Declare**: Craft iron dagger (Moderate difficulty)
2. **Cost**: 1 AP + 1 FAT (per attempt/hour)
3. **Modifiers**: Good tools (+1), workshop (+1)
4. **AS**: INT 10 + Blacksmithing 5 - 5 + 2 = 12
5. **Roll**: 12 + 4dF+ (+3) = 15
6. **TV**: Fixed 8 (Moderate)
7. **SV**: 15 - 8 = 7
8. **Result**: Excellent success - high quality dagger
9. **Effects**: Create dagger with quality bonus

---

## Related Documents

- [ACTION_POINTS.md](ACTION_POINTS.md) - AP calculation, costs, recovery
- [COMBAT_SYSTEM.md](COMBAT_SYSTEM.md) - Combat-specific action rules
- [MOVEMENT.md](MOVEMENT.md) - Movement action rules
- [TIME_SYSTEM.md](TIME_SYSTEM.md) - Rounds, cooldowns, timing
- [EFFECTS_SYSTEM.md](EFFECTS_SYSTEM.md) - Effects applied by actions
- [GAME_RULES_SPECIFICATION.md](GAME_RULES_SPECIFICATION.md) - Dice mechanics, damage tables
