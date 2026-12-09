# Combat System

## Overview

Combat in Threa uses a skill-based resolution system built on the 4dF+ dice mechanic. Combat integrates with the Action Points (AP) and Time systems to create tactical depth where characters must manage their action economy and fatigue.

Combat actions follow the universal action resolution framework defined in [ACTIONS.md](ACTIONS.md). This document provides combat-specific rules and extensions.

**Related Documents**:
- [Actions](ACTIONS.md) - Universal action resolution framework
- [Action Points](ACTION_POINTS.md) - AP calculation, costs, and recovery
- [Time System](TIME_SYSTEM.md) - Rounds, round phases, and cooldowns
- [Game Rules Specification](GAME_RULES_SPECIFICATION.md) - Dice mechanics, damage tables
- [Ranged Weapons (Sci-Fi)](RANGED_WEAPONS_SCIFI.md) - Modern/futuristic firearms, fire modes, ammo types
- [Implants System](IMPLANTS_SYSTEM.md) - Cybernetic implants, installation, activation
- [Effects System](EFFECTS_SYSTEM.md) - Status effects, buffs, debuffs

---

## Round Phases (No Initiative)

Everything in a round happens **simultaneously**; there is no initiative order. The round is a
timeline of phases around the **primary phase** P, where everyone acts by default. The full rule is
[Rounds and Timing](GAME_RULES_SPECIFICATION.md#rounds-and-timing). In short:

| Action | When | Cost on top of the action |
|--------|------|---------------------------|
| **Regular action** (every character) | P, or held to any later phase | None |
| **Bought back** (declared all at once in phase 0) | P−n | n × (1 AP + 1 FAT, or 2 AP) |
| **Bought forward** (after the regular action) | A later phase than the previous action | 1 AP + 1 FAT (or 2 AP) |

Every action after a character's first in the round takes −1 AS. Characters in the same phase act
simultaneously. Defenses are reactions, made whenever an attack comes.

### Passing and Delaying

- **Pass**: Take no action, preserving Available AP
- **Delay**: Wait for a specific trigger, then react (uses your action when triggered)

---

## Action Costs

### Standard Action Cost

Every action costs **1 AP** plus an additional cost paid with either FAT or AP:

| Payment Option | Cost | Total Resources |
|----------------|------|-----------------|
| Standard | 1 AP + 1 FAT | Uses both resources |
| Fatigue-Free | 2 AP | Preserves stamina |

### Multiple Actions Per Round

Characters can take multiple actions per round, limited only by Available AP.

**Multiple Action Penalty**: All actions after the first in a round suffer **-1 AS** penalty.
- The penalty is **not cumulative** (second, third, fourth actions all have -1 AS, not -1, -2, -3)
- This penalty can be offset with boosts (see below)

### Boost Mechanic

Characters can spend additional resources to improve their chances:

**Boost Cost**: 1 AP or 1 FAT = **+1 AS** to the action

- Boosts can be stacked (spend 3 FAT for +3 AS)
- AP and FAT can be mixed (1 AP + 2 FAT = +3 AS)
- Boosts are declared before rolling
- Common uses:
  - Offset the -1 AS multiple action penalty
  - Increase odds on critical attacks
  - Ensure a defensive action succeeds

**Example**: A character with Swords AS 12 takes a second attack this round:
- Base: 12 AS - 1 (multiple action) = 11 AS
- With 2 FAT boost: 12 AS - 1 + 2 = 13 AS

---

## Attack Resolution

### Attack Value (AV)

For all attacks, the attacker rolls:

```
AV = Ability Score (AS) + 4dF+
```

- Ability Score = Related Attribute + Skill Level - 5
- The exploding dice mechanic (4dF+) applies to all attack rolls

### Success Value (SV)

The margin of success or failure:

```
SV = AV - TV (Target Value)
```

| SV Result | Outcome |
|-----------|---------|
| SV ≥ 0 | Attack succeeds |
| SV < 0 | Attack fails |
| SV ≤ -3 | Negative consequences (see RVS chart) |

Higher SV values result in more damage.

---

## Defense Options

When attacked, a character has several defense options. All active defenses are actions with standard costs (1 AP + 1 FAT or 2 AP).

### Active Defense: Dodge

**Cost**: 1 AP + 1 FAT (or 2 AP)

The defender uses their Dodge (DEX) skill:

```
TV = Dodge AS + 4dF+
```

- Most versatile defense (works against melee and ranged)
- Requires an action to use

### Active Defense: Parry

A parry uses the melee weapon's skill for defense instead of Dodge (a shield doesn't parry; it
blocks, see Shield Block). It only works against melee attacks.

```
TV = Weapon Skill AS + 4dF+ (+ boost)
```

The AS is the weapon skill's **current** AS (wounds and effects taken since entering parry mode
count). A character who doesn't have the weapon's skill parries at level 0 (AS = attribute - 5,
see "Untrained Skills" in GAME_RULES_SPECIFICATION.md).

There are two ways to parry, and both are valid:

- **A parry as an action**: 1 AP + 1 FAT (or 2 AP) for that one parry, like a dodge. It takes the
  multiple-action penalty and doesn't put the character in parry mode.
- **Parry mode**: entering it is an action, 1 AP + 1 FAT (or 2 AP). While in it, each parry costs
  nothing, isn't an action and takes no multiple-action penalty.

**A boost is always paid**, even on a free parry in parry mode: its AP and FAT come off as a cost
that isn't an action.

**Parry mode ends when the character takes any non-parry action**, i.e. when that action is paid
for: an attack locked in, a dodge or shield block, a skill check rolled, a reload started, and so
on. Opening an action and cancelling it doesn't end parry mode, and an action paid for and then
called off (an attack cancelled before it resolves) is refunded and puts the character back in
parry mode (TARGETED_EXCHANGE.md "Refunds"). Changing stance or resting also ends it.

**Parry vs Dodge Trade-off**:
| Aspect | Dodge | Parry (action) | Parry mode |
|--------|-------|----------------|------------|
| Cost per defense | 1 AP + 1 FAT | 1 AP + 1 FAT | Free (a boost is paid) |
| Works against ranged | Yes | No | No |
| Requires action to start | No | No | Yes (entering mode) |
| Limits other actions | No | No | Yes (any other action ends it) |
| Uses weapon skill | No | Yes | Yes |

### Combat Stances

A character has one stance at a time (`CombatStance`), chosen on the Play page's stance chips or
by an NPC agent's `set_stance`:

| Stance | Cost | Effect |
|--------|------|--------|
| Normal | Free | No stance |
| Parry mode | 1 AP + 1 FAT (or 2 AP), an action | Free parries (see Active Defense: Parry); needs a melee weapon in hand |
| Dodge Focus | Free | Dodge is the default defense |
| Block with Shield | Free | Shield block is the default defense; needs a shield |

The stance picks the default defense when one isn't chosen (parry mode: parry), if that defense is
available against the attack. Changing stance ends the one before.

### Active Defense: Shield Block

**Cost**: 1 AP + 1 FAT (or 2 AP)

If the character has a shield equipped:

```
Shield Skill AS + 4dF+ vs TV 8
```

A shield block is **a defense of its own**, chosen instead of a dodge or parry (not added to one;
Rocky 2026-12-06). The block doesn't set the TV against the attack: the attack is against the
defender's **passive TV** (Dodge AS - 1), and the block decides whether the shield absorbs.

- On success, shield absorbs damage based on its absorption rating
- Can defend any hit location, against melee and ranged attacks
- Shield durability reduced by absorbed SV
- A defenseless (dead) defender gets no shield block

### Passive Defense

If a character cannot or chooses not to spend an action on defense:

```
TV = Dodge Skill AS - 1 (no roll)
```

- No AP or FAT cost
- No dice roll - flat value
- Applies when:
  - Character has no Available AP
  - Character is surprised
  - Character can't see the attacker (dark, magical darkness, invisible): passive defense only, no
    dodge, parry or shield block (GAME_RULES_SPECIFICATION.md "Light and Darkness"). With a battle map
    up this is the map from the defender's side, its own sight (not the party's Shared vision):
    `DefenseOptions.AgainstUnseenAttacker`, from `MapQueries.AttackerUnseenAsync` (stage 16)
  - Character chooses to save AP for offense
  - Character is incapacitated (low FAT/VIT)

---

## Melee Combat

### Melee Attack

**Cost**: 1 AP + 1 FAT (or 2 AP)

1. Attacker declares target and weapon
2. Attacker rolls: **Weapon Skill AS + 4dF+** = AV
3. Defender chooses defense (active or passive)
4. Calculate SV = AV - TV
5. If SV ≥ 0, proceed to damage resolution

### Physicality Damage Bonus

After a successful melee attack, a **Physicality (STR) skill check** occurs automatically:

**Cost**: None (automatic, free action)

```
Roll: Physicality AS + 4dF+ vs TV 8
RV = Roll Result - 8
```

Apply Result Value System (RVS) modifiers:

| RV | Effect |
|----|--------|
| -10 to -9 | -3 AV for 3 rounds |
| -8 to -7 | -2 AV for 2 rounds |
| -6 to -5 | -2 AV for 1 round |
| -4 to -3 | -1 AV for 1 round |
| -2 to +1 | +0 SV (no effect) |
| +2 to +3 | +1 SV |
| +4 to +7 | +2 SV |
| +8 to +11 | +3 SV |
| +12 to +18 | +4 SV |

### Dual Wielding

**Cost**: 2 AP + 2 FAT (or 4 AP) for both attacks

- Primary hand: **Weapon Skill AS + 4dF+**
- Off-hand: **Weapon Skill AS - 2 + 4dF+**
- Both attacks occur simultaneously (same action)
- Defender must defend against each attack separately

---

## Ranged Combat

### Range System

All ranges in Threa use a **power-of-2** model, measured in **meters**:

```
Actual Distance (meters) = Range Value²
```

| Range Value | Distance (meters) | Description |
|-------------|-------------------|-------------|
| 0 | 0 | Touch (contact) |
| 1 | 1 | Close quarters melee range |
| 2 | 4 | Extended melee / short throw |
| 3 | 9 | Across a room |
| 4 | 16 | Across a large room |
| 5 | 25 | Across a courtyard |
| 6 | 36 | Down a street |
| 7 | 49 | Across a field |
| 8 | 64 | Long bowshot |
| 9 | 81 | Extreme range |
| 10 | 100 | Maximum visibility |

"Maximum visibility" is a label for the range value, not a limit on sight: on the battle map sight has no fixed
cap (Rocky 2026-12-07); it reaches as far as the map does, unless the scene's visibility (fog, rain, a
blizzard) limits it (BATTLE_MAP.md "Visibility").

A measured distance (on the battle map) between two range values is the **next** range value for
a weapon: the range value is √meters rounded up, so 17 m is Range 5, past a Short Range of 4
(Rocky 2026-12-06; `GameMechanics/Map/MapRange.RangeValue`). Movement (MOVEMENT.md) still rounds
down.

On the battle map (design/BATTLE_MAP.md "Built (stage 7)"), distances are between the tokens'
edges. A target the map shows no line of sight to, a ranged target beyond the weapon's Extreme range
and a melee target out of reach are **refused** for players and NPC agents; the GM can allow the
attack anyway from the GM table (Rocky 2026-12-06).

**Reach** (Rocky 2026-12-08, issue #293; built in BATTLE_MAP.md stage 17): a melee weapon has a
**Reach**, a range value: **Range 1** (1 m) for most weapons, **Range 2** (4 m, "extended melee") for
polearms and spears; an unarmed attack reaches Range 1. Reach is **distance only**, between the
tokens' edges, with a 0.25 m tolerance (Range 1 reaches 1.25 m, Range 2 4.25 m); squares don't count
(on a 1.5 m grid a diagonal neighbour, 1.12 m away, is within Range 1; on 3 m squares even a
neighbour beside you, 2 m away, needs a Range 2 weapon). The attack made with a weapon is checked
against that weapon's reach. A **medical action** on someone else needs the patient within the
healer's Range 1 reach (and in sight), whichever way it is made; the GM can allow it anyway, as for
attacks. Treating yourself is never refused, and without a battle map nothing is.

**Cover from people** (Rocky 2026-12-08, issue #293; built in BATTLE_MAP.md stage 18): another
standing character in the line of fire (any side; not the attacker or the target; not one lying down)
gives the target **½ cover** against a **ranged** attack. It doesn't add to the walls' cover: the target
has the higher of the two (a low wall's ½ and a person's ½ are still ½; a corner's ¾ stays ¾). Someone
the attacker can't see (in the dark, invisible) still gives it: they are physically in the way (the map
says "someone in the way"). The one exception is the map's suggestion: an NPC the GM has hidden from
players is never counted or mentioned in it, whoever builds the attack (a player, the GM, an NPC agent;
NPC against NPC too), so an ambush isn't given away (the GM can still set the cover on the defender's
side); only the GM's line on a miss names it. Someone past the wall the line of fire runs into (in the next room)
isn't in the way. On a **miss** with someone in the line of fire (the single shot, or every round of a burst),
the GM decides whether the shot hit them: nothing is rolled or applied.

**Map facts at resolution** (Rocky 2026-12-08, issue #293; built in BATTLE_MAP.md stage 19): the map's
facts are taken again when the exchange **resolves**, from where the tokens are then, so moving during an
exchange counts. Against a **ranged** attack, an attacker who moved since the attack was set up is
**moving (-2 AV)** and a defender who moved is **moving (+2 TV)**; the **range category** (the base TV)
and the **cover** come from where they are now, and the defender's **prone or crouching** (+2 TV) from how
its token lies now; the light's modifier follows the light on the target now (melee too). Only what the map filled in follows it: a value a side **changed by hand stays theirs**. A
target now **out of reach** (melee; a medical action's patient out of Range 1), **beyond Extreme range**
(ranged) or **out of sight** (a wall now in the way, or the attacker neither sees nor senses it any more)
**calls the exchange off**: both sides get back what they paid, and the reason is given. An attack the GM
allowed anyway isn't called off (beyond Extreme it is shot at Extreme). Firing blind at a spot keeps its
own rules. The result says what changed ("Bram moved: +2 TV", "now at Long range (TV 10)", "Guard 1 is now
prone: +2 TV").

### Weapon Range Categories

Each ranged weapon has a **Short Range** value, a **range value** (not meters: meters = value²).
Range categories are derived from this (an item template stores all four range values; unset ones
are filled in as below, and a weapon with no Short Range has unknown ranges):

| Category | Range Values | Base TV |
|----------|--------------|---------|
| **Short** | 1 to [Short Range] | 6 |
| **Medium** | Short Range + 1 | 8 |
| **Long** | Short Range + 2 | 10 |
| **Extreme** | Short Range + 3 | 12 |

The range category sets the shot's **base TV** (`RangeModifiers.GetBaseTV`); it doesn't change the
attacker's AV (Rocky 2026-12-08, issue #293 question 8: the live rule, kept; this table once listed AV
modifiers +0/-1/-2/-4 instead, which nothing used).

**Example - Straight Bow (Short Range 4)**:
| Category | Range Values | Distance (meters) | Base TV |
|----------|--------------|-------------------|---------|
| Short | 1-4 | 1-16m | 6 |
| Medium | 5 | 25m | 8 |
| Long | 6 | 36m | 10 |
| Extreme | 7 | 49m | 12 |

**Example Weapon Short Ranges**:
| Weapon | Short Range | Extreme Range | Max Distance |
|--------|-------------|---------------|--------------|
| Thrown Dagger | 2 | 5 | 25m |
| Shortbow | 3 | 6 | 36m |
| Straight Bow | 4 | 7 | 49m |
| Longbow | 5 | 8 | 64m |
| Crossbow | 6 | 9 | 81m |
| Pistol | 4 | 7 | 49m |
| Rifle | 6 | 9 | 81m |
| Sniper Rifle | 8 | 11 | 121m |

### Ranged Attack

**Cost**: 1 AP + 1 FAT (or 2 AP)

1. Attacker declares target and weapon
2. Determine range category based on distance to target (with a battle map up, filled in from the
   measured range value and the weapon's Short/Medium/Long/Extreme range values; the attacker can
   change it)
3. The range category gives the base TV (Short 6, Medium 8, Long 10, Extreme 12), plus the target
   modifiers below
4. Attacker rolls: **Weapon Skill AS + 4dF+** = AV (plus the weapon's AV modifier, aim, boosts and
   the attacker modifiers below)
5. Against a dodgeable weapon (thrown weapons and slow projectiles; the ranged settings' Dodgeable),
   the defender can spend an action to actively dodge: the TV is the higher of the base TV and the
   dodge roll (Dodge AS + 4dF+)
6. RV = AV - TV; the shot hits if RV ≥ 0
7. A hit deals **SV = RV / 2** (rounded down), plus the weapon's base SV modifier and the ammo's damage modifier, then proceeds to damage resolution

Halving the RV is the ranged rule (melee SV is the full AV - TV). Both the targeted exchange and
the Play page's ranged attack use it (`RangedFire` in `GameMechanics/Combat`). A called shot hits
the chosen location when RV ≥ 2.

### Fire Modes

| Fire mode | Ammo | TV | Hits |
|-----------|------|----|------|
| Single | 1 round | as above | one hit, SV = RV / 2 |
| Burst | the weapon's burst size (usually 3) | round 1 at TV +1, each later round at +1 more | each round that hits is its own hit: its own RV, SV = RV / 2, hit location, armor absorption and damage |
| Suppression | the weapon's suppressive rounds (usually 10) | TV +3 | one hit, SV = RV / 2; on the Play page the GM applies that SV to the targets in the area |

All rounds of a burst use the one attack roll (AV). Because each round is at a higher TV, a burst's
rounds hit in order: once one misses, the rest do too. The rounds are used whether or not they hit;
on the Play page's ranged attack they're taken off when the shot is rolled, whether or not the
player then finishes it with Done.

An area-of-effect weapon (a grenade or rocket launcher) fires one round at the area whatever fire
mode is chosen, at the TV with no fire-mode modifier (`RangedFire.AttackTVModifier`).

**Base TV**: a ranged attack's TV starts at its range category's base TV (above), not the
defender's passive defense; an active dodge against a dodgeable weapon can only raise it.

### Target Value Modifiers

| Condition | TV Modifier |
|-----------|-------------|
| **Target Movement** | |
| Target in motion | +2 |
| Target prone | +2 |
| Target crouching | +2 |
| **Cover** | |
| Target behind ½ cover | +1 |
| Target behind ¾ cover | +2 |
| **Attacker Conditions** | |
| Attacker in motion | -2 AV (penalty to attacker) |
| **Target Size** (the target's species' size; GAME_RULES_SPECIFICATION.md "Species Size") | |
| Tiny target | +2 |
| Small target | +1 |
| Large target | -1 |
| Huge target | -2 |
| **Light** (on the target as the attacker sees it; GAME_RULES_SPECIFICATION.md "Light and Darkness") | |
| Ranged, target in dim light | +1 |
| Melee, target in the dark or otherwise unseen | +2 |
| Ranged, target unseen: firing blind at a spot | +4 |
| Melee, striking blind at a spot | +2 |

Modifiers stack. Example: Small target (+1 TV) behind ½ cover (+1 TV) at long range (base TV 10) = TV 12

Cover counts against ranged attacks only. With a battle map up, the map suggests the target's cover
from how much of it the attacker can see (`MapCover.Suggest`: under three quarters exposed ½, under a
quarter ¾, a low wall right in front of the target its own cover value) and who stands in the line of
fire (½, "half cover (Bram in the way)"; `MapCover.WithPeople`, the higher of the two); the defender (or
the GM) starts from it and can change it.

Prone and crouching count against ranged attacks only, +2 TV each (battle map stage 21, design/BATTLE_MAP.md
"Prone and crouching (stage 21)"; Rocky 2026-12-08): with a map up the defense starts at how the target's token stands
(`MapTargeting.DefenderProne`/`DefenderCrouching`, read as the defender's token stands when the defense is built, so a
defender who drops prone after seeing the attack gets it), and the defender (or the GM) can change it on the exchange. Dropping prone or crouching is free; standing up from prone is an action in combat
(MOVEMENT.md "Prone and Crouching").

The target's size counts against ranged attacks only too, and comes from its species (battle map stage 20,
design/BATTLE_MAP.md "Built (stage 20)"): the defense starts at the species' size (`DefenseOptions.Size`, from
`CharacterEdit.SpeciesSize`), with a map or without, and the defender (or the GM) can change it on the exchange.

The light works the same way (battle map stage 16, design/BATTLE_MAP.md "Light in the rules"): the map
suggests the light's TV modifier from the light on the target as the **attacker** sees it, its own senses
applied (low-light vision, darkvision, thermal sight, a far sight that gathers light; a target only sensed
within 1.5 m in the dark counts as unseen), and the defender's side starts at it, shown with its reason, and
can change it (`TargetingDefenderData.LightTV`, 0 to 4). Unlike cover it applies to melee too (+2 against a
target the attacker can't see), and it stacks with cover, movement, prone and size. **Firing blind**: an
attacker that doesn't see its target at all aims at a spot (where it last saw it, a point on the map); a
token whose footprint holds the spot is attacked at +4 TV (ranged; +2 melee, the spot within reach),
otherwise the attack is still made (paid, its rounds used) and misses, and the GM is told (their call
what else it could hit). Without a map nothing is suggested.

### Prep Actions

Prep actions prepare ammunition or equipment for faster use. Some prep actions have cooldowns, others do not.

#### No-Cooldown Prep Actions

These can be performed multiple times per round (AP permitting):

| Prep Action | Effect |
|-------------|--------|
| Prep an arrow | Ready arrow in hand for instant nocking |
| Prep a magazine | Ready magazine for instant reload |
| Draw thrown weapon | Ready weapon in hand for instant throw |

#### Loading from Prepped Items

Loading a prepped item into a weapon has **zero cooldown**:

- Nock a prepped arrow → Instant (can fire immediately)
- Insert a prepped magazine → Instant (can fire immediately)
- Multiple shots per round possible if arrows/magazines are prepped

**Example Flow**:
1. Round 1: Prep 3 arrows (3 actions, no cooldown between)
2. Round 2: Nock + Fire, Nock + Fire, Nock + Fire (3 shots in one round)

Without prep: Each shot requires both prep AND fire, limited by weapon cooldown.

### Aim Action

**Cost**: 1 AP + 1 FAT (or 2 AP)
**Cooldown**: 1 round

Aiming provides a bonus to the next ranged attack:

- Spend action to aim at a specific target
- **+2 AS** bonus applies if:
  - First action of the next round is a ranged attack
  - Same target as the aim action
- Aim bonus is lost if:
  - Target moves significantly (GM discretion)
  - Attacker takes any other action before firing
  - Attacker is interrupted (takes damage, etc.)

### Reload Mechanics

**Reload is an Action**: When a ranged weapon's loaded ammo reaches 0, it must be reloaded before firing again. Reloading always costs an action.

| Weapon Type | Reload Action | Cost | Result |
|-------------|---------------|------|--------|
| **Bow** | Nock Arrow | 1 AP + 1 FAT | +1 arrow loaded |
| **Crossbow** | Load Bolt | 1 AP + 1 FAT | +1 bolt loaded |
| **Revolver** | Load Round | 1 AP + 1 FAT | +1 round loaded |
| **Magazine Weapon** | Magazine Swap | 1 AP + 1 FAT | Full capacity |
| **Thrown** | Draw Weapon | 1 AP + 1 FAT | Ready to throw |

**Weapon Capacity Examples**:
- Bow: 1 (reload after every shot)
- Crossbow: 1 (reload after every shot)
- Revolver: 6 (reload after 6 shots)
- Pistol: 8-18 (reload when magazine empty)

**Speed and Skill**:
- **Speed Reload** (skill 6+): 2 AP, can fire same round
- **Prepped Ammunition**: If ammo was prepped in advance, reload is instant (0 additional cost)

**Multiple Shots Per Round**:
Characters with sufficient AP can fire multiple times per round, limited by:
- Available AP (each shot costs 1 AP + 1 FAT)
- Loaded ammo (must reload when empty)
- Prepped ammunition (enables rapid fire without reload actions)

See [Ranged Weapons (Sci-Fi)](RANGED_WEAPONS_SCIFI.md) for modern/futuristic weapon mechanics including fire modes and ammunition types.

### Ammunition

- Ammunition is consumed on each shot
- Different ammunition types may provide bonuses or special effects. A round's on-hit effects (its ammunition settings: a special effect such as Hollow-Point or Incendiary, or a structured on-hit effect; and its "When fired" item effects) go with a shot from the gun it's loaded in, not the magazine's
- Retrieving ammunition from a container has its own cooldown (typically 1 round)
- Pre-staged ammunition (arrows in hand, loaded magazine) bypasses retrieval cooldown

### Thrown Weapons

**Cost**: 1 AP + 1 FAT (or 2 AP)

- Use the same melee weapon skill (Daggers, etc.)
- Apply ranged attack TV modifiers
- Thrown items are removed from equipped/inventory
- Can be retrieved after combat
- Physicality damage bonus applies (like melee)

---

## Damage Resolution

### Defense Sequence

When an attack succeeds (SV ≥ 0), damage is absorbed in order:

1. **Shield Defense** (only when the defender chose a shield block as their defense, see Active
   Defense: Shield Block; not after a dodge, parry or passive defense)
   - Shield Skill AS + 4dF+ vs TV 8
   - Success: Shield absorbs SV based on damage type rating
   - Shield durability reduced by absorbed SV

2. **Armor Defense** (passive, no action required)
   - Armor always absorbs SV based on its damage type rating
   - Armor Skill AS + 4dF+ vs TV 8: the RV shifts the amount absorbed, from -3 to +4 (see
     GAME_RULES_SPECIFICATION.md, Defense Sequence)
   - Armor durability reduced by absorbed SV
   - Multiple layers: outer absorbs before inner
   - Only armor covering hit location applies

3. **Damage Application**
   - Remaining SV determines damage to character
   - Absorption to exactly 0 still deals the SV 0 minimum (1d6÷3); only absorption that would take SV below 0 stops the hit
   - A triggered SV Max sets the remaining SV to 0, which also deals the minimum (see below)

### Multiple Damage Types and Bonus Damage

A hit can deal more than one damage type. Each type is its own SV, with its own damage roll, and is resolved against shield and armor **separately**, because armor absorbs different types at different rates. Each type's SV is the hit's SV plus that type's modifier.

- **A weapon with several types** (e.g. Cutting +4, Piercing +2) resolves one pass per type.
- **An equipped weapon's on-hit effects go only with its own attacks** (Rocky 2026-12-04): a weapon in the other hand adds neither its effects (for the target or the attacker) nor its bonus damage to an attack made with something else. A ring's, or any non-weapon item's, go with any attack.
- **Bonus damage** comes from effects: a buff, an equipped item's on-attack effect (a weapon's only when the attack is made with it, not one in the other hand), an unarmed attack's effect, the loaded round's "When fired" effect (only on a shot from that weapon), or special ammo (Shock, Hollow-point, Explosive). A bonus of a type the weapon doesn't deal is its own pass at the hit's SV + the bonus. A bonus of a type the weapon already deals adds to that type's modifier. Example: a sword with Cutting +4 and a flame effect of Energy +2, on a hit at SV 3, deals Cutting at SV 7 and Energy at SV 5. Each SV is reduced by the armor's Cutting and Energy ratings and rolled on its own.
- **When it's dealt** (each effect says; Rocky 2026-12-04):

  | Setting | Dealt | Example |
  |---|---|---|
  | Always (default) | Always; the armor's rating for its type decides how much gets through | A blaster bolt soaked by armor still does Bashing from its blast; a flaming sword |
  | If the weapon gets through | Only if the weapon's own damage got past shield and armor (any of its types did damage), armored target or not | Venom on a blade |
  | Only through armor | Only if there was armor at the hit location **and** the weapon's damage got through it | An anti-tank round's behind-armor effect; nothing special on a soft target |
  | Only against no armor | Only if there's no intact armor at the hit location | Hollow-point (Projectile +2) |

  "Always" and "only against no armor" are known before the hit is resolved, so they add to the weapon's modifier for their type (or are their own pass). The other two are their own pass after the weapon's, even for the weapon's own type. A bonus type of its own doesn't count as the weapon getting through.
- Critical-only bonuses (an `OnCritical` effect) count only on a critical: melee is judged on the SV, ranged on the round's RV.
- The ammo's damage modifier is not bonus damage: it is already in the ranged SV.
- Bonus damage is damage, not an effect: a grant that only adds damage, with no duration, leaves nothing on the target. It always hits the target, even from an effect that goes to the attacker (a vampiric blade's +2 Energy hits; its self-buff goes to the wielder).
- **Local play** (the Play page without a targeting exchange): the attacker's result lists the extra damage ("+2 Energy (always)", and what a critical adds) to tell the defender, alongside the AV or SV. The defender enters it in Damage Resolution, which resolves each type as its own pass, as above.

### Hit Locations

Determined by **1d12** roll:

| Roll | Location | Armor Slots |
|------|----------|-------------|
| 1 | Head* | Head, Face, Ears, Neck |
| 2-6 | Torso | Neck, Shoulders, Back, Chest, Waist |
| 7 | Left Arm | Shoulders, Arms(L), Wrists(L), Hands(L) |
| 8 | Right Arm | Shoulders, Arms(R), Wrists(R), Hands(R) |
| 9-10 | Left Leg | Waist, Legs, Ankles(L), Feet(L) |
| 11-12 | Right Leg | Waist, Legs, Ankles(R), Feet(R) |

*On roll of 1, roll 1d12 again: 1-6 = Head, 7-12 = Torso

### Damage Classes

| Class | Scale | Fantasy Examples | Sci-Fi Examples |
|-------|-------|------------------|-----------------|
| Class 1 | Normal | Human weapons, standard combat | Pistols, rifles, personal melee |
| Class 2 | Heavy (10×) | Vehicles, giant creatures | Powered armor, APCs, anti-materiel rifles |
| Class 3 | Massive (100×) | Armored vehicles, dragons | Tanks, gunships, mech suits |
| Class 4 | Siege (1000×) | Structures, legendary magic | Starship weapons, orbital strikes |

**Class Interactions**:
- Damage within its own class applies **as rolled**. When classes differ, the SV is scaled, never the rolled damage: at each shield/armor layer the SV is translated into that layer's class before it absorbs, and after the last layer into the target's class (×10 per class going down, so Class 2 SV 3 on an unarmored Class 1 target is rolled at SV 30 and Class 3 on Class 1 is ×100; ÷10 per class going up, rounded down). FAT, VIT and wounds come from that roll; they are never multiplied directly. See "Powered Armor and Vehicles" for a layered example
- Higher-class armor **absorbs** lower-class damage as 1 SV maximum (trivial damage)
- When damage **penetrates** from a higher DC to a lower DC target inside, SV is multiplied by 10×

### Armor Piercing (AP Offset) and Armor Vulnerable (SV Max)

Some weapons and ammunition modify how armor absorption works against them. These properties are defined per damage type on the weapon/ammo profile.

#### AP Offset (Armor Piercing)

AP offset reduces the armor's **base absorption value** before damage class scaling is applied. This represents rounds designed to penetrate armor material.

**Formula**: `effectiveAbsorption = max(0, rawAbsorption - apOffset)`

The reduced value is then processed through normal DC scaling.

**Example - AP Rounds vs Plate Armor**:
```
Attack: Rifle with AP 5 hits with SV 10
Target: Plate armor (absorption 12, DC1)

Step 1: Apply AP offset
  - Raw absorption: 12
  - AP offset: 5
  - Reduced absorption: max(0, 12 - 5) = 7

Step 2: Normal absorption
  - Armor absorbs 7 SV
  - Penetrating SV: 10 - 7 = 3
```

AP offset applies to both armor and shields. When merging weapon + ammo profiles, AP offsets are **summed**.

#### SV Max (Armor Vulnerable)

SV Max caps the effective Success Value when armor defense exceeds the threshold. This represents ammunition that works well against soft targets but is stopped cold by strong armor (e.g., hollow-point or soft-target rounds).

**Rule**: If total armor absorption > SvMax, the remaining SV after absorption is set to **0**: the round penetrates no further, but an SV of 0 still deals the SV 0 minimum (1d6÷3). Armor durability takes SvMax damage.

If total armor absorption ≤ SvMax (or SvMax is null), normal damage processing applies.

**Example - Soft-Point Rounds vs Heavy Armor**:
```
Attack: Pistol with SvMax 5 hits with SV 10
Target: Heavy armor (absorption 8, DC1)

Step 1: Check SvMax
  - Total absorption (8) > SvMax (5)
  - SvMax triggered!

Step 2: Apply cap
  - Remaining SV: 0 (round stopped by armor; SV 0 minimum damage, 1d6÷3, still applies)
  - Armor durability loss: 5 (takes SvMax damage)
```

**Example - Soft-Point Rounds vs Light Armor**:
```
Attack: Pistol with SvMax 5 hits with SV 10
Target: Light armor (absorption 3, DC1)

Step 1: Check SvMax
  - Total absorption (3) ≤ SvMax (5)
  - Normal processing

Step 2: Normal absorption
  - Armor absorbs 3 SV
  - Penetrating SV: 10 - 3 = 7
```

When merging weapon + ammo profiles, SvMax takes the **minimum** non-null value (most restrictive cap wins).

#### Combined AP Offset and SV Max

A weapon can have both AP offset and SV Max. AP offset is applied first (reducing armor absorption), then SV Max is checked against the resulting total absorption.

### Damage Class Escalation

When a weapon deals exceptionally high damage, the damage value itself determines the effective damage class. This allows powerful weapons or exceptional rolls to punch above their weight class.

| Damage Value | Effective DC | Notes |
|--------------|--------------|-------|
| 1-19 | Weapon's DC | Normal damage |
| 20-29 | DC 2 (minimum) | Crosses into "heavy" damage |
| 30-39 | DC 3 (minimum) | Crosses into "massive" damage |
| 40+ | DC 4 (minimum) | Crosses into "siege" damage |

**Key Rules**:
- The effective DC is the **higher** of the weapon's innate DC and the damage-based DC
- A DC1 pistol dealing 22 damage becomes DC2 damage against DC2 armor
- A DC2 railgun dealing 35 damage becomes DC3 damage against DC3 armor
- This scaling applies AFTER armor absorption at the weapon's base DC

**Example - Pistol vs Powered Armor**:
1. Pistol (DC1) scores SV 8, rolls 2d10 = 17 damage
2. DC2 powered armor absorbs DC1 damage as 1 SV → 16 damage gets through
3. 16 < 20, so damage remains DC1 against the wearer's DC1 body
4. Apply 16 damage to FAT/VIT per damage table

**Example - Pistol Critical vs Powered Armor**:
1. Pistol (DC1) scores SV 12 (critical!), rolls 4d10 = 28 damage
2. DC2 powered armor absorbs DC1 damage as 1 SV → 27 damage gets through
3. 27 is in 20-29 range = DC2 damage
4. Since target's body is DC1, this DC2 damage is devastating (×10 effect)

**Example - Railgun vs Tank**:
1. Railgun (DC2) scores SV 10, rolls 3d10 = 24 damage
2. Tank (DC3) armor absorbs DC2 damage as 1 SV → 23 damage
3. 23 is in 20-29 range = DC2 (no escalation, weapon already DC2)
4. 23 damage applied normally to tank systems

### Powered Armor and Vehicles (Layered Defense)

Powered armor and vehicles act as **layered defense**. The outer shell absorbs damage at its damage class, but any penetrating damage translates down to affect occupants inside.

**Powered Armor** (DC2):
- Provides DC2 protection to the wearer
- DC1 weapons deal 1 SV maximum (trivial scratches)
- Wearer's body remains DC1 inside the armor
- Armor has its own structure pool (typically 20-50)
- Characters can wear additional DC1 armor underneath

**Penetration and Translation**:
When damage exceeds the outer armor's absorption, the remaining SV penetrates and is **multiplied by 10×** as it translates down to the next damage class layer.

**Example - Arnie in Powered Armor**:
```
Arnie wears:
  - Powered Armor (DC2, absorbs 4 SV)
  - Blast-resistant shirt (DC1, absorbs 3 SV)

Attack: Railgun (DC2 weapon) hits with SV 5

Step 1: Powered Armor (DC2) absorbs damage
  - Armor absorbs 4 SV
  - 1 SV penetrates the outer shell

Step 2: Penetrating damage translates to DC1
  - 1 SV at DC2 → 10 SV at DC1 (×10 multiplier)
  - This represents the catastrophic effect of a heavy round
    punching through into the vulnerable interior

Step 3: Inner armor (DC1) absorbs remaining damage
  - Blast shirt absorbs 3 SV
  - 10 - 3 = 7 SV reaches Arnie

Step 4: Damage resolution
  - Roll damage at SV 7 against Arnie normally
  - SV 7 = 2d8 damage dice
```

**Vehicles** (DC2-3):
- Hull absorbs damage at vehicle's DC
- Penetrating damage affects crew at DC1 (×10 per class difference)
- Crew compartment may have separate armor rating
- Hull damage vs crew damage tracked separately
- Disabled vehicles may still provide cover
- See [Ranged Weapons (Sci-Fi)](RANGED_WEAPONS_SCIFI.md) for vehicle-scale weapons

**Example - Tank Crew**:
```
Tank (DC3, absorbs 6 SV) hit by anti-tank missile (DC3) at SV 8

Step 1: Tank hull absorbs 6 SV → 2 SV penetrates
Step 2: 2 SV at DC3 → 20 SV at DC2 → 200 SV at DC1
        (This is catastrophic - crew is killed instantly)
```

**Targeting Weak Points**:
- Called shot to weak point: -4 AS penalty
- Success: Damage bypasses outer armor entirely (no absorption)
- Examples: Vision slit, joint, exhaust port, sensor array

### SV to Damage Conversion

See [GAME_RULES_SPECIFICATION.md](GAME_RULES_SPECIFICATION.md) for full damage tables.

---

## Combat Example

**Situation**: Aldric (Swords AS 14, Dodge AS 11, 5 Available AP, FAT 12) faces a Goblin (Daggers AS 8, Dodge AS 9, 3 Available AP).

**Round 1**:

1. **Phase 0**: Aldric wants to strike before the Goblin can, so he buys back 1 phase
   (1 AP + 1 FAT → Now 4 AP, FAT 11). The Goblin buys back none.

2. **P−1, Aldric attacks**:
   - Cost: 1 AP + 1 FAT → Now 3 AP, FAT 10
   - Roll: 14 + 4dF+ (+2) = 16 AV
   - Goblin defends (passive, no AP): TV = 9 - 1 = 8
   - SV = 16 - 8 = 8 → Hit! Proceed to damage.

3. **P, the Goblin attacks** (3 AP):
   - Cost: 1 AP + 1 FAT → Now 2 AP
   - Roll: 8 + 4dF+ (+1) = 9 AV
   - Aldric actively dodges (1 AP + 1 FAT → Now 2 AP, FAT 9)
   - Aldric rolls: 11 + 4dF+ (+2) = 13 TV
   - SV = 9 - 13 = -4 → Miss!

4. **P+1, Aldric attacks again**: his regular action, held past P; the Goblin keeps its last 2 AP:
   - Cost: 1 AP + 1 FAT → Now 1 AP, FAT 8
   - Penalty: -1 AS for multiple action
   - Roll: 13 + 4dF+ (-1) = 12 AV
   - Goblin still passive: TV = 8
   - SV = 12 - 8 = 4 → Hit!

Nobody acts after P+1, so the round ends.

**End of Round**:
- Aldric: Recovers FAT/4 = 2 AP (now 3 AP), +1 FAT baseline
- Goblin: Recovers FAT/4 AP, +1 FAT baseline

---

## Special Combat Actions

### Knockback

**Cost**: 1 AP + 1 FAT (or 2 AP)

Weapons with knockback capability can stun instead of damage:

- On success, target cannot act for **SV seconds**
- No damage dealt
- Useful for controlling enemies or creating escape opportunities

### Disarm

Disarm allows a character to attempt to knock a weapon or item out of an opponent's hands.

**Cost**: 1 AP + 1 FAT (or 2 AP)

**Mechanics**:
- Declare the target item or weapon before rolling AV
- Roll AV as normal
- Apply a **-2 AS penalty** for attempting to disarm
- If successful, the target drops the item or weapon
- Critical hits on disarm attempts may trigger additional effects (e.g., breaking the weapon)

### Called Shots

Called shots allow a character to target a specific body part of an opponent, potentially bypassing armor or inflicting additional effects.

**Cost**: 1 AP + 1 FAT (or 2 AP)

**Mechanics**:
- Declare the target location before rolling AV
- Roll AV as normal
- Apply a **-2 AS penalty** for targeting a specific location
- If successful, damage is applied to the chosen location, ignoring any armor not covering that location
- Critical hits on called shots may trigger additional effects (e.g., disarming, stunning)

### Stun or Knockout

Stun or Knockout allows a character to attempt to temporarily incapacitate an opponent, preventing them from taking actions for a short duration.

**Cost**: 1 AP + 1 FAT (or 2 AP)

**Mechanics**:
- Declare the target opponent before rolling AV
- Roll AV as normal
- Apply a **-2 AS penalty** for attempting to stun or knockout
- If successful, the target is stunned or knocked out for **SV seconds**
- Critical hits on stun or knockout attempts may trigger additional effects (e.g., longer duration, additional penalties)
- A "stun" is an effect on the target, like a wound - it goes in the target's status effects list and temporarily sets the target's FAT to 0.

---

## Combat Status Effects

### From Wounds

Each wound causes:
- **1 FAT damage** every 2 rounds
- **-2 AV penalty** to all actions (cumulative per wound)

Location-specific effects:
- **2 wounds to arm**: Arm is useless
- **2 wounds to leg**: Leg is useless
- **2 wounds to head**: Severe perception/mental penalties
- **2 wounds to torso**: Breathing difficulties, extra FAT drain

### From Low Health

See [ACTION_POINTS.md](ACTION_POINTS.md) for low FAT/VIT effects on action capability.

---

## Implementation Notes

### Combat Action Resolution Flow

1. Phase 0: collect everyone's buy-back declarations at once; charge n × (1 AP + 1 FAT, or 2 AP) for n phases
2. Run the timeline from the earliest phase (P−n) through P and later; in each phase, each acting character declares action and target
3. Check AP/FAT availability
4. Apply multiple action penalty if applicable; charge 1 AP + 1 FAT (or 2 AP) extra for a bought-forward action (one after the regular action)
5. Apply any boosts
6. Attacker rolls AV
7. Defender chooses active or passive defense
8. Calculate TV
9. Calculate SV
10. If hit, resolve defense sequence
11. Apply damage
12. Deduct AP/FAT costs
13. When everyone in the phase has acted, go to the next phase; end the round when nobody acts any further

In a targeted exchange (an attack between two characters at a table) each side's cost is paid when
it locks in and given back if it is unlocked or the exchange is called off before it resolves: see
[TARGETED_EXCHANGE.md](TARGETED_EXCHANGE.md) for when costs are charged and refunded, and who does it.

### Required Tracking

Per character during combat:
- Available AP (changes each action)
- Current FAT (changes each action)
- Actions taken this round (for -1 penalty)
- Active cooldowns (seconds remaining)
- Parry mode status
- Active status effects (wounds, buffs, debuffs)
