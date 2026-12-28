# Movement System

## Overview

Movement in Threa covers how characters navigate the battlefield and the world. Movement interacts with the Action Points system and affects combat positioning. Movement uses the same **power-of-2 range system** as ranged combat.

Movement actions follow the universal action resolution framework defined in [ACTIONS.md](ACTIONS.md). This document provides movement-specific rules.

---

## Range and Distance

```
Distance (meters) = Range Value²
```

| Range Value | Distance (meters) | Description |
|-------------|-------------------|-------------|
| 0 | 0 | Touch/contact |
| 1 | 1 | Adjacent/reach |
| 2 | 4 | Short distance |
| 3 | 9 | Across a room |
| 4 | 16 | Across a large room |
| 5 | 25 | Maximum combat sprint |

---

## Combat Movement (Per Round)

Within a combat round (3 seconds), movement is categorized by range and action cost.

### Free Positioning (No Action Cost)

Characters can adjust position up to **Range 2 (4 meters)** without spending an action:

- Stepping aside, shifting stance
- Circling an opponent
- Minor tactical repositioning
- Moving within melee engagement

This free movement can occur at any point during the character's turn.

**Turning** to face another way is always free and isn't movement (Rocky 2026-12-07). Facing has no
effect on attacks or defense (no flanking or rear arcs); it only says where a carried directional
light (a flashlight) points. On the battle map a token is turned by hand, so a side-step keeps its
facing (`TokenTurner`: no action, never metered; BATTLE_MAP.md "Facing (stage 13)").

### Sprint Action

**Cost**: 1 AP + 1 FAT (or 2 AP)

Move up to **Range 3 (9 meters)** as an action:

- Can be performed before or after another action in the same round
- Subject to the -1 AS multiple action penalty if combined with other actions
- Useful for closing distance or tactical repositioning

### Full-Round Sprint

**Cost**: All actions for the round

Move up to **Range 5 (25 meters)**:

- Character dedicates entire round to movement
- No other actions possible: a **full-round action** (ACTIONS.md "How Long an Action Takes", Rocky
  2026-12-07): only before the character has acted, bought back time or spent AP this round; paid
  as an action (1 AP + 1 FAT, or 2 AP); the round's other AP is held until the round ends (as a rest
  holds it), so nothing else can be paid. Free positioning and 0-AP toggles still work
- Unlike other full-round actions, the movement happens during the round as the token is moved (the
  movement is the action); an **active defense** (allowed, paid from the held AP), or a failed Focus
  check against an attack while defending passively, spoils it: no more movement this round
- Built (issue #309 stage 1): `CombatService.Sprint` with `SprintKind.FullRound` starts a full-round
  action of kind Sprint (`FullRoundActions`); `TokenMover` refuses a metered move of a token whose
  round sprint is a full-round one once that action isn't running ("X's full-round sprint was spoiled:
  no more movement this round")
- Maximum distance a human can cover in one round
- Used for fleeing, charging across open ground, or pursuit

### Prone and Crouching

A character stands, crouches or lies prone (Rocky 2026-12-08; battle map stage 21, BATTLE_MAP.md
"Prone and crouching (stage 21)"):

- **Going down is free**: dropping to a crouch or prone takes no action, in combat or out. Rising
  from a crouch to standing is free too.
- **Standing up from prone** (to standing or to a crouch) is an **action** in combat: 1 AP + 1 FAT,
  or 2 AP, ending concentration and parry mode like any action, and refused while a full-round
  action holds the round's AP. Out of combat it is free.
- **A prone character crawls**: its round's movement limit is **1 m** while it is prone, whatever
  sprint it has taken, and it can't sprint (stand up first). What it moved this round still counts
  once it stands: a character that crawled 1 m and stood up has 3 m of free positioning left.
- **Crouching doesn't change movement.**
- Against a **ranged** attack, a crouching or prone target is +2 TV each (COMBAT_SYSTEM.md "Target
  Value Modifiers"); the battle map fills it in from the token, and the defender (or the GM) can
  change it on the exchange.
- Built: `TokenPostureSetter` (who may move the token may set it; the GM's changes are never
  charged), `CombatService.StandUp`/`StandUpRefusal`, `MapMovement.LimitMeters(..., prone)` and
  `GameRules.CrawlMetersPerRound`.

### Combat Movement Summary (Human)

| Movement Type | Range | Distance | Cost |
|---------------|-------|----------|------|
| Free positioning | 0-2 | 0-4m | None |
| Sprint action | 3 | 9m | 1 AP + 1 FAT |
| Full-round sprint | 5 | 25m | Full round |
| Crawling (prone) | 1 | 1m | None (standing up: 1 AP + 1 FAT) |

---

## Travel Movement (Sustained)

For extended travel over time, movement rates are measured per round but calculated for long-distance travel with associated fatigue costs.

### Human Travel Rates

| Movement Type | Speed (per round) | Speed (per hour) | FAT Cost |
|---------------|-------------------|------------------|----------|
| Walking | 4m | 4.8 km | 1 FAT per 2 km |
| Endurance running | 10m | 12 km | 1 FAT per km |
| Burst running | 12m | 14.4 km | 1 FAT per 6m |
| Fast sprinting | 16m | 19.2 km | 1 FAT per 5m |

### Travel Fatigue

- **Walking**: Sustainable for long periods with minimal fatigue
- **Endurance running**: Sustainable pace for trained characters
- **Burst running**: Short-term speed boost, fatiguing
- **Fast sprinting**: Maximum effort, extremely fatiguing

**Example**: A human with FAT 15 walking 2 km:
- Distance: 2,000m
- FAT cost: 1 FAT per 2 km = 1 FAT
- Time: 2,000m ÷ 4m per round = 500 rounds = 25 minutes

**Example**: A human with FAT 15 sprinting 80m:
- Distance: 80m
- FAT cost: 1 FAT per 5m = 16 FAT (would exhaust the character)
- Time: 80m ÷ 16m per round = 5 rounds = 15 seconds

---

## Movement Modifiers

### Encumbrance

*To be documented: movement penalties based on carried weight relative to carrying capacity*

### Difficult Terrain

| Terrain Type | Effect |
|--------------|--------|
| Rough ground | -1 Range category |
| Dense vegetation | -1 Range category |
| Steep slope (up) | -1 Range category |
| Steep slope (down) | No penalty |
| Water (shallow) | -1 Range category |
| Water (deep) | Special rules (swimming) |

### Impassable and Clear Ground

A chasm, lava or deep water can't be walked into, in or out of combat; it doesn't get in the way of sight, light,
cover, ranged attacks or a melee weapon's reach. A bridge or a plank is clear ground: a way over whatever is
under it, difficult or impassable. A character who falls or is pushed in can climb back out the nearest way, but not
cross. Flying, swimming and climbing across are the GM's to move for now.

### Species Differences

*To be documented: movement rate modifiers for non-human species*

---

## Special Movement

### Climbing

*To be documented*

### Swimming

*To be documented*

### Jumping

*To be documented*

### Falling

*To be documented*

---

## Leaving Melee Range

Moving from Range 1 (melee) to Range 2+ from an opponent:

- Requires at least free positioning (Range 2)
- May allow opportunity attack from opponent (GM discretion)
- Defensive movement (backing away) may avoid opportunity attacks

---

## Implementation Notes

**Sprinting (built):** `CombatService.Sprint(character, SprintKind, cost)` with refusals from
`SprintRefusal`, used by the Play page's Sprint (the combat screen's Other tiles). Both sprints are
actions: they end concentration and parry mode and count for the multiple-action penalty. There
is no roll: the distance (`Sprinting.Meters`, 9 m or 25 m) is what the character may move this
round; the battle map, when a table has one, measures moves against it. Nothing stops a second
sprint action in the same round, but it adds nothing: sprints don't add up (Rocky 2026-12-08,
issue #293 questions 10 and 24), the highest sprint taken sets the round's limit.

**On the battle map (built, BATTLE_MAP.md "Built (stage 8)"):** in combat each token records the
meters moved this round and the sprint taken; a round allows 4 m, 9 m with a sprint, 25 m with a
full-round sprint, the highest taken (sprints don't add up; Rocky 2026-12-08). A player's move past
it is refused and the map offers the sprint that would allow it, paid through
`CombatService.Sprint` and moved in one go (`TokenMover`); the Sprint tile raises the map's limit
too (`TokenSprintRecorder`). A move whose path crosses difficult terrain has a limit one range
category lower (4 m → 1 m, 9 m → 4 m, 25 m → 16 m). Impassable ground stops a move at its edge, and clear
ground is a way over it (`MapGround`). Leaving an opponent's melee reach (the longest
reach of its equipped melee weapons, Range 1 or 2, by distance: BATTLE_MAP.md "Built (stage 17)") is logged
for the GM ("may allow an opportunity attack, GM's call"); a character who has moved this round
gets "moving" filled in on attack and defense. Round end, time skips and combat's start and end
clear the round's movement.

The movement system should track:
- Character position relative to others (range values)
- Movement taken this round (free vs action)
- Terrain effects on movement
- Cumulative travel fatigue for extended journeys

Movement is primarily narrative in tabletop play, with the assistant tracking relative distances when needed for ranged combat and area effects.
