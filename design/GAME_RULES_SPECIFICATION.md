# Threa - Game Rules Specification

## Overview

This document defines the core game mechanics and rules for the Threa tabletop role-playing game system. These rules are used by the Threa TTRPG Character Sheet Assistant to help players manage their characters, calculate derived values, and resolve game mechanics during tabletop play.

---

## Characters and NPCs

All game mechanics in this specification apply equally to:

- **Player Characters (PCs)**: Owned and controlled by players
- **Non-Player Characters (NPCs)**: Owned and controlled by the Game Master

An NPC is mechanically identical to a Character - same attributes, skills, health pools, effects, combat resolution, and all other systems. The only distinction is ownership and control. In the application, NPCs are Characters with an `IsNPC` flag set to true, owned by the GM's user account.

---

## Core Dice Mechanics

Threa uses a **4dF (Fudge/Fate Dice)** system as the foundation for all skill checks, combat resolution, and random events. This provides consistent, predictable probability curves that favor average results while still allowing for dramatic successes and failures.

### Fudge Dice (dF) Properties

- **6-sided dice** with special faces:
  - **2 "+" sides**: Positive result (+1 each)
  - **2 "-" sides**: Negative result (-1 each)
  - **2 blank sides**: Neutral result (0 each)
- **4dF roll range**: -4 to +4 (bell curve distribution)
- **Average result**: 0 (most common outcome)
- **Probability distribution**: Heavily weighted toward 0, with decreasing probability for extreme results

### Skill Check Resolution

- **Skill Check Formula**: `Character Skill + 4dF+ vs. Target Number or Opposing Skill + 4dF+`
- **Combat Resolution**: `Attack Skill + 4dF+ vs. Defense Skill + 4dF+`
- **Difficulty Modifiers**: Applied as bonuses/penalties to the target number
- **Margin of Success**: Difference between final results determines outcome quality

### Dice Roll Notation

- **4dF**: Standard fudge dice roll (no exploding mechanics)
- **4dF+**: Exploding fudge dice roll (uses exploding mechanics described below)

### Exploding Dice Mechanics

For dramatic moments and critical situations, some rolls use **exploding dice** rules (denoted as **4dF+**):

- **+4 Result (Maximum Success)**:
  - Roll 4dF again, but **only count the "+" results**
  - Add these additional "+" results to the total
  - Continue rolling if another +4 is achieved (rare but possible)

- **-4 Result (Critical Failure)**:
  - Roll 4dF again, but **only count the "-" results**
  - Add these additional "-" results to the total (making failure worse)
  - Continue rolling if another -4 is achieved

### When Exploding Dice Apply

- **Combat**: Critical hits and fumbles use **4dF+** exploding mechanics
- **High-Stakes Skill Checks**: Important story moments, dangerous actions use **4dF+**
- **Spell Casting**: Particularly powerful or risky magic uses **4dF+**
- **Crafting**: When attempting masterwork items or using rare materials uses **4dF+**
- **Social Encounters**: Dramatic persuasion, intimidation, or deception attempts use **4dF+**
- **Routine Non-Skill Rolls**: Only pure random events may use non-exploding **4dF**; all skill-driven actions use **4dF+**

### Examples

- **Standard Combat**: Sword skill 12 + **4dF+** (+1) = 13 vs. Dodge skill 10 + **4dF+** (-1) = 9. Attack succeeds by 4.
- **Exploding Success**: Fire Bolt skill 8 + **4dF+** (+4) = 12, then exploding roll 4dF yields 2 more "+" = 14 total. Devastating magical attack!
- **Exploding Failure**: Lockpicking skill 6 + **4dF+** (-4) = 2, then exploding roll 4dF yields 2 more "-" = 0 total. Lock mechanism jams permanently.

---

## Attribute System and Species Modifiers

### Base Attribute Calculation

All characters start with eight core attributes that serve as the foundation for all derived skills and secondary statistics. These attributes are calculated using the 4dF system combined with species-specific modifiers.

#### Human Baseline (Default Species)

For Humans, all seven attributes are calculated as:
**Attribute Value = 4dF + 10**

This gives each Human attribute an average value of **10**, with the following probability distribution:

- **Range**: 6-14 (possible values)
- **Average**: 10 (most common result)
- **Distribution**: Bell curve weighted toward 10, with decreasing probability for extreme values

#### Core Attributes

All characters possess these eight core attributes:

1. **Physicality (STR)** - Physical strength and power
2. **Dodge (DEX)** - Agility and evasion ability
3. **Drive (END)** - Endurance and stamina
4. **Reasoning (INT)** - Intelligence and logical thinking
5. **Awareness (ITT)** - Intuition and perception
6. **Focus (WIL)** - Willpower and mental concentration
7. **Influence (PHY)** - Physical beauty and attractiveness
8. **Bearing (SOC)** - Social standing and presence

### Species Attribute Modifiers

Each non-Human species applies specific modifiers to the base Human attribute calculation during character creation, creating distinct racial advantages and disadvantages:

#### Available Species and Modifiers

- **Human**: No modifiers (baseline)
  - All attributes: 4dF + 10

- **Elf**: Intellectual and agile, but physically delicate
  - **Reasoning (INT)**: 4dF + 11 (+1 modifier to attribute)
  - **Physicality (STR)**: 4dF + 9 (-1 modifier to attribute)
  - All other attributes: 4dF + 10

- **Dwarf**: Strong and resilient, but less agile
  - **Physicality (STR)**: 4dF + 11 (+1 modifier to attribute)
  - **Dodge (DEX)**: 4dF + 9 (-1 modifier to attribute)
  - All other attributes: 4dF + 10

- **Halfling**: Quick and perceptive, but physically weak
  - **Dodge (DEX)**: 4dF + 11 (+1 modifier to attribute)
  - **Awareness (ITT)**: 4dF + 11 (+1 modifier to attribute)
  - **Physicality (STR)**: 4dF + 8 (-2 modifier to attribute)
  - All other attributes: 4dF + 10

- **Orc**: Physically powerful and enduring, but less intelligent and social
  - **Physicality (STR)**: 4dF + 12 (+2 modifier to attribute)
  - **Drive (END)**: 4dF + 11 (+1 modifier to attribute)
  - **Reasoning (INT)**: 4dF + 9 (-1 modifier to attribute)
  - **Bearing (SOC)**: 4dF + 9 (-1 modifier to attribute)
  - All other attributes: 4dF + 10

### Species Size

A species has a size (Rocky 2026-12-08; design/BATTLE_MAP.md "Decisions on #293", "Token size"): Tiny, Small,
Medium, Large or Huge, **Medium by default**, set in the species editor. Every species above is Medium (a GM can
change one; Halflings are left Medium until someone decides otherwise). The size gives:

| Size | Target size TV modifier (ranged attacks on it) | Battle map footprint |
|------|-----------------------------------------------|----------------------|
| Tiny | +2 | 0.5 m |
| Small | +1 | 0.75 m |
| Medium | 0 | 1 m |
| Large | -1 | 2 m |
| Huge | -2 | 3 m |

The modifier is filled in on the character's defense against a ranged attack, with a battle map or without, and
can be changed there like the other conditions (COMBAT_SYSTEM.md "Target Value Modifiers"). The GM can size one
token on the map by hand; that changes its footprint, not the TV modifier.

### Attribute Usage and Relationships

#### Direct Attribute Effects

While all action resolution uses skills rather than raw attributes, attributes serve several critical functions:

1. **Skill Starting Values**: Many skills begin with a base value derived from related attributes
2. **Health Calculations**: Primary and secondary health pools are calculated from attributes
3. **Skill Advancement Modifiers**: Higher attributes may provide learning bonuses for related skills
4. **Equipment Requirements**: Some items may require minimum attribute thresholds
5. **Skill Caps**: Attributes may influence the maximum potential of related skills

#### Health Pool Calculations

- **Fatigue (FAT)**: (END + WIL) - 5
  - Represents stamina, exhaustion, and non-lethal damage capacity
  - **Low fatigue effects** (judged on FAT as it stands: pending damage and healing count once the end of a round has applied them, not before):
    - **FAT = 3**: At the end of each round, must pass a Focus skill check (AS + 4dF+) against target value (TV) 5 or pass out
    - **FAT = 2**: At the end of each round, must pass a Focus skill check against TV 7 or pass out
    - **FAT = 1**: At the end of each round, must pass a Focus skill check against TV 12 or pass out
    - **FAT = 0**: When FAT drops to 0 or below, any excess FAT damage spills into VIT and the character also suffers 2 Vitality damage; they cannot perform actions until FAT recovers above 0. If FAT is **already 0**, further FAT damage has no effect (no overflow, no extra 2 VIT). The excess includes FAT damage still pending (e.g. FAT 3 taking 5 damage costs 2 + 2 = 4 VIT). Spending the last FAT on an action's cost counts as dropping to 0, and that VIT damage is taken **at once**, not through the pending pool (e.g. FAT 1 paying 1 AP + 1 FAT: FAT 0 and VIT down 2 immediately). At FAT 0 a character can't take any action, even one paid with 2 AP; only passive defense and resting
- **Vitality (VIT)**: (STR × 2) - 5
  - Represents life force and lethal damage capacity
  - Baseline recovery restores 1 VIT every hour when the character is alive (VIT > 0)
  - **Low vitality effects** (judged on VIT as it stands: pending damage and healing count once the end of a round has applied them, not before):
    - **VIT = 4**: Fatigue recovery slows to 1 point per minute
    - **VIT = 3**: Fatigue recovery slows to 1 point every 30 minutes; at the end of each round, a Focus skill check (AS + 4dF+) against TV 7 or pass out
    - **VIT = 2**: Fatigue recovery slows to 1 point per hour; at the end of each round, a Focus skill check against TV 12 or pass out
    - **VIT = 1**: Fatigue recovery halts entirely and the character passes out (cannot perform actions)
    - **VIT = 0**: The character dies (see "Death and the chronicle")
- **Passing out and coming to** (checked at the end of each round, after the round's pending damage and healing are applied):
  - A conscious character at FAT 0 or VIT 1 passes out. At FAT 3 to 1 or VIT 3 or 2 they roll Focus to stay conscious; with both FAT and VIT low, **one roll against the higher TV**. A failed roll: they pass out
  - A passed-out character **can't take actions** (passive defense only) until they come to. Between rounds they keep their AS penalties from low FAT and VIT, as everyone does
  - A passed-out character **comes to** at the end of a round once FAT and VIT are both 4 or more. Until then, each round they roll Focus at the same TV, and a success brings them round; at FAT 0 or VIT 1 they can't
  - The GM can knock a character out or bring them round at any time. **A GM knock-out lasts until the GM brings them round**: the automatic come-to rules above don't apply to it
  - A time skip (minutes or more) is simulated as the rounds it covers (TIME_SYSTEM.md "Time Skips Are Simulated Rounds"): the same checks, each when it happens
- **Death and the chronicle**:
  - A character dies when VIT reaches 0, checked at the end of each round (a time skip simulates its rounds) once the round's pending damage and healing have been applied. The game time of death is recorded (a death during a time skip is dated when it happens)
  - **No overflow wounds** (Rocky 2026-12-22): when damage takes VIT to 0 or below, VIT stops at 0 and **no overflow wounds are added** - the wounds the hits themselves dealt stay. This holds for every path that applies VIT damage: the round's pending pool, VIT damage taken at once (the FAT-0 spill, fixed damage). A character who is dying does not collect wounds from the damage that kills them
  - A dead character can't act and **can't defend: attacks hit** (the TV stands, but the SV is at least 0). They don't recover, their effects don't tick, they don't pass out or come to, and they're out of the round timeline (no calls, no phase P)
  - **Attacking the downed is a choice** (Rocky 2026-12-22): nothing refuses an attack on a character who is dead or incapacitated - a player, the GM or an NPC agent may choose to go on attacking one (from any distance, in the heat of battle, they probably can't tell the difference)
  - The GM can **revive** a dead character (a spell, tech, divine favour): they come back at VIT 1 with no VIT damage pending, so they can't act and pass out at the end of the round until healed. The GM chooses each time whether the revival also heals their wounds and damaging effects (poison, disease, anything dealing damage over time); if not, those stay and may kill them again. In **local play** (no table, so no GM) the character's owner can revive them, with the same choice
  - Every character keeps a **chronicle** of important events in game time: birth (from the birth date), first played (first joined a table, with their age then), each death and each revival (with how), and more kinds later. Characters who had already played before the chronicle existed get no "first played" (their first game isn't known)
- **Low-pool attribute penalties**: low pools also lower every attribute used in an ability score
  (applied to the attribute, so to every AS built on it). Two graded scales that add up:

  | Current FAT | Attribute | | Current VIT | Attribute |
  |---|---|---|---|---|
  | 0 or less | counts as 0 | | below 4 | -6 |
  | 1 | -4 | | 4-5 | -4 |
  | 2-3 | -2 | | 6+ | none |
  | 4-5 | -1 | | | |
  | 6+ | none | | | |

#### Death and Resurrection (Future)

*Future implementation: Define mechanics for bringing characters back to life after VIT reaches 0. Consider spell requirements, time windows, resurrection penalties, and item-based resurrection.*

#### Skill Relationship Examples

- **Weapon Skills**: May use Physicality for damage bonuses and weapon requirements
- **Dodge Skill**: Starts with base value influenced by Dodge attribute
- **Spell Skills**: Different spells may have attribute relationships (Fire Bolt with Focus, etc.)
- **Social Skills**: Bearing influences persuasion, intimidation, and leadership abilities
- **Crafting Skills**: Reasoning affects complex crafting and blueprint understanding

### Character Creation

During character creation:

1. **Species Selection**: Player chooses species, which determines attribute modifiers
2. **Attribute Rolling**: Roll 4dF for each attribute and apply species modifiers to the base
3. **Health Calculation**: Fatigue and Vitality are automatically calculated from final attribute values
4. **Starting Skills**: Core attribute skills are set to their calculated attribute values
5. **Skill Point Allocation**: Player receives bonus skill points to distribute among learned skills

Adjusting attributes:

- During creation the player may move points between attributes: the total of the base values stays
  what was rolled, and each base value stays within 6-14 (what 10 + 4dF can roll). NPCs and NPC
  templates are the GM's and may go beyond that range (a monster's STR 18).
- Once the character is activated, its player can't change or reroll its attributes. A game master
  or administrator still can (the GM's character sheet), without the creation range or the fixed total.

---

## Skill System

### Skill System Architecture

- **Core Attribute Skills** (all characters start with these):
  - Physicality (STR) - physical strength and power
  - Dodge (DEX) - agility and evasion
  - Drive (END) - endurance and stamina
  - Reasoning (INT) - intelligence and logic
  - Awareness (ITT) - intuition and perception
  - Focus (WIL) - willpower and concentration
  - Influence (PHY) - physical beauty and attractiveness
  - Bearing (SOC) - social standing and presence

- **Health System**:
  - **Fatigue (FAT)**: Calculated as (END + WIL) - 5, represents stamina and exhaustion
    - Baseline recovery restores 1 FAT every 3 seconds outside of pending damage application
  - **Vitality (VIT)**: Calculated as (STR × 2) - 5, represents physical health and life force
  - Both FAT and VIT track current values that can be reduced by damage and restored by rest/healing
  - Death occurs when VIT reaches 0; unconsciousness when FAT reaches 0
  - **Pending Damage/Healing System**:
    - Each character has pending FAT and VIT pools that accumulate damage/healing
    - Positive pending values represent damage to be applied over time
    - Negative pending values represent healing to be applied over time
- **Drive Action**: Characters with Drive ability scores (AS) of 8 or higher can perform a Drive action to trade vitality for fatigue recovery. The action rolls a Drive skill check against TV 8 and, on success, queues 1 point of pending VIT damage and FAT healing equal to `AS - TV + 2`.
  - Every 3 seconds, half the pending pool value is applied to current health (rounded to ensure pools reach zero)
    - This creates a gradual damage/healing effect rather than instant application

- **Weapon Skills** (learned through practice):
  - Swords, Axes, Maces, Polearms, Bows, Crossbows, Throwing, etc.

- **Individual Spell Skills** (each spell is its own skill):
  - Fire Bolt, Heal, Lightning Strike, Invisibility, etc.
  - Organized by magic schools for mana management

- **Mana Recovery Skills** (per magic school):
  - Fire Mana Recovery, Healing Mana Recovery, etc.
  - Determines how quickly mana regenerates for that school

- **Crafting Skills**:
  - Blacksmithing, Alchemy, Carpentry, Cooking, etc.

### Practice-Based Progression

- Skills improve through actual use (practice-based advancement)
- No traditional "experience points" or "levels"
- Skill advancement rates vary by skill type and difficulty
- Actions are resolved through skill checks, never direct attribute use
- Higher skills unlock advanced techniques and abilities

---

## Skill Progression Mechanics

### Usage-Based Advancement System

All skills advance through actual usage rather than traditional experience points. Each skill tracks usage events and converts them into skill level increases based on that skill's individual progression parameters.

### Base Cost and Multiplier System

Each skill is defined with two key progression parameters:

1. **Base Cost**: The number of usage events required to advance from level 0 to level 1
2. **Multiplier**: A real number that compounds the cost for each subsequent level

#### Cost Calculation Formula

The number of usage events required to advance from level N to level N+1 is calculated as:

Cost (N → N+1) = Base Cost × (Multiplier^N)

Where:

- **Base Cost**: Skill-specific starting difficulty (typically 10-100 usage events)
- **Multiplier**: Progression difficulty scaling (typically 2.0-3.5)
- **N**: Current skill level

### Skill Category Progression Parameters

Different categories of skills have distinct progression parameters reflecting their learning difficulty. **Game Balance Note**: Skills are not intended to progress significantly beyond level 10, as each level represents a substantial improvement. Progression becomes prohibitively expensive after level 5 to maintain balanced gameplay.

#### Core Attribute Skills

- **Base Cost**: 15 (easy to improve early attributes)
- **Multiplier**: 2.5 (becomes very expensive after level 5)
- **Rationale**: Fundamental abilities that see frequent use but become exponentially harder to master

#### Weapon Skills

- **Base Cost**: 25 (moderate starting difficulty)
- **Multiplier**: 2.2 (steep progression curve after early levels)
- **Rationale**: Combat skills require practice but become extremely difficult to master beyond competent levels

#### Individual Spell Skills

- **Base Cost**: Variable by spell complexity
  - **Cantrips** (Basic spells): 20, Multiplier 2.0
  - **Standard spells**: 40, Multiplier 2.3
  - **Advanced spells**: 80, Multiplier 2.8
  - **Master spells**: 150, Multiplier 3.5
- **Rationale**: Magic mastery scales dramatically with spell power and complexity; high-level spells should be extremely rare

#### Mana Recovery Skills

- **Base Cost**: 30 (moderate starting investment)
- **Multiplier**: 2.1 (steady but steep improvement)
- **Rationale**: Magical stamina training follows consistent progression patterns but plateaus quickly

#### Crafting Skills

- **Base Cost**: 35 (requires sustained practice)
- **Multiplier**: 2.4 (becomes quite difficult to master)
- **Rationale**: Craftsmanship demands both repetition and increasingly refined technique

#### Social Skills

- **Base Cost**: 20 (natural social interaction provides frequent practice)
- **Multiplier**: 2.0 (personality development has diminishing returns)
- **Rationale**: Basic social skills develop naturally but mastery requires dedicated effort

### Example Progression Costs

**Weapon Skill** (Base Cost: 25, Multiplier: 2.2):

- Level 0→1: 25 uses
- Level 1→2: 55 uses (25 × 2.2¹)
- Level 2→3: 121 uses (25 × 2.2²)
- Level 3→4: 266 uses (25 × 2.2³)
- Level 4→5: 585 uses (25 × 2.2⁴)
- Level 5→6: 1,287 uses (25 × 2.2⁵) - **Extremely expensive**

**Core Attribute** (Base Cost: 15, Multiplier: 2.5):

- Level 0→1: 15 uses
- Level 1→2: 38 uses (15 × 2.5¹)
- Level 2→3: 94 uses (15 × 2.5²)
- Level 3→4: 234 uses (15 × 2.5³)
- Level 4→5: 586 uses (15 × 2.5⁴)

### Usage Event Types and Values

Not all skill usage generates the same advancement potential:

1. **Routine Use** (1.0x multiplier): Standard skill application under normal conditions
2. **Challenging Use** (1.5x multiplier): Skill use under difficult circumstances or against higher-level opposition
3. **Critical Success** (2.0x multiplier): Exceptional skill performance (exploding dice results)
4. **Teaching Others** (0.8x multiplier): Instructing other players provides modest skill advancement
5. **Training Practice** (0.5x multiplier): Deliberate practice in safe conditions (slower but guaranteed advancement)

### Skill Level Ranges and Meaning

- **Levels 1-3**: **Novice** - Learning fundamentals, frequent advancement possible
- **Levels 4-5**: **Competent** - Reliable skill use, moderate advancement rate
- **Levels 6-7**: **Expert** - Advanced techniques available, very slow advancement
- **Levels 8-10**: **Master** - Exceptional ability, extremely rare to achieve
- **Levels 11+**: **Legendary** - Mythical skill levels, virtually impossible without extraordinary circumstances

### Untrained Skills

A skill the character hasn't learned is used at **level 0**, so its AS is the attribute - 5:

```
AS = Attribute + Skill Level - 5 + Modifiers
Untrained AS = Attribute + 0 - 5 + Modifiers
```

This applies to every skill an action calls for: a weapon's skill when attacking or parrying, and
the Shield and Armor skills when blocking or absorbing.
The eight standard skills are always available to check (the Play page's skill tiles): an unlearned
one is checked at level 0 on its attribute, e.g. Bearing at SOC - 5.

---

## Combat System

### Core Combat Mechanics

Combat uses a skill-based resolution system built on the 4dF+ dice mechanic. All combat actions consume Fatigue (FAT), creating a natural pacing mechanism where characters tire from extended fighting.

**AP refills when combat starts and when it ends** (Rocky, 2026-12-22): every character at the
table, players and NPCs alike, refills to Max AP (`Available = max(Available, Max)` — a surplus
above Max is kept), and the round state is cleared. A new character (and an NPC spawned from a
template) also starts at full AP. See [ACTION_POINTS.md](ACTION_POINTS.md#starting-action-points).

#### Rounds and Timing

A round is 3 seconds. Everything in a round happens **simultaneously**: there is no initiative order. Instead, each round is a timeline of **phases** around the **primary phase** (P):

`... P-2, P-1, P, P+1, P+2 ...`

Characters in the same phase act simultaneously. Earlier phases resolve before later ones.

**Regular action:** every character gets one action at its normal cost in **P**, or in **any later phase** if they choose to hold it. Holding is free, and a character may also not act at all.

**Buying back (an earlier action):** in **phase 0**, before the timeline starts, all characters declare at the same time whether they buy back time; nobody raises in answer to someone else. **Buying back n phases** costs **n × (1 AP + 1 FAT)** on top of the action (each 1 AP + 1 FAT can be paid as 2 AP), and gives the character an action at **P−n**. They still have their regular action at P (or later). A character can buy back as far as they have the AP and FAT to pay for.

**Buying forward (more actions):** after their regular action, a character can take more actions in the round, each in a **later phase** than their previous one. Each costs **1 AP + 1 FAT (or 2 AP) on top of** the action's own cost.

**The GM runs the timeline:** the GM calls for buy-backs (phase 0), plays each bought-back phase and then P, and after P calls for buy-forwards before each later phase: everyone declares at the same time whether they act in it, with a held regular action or a bought-forward one. The GM ends the round when nobody acts further (the steps are in [TIME_SYSTEM.md](TIME_SYSTEM.md#the-round-timeline)).

**Paying with AP:** as with every action cost, any 1 AP + 1 FAT here can be paid as **2 AP** instead.

**Multiple-action penalty:** every action after a character's first in the round takes **−1 AS**, however it was bought (not cumulative, see [Multiple Actions](COMBAT_SYSTEM.md#multiple-actions-per-round)).

**Actions that take a round or longer** (Rocky 2026-12-07; details in [ACTIONS.md](ACTIONS.md#how-long-an-action-takes)): most actions are **one action**, but some take the **full round** (lighting a torch, a full-round sprint, resting, some spells) or **several rounds** (a ritual, a long casting).

- A full-round action must be the character's **only action this round**: it can't be taken after they have acted, bought back time or spent AP this round, and once taken they can't buy forward or take another action.
- It **takes effect at the end of the round**. A longer one takes effect at the end of its last round, with the character concentrating meanwhile ([CONCENTRATION_SYSTEM.md](CONCENTRATION_SYSTEM.md)).
- **Free things are still allowed**: free positioning, passive defense, toggles that cost no AP, dropping the action.
- **Defending actively spoils it**: a character may still dodge, parry or block (paying for it as usual), but the full-round or longer action then fails and its cost isn't refunded. So does any other action that costs AP.

The round ends when nobody wants to act in any later phase, or nobody has the AP to. Then end-of-round processing runs (see [TIME_SYSTEM.md](TIME_SYSTEM.md)).

Example: Kara buys back 2 phases (2 AP + 2 FAT) and attacks at P−2. The ogre attacks at P. The goblin holds its regular action and attacks at P+1. Kara also takes her regular action at P+1, at normal cost but −1 AS, since it's her second action. Bram attacks at P, then again at P+2 by buying forward: 1 AP + 1 FAT on top of the attack, at −1 AS.

- Buying back is worth it when acting first matters: getting a shot off before the target reaches cover, or moving out of reach before an attack lands. Holding is worth it to see what others do first.
- Buying back time is not itself an action; the action it buys is.
- Defending is a reaction, not an action on the timeline: a character defends when attacked, in whatever phase the attack comes (an active defense still costs 1 AP + 1 FAT, or 2 AP).

#### Attack and Defense Resolution

**Attack Value (AV)**: For all attacks, the attacker rolls:

- **AV = Ability Score (AS) + 4dF+**
- The exploding dice mechanic (4dF+) automatically applies to all attack rolls

**Success Value (SV)**: The margin of success or failure:

- **SV = AV - TV (Target Value)** (a ranged hit deals half of it, see Ranged Combat)
- SV ≥ 0 indicates a successful attack
- Higher SV values result in more damage
- SV < 0 indicates a failed attack
- SV ≤ -3 triggers negative consequences (see Result Value System)

#### Melee Combat

**Attacking**: A melee attack is an action with the standard cost, **1 AP + 1 FAT (or 2 AP)**, and uses the weapon's associated skill.

- Attacker rolls: **Weapon Skill AS + 4dF+** = AV
- If the defender is not surprised and has FAT > 0, they automatically defend

**Defending**: The defender uses their Dodge (DEX) skill.

- Defender rolls: **Dodge AS + 4dF+** = TV
- An active defense costs the standard action cost, **1 AP + 1 FAT (or 2 AP)**. A passive defense costs nothing (see [Defense Options](COMBAT_SYSTEM.md#defense-options))
- If the attack succeeds (AV ≥ TV), armor still absorbs damage (a shield only when the defense was a shield block)

**Parry**: A character can parry with their melee weapon's skill (its current AS) instead of Dodge, in one of two ways (see [Active Defense: Parry](COMBAT_SYSTEM.md#active-defense-parry)):

- **As an action**: 1 AP + 1 FAT (or 2 AP) for that parry, like a dodge
- **In parry mode**: entering it is an action (1 AP + 1 FAT, or 2 AP); after that, each parry costs nothing and isn't an action. A boost on a parry is always paid
- Parry only works against melee attacks (not ranged)
- Character must meet minimum skill level to use the equipped weapon (not enforced yet)
- Parry mode ends when the character takes another action (pays for it; opening one and cancelling doesn't count)

**Dual Wielding**: Attacking with both weapons costs **2 AP + 2 FAT (or 4 AP)** total.

- Primary hand attacks normally: **Weapon Skill AS + 4dF+**
- Off-hand attacks at penalty: **Weapon Skill AS - 2 + 4dF+**

#### Ranged Combat

**Range Categories**:

- **Range 0**: Melee only
- **Range 1**: Short range (same room/area)
- **Range 2**: Long range (adjacent area)

**Ranged Attack Resolution**:

- Attacker rolls: **Ranged Weapon Skill AS + 4dF+** = AV
- A hit (AV ≥ TV) deals **SV = (AV - TV) / 2**, rounded down, plus the weapon's base SV and the ammo's damage modifier. Burst fire resolves each round as its own hit at a rising TV, and suppression fire is at TV +3 (see [Fire Modes](COMBAT_SYSTEM.md#fire-modes))
- Target Value starts at **TV = 8** and is modified by circumstances:
  - Target has taken any action within 3 seconds: **+2 TV**
  - Target is hiding/under cover: **+2 TV**
  - Target is at long range: **+2 TV**
  - Area is crowded (>3 characters/creatures): **+1 TV**

**Ranged Weapon Cooldowns** (based on skill level):

- Level 0: 6 seconds
- Level 1: 5 seconds
- Level 2: 4 seconds
- Level 3: 3 seconds
- Level 4-5: 2 seconds
- Level 6-7: 1 second
- Level 8-9: 0.5 seconds
- Level 10+: No cooldown

**Ammunition**: Ranged weapons (bows, crossbows) require ammunition.

- Ammunition is consumed on each shot
- Different ammunition types may provide bonuses or special effects
- **Loading and unloading cost nothing out of combat** (Rocky, 2026-12-22): no AP, no FAT, no
  container retrieval AP, and no concentration broken — as equipping and drawing already are
  outside combat. In combat, reloading and unloading are actions (1 AP + 1 FAT, or 2 AP), on top
  of the retrieval AP of a stowed source, and loose rounds load over time under concentration
- **Weapons spawn unloaded**: a bow or firearm starts with no round in it, unless the character
  loaded it ahead of time (free out of combat)

**Thrown Weapons**: Daggers, darts, and other thrown items use the same melee weapon skill.

- Use ranged attack TV modifiers
- Thrown items are removed from equipped/inventory
- Can be retrieved after combat

#### Physicality and Damage Bonus

After a successful melee or thrown weapon attack, a **Physicality (STR) skill check** occurs automatically at **0 FAT cost**.

- Roll: **Physicality AS + 4dF+** vs **TV 8**
- Calculate Result Value: **RV = Physicality Roll - 8**
- Apply Result Value System (RVS) modifiers to SV or AV

**Result Value System (RVS) Chart**:

| RV | Effect on SV/AV |
|----|-----------------|
| -10 to -9 | -3 AV for 3 rounds |
| -8 to -7 | -2 AV for 2 rounds |
| -6 to -5 | -2 AV for 1 round |
| -4 to -3 | -1 AV for 1 round |
| -2 to +1 | +0 SV (no effect) |
| +2 to +3 | +1 SV |
| +4 to +7 | +2 SV |
| +8 to +11 | +3 SV |
| +12 to +18 | +4 SV |

#### Defense Sequence

When an attack succeeds (SV ≥ 0), damage is absorbed in the following order:

1. **Shield Defense** (only when the defender chose a shield block as their defense: a shield block is a defense of its own, not added to a dodge or parry; see [Active Defense: Shield Block](COMBAT_SYSTEM.md#active-defense-shield-block)):
   - Costs the standard action cost, **1 AP + 1 FAT (or 2 AP)**, as the defense
   - Shield skill check: **Shield Skill AS + 4dF+** vs **TV 8**
   - On success, shield absorbs SV based on its absorption rating for the damage type
   - Shield durability reduced by absorbed SV
   - Shields can absorb damage to any hit location

2. **Armor Defense** (if location is armored):
   - Does NOT cost FAT
   - Armor **always absorbs** SV based on its absorption rating for the damage type
   - Armor skill check: **Armor Skill AS + 4dF+** vs **TV 8**; its result value (RV) shifts the
     amount absorbed: RV ≤ -9: -3; -8 to -5: -2; -4 to -3: -1; -2 to 1: 0; 2-3: +1; 4-7: +2;
     8-11: +3; 12+: +4
   - Armor durability reduced by absorbed SV
   - Multiple armor pieces layer: outer garments absorb before inner
   - Only armor covering the hit location applies

3. **Damage Application**: Any remaining SV after absorption determines damage to the character
   - Absorption that brings the SV down to exactly **0** still lets the SV 0 minimum through (1d6÷3)
   - Only absorption that would take the SV **below 0** stops the hit completely (no damage)
   - A triggered SV Max (armor-vulnerable rounds) sets the remaining SV to 0, so it also deals the minimum (see COMBAT_SYSTEM.md)

#### Hit Locations

Hit location is determined by **1d12** roll:

| Roll | Location | Armor Slots That Protect |
|------|----------|--------------------------|
| 1 | Head (roll 1d12 again: 1-6=Head, 7-12=Torso) | Head, Face, Ears, Neck |
| 2-6 | Torso | Neck, Shoulders, Back, Chest, Waist |
| 7 | Left Arm | Shoulders, Arms(L), Wrists(L), Hands(L) |
| 8 | Right Arm | Shoulders, Arms(R), Wrists(R), Hands(R) |
| 9-10 | Left Leg | Waist, Legs, Ankles(L), Feet(L) |
| 11-12 | Right Leg | Waist, Legs, Ankles(R), Feet(R) |

### Damage System

#### Damage Classes

Damage and durability are organized into **classes** representing scale:

- **Class 1**: Normal weapons, human-scale combat
- **Class 2**: Vehicles, giant creatures, falling trees (10× Class 1)
- **Class 3**: Armored vehicles, structures, dragons (10× Class 2)
- **Class 4**: Armored structures, high-end magic (10× Class 3)

**Class Interactions**:

- Damage applied within its own class is used **as rolled** (no multiplier)
- When classes differ, the **SV is scaled, not the rolled damage**. The SV starts in the attack's class; at each shield/armor layer it is translated into that layer's class (×10 per class going down, a two-class gap is ×100; ÷10 per class going up, rounded down) and the layer absorbs at its own rating. After the last layer the SV is translated into the target's class, and the damage roll on that SV gives FAT, VIT and wounds as usual
- Higher-class armor **completely absorbs** lower-class damage as 1 SV
- Same-class armor absorbs normally
- Damage that **penetrates** lower-class armor is translated UP in class (×10 multiplier)
- Layered armor prevents class multiplication until damage reaches a lower class

#### SV to Damage Roll Conversion

After final SV is calculated (including absorption), consult the damage roll table:

| SV | Damage Roll | | SV | Damage Roll |
|----|-------------|---|----|-------------|
| 0 | 1d6÷3 | | 11 | 3d12 |
| 1 | 1d6÷2 | | 12 | 4d10 |
| 2 | 1d6 | | 13 | 4d10 |
| 3 | 1d8 | | 14 | 4d10 |
| 4 | 1d10 | | 15 | 1d6 Class+1 |
| 5 | 1d12 | | 16 | 1d6 Class+1 |
| 6 | 1d6+1d8 | | 17 | 1d8 Class+1 |
| 7 | 2d8 | | 18 | 1d8 Class+1 |
| 8 | 2d10 | | 19 | 1d10 Class+1 |
| 9 | 2d12 | | 20+ | 1d10 Class+1 |
| 10 | 3d10 | | | |

#### Damage to Health Pools

After rolling damage dice, convert the total to FAT/VIT damage:

| Damage | FAT | VIT | Wounds |
|--------|-----|-----|--------|
| 1-4 | = Damage | 0 | 0 |
| 5 | 5 | 1 | 0 |
| 6 | 6 | 2 | 0 |
| 7 | 7 | 4 | 1 |
| 8 | 8 | 6 | 1 |
| 9 | 9 | 8 | 1 |
| 10 | 10 | 10 | 2 |
| 11 | 11 | 11 | 2 |
| 12 | 12 | 12 | 2 |
| 13 | 13 | 13 | 2 |
| 14 | 14 | 14 | 2 |
| 15 | 15 | 15 | 3 |
| 16 | 16 | 16 | 3 |
| 17 | 17 | 17 | 3 |
| 18 | 18 | 18 | 3 |
| 19 | 19 | 19 | 3 |
| 20 | 20 | 20 | 4 (Apply as Class+1: ×10) |

**Pending Damage Pools**: Damage is not applied instantly but accumulates in pending pools.

- Damage accumulates in pending FAT and VIT pools (positive values)
- Every 3 seconds, half the pending damage is applied to current health values
- Multiple attacks can accumulate in pending pools before being applied
- This creates realistic "bleeding out" or gradual injury effects
- **This is how simultaneous actions are simulated** (Rocky 2026-12-06): the damage and healing a round's actions deal go into the characters' pending pools and are applied when time changes (the end of the round, a time skip), never at the moment an attack resolves. So the order in which attacks are made or resolved within a round doesn't change the outcome: a character hit this round still acts and defends this round without that damage counting against them yet. (Action costs are different: AP and FAT spent on an action come off at once, see [Paying for an Action](ACTION_POINTS.md#paying-for-an-action).) Don't apply damage or healing directly to current FAT/VIT; ending combat doesn't apply the pools either, the next time change does

**Healing System**: Works through the same pending pool mechanism.

- Healing adds negative values to pending pools (representing recovery)
- Negative pending values gradually restore current health over time
- Allows for "healing over time" effects and prevents instant full healing

#### Wounds

**Wound Effects**:

- Wounds are long-term injuries that take **hours** to heal naturally
- Each wound causes **1 FAT damage every 2 rounds** (6 seconds)
- Each wound applies **-2 AV penalty** to all actions
- Wounds stack cumulatively

**Location-Specific Wound Effects**:

- **2 wounds to one arm**: That arm is useless (cannot hold items, use two-handed weapons, etc.)
- **2 wounds to one leg**: That leg is useless (movement severely impaired)
- **2 wounds to head**: Severe penalties to perception and mental skills
- **2 wounds to torso**: Breathing difficulties, additional FAT drain

**Wound Recovery**:

- Natural healing: 1 wound per 4 hours of rest
- Medical treatment can speed recovery
- Magical healing can remove wounds instantly

---

## Light and Darkness

Rocky 2026-12-07 (BATTLE_MAP.md "Rules gaps" 1). Light matters only for what depends on **seeing**.

### Light Levels

| Level | Where |
|-------|-------|
| **Bright** | Daylight, a well-lit room, inside a light's bright radius |
| **Dim** | Dusk, moonlight, firelight at a distance: inside a light's dim radius, or dim ambient light |
| **Dark** | No light reaches it |

**Magical darkness** is Dark that no light gets into, and it also **blocks sight through it**: a
darkness cloud hides what is behind it as a wall would. **Invisibility** is different: an invisible
creature can't be seen, but others see through and past it as if it weren't there.

### What Counts

- The light on **what the actor acts on**: for an attack, the light on the target as the attacker
  sees it, not the light on the attacker; for noticing something, the light where it is.
- For close work (picking a lock, first aid, reading), the light where the actor is.
- A creature that is **unseen** (in the dark beyond what the viewer can see without light, inside
  magical darkness, or invisible) can't be targeted as seen: see "Unseen Targets and Attackers".

### Which Skills Light Affects

Each skill says how much it depends on sight, a setting on the skill's definition that the GM can
change (not a list in the rules):

| Setting | Skills (typical) |
|---------|------------------|
| **Not affected** | Most physical, mental and social skills |
| **Uses sight** | Attacks, noticing (Awareness), aimed spells |
| **Fine visual work** | Lockpicking, medical treatment, repair, forgery |
| **Reading** | Reading and writing: fine visual work, impossible in the dark |
| **Stealth** | Hiding, sneaking: better in the dark, given away by a carried light |

Combat skills always count as "uses sight" (the light on the target, "Modifiers" below). The settings existing
skills got are listed in design/BATTLE_MAP.md "Built (stage 16)" (Rocky to confirm).

### Modifiers

| Action | Dim | Dark |
|--------|-----|------|
| Ranged attack | +1 TV | Unseen target: see below |
| Melee attack | none | +2 TV |
| Noticing (Awareness and other "uses sight" checks) | -2 AS | -4 AS (sound and touch only) |
| Fine visual work | -1 AS | -4 AS; reading is impossible |
| Stealth (hiding, sneaking) | +1 AS | +2 AS |

- **Carrying a lit light** (a torch, a lantern, a flashlight that's on) or glowing: -2 AS to Stealth,
  whatever the light around.
- Bright light gives no modifier.
- Modifiers stack with the others (cover, range, movement), as listed in COMBAT_SYSTEM.md.

### Unseen Targets and Attackers

- **Defending against an attacker you can't see**: passive defense only (no dodge, parry or shield
  block): you can't defend against what you don't see coming.
- **Melee against a target you can't see** (an adjacent creature in the dark): +2 TV.
- **Ranged against a target you can't see**: **firing blind** at a spot (where it was last seen, a
  noise) at **+4 TV**. If nothing is there, the shot misses; the GM decides what the shot could hit.

### Senses

Effects (from species, implants, spells, items) change what a character counts as seeing:

- **Low-light vision**: Dim counts as Bright.
- **Darkvision** (a range in meters): Dark counts as Dim within that range.
- **Thermal sight**: sees warm creatures in the dark (as Dim) but not detail: fine visual work and
  reading are still in the dark.
- None of these sees into or through magical darkness, unless the effect says so.
- **Far sight** (binoculars, a spyglass, a scope, a far-sight spell; Rocky 2026-12-07): within a cone the way
  the character faces (all round for the spell), things look a number of times nearer (its magnification),
  and fog, rain or haze is seen through farther (its fog reach; the spell isn't limited by it at all). Some
  gather light: Dim counts as Bright in the cone. Raising binoculars is switching the item on (its AP cost).
  Seeing from somewhere else (clairvoyance, a scrying sensor, a drone's camera) is not far sight.

### Noticing at Range

Rocky 2026-12-07: like in real life, it is hard to see still things at 200 m, though motion makes a thing
easier to see. Noticing something by sight (Awareness and other "uses sight" checks) takes a **range
modifier** on top of the light modifier above (noticing -2 AS dim, -4 AS dark):

- **-1 AS per doubling of the distance past 25 m**: -floor(log2(d / 25)) for d past 25 m, 0 otherwise.
- **Moving**: a target that moved this round takes **half** the range modifier, rounded toward 0.
- **Far sight**: the distance is **divided by its magnification** when the target is inside its cone.

| Distance | Still | Moved this round |
|----------|-------|------------------|
| under 50 m | 0 | 0 |
| 50 m | -1 AS | 0 |
| 100 m | -2 AS | -1 AS |
| 200 m | -3 AS | -1 AS |
| 400 m | -4 AS | -2 AS |
| 800 m | -5 AS | -2 AS |

Each band runs to the next doubling (99 m is still -1). Through 7× binoculars a still person 200 m away
counts as 28.6 m: no modifier. (Defaults Rocky proposed and hasn't objected to: to confirm.) The battle map
works it out (`MapNoticing`, BATTLE_MAP.md "Far sight"); stage 16 added it to skill checks (noticing a character you
name) and to NPC agents' `get_surroundings`. Weapon scopes keep their own attack modifiers (RANGED_WEAPONS_SCIFI.md); this is
about seeing.

### Searching for Hidden Things

Rocky 2026-12-08 (BATTLE_MAP.md "Decisions on #293", Noticing; built in stage 22): on the battle map a secret door,
a trap region and a token the GM hides (a hidden NPC or object) can have a **notice TV** set by the GM; with none,
only the GM reveals it.

- **Search** is an action (1 AP + 1 FAT or 2 AP, in or out of combat; it ends concentration): **one** Awareness
  check (the standard skill, AS + 4dF+ with the usual multiple-action penalty), compared against **each** hidden
  thing with a notice TV within **4 m** (Range 2) of the searcher and in its sight. Each comparison adds that
  thing's own light and range modifiers for noticing (above: -2 AS dim, -4 AS dark, range past 25 m); AV >= the
  notice TV finds it.
- What a character finds is shown to its player (to the whole party with shared vision): a secret door becomes an
  ordinary door for them (seen and used), a trap's outline is shown, a hidden token is shown (and can be targeted as
  any character they see). The GM sees every comparison and can still reveal anything to everyone. Once the GM hides
  something again (an NPC or object hidden again, a door made secret again), what anyone found of it is forgotten:
  it must be searched for again. The GM's fog reset forgets what the reset characters found.
- NPCs don't search: they are the GM's, who knows what is hidden. A passive check on approach is the GM's call.

### Light Sources

- A light has a **bright radius** and a **dim radius**, and may be a **cone** (a flashlight, a hooded
  lantern) pointing where its holder faces.
- Light is stopped by walls and closed doors; a window lets it through unless shuttered.
- **Carried lights** come from items (a torch while held, a flashlight while switched on) and from
  effects (a character glowing from a spell).
- **Fuel**: a torch, a lantern's oil and a flashlight's batteries run out over game time while the
  light is on; then it goes out (a torch is used up).

---

## Equipment Mechanics

### Weapon Properties

All weapons have the following properties:

- **Associated Skill**: Specific weapon skill (Swords, Axes, Bows, etc.)
- **Minimum Skill Level**: Required skill level to use effectively (default: 0)
- **Damage Type**: Bashing, Cutting, Piercing, Projectile, Energy, Heat, Cold, Acid
- **Damage Class**: 1-4 (default: 1)
- **Base SV Modifier**: Added to attack SV after success (can be positive or negative)
- **AV Modifier**: Bonus or penalty to attack rolls (quality, magic, or heavy weapons)
- **DEX Modifier**: Affects wielder's Dodge skill (typically negative for heavy weapons)
- **Range**: 0 (melee), 1 (short), 2 (long)
- **Knockback Capable**: Whether weapon can perform knockback attacks
- **Durability**: Current/Maximum durability
- **Two-Handed**: Whether weapon requires both hands

**Two-Handed Weapons**:

- Cannot be used with a shield
- Typically have higher base SV modifiers
- May have negative AV modifiers (harder to hit, but devastating damage)
- Often have negative DEX modifiers

**Knockback Attacks**: Weapons with knockback capability can perform special attacks.

- Knockback is a separate action (costs 1 FAT)
- Instead of causing damage, successful knockback prevents target from acting
- Duration: **SV seconds** (the success value determines how long target is stunned)
- Example: Polearms, staves, shields can knockback

### Armor Properties

All armor pieces have the following properties:

- **Associated Skill**: Armor type skill (Light Armor, Heavy Armor, Shields)
- **Minimum Skill Level**: Required skill level to use effectively (default: 0)
- **Hit Locations Covered**: Which body parts this armor protects
- **Damage Class**: 1-4 (default: 1)
- **Damage Type Absorption**: SV reduction for each damage type (0-n):
  - Bashing damage absorbed
  - Cutting damage absorbed
  - Piercing damage absorbed
  - Projectile damage absorbed
  - Energy damage absorbed
  - Heat damage absorbed
  - Cold damage absorbed
  - Acid damage absorbed
- **DEX Penalty**: Reduction to Dodge skill AS (0-n)
- **STR Penalty**: Reduction to Physicality skill AS (0-n)
- **Durability**: Current/Maximum durability
- **Layer Priority**: Order in absorption sequence (outer garments before inner)

### Shield Properties

Shields follow the same property structure as armor with these distinctions:

- **Can defend any hit location** (not location-specific)
- **Costs 1 FAT per use** (unlike armor)
- Requires successful skill check to absorb damage
- May have special properties (buckler vs tower shield, etc.)

### Durability System

**Durability Loss**:

- **Weapons**: Lose durability equal to SV of damage dealt on successful attacks
- **Armor/Shields**: Lose durability equal to SV absorbed when defending

**Degraded Performance**:

- **At 50% max durability**: Item begins to degrade
- **At 25% max durability**:
  - Weapons: Deal only 50% of base SV bonus
  - Armor: Absorbs only 50% of rated absorption
- **At 0 durability**:
  - Item provides no inherent SV bonuses
  - Character's skill may still generate some effect
- **At -50% max durability**: Item is **destroyed** and cannot be repaired

**Durability Restoration**:

- Crafting skills can restore durability
- Magical repair spells/items
- Maximum durability may increase or decrease based on crafting success/failure
- Perfect repairs may increase max durability
- Failed repairs may decrease max durability

---

## Inventory and Carrying Capacity

### Weight and Volume System

- Each item has weight (pounds) and volume (cubic feet)
- Base carrying capacity uses exponential scaling: 50 lbs × (1.15 ^ (Physicality - 10))
- Base volume capacity uses exponential scaling: 10 cu.ft. × (1.15 ^ (Physicality - 10))
- Exponential formula reflects the bell-curve rarity of extreme attribute values from 4dF rolls
- Examples: PHY 6 = ~29 lbs, PHY 10 = 50 lbs, PHY 14 = ~87 lbs
- Exceeding weight limits reduces movement speed or prevents movement
- Exceeding volume limits prevents picking up new items

### Container System

- Containers are special items that can hold other items (bags, backpacks, quivers, chests, boxes)
- Each container has maximum weight and volume limits
- Some containers are restricted to specific item types
  - Quivers: only arrows and bolts
  - Spell component pouches: only spell components
  - General bags/backpacks: any item type
- Containers nest to any depth: a backpack can hold a bag, which can hold a pouch, and a bag goes
  into another with what it holds. The only refusal is a loop (a bag into itself or into something
  inside it)
- A magazine, quiver or other ammo container holds its rounds as a count, not as items, so a loaded
  magazine goes into a bag or backpack like any other item (rounds go into it only by reloading)
- Each container has an optional **retrieval AP**: the extra AP it costs to get something out of it
  for an action (reloading from a stowed magazine or loose rounds). 0 means within reach (a magazine
  belt); a bag or backpack costs more. Nested containers add up (RANGED_WEAPONS_SCIFI.md
  "Reloading from Stowed Ammo")
- Container weight = container's own weight + the weight of what it holds, each held item with
  whatever is inside it, times the container's weight reduction
- Limits are cumulative: a container's weight limit counts everything inside the bags it holds (after
  their reductions). A bag inside another takes up its own volume, whatever it holds
- Going over a container's weight or volume limit (at any level), or putting an item in a container
  meant for other item types, is a warning, not a refusal
- **Magical containers** reduce the weight of what they hold via a reduction multiplier, bags inside
  them included
  - Example: a Bag of Holding with 0.1 weight reduction makes everything in it weigh 10% of normal;
    with 0 its contents weigh nothing and the bag weighs only its own weight. A large volume limit
    with a small item volume makes it hold more than its size

### Equipment Slots

Characters can equip items in specific slots:

- **Body**: Head, Face, Ears, Neck, Shoulders, Back, Chest, Waist, Legs
- **Arms**: ArmLeft/Right, WristLeft/Right, HandLeft/Right
- **Weapons**: MainHand, OffHand, TwoHand
- **Jewelry**: Ears, Neck, FingerLeft1-5, FingerRight1-5 (10 ring slots total)
- **Feet**: AnkleLeft/Right, FootLeft/Right

---

## Magic and Spells

### Individual Spell Skills System

- Each spell is a separate skill that must be learned and practiced
- Spells organized into schools (Fire, Healing, Illusion, etc.)
- Spell effectiveness increases with individual spell skill level
- Area of effect, targeted, self-buff, and environmental spell types

### Spell Effect Types

- **Targeted Spells**: Affect specific targets (Fire Bolt, Heal, Lightning Strike)
- **Self-Buff Spells**: Enhance the caster's abilities (Strength, Invisibility, Shield)
- **Area Effect Spells**: Affect multiple targets in the area (Fireball, Mass Heal, Earthquake)
- **Environmental Spells**: Create persistent effects in an area
  - Wall of Fire (causes periodic damage)
  - Fog Cloud (reduces visibility)
  - Entangle (prevents movement)
  - Consecrate (provides healing bonuses)
  - Darkness (limits vision: magical darkness, see "Light and Darkness")
  - Silence (prevents spellcasting)

### Mana System

- Separate mana pools for each magic school
- Mana recovery rate determined by school-specific recovery skills
- Casting spells consumes mana from the appropriate school
- Mana regeneration continues during rest
- Environmental spells typically consume more mana due to their persistent nature

### Magic Items

- Enchanted weapons and armor
- Consumable magical items
- Artifacts with unique properties
- Items may provide bonuses to specific spell skills or mana recovery
- Some magical items can create environmental effects when activated

---

## Currency System

### Coin Denominations and Exchange Rates

| Currency | Symbol | Exchange Rate |
|----------|--------|---------------|
| Copper   | cp     | Base unit (1 cp) |
| Silver   | sp     | 20 cp = 1 sp |
| Gold     | gp     | 20 sp = 400 cp = 1 gp |
| Platinum | pp     | 20 gp = 8,000 cp = 1 pp |

### Currency Usage and Rarity

- **Copper**: Most common currency, used for everyday transactions (food, drink, basic supplies)
- **Silver**: Moderate-value currency, used for quality goods (weapons, armor, professional services)
- **Gold**: High-value currency, used for rare and exceptional items (enchanted equipment, rare materials)
- **Platinum**: Exceedingly rare currency (legendary items, unique treasures)

### Coin Weight

- 100 coins of any type = 1 pound
- Coin weight affects character carrying capacity

### Pricing Guidelines

| Category | Price Range |
|----------|-------------|
| Food and Drink | 1-50 cp |
| Basic Supplies | 5-100 cp |
| Common Weapons/Armor | 50 cp - 10 sp |
| Quality Weapons/Armor | 10 sp - 5 gp |
| Masterwork Equipment | 5-20 gp |
| Enchanted Items (minor) | 20-100 gp |
| Enchanted Items (major) | 100+ gp |

---

## Item Bonuses and Effects

Items can provide bonuses to characters through two mechanisms:

### Skill Bonuses

- Direct bonuses to specific skills
- **Flat Bonus**: Added directly to the skill's effective level
- **Percentage Bonus**: Multiplies the skill's effectiveness
- **Cooldown Reduction**: Reduces skill cooldown time

### Attribute Modifiers

- Bonuses to base attributes
- **Cascading Effects**: Attribute modifiers affect ALL skills that use that attribute
- Example: +3 Physicality item improves all STR-based skills by +3

### Stacking

- Multiple items with same skill bonus stack
- Multiple items with same attribute modifier stack
- Creates rich strategic choices for item selection and character builds
