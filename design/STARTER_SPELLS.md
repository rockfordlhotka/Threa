# Starter Spells

**Status: reviewed (Rocky 2026-12-13); seeded by migration 32 (stage 10, [POWERS.md](POWERS.md) "Built (stage 10)").** The starter set [POWERS.md](POWERS.md)
decision 16 asks for: **Rocky's own spells**, his 2023 list, the spells only his 2021 list has (marked "(2021)"), and
the 2021 list's any-color spells (decision 51), **rebalanced to the powers model** (Rocky 2026-12-13: "I am not
married to the old spreadsheet - I'd rather rebalance it to meet my goals"). 117 spells: 47 cantrips, 61 standard,
9 advanced.

## How each spell was converted

- **Cost:** his letters as schools: `{F}` Fire, `{W}` Water, `{L}` Light, `{G}` Life (his E, green), `{D}` Dark,
  `{M}` any one color (decision 51); `{n}` generic mana; `{X}` power chosen before the roll (decisions 40, 53). The
  cost is the casting's: on top of the action's AP and FAT. **A mana per 2 points of base damage, colored up to 3**
  (decision 64): where his cost had less, generic points turned colored first, then colored mana was added through
  the spell's colors (up to 3), then generic for the rest; "(was ...)" shows his cost. A school's max mana is its
  mana skill level (decision 13), so big damage needs level 3 in the color (Lightning, +10: `{L}{L}{L}{2}`). No spell
  here needs more than 3 colored mana: level 3 in a color's mana skill holds the colored mana for any of that color's
  spells (the spell's own skill and its casting TV still decide whether it's cast) (Rocky 2026-12-13: "apply that
  train of thought to other spells too").
- **Casting TV:** the casting TV of [POWER_PRICING.md](POWER_PRICING.md), his old TV in parentheses, and the band
  it gives (the spell skill's XP difficulty): **C** cantrip (3), **S** standard (6), **A** advanced (9), **M** master
  (12).
- **Speed, casting:** his "1 phase" is an instant (a phase; castable as a reaction), anything else a sorcery with
  its casting time in rounds; his old "turn" (about 10 seconds) is 3 rounds (decision 47). Faster is +1 TV a step
  when cast (decision 37).
- **Requirements:** every spell is cast in full with **gestures and vocals** and no component (Rocky 2026-12-13);
  skipping each is +1 TV (decision 36).
- **Range; area:** range values, as a weapon's (r is r² m); an area is a diameter (decision 56).
- **Then:** the second step (decision 55): after a successful cast, **Def (Dodge)** = each target defends as
  against an attack, **Res X** = each target resists with X against the cast's AV, **-** = no save.
- **Effect:** damage is **RVs** plus the spell's own **base damage** (his "+n"), amounts and sizes **RVe** (decision
  45), as his sheets' SV. A spell's base damage is free, like a weapon's (Rocky 2026-12-13: "different spells should
  have different free base damage - like different weapons do"); power adds to it. "Half on a successful save" is
  his: that save reduces instead of avoiding.
- **Power buys:** what each point of power gets (X before the roll, the pump after; colorless mana or FAT, decision
  53); "-" = the spell takes none.
- **Lasting:** his durations, "SV" as RVe, "lvl" as the caster's level in the spell; the four his 2021 sheet left blank
  are 1 minute per level (Rocky 2026-12-13).
- **Fail:** the fail penalty, -1 AS for that many rounds on a failed cast (decision 50).
- **Tags:** every spell here is **magical**.

## Fire

| Name | Cost | Casting TV (his) | Speed, casting | Range; area | Then | Effect | Power buys | Lasting | Fail |
|---|---|---|---|---|---|---|---|---|---|
| Shield of Flame | `{F}{2}` | 11 S (9) | Sorc, 1 rd | touch | - | Water and Life (earth) damage to the caster -3 SV | - | 1 min per level | 4 |
| Wall of Flame | `{F}{F}{4}` | 12 A (11) | Sorc, 1 rd | 4 (16 m); area 2 (4 m across) | - | A wall of fire: damage RVs + 3 to whoever touches or crosses it | - | 3 rd per level | 8 |
| Burning hands | `{F}` | 7 C (7) | Sorc, 1 rd | touch | - | damage RVs | - | Instant | 2 |
| Essential flame | `{F}{F}` | 10 S (9) | Sorc, 1 rd | 1 (1 m) | - | Create 2^RVe cubic cm of mystic fire (can't be doused like normal fire) | - | 3 rd per level | 4 |
| Flame arrow | `{F}{F}{1}{X}` | 9 S (10) | Inst, phase | 3 (9 m) | - | An arrow or bolt burns: +3 damage a point of power | +3 damage a point | 1 rd | 7 |
| Flame sword | `{F}{F}{1}` (was `{F}{2}`) | 9 S (8) | Sorc, 2 rd | 3 (9 m) | - | A held weapon burns: + damage RVs + 3 | - | 1 rd per level | 5 |
| Field of Fire | `{F}{3}{X}` | 11 S (9) | Sorc, 1 rd | 6 (36 m); area 3 (9 m across) | Def (Dodge) | damage RVs | 1 rd of duration a point | 1 rd per power | 7 |
| Call fire | `{F}` | 9 S (6) | Sorc, 1 rd | 1 (1 m) | - | Create 2^RVe cubic cm of fire | - | 3 rd | 2 |
| Flame boost | `{F}{2}{X}` | 8 C (9) | Inst, phase | touch | - | A Fire damage spell being cast gets +1 damage a point of power | +1 damage a point | Instant | 6 |
| Fireball | `{F}{F}{4}{X}` | 13 A (10) | Sorc, 1 rd | 6 (36 m); area 4 (16 m across) | Def (Dodge) | damage RVs + ½ a point of power to everyone in the area | +½ damage a point (area) | Instant | 10 |
| Walk on coals (2021) | `{F}` | 7 C (6) | Sorc, 1 rd | touch | - | The target can walk on or touch normal fire unharmed | - | 1 rd per RVe | 2 |
| Immunity to fire (2021) | `{F}{1}` | 7 C (8) | Sorc, 1 rd | touch | - | Normal fire doesn't harm the target | - | 1 min per RVe | 3 |
| Shape fire (2021) | `{F}` | 7 C (7) | Sorc, 1 rd | touch | - | The caster shapes existing fire at will | - | 1 rd per RVe | 2 |
| Flame jet (2021) | `{F}{F}{2}` | 10 S (8) | Sorc, 1 rd | 5 (25 m); area a 45° cone | Def (Dodge) | damage RVs + 3 in a 45° cone; half on a successful save | - | Instant | 6 |

## Water

| Name | Cost | Casting TV (his) | Speed, casting | Range; area | Then | Effect | Power buys | Lasting | Fail |
|---|---|---|---|---|---|---|---|---|---|
| Ice Sheath | `{W}` | 10 S (9) | Sorc, 1 rd | touch | - | Fire damage to the caster -3 SV | - | 1 min per RVe | 2 |
| Seek water | `{W}` | 8 C (6) | Sorc, 3 rd | 7 (49 m) | - | Caster can sense the location of nearby water | - | 1 min per RVe | 2 |
| Purify water | `{W}` | 9 S (10) | Sorc, 3 rd | touch | - | Purify up to 2^RVe gallons of water (does not remove poison) | - | Instant | 2 |
| Water breathing | `{W}` | 7 C (9) | Sorc, 1 rd | touch | - | Target can breath under water | - | 1 min per RVe | 2 |
| Luminesce | `{W}` | 7 C (6) | Sorc, 1 rd | touch | - | Glass of water glows like torchlight (range 2) | - | 1 min per RVe | 2 |
| Chill touch | `{W}{1}` | 7 C (7) | Inst, phase | touch | - | damage RVs + 2 | - | Instant | 3 |
| Disrupt | `{W}{W}` | 11 S (8) | Inst, phase | 6 (36 m) | - | Add RVe to target caster's TV | - | Instant | 4 |
| Essential water | `{W}{W}` | 10 S (9) | Sorc, 1 rd | 1 (1 m) | - | Create 2^RVe gallons of mystic water (can doused mystic fire) | - | 3 rd per level | 4 |
| Destroy water | `{W}{W}{X}` | 10 S (11) | Sorc, 3 rd | 3 (9 m) | - | Destroys up to 2^power gallons of water | the amount (2^power gallons) | Instant | 6 |
| Greater quickness | `{W}{W}{X}` | 11 S (9) | Sorc, 1 rd | 3 (9 m) | - | DEX + 3 | 1 rd of duration a point | 1 rd per power | 6 |
| Gate | `{W}{W}{X}` | 11 S (10) | Sorc, power rd | power * 2; area 1 (1 m across) | - | Opens a portal to a remote place (range 2 a point of power) | range 2 and casting 1 rd a point | 1 min per RVe | 6 |
| Create water | `{W}{X}` | 10 S (10) | Sorc, 3 rd | 3 (9 m) | - | Creates up to 2^power gallons of fresh water | the amount (2^power gallons) | Instant | 4 |
| Quickness | `{W}{X}` | 9 S (7) | Sorc, 1 rd | 3 (9 m) | - | DEX + 1 | 1 rd of duration a point | 1 rd per power | 4 |
| Frost sword (2021) | `{W}{W}{1}` (was `{W}{2}`) | 9 S (8) | Sorc, 2 rd | 3 (9 m) | - | A held weapon freezes: + damage RVs + 3 | - | 1 rd per level | 5 |
| Ice sword (2021) | `{W}{W}{1}` | 8 C (9) | Sorc, 3 rd | touch | - | The caster makes a sword of ice: damage RVs + 4 | - | 1 min per level | 5 |
| Path of ice (2021) | `{W}{1}` | 7 C (7) | Sorc, 1 rd | 1 (1 m) | - | An ice path forms under the caster as they walk | - | 3 rd per RVe | 3 |
| Rain shield (2021) | `{W}` | 8 C (6) | Sorc, 1 rd | touch; area 3 (9 m across) | - | An umbrella over the caster keeps the rain off | - | 1 min per RVe | 2 |
| Freeze (2021) | `{W}{1}` | 9 S (7) | Sorc, 3 rd | 4 (16 m); area 3 (9 m across) | - | Freezes all water in the area | - | 3 rd per RVe | 3 |
| Melt (2021) | `{W}{1}` | 9 S (7) | Sorc, 3 rd | 4 (16 m); area 3 (9 m across) | - | Melts all ice in the area | - | 3 rd per RVe | 3 |
| Shape water (2021) | `{W}` | 7 C (7) | Sorc, 1 rd | touch | - | The caster shapes existing water at will | - | 1 rd per RVe | 2 |
| Shape ice (2021) | `{W}{1}` | 7 C (8) | Sorc, 1 rd | touch | - | The caster shapes existing ice at will | - | Instant | 3 |
| Water walk (2021) | `{W}` | 8 C (6) | Sorc, 1 rd | 3 (9 m) | - | The target walks on water as on solid ground | - | 1 min per RVe | 2 |

## Light

| Name | Cost | Casting TV (his) | Speed, casting | Range; area | Then | Effect | Power buys | Lasting | Fail |
|---|---|---|---|---|---|---|---|---|---|
| Aura of Light | `{L}` | 10 S (7) | Sorc, 1 rd | touch | - | Dark damage to the caster -3 SV | - | 1 min per level | 2 |
| Flare | `{L}{1}` | 9 S (7) | Inst, phase | 2 (4 m) | - | Dazzles: -1 on its next roll this round | - | Instant | 3 |
| Blur | `{L}{2}` | 11 S (9) | Sorc, 1 rd | touch | - | Target is hard to see; -3 vs attacks | - | 3 rd per RVe | 4 |
| Breath air | `{L}{1}` | 7 C (8) | Sorc, 1 rd | touch | - | Target can breath in air | - | 1 min per RVe | 3 |
| Whispering wind | `{L}` | 7 C (7) | Sorc, 1 rd | 7 + level | - | Send short message on the wind | - | Instant | 2 |
| Thunderclap | `{L}{L}{L}{4}` (was `{L}{L}{5}`) | 12 A (10) | Inst, phase | 5 (25 m); area 2 (4 m across) | Res Drive | damage RVs + 5 | - | Instant | 10 |
| Lightning | `{L}{L}{L}{2}` (was `{L}{L}{1}`) | 11 S (10) | Sorc, 3 rd | 6 (36 m) | Def (Dodge) | damage RVs + 10 | - | Instant | 8 |
| Eye for an Eye | `{L}{L}` | 8 C (9) | Inst, phase | touch | - | Attacker takes damage they dealt to caster (so does caster) | - | Instant | 4 |
| Guardian Angel | `{L}{X}` | 8 C (9) | Inst, phase | 3 (9 m) | - | Prevents power damage from one source to one target | 1 damage prevented a point | 1 rd per RVe | 4 |
| Healing Salve | `{L}` | 11 S (9) | Sorc, 1 rd | 3 (9 m) | - | Heal 3 damage | - | Instant | 2 |
| Holy day | `{L}{1}` | 11 S (10) | Inst, phase | touch; area 5 (25 m across) | Res Reasoning | Mesmerize all sighted people in area, preventing any action | - | 1 rd per RVe | 3 |
| Reverse damage | `{L}{L}{X}` | 11 S (11) | Inst, phase | touch | - | Damage RVs + power taken by the caster is reflected to the attacker and heals the caster | +1 damage reflected a point | Instant | 6 |
| Air burst | `{L}{2}` | 8 C (6) | Inst, phase | 2 (4 m); area 1 (1 m across) | Res Physicality | damage RVs; target is knocked back 2m | - | Instant | 4 |
| Walk on Air | `{L}` | 7 C (6) | Sorc, 1 rd | touch | - | Caster can walk on air as if it were solid | - | 1 rd per RVe | 2 |
| Continual light | `{L}{4}` | 9 S (9) | Sorc, 1 rd | touch; area 3 (9 m across) | - | Create small light source attached to inanimate object | - | 1 hour per RVe | 6 |
| Wall of Wind | `{L}{L}{4}` | 11 S (10) | Sorc, 1 rd | 5 (25 m); area 3 (9 m across) | - | Deflect arrows, insects, birds | - | 1 min per RVe | 8 |
| Flying | `{L}{1}` | 7 C (7) | Sorc, 1 rd | touch | - | Caster can fly at running speed | - | 1 min per RVe | 3 |
| Adonis | `{L}{2}` | 10 S (9) | Sorc, 1 rd | 3 (9 m) | - | PHY + 2 | - | 10 min per RVe | 4 |
| Body of Air | `{L}{L}{2}` | 11 S (12) | Sorc, 1 rd | touch | - | Caster's body/belongings turn to vapour | - | 3 rd per RVe | 6 |
| Light | `{L}{X}` | 7 C (7) | Sorc, 1 rd | touch; area power | - | Soft light round the caster (area: a range value a point of power) | a range value of area a point | 5 min per RVe | 4 |
| Pervasive light (2021) | `{L}{L}{L}` | 10 S (8) | Sorc, 1 rd | touch; area RVe | - | Near-daylight shines from every surface in the area (diameter: RVe) | - | 3 rd per level | 6 |

## Life

| Name | Cost | Casting TV (his) | Speed, casting | Range; area | Then | Effect | Power buys | Lasting | Fail |
|---|---|---|---|---|---|---|---|---|---|
| Piercing Arrow | `{G}` | 7 C (7) | Inst, phase | touch | - | An arrow's damage +2 | - | Instant | 2 |
| Speeding Arrow | `{G}` | 9 S (7) | Inst, phase | touch | - | An arrow's AV +2 | - | Instant | 2 |
| Wall of thorns | `{G}{G}` (was `{G}`) | 9 S (11) | Sorc, 3 rd | 4 (16 m); area 3 (9 m across) | - | A wall of animated thorny vines: damage RVs + 4 to whoever crosses it | - | 5 mins per level | 4 |
| Barkskin | `{G}` | 11 S (8) | Inst, phase | touch | - | DEX -4; physical damage to the target -4 SV | - | 1 rd per level | 2 |
| Mend | `{G}` | 7 C (6) | Sorc, 3 rd | touch | - | Mend minor damage to small object | - | Instant | 2 |
| Desert twister | `{G}{G}{G}{3}` (was `{G}{G}{4}`) | 12 A (10) | Sorc, 1 rd | 5 (25 m); area 2 (4 m across) | Res Physicality | damage RVs + 6 | - | 2 rd | 9 |
| Fog | `{G}` | 6 C (6) | Sorc, 1 rd | touch; area RVe | Res Awareness | Area is covered by super-dense fog | - | 3 rd | 2 |
| Giant growth | `{G}` | 10 S (8) | Inst, phase | 4 (16 m) | - | STR + 2; DEX + 2 | - | 1 rd | 2 |
| Stream of life | `{G}{X}` | 7 C (8) | Sorc, 1 rd | touch | - | Heals power (VIT and FAT) | 1 healing a point | Instant | 4 |
| Web | `{G}` | 8 C (8) | Sorc, 1 rd | 4 (16 m); area 3 (9 m across) | Def (Dodge) | Fills area with sticky webs | - | 3 rd per RVe | 2 |
| Wall of stone | `{G}{G}` | 11 S (11) | Sorc, 1 rd | 4 (16 m); area 2 (4 m across) | - | Create wall of stone (VIT = RVe * 5) | - | 3 rd per level | 4 |
| Living Barrier | `{G}{G}` | 11 S (8) | Sorc, 1 rd | touch | - | Magical damage to the caster -3 SV | - | 1 min per level | 4 |
| Greater strength | `{G}{G}{X}` | 10 S (10) | Sorc, 1 rd | 3 (9 m) | - | STR + RVe | 3 rd of duration a point | 3 rd per power | 6 |
| Major weakness | `{G}{G}{X}` | 10 S (10) | Sorc, 1 rd | 3 (9 m) | Res Focus | END - RVe; max FAT - RVe | 1 rd of duration a point | 1 rd per power | 6 |
| Weakness | `{G}{X}` | 9 S (8) | Sorc, 1 rd | 3 (9 m) | Res Focus | END - 2; max FAT - 4; AP recovery - 1 | 1 rd of duration a point | 1 rd per power | 4 |
| Strength | `{G}{X}` | 10 S (8) | Sorc, 1 rd | 3 (9 m) | - | STR + RVe | 1 rd of duration a point | 1 rd per power | 4 |
| Distraction | `{G}{X}` | 9 S (8) | Sorc, 1 rd | 3 (9 m) | Res Reasoning | WIL - 2 | 1 rd of duration a point | 1 rd per power | 4 |
| Stone walk (2021) | `{G}{G}{X}` | 8 C (8) | Sorc, 2 rd | power | - | The caster walks through solid stone (range: a range value a point of power) | a range value of range a point | special | 6 |

## Dark

| Name | Cost | Casting TV (his) | Speed, casting | Range; area | Then | Effect | Power buys | Lasting | Fail |
|---|---|---|---|---|---|---|---|---|---|
| Light into Dark | `{D}` | 10 S (7) | Sorc, 1 rd | touch | - | Light damage to the caster -3 SV | - | 1 min per level | 2 |
| Terror | `{D}` | 8 C (8) | Sorc, 1 rd | 4 (16 m) | Res Reasoning | Target cowers in fear | - | 3 rd per RVe | 2 |
| Hide in shadow | `{D}` | 9 S (6) | Sorc, 1 rd | touch | - | Unmoving target is hidden in shadow; -RVe vs detect | - | 3 rd per level | 2 |
| Move through shadow | `{D}` | 9 S (8) | Sorc, 1 rd | touch | - | Target can move undetected through shadows; -RVe vs detect | - | 3 rd per level | 2 |
| Darkvision | `{D}` | 8 C (8) | Sorc, 1 rd | touch; area 5 (25 m across) | - | Target can see clearly in total darkness | - | 3 rd per RVe | 2 |
| Continual darkness | `{D}{1}` | 8 C (8) | Sorc, 1 rd | touch; area 3 (9 m across) | - | Create darkness attached to inanimate object | - | 1 hour per RVe | 3 |
| Finger of Death | `{D}{D}{D}` | 9 S (13) | Sorc, 1 rd | 3 (9 m) | Def (Dodge) | damage RVs + 6 | - | Instant | 6 |
| Darkness | `{D}{X}` | 7 C (6) | Sorc, 1 rd | touch; area power | - | Complete darkness round the caster (area: a range value a point of power) | a range value of area a point | 5 min per RVe | 4 |
| Shadow shield (2021) | `{D}{D}{X}` | 9 S (7) | Sorc, 1 rd | touch; area 4 (16 m across) | - | Light damage to one target a point of power -RVs SV | one target a point | 1 min per level | 6 |
| Shadow walk (2021) | `{D}{D}{X}` | 8 C (9) | Sorc, 1 rd | touch; area power | - | The caster steps into a nearby shadow and out of another within the area (a range value of area a point of power) | a range value of area a point | Instant | 6 |
| Blades of shadow (2021) | `{D}{D}` | 9 S (6) | Sorc, 1 rd | touch; area 5 (25 m across) | Def (Dodge) | damage SV 4 to every target in the area near a shadow | - | 1 rd per RVe | 4 |

## Multi-school

| Name | Cost | Casting TV (his) | Speed, casting | Range; area | Then | Effect | Power buys | Lasting | Fail |
|---|---|---|---|---|---|---|---|---|---|
| Magic missile | `{F}{L}` | 9 S (6) | Inst, phase | 5 (25 m) | Def (Dodge) | damage RVs | - | Instant | 4 |
| Missile swarm | `{F}{L}{X}` | 9 S (9) | Sorc, 1 rd | 6 (36 m) | Def (Dodge) | damage RVs, one missile a point of power | one missile a point | Instant | 6 |
| Become shadow (2021) | `{D}{W}{2}` | 8 C (9) | Inst, phase | touch | - | The target becomes a shadow | - | 1 rd per RVe | 6 |
| Night vision (2021) | `{D}{W}` | 8 C (7) | Sorc, 1 rd | 3 (9 m) | - | The target sees in low light | - | 1 min per RVe | 4 |
| Cloud kill (2021) | `{D}{G}` | 11 S (7) | Sorc, 1 rd | 5 (25 m); area 4 (16 m across) | Res Drive | Everyone in the area is poisoned: damage RVs + 2 a round, and a light wound | - | 3 rd per level | 4 |
| Stone form (2021) | `{G}{F}{X}` | 8 C (8) | Inst, phase | touch | - | The target turns to stone: can't move; takes damage as class C | 1 rd of duration a point | 1 rd per power | 6 |
| Flame form (2021) | `{F}{L}{X}` | 8 C (10) | Inst, phase | touch | - | The target becomes mystic flame: damage RVs + 3 to whatever it touches | 1 rd of duration a point | 1 rd per power | 6 |
| Infravision (2021) | `{F}{L}` | 8 C (7) | Sorc, 1 rd | 3 (9 m) | - | The target sees heat (thermal sight) | - | 1 min per RVe | 4 |
| Steam ball (2021) | `{F}{W}{2}{X}` | 12 A (9) | Sorc, 1 rd | 6 (36 m); area 4 (16 m across) | Def (Dodge) | damage RVs + 3 + ½ a point of power (fire and water) to everyone in the area; half on a successful save | +½ damage a point (area) | Instant | 8 |
| Fire to ice (2021) | `{F}{W}` | 10 S (9) | Sorc, 2 rd | 1 (1 m) | - | Turns RVe cubic m of fire to ice | - | 3 rd per level | 4 |
| Ice to fire (2021) | `{F}{W}` | 10 S (9) | Sorc, 2 rd | 1 (1 m) | - | Turns RVe cubic m of ice to fire | - | 3 rd per level | 4 |
| Heal wound (2021) | `{L}{G}{2}` | 8 C (9) | Sorc, 3 rd | touch | - | Heals a wound; the target, or the caster instead, takes a light wound | - | Instant | 6 |
| Disguise (2021) | `{L}{W}{1}` | 7 C (9) | Sorc, 3 rd | touch | Res Reasoning | The target looks like someone else | - | 10 min per RVe | 5 |
| Ice blast (2021) | `{W}{L}{2}` | 10 S (8) | Sorc, 1 rd | 5 (25 m); area a 45° cone | Def (Dodge) | damage RVs + 3 in a 45° cone; half on a successful save | - | Instant | 6 |
| Water spout (2021) | `{L}{L}{W}{5}` (was `{L}{W}{6}`) | 12 A (12) | Sorc, 2 rd | 5 (25 m); area 2 (4 m across) | Res Physicality | damage RVs + 8 to everyone in the area | - | 2 rd | 11 |

## Any color (decision 51; Sense magic and Arcane mark given {M})

| Name | Cost | Casting TV (his) | Speed, casting | Range; area | Then | Effect | Power buys | Lasting | Fail |
|---|---|---|---|---|---|---|---|---|---|
| Sense magic | `{M}` | 7 C (6) | Sorc, 1 rd | the caster's level in it as a range value (level 3: 9 m; level 7: 49 m) | - (hidden magic: its own AV) | Senses magic within range: RVr Fair = that magic is there, Good = where, Great = what it is, Superb = its details | - | 1 min per level | 2 |
| Arcane mark | `{M}` | 7 C (6) | Sorc, 1 rd | touch | - | Inscribes the caster's own magical rune or signature on a thing or surface (it can be sensed as theirs) | - | 2^RVe months | 2 |
| Fixed damage | `{M}{M}` (was `{M}`) | 8 C (6) | Sorc, 1 rd | 3 (9 m) | Def (Dodge) | damage SV 3 | - | Instant | 4 |
| Basic damage | `{M}{M}` (was `{M}`) | 7 C (6) | Sorc, 1 rd | touch | Def (Dodge) | damage RVs + 3 | - | Instant | 4 |
| Ranged damage | `{M}{M}` | 9 S (7) | Sorc, 1 rd | 5 (25 m) | Def (Dodge) | damage RVs + 3 | - | Instant | 4 |
| Area damage | `{M}{M}` | 10 S (7) | Sorc, 1 rd | touch; area 4 (16 m across) | - | damage RVs + 3 to everyone in the area | - | Instant | 4 |
| X damage | `{M}{M}{2}{X}` | 12 A (8) | Sorc, 1 rd | 5 (25 m); area 4 (16 m across) | Def (Dodge) | damage RVs + 3 + ½ a point of power to everyone in the area | +½ damage a point (area) | Instant | 8 |
| X boost | `{M}{2}{X}` | 8 C (9) | Sorc, - | touch | - | An any-color damage spell being cast gets +1 damage a point of power (if it succeeds) | +1 damage a point | Instant | 6 |
| X target damage | `{M}{M}{X}` | 9 S (9) | Sorc, 1 rd | 5 (25 m) | Def (Dodge) | damage RVs + 3 to one target a point of power | one target a point | Instant | 6 |
| Temp enchant dmg | `{M}{M}{1}` (was `{M}{2}`) | 8 C (8) | Sorc, 2 rd | touch | - | A held weapon: + damage RVs + 3 | - | 1 min per level | 5 |
| Temp ranged enchant | `{M}{M}{1}` | 9 S (10) | Inst, phase | 3 (9 m) | - | A missile weapon's shots: + damage RVs + 3 | - | 1 min per level | 5 |
| Personal shield | `{M}` | 10 S (6) | Sorc, 1 rd | touch | - | One damage type to the caster -(RVs + 3) SV | - | 1 min per level | 2 |
| Area shield | `{M}{M}` | 12 A (7) | Sorc, 1 rd | touch; area 4 (16 m across) | - | One damage type to everyone in the area -(RVs + 3) SV | - | 1 min per level | 4 |
| X shield | `{M}{M}{X}` | 12 A (8) | Sorc, 1 rd | touch; area 4 (16 m across) | - | One damage type to everyone in the area -(RVs + 3 + power) SV | 1 SV of protection a point | 1 min per level | 6 |
| Alter attribute | `{M}{M}{X}` | 9 S (10) | Sorc, 1 rd | 3 (9 m) | Res Focus | One attribute +/- RVe | 10 min of duration a point | 10 min per power | 6 |
| Wall | `{M}{M}` | 9 S (9) | Sorc, 1 rd | 4 (16 m); area power | - | A wall of the color's element (basic damage) (area: a range value a point of power) | - | 1 min per level | 4 |
## As seeded

Migration 32 (`SchemaInitializer.AddStarterSpells`) seeds this set from `Threa.Dal.SqlLite/Seed/StarterSpells.json`,
an embedded resource (data, not code): one entry per spell in this document's order, holding the skill definition
with its `Power` settings, plus the effect templates the spells need. Each spell skill is inserted only if its id is
missing and each effect template only if a template of that name is missing (the GM's own are kept); a re-run changes
nothing. Every spell is a `SkillCategory.Spell` skill, magic, tagged magical, with gestures and vocals and no
components, its band's difficulty (C 3/6, S 6/9, A 9/12, M 12/15) and the school it is cast with's mana attribute as
its primary. What the app's powers model cannot carry is marked below — each with what was done instead — and the
**(default)** rules are Claude's proposals for Rocky to confirm, not his own decisions. The per-spell table is in the
stage's report (`freehand-report.md`).

- **`{M}` — the any-one-school cost (decision 51) — is stored as the pool `mana:any` and is paid**
  ([POWERS.md](POWERS.md) "Built (stage 10b)"): the caster names one school for all of the power's `{M}` points, on
  top of that school's own named cost. **(default)** No choice and exactly one school can pay: that one; none can, or
  more than one without a naming: refused. The fail penalty counts each `{M}` point as colored.
- **The casting time**: the document gives most of the set's attacks, areas and chains a full round or longer to
  cast — 36 of the set's 44 attacks, areas and chains: 22 areas and 14 attacks; 31 take a full round and 5 take
  longer (Water spout 2 rounds; Freeze, Melt, Lightning and Disguise 3 rounds). They are cast as any full-round
  cast is ([POWERS.md](POWERS.md) "Built (stage 10c)"): started and paid when the casting begins, and landed when
  the casting completes. Casting a step down the casting-time ladder (+1 TV a step, decision 37) stays an option,
  no longer a necessity; the seed is unchanged.
- **(default) A spell skill's primary attribute.** A single-school spell takes its school's mana attribute; a
  multi-school spell takes its first-listed school's; an any-color spell takes the app's default (WIL). The document
  names no attribute for a spell skill.
- **(default) Damage types are the app's.** Fire, light, dark, ice, steam and the any-color spells are Energy; the
  desert twister and the water spout Bashing; thorns and the arrows Piercing; the shadow blades Cutting.
  **(default)** The color paid for an any-color spell's `{M}` can set its damage type (decision 51,
  [POWERS.md](POWERS.md) "Built (stage 10c)"): the school that paid decides when it sets a damage type — by
  default (migration 34) fire, water and light give Energy and life Piercing — else the spell's own stands.
- **The fail column matches the app.** The app derives the fail penalty — 2 a colored point (an any-one-school point
  counts as colored) plus the generic plus 2 for an X (decision 50, [POWERS.md](POWERS.md) "Built (stage 10b)"): the
  column equals the app's formula for every spell, the 31 X spells' included.
- **Durations.** "Per RVe" works through the roll (`Outcome.Scale` RVe times the template's duration). "Per level"
  has no app mechanic: a template or a place is stored at its base number of rounds/minutes/seconds and the GM
  extends it per level. "Per power" works where the spell puts on an effect (the duration buy adds a duration unit a
  point); where it puts on none (a reported effect), the buy is inert and the GM applies the duration.
- **Areas.** "Area power" and "area RVe" are stored as a fixed small area (the app's minimum, 0.5 m radius, or a 2 m
  diameter); the range buy (where the spell has one) extends a power's reach, not its area's size. A cone is the
  app's 60° (the document says 45°), its length the spell's range in meters. "Half on a successful save": the app's
  save avoids rather than reduces — noted for the GM.
- **The fixed "damage SV n"** (Fixed damage, Blades of shadow) is stored as base damage n on the attack: an attack's
  damage is the hit's SV plus the power's base, so the GM reads "SV n" as fixed.
- **Lights** use the app's convention (bright 3 m, dim 6 m); the document gives no meters. The **Darkvision** spell
  resolves the system template of that name, which already exists and is Permanent — its "3 rd per RVe" is not
  applied (the RVe is reported for the GM).
- **Gate**: "power rd" casting is stored as a full round; "range 2 a point" is the range buy (+1 range value a
  point); "casting 1 rd a point" has no buy and is noted for the GM. **X boost**: "Sorc, -" casting is stored as one
  action.
- **Reported for the GM** (no effect-system mechanic; the document's effect text is in the skill's description and
  the reading is reported — `PowerScales.ReportedText`): transformations (Body of Air, Become shadow, Stone form,
  Flame form), teleports (Shadow walk), a disguise, immunities and damage reductions (Shield of Flame, Ice Sheath,
  Aura of Light, Light into Dark, Living Barrier, the shields, Blur, Walk on coals, Immunity to fire), sensing
  (Seek water, Sense magic, Whispering wind), object work (Mend, Arcane mark, Continual light/darkness attached to an
  object), weapon and missile enchants (Flame sword, Frost sword, Ice sword, Temp enchant dmg, Temp ranged enchant),
  wound healing and its trade (Heal wound), reflection (Eye for an Eye, Reverse damage), knockback (Air burst),
  weather and terrain (Rain shield, Freeze, Melt, Fog, Web, Wall of Wind, Wall of stone, Path of ice), shape-at-will
  (Shape fire/water/ice), flight and walking surfaces (Flying, Walk on Air, Water walk), breathing (Water breathing,
  Breath air), fire/water/ice creation and transformation (Essential flame, Call fire, Essential water, Create water,
  Destroy water, Purify water, Fire to ice, Ice to fire), a portal's destination (Gate), mesmerize and cower (Holy
  day, Terror — narrative condition effects), AV bonuses (Speeding Arrow), and the amounts 2^RVe/2^power (Purify
  water and friends, reported RVx).
