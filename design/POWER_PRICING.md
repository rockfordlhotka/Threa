# Pricing a Power

**Status: decided (Rocky 2026-12-13), not built.** [POWERS.md](POWERS.md) decisions 41 and 49 ask for one pricing calculation in
GameMechanics: what TV, cost and difficulty a power should have, suggested in the skill editor and used for the
starter spells. Rocky 2026-12-13: his 2021 calculator "was a concept - if we have something better we should use
it". This is that model, built on his decisions 53-56: **casting is not powering**.

**Sources** (kept outside the repo): Rocky's 2021 spell list (116 spells, with a Fail column), his 2023 revision (77
spells) and three pricing sheets (2020 point-buy, 2020 cost ratings, the 2021 calculator). The 2021 calculator
reproduces 30 of his 70 priced 2023 spells' TVs within 1. A first model fitted to his TVs reproduced 60, but his
TVs top out at 13, and a good caster (AS 10-12, boosted to 14-16) makes those easily: Rocky wants big spells to be
a challenge at that level, and the effect's size paid for in power. So the TV below prices casting only, against
what casters of each level can do, not against his old TVs ([the comparison](#the-comparison) still shows them).

## Casting and powering

A spell is two things, priced two ways (decision 53):

- **Casting** is the normal skill mechanic: the roll against the spell's **TV**, paid as an action (AP and FAT),
  boosted with AP or FAT, plus the spell's own mana (colored and generic, decision 31). The TV is what this document
  prices: how hard the spell is to cast at all.
- **Powering** is the energy poured into what the spell does: X chosen before the roll (decision 40) and the
  straight-FAT pump after a success (decision 32), paid in **colorless mana (any school's) or FAT**, one for one,
  with Drive rolls turning VIT into FAT to keep going (decision 6). AP never powers a spell. Power is priced by what
  it buys, not by the TV: each point adds 1 to the damage against one target, ½ for an area (his sheets: "SV = X +
  RVs + 3", Fireball "SV + X/2"; decision 54), or whatever the spell says a point buys (duration, range steps).

Then the target's side (decision 55): on a successful cast, each target defends or resists against the cast's AV.

**What a caster can do** (AS = attribute + level - 5; 4dF+ makes 0 or better 62%, +1 38%, +2 19%, +3 6%):

| Caster (attribute 10) | A cantrip, full casting (TV 7) | Two extras skipped (TV 9) | On a whim: G, V and C skipped, a phase (TV 11) |
|---|---|---|---|
| Level 1 (AS 6) | 38% | 6% | 1% |
| Level 3 (AS 8) | 82% | 38% | 6% |
| Level 5 (AS 10) | 99% | 82% | 38% |
| Level 7 (AS 12) | ~100% | 99% | 82% |
| Level 9 (AS 14) | ~100% | ~100% | 99% |

That's his narrative: levels 1-3 cast minor spells usefully with all the extras (and can power them with FAT),
level 5 drops some extras, level 7+ casts simple spells almost on a whim. A major spell (TV 12-15) makes even a
level 5-7 caster boost the roll with AP and FAT, and its effect is powered with FAT and VIT on top: at TV 14 a
level 7 caster (AS 12) succeeds 19% of the time unboosted, 62% with +2.

## The casting TV

```
TV = 6 + ¾·Mana + Reach(range) + Reach(area) + Size + 2·Scales + 3·Control - Save      (rounded half up)

Reach(m) = w·log2(m) for m meters (0 for 1 m or less), per doubling of the distance or the area's diameter:
           w = ½ for a harmful power (damage, harm, fear, control), ¼ for any other
```

| Part | What it is |
|---|---|
| **Mana** | The cost's weight: each colored mana (or any-one-school mana, decision 51) counts 1, each generic ½. Power (X, the pump) doesn't count: it is paid in energy, not in difficulty |
| **Range** | The delivery's distance: its range value r is r² meters (`MapRange.Meters`) |
| **Area** | The area's **diameter** in meters (decision 56; `PowerDelivery.AreaMeters` is the radius, so twice that) |
| **Size** | A fixed effect built into the spell, other than damage, +1 TV a point: a fixed attribute, AS, AV or TV modifier, a protection (-n SV), a heal of n. **A spell's base damage is free**, like a weapon's (decision 61): damage SV = RVs + its base, more bought with power; the cost needs a mana per 2 points of base, colored up to 3 and generic past that (decision 64) |
| **Scales** | 1 when the effect's size grows with the roll on RVe or RVx (decision 45): "STR + RVe", "2^RVe gallons", a wall with RVe wounds. Damage that is only SV doesn't count |
| **Control** | 1 for hard control or a big change: stops the target acting, turns the body to vapour, opens a portal, reflects damage |
| **Save** | 1 when the target gets a defense or resistance roll against it |

Not in the base TV, because they're choices made when casting or paid as power:
- **Casting faster and skipping extras:** each step down the casting-time ladder and each of gestures, vocals or
  components skipped is **+1 TV** when casting (decisions 36-37). A spell is priced as cast in full.
- **Duration.** His durations mostly scale with the roll or the caster's level ("1 min per RVe", "1 min/lvl"), or
  are powered. A fixed long duration (hours, days, permanent) is a reason for the GM to add to the TV.

### Range and area are squared scales

Rocky 2026-12-13: "make sure area works given the x^2 nature of the concept", and "area and distance have the same
scale". A range value r is r² meters, so the steps aren't even: 1 → 2 is 1 m → 4 m, while 4 → 5 is 16 m → 25 m.
Reach charges each **doubling** of the distance or diameter the same, whichever step it falls on. He chose that over
whole steps: at +1 TV per range value his 2023 spells came out far too hard (Seek water 6 → 14), and "the
distance/range _does_ need to be cheaper"; whole-step alternatives (+1 per 3 range values, per doubling of the
value, per 2 values) fitted his TVs worse than ¼ per doubling.

He also wants big areas and long distances to be a challenge for a harmful spell, so a harmful power pays **½ per
doubling** and any other ¼ (a far-reaching sense or a wide light stays cheap):

| Range or area value | 1 | 2 | 3 | 4 | 5 | 6 | 7 |
|---|---|---|---|---|---|---|---|
| Meters (an area's diameter) | 1 | 4 | 9 | 16 | 25 | 36 | 49 |
| TV added, harmful | 0 | 1.0 | 1.6 | 2.0 | 2.3 | 2.6 | 2.8 |
| TV added, other | 0 | 0.5 | 0.8 | 1.0 | 1.2 | 1.3 | 1.4 |

**The limit** (decision 52; "it should require a ritual to reach orbit or another planet"): an ordinary activation
stops at range value 100, **10 km** (`GameRules.MaxPowerRangeValue`), for its range and its area's radius. Farther
is a ritual (an extended action), whose TV keeps adding Reach past 10 km.

**Pumping range or area** (power, decision 32) buys **range value steps** (one step per point, as the spell says),
on the same scale as the price.

**Converting his spells:** his Range and Area columns are range values; an area is a diameter, so area 4 is 16 m
across (an 8 m radius in the settings).

## What follows from the TV

- **Level** = TV - 5 (his rule): the skill level at which a caster with an attribute of 10 makes the TV on an
  average (0) roll.
- **Difficulty** (the spell skill's XP cost; SKILL_PROGRESSION.md "Suggested Difficulty Ratings"), by what a caster
  can do (the table above): TV 8 or less a **cantrip** (trained 3: levels 1-3 cast it), TV 9-11 **standard** (6),
  TV 12-13 **advanced** (9), TV 14 or more **master** (12). Untrained is trained + 3, as the mana skills' 6/9.
- **Fail penalty** (decision 50): -1 AS for F rounds, with **F = 2 per colored mana + 1 per generic + 2 for an X**.
  That is his Fail column's own pattern: it gives his 2021 value exactly for 87 of his 116 spells (the rest are a
  point or two apart, set by hand).

## Where it lives

- `GameMechanics/Powers/PowerPricing`: a static calculation from a power's settings (`PowerSettings`) giving the
  suggested TV, level, difficulty and fail penalty, with the breakdown (each part's points), so the editor can show
  why.
- The skill editor's Power section shows "Suggested TV 9 (level 4, standard): mana 1.5, range 1.6, ...", with a
  button to use it; the GM's TV is what's stored. The area field shows its range value beside the meters.
- The settings it reads that stage 1 doesn't have yet (the casting TV beside a save, the effect's size, which RV
  table scales it, control, harmful, the fail penalty, X and what a point of power buys, any-one-school mana) come
  with the activation stage, which uses them anyway. Until then the calculation takes them as inputs.
- The starter spells (decision 16) are Rocky's spells converted to these settings and **rebalanced to this model**
  (Rocky 2026-12-13: "I am not married to the old spreadsheet - I'd rather rebalance it to meet my goals"): each
  takes the casting TV here, its big damage moved into power; his old TV is kept only for reference.

## Decided

Rocky 2026-12-13 accepted the casting TV's shape (harmful range and area at ½ per doubling, others ¼; a fixed
built-in effect other than damage +1 TV a point, since decision 61; hard control +3; a save -1; duration not priced), the fail penalty from the cost (-1 AS
for F rounds), and the difficulty bands. **No cap on power** ("let's try with no caps"): a cast takes as much power
as the caster can pour in, limited only by their mana, FAT and VIT (through Drive). A failed cast loses the power it
was given (decision 3: spent whatever the roll), which is the price of a big one going wrong; the fail penalty stays
the cost's own (its X term is a flat 2 however much was poured).

**Rituals** gather more power over a longer time; decided as [POWERS.md](POWERS.md) decisions 59-60:
a ritual's TV is priced as any casting (what it does, reach past 10 km included; not capped at 30) and its size
is power gathered over its steps, whose price is risk, not TV; each step rolls against a fixed step TV.

## The comparison

Every starter spell, with the casting TV this model gives it and his old TV beside it, is in
[STARTER_SPELLS.md](STARTER_SPELLS.md) (its "Casting TV (his)" column). The model rounds **half up** (7.5 is 8).
An earlier table here, from before base damage was made free (decision 61), is gone with it.
