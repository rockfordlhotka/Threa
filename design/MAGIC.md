# Magic

**Status: plan, not built.** Nothing here is wired into the app yet. The rules questions in
[Questions for Rocky](#questions-for-rocky) come first; the [stages](#stages-one-pr-each) start once they're
answered. This replaces the plan in [MAGIC_SYSTEM_IMPLEMENTATION.md](MAGIC_SYSTEM_IMPLEMENTATION.md), whose
three "completed" phases were built before the targeted exchange, effect templates, chained effects, full-round
actions and the battle map existed, and never reached the app.

## What exists today

Surveyed 2026-12-12 (live database: no spells, no mana skills, no mana pools, no character with a magic skill;
the four schools Fire, Water, Light and Life are seeded).

| Piece | State |
|---|---|
| Spell skills | Skills with `Category` Spell / Theology / Psionic (`Skill.IsActiveSpell`), Mana skills (`Category` Mana). Learned and raised through `SkillAdvancement` on the character creation Magic tab (`TabMagic`). Spell skills also show in the Actions tab's skill picker, so today a spell can be "used" as a plain skill check: no mana, no effect |
| Play page Magic tab | A mock (`TabPlayMagic`): mana shown as 0 of `Level * 2`, school "Unknown", cost 1, range "Touch"; Gather and Confirm Cast do nothing. Hidden in sci-fi |
| Magic schools | `MagicSchools` table, `MagicSchoolDefinitionEdit` (staff; core schools can't be deleted), admin pages `/gamemaster/magicschools`. The schools list's Delete link goes to a page that doesn't exist |
| Spell effects that work | Effect templates of type `SpellEffect` (Glowing, Darkness, Invisibility, See invisible, Far sight; migrations 15, 16, 18), put on characters by the GM as `EffectRecord`s. Buffs (`SpellBuffBehavior`) don't stack by name. Concentration (casting time, sustained, linked effects) is live |
| Unwired code (tests only) | `SpellCastingService`, `ManaManager`, four spell-type resolvers, a second "spell effect" pipeline (`ISpellEffect`, with its own damage and healing tables and "pump"), `EffectManager` and the `CharacterEffects`/`EffectDefinitions` tables, `SpellDefinitions`, `CharacterMana`, `SpellLocations`/`LocationEffects` |

Why the unwired code can't simply be switched on:
- It applies results through `EffectManager` (the `CharacterEffects` table, wall-clock durations), which the app
  doesn't read; spell effects in play are `EffectRecord`s from effect templates, with behaviors, the character's
  clock and next effects. (Its one call to apply an effect also binds to the wrong overload and would throw.)
- It pays no AP or FAT, uses no `SkillEdit.AbilityScore` (items, effects, wounds), has no multiple-action penalty,
  no casting time or concentration, and works outside a unit of work.
- Damage is only reported, never applied: it doesn't go through armor (`MultiDamageResolver`), the damage tables
  or the targeted exchange; damage spells are found by matching words in the spell's name.
- Areas are narrative location names under an int campaign id, not battle map regions under a table.
- Mana exists in four shapes (per-school `CharacterMana` pools, `Skill.ManaRequirements`, `SpellDefinition.ManaCost`,
  "pump" mana) and max mana is the mana skill's level in one place and `Level * 2` in another. Schools are a fixed
  enum in the pools and spells, but GM-editable strings in `MagicSchools`, so a school a GM adds can never have mana
  or spells.

## Principles

Magic is built from what the app already does, not beside it:

1. **A spell is a skill.** Its spell settings (school, mana cost, what it does, how it's resisted, range, area) are
   part of the skill definition, edited in the skill editor; how long it takes is the skill's existing `Takes` /
   pre-use concentration, sustaining it is the existing sustained concentration and linked effects.
2. **Casting is an action** through `CombatService`, like Use Skill: refusals first (`CanAct`, AP, mana), paid
   with `ActionPoints.PayAction`, the skill's `SkillEdit.AbilityScore` + boost + multiple-action penalty, rolled with
   the injected `IDiceRoller`, all in one unit of work on the stored character.
3. **What a spell does is an effect template** (`EffectTemplate`, with its behavior state, light, vision and next
   effect), put on the target as an `EffectRecord`; damage and healing go through the damage and healing paths
   that weapons and medicine use. No spell is found by its name.
4. **A spell against someone is a targeted exchange**, as an attack is: the target defends (or resists), the
   exchange pays, refunds and resolves server-side, and the map's facts (range, sight, cover, light) apply.
5. **Areas and places are the battle map's**: area templates pick the targets, regions hold lasting spells. Without
   a map the caster or GM names the targets.
6. **Mana lives on the character**, saved with it (clone, concurrency and units of work come free), per school, and
   a school is the GM-editable `MagicSchools` row.
7. NPC agents get the same casting as players, as with every other action.

## Questions for Rocky

Nothing below is decided; each has the current docs' or code's answer where there is one.

**Mana**
1. One mana pool per school (the docs), or one pool for all magic?
2. Max mana per school: the school's mana skill level (`MAGIC_SYSTEM_IMPLEMENTATION.md`), `Level * 2` (the Play
   tab mock), or something else?
3. Recovering mana: the docs' active "gather mana" (the mana skill vs TV 6 on the `ManaRecovery` table, 1 mana per
   minute it takes; a bad failure costs FAT or mana). Is gathering an action in combat (a round), or only out of
   combat (minutes)? And does rest or sleep refill mana, all of it, or at a rate?
4. Is mana spent when the spell is cast whatever the roll (the old code: before the roll), or only on a success?

**Casting**
5. Cost of a cast: an ordinary action (1 AP + 1 FAT or 2 AP, ends concentration and parry mode) plus the mana?
6. What the caster rolls against, per spell: a fixed TV (default 8) for spells on yourself, an ally or an object;
   and against an unwilling target? Options: (a) the target defends as against an attack (dodge, passive TV);
   (b) a resistance roll with an attribute or skill (WIL/Focus, as the old `Willpower` type); (c) per spell, any
   of these (the old `SpellResistanceType`: None, Fixed, Opposed, Willpower).
7. "Pump": the old docs let a caster spend extra FAT or mana for a stronger spell (+1 SV each). Is that the
   existing boost (AP/FAT added to the roll), a separate mana boost to the SV, or both? Per spell
   (`CanPumpWithFatigue`/`CanPumpWithMana`)?
8. Can a spell need mana from more than one school (`ManaRequirements` is a list)?

**Results**
9. Damage spells: through the same damage tables as weapons, with a damage type (Energy, or per spell: a fire bolt
   is Energy, a stone shard Piercing), and armor absorbing as it does for weapons? The old docs had a separate
   energy damage table.
10. Healing spells: heal FAT/VIT by SV like the old healing table, or work like medical treatment (healing
    concentration, heals when it completes)?
11. Sustained spells: drain per round per spell (the concentration doc's tiers: minor 1 FAT, moderate 2 FAT, major
    1 FAT + 1 VIT, epic 2 FAT + 2 VIT)? Set per spell in the skill editor?
12. Area spells: one roll by the caster compared with each target's defense (the old docs)?
13. Environmental spells (wall of fire, fog, silence, entangle, consecrate): as battle map regions whose triggers
    and effects already exist (damage, effects, darkness), lasting a duration and/or the caster's concentration?
    Without a map, only a note to the GM?
14. Silence "prevents spellcasting": a condition that refuses casting (and, generally, conditions that stop
    casting: gagged, bound hands)?

**Scope**
15. Theology and psionics: the same casting with another resource (favor, psi; or FAT for psionics), or later?
16. Who writes spells: the GM in the skill editor (spell settings on the skill), and do we seed a starter set per
    school (fire bolt, heal, light, shield...)? The live database has none.
17. Can a GM add schools that get mana and spells (the old enum couldn't)? I'd say yes.
18. The old unwired code (`SpellCastingService`, resolvers, `ISpellEffect`, `EffectManager`, `CharacterEffects`,
    `SpellLocations`/`LocationEffects`, `CharacterMana`, `SpellDefinitions`): you said never delete the magic work
    while it was in progress. Once the stages below cover what it did, may it be retired (with its tables), or
    kept? Retiring it also settles the review's "effect stacking and DoT ticks in the DAL" item: those rules live
    only in `CharacterEffectDal`/`ItemEffectDal`, used only by `EffectManager`.

## Stages (one PR each)

A first sketch; it changes with the answers. Each stage leaves the app working.

1. **Spell settings and schools.** The spell part of a skill definition (school, mana cost, kind: self, ally,
   attack, area, place; the effect template; resistance; range; area size; sustain drain); the skill editor's
   Spell section; a school's mana skill; fix the schools list's Delete. No casting yet.
2. **Mana.** Per-school pools on the character (current and max, saved with it); the Play page's Magic tab shows
   them (the mock goes); gathering mana as an action through `CombatService`; recovery on rest, per the answers.
   NPC agents see mana in `get_npc`.
3. **Casting on yourself or an ally.** `CombatService.CastSpell`: refusals, pay, spend mana, roll, put the spell's
   effect template on the target; casting time and full-round spells through the existing concentration and
   full-round actions; sustained spells with their drain and linked effects; healing spells. The Magic tab's
   Cast. Logged at the table.
4. **Casting at someone.** A spell attack through the targeted exchange (`AttackOptions` builds it, the target
   defends or resists per the answers, `ExchangePayments` pays and refunds mana with the rest); damage through
   `MultiDamageResolver`; on-hit spell effects through the existing on-hit path; the map's facts.
5. **Area spells.** The battle map's area templates pick the targets (or the caster names them); one roll, each
   target defends; map effects (explosion) play.
6. **Spells on a place.** Environmental spells as scene regions with their triggers and effects, ending with their
   duration or the caster's concentration; magical darkness and silence regions.
7. **NPC agents cast.** `cast_spell` (a proposal like `attack`), `gather_mana`; the agent's spell list.
8. **Retire the old magic code** (if question 18 says so), with its tables in a migration, which also takes the
   effect rules out of the DAL.
