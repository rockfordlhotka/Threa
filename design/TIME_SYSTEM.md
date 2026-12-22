# Time System

## Overview

The Threa time system provides structure for action resolution, recovery mechanics, and long-term effect processing. Time is measured in discrete units that scale from combat-focused rounds to narrative-focused days and weeks.

---

## Time Units

| Unit | Duration | Primary Use |
|------|----------|-------------|
| **Round** | 3 seconds | Combat, action resolution |
| **Minute** | 20 rounds | Short-term effects, exploration |
| **Hour** | 60 minutes | Rest, vitality recovery, travel |
| **Day** | 24 hours | Long rest, major healing, narrative time |
| **Week** | 7 days | Long-term effects, training, crafting |

There is no **turn** (Rocky 2026-12-13, design/POWERS.md decision 47: "we could totally drop 'Turn' as it is
confusing"; it was 10 minutes here and about 10 seconds in older rules). Ten minutes is just 10 minutes:
the GM's +10 Min and an effect lasting 10 minutes.

---

## Round Structure

A round represents 3 seconds of game time and is the primary unit for combat and action resolution.

### Round Phases

Everything in a round happens simultaneously; there is no initiative order. Each round is a
timeline of phases around the **primary phase** P (full rule:
[Rounds and Timing](GAME_RULES_SPECIFICATION.md#rounds-and-timing)):

1. **Phase 0 (declare):** all at once, characters may buy back **n phases**, for **n × (1 AP + 1 FAT)** (or 2 AP each), to get an extra action at P−n
2. **The timeline (... P−1, P, P+1 ...):** earlier phases resolve first; characters in the same phase act simultaneously.
   Every character has a regular action at P, or held to any later phase for free; more actions go in later phases
   and cost 1 AP + 1 FAT (or 2 AP) extra. Every action after a character's first takes −1 AS

When nobody wants to act any further (or nobody has AP left), **End of Round Processing** follows.

### The Round Timeline

The GM runs the round, one step at a time; the app tracks where it is
(`GameMechanics/Time/RoundPhaseService.cs`, state in the singleton `RoundPhaseTracker`):

1. **Call for buy-backs** (phase 0). Each character declares how many phases they buy back
   (0 up to what they can pay while keeping enough for the action: 1 AP + 1 FAT, or 2 AP) and
   how they pay. Players declare on the Play page; the GM enters declarations made out loud,
   and the NPCs'. Declarations stay hidden, even from the GM, until the GM closes the call.
2. **Close buy-backs.** The buy-backs are revealed and charged: n × (1 AP + 1 FAT), or 2 AP each.
   A character who can no longer pay (they spent AP since declaring) doesn't get the phase.
3. **Play a phase** like P−2, then the next phase anyone bought back to, and so on (phases
   nobody bought back to are skipped).
4. **Play the primary phase P.** Everyone may take their regular action, or hold it.
5. **Call for buy-forwards** for P+1. Each character declares, at once and hidden, whether they
   act in P+1: with their **held regular action** (free, once a round) or an **extra action**
   (1 AP + 1 FAT, or 2 AP, on top of the action's own cost).
6. **Close the call** (extra actions are charged) and **play P+1**. Repeat 5 and 6 for P+2 and on.
7. **End the round** when nobody acts further: end-of-round processing runs on every
   character (`TableTimeService.AdvanceRoundsAsync`) and the next round starts at step 1.
   The GM can end the round at any step.

Everyone sees the current phase and who acts in each phase. Nothing stops a character acting
outside their phase: the GM runs the table and the app leaves that call to the GM. The timeline
is in memory: a server restart starts the round's timeline again (the table's round and the
characters' AP and FAT are saved as usual). Starting or ending combat, or advancing a round,
starts a fresh timeline.

### Action Phase

In the phase they act in, a character may:

- **Act**: Spend AP (and optionally FAT) to perform actions
- **Pass**: Take no action, preserving Available AP for later rounds
- **Delay**: Wait for a specific trigger (uses reaction mechanics)

**Multiple Actions Per Round**: Many actions (like melee attacks) can occur multiple times within a round. The limiting factor is Available AP, not an arbitrary action count.

### End of Round Processing

At the end of each round, the following occur in order:

1. **Effect Processing**
   - Process all active effects (wounds, DoTs, buffs, debuffs)
   - Effects add damage/healing to pending pools
   - This happens BEFORE natural recovery so recovery can offset the damage
   - Casting-time concentrations that complete this round carry out their action, so **full-round
     and longer actions take effect here** (ACTIONS.md "How Long an Action Takes")

2. **Fatigue Recovery**
   - Recover 1 FAT to pending healing pool (baseline recovery)
   - Modified by VIT level (see [GAME_RULES_SPECIFICATION.md](GAME_RULES_SPECIFICATION.md))
   - This recovery is added to the pending healing pool AFTER effects add damage
   - This allows natural recovery to offset damage from effects and actions in the same round

3. **Pending Damage/Healing Application**
   - Apply half of each pending pool (FAT and VIT)
   - Round up to ensure pools eventually reach zero
   - When FAT drops to 0 or below: excess FAT damage (including what is still pending) plus 2 goes to VIT; FAT damage while FAT is already 0 has no effect
   - VIT stops at 0 when the damage kills - no overflow wounds are added (GAME_RULES_SPECIFICATION.md "Death and the chronicle")

4. **Action Point Recovery**
   - Recover FAT / 4 AP (minimum 1)
   - Return Locked AP to Available
   - Reset Spent AP to 0
   - Recovery stops at Max AP (AP already above Max is kept)

5. **Cooldown Advancement**
   - Active cooldowns progress by 1 round (3 seconds)
   - Completed cooldowns make their actions available

6. **Duration Tracking**
   - Check for minute/hour boundaries
   - Process time-based events

---

## Action Timing

### Instant Actions

Most combat actions complete within a round and can be performed multiple times per round (AP permitting):

- Melee attacks
- Dodging/Defending
- Parrying
- Movement (minor repositioning)
- Casting most spells

### Cooldown Actions

Some actions require preparation time before they can be performed:

| Action | Typical Cooldown | Can Be Prepped? |
|--------|------------------|-----------------|
| Ready arrow (bow) | Skill-based (see below) | Yes (limited quantity) |
| Reload crossbow | 1-2 rounds | Partially (pre-wound) |
| Reload firearm | Varies by weapon | Yes (magazines) |
| Retrieve item from backpack | 1 round | Yes (move to accessible slot) |
| Drink potion | Instant if in hand | 1 round if stored |
| Cast ritual spell | Multiple rounds | No |

#### Ranged Weapon Cooldowns

Cooldown between shots varies by skill level:

| Skill Level | Cooldown |
|-------------|----------|
| 0 | 6 seconds (2 rounds) |
| 1 | 5 seconds |
| 2 | 4 seconds |
| 3 | 3 seconds (1 round) |
| 4-5 | 2 seconds |
| 6-7 | 1 second |
| 8-9 | 0.5 seconds |
| 10+ | No cooldown |

**Note**: Sub-round cooldowns (< 3 seconds) allow multiple shots per round.

### Cooldown Interruption

Cooldowns can be interrupted by:
- Taking damage
- Performing a different action
- Being knocked down or stunned

**Interruption Effects**:

| Cooldown Type | On Interrupt |
|---------------|--------------|
| **Resettable** | Progress resets to 0% (e.g., concentration spells) |
| **Pausable** | Progress freezes, resumes when action continues (e.g., reloading) |

The specific behavior is defined per action/item.

---

## Long-Term Time Events

Certain game effects are processed at longer intervals. The GM triggers these time events through the assistant, affecting all tracked characters and NPCs.

### End of Minute (20 rounds)

- Check for short-duration spell expirations
- Process poison/toxin effects
- Update environmental hazard exposure

### End of Hour

- **Vitality Recovery**: Restore 1 VIT (if VIT > 0)
- Extended rest benefits
- Travel distance calculations
- Long-duration spell checks

### End of Day

- Full rest recovery (if applicable)
- Daily spell/ability resets
- Narrative time advancement
- Condition/disease progression

### End of Week

- Long-term healing
- Training progression
- Crafting project advancement
- Major world event processing

---

## Time Event System (Application)

The character assistant tracks time and triggers events when the GM advances time:

### Event Types

```
EndOfRound      - Every 3 seconds during active time
EndOfMinute     - Every 20 rounds
EndOfTurn       - Every 10 minutes (200 rounds)
EndOfHour       - Every 60 minutes
EndOfDay        - Every 24 hours
EndOfWeek       - Every 7 days
```

### Event Propagation

When a time event is triggered:

1. GM initiates time advancement through the assistant
2. Event propagates to all tracked characters/NPCs
3. Each entity processes relevant effects for that time unit
4. All shorter time units are also processed as needed
   - Example: EndOfHour triggers 60 EndOfMinute events and 1200 EndOfRound events (or summarized equivalent)

### Time Skips Are Simulated Rounds

Rocky 2026-12-06: "in rounds" the GM advances time one round at a time and each round does its
bookkeeping (End of Round Processing above). "Out of rounds" the GM skips minutes, hours,
days or more, and a skip of N rounds must come out **exactly as N rounds would**: the same pools,
wound damage, effect expiries, next effects, recovery, passing out and death, each at the moment it
happens. A skip has no rules of its own, and nothing piles up for the end of the skip.

- **Efficiently**: a round in which nothing can happen isn't processed one at a time. A round is
  *quiet* when no pending damage or healing is waiting, FAT and VIT are both 4+ and the character
  is conscious (so no Focus roll is due; or knocked out by the GM, who alone brings them round),
  AP is full, no time mark that recovers something falls in it, and no effect acts in it. A run of
  quiet rounds is jumped in one step: the clock moves, FAT recovers 1 a round (VIT 5+) up to its
  maximum, and each effect's counters move on. Every other round is processed as a real round.
  So a quiet day costs almost nothing, and a wound (damage once a minute) costs about one real
  round a minute.
- **Each effect says when it next acts** (its damage or healing tick, a wound's damage every 20
  rounds, its end, a drug's heal interval). Effects that do nothing per round (a stance, a worn
  item's modifiers, a buff without ticks) never stop a jump.
- **Passing out and death happen when they happen**: checked each processed round, as in rounds.
  A character who dies during a skip is dated at that moment and stops being processed.
- **Recovery at time marks** (Recovery Summary below) applies in rounds and in skips alike, when a
  round's end crosses the mark: 1 VIT every hour while VIT is above 0 and below its maximum, and
  FAT once a minute at VIT 4, once every 30 minutes at VIT 3, once an hour at VIT 2. Marks count
  from game time 0 (every 60 s, 1,800 s, 3,600 s). (Until 2026-12-06 rounds had none of these
  and skips approximated them.)
- A deferred action that completes during a skip (a reload, medical healing) is carried out at
  that moment, as at the end of a round.
- Whether anyone would die or pass out is known before the skip is saved: the GM is warned
  first (below).

### Warning the GM Before a Skip

Rocky 2026-12-06: a wounded character really can die over a skip of minutes or hours; watching for
that is the GM's job, and the assistant warns them first. Before advancing time or setting the
clock forward on an active table, the GM table runs the skip on freshly loaded copies of the
table's characters (the same simulation, never saved; deferred actions of concentrations that would
complete aren't carried out) and, if anyone would **die** or **pass out**, asks first:

> During this time skip: Tired may pass out after 1 round; Wounded dies after about 47 minutes.
> [Skip anyway] [Cancel]

Deaths come from the pools and are what will happen; passing out depends on Focus rolls, so it
"may" happen (the check rolls them once). Nothing to warn about: no question. A character the check
couldn't load, or a check that fails, is said too. The check runs on the characters as stored: a
skip taken while targeted exchanges are still open settles them first (their hits land in the
pending pools), and the check doesn't count those hits, so end the round first in combat. Ending a round doesn't ask (the GM watches
rounds as they go). `TableTimeService.PreviewAdvanceAsync`/`PreviewSetTimeAsync` →
`TimeAdvancementService.PreviewTimeSkipAsync` → `TimeSkipPreview`.

### Combat vs Narrative Time

| Mode | Time Tracking | Event Processing |
|------|---------------|------------------|
| **Combat** | Round-by-round | Full detail, per-round events |
| **Exploration** | Ten minutes at a time | Summarized, skip by minutes |
| **Travel** | Hour-by-hour | Highly summarized, key events only |
| **Downtime** | Day/Week | Narrative summary, major events |

### The Table Clock

A table's game time is `StartTimeSeconds + CurrentRound × 3`. All GM time controls go through
`TableTimeService` (`GameMechanics/Time/TableTimeService.cs`), which the GM page and headless
callers share:

- **Start combat** restarts the round counter at 1 **without moving the clock**, clears every
  character's round state, and refills everyone's AP to Max (`Available = max(Available, Max)`,
  so a surplus above Max stays) — Rocky, 2026-12-22.
- **End combat** leaves the round counter and the clock where they are, and refills everyone's
  AP to Max the same way (round state cleared as well). Both refills run inside the one shared
  round-state clear (`TimeAdvancementService.ClearRoundStateAsync`).
- **Advance rounds** runs end-of-round processing on every character at the table, once per round.
- **Advance time / set time** processes the time that passed in the largest unit that divides it
  evenly (2 hours = 2 × EndOfHour, 90 minutes = 9 × EndOfTurn), otherwise in whole minutes;
  under a minute, in whole rounds. Setting the clock back processes nothing.
- Characters are processed from the clock as it was before the change, so afterwards each
  character's own clock matches the table's.
- Only an active table (not lobby, paused or ended) can start combat or advance; in the lobby,
  setting the time sets the session's start time.

---

## Recovery Summary

| Recovery Type | Timing | Amount | Conditions |
|---------------|--------|--------|------------|
| FAT (baseline) | End of round | 1 FAT | No pending FAT damage |
| FAT (low VIT) | Varies | 1 FAT | Modified by VIT level |
| VIT (baseline) | End of hour | 1 VIT | VIT > 0 |
| AP | End of round | FAT/4 (min 1) | Always |
| Wounds (natural) | Per 4 hours | 1 wound | Resting |

### VIT-Modified FAT Recovery

| Current VIT | FAT Recovery Rate |
|-------------|-------------------|
| 5+ | 1 per round (3 seconds) |
| 4 | 1 per minute |
| 3 | 1 per 30 minutes |
| 2 | 1 per hour |
| 1 | None |
| 0 | Dead |

---

## Game Time and Fictional Date/Time

### Elapsed Game Time

Game time is tracked as a `long` value representing the number of seconds since the start of the table (time 0). This value is incremented as the GM advances time through various time units:

| Time Advancement | Seconds Added |
|------------------|---------------|
| End of Round | 3 |
| End of Minute | 60 |
| End of Hour | 3600 |
| End of Day | 86400 |
| End of Week | 604800 |

**Storage**: Add `ElapsedSeconds` (long) to the `GameTable` entity to track total elapsed game time.

### Fictional Date/Time Mapping (Future Feature)

Different game scenarios may use different calendar systems:
- **Fantasy**: "The 10th day of Mongroth in the year 123"
- **Sci-Fi**: Stardate 47634.2
- **Modern**: Standard Gregorian calendar
- **Post-Apocalyptic**: "Day 347 After the Fall"

**Planned Implementation**:

1. Each table/campaign defines a `TimeFormat` configuration that includes:
   - Calendar system type (Gregorian, custom fantasy, stardate, etc.)
   - Starting date/time in that system (mapping ElapsedSeconds = 0 to a specific date)
   - Format string for display

2. A `TimeFormatter` service converts `ElapsedSeconds` to displayable date/time strings based on the table's configuration

3. The player and GM screens display the formatted fictional time

**Note**: For initial implementation, display raw elapsed time as days/hours/minutes/seconds until the calendar system is built.

---

## Implementation Notes

### Time Tracking Requirements

The application needs to track:

- Current round number (within combat/encounter)
- Elapsed rounds since last minute/hour boundary
- Active cooldowns per character (seconds remaining)
- Active durations per effect (rounds/minutes remaining)
- Pending damage/healing pools per character

### Event Handler Interface

Each tracked entity should respond to time events:

```
OnEndOfRound()    - AP recovery, pending damage, cooldowns
OnEndOfMinute()   - Short-term effect processing
OnEndOfTurn()     - Exploration-scale processing
OnEndOfHour()     - VIT recovery, long-term effects
OnEndOfDay()      - Daily resets, condition updates
OnEndOfWeek()     - Training, crafting, major progression
```

### Interrupt Capability

The assistant app must provide a way for the GM (or player) to **interrupt** a long-running action:

- Interrupt cancels or pauses an in-progress cooldown action
- Effect depends on action type (resettable vs pausable)
- Beyond the mechanical interrupt, narrative consequences are determined by the GM
- Examples: interrupting an aim action, stopping a reload mid-progress

### Related Systems

- **Action Points**: See [ACTION_POINTS.md](ACTION_POINTS.md) for AP mechanics
- **Health Pools**: See [GAME_RULES_SPECIFICATION.md](GAME_RULES_SPECIFICATION.md) for FAT/VIT
- **Combat**: See [COMBAT_SYSTEM.md](COMBAT_SYSTEM.md) for combat actions and resolution
- **Effects**: See [EFFECTS_SYSTEM.md](EFFECTS_SYSTEM.md) for wounds, conditions, buffs, spell effects
