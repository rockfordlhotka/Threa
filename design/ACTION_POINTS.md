# Action Points System

## Overview

Action Points (AP) represent a character's capacity to perform actions during combat and other time-critical situations. AP provides a resource management layer that interacts with Fatigue (FAT) to create tactical decisions about action economy.

---

## Maximum Action Points

A character's maximum AP is calculated from their total accumulated skill levels across all skills:

```
Max AP = TotalSkillLevels / 20 (minimum 1)
```

**Examples**:
- New character with 10 total skill levels: Max AP = 1 (minimum)
- Developing character with 25 total skill levels: Max AP = 1 (25/20 = 1.25 → 1)
- Experienced character with 47 total skill levels: Max AP = 2 (47/20 = 2.35 → 2)
- Veteran character with 120 total skill levels: Max AP = 6 (120/20 = 6)

**Max AP limits recovery, not how much AP a character can hold** (see Action Point Recovery).

**Note**: Total Skill Levels is the sum of all individual skill levels the character has, not the count of skills. A character with Swords 3, Dodge 2, and Focus 4 has 9 total skill levels.

---

## Starting Action Points

**A new character starts at full AP** (Rocky, 2026-12-22): Available = Max AP, nothing spent or
locked. An NPC spawned from a template starts the same way — the template's Max AP is copied and
Available starts at it.

**Combat refills AP to Max** (Rocky, 2026-12-22), for every character at the table, players and
NPCs alike:

- **When combat starts** (`TableTimeService.StartCombatAsync`): every character's AP refills to
  Max, and the round state is cleared (ActionsTakenThisRound, Spent, Locked).
- **When combat ends** (`TableTimeService.EndCombatAsync`): every character's AP refills to Max,
  and the round state is cleared the same way.

Refill means `Available = max(Available, Max)`: a character holding **more** than Max (from
recovery, rest, or anything that grants AP) keeps the surplus — the refill never takes AP away.
Locked AP comes back with the round-state clear, so it refills too. Both happen inside the one
shared unit of work that clears the round state (`TimeAdvancementService.ClearRoundStateAsync`),
so the rule lives in one place.

Out of combat there is no refill: AP comes back through end-of-round recovery and rest only.

---

## Action Costs

Every action a character takes requires **1 AP** plus an additional cost that can be paid with either FAT or AP:

| Payment Option | AP Cost | FAT Cost | Total Resources |
|----------------|---------|----------|-----------------|
| Standard Action | 1 AP | 1 FAT | 1 AP + 1 FAT |
| Fatigue-Free Action | 2 AP | 0 FAT | 2 AP |

### When to Use Each Option

**Standard Action (1 AP + 1 FAT)**:
- Most common choice during combat
- Preserves AP for more actions
- Gradually depletes stamina over extended encounters

**Fatigue-Free Action (2 AP)**:
- Useful when FAT is critically low
- Preserves stamina for escape or recovery
- Limits total actions per round but avoids exhaustion penalties

### Action Examples

All of the following actions require the standard action cost:

- **Attack** (melee or ranged)
- **Defend** (dodge or parry)
- **Cast a spell**
- **Use a skill** (in time-critical situations)
- **Use an item** (potions, scrolls, etc.)
- **Move** (significant movement, not minor repositioning)
- **Special maneuvers** (knockback, disarm, etc.)

---

## Action Point Recovery

At the **end of each round**, characters recover AP based on their current Fatigue:

```
AP Recovery = Current FAT / 4 (minimum 1)
```

**Recovery Rules**:
- Recovery is calculated from **current FAT**, not maximum FAT
- At least 1 AP is always recovered, even at very low FAT
- Recovery can bring Available AP up to Max AP but not past it
- Max AP is not a cap on Available AP: a character can hold more than Max AP (e.g. AP set by the GM), and recovery never takes any away; AP locked by resting comes back in full
- Recovery happens automatically at round end

**Examples**:
- Character with FAT 16: Recovers 4 AP per round
- Character with FAT 8: Recovers 2 AP per round
- Character with FAT 3: Recovers 1 AP per round (minimum)
- Character with FAT 0: Recovers 1 AP per round (minimum, but likely cannot act due to exhaustion)

---

## Action Point States

AP exists in three states during a round:

| State | Description |
|-------|-------------|
| **Available** | AP that can be spent on actions |
| **Spent** | AP used this round: on actions, on buying time (phases bought back or forward), on toggling items, or on resting |
| **Locked** | AP held by a full-round action (a rest, a full-round sprint: [ACTIONS.md](ACTIONS.md#how-long-an-action-takes)); it returns in full at the end of the round, or at once if the action is spoiled |

### Paying for an Action

An action's cost is paid when the action is taken: the AP comes off Available and counts as
Spent, and the FAT comes off **current FAT at once** (it is not pending damage). The action's AS
is read before the cost is paid ([ACTIONS.md](ACTIONS.md)). Spending the last FAT is FAT
dropping to 0: the FAT = 0 penalty applies (FAT damage still pending spills into VIT, plus 2 VIT;
see below), and the VIT damage is taken **at once**, not through the pending pool. A cancelled
action gives back its AP and FAT, but a FAT = 0 penalty it caused stays.

A character who is passed out, at FAT 0 or at VIT 1 can't act at all, whatever AP they have (a
2 AP action included); they can still defend passively, and rest.
Every way of acting (targeted combat, the round timeline, the Play page's action modes,
NPC agents) pays the same way (`ActionPoints.PayAction` in code).

### End of Round Processing

1. Calculate recovery: `FAT / 4` (minimum 1)
2. Add recovery to Available
3. Return Locked AP to Available
4. Reset Spent to 0
5. Recovery stops at Max AP; Available above Max (or locked AP coming back) is kept

---

## Interaction with Low Health States

### Low Fatigue Effects

When FAT is critically low, the character may pass out (see [GAME_RULES_SPECIFICATION.md](GAME_RULES_SPECIFICATION.md), "Passing out and coming to"). A passed-out character can't act:

| Current FAT | Effect |
|-------------|--------|
| FAT = 3 | Focus check TV 5 at the end of each round, or pass out |
| FAT = 2 | Focus check TV 7 at the end of each round, or pass out |
| FAT = 1 | Focus check TV 12 at the end of each round, or pass out |
| FAT = 0 | Cannot act; on dropping to 0 or below, excess FAT damage + 2 VIT damage (nothing further while already at 0) |

**Note**: The Focus check is made at the end of the round, not per action: a conscious character acts normally (with the low-pool AS penalties). With FAT and VIT both low, one roll against the higher TV. A passed-out character comes to once FAT and VIT are both 4+, or on a successful Focus check at the end of a round; the GM can also knock a character out or bring them round.

### Low Vitality Effects

Severe injury affects both FAT recovery and action capability:

| Current VIT | Effect on Actions |
|-------------|-------------------|
| VIT = 3 | Focus check TV 7 at the end of each round, or pass out |
| VIT = 2 | Focus check TV 12 at the end of each round, or pass out |
| VIT = 1 | Passes out; cannot perform actions |
| VIT = 0 | Death |

---

## Rest Action

Characters can choose to rest instead of taking combat actions:

**Rest Mechanics** (a **full-round action**, [ACTIONS.md](ACTIONS.md#how-long-an-action-takes); built in
issue #309 stage 1):
- Costs AP (variable amount chosen by player), spent but not counted as an action
- Locks remaining Available AP for the round
- Character cannot take other actions that round (it ends any concentration and parry mode)
- At the end of the round, when the rest completes, adds equivalent FAT healing to the pending
  healing pool (before the pools apply, so it starts landing that round)
- An active defense (allowed, paid from the locked AP), a failed Focus check against an attack while
  defending passively, or dropping it spoils it: no FAT healing, the
  AP rested stays spent, the rest of the locked AP comes back
- Not allowed once the character has acted or spent AP this round (including an active defense or buying time)

**Example**: A character with 4 Available AP chooses to rest with 2 AP:
- 2 AP spent; the remaining 2 AP is locked
- No other actions possible until next round
- At round end: 2 pending FAT healing is queued, locked AP returns in full, and recovery fills up to
  Max AP (not past it)

---

## Strategic Considerations

### Resource Management

- **Early Combat**: Spend AP freely, FAT is abundant
- **Extended Combat**: Monitor FAT, consider fatigue-free actions
- **Escape Situations**: Preserve FAT for low-health Focus checks
- **Multiple Opponents**: Balance offense and defense AP allocation

### AP vs FAT Trade-offs

| Situation | Recommended Approach |
|-----------|---------------------|
| High FAT, Low AP | Standard actions (1 AP + 1 FAT) |
| Low FAT, High AP | Fatigue-free actions (2 AP) |
| Low Both | Rest action or retreat |
| High Both | Aggressive standard actions |

---

## Implementation Notes

### Calculation Summary

```
Max AP = TotalSkillLevels / 20 (minimum 1)
Recovery = CurrentFAT / 4 (minimum 1)
Standard Action = 1 AP + 1 FAT
Fatigue-Free Action = 2 AP
```

### Related Systems

- **Actions**: See [ACTIONS.md](ACTIONS.md) for the universal action resolution framework
- **Fatigue**: See [GAME_RULES_SPECIFICATION.md](GAME_RULES_SPECIFICATION.md) for FAT calculation and effects
- **Combat**: See [COMBAT_SYSTEM.md](COMBAT_SYSTEM.md) for combat-specific action rules
- **Time**: See [TIME_SYSTEM.md](TIME_SYSTEM.md) for rounds and timing
- **Movement**: See [MOVEMENT.md](MOVEMENT.md) for movement action rules
