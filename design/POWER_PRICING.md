# Pricing a Power (DRAFT for Rocky's review)

**Status: proposal, not built.** [POWERS.md](POWERS.md) decisions 41 and 49 ask for one pricing calculation in
GameMechanics: what TV, cost and difficulty a power should have, suggested in the skill editor and used for the
starter spells. Rocky 2026-12-13: his 2021 calculator "was a concept - if we have something better we should use
it". This is that better model, fitted to the TVs he actually gave his spells.

## Where it comes from

Rocky's material (kept outside the repo): a 2021 spell list (116 spells, with a Fail column), a 2023 revision
(77 spells), and three pricing sheets (2020 point-buy, 2020 cost ratings, the 2021 calculator).

The comparisons use the 70 of his 77 2023 spells that have a cost: the five gather spells are left out (they are
the mana skills now), and Sense magic and Arcane mark have none ("?").

- **The 2021 calculator** (TV = range + area + duration rank + extra SV + casting-time rank, less extra energy)
  reproduces **30 of the 70** within 1. That leaves out its extra SV and energy discount, which the spell lists
  don't record, and takes each extra round of casting as -1.
- **His TVs mostly follow the spell's mana and what it does**, not its duration or casting time: bigger spells cost
  more and are harder. A fit over the 70 shows which parts matter and by how much.
- **The model below reproduces 60 of the 70 within 1** (26 exactly). Most of what it misses are judgment calls the
  GM keeps (the calculator suggests, the GM sets the TV), but one pattern isn't: **big damage bonuses with a large
  generic cost come out about 3 high** (Thunderclap, Lightning, Desert twister). Tapering the size weight or
  lightening generic mana doesn't fix it without losing others (tried). See [the comparison](#the-comparison).

## The suggested TV

```
TV = 6 + ¾·Mana + Reach(range) + Reach(area) + ½·Size + 2·Scales + 3·Control - Save      (rounded)

Reach(m) = ¼·log2(m) for m meters (0 for 1 m or less): ¼ TV for each doubling of the distance or radius
```

| Part | What it is |
|---|---|
| **Mana** | The cost's weight: each colored mana (or any-one-school mana, decision 51) counts 1, each generic ½. X (decision 40) doesn't count: what it buys is paid for as it's cast |
| **Range** | The delivery's distance: its range value r is r² meters (`MapRange.Meters`), so Reach(range) = ½·log2(r) |
| **Area** | The area's radius in meters (`PowerDelivery.AreaMeters`; his sheets give a range value a, a² meters) |
| **Size** | The effect's own fixed size: a damage bonus n (damage SV = RVs + n), or a fixed attribute or AS modifier n |
| **Scales** | 1 when the effect's size grows with the roll on RVe or RVx (decision 45): "STR + RVe", "2^RVe gallons", a wall with RVe wounds. Damage that is only SV doesn't count |
| **Control** | 1 for hard control or a big change: stops the target acting, turns the body to vapour, opens a portal, reflects damage |
| **Save** | 1 when the target gets a defense or resistance roll against it |

### Range and area are squared scales

Rocky 2026-12-13: "make sure area works given the x^2 nature of the concept". A range value r is r² meters, so the
steps aren't even: range or area 1 → 2 is 1 m → 4 m (4 times the radius, 16 times the ground), while 4 → 5 is
16 m → 25 m (1.6 times the radius, 2.4 times the ground). A price per range value (¼ each, the first draft) charges
those two steps the same. Reach charges each **doubling** of the distance or radius the same instead, whichever step
it falls on:

| Range or area value | 1 | 2 | 3 | 4 | 5 | 6 | 7 |
|---|---|---|---|---|---|---|---|
| Meters (radius for an area) | 1 | 4 | 9 | 16 | 25 | 36 | 49 |
| TV added | 0 | 0.5 | 0.8 | 1.0 | 1.2 | 1.3 | 1.4 |

It works for any radius (an area of 3 m is 0.4), so the editor can keep the area in meters. Tried against his
spells: Reach fits as well as the flat price per value (60 of 70 within 1 either way) and better exactly (26 against
24). Pricing an area by the ground it covers (m²) doesn't fit: his TVs don't grow with the ground (Holy day
mesmerizes everyone within 25 m at TV 10; Darkvision at area 5 is TV 8). At a weight where ground matters (1 TV per
100 m²) only 6 of his 15 area spells come within 1, and a weight small enough to fit makes area nearly free. So big areas stay cheap: a 25 m radius costs 1.2 TV over a touch. If that's too cheap, the knob is Reach's
weight for an area (½ instead of ¼: 59 of 70 within 1).

**Whole TV steps were tried and turned down** (Rocky 2026-12-13). He first asked for "+1 TV, not fractional", per
range value; his 2023 spells then came out far too hard (Seek water 6 → 14, Fireball 10 → 18; 34 of 70 within 1),
and he decided "the distance/range _does_ need to be cheaper" and chose ¼ per doubling over the whole-step options:
+1 per 3 range values (59 of 70), per doubling of the range value (55), per 2 range values (54).

**The limit** (decision 52; Rocky 2026-12-13: "it should require a ritual to reach orbit or another planet"): per
doubling, huge distances would be cheap (orbit, about 400 km, is only 4.6 TV of reach), so an ordinary activation
stops at range value 100, **10 km** (`GameRules.MaxPowerRangeValue`), for its range and its area's radius: at most
3.3 TV of reach. Farther is a ritual (an extended action), whose TV keeps adding Reach past 10 km.

**Converting his spells:** Rocky 2026-12-13: "area and distance have the same scale". His Area column is a range
value like his Range column, so a spell's area in meters is its value squared;
his Range column is a range value already, as a weapon's. Whether his area is the **radius or the diameter** is a
question (6 below): as a radius, Fireball's area 4 is a 16 m radius, a circle 32 m across; as a diameter, 8 m.

**Pumping range or area** (decision 32: straight FAT after a success) works on the same scale: a pump buys **range
value steps** (one step of range per f, as the spell says), so its effect and its price agree; an area pumped the
same way grows a step of its range value at a time.

Not in the base TV, because his TVs don't follow them:
- **Casting time.** It is a choice made when casting (decision 37): each step faster is +1 TV then. A spell is
  priced at its own casting time.
- **Duration.** His durations mostly scale with the roll or the caster's level ("1 min per RVe", "1 min/lvl"). A
  fixed long duration (hours, days, permanent) is a reason for the GM to add to the TV.
- **Requirements.** Skipping gestures, vocals or components is +2 TV each when casting (decision 36).

## What follows from the TV

- **Level** = TV - 5 (his rule): the skill level at which a caster with an attribute of 10 makes the TV on an
  average (0) roll.
- **Difficulty** (the spell skill's XP cost; SKILL_PROGRESSION.md "Suggested Difficulty Ratings"): TV 7 or less a
  cantrip (trained 3), TV 8-9 standard (6), TV 10-11 advanced (9), TV 12 or more master (12). Untrained is trained
  + 3, as the mana skills' 6/9.
- **Fail penalty** (decision 50): -1 AS for F rounds, with **F = 2 per colored mana + 1 per generic + 2 for an X**.
  That is his Fail column's own pattern: it gives his 2021 value exactly for 87 of his 116 spells (the rest are a
  point or two apart, set by hand).

## Where it lives

- `GameMechanics/Powers/PowerPricing`: a static calculation from a power's settings (`PowerSettings`) giving the
  suggested TV, level, difficulty and fail penalty, with the breakdown (each part's points), so the editor can show
  why.
- The skill editor's Power section shows "Suggested TV 9 (level 4, standard): mana 1.5, range 0.8, ...", with a
  button to use it; the GM's TV is what's stored. The area field shows its range value beside the meters, as the
  item editor shows meters beside a range value.
- The settings it reads that stage 1 doesn't have yet (the effect's size, which RV table scales it, control, the
  fail penalty, X, any-one-school mana) come with the activation stage, which uses them anyway. Until then the
  calculation takes them as inputs.
- The starter spells (decision 16) are Rocky's spells converted to these settings, each with his TV kept unless he
  changes it; the suggestion is shown beside it.

## Questions for Rocky

1. **The formula:** right shape? In particular: duration not priced, casting time priced only when cast faster,
   and range and area priced per doubling (so a 25 m area is only 1.2 TV: cheap, as his TVs have it).
2. **X never lowers the TV** (his 2021 calculator let extra energy lower it; his spell lists use X to buy more
   effect). Keep it that way?
3. **The fail penalty from the cost** (F = 2 per colored + 1 per generic + 2 for X), as -1 AS for F rounds?
4. **The difficulty bands** by TV (7 or less cantrip, 8-9 standard, 10-11 advanced, 12+ master)?
5. **Big damage spells** (Thunderclap, Lightning, Desert twister) price about 3 above your TVs: were those set low
   on purpose (long casting, a save), or should the model treat big damage as cheaper than it does?
6. **Area in your sheets: radius or diameter?** The scale is settled (the same as distance: area 4 is 16 m); is that
   16 m from the center (a circle 32 m across) or 16 m across?
7. **A casting TV and a save.** Your spells have both (Fireball: TV 10, save Dodge), but a power's settings hold a TV
   only for a fixed-TV check; one checked against the target's defense or resistance has none, so a priced TV has
   nowhere to go. Proposal: two steps, as your sheets read: the cast rolls against the spell's TV (the priced one),
   and on a success the target defends or resists against the cast's AV. The activation stage would add the casting
   TV to the check settings.

## The comparison

His 2023 spells, his TV and the suggested one (the effect's size, scaling and control read from each spell's
effect text; the gather spells and the two without a cost left out). His cost letters: F Fire, W Water, L Light, E green (Life here), D
Dark; a digit is generic mana, X the variable amount. His range and area are range values.

| Spell | Cost | Rocky's TV | Suggested | Difference |
|---|---|---|---|---|
| Light into Dark | `D` | 7 | 7 | 0 |
| Terror | `D` | 8 | 7 | -1 |
| Hide in shadow | `D` | 6 | 7 | +1 |
| Move through shadow | `D` | 8 | 7 | -1 |
| Darkvision | `D` | 8 | 8 | 0 |
| Continual darkness | `D1` | 8 | 8 | 0 |
| Finger of Death | `DDD` | 13 | 11 | -2 |
| Darkness | `DX` | 6 | 7 | +1 |
| Piercing Arrow | `E` | 7 | 7 | 0 |
| Speeding Arrow | `E` | 7 | 7 | 0 |
| Wall of thorns | `E` | 11 | 11 | 0 |
| Barkskin | `E` | 8 | 9 | +1 |
| Mend | `E` | 6 | 7 | +1 |
| Desert twister | `EE4` | 10 | 13 | +3 |
| Fog | `E` | 6 | 6 | 0 |
| Giant growth | `E` | 8 | 9 | +1 |
| Stream of life | `EX` | 8 | 7 | -1 |
| Web | `E` | 8 | 8 | 0 |
| Wall of stone | `EE` | 11 | 11 | 0 |
| Living Barrier | `EE` | 8 | 8 | 0 |
| Greater strength | `EEX` | 10 | 10 | 0 |
| Major weakness | `EEX` | 10 | 9 | -1 |
| Weakness | `EX` | 8 | 8 | 0 |
| Strength | `EX` | 8 | 10 | +2 |
| Distraction | `EX` | 8 | 8 | 0 |
| Shield of Flame | `F2` | 9 | 8 | -1 |
| Wall of Flame | `FF4` | 11 | 10 | -1 |
| Burning hands | `F` | 7 | 7 | 0 |
| Essential flame | `FF` | 9 | 10 | +1 |
| Flame arrow | `FF1X` | 10 | 9 | -1 |
| Flame sword | `F2` | 8 | 8 | 0 |
| Field of Fire | `F3X` | 9 | 9 | 0 |
| Magic missile | `FL` | 6 | 8 | +2 |
| Missile swarm | `FLX` | 9 | 8 | -1 |
| Call fire | `F` | 6 | 9 | +3 |
| Flame boost | `F2X` | 9 | 8 | -1 |
| Fireball | `FF4X` | 10 | 10 | 0 |
| Aura of Light | `L` | 7 | 7 | 0 |
| Flare | `L1` | 7 | 8 | +1 |
| Blur | `L2` | 9 | 8 | -1 |
| Breath air | `L1` | 8 | 7 | -1 |
| Whispering wind | `L` | 7 | 7 | 0 |
| Thunderclap | `LL5` | 10 | 13 | +3 |
| Lightning | `LL1` | 10 | 13 | +3 |
| Eye for an Eye | `LL` | 9 | 8 | -1 |
| Guardian Angel | `LX` | 9 | 8 | -1 |
| Healing Salve | `L` | 9 | 8 | -1 |
| Holy day | `L1` | 10 | 10 | 0 |
| Reverse damage | `LLX` | 11 | 10 | -1 |
| Air burst | `L2` | 6 | 7 | +1 |
| Walk on Air | `L` | 6 | 7 | +1 |
| Continual light | `L4` | 9 | 9 | 0 |
| Wall of Wind | `LL4` | 10 | 11 | +1 |
| Flying | `L1` | 7 | 7 | 0 |
| Adonis | `L2` | 9 | 9 | 0 |
| Body of Air | `LL2` | 12 | 11 | -1 |
| Light | `LX` | 7 | 7 | 0 |
| Ice Sheath | `W` | 9 | 7 | -2 |
| Seek water | `W` | 6 | 8 | +2 |
| Purify water | `W` | 10 | 9 | -1 |
| Water breathing | `W` | 9 | 7 | -2 |
| Luminesce | `W` | 6 | 7 | +1 |
| Chill touch | `W1` | 7 | 8 | +1 |
| Disrupt | `WW` | 8 | 9 | +1 |
| Essential water | `WW` | 9 | 10 | +1 |
| Destroy water | `WWX` | 11 | 10 | -1 |
| Greater quickness | `WWX` | 9 | 10 | +1 |
| Gate | `WWX` | 10 | 10 | 0 |
| Create water | `WX` | 10 | 10 | 0 |
| Quickness | `WX` | 7 | 8 | +1 |
