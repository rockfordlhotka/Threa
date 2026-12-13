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
- **The model below reproduces 60 of the 70 within 1** (24 exactly). Most of what it misses are judgment calls the
  GM keeps (the calculator suggests, the GM sets the TV), but one pattern isn't: **big damage bonuses with a large
  generic cost come out about 3 high** (Thunderclap, Lightning, Desert twister). Tapering the size weight or
  lightening generic mana doesn't fix it without losing others (tried). See [the comparison](#the-comparison).

## The suggested TV

```
TV = 6 + ¾·Mana + ¼·Range + ¼·Area + ½·Size + 2·Scales + 3·Control - Save      (rounded)
```

| Part | What it is |
|---|---|
| **Mana** | The cost's weight: each colored mana (or any-one-school mana, decision 51) counts 1, each generic ½. X (decision 40) doesn't count: what it buys is paid for as it's cast |
| **Range** | The delivery's range value (as a weapon's; 0 touch) |
| **Area** | The area's radius as a range value (meters rounded up, `MapRange.RangeValue`) |
| **Size** | The effect's own fixed size: a damage bonus n (damage SV = RVs + n), or a fixed attribute or AS modifier n |
| **Scales** | 1 when the effect's size grows with the roll on RVe or RVx (decision 45): "STR + RVe", "2^RVe gallons", a wall with RVe wounds. Damage that is only SV doesn't count |
| **Control** | 1 for hard control or a big change: stops the target acting, turns the body to vapour, opens a portal, reflects damage |
| **Save** | 1 when the target gets a defense or resistance roll against it |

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
- The skill editor's Power section shows "Suggested TV 9 (level 4, standard): mana 1.5, range 1.25, ...", with a
  button to use it; the GM's TV is what's stored.
- The settings it reads that stage 1 doesn't have yet (the effect's size, which RV table scales it, control, the
  fail penalty, X, any-one-school mana) come with the activation stage, which uses them anyway. Until then the
  calculation takes them as inputs.
- The starter spells (decision 16) are Rocky's spells converted to these settings, each with his TV kept unless he
  changes it; the suggestion is shown beside it.

## Questions for Rocky

1. **The formula:** right shape? In particular: duration not priced, casting time priced only when cast faster.
2. **X never lowers the TV** (his 2021 calculator let extra energy lower it; his spell lists use X to buy more
   effect). Keep it that way?
3. **The fail penalty from the cost** (F = 2 per colored + 1 per generic + 2 for X), as -1 AS for F rounds?
4. **The difficulty bands** by TV (7 or less cantrip, 8-9 standard, 10-11 advanced, 12+ master)?
5. **Big damage spells** (Thunderclap, Lightning, Desert twister) price about 3 above your TVs: were those set low
   on purpose (long casting, a save), or should the model treat big damage as cheaper than it does?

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
| Wall of thorns | `E` | 11 | 10 | -1 |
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
| Gate | `WWX` | 10 | 11 | +1 |
| Create water | `WX` | 10 | 10 | 0 |
| Quickness | `WX` | 7 | 8 | +1 |
