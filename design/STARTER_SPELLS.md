# Starter Spells (DRAFT for Rocky's review)

**Status: draft, not seeded.** This is the starter set [POWERS.md](POWERS.md) decision 16 asks for: a full set per
school, for Rocky to review before stage 10 seeds it. Every number here is a proposal.

**Superseded (Rocky 2026-12-13):** Rocky has his own spell lists and pricing sheets, so the starter set will be his
spells, priced by his calculators ([POWERS.md](POWERS.md) decisions 40-42); this draft stays until that rewrite.
Decisions 44 and 48 (gathering is slow; only gathering reclaims mana) rule out its mana-restoring spells (Rootdraw,
Bellows Breath, Vein Offering).

**Inspiration and the names rule.** Rocky 2026-12-12: "we modeled a lot of our magic system (loosely) on Magic the
Gathering - colored mana plus FAT to cast, FAT to boost." So the schools are colors, and these spells borrow the
*mechanics* of MtG's instants and sorceries (direct damage, counters, bounce, removal, pump, protection, healing,
insight like card draw, mental disruption like discard, drain, fog, mana rituals). No summoned creatures and no
auras (decision 35). **Every name and every line of wording is Threa's own**: no card names, card text or flavor.

| School | Color | Identity |
|---|---|---|
| Fire | red | Direct damage, haste, breaking things, fast mana at a price |
| Water | blue | Counters, pushing and freezing (tempo), insight, invisibility, copying, time |
| Light | white | Protection, preventing damage, dazzling, rallying allies, dispel, judgment of the undead |
| Life | green | Strength surges, regrowth and healing over time, roots and haze, shrugging off spells, mana from the land |
| Dark | black | Drain, curses, fear, stripping mana and thought, speaking with the dead, death outright |

## Legend

- **Tier** (SKILL_PROGRESSION.md difficulty, so XP cost): **C** cantrip (3), **S** standard (6), **A** advanced (9),
  **M** master (12).
- **Speed:** **Inst** = instant (a phase; castable as a reaction: a defense, or a counter to a spell being cast);
  **Sorc** = sorcery (your own action only).
- **Cost** (on top of the ordinary action, 1 AP + 1 FAT or 2 AP): `{F}` Fire, `{W}` Water, `{L}` Light, `{G}` Life
  (green), `{D}` Dark; `{n}` is n generic points, each paid with another school's mana, or 2 AP, or 1 AP + 1 FAT.
  `{1}{F}{F}` = 2 Fire + 1 generic. Spent whatever the roll (decision 3).
- **Casting time:** *phase* (instants), or *n rd* (rounds of casting concentration; 1 rd is a full round). Each step
  down the ladder is +1 TV (decision 37); not repeated per spell.
- **Requirements:** **G** gestures, **V** vocals, **C:** a component, consumed by the cast. Skipping any is +1 TV
  (decision 36); a cast with neither G nor V is subtle (decision 39).
- **Check:** **TV 8** fixed (self, ally, object); **Def** = the target defends as against an attack; **Res X** = the
  target makes a resistance roll with X (Focus = WIL, Drive = END, Physicality = STR, Awareness = ITT) against the
  caster's AV. "each" = an area: one roll by the caster, each target defends or resists (decision 10).
- **Delivery:** Self; Other (touch or a range); Attack (through the exchange; touch / short / medium / long); Area
  (radius in meters, at a range); Place (a map region, lasting its duration; no map: a note to the GM).
- **Outcome:** damage is **normal SV damage** as a weapon's: *Energy +3* = the hit's SV + 3, damage type Energy,
  armor absorbs. Named tables are the existing `ResultTableType`s. Effects in *italics* are existing templates;
  **bold** ones are new (see [New effects](#new-effects-these-spells-need)).
- **Pump f:** straight FAT after a success (decision 32), and what it buys. "—" = no pump beyond the ordinary boost.
- **Lasting:** Instant, a duration (rd = round, turn = 10 minutes in this draft; the app no longer has turns, POWERS.md decision 47), or *sust.* (concentration with its drain tier:
  minor 1 FAT, moderate 2 FAT, major 1 FAT + 1 VIT, epic 2 FAT + 2 VIT per round).
- **Tags:** every spell here is **magical**.

## Fire (red)

| Name | Tier | Speed | Cost | Casting time | Requirements | Check | Delivery | Outcome | Pump f | Lasting |
|---|---|---|---|---|---|---|---|---|---|---|
| Ember Flick | C | Inst | `{F}` | phase | G | Def | Attack, short | Energy +1 | +1 SV / 2f | Instant |
| Palm Flame | C | Sorc | `{F}` | 1 rd | G V | TV 8 | Self | *Glowing* (a flame in the hand; lights dry tinder it touches) | +1 turn / f | 1 hour |
| Bellows Breath | C | Inst | `{F}` | phase | V | TV 8 | Self | **Stoked**: +2 Fire mana, Fire spells only; the caster takes 1 FAT | — | To end of next rd |
| Coal Dart | S | Inst | `{1}{F}` | phase | G V | Def | Attack, medium | Energy +3 | +1 SV / 2f | Instant |
| Branching Flame | S | Sorc | `{1}{F}{F}` | 1 rd | G V | Def each | Attack, up to 3 targets, short | Energy +1 each (one roll) | +1 target / 2f | Instant |
| Quickening Heat | S | Inst | `{1}{F}` | phase | G | TV 8 | Other, touch | *Haste* | +1 rd / f | 3 rd |
| Brittleflame | S | Inst | `{1}{F}` | phase | G V | TV 8 (loose item); Def (held or worn) | Attack, short, one item | Energy +4 to the item's durability (a blade, a shield, a lock) | +1 SV / 2f | Instant |
| Burning Line | A | Sorc | `{2}{F}{F}` | 2 rd | G V; C: a flask of lamp oil | TV 8 | Place: line 8 m x 1 m, medium | Region: Energy SV 3 on entering or ending a round in it; gives light | +1 rd / f | 3 rd, or sust. (moderate) |
| Ember Globe | A | Sorc | `{2}{F}{F}` | 2 rd | G V; C: a pinch of sulfur | Def each | Area 3 m radius, long | Energy +4 | +1 SV / 2f, or +1 m / 2f | Instant |
| Unbound Pyre | M | Sorc | `{3}{F}{F}{F}` | 3 rd | G V; C: a fire opal | Def each | Area 6 m radius, long | Energy +6; the area keeps burning (region Energy SV 2) | +1 SV / 2f | Instant; region 2 rd |

## Water (blue)

| Name | Tier | Speed | Cost | Casting time | Requirements | Check | Delivery | Outcome | Pump f | Lasting |
|---|---|---|---|---|---|---|---|---|---|---|
| Ripple Sight | C | Inst | `{W}` | phase | V | TV 8 | Self | **Foresight**: +2 AS on your next roll | — | Until used, max 3 rd |
| Frost Slick | C | Sorc | `{W}` | 1 rd | G | TV 8 | Place: 2 m radius, short | Region: difficult terrain; entering, a Dodge roll vs TV 8 or *Prone* | +1 rd / f | 3 rd |
| Quell the Cast | S | Inst | `{W}{W}` | phase (reaction) | G V | vs the casting caster's AV (see Questions) | A spell being cast, medium | **Counter**: the spell fails; its cost and mana stay spent; its casting concentration ends | — | Instant |
| Undertow Push | S | Inst | `{1}{W}` | phase | G | Res Physicality | Attack, short | Pushed 1 m per SV (min 2 m) straight away from the caster; *Prone* at SV 4+ | +1 m / f | Instant |
| Hoarfrost Spear | S | Inst | `{1}{W}` | phase | G V | Def | Attack, medium | Piercing +3 (an ice shard) | +1 SV / 2f | Instant |
| Frozen Footing | S | Sorc | `{1}{W}` | 1 rd | G V | Res Physicality | Attack, medium | **Ice-bound** | +1 rd / f | 1 rd per 2 SV (min 1) |
| Glass-Water Shroud | A | Sorc | `{1}{W}{W}` | 2 rd | G V | TV 8 | Self or other, touch | *Invisibility* | — | Sust. (minor) |
| Reading the Deep | A | Sorc | `{1}{W}{W}` | 3 rd | G V; C: a vial of rainwater | TV 8 | Self; a place or object within 10 m | Perception table: one true answer from the GM per 2 SV (what happened here, what it is, what's hidden) | +1 answer / 3f | Instant |
| Twin Ripple | A | Inst | `{1}{W}{W}` + the copied spell's mana (any colors) | phase (reaction) | G V | TV 8 | As the copied spell (new targets allowed) | Copies a cantrip or standard spell cast within medium range this phase, with this roll | — | As the copied spell |
| Tide Held Still | M | Sorc | `{3}{W}{W}{W}` | 3 rd | G V; C: an hourglass (shatters) | TV 8 | Self or other, touch | The target alone takes an extra round after this one (AP refilled; the GM runs it before the next round) | — | 1 extra rd |

## Light (white)

| Name | Tier | Speed | Cost | Casting time | Requirements | Check | Delivery | Outcome | Pump f | Lasting |
|---|---|---|---|---|---|---|---|---|---|---|
| Lantern Word | C | Sorc | `{L}` | 1 rd | V | TV 8 | Other, touch (a person or an object) | *Glowing* | +1 turn / f | 1 hour |
| Gleam Guard | C | Inst | `{L}` | phase (defense) | G | The cast is the active defense: its roll vs the attack's AV | Self | A flash of light turns the blow: success is a miss, as a dodge | — | Instant |
| Kindly Dawn | C | Sorc | `{L}` | 1 rd | G V | TV 8 | Other, touch | Healing table at once by SV, FAT only | +1 FAT / 2f | Instant |
| Glare | S | Inst | `{1}{L}` | phase | G | Res Awareness | Attack, short | *Blinded* | +1 rd / f | 1 rd per 2 SV (min 1) |
| Brightmail | S | Inst | `{1}{L}` | phase | G V | TV 8 | Self or other, short | **Warded**: absorbs SV/2 + 2 of damage SV, any type, before armor | +1 absorbed / 2f | 1 turn, or until spent |
| Banner of Morning | S | Sorc | `{1}{L}{L}` | 1 rd | G V | TV 8 | Area: allies within 6 m of the caster | *Blessed* | +1 rd / f | 3 rd |
| Lift the Working | S | Sorc | `{1}{L}` | 1 rd | G V | Per effect: TV 8, +2 advanced, +4 master; a sustained one: its caster's Res Focus | Other or object, touch | **Dispel**: removes each magical-tagged effect on the target the roll beats (caster picks the order) | — | Instant |
| Sunshaft | A | Inst | `{2}{L}` | phase | G V | Def | Attack, long | Energy +3; +3 more against cold characters (undead, constructs) | +1 SV / 2f | Instant |
| Truce of Light | A | Inst | `{2}{L}{L}` | phase | G V | TV 8 | Place: 6 m radius round the caster | **Truce** region: attacks inside or into it deal no damage (they still roll; on-hit effects still land) | +1 rd / 2f | 1 rd |
| Noon's Reckoning | M | Sorc | `{3}{L}{L}{L}` | 3 rd | G V; C: a silver sunburst | Def each | Area 10 m radius round the caster: everyone in it | Energy +5 (+3 more vs cold); ends magical *Darkness* in the area | Spare one target / 2f | Instant |

## Life (green)

| Name | Tier | Speed | Cost | Casting time | Requirements | Check | Delivery | Outcome | Pump f | Lasting |
|---|---|---|---|---|---|---|---|---|---|---|
| Draw the Venom | C | Sorc | `{G}` | 1 rd | G; C: a pinch of charcoal | TV 8 + the poison's strength | Other, touch | Removes *Poisoned* (one poison) | — | Instant |
| Rootdraw | C | Sorc | `{G}` | 3 rd | G V (standing on living ground) | TV 8 | Self | ManaRecovery table by SV, into any one school's pool; usable in a fight, unlike gather; once per rest | — | Instant |
| Beastspeech | C | Sorc | `{G}` | 1 rd | V | TV 8 | Self | **Beast-tongue**: talk with animals (Social table as usual) | +1 turn / f | 1 turn |
| Heartwood Swell | S | Inst | `{G}` | phase | G | TV 8 | Self or other, touch | **Oak-strong**: +3 Physicality, +2 SV on melee hits | +1 rd / f | 1 rd |
| Greensap Mending | S | Sorc | `{1}{G}` | 2 rd | G V | TV 8 | Other, touch | Healing like medical treatment: *Regenerating* | +1 turn / 2f | 1 turn |
| Clutching Roots | S | Sorc | `{1}{G}{G}` | 2 rd | G V | Res Physicality each, entering and each round inside | Place: 4 m radius, medium | *Grappled* while inside | +1 m / 2f | Sust. (minor) |
| Pollen Haze | S | Sorc | `{1}{G}` | 1 rd | G | TV 8 | Place: 6 m radius, medium | **Haze** region: sight 2 m inside; ranged attacks into, out of or through it +4 TV | +1 rd / f | 3 rd |
| Leafcloak | A | Inst | `{1}{G}{G}` | phase (reaction to a spell) | G | TV 8 | Self or other, short | **Spellshroud**: +4 to defenses and resistance rolls against spells | +1 rd / f | 3 rd |
| Old Grove's Mercy | A | Sorc | `{2}{G}{G}` | 2 rd | G V; C: a sprig of living heartwood | TV 8 | Other, touch | Healing table at once by SV (VIT and FAT); removes 1 wound per 4 SV | — | Instant |
| Hymn of the Running Herd | M | Sorc | `{3}{G}{G}{G}` | 3 rd | G V; C: a stag's antler tine | TV 8 | Area: allies within 10 m of the caster | **Oak-strong** and *Haste* | +1 rd / f | 3 rd |

## Dark (black)

| Name | Tier | Speed | Cost | Casting time | Requirements | Check | Delivery | Outcome | Pump f | Lasting |
|---|---|---|---|---|---|---|---|---|---|---|
| Cold Palm | C | Inst | `{D}` | phase | G | Def | Attack, touch | Energy +2; the caster regains FAT equal to half the FAT it deals | +1 SV / 2f | Instant |
| Pooling Dusk | C | Sorc | `{D}` | 1 rd | G V | TV 8 | Place: 3 m radius, short | *Darkness* (magical) | +1 m / 2f | Sust. (minor) |
| Vein Offering | C | Inst | `{D}` + 1-3 VIT | phase | G | TV 8 | Self | **Stoked**: Dark mana = VIT paid + 1, past the pool's max; the VIT is lost on a failure too | — | To end of next rd |
| Sapping Curse | S | Sorc | `{1}{D}` | 1 rd | G V | Res Drive | Attack, medium | *Weakened* | +1 turn / f | 1 turn |
| Marrow Draw | S | Sorc | `{1}{D}{D}` | 1 rd | G V | Def | Attack, short | Energy +3; the caster heals 1 VIT per 2 VIT it deals | +1 SV / 2f | Instant |
| Cold Murmur | S | Inst | `{1}{D}` | phase | V | Res Focus | Attack, medium | **Frightened** of the caster | +1 rd / f | 2 rd |
| Hollow Mind | S | Sorc | `{1}{D}` | 1 rd | G V | Res Focus | Attack, short | Loses SV/2 mana (min 1) from its fullest pool, or 2 FAT with no mana; any casting concentration breaks | +1 mana / 3f | Instant |
| Ask the Buried | A | Sorc | `{1}{D}{D}` | 3 rd | G V; C: a handful of grave soil | TV 8, +2 per day dead | Other, touch: a corpse | Social table: one answer per 2 SV, only what the dead knew | +1 answer / 3f | Instant |
| Final Syllable | A | Inst | `{2}{D}{D}` | phase | V | Def | Attack, medium | Energy +6; no effect on cold characters | +1 SV / 2f | Instant |
| The Night That Feeds | M | Sorc | `{3}{D}{D}{D}` | 3 rd | G V; C: a black pearl | Def each | Area 6 m radius, long | Energy +4 to each (cold characters unharmed); the caster heals 1 FAT and 1 VIT per target hit; magical *Darkness* on the area | +1 SV / 2f | Instant; Darkness 3 rd |

## Multi-school

| Name | Tier | Speed | Cost | Casting time | Requirements | Check | Delivery | Outcome | Pump f | Lasting |
|---|---|---|---|---|---|---|---|---|---|---|
| Kettle Burst (Fire + Water) | S | Sorc | `{1}{F}{W}` | 1 rd | G V | Def each | Area 3 m radius, medium | Scalding steam: Energy +3; *Blinded* 1 rd at SV 3+ | +1 SV / 2f | Instant |
| Hush of the Deep (Water + Dark) | A | Inst | `{1}{W}{D}` | phase (reaction) | V | As Quell the Cast | A spell being cast, medium | **Counter** (as Quell the Cast), and its caster is **Silenced** | +1 rd / f | 2 rd |
| Dawn of Return (Light + Life) | M | Sorc | `{1}{L}{L}{G}{G}` | 3 rd | G V; C: a flawless diamond | TV 8, +2 per round dead | Other, touch: dead no more than 1 minute | Revived at VIT 1 (as the GM's revive), damaging effects cleared | — | Instant |

**Counts:** 53 spells (10 per school + 3 multi-school): 14 cantrips, 21 standard, 12 advanced, 6 master (one per school,
plus Dawn of Return); 22 instants, 31 sorceries. Counters: Quell the Cast, Hush of the Deep. Dispel: Lift the Working.
Instant defenses: Gleam Guard; reactions to a spell: Leafcloak, Twin Ripple.

## New effects these spells need

Existing templates used: Glowing, Haste, Prone, Blinded, Invisibility, Blessed, Poisoned, Regenerating, Grappled,
Darkness, Weakened. New ones:

| Effect | Type | What it does | Used by |
|---|---|---|---|
| **Stoked** | Spell Effect | Temporary mana in one school's pool, allowed past its max, gone at the end of the next round (Fire's version only pays Fire spells). Needs stage 2's pools to hold it | Bellows Breath, Vein Offering |
| **Foresight** | Buff | +2 AS on the bearer's next roll, then ends | Ripple Sight |
| **Ice-bound** | Condition | Can't move from where it stands (can still act, turn and attack); Dodge -2 | Frozen Footing |
| **Warded** | Spell Effect (protection) | Absorbs a number of damage SV, any type and location, before shields and armor; ends when used up | Brightmail |
| **Oak-strong** | Buff | +3 Physicality and +2 SV on melee hits | Heartwood Swell, Hymn of the Running Herd |
| **Spellshroud** | Spell Effect (protection) | +4 to the bearer's defenses and resistance rolls against magical-tagged powers | Leafcloak |
| **Beast-tongue** | Spell Effect (sensory) | Can talk with animals; no modifiers (a note for the GM) | Beastspeech |
| **Frightened** | Debuff | -2 AV on attacks against its source; can't willingly move closer to it | Cold Murmur |
| **Silenced** | Condition | No vocals: every cast must skip them (+1 TV); the condition POWERS.md "Suppression" names | Hush of the Deep |
| **Truce** (region) | Map region effect | Attacks inside or into it deal no damage; on-hit effects still land | Truce of Light |
| **Haze** (region) | Map region effect | Sight 2 m inside; ranged attacks into, out of or through it +4 TV | Pollen Haze |

The burning regions (Burning Line, Unbound Pyre) and Frost Slick use the existing region triggers (damage, difficult
terrain, an effect), so they need no new effect.

## Questions for Rocky

1. **What does a counter roll against?** Proposal: the casting caster's AV (their cast roll, made then if a
   sorcery is still being cast); the alternative is a Focus resistance. And can a subtle cast (no G, no V) be
   countered at all, or only if someone notices it?
2. **Temporary mana past the pool's max** (Bellows Breath, Vein Offering, MtG's rituals): keep it, gone at the end
   of the next round, or drop rituals for mana?
3. **Dispel strength:** is TV 8 (+2 advanced, +4 master) per effect right for Lift the Working, or should it beat
   the original cast's SV?
4. **Damage scale:** is a spell's hit SV the full AV - TV (as melee) or halved as a ranged hit's, before its +n?
   The modifiers here (+1 cantrip to +6 master) assume the full SV.
5. **The two biggest masters:** is bringing back the dead (Dawn of Return, within a minute) and an extra round
   for one character (Tide Held Still) in keeping with Threa, or too strong for a starter set?
