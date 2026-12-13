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
- **A first model fitted to his TVs** (range and area at ¼ TV per doubling) reproduced 60 of the 70 within 1. Rocky
  2026-12-13 turned its range and area pricing down: "I think each should be +1 TV, not fractional", **+1 TV per range
  value**, as his 2021 calculator had it. The model below keeps the rest of the fit and takes his rule, so it **no
  longer matches his 2023 TVs for long-range or big-area spells**: those come out harder (see
  [Range and area](#range-and-area-1-tv-per-range-value) and [the comparison](#the-comparison)). Big damage bonuses
  with a large generic cost also run high (Thunderclap, Lightning, Desert twister).

## The suggested TV

```
TV = 6 + ¾·Mana + Range + Area + ½·Size + 2·Scales + 3·Control - Save      (rounded)
```

| Part | What it is |
|---|---|
| **Mana** | The cost's weight: each colored mana (or any-one-school mana, decision 51) counts 1, each generic ½. X (decision 40) doesn't count: what it buys is paid for as it's cast |
| **Range** | The delivery's range value (as a weapon's; 0 touch): +1 TV each |
| **Area** | The area's radius as a range value (`MapRange.RangeValue` of `PowerDelivery.AreaMeters`, rounded up): +1 TV each |
| **Size** | The effect's own fixed size: a damage bonus n (damage SV = RVs + n), or a fixed attribute or AS modifier n |
| **Scales** | 1 when the effect's size grows with the roll on RVe or RVx (decision 45): "STR + RVe", "2^RVe gallons", a wall with RVe wounds. Damage that is only SV doesn't count |
| **Control** | 1 for hard control or a big change: stops the target acting, turns the body to vapour, opens a portal, reflects damage |
| **Save** | 1 when the target gets a defense or resistance roll against it |

### Range and area: +1 TV per range value

Rocky 2026-12-13: "I think each should be +1 TV, not fractional", each **range value** (he chose that over each
doubling of the distance). Range and area share the scale ("area and distance have the same scale"): a value v is v²
meters, so each step is a bigger step in meters (1 → 2 is 1 m → 4 m, 4 → 5 is 16 m → 25 m) at the same +1 TV.

| Range or area value | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 10 | 20 |
|---|---|---|---|---|---|---|---|---|---|
| Meters (radius for an area) | 1 | 4 | 9 | 16 | 25 | 36 | 49 | 100 | 400 |
| TV added | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 10 | 20 |

What it does to his 2023 spells (their TVs were set with far less for range and area):

| Spell | Range, area | His TV | Suggested now |
|---|---|---|---|
| Burning hands | touch | 7 | 7 |
| Darkvision | area 5 | 8 | 12 |
| Holy day | area 5 | 10 | 14 |
| Magic missile | range 5 | 6 | 12 |
| Seek water | range 7 | 6 | 14 |
| Fireball | range 6, area 4 | 10 | 18 |
| Field of Fire | range 6, area 3 | 9 | 16 |

Overall 34 of the 70 come within 1 of his TVs (11 exactly), and on average the suggestion is 2 higher. Refitting the
other weights around +1 per value doesn't bring them back (42 of 70 at best, and only by making mana *lower* the TV,
as his 2021 calculator did). So under this rule long range and big areas are for strong casters, and his starter
spells' TVs would rise to match unless he keeps his own (the GM's TV is what's stored).

**Limits.** A fixed TV can't pass 30 (`GameRules.MaxPowerTV`), so for a power checked against a fixed TV, range and
area together past about 20 (400 m) are out of reach for an ordinary activation. A power checked against the
target's defense or resistance has no TV of its own in the settings yet (question 8), so for it the 10 km rule
(decision 52) is the bound.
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
- The skill editor's Power section shows "Suggested TV 9 (level 4, standard): mana 1.5, range 3, ...", with a
  button to use it; the GM's TV is what's stored. The area field shows its range value beside the meters, as the
  item editor shows meters beside a range value.
- The settings it reads that stage 1 doesn't have yet (the effect's size, which RV table scales it, control, the
  fail penalty, X, any-one-school mana) come with the activation stage, which uses them anyway. Until then the
  calculation takes them as inputs.
- The starter spells (decision 16) are Rocky's spells converted to these settings, each with his TV kept unless he
  changes it; the suggestion is shown beside it.

## Questions for Rocky

1. **The formula:** right shape? In particular: duration not priced, casting time priced only when cast faster,
   and range and area at +1 TV per range value.
2. **X never lowers the TV** (his 2021 calculator let extra energy lower it; his spell lists use X to buy more
   effect). Keep it that way?
3. **The fail penalty from the cost** (F = 2 per colored + 1 per generic + 2 for X), as -1 AS for F rounds?
4. **The difficulty bands** by TV (7 or less cantrip, 8-9 standard, 10-11 advanced, 12+ master)?
5. **Big damage spells** (Thunderclap, Lightning, Desert twister) price about 3 above your TVs: were those set low
   on purpose (long casting, a save), or should the model treat big damage as cheaper than it does?
6. **Area in your sheets: radius or diameter?** The scale is settled (the same as distance: area 4 is 16 m); is that
   16 m from the center (a circle 32 m across) or 16 m across?
7. **Your spells' TVs under +1 per range value:** long-range and big-area spells come out well above what you set
   (Seek water 6 → 14, Fireball 10 → 18). Use the new TVs for the starter set, keep yours, or lower another part
   (the base 6, or mana's weight) to bring them closer?
8. **A casting TV and a save.** Your spells have both (Fireball: TV 10, save Dodge), but a power's settings hold a TV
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
| Terror | `D` | 8 | 10 | +2 |
| Hide in shadow | `D` | 6 | 7 | +1 |
| Move through shadow | `D` | 8 | 7 | -1 |
| Darkvision | `D` | 8 | 12 | +4 |
| Continual darkness | `D1` | 8 | 10 | +2 |
| Finger of Death | `DDD` | 13 | 13 | 0 |
| Darkness | `DX` | 6 | 7 | +1 |
| Piercing Arrow | `E` | 7 | 7 | 0 |
| Speeding Arrow | `E` | 7 | 7 | 0 |
| Wall of thorns | `E` | 11 | 16 | +5 |
| Barkskin | `E` | 8 | 9 | +1 |
| Mend | `E` | 6 | 7 | +1 |
| Desert twister | `EE4` | 10 | 18 | +8 |
| Fog | `E` | 6 | 6 | 0 |
| Giant growth | `E` | 8 | 12 | +4 |
| Stream of life | `EX` | 8 | 7 | -1 |
| Web | `E` | 8 | 13 | +5 |
| Wall of stone | `EE` | 11 | 16 | +5 |
| Living Barrier | `EE` | 8 | 8 | 0 |
| Greater strength | `EEX` | 10 | 12 | +2 |
| Major weakness | `EEX` | 10 | 12 | +2 |
| Weakness | `EX` | 8 | 10 | +2 |
| Strength | `EX` | 8 | 12 | +4 |
| Distraction | `EX` | 8 | 10 | +2 |
| Shield of Flame | `F2` | 9 | 8 | -1 |
| Wall of Flame | `FF4` | 11 | 15 | +4 |
| Burning hands | `F` | 7 | 7 | 0 |
| Essential flame | `FF` | 9 | 10 | +1 |
| Flame arrow | `FF1X` | 10 | 11 | +1 |
| Flame sword | `F2` | 8 | 10 | +2 |
| Field of Fire | `F3X` | 9 | 16 | +7 |
| Magic missile | `FL` | 6 | 12 | +6 |
| Missile swarm | `FLX` | 9 | 12 | +3 |
| Call fire | `F` | 6 | 10 | +4 |
| Flame boost | `F2X` | 9 | 8 | -1 |
| Fireball | `FF4X` | 10 | 18 | +8 |
| Aura of Light | `L` | 7 | 7 | 0 |
| Flare | `L1` | 7 | 9 | +2 |
| Blur | `L2` | 9 | 8 | -1 |
| Breath air | `L1` | 8 | 7 | -1 |
| Whispering wind | `L` | 7 | 7 | 0 |
| Thunderclap | `LL5` | 10 | 18 | +8 |
| Lightning | `LL1` | 10 | 18 | +8 |
| Eye for an Eye | `LL` | 9 | 8 | -1 |
| Guardian Angel | `LX` | 9 | 10 | +1 |
| Healing Salve | `L` | 9 | 10 | +1 |
| Holy day | `L1` | 10 | 14 | +4 |
| Reverse damage | `LLX` | 11 | 10 | -1 |
| Air burst | `L2` | 6 | 10 | +4 |
| Walk on Air | `L` | 6 | 7 | +1 |
| Continual light | `L4` | 9 | 11 | +2 |
| Wall of Wind | `LL4` | 10 | 17 | +7 |
| Flying | `L1` | 7 | 7 | 0 |
| Adonis | `L2` | 9 | 12 | +3 |
| Body of Air | `LL2` | 12 | 11 | -1 |
| Light | `LX` | 7 | 7 | 0 |
| Ice Sheath | `W` | 9 | 7 | -2 |
| Seek water | `W` | 6 | 14 | +8 |
| Purify water | `W` | 10 | 9 | -1 |
| Water breathing | `W` | 9 | 7 | -2 |
| Luminesce | `W` | 6 | 7 | +1 |
| Chill touch | `W1` | 7 | 8 | +1 |
| Disrupt | `WW` | 8 | 14 | +6 |
| Essential water | `WW` | 9 | 10 | +1 |
| Destroy water | `WWX` | 11 | 12 | +1 |
| Greater quickness | `WWX` | 9 | 12 | +3 |
| Gate | `WWX` | 10 | 12 | +2 |
| Create water | `WX` | 10 | 12 | +2 |
| Quickness | `WX` | 7 | 10 | +3 |
