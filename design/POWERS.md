# Powers: Magic, Psionics, Prayers and Activated Items

**Status: being built, stage by stage** (Rocky answered every question 2026-12-12, described the MtG-like magic
model and the casting trade-offs; see [Decisions](#decisions-rocky)). **Stage 1 is built** ([Built (stage 1)](#built-stage-1-power-settings)), and stage 2a,
a character's mana pools ([Built (stage 2a)](#built-stage-2a-a-characters-mana-pools)), stage 2b, gathering
mana ([Built (stage 2b)](#built-stage-2b-gathering-mana)), stage 2c, pools on items ([Built (stage
2c)](#built-stage-2c-pools-on-items)), stage 2d, outside sources ([Built (stage 2d)](#built-stage-2d-outside-sources)),
stage 3a, casting a power on yourself or a willing character ([Built (stage 3a)](#built-stage-3a-casting-a-power)),
stage 3b, powering a cast and Drive ([Built (stage 3b)](#built-stage-3b-powering-and-drive)), stage 3c, a cast's
action options ([Built (stage 3c)](#built-stage-3c-action-options)), stage 3d, items' powers
([Built (stage 3d)](#built-stage-3d-items-powers)), stage 4, sockets ([Built (stage 4)](#built-stage-4-sockets)), stages 5a-5e, power attacks to reactions (their Built sections), stage 6, areas and chains ([Built (stage 6)](#built-stage-6-areas-and-chains)), stage 7, powers on a place ([Built (stage 7)](#built-stage-7-powers-on-a-place)), stage 8, extended actions and rituals ([Built (stage 8a)](#built-stage-8a-extended-actions), [Built (stage 8b)](#built-stage-8b-rituals-as-powers)), stage 9, enchanting ([Built (stage 9)](#built-stage-9-enchanting)), stage 10, starter spells ([Built (stage 10)](#built-stage-10-starter-spells)), stage 10b, the seeded spells castable ([Built (stage 10b)](#built-stage-10b-the-seeded-spells-castable--any-one-school-mana-and-x-in-the-fail-penalty)), and stage 10c, full-round power attacks and the color's damage type ([Built (stage 10c)](#built-stage-10c-full-round-power-attacks-and-the-colors-damage-type)). The [stages](#stages-one-pr-each) build it; a few [details](#details-to-settle-in-their-stage) are settled in the
stage that needs them. This replaces the old magic-system implementation plan (since deleted); its three "completed" phases were
built before the targeted exchange, effect templates, chained effects, full-round actions and the battle map
existed, and never reached the app.

## The goal

Rocky 2026-12-12: **no duplicate code for similar capabilities.** Magic comes first; psionics (and prayers) may
come someday and work much like magic; implants and other activated items already overlap with both. So this is
not a magic system: it is one shared foundation for anything a character *activates* to put an effect on someone,
which this document calls a **power**, with magic as its first user. Adding psionics later should be data (a pool
kind, a skill category, its powers) and its own few rules, not another casting system.

A power is a spell, a psionic power, a prayer, or an item's activated effect (an implant's wired reflexes, a
gadget's cloak, an enchanted sword's flame), and someday a superhero's power (flight, an energy blast). Ability
score (AS) keeps its meaning; "ability" isn't used for powers to avoid the clash.

**Enchantment** (Rocky 2026-12-12) is the fantasy side of implants: in the fantasy setting an enchantment is
usually bound to a gem or rune set into an item as it is enchanted; some have a number of charges, others draw on
a mystical source such as another plane of existence. So enchantments are item powers like an implant's, the gem or
rune is a socketed item (as a skill chip is slotted into a Skillwire), and charges and outside sources are pools.

**Ritual magic** (Rocky 2026-12-12) has many steps over a long time but major outcomes, and is perhaps most
similar to hacking: both are [extended actions](#extended-actions-rituals-hacking-and-other-long-undertakings).

## Decisions (Rocky)

All 2026-12-12. Numbers are the questions they answered.

**The foundation**
1. **Scope and name:** one foundation called **powers**. Rocky: "I like that, because I suppose someone might do
   superheroes someday too." Nothing in it may assume a power is magical, needs a pool, comes from a school, or is
   a skill: a superhero's power is one more source, with its own pool kind or none.
2. **Pool recovery:** an active **gather** action (a skill roll on a result table, slow, like a ritual (decision 44), not usable in a
   fight) and a **full refill after a night's rest**; a pool kind can override it, and **mana does: only gathering
   brings mana back** (decision 48).
3. **A failed check still spends** its pool cost, as AP and FAT are spent.
4. **Cost:** an ordinary action (1 AP + 1 FAT or 2 AP; ends concentration and parry mode) plus the pool cost,
   unless the power says otherwise (an item toggle that isn't an action, as now).
5. **What a check rolls against:** a fixed TV (default 8) on yourself, an ally or an object; against an unwilling
   target, **per power**: the target defends as against an attack, or makes a resistance roll (e.g. WIL/Focus).
6. **Pump:** normally the ordinary AP/FAT **boost**. Some spells also allow **pumping pure FAT** into the effort;
   in the middle of pumping, the caster can make a **Drive** roll to **convert VIT to FAT** and keep pumping, over
   and over. **What a pumped FAT buys is set per spell** (power, duration, range...).
7. **Damage, per power:** a power that does physical damage usually does **SV damage like normal** (the weapon
   damage path: a damage type, armor absorbs); others read their result from a **result table the power names**.
8. **Healing, per power** (at once by SV, or like medical treatment).
9. **Sustained powers' drain, per power**, from the concentration doc's tiers: minor 1 FAT, moderate 2 FAT, major
   1 FAT + 1 VIT, epic 2 FAT + 2 VIT per round.
10. **Area powers:** one roll by the caster, compared with each target's defense (or resistance) separately.
11. **Powers on a place:** battle map regions with their triggers and effects, lasting the power's duration or the
    caster's concentration; with no map up, a note to the GM.
12. **Suppression by tag:** each power is tagged (magical, psionic, divine, powered); a condition suppresses a tag
    (silence or anti-magic, a null field, EMP): suppressed powers can't be activated and their lasting effects
    pause. Dispel is a power that removes effects with a tag.

**Magic**
13. **Mana:** one pool per school; its max is the school's mana skill level.
14. **A spell can need mana from more than one school** (e.g. 1 Fire + 1 Light).
15. **Schools are the GM's list:** a GM-added school gets a mana skill, a pool and spells.
16. **Spells:** the GM writes them in the skill editor, and the app seeds a **full starter set** per school. I
    draft the list in a design doc for Rocky to review before it's seeded.

**Implants and items**
17. **Implant batteries and energy weapons' power cells are pools on the item**, the same mechanic as fuel and
    charges.
18. **Conditional activation now**, with item powers: an implant that switches itself on when its wearer is hurt,
    at low health, or when combat starts.

**Psionics**
19. Later; pools are designed so a power can spend a **psi pool or FAT**, decided when psionics is built.

**The old code**
20. **Retire it once covered:** the old unwired magic code and its tables go in the last stage, which also takes
    the effect rules out of the data layer (the review's last DAL item).

**Enchantment**
21. **Sockets:** the Skillwire generalized; any item can have sockets for certain item types, and what's socketed
    works through its host while the host is equipped.
22. **Charges:** each enchantment says how it recharges (never, on rest, by a recharge power, over time); an
    empty one stays as an **inert** gem or item that could be recharged.
23. **Outside sources** (another plane, a deity, a power grid): **unlimited unless the GM gives one a limit**
    (then shared by everything drawing on it); the GM can **cut one off** for a time, stopping what draws on it.
24. **Enchanting is a ritual process from the start** (an extended action), not something the GM just sets. A
    socketed gem or rune **can be moved to another item, but that is a process too** (its own extended action,
    risking the enchantment).

**Extended actions**
25. **One mechanic** for rituals, hacking, crafting projects, enchanting and implant installation.
26. **A running AV:** each step is a roll against the step's TV, and its SV (good or bad) adds to the action's
    running **AV**; at the end the outcome's **SV = AV - TV** (the action's TV). The AV grows over time, as Rocky
    put it: "There is the concept of AV (attack value) that is compared against TV. Over time the AV should grow,
    and the AV-TV remains the SV."
27. **Risk and backlash: the GM decides.** The app tracks the risk (a ritual's instability, a hack's alarm) and
    shows it; what happens as it rises is the GM's call.
28. **Participants:** several characters take steps or help; each spends their own pool for their step; all hold
    concentration, and **if any participant's concentration breaks, the ritual is ruined**.
29. **Who drives it: both.** Participants take steps themselves from the Play page; the GM can also call for a
    step's roll (as called rolls do) and step it along.
30. **Components are consumed as it goes:** each step uses up its own.

**The magic model: loosely Magic: The Gathering** (Rocky 2026-12-12: "we modeled a lot of our magic system
(loosely) on Magic the Gathering - colored mana plus FAT to cast, FAT to boost. We ignored summoning and
enchantment cards, but a lot of the other cards really fit quite well")
31. **Colored and generic mana:** a school's mana is a color. A spell's cost has colored mana (e.g. 2 Fire, from
    that school's pool) and may have **generic** mana, each point of which is paid with **another school's mana,
    or 2 AP, or 1 AP + 1 FAT** (Rocky: "'generic' mana is either another color or is 2AP or is AP+FAT").
32. **Casting cost:** an ordinary action (1 AP + 1 FAT or 2 AP) plus the spell's mana; the cast's roll can be
    boosted like any action (each +1: 1 AP + 1 FAT or 2 AP). **After a success**, a spell that allows it takes
    **straight FAT ("f")** for more damage, a longer duration or a longer range (decision 6, with Drive rolls
    turning VIT into FAT to keep pumping).
33. **Instants and sorceries:** a spell says whether it can be cast as a **reaction** (an instant: as your defense
    against an attack, or in response to someone else's spell to counter it) or only as your own action (a
    sorcery).
34. **A fifth school, Dark** (black's themes: necromancy and darkness, drain, curses), seeded with its mana skill
    beside Fire, Water, Light and Life (roughly red, blue, white, green). Rocky 2026-12-13: green is **Life**, and
    black is **Dark**, not Shadow: "let's reserve Shadow for something cool".
35. **The starter spells draw on MtG's instants and sorceries** (summoning and enchantment cards are out: no
    summoned creatures, no auras), with their own Threa names and wording: the mechanics, not the cards. (Since
    decision 41 the starter set is Rocky's own spells, rebalanced to this model: [STARTER_SPELLS.md](STARTER_SPELLS.md).)

**Casting faster and with fewer extras** (Rocky 2026-12-12/13: "a spell can be cast in less time or without
components or gestures or vocals by having the spell's TV be higher. Basically, the idea is that a novice needs to
do all the extras, but a high level caster can skip them because they can generate a higher AS/AV"; and "some
spells (instants) require a _phase_ in a round, while normal spells require n rounds")
36. **Requirements:** a spell's full casting has its **casting time**, **components**, **gestures** and **vocals**.
    A caster may skip gestures, vocals or components, each **+1 TV** (Rocky 2026-12-13, first decided as +2: at +1 a
    level 7 caster skips them all on a whim, decision 53): a fixed rule, the same for every spell.
37. **The time ladder:** an instant takes **a phase** (one action in the round timeline's phase it's cast in); a
    normal spell takes **n rounds** (casting-time concentration); a full round lies between. Each step down the
    ladder (n rounds → n-1 ... → a full round → a phase) is **+1 TV** (Rocky 2026-12-13: "+1 TV is enough"; first
    decided as +2), and **any spell can come down to a phase**.
38. **Instants are cast in any phase you act in** (including phases bought back or forward) **and as reactions**:
    as your active defense when attacked (paid as a defense is), or to counter a spell as it's cast.
39. **A subtle cast is unnoticed:** with no gestures and no vocals, the table's log doesn't name the caster (the
    effect may still be seen); the GM sees it in a GM-only line.

**Rocky's own spell sheets** (2026-12-13: his spell lists and spell-pricing calculators, kept outside the repo)
40. **X is paid before the roll.** A spell with a variable cost (`X` in a cost such as `{2}{F}{F}{X}`) has the
    caster choose X and pay it with the rest of the cost, so it is spent whatever the roll (as decision 3). X is
    power, so it is paid in colorless mana or FAT, never AP (decision 53).
41. **Pricing is one calculation in GameMechanics** that gives the starter spells and the editor's suggested TV and
    cost (a TV from range, area, duration, extra SV and casting time; extra energy lowering it). His calculators are
    the starting point, not the rule: Rocky 2026-12-13, the 2021 calculator "was a concept - if we have something
    better we should use it" (decision 49). The proposal, fitted to his spells' TVs:
    [POWER_PRICING.md](POWER_PRICING.md).
42. **The RV tables** (RVr, RVs, RVa, RVe, RVx; his "RV values" chart) are the scales a power's outcome and
    duration read ("1 min per RVe", "2^RVe", RVx already doubling); the app has their numbers
    (`GameMechanics/Reference/ResultValues.cs`). A bad failure's entries in the chart also carry an AV penalty for
    some rounds ("-3 / -2 AV (2 rnds)"), which the app has only for RVs (`DebuffBehavior`): the stage that reads RVe
    or RVx on a failure adds it.

**His older rules document compared with this design** (Rocky 2026-12-13; his rules document predates this plan)
43. **This design wins over the old rules:** a spell is its own skill, cast with its own AS; the old document's
    Sorcery, Enchantment and Summoning casting skills (with the color skill only setting the mana) are not used.
44. **Gathering mana is slow, like a ritual, and the place matters.** It stays the school's mana gathering skill
    (stage 1), but it takes a long time and its difficulty depends on where the caster is: "recovering water mana in
    a desert, or desert mana in an ocean should be _hard_". The surroundings shift each school's gathering TV (the
    GM sets how a place leans; easy where the school's element is plentiful, hard where it's scarce).
45. **Each power says which RV table its numbers come from:** RVs (an SV, e.g. damage "SV = RVs + 3"), RVe (an
    amount or a duration: "1 min per RVe"), RVx (exponential: sizes and quantities). They are different scales, not
    one formula.
46. **Extended actions keep this design's running AV** (decision 26), not the old document's dice that grow with
    each attempt.
47. **"Turn" goes.** The old sheets' turn is about 10 seconds and the app's is 10 minutes; Rocky: "A Turn should now
    be 10 seconds - or we could totally drop 'Turn' as it is confusing". The app has dropped the word (with
    TIME_SYSTEM.md): times are rounds (3 s), minutes, hours and days. His spells' "turn" (about 10
    seconds) converts to 3 rounds.

**Answers to the spell sheets' questions** (Rocky 2026-12-13)
48. **Only gathering reclaims mana:** no refill on a night's rest (the mana pool kind overrides decision 2).
49. **Pricing:** use the best model we have (decision 41); casting-time steps are +1 TV each (decision 37); range
    and area are **¼ TV per doubling** of the distance or radius (area and distance share the scale). Rocky tried
    whole steps first ("+1 TV, not fractional", per range value), then: "the distance/range _does_ need to be
    cheaper", and chose ¼ per doubling.
    Skipping gestures, vocals or components is +1 TV each too, since decision 53 (decision 36).
50. **Failing has a cost beyond the spent pool:** a power can carry a **fail penalty**, his sheets' "Fail" column:
    a failed attempt puts a -AS effect on the caster for a while, as an interrupted concentration does (the same
    debuff, `EffectList.ApplyConcentrationInterruption`, not a new one).
51. **"Any color" spells stay where they make sense:** a cost can ask for mana of any one school (his sheets' `M`,
    e.g. a basic bolt or shield any caster can cast), and the color paid can set what the spell does (its damage
    type).
52. **Past 10 km takes a ritual** (Rocky 2026-12-13: "it should require a ritual to reach orbit or another planet";
    he chose 10 km). An ordinary activation reaches at most range value 100 (`GameRules.MaxPowerRangeValue`, 10 km),
    for its range and for an area's radius (the same scale). Farther (another city, orbit, another planet) is an
    extended action (decision 25), whose own TV keeps growing with each doubling of the distance
    ([POWER_PRICING.md](POWER_PRICING.md)). The power settings' rules refuse more for an ordinary power now.

**Casting and powering** (Rocky 2026-12-13)
53. **Casting is not powering.** *Casting* a spell is the normal skill mechanic: the roll against the spell's TV,
    paid as an action (AP and FAT), boosted with AP or FAT, plus the spell's own mana. *Powering* it is the energy
    poured into what it does: X chosen before the roll (decision 40) and the straight-FAT pump after a success
    (decision 32), paid in colorless mana (any school's) or FAT, one for one, with Drive rolls turning VIT into FAT
    to keep going (decision 6). **AP never powers a spell**: "no one ever has enough AP", and powering is where a
    caster can literally harm themselves to channel energy. The TV prices casting only; how big the effect is, is
    paid in power. Narrative goal: casters at levels 1-3 cast minor spells usefully (with all the extras), level 5
    drops some extras, level 7+ casts simple spells almost on a whim, and anything major makes even a level 5-7
    caster spend AP and FAT to cast it and FAT (and VIT, through Drive) to power it.
54. **Power buys damage at his sheets' rate:** each point of power adds 1 to the damage against one target, ½ for an
    area ("SV = X + RVs + 3"; Fireball "SV + X/2"). A spell's own base damage is free (decision 61); first decided
    as +1 TV a point.
55. **Two steps** (Rocky: "the TV to actually cast the spell successfully, and then possible saving throws by the
    target(s) to avoid or reduce the effect"): the cast rolls against the spell's TV; on a success each target
    defends or resists against the cast's AV. The check settings gain the casting TV beside the save (stage 3).
56. **An area is a diameter** on the distance scale (Rocky: "Area is a diameter"): area 4 is 16 m across.
57. **Pricing is decided** ([POWER_PRICING.md](POWER_PRICING.md)): the casting TV's shape, the fail penalty from the
    cost, the difficulty bands by TV.
58. **No cap on power** (Rocky: "let's try with no caps"): a cast takes as much power as the caster can pour in,
    limited only by their mana, FAT and VIT (through Drive).

**Rituals** (Rocky 2026-12-13, answering "do rituals have one TV or one per step?": "I think the backlash risk is
sufficient. yes proceed")
59. **A ritual gathers power, not TV.** Rituals "should be able to pull more power together over a longer time":
    its power is gathered over its steps (each participant's own mana, FAT and VIT through Drive; outside sources,
    decision 23; stored power such as a charged gem), with no cap (decision 58). Its TV is priced as any casting
    (what it does; reach past 10 km keeps adding, decision 52) and **isn't capped at 30** (`GameRules.MaxPowerTV`
    is an ordinary power's cap), so a ritual can reach orbit or another planet.
60. **Both kinds of TV, as decision 26:** each step rolls against the **step's TV**, a fixed one (the standard TV 8
    unless the ritual sets another; the casting options apply to a step, such as skipping its components for +1);
    its SV adds to the running AV; at the end the outcome is the running AV - **the ritual's TV**. The step TV
    **doesn't rise with the power held**: the backlash risk is power's only price. The power held is the ritual's
    risk (decision 27's track): the more it holds, the worse the backlash when a broken concentration ruins it
    (decision 28), the GM deciding what that does.

**The starter set** (Rocky 2026-12-13, on [STARTER_SPELLS.md](STARTER_SPELLS.md))
61. **A spell's base damage is free, like a weapon's:** "different spells should have different free base damage -
    like different weapons do". Damage is RVs + the spell's base, which the casting TV doesn't price; power adds to it
    (decision 54). A big base costs colored mana (decision 64).
62. **Gestures and vocals on every starter spell, no components**; each skippable for +1 TV (decision 36).
63. **Sense magic grows with the caster:** a cantrip low-level casters can use, its range the caster's level in it (as
    a range value) and its detail the result (RVr: Fair, there is magic; Good, where; Great, what it is; Superb, its
    details). The starter set also takes the spells only his 2021 list has, and the four blank durations are 1 minute
    per level.
64. **Base damage costs mana, colored up to 3:** a mana per 2 points of a spell's free base damage, colored up to 3
    and generic past that (Rocky 2026-12-13: "increase the cost of those spells - probably with colored mana so it
    requires a higher level in that color"; then, five Light for Lightning being "only available to someone at level
    5, which is pretty high": "I'd like it to be 3L+2"). A school's max mana is its mana skill level (decision 13),
    so a big base needs level 3 in the color: Lightning's +10 is `{L}{L}{L}{2}`. Arcane mark stays in the set, and his
    "WND /" is a light wound.

**Gathering** (Rocky 2026-12-13, asked for stage 2b)
65. **A minute and a FAT per mana:** gathering brings its RVe in mana at 1 a minute for 1 FAT each, his 2021 sheet's
    "Reclaim RVe at 1/min for a cost of 1 FAT" (not his rules document's 10 minutes and 2 FAT a point).
66. **The GM leans each school on the table:** how the place the party is at leans each school's gathering TV is a
    number per school the GM sets on the GM table, kept until changed (map regions may add their own later; not
    asked per gathering).

**Paying FAT for power** (Rocky 2026-12-13)
67. **FAT that powers a spell goes into the damage pool:** "paying straight FAT to power a spell should go into the
    damage pool, not a direct subtraction". X paid in FAT and the straight-FAT pump (decision 53) are added to the
    caster's pending FAT damage, which lands as any FAT damage does (half the pool each round, a dropped-to-0 FAT
    hurting VIT), not taken off current FAT at once. Casting's own costs stay as they are: the action and its AP/FAT
    boost are paid at once (`ActionPoints.PayAction`), as for any skill. **Drive the same way** ("same with the Drive
    skill. The VIT damage goes into the damage pool. The FAT becomes available immediately"): the VIT a Drive roll
    turns into FAT is added to pending VIT damage, and the FAT it gives is added to current FAT at once, ready to
    pour. Why it matters: ordinary actions cost next to
    nothing in practice (FAT comes back a point a round at VIT 5+); the dent comes from pouring AP and FAT into
    boosts, buying time back or forward, and, for casters, powering spells.
68. **Driving hard wounds, as a hit does:** a Drive that costs 4 VIT or more also gives a wound, following the damage
    table's VIT and wounds (GAME_RULES_SPECIFICATION.md "Damage to Health Pools": 4 VIT gives 1 wound, 10 gives 2,
    15 gives 3, 20 gives 4), on the **torso** (overexertion; two torso wounds already mean breathing trouble and
    more FAT drain). "At once" is one use of Drive: its FAT is there at once and its VIT comes through the damage
    pool (decision 67), and the wounds that one use's VIT gives go on at once, as a hit's do while its VIT is still
    pending (Rocky 2026-12-13: "let's follow the damage
    table, so 4 VIT causes a wound, as does VIT 10"; "I agree with Drive wounds hitting the torso"). A wound's FAT
    drain and -2 to every action land while the caster is still casting, and it takes hours (or a healer) to go.
69. **Powering stops at the FAT left; past it, Drive:** the FAT a caster pours into a spell (X in FAT, the straight-FAT
    pump) is capped at the FAT they have left, their current FAT less the FAT damage already pending; for more they
    Drive (decision 67: its FAT is there at once, its VIT through the pool, with decision 68's wounds), so the only
    road from powering to VIT is Drive. The pool itself can still take FAT "negative" (Rocky 2026-12-13: "FAT from
    the pool can bring FAT 'negative', which really means to 0 with VIT damage"): FAT damage that lands from
    anywhere follows the FAT = 0 rule (GAME_RULES_SPECIFICATION.md "FAT = 0": FAT stops at 0, the excess, pending
    included, plus 2 goes to VIT), and powering down to exactly the FAT left drops FAT to 0 when it lands. **FAT 0
    ends it:** at FAT 0 a character can't take any action, Drive included, so a caster drives before their FAT runs
    out or is done (Rocky 2026-12-13, asked after the review of this decision: overflowing FAT into VIT would have
    been a cheaper road to VIT than Drive, with no roll and no wounds).

**Pools on items** (Rocky 2026-12-13, asked for stage 2c)
70. **Power cells stay ammo containers:** an energy weapon's cell already holds shots as a magazine holds rounds, and
    swapping one is a reload; it isn't moved onto the item pool (decision 17 is met by it as it is). Item pools are
    batteries, charges and fuel.
71. **Item pools recharge never, over time, or by the GM:** each pool says never (used up, or until the GM or a
    recharge power fills it) or over time at a rate; there is no night's-rest event, so "on rest" is over time or the
    GM's call.
72. **Fuel moves onto the item pool now:** a light's burn time is the item's fuel pool (in seconds), how it burns
    unchanged.
**Activation** (Rocky 2026-12-14, asked for stage 3)
73. **Stage 3 is four PRs:** 3a casting a power on yourself or a willing target (pay, roll against its fixed TV,
    its effect or healing, the fail penalty, casting time and sustaining); 3b powering (X before the roll, the FAT
    pump after a success) with Drive; 3c the action options (skipping requirements, casting faster, blocked
    requirements, a subtle cast); 3d item toggle and use moved onto the path, with item triggers.
74. **Drive:** the caster chooses how much VIT (N) to drive and rolls Drive once against TV 8; it **costs 1 AP**.
    The N VIT goes into pending VIT damage whatever the roll, and N + SV FAT (never below 0) is there at once.
    Decision 68's wounds come from that one use's N (4 VIT gives a wound). Each further Drive in the same cast is
    +1 TV, so driving a little at a time to dodge the wounds gets ever harder.
75. **Unwilling targets wait for stage 5** (a defense or a resistance roll against the cast); stage 3 casts on
    yourself and willing targets at a fixed TV.
76. **Targets are told and accept** (Rocky 2026-12-14): every target of a power (one, or many for an area or a
    chain-lightning sort of power) gets a dialog that tells them what is being put on them and lets them accept it.
    Not yet built: until then (stage 3a) a cast on another player's character lands at once through a server-made
    permission for that one character, and harmful effects go only on the caster. It comes with or before stage 5
    (unwilling targets) and 6 (areas), and is how a willing target says so.
77. **Items' powers** (Rocky 2026-12-15, "looks good" on the 3d proposal): an item effect can carry the power settings;
    its costs can name the item's own battery or charges as well as mana or a source, spent per activation; a switched-on
    effect can drain its battery over time and goes off when it runs dry; a switchable effect can switch itself on when
    its wearer is hurt, at low health (FAT or VIT falling to a number, 3 by default) or when combat starts, free but paying
    its pool costs; an item power has no roll (one that casts with the wielder's skill comes with power attacks, stage 5).
78. **Psionic powers are mostly unseen** (Rocky 2026-12-15): many psionic powers aren't visible to normal people. When
    psionics is built, a power setting ("not visible to normal senses") makes every cast of it hidden the way a subtle
    cast is (stage 3c: GM-only lines, players told only what they can see), and a sense effect (as see invisible) lets a
    character with it notice. A power with no gestures or vocals isn't hidden by default; the GM marks it so.
    (2026-12-16: decision 80's **Visible** setting already keeps an unseen power off players' maps; "not visible to
    normal senses" can build on it, so that a character with the right sense is drawn it.)
79. **Sockets** (Rocky 2026-12-15, on the stage 4 proposal): an item's sockets are groups, each taking certain kinds
    (chip, gem, rune, mod); a socketed item works through its host while the host is equipped (bonuses, granted skills,
    effects, switchable powers, a weapon's on-hit effects and bonus damage). A chip goes in an implant that takes chips
    (the Skillwire is one), so chips play as before. Socketing is free out of combat and an action in combat until stage 8
    makes setting an enchanted gem an extended action. Some sockets are **permanent**: a rune carved into a blade, a fixed
    gem setting, a hard-wired chip can never be taken out; it goes wherever its host goes. A spent enchantment stays in its
    socket as an inert gem that can be recharged.
80. **Only visible power areas are on players' maps** (Rocky 2026-12-16): "players should only see areas that have a
    visible element - like fog, fire, etc. If there's an area that causes people inside to be in silence, that wouldn't
    appear on the map because it isn't visible." A power's settings say whether what it does can be seen
    (`PowerOutcome.Visible`, the skill editor's "Visible (fog, fire...)" box for an area, a chain or a place); only a
    visible power's place is drawn on players' maps (stage 7's follow-up) and its area's explosion, chain's beams and
    place's cast explosion played for them; nor does a template's map effect play at a token an unseen place acts on. The
    GM's map shows them all, except that token effect. Darkness is always visible. **(default)** A power is visible
    unless the GM unticks the box (a silence), and so is every power stored before the setting (fog, webs and walls stay
    on players' maps) (`PowerCasting.IsVisible`).

## Details to settle in their stage

Not open questions, but details Rocky's answers leave to the stage that builds them (ask then, with a proposal):
- **Pumping pure FAT** (decision 6): how much VIT one Drive roll converts to FAT (by its SV on a result table?),
  and the TV of that roll. What one use of Drive costs besides VIT (a roll that can fail, AP, part of the round)
  decides whether decision 68's wounds can be dodged by driving 3 VIT at a time.
- **Extended actions** (decision 26; a ritual's: decisions 59-60): the TV of each step and the action's final TV, set
  per action (a hack's layers, a ritual's TV); whether the running AV must reach a layer's TV before the next layer can
  be tried. A ritual's settings lift the ordinary power's limits that `PowerSettingsEdit` enforces now (a fixed TV of
  at most 30, range and an area's radius of at most 10 km): decisions 52 and 59.
- **The starter spell set** (decision 16): Rocky's own spells (decision 41), converted to these settings.
- **Gathering** (decision 44): settled by decisions 65-66 and built in stage 2b
  ([Built (stage 2b)](#built-stage-2b-gathering-mana)).
- **The fail penalty** (decision 50): what the Fail number means as an effect (proposal: -1 AS for that many
  rounds, the plain concentration interruption penalty; or a larger penalty for fewer rounds) and whether it
  scales with how badly the roll failed.
- **The hack:** the example below is a proposal; Rocky has a hacking system of his own (not in this repo) to
  compare it with.

## What exists today

Surveyed 2026-12-12. The live database has no spells, no mana skills and no mana pools; the four schools (Fire,
Water, Light, Life) are seeded.

**Live, and the foundation builds on it:**

| Piece | What it already does |
|---|---|
| Effect templates and `EffectRecord` | What any power does: behaviors, the character's clock, `NextEffect` chains, light (`EffectState.Light`) and sight (`EffectState.Vision`: far sight from binoculars, cyber optics or a spell is already one sense; invisibility, darkvision, magical darkness) |
| `ItemActivationService` | An item's toggleable effect switched on or off (`ToggleApCost`, not an action) and an item used (an action, its On Use effects; `UseTakes`/`ToggleTakes` full-round), for players and the NPC agent |
| Fuel (`ItemFuel`, `BurnSeconds`) | A charge on an item, spent while its light effect is on, written back on save: the one resource pool that exists |
| `CombatService.UseSkill` | A skill as an action: refusals, payment, AS, multiple-action penalty, roll, pre-use concentration, post-use concentration, full-round actions |
| Concentration | Casting time, sustained effects with FAT/VIT drain, linked effects removed when it ends |
| Targeted exchange | Attack and defense, payment and refunds, map facts, on-hit effects, bonus damage, damage through armor (`MultiDamageResolver`; `DamageType` includes Energy) |
| Result tables | `ResultTableType` (General, CombatDamage, Crafting, Healing, Social, Perception, Defense, SpellEffect, Movement, ManaRecovery): what a power that names a table reads its result from |
| Called rolls | The GM asking characters for a roll: how the GM calls for an extended action's step |
| Battle map | Area templates, regions with triggers (damage, effects, darkness), map effects |
| Skill chips in a Skillwire | A host item with a number of slots (`MaxChipSlots`) that takes one item type (skill chips; `ItemManagementService.MoveToContainerAsync` enforces it); what's slotted works while the host is equipped (`CharacterEdit` sets chip-granted skills from equipped Skillwires). Today it passes through only a granted skill |
| Magic schools | `MagicSchools` table and admin pages (the list's Delete link goes to a page that doesn't exist) |

## The shared model

### A power's settings

One settings type, used wherever a power is defined:
- on a **skill definition** for spells, psionic powers and prayers (`Category` Spell / Psionic / Theology): the
  skill editor's Power section;
- on an **item effect definition** for implants, gadgets and enchantments: the item effect dialog's matching
  fields.

| Setting | Meaning |
|---|---|
| Cost | The action (an ordinary action by default, a cost that isn't an action, free), and what it takes from pools: from one or more (2 Fire + 1 Light mana, 1 psi, battery charge), mana of **any one school** whose color can set the damage type (decision 51), plus generic points payable from any school's mana or with 2 AP or 1 AP + 1 FAT each, and a variable X chosen and paid before the roll (decision 40); spent whatever the roll. Stage 1 stores named pools and generic; the activation stages add X (stage 3b) and any-one-school mana (stage 10b) |
| Fail penalty | What a failed attempt costs beyond the spent pool: a -AS effect on the caster for a while (decision 50; the concentration interruption debuff). Added with activation (stage 3) |
| Speed | Instant (takes a phase; castable as a reaction: a defense against an attack, or a counter to someone's spell) or sorcery (your own action only) |
| Requirements | The full casting: casting time on the ladder (a phase, a full round, n rounds), components (items consumed), gestures, vocals; each can be skipped, or the time shortened a step, for +1 TV |
| Check | None (an item just works), a skill roll vs a fixed TV (default 8), or against the target: their defense, or a resistance roll (chosen per power) |
| Pump | The ordinary boost on the roll always; after a success, whether straight FAT ("f") can be pumped (with Drive rolls turning VIT into FAT to keep going), and what a pumped FAT buys (damage, duration, range...) |
| Delivery | Self, someone else (touch or range), an attack, an area, or a place |
| What it does | An effect template; damage as normal SV damage (a damage type, armor absorbs) or a result from a named result table; healing, at once by SV or like medical treatment |
| Timing | The existing `Takes` settings and pre-use concentration (instant, full round, N rounds), or an extended action (a ritual) |
| Lasting | Instant, a duration, sustained by concentration (a drain tier per round), or switched on until switched off (drain per time from a pool) |
| Triggers (items) | Switched on by hand, or by a condition: its wearer hurt, low health, combat starting |
| Range, area | Range values like a weapon's; the area template's shape and size |
| Tags | What kind of power it is (magical, psionic, divine, powered): what can suppress it |

### Pools

One pool mechanic for every resource a power spends:
- **On the character:** mana (one per school, max the school's mana skill level), and later psi or favor (a
  psionic power may instead spend FAT). A pool has a kind, current and max (from a skill's level, an attribute,
  or fixed), and recovers by its gather action (a skill roll on a result table, slow, not in a fight; for mana,
  harder or easier with the surroundings, decision 44) and a full refill after a night's rest (not mana: only gathering, decision 48), unless its kind
  says otherwise.
- **On an item:** an implant's battery, an energy weapon's power cell, a torch's fuel, an enchantment's
  **charges**. The existing fuel becomes the first item pool rather than staying a special case. Recovery is the
  pool's own: never (used up), on rest (a battery), by a power (a recharge spell), over time; an empty
  enchantment stays as an inert gem or item that can be recharged.
- **A source outside both:** another plane of existence, a deity (a prayer's), a power grid. The GM defines a
  source; any number of items or characters draw on it; it is unlimited unless the GM gives it a limit (then
  shared, with its own recovery); and the GM can cut it off for a time (a planar disruption, a lost faith, a
  blackout), which stops what draws on it, as suppression does.
A pool on a character or an item is saved with it, so clone-on-save, concurrency and units of work work as for
everything else; a source is its own record.

### Sockets

The Skillwire generalized. An item can have **sockets** that take certain item types: skill chips in a Skillwire,
gems or runes in a sword or a shield, later a mod in a gun. What's socketed works through its host: while the host
is equipped, the socketed item's granted skills, bonuses, item effects (while equipped, on hit for a weapon,
toggles) and powers work as if it were equipped. A chip is slotted as now (`ItemManagementService` and
`EquipmentService`: free out of combat, an action in combat); setting an enchanted gem or rune in, or moving one to
another item, is an extended action that risks the enchantment. The Skillwire becomes the first host on this, with
no change in how chips play. A permanent socket's item never comes out (decision 79).

### One activation path

`CombatService` (with a `PowerService` behind it if it grows) activates any power the same way:
refusals (`CanAct`, AP, pools, suppression) → pay (`ActionPoints` and pools, one unit of work on the stored
character) → the check, if any (`SkillEdit.AbilityScore` + boost + pump + multiple-action penalty, the injected
`IDiceRoller`) → delivery:
- self or someone else: the effect template onto the target (`EffectRecord`), healing per the power;
- an attack: the targeted exchange, the power building an attack the way a weapon does (damage type, range
  values, on-hit effect), so armor, defense, the map's facts, payments and refunds are the exchange's;
- an area: the battle map's area template picks the targets; one roll, each target defends or resists;
- a place: a scene region with its triggers and effects, lasting its duration or the concentration.

`ItemActivationService`'s toggle and use move onto this path (an item's power has no check and a battery or no
pool), so there is one way to activate anything, and an item power's trigger (hurt, low health, combat starting)
activates it through the same path. Casting time, full-round powers and sustaining use the existing concentration
and full-round actions; nothing new.

### Action options

Rocky's casting rule (decisions 36-37) is one case of a pattern that recurs: **an option chosen when acting that
changes the TV and something else**. Casting: skip gestures, vocals or components, or shorten the time a step,
+1 TV each. A hack's step: Quiet, Fast or Brute force (AS, alarm). A ritual step: skip its components. Later perhaps a
called shot. So it's one mechanic, built once: a power (or an extended action's step) offers **options**, each with
its TV change and what it changes (time, cost, components used, noticeability, risk); the activation path applies
the chosen ones before the roll, and the cast screen shows them beside the boost with the resulting TV, so the
trade is seen before rolling. A higher TV means a lower SV, so a quick, silent fire bolt is a weaker fire bolt:
the existing math prices it.

### Suppression

Two kinds:
- **Conditions block requirements, not magic.** Gagged or silenced: no vocals; bound or grappled: no gestures; no
  components to hand: none. The caster can still cast by skipping what's blocked, at its +1 TV (decision 36).
- **Suppression by tag** stops a whole kind of power: an anti-magic field (magical), a null field (psionic), an EMP
  (powered). A suppressed power can't be activated, and its lasting effects pause while suppressed. Dispel is a
  power whose effect removes effects with a tag. A source cut off works the same way for whatever draws on it.

### Extended actions: rituals, hacking and other long undertakings

Rituals, hacking, crafting a masterwork, enchanting an item (and moving a gem), installing an implant and, in
sci-fi, a long repair have the same shape: one mechanic, built once.

An **extended action** is:
- **Steps**, each a roll (a skill or attribute against the step's TV) that takes time: rounds in a fight, minutes
  or hours out of one, played out with the table's game time (time skips run it). Several participants (a coven, a
  netrunner and a rigger) take steps or help. Participants take steps from the Play page; the GM can also call
  for a step's roll, as called rolls do.
- **A running AV**: each step's SV, good or bad, adds to the action's AV. When the action ends, its outcome's
  **SV = AV - TV** (the action's own TV), read like any SV (a result table, the outcome's strength).
- **Opposition** that pushes back: a ward's strength, ICE, a rival caster or sysop, as a step TV that rises, or an
  opponent who acts.
- **Risk**: a track the app keeps and shows (a ritual's instability, a hack's alarm), rising with failed steps or
  risky choices; **what happens as it rises is the GM's call** (a complication, backlash on the participants, the
  action ruined).
- **Costs**: each participant spends their own pool for their step; **components are consumed step by step**
  (items used up as ammunition is); every participant holds concentration, and **any participant's break ruins
  the ritual**.
- **The outcome**: a power's delivery like any other (an effect template on someone, a scene region on a place, a
  summoned NPC, an enchanted item), or for a hack or a craft its own result (a door opened, data, an item made),
  scaled by its SV.

Rituals are powers whose timing is an extended action instead of one check; the rest of the power (pools, tags,
suppression, delivery) is the same. Called rolls, concentration, full-round actions and the time system already
carry long actions; an extended action ties them together rather than replacing them.

#### Example: a hack (a proposal, to compare with Rocky's hacking system)

The netrunner jacks into a corporate system while the team works the building on the battle map, in the same
rounds: the hack's clock and the fight's are one clock.

- **The system** (set up by the GM): layers, each with a TV the running AV must reach to get through it:
  *Perimeter* (AV 4), *Gateway* (AV 10), *Core* (AV 18, and the payoff's TV). Each step rolls against the layer's
  step TV (8, 10, 12). Some layers have ICE: a *Watchdog* that raises the alarm each round it isn't dealt with,
  *Black ICE* that attacks the runner (biofeedback: FAT/VIT damage through the ordinary damage path).
- **Each round the runner picks an approach**, the choice that makes it a game: *Quiet* (AS -1, little alarm),
  *Fast* (normal AS, more alarm on a failure), *Brute force* (AS +2, alarm on every step). The step's SV adds to
  the running AV.
- **Programs are powers on the runner's deck**: the cyberdeck is a host with sockets, its programs socketed
  chips, each a power spending the deck's battery: *Icebreaker* (an attack on ICE), *Decoy* (alarm down),
  *Cloak* (the next failed step raises no alarm). So hacking adds no activation code of its own.
- **The alarm track** is shown to the GM, who decides what it means as it rises: a sysop noticing (the system
  locks a layer, adds ICE, or calls security, who show up on the battle map), a trace starting, lockout with
  biofeedback.
- **Payoffs at the Core** are ordinary app actions, stronger with more SV: open a door on the scene
  (`DoorSetter`), loop the cameras (the guards' sight on the map), turn a turret (an object token) against its
  owners, take data (a GM note or an item).
- **Helping**: a rigger with Electronics helps the runner's steps; a teammate in meatspace protecting the
  runner's body matters, because the body is on the map.

#### Example: a ritual (the same mechanic)

A coven raises a ward around a keep before the siege.

- **Setup**: the ritual power (TV 15): the circle drawn as a scene region, then *Invocation* steps, then the
  *Binding*.
- **Each step** a participant rolls the ritual's skill against the Veil's resistance (TV 8, rising by 1 each step:
  the longer it goes, the harder it gets) or a rival caster's counter-ritual; its SV adds to the running AV; the
  step spends 1 mana from whoever takes it and consumes its components (silver dust, then a heartstone).
- **Instability** rises with failed steps; the GM decides when a spirit drawn by the power manifests, a wild
  effect lands on a participant, or backlash turns the power on the circle.
- **Interruption**: if any participant's concentration breaks, the ritual is ruined.
- **The payoff** at the Binding: SV = AV - 15; the ward is a scene region with its effects (a barrier, darkness
  against intruders) lasting days, longer with more SV.

### What stays specific

- **Magic:** schools (colors), mana pools per school, generic mana, instants and sorceries, the casting requirements and time ladder, the spell XP tiers
  (SKILL_PROGRESSION.md), the starter spells.
- **Psionics, prayers (later):** their pool kinds (or FAT) and anything genuinely their own.
- **Implants:** installation (an extended action), rejection, grades, maintenance; skill chips.
- **Enchanting:** a ritual (an extended action) that binds a power and its pool (charges or a source) into an
  item or a gem; moving a gem is another.

## Built (stage 1): power settings

- **The settings** are `PowerSettings` (`Threa.Dal/Dto/PowerSettings.cs`), kept on a skill definition as
  `Skill.Power` (null for a skill that isn't a power): pool costs (`PowerPoolCost`, a pool kind and an amount;
  a school's mana is `PowerPools.Mana(schoolId)`, `"mana:fire"`), generic cost, speed (`PowerSpeed` Sorcery /
  Instant), requirements (gestures, vocals, components: item template and quantity), check (`PowerCheckKind`:
  none, fixed TV, the target's defense, the target's resistance with an attribute or skill), delivery
  (`PowerDeliveryKind` self / other / attack / area / place, a range value, a radius), outcome (an effect
  template, an SV damage type, a result table, `PowerHealing`), pump (straight FAT, `PowerPumpBuys`, the GM's
  words), lasting (`PowerLastingKind`, a sustain tier), tags (`PowerTags`: magical, psionic, divine, powered).
  How long it takes is the skill's own `Takes` (a phase is one action).
- **Editing** is `SkillDefinitionEdit.Power`, a `PowerSettingsEdit` child (`GameMechanics/Powers`) with its rules
  (generic cost 0+, a fixed TV 1-30, a resistance names what resists, an area or place has a radius, pumped FAT
  says what it buys, each cost has a pool and 1+, each component an item and 1+). Its owner (`IPowerOwner`) is
  told when the speed changes: **an instant takes one action** is a rule on the skill's `Takes`. A skill made a
  power gets its category's tag (`PowerTags.DefaultFor`: a spell is magical); only a power's category saves the
  settings (`PowerSkills.IsPowerCategory`). The old pump flags on `Skill` (`CanPumpWithFatigue`,
  `CanPumpWithMana`, `PumpDescription`) are gone; `ManaRequirements` went in stage 13, with the old magic code and
  the unwired `ActionResolver` that was its only reader.
- **The skill editor's Power section** is the `PowerSettingsEditor` component (`Threa.Client/Components/Shared`),
  rows of its owner's form table, so the item effect dialog can use the same one later.
- **Schools and mana skills** (migration 26): the fifth core school, **Dark** (migration 27 turns a Shadow school
  left by 26's first version, which seeded "shadow", into Dark); every school gets its mana
  gathering skill (`ManaSkills.Create`: the Mana category, a magic skill at difficulty 6/9, the Mana Recovery table
  at TV 6), with Rocky's attributes per color (Fire END/WIL, Water INT/ITT, Light WIL/SOC, Life STR/ITT, Dark
  INT/PHY; `MagicSchoolDal.ManaAttributes`); a school the GM had added gets one with WIL; a skill already there under
  the id is kept. A school the GM adds now gets its mana skill when it's saved (`MagicSchoolDefinitionEdit`, one unit
  of work; its `ManaSkillId` defaults to `<id>-mana`).
- **The schools list's Delete** goes to a confirm page (`MagicSchoolDelete`, as skills and items have); the school's
  mana skill and spells stay.
- **The starter spells** are drafted for Rocky's review in [STARTER_SPELLS.md](STARTER_SPELLS.md) (not seeded;
  stage 10 seeds the reviewed set).

## Built (stage 2a): a character's mana pools

Stage 2 is split: 2a the pools on characters, 2b gathering, 2c pools on items (fuel, batteries, charges), 2d outside
sources (all built).

- **Saved with the character:** `Character.Pools` (`CharacterPool`: `Kind` "mana:fire", `Current`, `MaxSkillId`),
  carried on `CharacterEdit` as JSON (`PoolsJson`, as the chronicle), so the save clone, concurrency and units of
  work work as for the rest of the character (no separate table; the old `CharacterMana` table goes with the old
  magic code, decision 20). The pool code is `CharacterEdit.Pools.cs`.
- **Which pools and their max:** one per school whose mana skill the character has at level 1 or more
  (`SyncPools`, on fetch and before a save, from the schools as stored: a mana skill learned since the load gets
  its pool at the save); the max is the skill's level, read live, so it follows the skill and the amount never
  shows above it. A pool whose skill was lost is kept at 0 max and not listed.
- **A new pool starts full until the character has first played** (its chronicle's FirstPlayed): a new character
  starts with its mana; a mana skill learned after that starts empty, and only gathering brings it back (decision
  48; there is no rest refill).
- **For later stages:** `CharacterEdit.Pools`/`Pool(kind)` (`PoolState`: kind, name, current, max, school),
  `PoolSpendRefusal`/`SpendFromPool` (activation, stage 3), `RestorePool` (gathering, 2b, up to the max),
  `SetPool`.
- **The GM** sets an amount with `PowerPoolSetter` (GmCharacterCommands: the table's GM only; within 0 and the
  max), from the GM Actions tab's Mana Pools card; **the player** sees them on the Play page's Magic tab (the mock
  pools there are gone). Both use `CharacterPoolsPanel` (a school's color on a swatch and the bar, the name in the
  theme's text color: Dark's indigo is unreadable on a dark theme).
- **The NPC agent's `get_npc`** lists them as `PowerPools` (`AgentPowerPool`: kind, name, current, max).

## Built (stage 2b): gathering mana

Decisions 44, 48 and 65-66. The rule is `ManaGathering` (`GameMechanics/Powers/ManaGathering.cs`).

- **The roll:** the school's mana skill (its AS as `SkillEdit.AbilityScore` gives it), once, when gathering starts,
  against the mana skill's TV (its definition's `DefaultTV`, 6 as `ManaSkills.Create` sets it;
  `GameRules.ManaGatheringTV` when it can't be read) plus the place's lean. A success's RVe is the mana planned, up
  to the room in the pool then (SV 0-1: 1, 2-3: 2, 4-5: 3...). No boost, and it isn't paid as an action: it's never
  done in a fight, where AP matter.
- **The time:** a casting-time concentration of type `ManaGathering` (as a reload or a treatment is), a minute
  (`GameRules.RoundsPerMinute`, 20 rounds) per mana planned; a failure, or a success with nothing planned, spends
  one minute bringing nothing, so trying again costs game time. At the end of each minute 1 mana comes in
  (`RestorePool`) and 1 FAT goes (into the pending pool, as a sustained drain's does; at VIT 5+ FAT comes back a
  point a round, so the price bites only when FAT is low). It stops on its own before the FAT would run out (one
  left), when the pool is full, or when the character can't act (passed out); anything that breaks concentration
  stops it, and what came in stays (the action that broke it logs the broken concentration). A fight starting stops
  it (`ManaGathering.StopForCombat`: the table's start of combat, `TimeAdvancementService.ClearRoundStateAsync`,
  and solo play's), with a line saying how much came in. Starting it ends any other concentration, as an action
  does; a gathering already under way refuses another (a failure can't be re-rolled without spending its minute). Its progress is the effect's description ("Gathering Fire
  Mana: 1/3 (2 minutes left)").
- **Refused** (`ManaGathering.Refusal`) in a fight (the table's `IsInCombat`, or solo play's combat mode), when
  the character can't act, has no such pool or skill, is already gathering, the pool is full, or it has 1 FAT or
  less.
- **The place:** `GameTable.ManaLeans` (school id to a number added to the TV, within `GameRules.MaxManaLean`
  either way), read as `TableEdit.ManaLeans`/`ManaLean(schoolId)` and changed only by the GM's `ManaLeanSetter`
  (the table's GM; 0 clears it), which sets the one field in place (`ITableDal.SetManaLeanAsync`, `json_set`: the
  table's version stays, and a table save keeps it, since `TableEdit` maps over the stored copy). The GM table's
  **Mana here** card (`ManaLeansPanel`, fantasy tables) sets it, publishes a `ManaLeanChanged` table update (Play
  pages read the table again) and logs it. In solo play there is no lean.
- **Where it's started:** `ManaGatheringService.StartAsync(characterId, kind)` (scoped: the character and its
  table loaded, started and saved in one unit of work), from the Play page's Magic tab (`CharacterPoolsPanel` with
  `CanGather`: a Gather button and the TV by each pool, the refusal as its tooltip, the gathering under way below)
  through the owner's `ChangeAndReloadAsync`; the start goes to the table's log.
- **When it ends:** on its own, the time system logs "X finishes gathering Fire Mana: 3 gathered" (or how far it
  got and why it stopped) at the table (`TimeAdvancementService`; GM-only for an NPC players can't see), and solo
  play's clock logs it too.
- **Since stage 12:** the NPC agent gathers with `recover_pool` (`NpcAgentActions.RecoverPoolAsync`: a proposal the GM
  approves, then `ManaGatheringService.StartAsync`; refused in combat, as a player's Gather is, the refusal coming back
  at once).
- **Not yet:** map regions don't lean a school.

## Built (stage 2c): pools on items

Decisions 17, 22 and 70-72. The rules are `ItemPools` (`GameMechanics/Items/ItemPools.cs`).

- **On the template:** `ItemTemplate.Pools`, a list of `ItemPoolDefinition` (kind, a full item's amount, recharge:
  never or over time with an amount every so many seconds); one per kind (`ItemPoolKinds`: fuel, battery,
  charges). The item editor's Basic tab edits the battery and charges rows (`ItemTemplateEdit.GetPools`/`SetPools`,
  a rule from `ItemPools.Refusal`); a light's fuel stays its "Burns for (minutes)" field.
- **On the item:** `CharacterItem.Pools`, keyed by kind (`ItemPoolLevel`: current, and the character's game time it
  was stored at); no level is a full pool. One pool is set in place (`ICharacterItemDal.SetPoolLevelAsync`,
  `json_set` on `$.Pools.kind`).
- **Over-time recharge is worked out when read:** `ItemPools.Current` adds what came back since the level was stored
  (by the character's clock), up to full; nothing in the time system, and time skips need nothing.
- **Fuel is the fuel pool:** `ItemTemplate.BurnSeconds`/`CharacterItem.BurnSeconds` read and write it (no longer
  stored themselves; migration 28 moved them), and `ItemFuel` burns it as before (its lit effect's expiry).
- **The GM** sets any pool with `ItemPoolSetter` (GmCharacterCommands, the table's GM; it replaced `BurnTimeSetter`),
  through `ItemManagementService.SetPoolAsync` (fuel: `SetBurnTimeAsync` as before; others 0 to full, as of the
  character's clock): the GM inventory's item menu lists each pool ("Battery (3 / 5)"). The Play page's Activate
  screen shows an item's battery or charges next to its fuel.
- **Since stage 3d:** an item power spends its battery or charges ([Built (stage 3d)](#built-stage-3d-items-powers)).
- **Since stage 4:** a spent enchantment stays in its socket as an inert gem ([Built (stage 4)](#built-stage-4-sockets)).
- **Since stage 12:** the NPC agent sees item pools: `get_npc` lists them as `ItemPools` (`NpcAgentView`), and
  `get_inventory` lists each item's pools with `PowerCost` {EM} what the item's power-setting effects cost, in words
  (`toggle_effect` and `use_item` pay them, and their refusals reach the agent before the GM sees the proposal).
  Both say how each pool recharges (`Recharge`, in words, and `RechargeSource`), and `get_inventory` adds why a
  toggle or the use would be refused now (`NotNow`, `UseNotNow`).

## Built (stage 2d): outside sources

Decision 23, and Rocky's answers of 2026-12-14 (a staff library with each table's own state; the GM can cut one
character off; item pools can recharge from a source). The rules are `PowerSources` (`GameMechanics/Powers/PowerSources.cs`).

- **The library:** a source (`PowerSource`: id, name, description, the tag of the powers that draw on it) is staff data
  in its own table (`PowerSources`, migration 29; `IPowerSourceDal`), edited as `PowerSourceEdit` on the Game Master's
  **Outside Sources** page (`/gamemaster/sources`) and read as `PowerSourceList`. Its pool kind is `source:<id>`
  (`PowerPools.Source`/`SourceOf`), which a power's cost names to draw on it. A source an item template or a power names
  can't be deleted (`PowerSourceEdit.DeleteRefusalAsync`); deleting one takes how it stands at every table and every
  character's cut-offs with it.
- **How it stands at a table:** `GameTable.Sources` (by source id, `PowerSourceState`), on the table's clock; no entry
  is unlimited and connected. A limit (`Max`) holds an amount shared by everything at the table drawing on it, with an
  optional recharge (an amount every so many seconds) worked out when read (`PowerSources.Current`), as an item pool's
  is. Set in place (`ITableDal.SetPowerSourceStateAsync`, `json_set`; a table save keeps it) by the GM's commands
  (`GamePlay/PowerSourceCommands.cs`, the table's GM only): `PowerSourceStateSetter` (the limit, amount and recharge)
  and `PowerSourceCutOffSetter` (cut off for a time or until restored, or restore). The GM table's **Outside Sources**
  card (`PowerSourcesPanel`, every theme) shows and sets them, publishes `PowerSourceChanges.UpdateType` (Play pages
  reload the character) and logs a cut-off for the table (a limit GM-only). `TableEdit.Source(id)` reads it.
- **Outages:** a cut-off is a `SourceOutage` (from, until; until null: until restored), kept after it ends (the newest
  `PowerSources.OutagesKept`, 20) so an item recharging from the source leaves the time out
  (`PowerSources.ConnectedSeconds`).
- **One character cut off** (a priest out of favor): `Character.SourceOutages`, on the character's clock, saved with
  it (`CharacterEdit.CutOffFromSource`/`RestoreSource`), set by the GM's `CharacterSourceCutOffSetter` from the
  character modal's Outside Sources card (`CharacterSourcesPanel`; logged GM-only). A fetched `CharacterEdit` also
  carries how its table's sources stood when it was loaded (`TableSource(id)`, not saved; moved onto the character's
  clock, which can lag the table's, by `PowerSources.Shifted`), so `IsCutOffFrom`,
  `SourceOutagesFor` and `SourceSpendRefusal` read both.
- **Items recharging from a source:** an over-time item pool can name a source (`ItemPoolDefinition.RechargeSource`,
  the item editor's "from" select); it recharges only over the time no outage covers, the table's or the character's
  (`ItemPools.Current` with the outages, `ItemPools.Of` reading them from the character).
- **For stage 3:** `PowerSources.SpendRefusal`/`Spend` (cut off, or a limited source with too little; `Spend` gives the
  state to store, in the activation's unit of work) and `CharacterEdit.SourceSpendRefusal`.
- **Since stage 12:** the NPC agent's `get_npc` shows the sources it can draw on (`Sources`: the ones its powers'
  costs, its items' powers' costs and its items' recharge name, with the library name, the limit left, whether it's
  cut off for it, how the table's state recharges it (`Recharge`) and what of the NPC's draws on it (`DrawnBy`).
- **Recharging from a limited source draws it down** (2026-12-20, Rocky: "implement recharging an item so limited
  power sources are drawn down"): an over-time item pool that names a source the table limits takes what it gains from
  the source's amount. The rules are `ItemSourceRecharge` (`GameMechanics/Items/ItemSourceRecharge.cs`): `Owed` (what a
  pool gained since its stored level, with the recharge period under way kept, `PowerSources.ConnectedFrom`) and
  `Settle` (everything at the table, against each source's amount). The time system settles it each time the table's
  clock moves, after the characters are processed and saved, in the same unit of work
  (`TimeAdvancementService.DrawSourceRechargeAsync`, rounds and time skips): the item levels are stored
  (`SetPoolLevelAsync`) and each source drawn from is stored with its new amount (`PowerSources.WithAmount`, which
  keeps the source's own recharge period under way). `TableTimeService` hands back the table as it stands after the
  draw (`TimeAdvancementResult.SourcesChanged`). A source that runs too low logs one GM-only line ("City grid ran too
  low to recharge everything drawing on it: Kai's Cyber arm (battery 4 of 6)."); a failure working the draw out is
  logged GM-only and doesn't stop the advance (owed again next time); a failure storing it rolls the advance back
  with its own error, as a character's failed save does. **One clock frame:** a character carries how far its clock is
  from its table's (`CharacterEdit.TableClockOffset`, set when loaded, with the table's states shifted by it); when its
  clock is brought up to the table's (the time system's `SyncGameTime`, an activation's catch-up) the states move with
  it (`AlignTableSources`), so the settle and every pool read (`ItemPowers.ItemPoolNow`) see the same outages and limit
  time, and an item power settled partway through a time skip (a trigger) reads the source at its character's moment
  (clock less the offset), not at the skip's end. Nothing is loaded at a table with no limited
  source; an unlimited source still gives for nothing. `ItemActivationService` settles an item's pools the same way
  before an item power reads or pays them (a use, a switch-on, a trigger, a full-round switch-on completing): in memory
  for a check (`RefusalAsync` stores nothing), stored with the change, so an item power never spends recharge the
  source didn't give. **Free, never drawn:** what a pool gained before the GM last set the source's limit and amount
  (`PowerSourceState.LimitedSinceSeconds`, set by `PowerSources.WithLimit`). Defaults (mine, for Rocky to confirm):
  - **(default)** The GM's amount stands: setting a limited source's limit or amount makes whatever items gained before
    it free (not drawn from the old amount or the new one), so the source holds exactly what the GM set. Changing only
    its rate keeps what items owe it.
  - **(default)** When a source can't give everything owed, first come first served: characters in id order, then
    their items in id order (no sharing out in proportion).
  - **(default)** A pool given less than it was owed loses the recharge periods it waited on an empty source: they
    don't come back later when the source refills (a battery on a dead grid simply didn't charge); the period under
    way carries on.
  - **(default)** The source isn't refused because it is cut off now: the time it was cut off, at the table or for the
    character, is already left out of what the pool is owed, so what it gained before the cut-off is still drawn.
  - **(default)** The draw comes out of the source's amount as it stands when the clock stops (not replayed over the
    span): over a long skip, a source that refills on its own can give more than it held at the start.
  - **(default)** Fuel never draws (a light's burn time isn't given a source in the item editor), and a pool an item
    power is draining doesn't recharge, so it draws nothing.
  - **(default)** A pool owes what it gained since the source was limited, whatever its character's clock was doing: a
    character seated with a clock behind the table's draws what its items gained catching up from the table's source
    (one rule, no per-character "seated since" to keep).
  - **(default)** A source limited before `LimitedSinceSeconds` was kept is limited from the first time items' recharge is
    settled against it (`ItemSourceRecharge.Settle` stores it, `PowerSources.WithLimitedSince`), so no backlog is drawn
    from it on the first advance after deploying.
  - **(default)** The GM setting the table's clock back before a source was limited: nothing is owed to it until the
    clock passes that time again (its items recharge for nothing meanwhile).
  - **(default)** A recharge period that straddles `LimitedSinceSeconds` (began before the limit, ends after it) is owed
    in full: whole periods only, no proration.
  - **(default)** An item power used or switched on between advances settles only its own item, so it is served first:
    other items owed from the same source get what it left at the next advance.
  - The table is re-read for the GM's view after an advance or a combat start that drew on a source (an end-of-advance
    draw, an item power that switched itself on or completed); switching an item power off settles nothing.
  (A cut-off pausing effects already running from it: built in stage 11.)

## Built (stage 3a): casting a power

Decisions 3-5, 8, 9, 31, 50, 73 and 75. The rules are `PowerCasting` (`GameMechanics/Powers/PowerCasting.cs`: what can
be cast, `Refusal`, `MapRefusal`, `PoolSpends`, `GenericCost`, `FailPenaltyRounds`, `SustainDrain`), rolled and landed
by `PowerCastResolver` and run by `PowerCastingService` (scoped: the caster, its table and the sources' table state in
one unit of work; `GameMechanics/Powers/PowerCastingService.cs`).

- **What can be cast:** a skill whose definition has power settings (`Skill.Power`) that the caster has at level 1 or
  more, delivered to the caster or to someone else (`PowerDeliveryKind.Self`/`Other`), with no check or a fixed-TV check.
  An attack, an area or a place (stages 5-7) and a check against an unwilling target (stage 5, decision 75) are refused
  for now.
- **The target:** the caster, or another character at the caster's table (a willing one). With a battle map up the
  target must be seen with a line of sight and within the power's range value (range 0, touch: within reach, as a
  medical action); `MapQueries` gives the facts. With no map the GM judges.
- **Paying** (all spent whatever the roll, decision 3): the action (1 AP + 1 FAT or 2 AP, ending concentration and
  parry mode, as any action) and its boost; each named pool's cost from the caster's pool (a school's mana,
  `SpendFromPool`) or an outside source (`source:<id>`: `PowerSources.Spend` on the table's state, the character's and
  the table's cut-offs refused); each generic point (decision 31) with another school's mana, 2 AP, or 1 AP + 1 FAT, as
  the caster chooses (`GenericPayment`; AP and FAT paid as a cost that isn't an action).
- **The roll:** a fixed-TV check rolls the skill's AS + boost + the multiple-action penalty + 4dF+ against the
  power's TV; no check just works (SV 0).
- **A success:** the power's effect template goes on the target (an `EffectRecord`, its source the caster, timed from
  the target's clock); healing at once by SV puts the healing table's amount for the SV into the target's pending FAT
  and VIT healing now (`HealingTable.ApplyPending`, the treatment's rule without its wound improvement), and healing like
  medical treatment starts the caster's treatment concentration (as `CombatService.Treat`), its rounds the skill's
  post-use rounds (at least 1). A sustained power (`PowerLastingKind.Sustained`) starts the caster's sustained
  concentration linked to the effect it put on, draining its tier each round (decision 9: minor 1 FAT, moderate 2 FAT,
  major 1 FAT + 1 VIT, epic 2 FAT + 2 VIT); breaking it removes the effect.
- **Who can be a target:** the caster, or another character at its table who is alive and (for a player) one the
  players see; an effect that harms (a wound, condition, poison, disease or debuff) goes only on the caster until
  stage 5 brings unwilling targets. A cast that takes a full round reads the map again when it completes, and lands on
  no one dead, out of reach or out of sight then.
- **A failure:** the fail penalty (decision 50, POWER_PRICING.md): -1 AS for F rounds, F = 2 per point from a named
  pool (a school's mana, mana of any one school or a source) + 1 per generic point + 2 for an X the power carries,
  the concentration interruption's debuff.
- **Casting time:** a power whose skill takes a full round or longer (`Skill.Takes`) is paid when it starts and is a
  full-round action (`FullRoundActionKind.Cast`); it rolls and lands when that completes (`FullRoundActionCompleter`,
  with the characters the time system has loaded, so a target at the table is changed in the same save).
- **Another player's character:** a willing target the caster's player can't change is changed after the cast is
  saved, in its own unit of work, as a server-made principal that may read and change that one character only
  (`ThreaPrincipal.ForCharacter`, checked by `AccessChecks`): the service has checked the caster is the caller's, the
  target is at the caster's table and the map allows it. A target the caller may change (its own character, any for the
  GM) is changed in the cast's unit of work. If the landing fails, the cast stays paid and its line asks the GM to apply
  it by hand.
- **Healing at once** uses `HealingTable` (the healing table at the SV into the pending FAT and VIT healing), which the
  time system's completed medical treatment uses too.
- **Where:** the Play page's Magic tab lists the caster's powers with their cost, roll, reach and how long they take
  (one not castable yet says why), and a cast screen picks the target (the caster or another character at the table),
  the action's cost, the boost and how generic points are paid; the cast and its outcome go to the table's log, the
  target's page reloads, and a limited source's card follows its amount. The map's refusal comes from the server (the
  screen doesn't read the map live yet).
- **Since stage 12:** the NPC agent casts through this path (`NpcAgentActions.ActivatePowerAsync`: a proposal the GM
  approves, then `PowerCastingService.CastAsync`, the same `CastRequest` the Magic tab builds; the refusals checked
  before anything is queued).
- **Not yet:** the action options (3c), items on this path (3d).

## Built (stage 3b): powering and Drive

Decisions 6, 32, 40, 53, 54, 67-69 and 74, and Rocky 2026-12-14 (what power buys before attacks; one step on the cast
screen). The rules are `PowerDrive` and `PowerPaying` (`GameMechanics/Powers/PowerDrive.cs`) and `PowerCasting`'s
`BuysNow`, `PumpBuysNow`, `PoweringRefusal` and `RangeWith`; `PowerCastResolver.PayPower` pays and `LandAsync` applies it.

- **The settings:** a power's cost can have a variable X (`PowerSettings.VariableCost`, the skill editor's "Variable
  X"); straight FAT can be pumped after a success (`PowerPump.Fatigue`, as before). What a point of power buys is
  `PowerPump.Buys` for both: damage (+1, ½ for an area, decision 54), duration (+1 of its effect's unit), range (+1 range
  value, X only: the cast must reach before it is rolled) and healing (+1 FAT and VIT; `PowerPumpBuys.Healing`, new).
- **What it buys now** (Rocky 2026-12-14): healing for a power that heals at once, duration for an effect that isn't
  sustained, range for a power cast on someone else; damage waits for attacks (stage 5), so X or a pump that would buy
  only damage is refused for now. A point buys each of these the power has.
- **Paying power** (decisions 40, 53, 67, 69): one for one, from any school's mana pool or FAT, never AP; FAT goes into
  the pending FAT damage pool, capped at the FAT left (current FAT less the FAT damage pending). What can't be paid
  isn't: the power is what was paid, and the message says "X 2 of 5 (FAT ran short)". X is paid after the action
  (before the roll, spent whatever it rolls); the pump only on a success, before the effect lands.
- **Drive** (decisions 67, 68, 74): when FAT left runs short of X or the pump, the caster Drives the VIT they chose
  (N), at most the number of Drives they allowed for the cast. Each Drive costs 1 AP (a cost that isn't an action) and
  rolls the Drive skill (a standard skill, WIL/END) against TV 8, +1 for each Drive before it in the same cast. N VIT
  goes into pending VIT damage whatever the roll, N + SV FAT (never below 0) is added to current FAT at once (up to full
  FAT; past it, it takes FAT damage pending off, so the FAT left goes up by all of it), and N gives torso wounds per the damage table (`DamageTables.WoundsForVitality`: 4 VIT 1, 10 2, 15 3, 20 4, +2 per 10). No
  one can Drive at FAT 0 or without AP. A Drive's wounds land before the cast is rolled.
- **Range from X:** with a battle map up, the map's range check uses the power's range + X; if X then falls short (FAT
  ran out), and the target is out of reach of what was paid, everything stays spent and the cast falls short, unrolled.
- **Casting time:** a cast that takes a full round pays X (and its Drives) when it starts, after the action and
  before the round's other AP is held (recorded on the running action); its pump is paid when it completes, with the
  Drives left, which may use the AP the casting held (it's done).
- **Duration** is added only to a timed effect: one that lasts until removed stays so.
- **Where:** the Magic tab's cast screen asks for X and its pool, the pump and its pool, the VIT a Drive turns and the
  most Drives, in one step (Rocky 2026-12-14); the server rolls and pumps only on a success. A step-by-step pump (decide
  after seeing the roll) could come later.
- **Not yet:** power buying damage (stage 5), the healing-like-treatment power's pump, a standalone Drive outside a cast.

## Built (stage 3c): action options

Decisions 36, 37 and 39 and "Action options" / "Suppression" above. The rules are `PowerOptions` and
`PowerRequirementNames` (`GameMechanics/Powers/PowerOptions.cs`); `PowerCastingService` applies them.

- **Options, +1 TV each** (`PowerOptions.ExtraTV`): skip the power's gestures, vocals or components (only what the power
  has counts), and come down the time ladder a step at a time (`CastRequest.FasterSteps`: n rounds → n-1 ... → a full
  round → one action; at most the power's rounds). The roll is against the power's TV plus them; a cast that still takes
  rounds carries the extra TV to when it completes (`CastPayload.ExtraTV`). A power with no roll takes no options.
- **Components** (`PowerRequirements.Components`) are used up when cast, whatever the roll, from the caster's items not
  in use (`ItemManagementService.UpdateItemAsync`, one from a stack at a time; never an item holding others); without enough to hand the cast is
  refused unless they're skipped. Skipped, none are used.
- **Blocked requirements:** an effect can take requirements away from its character (`EffectState.BlocksRequirements`:
  gestures, vocals, components; the effect form's "Blocks casting's" boxes, so a Gagged or Bound condition is a template
  the GM makes). A power whose blocked requirement isn't skipped is refused with the effect's name and the skip to take.
- **A subtle cast** (decision 39): the caster skipped the power's gestures and vocals (a power with neither to begin with
  isn't made subtle by that: what else gives it away is the GM's call). The cast's line and any concentration note are
  the GM's only; players get "Something takes hold of Bo: ..." when something landed, since the effect may still be
  seen (`PowerCastOutcome.Subtle`, `PlayersMessage`; on a self-cast that names the caster as the one it landed on, not
  as its caster); the effect's source reads "unknown"; a cast that takes rounds shows as "Concentrating" on the round timeline,
  and when it completes its line is the GM's and players get the same "Something takes hold" line (`CastPayload.SeenLine`).
- **No roll:** a power with no roll may skip what's blocked at no cost (there's no TV to raise), but can't be cast faster.
- **Where:** the Magic tab's cast screen shows the options a power has, any blocked one marked with its effect, the TV
  with them, and whether the cast is subtle.
- **Since stage 12:** the NPC agent casts with the same options: `activate_power` (and `counter_power` for instants)
  takes `skipGestures`, `skipVocals` and `skipComponents`, and a subtle cast's line and concentration note are the GM's,
  as here. (Instants as reactions: built in stage 5e. Suppression by tag: built in stage 11.)

## Built (stage 3d): items' powers

Decisions 17, 18, 22 and 77. The rules are `ItemPowers` (`GameMechanics/Items/ItemPowers.cs`); every power's named pools are
paid the one way, `PowerPoolPayment` (`GameMechanics/Powers/PowerPoolPayment.cs`, which the cast uses too).

- **The settings:** an item effect's `ItemEffectDefinition.Power` (the one `PowerSettings`; null: the effect plays as it always
  has). An item power uses its pool costs, `Lasting.DrainPool`/`DrainAmount`/`DrainSeconds` and `Triggers`/`LowHealthAt`
  (new, on `PowerSettings`); it has no roll, X, pump or generic points (`ItemPowers.SettingsRefusal`, `ItemEffectEdit`'s rule).
  The item effect dialog's **Power** box (`ItemPowerFields`) edits them for a switchable effect or an On Use one.
- **Pools:** a cost names the item's own pool as `item:battery` / `item:charges` (`PowerPools.Item`, `ItemPoolOf`; only an
  item's power can: a skill's power naming one is refused), a school's mana (the wearer's) or an outside source.
  `PowerPoolPayment.PlanAsync` loads the sources, the plan's `Refusal` says why it can't be paid, `PayAsync` pays: the
  character's pool in memory, a limited source's table state and the item's pool in place (`SetPoolLevelAsync`).
- **When it's paid:** switching on (`ItemActivationService`'s Activate) pays the costs with its AP; a switch-on that takes a
  round or more pays when it starts, as a cast does. Using an item pays each On Use effect's costs with the action (a wand's
  charge). Switching off costs nothing. Too little in a pool refuses it (an empty item stays as it is: the GM, or an over-time
  recharge, fills it).
- **Drain while on:** a switched-on effect with a drain records it in its state (`ItemPowers.Drain`, key `ItemDrain`: the
  pool's level when it came on, after its cost) and expires when the pool can't pay the next amount (`Lasts`; its own expiry,
  so the time system and time skips need nothing, as a light's fuel). An amount goes each whole period (`DrainLevel`); while
  on, the pool reads as the drain has left (`ItemPoolNow`, `ItemPools.Of`). Switched off, run dry, unequipped or removed, the
  character's save writes back what's left (`ItemPowers.Ended`, `ItemManagementService.WriteBackDrainsAsync`). A switch-on
  with too little to drain once is refused, and so is a second drain on a pool already draining. A payment from a draining
  pool, or the GM setting it, comes off the drain (`ItemPowers.Rebase`: it goes on from the new level, now), and a drain
  that ended in memory but isn't saved yet is what the pool reads, so nothing refills it in between. A drained light keeps
  its fuel's own end (`Drain.OwnExpiry`, `ItemFuel.FuelRunsOut`). Over-time recharge doesn't run while it drains.
- **Triggers:** `CharacterEdit.EndOfRound` records the round's health (`LastRoundHealth`, not saved: FAT and VIT before and
  after the pools applied, and whether damage landed: damage someone or something else did, not what the character did to
  themselves, power paid in FAT, a Drive's VIT or gathering, kept apart as `PendingSelfDamage`); `ItemPowers.Due` gives the equipped items' switchable powers it sets off
  (hurt: damage landed; low health: FAT or VIT fell to `LowHealthAt` or below from above it; combat starting), not ones
  already on, not for the dead. `ItemActivationService.TriggerAsync` switches one on: free (no AP, not an action, even passed
  out), paying its pool costs; one that can't pay logs why and stays off. The time system fires them after each round
  (`TimeAdvancementService`), a time skip stops after a round that sets one off (`TimeAdvance.StoppedForTrigger`), and combat
  starting fires its own (`ClearRoundStateAsync(combatStarting)`); solo play does the same (`Play.LocalTime`). Each is logged
  at the table (GM-only for an NPC players can't see; one that can't fire is logged once per batch). It stays on until
  switched off or out of power. The warning before a time skip (`TimeSkipPreview`) doesn't play triggers out, and in solo
  play a trigger's pool is spent when it fires, before the character is saved.
- **Since stage 12:** the NPC agent sees an item's pools and what its powers cost (`get_npc`'s `ItemPools`,
  `get_inventory`'s `Pools` and `PowerCost`); the item's powers play through the agent's `toggle_effect` and `use_item`
  as they do for a player. (An item power rolled with the wielder's skill: built in stage 5e. Suppression by tag: built
  in stage 11.)

## Built (stage 4): sockets

Decisions 21, 22 and 79. The rules are `ItemSockets` (`GameMechanics/Items/ItemSockets.cs`).

- **The settings:** an item template's `Sockets` (`ItemSocketDefinition`: a count, the kinds it takes, `Permanent`) and the
  kind a socketable item goes in, `SocketKind` (`SocketKinds`: chip, gem, rune, mod; a name, not a closed list; a skill chip
  is a chip without saying so, `ItemSockets.KindOf`). The item editor's Basic tab edits both (`ItemTemplateEdit.GetSockets`/
  `SetSockets`, `SocketKind`; `ItemSockets.SettingsRefusal`: a kind goes in permanent or removable sockets, not both). The
  Skillwire's chip slots are its chip sockets: migration 30 moved `MaxChipSlots` there, and `ItemTemplate.MaxChipSlots` now
  reads and writes the chip-only group.
- **What fits:** `ItemSockets.Refusal` (the kind taken, one item not a stack, and `AllFit`: everything socketed plus the new
  one, each in a group taking its kind, the most specific group first). A socketed item is stored inside its host
  (`CharacterItem.ContainerItemId`); an item with sockets isn't a bag (`ContainerRules.HoldsItems`).
- **Socketing and taking out:** `EquipmentService` (`EquipmentChangeKind.Socket`/`Unsocket`, `SocketAsync`/`UnsocketAsync`; it
  replaced LoadChip/UnloadChip): free out of combat, an action in combat (`ActionRefusal`); a host may be equipped or not
  (a chip still needs its implant installed). `ItemManagementService.MoveToContainerAsync` checks the fit. The NPC agent's
  `equip` sockets a chip or a gem, `unequip` takes it out. The Play inventory: a Skillwire's slot as before, "Set in..." for
  anything socketable, "Sockets" on a host (the `SocketsPanel`, with "Take Out").
- **Permanent:** `ItemSockets.IsPermanent`/`RemovalRefusal`: what's in a permanent socket can't be taken out, moved, dropped
  or given away on its own (EquipmentService, MoveToContainerAsync, RemoveItemFromInventoryAsync, TransferItemAsync).
- **With the host:** dropping a host drops what's socketed in it, and giving it away gives that too, still socketed
  (`ItemManagementService.SocketedIn`); a curse on anything socketed (kept, or kept on while in use) holds the host too
  (`LetGoBlock`, `SocketedUnequipBlock`). A character copied from another (a spawned NPC) gets its socketed items' effects
  as the original has them (`CharacterItemCopier`).
- **Through the host:** an item is **in use** when it's equipped or socketed in a host in use, to any depth
  (`ItemSockets.InUse`, `IsInUse`). A fetched `CharacterEdit`'s equipped items are the ones in use, so bonuses, granted
  skills (`SetChipItems`: anything socketed with a granted skill), item powers' triggers and switchable effects work
  through the host (`ItemActivationService` accepts a socketed item in use). Its while-equipped effects start and end with
  its host (equip, unequip, a swap, socketing into or out of a host in use: `ItemManagementService`), and a cursed socketed
  item keeps its host on. Attacks are built from `CharacterInventory.InUse` (and `AttackOptions.ForCharacterAsync` reads the
  same): a socketed item's on-hit effects and bonus damage go with its host (`AttackEffectService.CarriedGrants` with
  `ItemSockets.Wielded`; `CarriedOnHitGrant.FromSocket`, so the defender's side doesn't look for them on the weapon's
  template), a gem in a sword only with attacks made with that sword.
- **Inert:** a socketed item whose charges are spent is inert (`ItemSockets.IsInert`, shown in the sockets panel): it stays,
  its charge-costing powers are refused until the GM (or an over-time recharge) fills it.
- **GM inventory:** the GM's own inventory screen has the sockets panel, the Play page's `SocketsPanel`
  reused with the GM's own controls in it (`SocketsPanel.GmContent` and its own help text): a card like the
  open-container card (opening one closes the other). **(default)** Where it opens: a gem button (`bi-cpu`
  for a chip-only host) on an equipped slot row whose item has sockets, a "Sockets" entry in an inventory
  tile's menu, and the same button on a row of the open-container card for a host inside a bag. "Set in a
  socket..." lists what fits the host now and isn't in it (`InventoryView.SocketablesFor`, the inverse of
  `SocketHostsFor`; set for good in another host and magazine-loaded items are out), and "Take Out" takes
  the selected socketed item out into the inventory; both go through the item service's move like the
  screen's other item changes. **(default)** The GM's changes are free: no action cost, no combat check,
  not through `EquipmentService`. **(default)** The GM does not bypass the gem move: setting or taking out
  an enchanted item shows the service's refusal in the feedback alert (its move is the extended action,
  stage 9: "Move gem"); `BeginGemMoveAsync` is not called. Per socketed item: its pools ("Set charges"
  recharges an inert gem), burn time, "Remove enchantment" and "Remove". **(default)** "Remove" is disabled
  for an item set for good - it goes only with its host - and `ItemManagementService.RemoveItemFromInventoryAsync`
  refuses it anyway. **(default)** The inventory grid tile and the equipped slot row show a small count of
  what's socketed ("◆ 2/3", only when something is) so the GM sees there's something in it.

## Built (stage 5a): power attacks

Decisions 5, 7, 54, 55 and 61. Stage 5 is five PRs: **5a attacks (built)**, **5b resistance (built)**, **5c the targets'
answer (built, decision 76)**, **5d the RV scales (built)**, **5e reactions (an instant as a defense, a counter) and item powers
that roll with the wielder's skill (built)**.

- **What is an attack:** `PowerCasting.IsAttack`: an Attack delivery, or a power cast on someone else whose check is
  against the target's defense. Its check's TV is the **casting TV** (decision 55; the skill editor shows "Casting TV" for a
  check against a target, and the rule checks it for every rolled check). `NotYet` refuses an attack with no roll,
  healing, sustaining, or neither damage, an effect nor a reading (5d) (a resistance check came with
  5b); damage is refused on anything that isn't an attack (its target would have no defense). `AttackRefusal`: an attack
  needs a target that isn't its caster and can't be subtle (its target sees it coming); its casting time is no limit (a
  full round or longer is cast as any full-round cast is, stage 10c).
- **Base damage:** `PowerOutcome.BaseDamage` (decision 61, free like a weapon's; the skill editor's "Base damage" beside
  SV damage). Power poured in buys damage at +1 a point (decision 54; `BuysNow` now includes damage for an attack with SV
  damage, and range for an attack's reach); `PowerCasting.DamageBonus` is the base plus that.
- **The cast:** `PowerCastingService` casts it as any power (paid whatever the roll, decision 3; a failure's penalty), but
  a success doesn't land: its total is the AV (`CastRoll.Total`), and once the caster is saved `ExchangePayments.
  StartPowerAttackAsync` starts the targeted exchange (`TargetingActionType.PowerAttack`, the cast on
  `TargetingAttackerData.PowerAttack`: `PowerAttackData`, AV, roll text, damage bonus, effect, duration points, reach) with
  the attacker's side **confirmed at once and paid** (nothing to refund: a called-off attack leaves the cast spent). Its side
  can't be locked in, unlocked or replaced (`PowerAttackFixedMessage`; the manager ignores a page's stale update), and the
  attacker's targeting modal shows the cast instead of the attack panel, with no Cancel. `PowerCastOutcome.InteractionId`
  names the exchange; the attacker's Play page opens it from the targeting request, as for any attack it started.
- **The defense and the hit:** the target defends as against a melee attack (`TargetingResolver.ResolvePowerAttack`:
  passive, dodge or a shield block, the light's modifier; a power can't be parried, `DefenseOptions` never offered it).
  SV = AV - TV; a hit with SV damage goes through shield and armor (`MultiDamageResolver`) with the damage bonus as the
  weapon SV modifier of the power's type; the power's effect goes on the target when the hit is applied
  (`CombatService.ApplyHitAsync`, from its template through `PowerEffects.Create`, the same one way a cast on a willing
  target puts it on). A passive defender concentrating checks it against the AV, as against any attack. The attacker's
  aftermath doesn't break concentration again (casting did). An undefended attack resolves against passive at the round's
  end (`EndOfRoundAsync`), as any attack.
- **The map:** the cast is refused by the map as any cast (`PowerCasting.MapRefusal`); the attack carries the facts, and at
  resolution the exchange is called off when the target is out of the power's reach now (`MapResolution`), out of sight or
  behind a wall, as any attack.
- **Since stage 12:** the NPC agent casts power attacks (`activate_power`): the exchange is waited for, as an `attack`'s
  is, and the target answers it as any target's does.
- **Not yet:** cover against a power at range, map effects for a cast (a later polish); a sustained attack (a full-round one is cast as any full-round cast is, stage 10c).

## Built (stage 5b): resistance

Decision 55 (the casting TV, then the target's saving throw) and rule (b) as Rocky accepted it 2026-12-15: resistance works
like a defense, SV = the cast's total - the target's resistance roll.

- **What is resisted:** a power cast on someone else (or an Attack delivery) whose check is against the target's resistance
  is an attack (`PowerCasting.IsAttack`) and **resisted** (`PowerCasting.IsResisted`): cast against its casting TV, paid
  whatever the roll, and a success starts the targeted exchange as any power attack (5a). `NotYet` refuses one that doesn't
  say what it is resisted with, and a resistance check on a power that only reaches its caster.
- **What it is resisted with:** `PowerCheck.ResistWith`, an attribute code (`WIL`) or a skill by name or id.
  `PowerResistance.AbilityScore`: an attribute as an attribute check has it (`ActionAbilityScore.ForAttribute`, attribute - 5
  with effects), a skill as `SkillLookup.Resolve` has it (level 0 when unlearned). A cast resisted with anything that is
  neither an attribute nor a defined skill is refused (`PowerResistance.IsKnown`), so a typo never resists at AS 0.
  The cast carries it (`PowerAttackData.ResistWith`) with its effect's name (`EffectName`), so the target is told what the
  power puts on them.
- **The target's side:** not a defense: a free roll that isn't an action. Whatever defense is chosen or built,
  `ExchangePayments.LockInDefenseAsync` locks in a passive one with nothing paid and no boost, and sets
  `TargetingDefenderData.ResistAS`/`ResistName` from the target as stored (the server's reading, whatever the caller sent).
  An unanswered resisted power resolves at the round's end as any attack (`EndOfRoundAsync` goes through the same lock-in).
  The defender's targeting panel shows "resisted, not dodged" and a Resist button instead of the defense choices; the
  attacker's cast card says what it is resisted with and what it puts on the target. The NPC agent's pending attacks carry
  `ResistWith`; its `defend` resists (free; offered only passive), whatever defense it names.
- **Resolution:** `TargetingResolver.ResolvePowerAttack` rolls the resistance: TV = ResistAS + 4dF+ (no dodge, no shield
  block, no light, none of the map's defense changes at resolution: it isn't dodged), SV = AV - TV, "Resists with WIL: 5 + 2 (roll) = TV 7" in the breakdown; a miss reads
  "is resisted". A dead target doesn't resist. A hit's damage goes through armor by type, as any (armor always absorbs, and
  only armor that absorbs that type does), and its effect goes on as for any power attack. A concentrating target checks
  its concentration as against any attack.
- **Not yet:** boosting the resistance roll (it isn't an action; a boost would be a cost that isn't one).

## Built (stage 5c): the targets' answer

Decision 76 and Rocky 2026-12-15: every target of a power is told what it puts on them and answers. There is **no free
decline**: not wanting it is resisting it, which works as if the power were an attack.

- **What waits:** a successful cast on someone else that isn't an attack (`PowerOffers.Holds`: it has an effect, or heals
  at once by SV) becomes a `PowerOffer` in `PowerOfferTracker` (a singleton, in memory: an app restart loses them) instead
  of landing; the cast is paid and rolled as before (`PowerCastOutcome.OfferId`; the message says it waits). A full-round
  cast completing in the time system makes its offer the same way. Healing like treatment (the caster's concentration)
  isn't asked, as medical treatment isn't; a cast on oneself and an attack (the defend/resist screen is its answer) never
  wait. A sustained power's concentration starts at the cast, as before.
- **Who answers:** `PowerOfferService` (scoped). The target's player (their Play page's `PowerOfferModal`, over everything
  until answered), the table's NPC agent its NPCs' (Rocky 2026-12-15: `wait_for_npc_turn` reports a `PowerOffer` need,
  answered with `answer_power_offer`; a dead or passed-out NPC's are left to the GM), and the table's GM anyone's (the GM table's `PowerOffersPanel`). The dialog says who cast it ("Someone" for a subtle cast, decision 39), what accepting it does
  (the effect, the healing) and what resisting rolls; a hidden NPC caster isn't named to the target's player either.
  An offer whose target or caster has left the table lapses, and so does a sustained power's whose concentration has
  ended before the answer (nothing lands: an effect linked to it would never end). A full-round cast's offer is made once
  the time system's save commits.
- **Accept:** it lands on the target as stored, as the answer's caller (who may change the target), as a cast on a willing
  target always did: the effect timed from the cast, healing by the cast's SV; a dead target gets nothing.
- **Resist:** `PowerOfferService.ResistedAttack` turns it into a resisted power attack (stage 5b): AV the cast's total,
  resisted with the power's own `ResistWith` or `WIL` (`DefaultResistWith`), its side confirmed for the caster
  (`ThreaPrincipal.ForCharacter`: it was cast already). A hit lands what accepting would have (`PowerAttackData.SustainId`
  links a sustained effect, `Healing` heals; its reach is the one bought with X); a miss, or a sustained power with no
  effect, ends the concentration (`ApplyAttackerAftermath`), and so does the exchange being called off
  (`ExchangePayments`, as the caster only); a hit whose effect couldn't go on tells the GM to end it. A resist that
  can't be started is answered all the same (a GM line; the sustain ends). The concentration ending while the resisted
  exchange is open isn't checked again: what lands then is linked to an ended concentration (the GM removes it).
- **Logged:** every answer at the table (a subtle cast's player line names no caster; a hidden NPC's GM-only).
- **Not yet:** answering before a full round's cast completes.

## Built (stage 5d): the RV scales

Decisions 7, 42, 45 and 61; Rocky's "RV values" chart (Charts.xlsx, checked 2026-12-15: `Reference/ResultValues.cs`
matches it row for row). A power names the RV scale its outcome reads, and the app reads it from the cast's SV (or, for
an attack, the hit's SV).

- **The setting:** `PowerOutcome.Scale` (`PowerScale`: None, RVr, RVs, RVa, RVe, RVx), set in the skill editor's power
  section in place of the unused `ResultTable` (the skill check tables, `ResultTableType`; never read on the casting path,
  so it goes from the editor and `PowerSettingsEdit`; stored values are ignored). `PowerScales.Read(scale, sv)` gives the
  value and its RVr word ("RVe 3, Good") from `ResultValues`.
- **Damage (RVs):** an attack whose scale is RVs deals damage SV = RVs + its base damage + power poured in (decision 61,
  his "damage RVs + 3"), through armor as now; with no scale it stays the hit's SV + base (5a, like a weapon).
- **Duration (RVe, RVx):** a timed effect lasts its template's duration times the scale value ("1 min per RVe": a template
  of 1 minute, times RVe; at least 1), then power poured in for duration adds as now. A sustained effect isn't timed.
- **Healing at once (RVe):** heals RVe (plus power poured in) instead of the healing table; with no scale, the healing
  table as now.
- **Anything else** (RVr, RVa, or a size the app can't apply, such as "2^RVe cubic cm of fire"): the cast's line, and the
  target's answer and the hit's line, give the value ("Sense magic: RVr Good"), for the GM to apply.
- **A bad failure** (decision 42): a failed cast also gets the chart's AV penalty for some rounds from the power's scale
  (`PowerScales.FailurePenalty`; RVs when it names none, none for RVr, which has no failure column; a row of the chart
  covers the blank row after it, as `ResultValues` reads it): RVs/RVa -1 AV
  for a round at RV -3 and -4, -2 AV for a round at -5 and -6, -2 AV for 2 rounds at -7 and -8, -3 AV for 3 rounds at -9
  and worse (the Physicality check's own table, `CombatResultTables.GetPhysicalityBonus`); RVe/RVx -1 AV for a round at
  -4 and -5, -2 AV for a round at -6 and -7, -2 AV for 2 rounds at -8 and -9, -3 AV for 3 rounds at -10. It goes on the
  caster as a "<power> backlash" debuff (`DebuffBehavior.ApplyAttackPenalty`, which the Physicality check's penalty now
  uses too, timed from the character's clock: before 5d that penalty was timed from game time 0, so it expired at once),
  beside the power's own fail penalty (decision 50).
- **Attacks with a scale and no damage** cast (the 5a refusal goes): a hit puts the effect on and reports the value.
- **Which SV:** a cast reads its own SV; an attack the hit's; a resisted offer (5c) the cast's, as accepting would have
  given (`PowerAttackData.ScaleSV`; its healing was already by the cast's SV). A sustained effect isn't timed, so its RVe
  or RVx is reported. A reported reading is kept off a subtle cast's players' line (`CastLanding.Reading`), and a hit's is
  its own GM line ("... (GM: apply it)", `HitOutcome.ScaleReading`), not an applied effect.
- **Where:** `PowerScales` (`Read`, `DamageSV`, `DurationTimes`, `HealsByScale`, `Reported`, `FailurePenalty`);
  `PowerCasting.HealingAtOnce` (a cast, an offer's healing); `PowerEffects.Create`'s duration times; the attack carries
  `PowerAttackData.Scale`/`ScaleReported`, `TargetingResolver.ResolvePowerAttack` reads RVs damage and writes the reading
  in the breakdown, and `CombatService.ApplyHitAsync` times the effect and logs a reported reading.
- **Not yet:** sizes and areas from a scale (stage 6 with areas); RVa and the chart's RVE variant read only as reported
  values.

## Built (stage 5e): reactions, and item powers rolled with the wielder's skill

Decisions 33 and 38, and the rule Rocky accepted 2026-12-15: an instant cast as a defense is used like a dodge (its
cast's total is the TV) and its costs stay spent. Where the decisions left a rule open, the simplest reading was taken;
Rocky accepted them by merging PR #389 (2026-12-15).

- **A reaction** (`PowerReactions`): an instant (`PowerSettings.Speed` Instant) with a roll (a check that isn't None),
  cast at once, out of turn. It is rolled as any cast (its skill's AS + boost + the multiple-action penalty + 4dF+,
  against its TV plus its action options) and paid as one (the action, 1 AP + 1 FAT or 2 AP with its boost, counted,
  ending concentration and parry mode; its pools, sources, generic points and components), whatever the roll. It takes
  no X, pump, Drive or faster steps (nothing for them to buy). A failure against its own TV gets the fail penalty and
  any backlash, as any failed cast. Nothing of its outcome lands (no effect, healing or damage): the
  reaction is its roll. `PowerCastingService.ReactAsync` casts one on a loaded character inside the caller's unit of
  work; `PowerCasting.ReactionRefusal` says why one can't be cast.
- **As a defense** (decision 38): in a targeted exchange the defender picks `DefenseType.Power` with the instant
  (`DefenseChoices.Reaction`, a `CastRequest`; `DefenseOptions.Reactions` lists the instants). `ExchangePayments.
  LockInDefenseAsync` casts it on the stored defender and records the roll (`TargetingDefenderData.ReactionCast`);
  `TargetingResolver` uses its total as the TV, as an active dodge's roll (the light's modifier added; against a
  dodgeable ranged attack the higher of the ranged TV and it). Not against a medical action or an attacker the defender
  doesn't see (passive only), not against a ranged attack that can't be dodged (it wouldn't count), and not against a
  resisted power (resisting isn't a defense: it is locked in as the resistance roll, and nothing is cast).
  It is cast only once the attack is locked in, so the exchange resolves on it at once: its total never reaches an
  attacker who could still change or call off the attack. Once locked in it can't be unlocked or refunded (it was
  cast); a called-off exchange leaves it spent. It is an active defense for concentration. The boost is the cast's
  (`CastRequest.Boost`, which must be what its cost pays for, `PowerCasting.BoostMatchesCost`: every cast is checked
  so), not the defense's AP/FAT boost; it is paid from the AP the defender has free, never from a full-round action's
  hold.
- **A counter** (decision 33): an instant cast against someone else's power while that power waits: an offer not yet
  answered (stage 5c), or a power attack whose exchange hasn't resolved (5a, 5b). Anyone at the table but its caster may
  counter it, its target included (`PowerCounterService`: `CounterableAsync` lists them, `CounterAsync` casts the
  counter). The counter is cast (paid, rolled), then its total is compared with the countered cast's: at least as high,
  the countered power is stopped (the offer is withdrawn: nothing lands and a sustained concentration ends,
  `PowerOfferService.WithdrawAsync`; the exchange is called off, `ExchangePayments.CancelAsync`: nothing lands); lower,
  the power goes on. Both casts' costs stay spent. A subtle cast can't be countered (it goes unnoticed,
  decision 39); with a battle map up the counterer must see the caster (range isn't checked); a cast that lands at once
  (on its caster) or a casting still in progress (a full round or longer) can't be countered; a counter that comes too
  late (the offer was answered, the exchange resolved) stays spent and stops nothing. Logged at the table (the totals
  included).
- **Item powers rolled with the wielder's skill** (stage 3d's "Not yet"): an item effect's power settings can name a
  skill (`PowerCheck.Skill`, by name or id) with a fixed-TV check. Switching it on (by hand, completing a full round, or
  a trigger) or using the item rolls the wielder's AS with that skill (`SkillLookup.Resolve`: level 0 when unlearned)
  + 4dF+ against the check's TV, a use with the multiple-action penalty (it is an action). Pools are paid whatever the
  roll; a failure doesn't switch it on, or doesn't apply that On Use effect (a consumable is still used up). Without a
  skill the item power has no roll, as before. No boost and no fail penalty for an item's roll.
- **Where:** the defender's targeting panel offers "Cast an instant" with the instant to cast; the Play page's Magic
  tab lists the casts the character can counter; the item effect dialog's Power box has "Rolled with" (a skill) and
  its TV.
- **Since stage 12:** the NPC agent casts reactions: `defend` with `defense "Power"` and the instant from
  `get_pending_attacks`' `Reactions` casts it as the defense (paid as its cast at lock-in, never refunded), and
  `counter_power` counters an offer or a power attack's exchange through `PowerCounterService.CounterAsync` (decision 33).
- **Not yet:** the local Defend screen (no exchange) defending with an
  instant; a reaction paid from AP a full-round action holds.

## Built (stage 6): areas and chains

Decisions 10, 54, 56 and 76, and Rocky's ask of 2026-12-15 (a chain-lightning sort of power). One PR: an area and a chain
are the same thing once their targets are picked (one cast, many targets), so they share one path; only how the targets
are picked differs (6a areas, 6b chains, built together). Where the decisions left a rule open, the simplest reading was
taken; Rocky confirmed them on 2026-12-15 (PR #390), changing two: an area can catch its own caster (warned, not
prevented), and a subtle or hidden caster's visible effect still plays on the map.

- **One cast, many targets:** paid once and rolled once, as any cast (the action, its boost, the pools, X, the pump and
  Drive); a failure lands nothing on anyone. On a success each target gets what one target of the same power gets
  (decision 10): a power rolled against the target's defense or resistance starts its own exchange with that target, the
  cast's total its AV (stages 5a, 5b; each target defends, resists, or casts an instant as it would against one); any
  other power waits for each target's answer, accept or resist (stage 5c, decision 76). So each target is told what lands
  on them, as one target is.
- **Damage:** the power's base damage hits every target in full; each point of power poured in adds ½ (rounded down) to
  each target's damage (decision 54). A chain counts as an area for this (its power is spread too).
- **An area's shape** (a new setting, `PowerDelivery.AreaShape`): a circle of the area's radius whose
  middle the caster places within the power's range (range 0: within reach), or a cone (60°) or a line (1 m wide) from
  the caster, the area's size its length; the battle map's area templates (`MapTemplate`) make the shape. Decision 56
  (an area is a diameter) stays the pricing's reading of the radius.
- **Who an area catches** (`MapQueries`): every character whose token's footprint overlaps the shape, the way the area
  template lists them, where a line from the area's middle (a cone's or line's: the caster) reaches the token without
  a wall in between; not the dead. **A circle can catch its own caster** (Rocky 2026-12-15: "warn, don't prevent"): the
  Magic tab warns before casting (from the map where the area is aimed, or, without a map, when the caster ticks
  themselves) and the cast's line says so (`PowerCasting.CaughtWarning`); the caster is never dropped, and gets their
  own exchange (they defend or resist their own power, as any target) or their own offer. A cone or a line starts at
  the caster, so it never catches them. A circle's middle needs a line of sight from the caster, not light (it is a
  place, not a target). A player's caster catches only characters the players are shown (or that their side found,
  stage 22) and that the caster's side sees now; an NPC the GM hid, or one in the dark or the fog, that the area covers
  is named to the GM in a GM-only line, to apply by hand, so nothing about it reaches the players. The table's GM and
  the NPC agent catch everyone.
- **A chain** (`PowerDeliveryKind.Chain`, with `ChainJumps`, how many more targets after the first, and
  `ChainMeters`, how far one jump reaches): the caster picks its targets in order; the first as any power cast on someone
  else (seen, a line of sight, within range), each next one within `ChainMeters` of the one before it with a line
  between them, none twice, never the caster (it jumps from them, not back to them), at most 1 + `ChainJumps`. Every
  target faces the same total: a target who defends doesn't stop the chain, and there is no fall-off per jump.
- **Without a battle map:** the caster names the targets (an area: any number, themselves too, with the warning; a
  chain: at most its count), the GM's call, as a ranged attack without a map is.
- **X buys range** for a circle's middle and a chain's first target, not a cone's or line's length.
- **Not for an area or a chain yet:** sustaining (one concentration for many targets' effects: with places,
  stage 7), healing like treatment (the caster's one concentration), and casting one as a reaction (stage 5e: a reaction is one defense or one
  counter, `PowerReactions.IsReaction`). Casting time is no limit (a full round or longer is cast as any full-round cast is, stage 10c). A subtle cast is refused for one that is rolled against its targets' defense
  (they see it coming), as for one target.
- **Each target's exchange** is built without the map's facts between the caster and that target (the area or the chain
  reached them, not the caster's line): no light or cover filled in and nothing read again at resolution;
  the defender's side may set cover by hand. A counter (stage 5e) stops the part aimed at one target: one exchange or one
  offer.
- **Map effects:** on a success an area plays an explosion over itself (a circle at its middle with its radius, a cone
  or line halfway along it with half its length, as the GM's Play effect does) and a chain a beam from the caster to each
  target in turn; each exchange's hit then plays its impact as now. **A subtle cast's effect isn't subtle** (Rocky
  2026-12-15: "just because the casting was subtle does not mean the effect is subtle"): a subtle cast, or a caster the
  players can't see, still plays the area's explosion and the chain's beams between its targets, but nothing that
  gives the caster away: no beam from the caster's token, and no explosion of a circle aimed at the caster's own token.
  A cone's or line's explosion then covers only its far half (`PlayAreaAsync`'s `clearOfCaster`), so it doesn't reach
  back to the caster at its start; it still shows which way it came from, as the effect itself would.
  An effect that can't be seen (decision 80, `PowerOutcome.Visible` off: a silence) plays its explosion or beams on the
  GM's map only (`MapEffectMessage.GmOnly`, `MapEffectVisibility.ForViewer`'s `gm`); decision 78's "not visible to
  normal senses", when psionics is built, can build on it.
- **Where:** `PowerSettings` (`PowerDelivery.AreaShape`, `ChainJumps`, `ChainMeters`) and the skill editor's power
  section; `CastRequest.Area` (where a circle is placed or a cone or line points: a spot, or a character's token) and
  `CastRequest.TargetIds` (a chain's targets in order, or an area's without a map); `PowerCasting` (the refusals, what
  power buys); `MapQueries.PlanAreaAsync` (who an area catches); `PowerCastingService` (the one cast, then an exchange or
  an offer per target, `PowerCastOutcome.InteractionIds`/`OfferIds`, and `GmMessage` for the targets players aren't shown); `MapEffectPublisher` (the blast and the chain's
  beams); the Play page's Magic tab (aim an area at a spot or a character: for a player, one their side sees now; pick a
  chain's targets in order).
- **Since stage 12:** the NPC agent aims areas, chains and places with `activate_power` (`areaX`/`areaY` or
  `areaAtCharacterId` for the aim; `targets`, comma-separated character ids, for a chain's targets in order or an area's
  without a map), through the same `CastRequest.Area`/`TargetIds` the Magic tab builds.
- **Not yet:** casting from the battle map's own area tool (the Magic tab aims),
  an area's size read from an RV scale (stage 5d's "Not yet"), and an attacker's view of many exchanges at once (the Play page's and the GM's
  character modal follow one: a caster's page shows the last of its targets' exchanges; each resolves server-side all
  the same). An area or a chain that takes a full round or longer is cast as any full-round cast is (stage 10c).

## Built (stage 7): powers on a place

Decision 11 (a place is battle map regions with their triggers and effects, lasting the power's duration or the
caster's concentration; with no map up, a note to the GM). A power on a place is built on the battle map's regions
and triggers (design/BATTLE_MAP.md "Built (stage 9)", stage 24's damage) and on stage 6's shapes and aiming: casting
one draws a scene region, and the region's trigger does the power to whoever is in it. Where the decision leaves a
rule open, the simplest reading is taken and marked **(default)** for Rocky to confirm.

- **The settings** (`PowerDeliveryKind.Place`): the place's shape and size are an area's (`AreaShape`: a circle
  placed within the power's range, or a cone or line from the caster; `AreaMeters`), and three new settings:
  `PlaceWhen` (when it acts on someone: as they come in, as a round ends with them inside, or both; both by default),
  `PlaceSeconds` (how long a place with a duration lasts) and the place's own map traits, `PlaceTerrain` (difficult
  terrain: a web, a bog; impassable ground: a pit; clear ground: a bridge; issue #450) and `PlaceDarkness` (magical darkness, stage 15 of the battle map). **(default)** A place
  lasts for `PlaceSeconds` (Lasting: Duration) or while the caster sustains it (Lasting: Sustained, the drain tier
  as any sustained power's); an instant place is refused (a moment's blast is an area, stage 6), as is a toggle.
- **Casting it:** paid and rolled once, as any cast, aimed as an area is (`CastRequest.Area`: a spot, or a
  character's token; a circle's middle within range with a line of sight, `MapQueries.PlanAreaAsync`). A success
  draws a region on the active scene in the shape (a circle as a circle region, a cone or a line as a polygon),
  on its hidden Regions layer (players are never sent regions, as before), named for the power
  ("Alia's Wall of Fire"; a subtle cast's only "Wall of Fire"), its terrain and darkness the power's, with one
  automatic trigger (anyone; on entering, at a round's end inside, or both, as `PlaceWhen` says). **(default)** The
  region keeps what it came from (`MapRegionDto.Power`: the caster, the power, when it ends, the concentration that
  holds it). A failure draws nothing.
- **What it does to those in it** (the trigger, through the trigger's own actions, so a token moving in, a round
  ending or the GM firing it by hand all go through stage 9's path): the power's effect template put on them, and
  its damage as a fixed SV (stage 24: armor absorbs, `CombatService.ApplyFixedDamageAsync`). **(default)** The SV is
  fixed when it is cast: the cast's SV + the power's base damage + ½ a point per point of power poured in (as an
  area's, decision 54). **(default)** The trigger makes no roll (as every trigger): a place is rolled against a fixed
  TV only; a place rolled against its targets' defense or resistance is refused for now (stage 8's opposition or a
  later stage). **(default)** Healing in a place is refused for now (a trigger has no healing). **(default)** What the trigger
  puts on someone lasts its template's own time, not the place's: a sustained place whose effect has no duration of
  its own is refused, as the effect would outlast it. **(default)** Those inside when it is cast are acted on at once, as if they had just come in (each once, through the same trigger).
  **(default)** The caster is caught by their own place like anyone (Rocky's "warn, don't prevent", stage 6): the
  Magic tab warns before casting when a circle would cover them.
- **How long it lasts:** **(default)** a place with a duration ends at the table time it was cast plus
  `PlaceSeconds`; a sustained one ends when its concentration does (it drains each round as any; dropping it,
  breaking it or the GM removing it ends the place). Places are ended by the table's clock: each round advance, time
  skip and time set takes away the table's places that have run out or whose concentration is gone
  (`PowerPlaces.EndAsync`, from `TableTimeService`, after the round's end triggers have fired: a place lasting a
  round acts at that round's end), logged at the table ("Alia's Wall of Fire ends"; a hidden caster's, the GM's
  line). **(default)** A sustained place whose concentration ended between rounds is taken away at the next clock
  step, not at once. The GM can delete a place by hand in the region editor as any region (the caster's
  concentration then holds nothing and is theirs to drop).
- **Without a battle map** (or the caster without a token): the cast is paid and rolled as any, and the GM gets a
  GM-only note to apply it by hand (where the caster aimed it, what it does, how long; decision 11). A sustained one
  still starts its concentration.
- **Seen on the map:** the cast plays an explosion over it as an area does (stage 6, and as there a subtle or hidden
  caster's plays too, but nothing at the caster's token), its darkness darkens, and what its trigger does to someone
  is in the log. While it lasts, players are drawn it if it can be seen (decision 80: fire, fog, darkness; never a
  silence, whose cast explosion plays on the GM's map only; the place keeps it as `MapRegionPowerDto.Visible`)
  (Rocky, 2026-12-15, a follow-up to stage 7): a scene view
  carries its places (`SceneView.Places`, `ScenePlace`: id, shape, points, radius, a label and whether it is
  darkness; never its triggers, its notes, its caster's id or when it ends; players are still never sent regions),
  built by `ScenePlaces.For`, and the canvas draws them just under the fog (`setPlaces`: a translucent orange fill
  and outline with the label at its middle; the fog covers any part not seen now). **(default)** A player is sent a
  place only while their side sees some part of it now (the eyes their view uses, as tokens are shown: nothing in
  the fog, nothing remembered where they no longer see) or one of their side's tokens stands in it; the GM and a
  whole map shown (stage 23) get every place; the NPC agent none. **(default)** The label is the region's name
  ("Alia's Wall of Fire"; a subtle cast's "Wall of Fire"), and only the power's name for a caster the players don't
  see. **(default)** A darkness place is drawn as an outline only (violet, no fill: its darkness shows through
  vision) and counts as seen from the squares just outside its edge, as no one sees into it. **(default)** The GM
  where regions are edited isn't drawn places too: the region editor already draws them as regions; the GM's "See
  as" a player shows that player's places (and, as for walls, no region editing meanwhile). Drawing a place, taking
  it away, and the GM moving or deleting one in the region editor or deleting its layer reload every view
  (`MapUpdateKind.VisionChanged`, `ScenePlaces.Key`).
- **Where:** `PowerSettings` (`PowerDelivery.PlaceWhen`, `PlaceSeconds`, `PlaceTerrain`, `PlaceDarkness`; rules in
  `PowerSettingsEdit`, a place's duration at most `GameRules.MaxPlaceSeconds`, a year: longer is a ritual) and the skill
  editor's power section (shape, size, when it acts, how long, terrain, darkness); `PowerCasting.IsPlace` and its
  refusals; `PowerCastingService` (the cast: aimed with `MapQueries.PlanAreaAsync`, the region drawn in the cast's unit
  of work, `PowerCastOutcome.GmMessage` without a map); `PowerPlaces` (`Draw`, the region and its triggers;
  `DamageSV`; `EndAsync`, called by `TableTimeService` after round advances, time skips and time sets);
  `MapRegionDto.Power` (`MapRegionPowerDto`); the Play page's Magic tab (a place is aimed as an area is, with the
  caster warning).
- **Since stage 12:** the NPC agent casts places with `activate_power` (aimed as an area is: `areaX`/`areaY` or
  `areaAtCharacterId`).
- **Not yet:** a place that moves with its caster; healing in a
  place; a place that its targets defend against or resist; a place
  cast as a ritual (stage 8). A place that takes a full round or longer to cast is cast as any full-round cast is (stage 10c).

- **Impassable ground** (#450): nobody can walk into it, so the power acts when it is cast (on whoever is there, who can
  walk out), on anyone pushed in, and at a round's end if it does that; the skill editor says so when "coming in" is the
  only moment chosen. When the place ends the ground is what it was.

## Built (stage 8a): extended actions

Decisions 25-30, 46 and 59-60 (one mechanic for rituals, hacking, crafting, enchanting and implant installation; a
running AV; risk the GM decides on; participants who all hold concentration; who drives it: both; components used up
step by step). **(default)** Stage 8 is two PRs, as stages 3 and 5 were: **8a** the mechanic itself, with its outcome
reported for the GM to apply, and **8b** rituals as powers (a ritual started from a power, the power's limits lifted,
and its outcome delivered as the power's). Where the decisions leave a rule open, the simplest reading is taken and
marked **(default)** for Rocky to confirm.

- **The record** (`ExtendedAction`, migration 31's `ExtendedActions` table, one JSON row per action at a table;
  `IExtendedActionDal`; deleting a table deletes its actions): a name, a kind (Ritual, Hack, Craft, Other), the skills
  its steps may roll, the step TV and how much it rises after each step, the action's TV, how long a step takes, each
  step's pool costs and components, the risk and how much a failed step adds, whether the TV is hidden from players,
  whether a broken concentration ruins it; then its running AV, power held, participants, steps, the GM's call, and how
  it ended. The rules are `ExtendedActions` (GameMechanics/Powers), the changes `ExtendedActionService`.
- **Set up by the GM** **(default)**, from the GM table's Extended Actions panel (a player starting a ritual from a power
  is stage 8b). **(default)** A step TV of 8 (`GameRules.StandardTV`, decision 60's standard), rising by 0 a step; an
  action TV of 8; a step takes a minute of game time (the GM can pick a round); a failed step adds 1 risk; the TV shown to
  players; a ritual is ruined by a broken concentration and the other kinds aren't. An empty skill list lets a participant
  roll any skill they have.
- **Participants** join from the Play page's Skills tab (their own character) or are added by the GM (anyone at the
  table). Joining ends their other concentration and puts on them the action's concentration, a sustained one that drains
  nothing (`ExtendedActions.ConcentrationType`, "Ritual: Ward of the Keep"): decision 28's "all hold concentration". A
  character takes part in one running action at a time.
- **A step** (a participant from the Play page, or the GM's Roll for): the skill's AS + boost + the multiple-action
  penalty + 4dF+ against the step TV now (the step TV + its rise for each step already taken: decision 26's opposition
  **(default)** as a rising TV; an opponent who acts is the GM changing it); its SV, good or bad, adds to the running AV. A
  failed step adds the action's risk per failure. **(default)** A step is an action, paid as any (1 AP + 1 FAT or 2 AP, and
  its boost), in a fight or out of one, but it doesn't end the participant's own concentration on the action. Its pool
  costs are paid from the stepping character's own pools and its components used up from their items (decision 30), whatever
  the roll; skipping a step's components is its one option, +1 TV (decision 60). **(default)** A participant steps at most
  once per step time on the table's clock. **(default)** The GM rolls for a player's character without a boost, as a called
  roll's GM roller does, and for an NPC with one. A ritual's step can pour in **power** (decision 59), paid as a cast's power
  is (`PowerPaying.Pay`: colorless mana or FAT into the pending FAT damage, Drive when FAT runs short), added to the power
  held; **(default)** only a ritual holds power.
- **The GM's call for a step** (decision 29): the GM's Call marks whose step it is; that player's card shows "The GM calls
  for your step" until they step. **(default)** A mark, not a called roll (`RollCallService` refuses skills with
  concentration, and a step has its own costs).
- **Risk** (decision 27): **(default)** the GM's only: shown on the GM's panel, never sent to players
  (`ExtendedActionService.GetForPlayersAsync` zeroes it), and its rises are GM-only log lines. The GM sets it by hand too
  (`SetRiskAsync`, apart from the settings so an edit never undoes risk added meanwhile). A hidden NPC's part (its
  participation, its steps, the GM's call for it) isn't sent to players either.
- **A broken concentration** is found whenever the action is changed and whenever the table's clock moves (round
  advances, time skips, time set: `TableTimeService`, beside stage 7's places): a participant whose concentration effect is
  gone, or who died or was deleted, broke off. A ruin-on-break action (a ritual) is **Ruined** at once, the table told
  why and the GM told the power held and the risk ("the backlash is the GM's to decide"); **(default)** a participant of
  any other kind is only dropped. **(default)** A participant leaving (or the GM removing them) breaks their concentration
  too: it ruins a ritual, and both screens warn first (`ExtendedActions.LeavingRuins`).
- **Ending:** **(default)** the GM completes it (Complete): the outcome **SV = running AV - TV** (decision 26), told at the
  table (a hidden TV's, on the GM's line only) with the power held, for the GM to apply in stage 8a; or abandons it. An
  ending takes every participant's concentration off with no interruption penalty.
- **Since stage 12:** the NPC agent joins (`join_extended_action`) and takes steps (`take_step`: the step's skill, cost
  and boost, skipped components, and for a ritual the power poured in — mana, FAT or an outside source, all or nothing)
  in running extended actions, as proposals the GM approves like any other NPC action; `wait_for_npc_turn` reports the
  GM's call for an NPC's step (`CalledStep`, decision 29) and an NPC holding the action's concentration
  (`ExtendedConcentration`).
- **Not yet:** a ritual started from a power, its limits lifted and its outcome delivered as the power's (stage 8b); layers
  that must be reached in turn (a hack's), approaches other than skipping components, outside sources and generic mana as a
  step's cost (a step's costs are the stepping character's own pools).

## Built (stage 8b): rituals as powers

Decisions 52, 59 and 60: a ritual is a power whose timing is an extended action (stage 8a), its power gathered over the
steps, its TV priced as any casting but uncapped.

- **The setting** (`PowerSettings.Ritual`, `PowerRitual`; the skill editor's "Ritual (an extended action)"): the step TV
  (8), its rise per step (0), how long a step takes (a minute) and the risk a failed step adds (1). The power's own
  settings keep their meaning: its check's TV is the ritual's TV (the outcome is running AV - TV). **(default)** Its named
  pool costs are **each step's** costs, paid by whoever takes the step (decision 28), and its components each step's
  (decision 30); a ritual has no generic cost and no X (refused: its power is what the steps pour in).
- **Limits lifted** (decisions 52, 59; `PowerSettingsEdit`): a ritual's TV may pass `GameRules.MaxPowerTV`, and its range,
  an area's size, a chain's jump and a place's duration aren't capped. Every other rule holds.
- **Begun, not cast:** the Magic tab's **Begin ritual** (in place of Cast; `PowerCasting.NotYet` refuses casting one, and a
  ritual is never a reaction) picks its target (the caster, or a character at the table for an Other power) and calls
  `ExtendedActionService.BeginRitualAsync`: the extended action is made from the power (named for it, its skill the steps'
  one skill, ruined by a broken concentration) and its caster, the **leader**, joins at once. **(default)** Nothing else is
  paid to begin; others join and step as in 8a (the GM can add skills to let helpers without the spell roll theirs).
- **Completing** (the GM, or **(default)** the leader from their card): the outcome stands in for a cast's roll, SV =
  running AV - TV with the running AV as its total, and the **power held** is the power poured in (what a point buys, as a
  cast's: `PowerCastResolver`). A failure gives the leader the power's fail penalty, as a failed cast does. A success on
  the leader lands at once (`OnCaster`, `LandAsync`; a sustained one starts the leader's sustaining concentration as a
  cast's); on someone else it is offered to them as any cast is (stage 5c: accept or resist), once the change commits.
- **(default) What delivers itself in this stage:** Self and Other powers with a fixed-TV check (`PowerCasting.RitualDelivers`).
  A ritual that is an attack, an area, a chain or a place, or rolled against its target's defense or resistance, can be
  begun all the same, and its outcome is reported for the GM to apply, the line saying so.
- **Outside sources** (Rocky 2026-12-17: "some rituals will make use of external sources. Like tapping into another
  dimension to pull power might be a step in the ritual"): a ritual step's power can be drawn from an outside source
  (decision 23; `source:<id>`) as well as mana or FAT, and any extended action's step costs can name one. A step's pool
  costs and its source power are planned and paid as one through `PowerPoolPayment` (the table's limit and amount left,
  a cut-off for the table or the character), refused before anything is paid; **(default)** a source's power is all or
  nothing (no Drive: Drive only turns VIT into FAT). A cast's X and pump stay mana or FAT. An item pool can't be a step's
  cost.
- **Risk grows with power** (Rocky 2026-12-17: "As power builds in the ritual the risk and rebound should grow";
  decisions 27, 60): **(default)** each time the power held passes another multiple of `PowerPerRisk` (5; 0 for none; on
  the ritual's settings and the action), the risk rises by 1, besides a failed step's. **(default)** Power drawn from an
  outside source counts double toward it (`SourcePowerHeld`; `ExtendedActions.PowerRiskRise`): tapping another dimension
  is wilder than your own mana. The GM's ruin line says how much of the power held came from sources.
- **Since stage 12:** the NPC agent begins rituals with `activate_power` on a ritual power
  (`ExtendedActionService.BeginRitualAsync`, the caster joining at once), and works them with `take_step` (its power
  poured in: mana, FAT or an outside source).
- **Not yet:** a ritual's outcome delivered as an attack, an area, a chain or a place (reported for the GM); aiming a
  ritual on the battle map; generic mana in a step's cost.

## Built (stage 9): enchanting

Decision 24 (with 79's sockets): enchanting is a ritual process — an extended action (stage 8) that binds a power, with
its charges or an outside source, into an item or a gem — and moving an enchanted gem to another item is its own extended
action, risking the enchantment. Both are built on stage 8's extended actions (`ExtendedAction`,
`ExtendedActionService`) with no second step/AV/risk/concentration mechanic. The rules are `ItemEnchantments`
(`GameMechanics/Items/ItemEnchantments.cs`) and `ExtendedActionService`; the enchantment on the item is
`ItemEnchantment` (`Threa.Dal/Dto/ItemEnchantment.cs`), kept on `CharacterItem.Enchantment` (the item row is JSON, so
no migration). Where decision 24 leaves a rule open, the simplest reading is taken and marked **(default)** for Rocky
to confirm: the **(default)** rules below are Claude's proposals for Rocky to confirm, not his own decisions.

- **The enchantment on an item instance** (`ItemEnchantment`): the power bound, by its skill (`SkillId`, `Name`); the
  **effect**, a snapshot of the power's effect template at binding time made into an inline `ItemEffectDefinition` (its
  type, behavior state, description, icon and duration in rounds, the template's next effect if it maps, as the item
  editor's "from template" maps it) with a negative Id (-1, so nothing takes it for a stored definition) and its name a
  " (enchanted)" suffix when it clashes with one of the template's; the feed — its charges pool (`Pool`, kind
  `charges`) or the outside source it draws on (`SourceId`); the enchanter and when (`EnchanterId`/`EnchanterName`,
  `BoundAtSeconds`) and the ritual's outcome SV (`OutcomeSV`).
- **(default) One enchantment per item.** An enchanted item can't be enchanted again (the GM takes the old one off
  first: `ItemManagementService.RemoveEnchantmentAsync` — its effect off the character if it is on, and only the
  enchantment's own (the name the effective template gave it, never a template effect of the same name), its charges
  level removed only when the enchantment held one — and the GM's `ItemEnchantmentRemover` command beside
  `ItemPoolSetter`, which passes its loaded character to the removal and saves it itself; the GM's `SetPoolAsync`/
  `ItemPoolSetter` work on an enchantment's charges through the effective template).
- **The item's effective template** (`ItemEnchantments.Apply`, the mechanics in `ItemEnchantmentTemplates.Apply`): an
  enchanted item plays as if its template had the enchantment's effect and pool — a **clone** of the template (the DAL
  shares one template object between items, and the shared one is never mutated) with the effect and the pool appended.
  `CharacterItemDal.PopulateTemplateAsync` applies it, so `item.Template` is the effective one everywhere: the paths
  that load a template for an item instance some other way go through `Apply` too (`ItemManagementService`,
  `AttackEffectService`, `CombatService.ApplyOnHitEffectsAsync`, `CharacterItemCopier`; the NPC agent and
  `ItemActivationService` read the item's loaded template, and the rest read what an enchantment can't change — a name,
  an item's type, its properties). The stored row keeps no template: the DAL strips it on save, so the effective one
  can't leak into a row (it is read fresh on every load; a character's own state still carries it through a clone). A
  template loaded for the template itself (the item editor, the catalog) is as it was. `ItemSockets.IsInert` and the
  stage 3d payment read the item's charges pool as stage 4 built: an enchanted gem whose charges are spent is inert.
- **What can be bound** (`ItemEnchantments.PowerRefusal`): a power (a skill with `Skill.Power`) the enchanter has at
  level 1 or more, whose outcome puts an **effect template** on someone (`PowerOutcome.EffectTemplateId`) and whose
  delivery is Self or Other. **(default)** Others (an attack, an area, a chain, a place, damage-only or healing-only
  powers) are refused for now: "Only a power that puts an effect on someone can be bound into an item yet."
- **The effect's use and roll** — **(default)** a power whose lasting is Sustained or Toggle becomes a **switchable**
  effect (`IsToggleable`, `Trigger` WhileEquipped, `ToggleApCost` 1, on until switched off, no drain, no
  concentration); anything else an **On Use** effect (using the item is an action and puts the effect on the user). The
  begin request can override this (`EnchantUse.Use`/`EnchantUse.Switch`). **(default)** It has no roll: the item just
  works (the decision table's "Check: None"); its `Power` is a fresh `PowerSettings` with only one use's cost —
  **(default)** 1 charge (`item:charges`, amount 1) for a charged enchantment, or 1 from the source (`source:<id>`,
  amount 1) for a source-fed one — and the power's tags (no check, no X, pump or generic, so it passes
  `ItemPowers.SettingsRefusal`).
- **Begun** (`ExtendedActionService.BeginEnchantingAsync`, `EnchantingRequest`): the character's player or the table's
  GM names the item (the caster's own) and the feed (`SourceId` null: charges; a charged one's recharge — Never by
  default, or OverTime with its amount, seconds and source, as `ItemPoolDefinition` holds them, validated with
  `ItemPools.Refusal`) and the optional `Use` override. Refused before anything changes: no table; can't act; the power
  refusal; the caster doesn't have the skill at 1+; the item isn't the caster's, is a stack of more than one, is already
  enchanted, **is in use** (equipped, or socketed in a host in use; a gem sitting in an unequipped host is fine)
  **(default)**; a charged enchantment on an item whose template already has a charges pool ("X already holds charges
  of its own."); a source that doesn't exist; the caster already in a running action. It makes the extended action the
  way `BeginRitualAsync` does and shares its tail (`BeginTailAsync`): Kind Ritual, named "Enchanting: <power> into
  <item>", its one skill the power's, ruined by a broken concentration, the leader joining at once. **(default)** The
  step TV, rise, step time, risk per failure and power per risk come from the power's `Ritual` settings if it has them,
  else the `PowerRitual` defaults (8, 0, a minute, 1, 5); the action's TV is the power's own (its fixed-TV check's TV;
  `GameRules.StandardTV` if it has no fixed TV). Each step's pool costs and components are the power's named ones (as
  stage 8b), and steps pour power exactly as a ritual's do (mana, FAT, Drive, outside sources: unchanged).
- **Completing** (the GM's Complete, or the leader's, the same paths as 8b; it binds instead of delivering — 8b's
  `DeliverRitualOutcomeAsync` is not run for it): SV = running AV - TV. **(default)** Success binds the enchantment
  into the item, if the item still exists, is still the leader's, isn't enchanted and isn't in use; otherwise nothing is
  bound and the completion line says why (the GM decides). **(default)** A charged enchantment holds the power held, at
  least 1 (`Pool.Max`), and its level is set full now (`ItemPools.Level` at the leader's clock), recharging as the
  enchanting asked; a source-fed one has no charges (the power held only fed the risk). The lines are the enchanting's
  own, as 8b's (GM-only rules for hidden NPCs and HideTV kept): "Mira binds Flame blade into Silver ring (5 charges)." /
  "...drawing on the Plane of Fire." Failure: nothing is bound, the item is unharmed, and the leader gets the power's
  fail penalty, as a failed ritual does (8b); **(default)** any worse backlash is the GM's call (decision 27). Ruined or
  abandoned: as any ritual's; the item is unharmed.
- **Moving an enchanted gem** (`ExtendedActionService.BeginGemMoveAsync`): **(default)** every socket change of an
  enchanted item is the process — setting an enchanted item into a socket, taking one out, or moving it from one host to
  another — and the socket paths refuse it outside (`ItemEnchantments.SocketChangeRefusal`: "X is enchanted: moving it
  is an extended action (Move gem)."; `EquipmentService.SocketAsync`/`UnsocketAsync`,
  `ItemManagementService.MoveToContainerAsync` into or out of a host's sockets, giving away or dropping a socketed
  enchanted item on its own). Dropping or giving away the **host** still takes it along, socketed, as stage 4 does. A
  permanent socket stays permanent (nothing takes it out, not even this). The action is a crafting project named for the
  move ("Moving <gem> to <host>" / "Taking <gem> out of <host>"), **(default)** its skills the enchantment's power skill
  (by name; the GM can edit the skills to let someone else do it), step TV 8, rise 0, a minute a step, risk 1 per failed
  step, TV 8, ruined by a broken concentration, no power; the character joins at once and leads (completes) it, as a
  ritual's leader does. Refusals: not the character's gem or host; not enchanted; in a permanent socket; it doesn't fit
  (`ItemSockets.Refusal` for the new host); same place it is now; taking it out when it isn't in a socket ("X isn't set
  in anything." - a bag isn't a socket); the gem or the new host in use **(default)** (unequip
  first); the character already in a running action; a running move of that gem already. Completing: **(default)** SV >=
  0 moves the gem (fit and ownership re-checked then; if it no longer fits, nothing moves and the line says why) with its
  enchantment whole; SV < 0 moves it too but **its enchantment is lost** - through the one removal the GM's is: its
  effect off the leader if the move's in-use effects put it on, `Enchantment` set to null, and its charges level removed
  only when the enchantment held one; ruined or abandoned, nothing moves and the enchantment is whole (the GM decides
  any backlash). The move costs no action of its own (the steps were the work) and goes through the one socket path
  (`ItemManagementService.MoveToContainerAsync` - the same move `EquipmentService`'s inner move makes - with the checks
  still needed: the fit, the ownership, the host's while-equipped effects).
- **Where:** the Play page's Magic tab (an **Enchant...** button beside each power that can be bound - one that
  can't shows why in its title - and its screen, as the Begin ritual one: the item, the feed (charges by default,
  or an outside source), the charges' recharge (never by default), the use, preselected from the power), the Play
  page's Inventory tab (an enchanted item shows its enchantment - "Enchanted: <name> (<charges> / <max> charges)"
  or "(draws on <source>)", inert when its charges are spent - on its tile and in its host's sockets panel, and
  its pool shows in the pools display; its socket changes - "Set in...", "Take Out", moving between hosts - confirm
  that the move is an extended action risking the enchantment and begin it, `BeginGemMoveAsync`), the extended
  actions screens (the player's card and the GM's panel: what an enchanting binds and into what, a gem move's from
  and to and the warning that failure loses the enchantment, the leader's Complete as for a ritual), and the GM's
  character inventory (an item's menu shows the enchantment - name, feed, charges, enchanter, outcome SV - and a
  confirmed **Remove enchantment**, `ItemEnchantmentRemover`; its charges are set with the pool setter).
- **Not yet:** attacks, areas and places bound into items; a roll with the wielder's skill for an enchantment (stage
  5e's path); recharge by a power; the NPC agent beginning an enchanting or a gem move, or its tools for either.

## Built (stage 10): starter spells

The reviewed starter set ([STARTER_SPELLS.md](STARTER_SPELLS.md), Rocky 2026-12-13): all 117 spells — his own, his
2023 list, the 2021-only spells and the any-color spells (decision 51) — rebalanced to the powers model, seeded per
school. Migration 32 (`SchemaInitializer.AddStarterSpells`) reads the set from `Seed/StarterSpells.json`, an embedded
resource in `Threa.Dal.SqlLite` (data, not code): one entry per spell in the document's order, holding the skill
definition with its `Power` settings, plus the effect templates the spells need. Each spell skill is inserted only if
its id is missing and no skill of its name is stored, case-insensitive (the GM's own skill of that name wins); a
stored effect template is reused only while it is active and of the seed's effect type (the GM's own are kept), and
otherwise the seed's template is inserted - under the seed's name when no stored template has it, else under
"<name> (starter)" beside the one holding it - and the spell points at it; a re-run changes nothing, and each
spell's outcome resolves its template by name to the stored id.

- **Each spell is a spell skill** (`SkillCategory.Spell`, magic, tagged magical — the document's tags line): its
  band's difficulty (C 3/6, S 6/9, A 9/12, M 12/15, [SKILL_PROGRESSION.md](SKILL_PROGRESSION.md)), the school it is
  cast with's mana attribute as its primary, gestures and vocals (decision 36) and no components, and its casting TV
  and speed as the document gives them ("1 phase" an instant — one action, decision 37 — anything else a sorcery with
  its casting time in rounds).
- **Its casting time**: most of the seeded set's attacks, areas and chains take a full
  round or longer as the document gives them — 36 of the set's 44 attacks, areas and chains: 22 areas and 14 attacks,
  31 a full round and 5 longer (Water spout 2 rounds; Freeze, Melt, Lightning and Disguise 3 rounds). They are cast as
  any full-round cast is ("Built (stage 10c)"): started and paid when the cast begins, and landed when the casting
  completes. Casting a step down the ladder (+1 TV a step, decision 37) stays an option, no longer a necessity; the
  seed is unchanged.
- **Its cost as the document gives it**: colored mana as named pools (`PowerPools.Mana(school)`), `{n}` generic,
  `{X}` the power (decision 40, `VariableCost`); every X spell says what a point of power buys (`Pump.Buys`, the GM's
  words as its description). **(default)** `{M}` — the any-one-school cost (decision 51) — is stored as the pool
  `mana:any` and paid, "Built (stage 10b)" below. **(default)** A multi-school spell's skill takes its
  first-listed school's mana attribute as its primary, and an any-color spell's takes the app's default (WIL): the
  document names no attribute for a spell skill.
- **Its effect as the document gives it**: damage as `Outcome.DamageType` plus `BaseDamage` with its scale (RVs, or the
  hit's SV for the fixed "damage SV n"); healing by the roll (`PowerHealing.AtOnceBySV`, RVe); amounts and sizes RVe
  (decision 45) or RVx; buffs, debuffs, the poison and the lights as effect templates (18 of them, the system's own
  Darkvision kept by name). **(default)** Damage types are the app's: fire, light, dark, ice, steam and the any-color
  spells are Energy, the twister and the spout Bashing, thorns and the arrows Piercing, the shadow blades Cutting.
  Anything the effect system cannot carry — a transformation, a teleport, a disguise, an immunity, a weapon's
  enchant, a wound healed — is reported for the GM (its scale reading, `PowerScales.ReportedText`) with the document's
  effect text in the skill's description.
- **What the app cannot carry is marked, not faked**: the durations ("per level", "per power" without an effect), the
  cone's 45° (the app's is 60°, its length the spell's range in meters), "area power" and "area RVe" (a fixed small
  area) and "half on a successful save" (the app's save avoids rather than reduces) are listed, each with what was
  done instead, in [STARTER_SPELLS.md](STARTER_SPELLS.md) "As seeded" and in the stage's report. The fail column now
  matches what the app derives (decision 50: 2 a colored point plus the generic plus 2 for an X, "Built (stage 10b)"),
  and the **(default)** rules above are marked there too, for Rocky to confirm.

## Built (stage 10b): the seeded spells castable — any-one-school mana and X in the fail penalty

The seeded set's two costs that stage 10 stored as data now pay: `{M}` (decision 51) and the fail column's X term
(decision 50, POWER_PRICING.md).

- **The fail penalty counts X** (decision 50): F = 2 per colored mana + 1 per generic + **2 for an X** the power
  carries (`PowerSettings.VariableCost`, `PowerCasting.FailPenaltyRounds`). The 31 seeded X spells' fail penalties now
  match the document's Fail column.
- **Any-one-school mana (`{M}`, decision 51):** the pool `mana:any` (`PowerPools.AnyMana`, `IsAnyMana`, described as
  "any one school's mana") is paid from the one school the caster names — `CastRequest.AnySchool` for a cast, a
  reaction, a counter and a defense, `ExtendedActionStepRequest.AnySchool` for a ritual step — on top of whatever that
  school's own named cost takes. A school can pay when its pool holds the whole of it — its own named cost, the
  `{M}` points and generic points when they are paid with that school's mana (`PowerCasting.AnySchoolPayment`).
  **(default)** No choice and exactly one school can pay: that one, chosen without a
  naming; none can: refused ("<power> takes 2 mana of any one school: none of your pools holds 2."); more than one
  and no choice: refused asking which. The refusal comes before anything is paid, as the other pool refusals are.
  Payment and refunds go through the named mana costs' code (`PowerPoolPayment` / `SpendFromPool`); the fail penalty
  counts each `mana:any` point as colored (2 each). It applies wherever a power's named pool costs are paid: casts
  (a full-round cast carries its choice to completion), reactions and counters (stage 5e), and a ritual's step costs
  (stage 8b). **(default)** An item's power names its pools: `mana:any` is refused there (`ItemPowers.SettingsRefusal`).
- **The Magic tab:** the cast screen, the reaction and counter screens and the extended action step show "Any one
  school: [select]" listing the caster's schools whose pool can pay, preselecting the only one when there is one; the
  cost text shows `{M}` as "2 any one school" (`PowerCasting.DescribeCost`).
- A seeded `{M}` spell is castable now (`PowerCasting.NotYet` never refused a pool cost): the tests cast the seeded
  "Basic damage" end to end from the seed, its `{M}` paid from the school chosen. It is a full-round attack, cast as
  any full-round cast is ("Built (stage 10c)"), no step faster needed.
- **Since stage 12:** the NPC agent's cast tool (`activate_power`, `counter_power` and `take_step`'s `anySchool`)
  passes the school the agent named; what it doesn't name follows the no-choice rules above.
- **Since stage 10c:** decision 51's "the color paid can set what the spell does (its damage type)" is built (the
  school paid for `{M}` sets the damage type, "Built (stage 10c)"), and the 36 seeded attacks, areas and chains that
  take a full round or longer are cast as any full-round cast is — no step faster needed.

## Built (stage 10c): full-round power attacks and the color's damage type

Decisions 37, 51 and 61, and the two limits the seeded set had been waiting on: a power that takes a full round or
longer can now be an attack, an area, a chain or a place, cast as any full-round cast is; and the color paid for
`{M}` can set the spell's damage type. The foundation rule holds throughout: the completion runs the cast-now path's
own code, extracted into shared helpers, never a second copy of it.

- **Full-round power attacks, areas, chains and places:** the casting time is no limit. `PowerCasting.AttackRefusal`
  no longer refuses an attack, an area or a chain that takes a full round or longer, and `CastOnPlaceAsync` no longer
  refuses such a place; every other refusal stands (an attack on its caster, a subtle attack, ...). A power that takes
  a full round or longer is cast as every full-round cast is (`CastOnCasterAsync`'s `rounds > 0` branch,
  `FullRoundActionKind.Cast`, `CastPayload`): everything is checked when it starts (the target at the table, alive,
  seen, the map's refusal, the effect, the pools, `AnySchool`) and everything but the pump is paid then, and the line
  reads "X begins casting P on T (a full round): it lands when the casting completes." Casting a step down the
  casting-time ladder (+1 TV a step, decision 37) stays an option, no longer a necessity. `CastPayload` carries what
  the completion needs that it doesn't have yet - an area's or place's aim (the same inputs the cast-now path plans
  from, stored only when the start planned on a map: without one the completion takes its no-aim
  branch, the cast reaching the targets it named even if a map goes up since), a chain's picked targets in order,
  the any-school choice actually paid, the table the cast started at - the whole completion runs at it, wherever
  the caster is listed by then (a caster can be listed at more than one table): the attack's exchange, the area's
  and the chain's re-planned targets, the place's region and its clock - the caster off it by the completion being
  told to the GM, as when the caster left the table - and whether the cast started with staff rights and at which
  table it started (the staff rights are scoped to that table) - as new optional properties, so stored casts stay
  readable.
- **Completing it** (`PowerCastResolver.CompleteAsync`, run by `FullRoundActionCompleter` from the time system and
  solo play): rolled as now, a failure's penalty as now. On a success the cast-now path's own work runs once the time
  system's save commits, as a server-made principal for the cast's completion - `ThreaPrincipal.ForCastCompletion`,
  a principal for a cast's completion, for its caster, made only by the time system's completion (the time system
  runs as the server, not as the player). It is the one principal `AccessChecks.IsTableMemberAsync` reads as a member
  of the table the cast started at only - the one its claim carries (`ThreaPrincipal.CastTableClaim`), never another
  table the caster is listed at by then - a plain `ThreaPrincipal.ForCharacter` is not, it reads and changes its one
  character only - reading the map the cast reads and starting the cast's exchanges as the caster. The completion's
  map reads run in the time system's own flow and unit of work - its batch holds the write lock up front, and a
  second connection (a new scope, a suppressed flow) would wait on it until SQLITE_BUSY - with the rights the cast
  started with passed to them explicitly: the `MapQueries` methods the completion uses take the caller the read is
  made for (`asUser`), which their access checks (`AccessChecks.IsTableMemberAsync`, `SeesAllAsync`) read instead of
  the shared context's user - the shared `ApplicationContext`'s user is never swapped (in Blazor that would push the
  auth state to the GM's circuit, and any concurrent portal call would run as the caster). The caster's own token is
  its own to the completion principal too (`MapQueries.PostureOfAsync`: `ThreaPrincipal.ActingOnCharacterId` is the
  caller's own token to it, only for the completion principal, which carries no PlayerId claim) - a chain's re-plan
  reads a hidden caster's own posture as the caster itself reads it. The rights are the
  same completion principal, carrying the staff rights the cast started with - this table's own GM's (by the
  player's id, read as `MapQueries.SeesAllAsync` reads them, which `PowerCastingService.StartedWithStaff` reuses
  rather than a GameMaster role anywhere) or its NPC agent's - scoped to the table the cast started at
  (`CastPayload.StaffTableId`, `ThreaPrincipal.ServerStaffTableId`): they read that table's map with them, and no
  token of any other, so a hidden NPC the cast reaches stays a target it reaches. One rule at both ends:
  the start reads them the same way - the cast's target check (`PowerCastStarter.CheckTargetAtTableAsync`, shared by
  the cast now, the area's and the chain's named targets and the agent's pre-check) and the chain's picking
  (`PickTargetsAsync`) ask `MapQueries.SeesAllAsync` rather than a role anywhere, so a GameMaster-role user playing
  at another's table can neither name a hidden NPC nor start a cast with the rights: what the start accepts the
  completion keeps, and the completion's re-plan reads them the table-scoped way too (`ReplanManyAsync`: the staff
  claim scoped to the table, or the table's NPC agent - never a GameMaster role anywhere. The
  post-commit work runs in a scope of its own, apart from the caller's flow (the scope that
  made the cast may be disposed by then): the cast's exchanges run as the completion's principal, and a place's
  trigger dispatch as the ambient the time system had - the time system's own user, with its rights - so work that
  loads and saves characters through the data portal is authorized, not anonymously - and a failure is logged and
  told to the GM on the table's GM-only channel, never thrown into the committed save or left unobserved - not even
  by the failure line's own telling, which is logged when it fails (the post-commit work never throws into the
  fire-and-forget task). The failure line covers only what the work hadn't started by then: an area's or a chain's
  names only the targets it hadn't dealt with (never one a failed start already reported), and when every target was
  dealt with by then the failure is the follow-up's own and the line says only that a follow-up note failed - never
  a by-hand request for a cast that started. It runs
  asynchronously, after the commit: the completion's exchanges, offers and the place's start follow the time system's
  save the way the cast-now path's follow its own save, and nothing waits for them - a following round's batch can run
  before they exist, and an exchange reads the characters as stored when it starts. Solo play runs its completion and
  its save inside one unit of work the same way - the rounds' processing and the save after them, as the time system
  runs a batch - so there too the exchanges, offers and the place's start follow the save, never preceding it. An effect deleted or taken out of
  use since the cast started refuses the completion as the cast-now path refuses such a cast when it starts - "its
  effect has been deleted: nothing happens", no exchange or region started - and the attack's, the area's and the
  place's notes ask the GM to resolve the cast by hand. A sustained power whose
  completion is refused drops its concentration, and the parts - the pump paid - stay in the line:
  - **A single-target attack:** the target is re-checked (gone, dead, the map now out of its reach or sight, or -
    for a cast that started without the staff rights - now an NPC the players aren't shown, as a chain's links and
    the start's target check treat one: "nothing happens", the line not naming the NPC and the GM-only note doing
    it, the parts - the pump paid - staying in the line) - the refusal read as the cast-now path's, with the time
    system's own ambient user, and when the ambient can't read the map, as the cast started reading it - and a cast
    that started without the staff rights is never told of a token the players aren't shown the refusal's distance or
    position: when the cast's own facts say the target isn't known or seen by the caster's side, the ambient read
    decides only that it is refused, and the text is the cast's own facts' where they say anything and the generic
    "can't be seen" wording where they say nothing - then the
    targeted exchange is started exactly as
    the cast-now path builds it (AV the roll's
    total, the damage bonus with X plus the pump, the effect, the duration points, the reach, the sustain link, and
    the map facts read at completion with the cast's own rights - the range, the cover and the sight between the
    two as the caster's side sees them, never the ambient caller's - riding it, as the cast-now path's do) - the
    builder is shared (`PowerCastingService.AttackData`, started through
    `PowerCastStarter`). If it can't be started, the line asks the GM to resolve it by hand, as the cast-now path
    does - the GM's only when the cast-now path would keep it off the players' (a hidden caster, a subtle cast, or
    a target the players aren't shown).
  - **An area or a chain:** re-planned from the map **now** with the stored aim, read as the cast started reading it
    (with the staff rights when the cast started with them, so a hidden NPC it reaches stays a target it reaches -
    `PowerCastStarter.ReplanManyAsync`: who is in the area now; a chain's stored targets kept in order while each is
    still a valid next link - at the table, alive, seen by the caster as the cast picked them (the same rule
    `PickTargetsAsync` uses, staff rights seeing all - and for a cast without them, an NPC the players aren't shown
    ending the chain there too, as `CheckTargetAtTableAsync` would have refused one when the cast picked it; at the
    table and alive read as `CheckTargetAtTableAsync` reads them - the roster and the stored row - for every id, so
    one missing from the characters the time system loaded is no link's end), the
    first within range and each next within a jump with a line between them - the chain ending at the first that
    isn't). An area or a chain that started without a map stored no aim (it named its targets then - the aim is
    stored only when the start planned on a map and so are the named targets: an area the start
    planned on a map stores none, even when the request named some): the completion
    does not re-plan it on a map that may have gone up since - there is no aim to plan from - it reaches the stored
    targets, each still at the table and alive. Then per target what `StartManyAsync` does (the
    exchanges, the offers, the map effect's playback; the by-hand notes of targets the players are shown on the
    players' line only as the cast's own would be - a hidden caster's or a subtle cast's are the GM's only, and the
    hidden targets' are split onto the GM's line as `StartManyAsync` does). A map effect's playback that fails is
    caught on its own - logged, the GM told the area's (or the chain's) map effect couldn't be shown - so the
    exchanges it follows are never taken down with it nor reported as unreached; a failure the post-commit work
    still reports names only the targets it hadn't dealt with by then (what each target's exchange or offer came
    to is said per target as it is dealt with - started, or reported as one that couldn't be - never twice), and when
    every target was dealt with by then says only that a follow-up note failed - never asking to resolve a cast that
    started by hand. No one in the area now: "completes, but
    no one is in the area" - and a GM-only line goes with it: resolve the cast by hand (AV, SV, what it does), as
    the place's no-map note does, with the real reason: the aim was there but the map was taken
    down before the completion and the cast stored no targets to fall back on, or the cast
    stored no aim and none of its named targets can be reached now - the last case the players' line itself says
    "none of its targets can be reached", not "no one is in the area". An area whose aim isn't there anymore to plan
    from - out of range now, the aimed character gone - says why in its line ("..., but <refusal> Nothing
    happens.") and tells the GM to resolve the cast by hand, dropping the sustain, as the place's refused aim does
   .
  - **A place:** the region is drawn at completion as `CastOnPlaceAsync`'s success path does, re-validating the aim
    now (in range and sight; refused when it isn't there anymore, "nothing happens" - the line says why and a GM
    note tells the GM to resolve the cast by hand, the reason, the AV, the SV and what the place does, as the
    area's refusal does, and likewise when the cast's effect has been deleted since it started), re-checking the
    cast-now path's own start check - a
    sustained place whose effect template has no duration of its own, the GM having taken it out while the casting
    was going, is refused: the effect would outlast the place, the concentration drops, and the GM is told to give
    the effect a duration or apply the cast by hand - and sharing its code - the line and the GM's notes naming
    its effect, as the cast-now path's do; it ends on the moment it completes, timed never ahead of the table's
    clock, which ends it - the table the cast started at's time as it stands at completion
    for an ordinary advance - a caster's clock can run ahead of it - but the character's clock as the time system
    advances it round by round for a completion inside a time skip, the table's clock being already at the skip's
    end by then; the trigger's damage is the resolved type (`PowerPlaces.Draw`'s
    `dealtDamageType`); its post-commit start's trigger dispatch runs as the ambient the time system had, as the
    scene triggers do for whoever fires them and as the cast-now path runs it as the caller - not as the completion's
    principal for the caster, which reaches the caster alone - so the trigger acts on whoever is inside through the
    data portal. A place that started without a map stored no aim: a map that went up since gives it nothing to be
    drawn at, and a GM note tells the GM to apply the cast by hand, never a silent "Nothing happens". A subtle
    place's completion carries the players' "seen" line the cast-now place path builds (`PlayersMessage = seen`),
    in the drawn branch and the no-map and no-aim branches alike: what the place does, without its caster.
    And a failure of the draw at completion - or of the table read its clock comes from - is caught whatever it
    is: the rule's own `InvalidOperationException` (no scene up, the shape has no area on the map, the scene is
    full) has the line say it couldn't be drawn and why, and any other failure leaves the line saying it couldn't
    be drawn, the exception logged and never its text; both drop the concentration, keep the parts - the pump
    paid - in the line, and tell the GM to apply the cast by hand, for the time system catches each character's
    completion and commits the batch whatever it throws, so nothing rolls back. No half-drawn region is left
    either: the draw saves the region last, after the reads that can fail, so a failing read leaves nothing
    saved - a region with live triggers is never left without its start.
  The shared code is extracted into `PowerCastStarter` (picking and re-planning the targets, starting the exchange
  and the offers) and used by the cast-now and the completion path alike - no duplicate code paths.
- **The color paid for `{M}` sets the damage type (decision 51):** `MagicSchoolDefinition.DamageType` - a nullable
  string holding a `GameMechanics.Combat.DamageType` name (Bashing, Cutting, Piercing, Projectile, Energy); null is
  "the spell's own". When a power that deals SV damage (`Outcome.DamageType` set) costs `mana:any`, the school that
  actually paid decides: that school's `DamageType` when it sets one, else the power's own
  (`PowerCasting.DamageTypeFor`, the one helper, used everywhere the cast's damage type is read - the single attack's
  `PowerAttackData`, each area or chain target's exchange, a place's trigger damage, the cast-now and the completion
  paths, the paid school carried in `CastPayload.AnySchool`). The line names the color when it decided the type -
  the single attack's and the area's and the chain's, cast now and at completion, as the place's line does
  (`PowerCasting.DamageColorPhrase`, "Piercing damage (life's color)", from `DamageColorNote`'s "life's color") - and
  the area's and the chain's only when the cast reaches someone: with no one reached there is nothing the color
  decided for (the single attack always has its one target).
  A completion whose schools read fails falls back to the power's own damage type (logged, never thrown into the
  committed save, which would roll the round's batch back), and the cast-now path's read is the same guarded one
  (`PowerCastResolver.SchoolsForColorAsync`), read only when the power sets a damage type and the cast paid
  any-school mana. An inactive school's color sets nothing
  (the power's own type stands, as the screens - which list the active schools only - read it). Powers without
  `mana:any` are unchanged, and an item's power can't have `mana:any` (already refused, stage 10b).
- **The school's damage type is set and edited:** `MagicSchoolDefinitionEdit.DamageType`, ruled null or one of the
  game's five `DamageType` names (`DamageTypeNames.IsKnown`: case-insensitive, and nothing else - no synonyms, no
  enum's numeric value; the edit stores the canonical name, `Energy`, not `energy`, and whitespace is stored null -
  "the spell's own", never the whitespace itself); the GM's school editor has a "Damage type of its color" select
  ("(the spell's own)" plus the five types), and the school list shows it when one is set. **(default)** Migration 34
  (`SchemaInitializer.AddSchoolDamageTypes`) sets the five core schools' stored JSON only where the property is
  absent (`json_set` where `json_type(Json, '$.DamageType') IS NULL` - SQL NULL only when the key is missing, so the
  GM's own value wins; the editor stores "the spell's own" (null) as the absent key, never an explicit null, so a
  school without a value gets the default again on a re-run - migration 34 runs once per database): fire
  Energy, water Energy, light Energy, life Piercing - each the majority damage type of that school's seeded starter
  spells. Migration 2's seed stays as it was - a released migration's seed is never changed:
  `MagicSchoolDal.GetHardcodedSchools` sets no DamageType, and `DamageType` is not stored (the key absent) when
  null - migration 34 runs after it on every database, new ones included, so a fresh database gets the defaults
  here.
- **The screens:** the Magic tab's cast screen no longer shows a full-round attack, area, chain or place as "not
  castable yet" or forces a faster step (the "Faster by" select is the option it always was, defaulting to the full
  round); where the any-school choice is shown it says what damage type each choice gives when the power deals damage
  ("Life - Piercing damage") - the schools' infos read when a power that asks any-school mana is picked (not on
  every parameter set, so a pick loads them once; a failed read left to be retried, not cached as none), read
  before the screen is set to the picked power and a pick another power supersedes bailing out of its awaits
  rather than leave one power's screen and another's fields behind, the ids
  compared as `PowerCasting.DamageTypeFor` compares them (case-insensitive), and only the active schools' colors
  the caster could pay the `mana:any` cost from listed - the any-school choice's own list
  (`PowerCasting.AnySchoolPools`), a school whose pool can't hold what it would pay not being a choice, so its
  color says nothing; the NPC agent's `get_npc` power list carries it too (`AgentPower.AnySchoolDamage`: those
  schools only, the schools read once and only when a power needs it), a schools read failing leaving the powers
  without their any-school colors rather than failing the sheet.
- **Tests:** `PowerFullRoundTests` - a full-round attack starts paid and completes into an exchange with the right AV
  and damage; a target dead or moved out of reach by completion gets nothing; a failed completion gives the fail
  penalty; a full-round area hits whoever is in it at completion (not at start); a full-round chain drops a link that
  is no longer valid; a full-round place is drawn at completion; the faster-step option still works; a `mana:any`
  attack paid with a school that sets a DamageType deals that type, one without keeps the power's own; the school
  edit rule rejects a bad name; migration 34 sets the defaults only where absent and is idempotent; the cast
  completion principal counts as a table member and a plain server-made principal does
  not. And the first code review's findings: the
  completion's map read runs as the cast with the shared context's user never swapped; a sustained full-round place
  whose aim is refused at completion leaves no concentration and keeps the pump paid in the line; the attack's
  exchange carries the map facts read at completion; the completion works from a scope of its own; a GM's NPC
  full-round area hits a hidden NPC in the area at completion, as it would cast now; and the agent's any-school list
  shows only the active schools. The second code review's findings: a hidden caster's or a hidden target's by-hand
  note is the GM's only (single attack and area, the hidden targets' split as `StartManyAsync` does); a full-round
  damage place on the caster's own square damages them at completion, its trigger running as the completion's
  principal and not anonymously; a chain link the caster can't see at completion ends the chain there; an inactive
  school's color sets nothing; `DamageTypeNames.IsKnown` is the five names only and the school edit stores the
  canonical name; and a sustained place whose region can't be drawn keeps its sustain note in the line. The fourth
  code review's findings: a completion whose map read hits a vision-cache miss completes promptly inside the time
  system's unit of work (the reads run in its flow and unit, the cast's rights passed to them explicitly, never a
  second connection waiting on the batch's write lock); an area whose map was taken down before the completion, with
  no stored targets to fall back on, tells the GM to resolve it by hand; a caster off every table by completion gets
  no "defends" in the line; and a full-round place's sustained concentration names "a place". The fifth code
  review's findings: a sustained full-round place re-checks its effect's duration at completion - the duration gone
  while the casting was going, the completion is refused, the concentration drops and the GM is told; and a deleted
  effect refuses the attack's and the area's completion as the cast-now path refuses it at start (no exchange, the
  GM resolves the cast by hand). The sixth code review's findings: an area that started without a map still reaches
  its named targets when the table gets a map before the completion, and a place with no stored aim is told to the
  GM to apply by hand; a GameMaster-role user playing at another's table casts without the staff rights, which are
  this table's GM's (by the player's id) or its agent's; a schools read failing at completion is
  caught - the completion never throws into the round, the schools falling back to the power's own damage type
  (a place's draw failing at completion is caught as a GM by-hand note whatever the failure - the twelfth
  review's, below); a player's chain ends at an NPC hidden since the cast; the color that
  decided the type is named in the attack's, area's and chain's lines, cast now and at completion; and the
  any-school hints list only the schools the caster can pay from. The seventh code review's findings: a
  single-target attack's completion drops an NPC the GM hid while the casting was going, for a cast without the
  staff rights - the line not naming it, the GM-only note doing it, the parts staying in the line; the start's
  target check reads the staff rights as this table's rule (one rule at both ends), so a GameMaster-role user
  playing at another's table can't name a hidden NPC, cast now or full round; a subtle place's completion gives
  the players the seen line in the drawn, no-map and no-aim branches; the school edit stores null for a whitespace
  damage type; and the completion principal reads the caster's own token as its own. The eighth code review's
  findings: an area's aim refused at completion says why in the line and tells the GM to resolve the cast by hand,
  dropping the sustain, as the place's refused aim does; an area's, chain's and place's aim is stored only when the
  start planned on a map, so an area started without a map reaches its named targets even when a map goes up since;
  the no-aim branch's by-hand note says none of the named targets can be reached now, not "there's no battle map
  up"; a fresh database gets the five core schools' damage-type defaults from migration 34 (migration 2's seed
  stays as it was, and `DamageType` is not stored when null); and the re-plan's staff rights read the table-scoped
  rule only, never a role. The ninth code review's findings: a full-round place ends on the table's clock as it
  stands at completion, not on the caster's clock running ahead of it; an area whose start planned on a map stores
  no named targets even when the request named some, so with the map taken down before the completion the GM is
  told to resolve it by hand and no exchange starts on the caster or an ally outside; a place refused at completion
  - its aim gone, or its effect deleted - tells the GM to resolve it by hand, as the attack's and the area's
  completions do; the no-aim area's players' line says none of its targets can be reached; and migration 34's note
  says the editor stores "the spell's own" as the absent key, so a school without a value gets the default again
  on a re-run (the explicit-null test is gone - the editor never stores one). The tenth review's findings: a
  place completing inside a time skip ends at the moment it completes plus its duration (the character's clock as
  the time system advances it round by round, the table's clock being already at the skip's end by then), while a
  one-round advance with the caster's clock ahead of the table's still ends it on the table's clock; a map
  effect's playback that fails leaves the exchanges it started reported as started, the GM told the area's map
  effect couldn't be shown, and the started ones never reported as unreached; and the agent's powers list
  survives the schools' read failing (the powers come without their any-school colors). The eleventh review's
  findings: a player's full-round attack's exchange carries the map facts the caster's side sees, read with the
  cast's own rights and not the ambient caller's (the refusal stays the ambient's); a place's draw failing at
  completion is caught as a GM by-hand note whatever the failure (the twelfth review's, below: the time system
  commits the batch whatever a completion throws, and the draw saves the region last so no half-drawn region is
  left); the cast-now path's schools read is the completion's guarded one, read only when the power sets a
  damage type and the cast paid any-school mana (a `mana:any` healing cast standing when the schools' read throws);
  a target whose start failed leaves the post-commit work's unreached list, never named twice; a chain link missing
  from the characters the time system loaded is checked by the table's roster and the stored row, no end of the
  chain; and `PowerCastResolver` no longer takes the `ExchangePayments` it never used. The twelfth review's
  findings: every failure of a place's draw at completion is handled there - a failure no rule's own caught as
  the rule's own is, the time system committing the batch whatever a completion throws so nothing rolls back:
  no half-drawn region (the draw saving the region last, after the reads that can fail), no sustain left, the
  GM told to apply the cast by hand, and the table read the place's clock comes from caught too; a caster listed
  at two tables completing at the table the cast started at - the one the payload stores - not the first one
  listed; and the map facts read at completion logged when the read fails, as the other completion reads are.
  The fourteenth review's findings: solo play runs its rounds' processing and the save inside one unit of work, so a
  completing cast's exchange starts only after the caster is saved (`SoloPlay_FullRoundCastCompleting_TheExchangeStartsOnlyAfterTheCasterIsSaved`:
  as the exchange starts, the stored character already carries the completion); the area's and the chain's
  post-commit failure line asks to resolve the cast by hand only for the targets it hadn't dealt with, saying only
  that a follow-up note failed when every target was dealt with; the post-commit work's failure line is never thrown
  into the fire-and-forget task (its own telling logged when it fails); the damage-color phrase stands in the area's
  and the chain's lines only when the cast reaches someone, cast now and at completion; the completion principal's
  table membership is scoped to the cast's table - the claim it carries - never another table the caster is listed at
  (`IsTableMember_TheCastCompletionPrincipal_IsAMemberForTheCastTableOnly`); the completion's range/sight refusal
  never states the distance or position of a token the players aren't shown - a cast without the staff rights, the
  cast's own facts saying the target isn't known or seen by the caster's side: the ambient read decides only that it
  is refused, the generic "can't be seen" wording standing
  (`Cast_FullRoundAttack_TargetHiddenFromPlayersByCompletion_TheRefusalStatesNoDistance`); and
  `MagicSchoolDal.GetHardcodedSchools`'s doc comment says migration 34 sets the five core schools' defaults.
  The seeded "Basic damage" is cast end to end from the seed without a faster step (`StarterSpellsTests`).

## Built (stage 11): suppression by tag

Suppression by tag, outside sources cut off, and dispel ("The shared model" → "Suppression", decisions 12 and 23):
an effect remembers the power that put it on, a tag suppressed on a character pauses what carries it, and a dispel
power removes the effects its tags name. The screens with it: the effect form's and the skill editor's new boxes,
the effects lists' "(suppressed)", and the refusals where a suppressed power is activated.

- **Effects remember what put them on:** `EffectState.PowerTags` and `EffectState.PowerSources` (lists, null when
  none) record the power's tags (`PowerTags`) and the outside sources its cost drew on (`source:<id>` costs) in the
  effect's state — set where effects are made from a power: `PowerEffects.Create` (a cast, a ritual's landing, a
  reaction's outcome, an area's or chain's, an attack's hit, an accepted offer), `ItemPowers.StampPower` (an item
  power switched on or used, an enchantment's — its bound effect carries the power's tags), and the GM's
  `EffectSetter.ApplyTemplateAsync` (a place's trigger, from `MapRegionPowerDto.PowerTags`/`PowerSources` the cast
  carried). **(default)** An effect stored before this stage, or put on by something that isn't a power (a GM's
  template, an item effect without power settings, a drug), has no tags and is never suppressed or dispelled by tag.
- **What suppresses:** `EffectState.Suppresses` — an effect template suppresses tags on the character it is on (an
  anti-magic condition's `magical`, a null field's `psionic`, an EMP's `powered`), beside `BlocksRequirements`
  (stage 3c's model: the GM's effect form loads/saves it, cleaned to known tags like `PowerRequirementNames.Clean`).
  **(default)** A field is a place: an anti-magic field, null field or EMP zone is a stage 7 place (or a battle map
  region trigger) whose effect template suppresses the tag — whoever is inside has the effect and is suppressed;
  no second area mechanic is built.
- **`PowerSuppression`** (static): `SuppressedTags(character)` (the union of `Suppresses` over its active effects,
  whether or not those effects are themselves suppressed), `IsSuppressed(character, tags, sourceIds)` (any tag
  suppressed, or any source cut off for the character: the table's cut-off or the character's own,
  `CharacterEdit.IsCutOffFrom`), `Refusal(character, name, power, sourceName?)` ("Fire bolt is magical, and magic is
  suppressed here (Anti-magic field)." / "Fire bolt draws on Solara, which is cut off here." at the table's cut-off,
  "Fire bolt draws on Solara, which is cut off from this character." for the character's own — as
  `PowerSources.SpendRefusal` says it: the source by its display name where the character or the cast knows one
  (`CharacterEdit.TableSource`, the sources the cast already loads), the id only when no name is known), and
  `IsEffectSuppressed(character, effect)`. **(default)** A suppressor
  always suppresses: the suppressed tags are the union in one pass — no fixed point, no cycles, stable whatever
  else the character has (so two effects that suppress each other's tags both suppress, and both are paused).
  An effect is suppressed by a tag another effect suppresses — its own suppression of a tag it carries doesn't
  count against it, but another effect's does (an anti-magic shell inside another anti-magic field is suppressed;
  alone it isn't). The set (tags and cut-off sources) is cached on the character's effect list and read by every
  `EffectRecord.IsSuppressed`, invalidated whenever the effects, the clock or the source cut-offs change; nothing
  is stored — restoring a source or a cut-off ending un-suppresses on the next read.
- **Suppressed powers can't be activated** (`PowerSuppression.Refusal`, before anything is paid): a cast
  (`PowerCasting.Refusal`, so the Magic tab's reason shows it), a reaction and a counter
  (`PowerCasting.ReactionRefusal`), a full-round cast completing (it fails as a broken casting would: nothing paid
  back), a ritual's begin and each ritual/enchanting step (the step's power, `ExtendedActionService`), an item
  power switched on, used, or set off by a trigger (`ItemActivationService`; a trigger logs as one that can't fire
  is), an enchanted item's use. **(default)** A power with no tags is never suppressed (only a source cut-off can
  stop it).
- **Lasting effects pause while suppressed:** `EffectRecord.IsSuppressed` (computed from the character) gates every
  reader — attribute/skill/AS modifiers, light, vision, blocked requirements (`PowerOptions.Blocked`), per-tick
  damage and healing (`EffectList.EndOfRound` doesn't run a suppressed effect's tick) — and the battle map's
  tokens: a token's lights and vision come from SQL over the stored effects, so `SceneTokenSuppression` rebuilds
  them with suppression wherever the scene's tokens are read (`SceneView`, `MapQueries`, `NpcMapQueries`,
  `SceneTriggers`, `MapSearch`), so the map matches the sheet. The DTO overloads `EffectLights.On`/`EffectVision.On`
  apply the rule over the stored rows too (the character's own cut-offs and the table's source states with them,
  through `PowerSuppression.Compute` — the one rule, read by the effect list and the DTO overloads alike), and the
  character's save compares like with like (the lights and vision as stored carry the suppression the stored rows
  carry), so every save while a light is suppressed sees no change; a source cut off or restored for a table or a
  character publishes the `VisionChanged` the light/vision change needs, as the save does. A suppressed effect still
  loses everything else; its own suppression of a tag it carries is the only exemption it has. **(default)** An
  expired effect suppresses nothing and reads as not suppressed: its clock runs out like any effect's, as
  `EffectLights.On`/`EffectVision.On` read expired effects. **(default)** A suppressor always suppresses, whether
  or not it is itself suppressed: so two effects that suppress each other's tags both suppress, and both are
  paused. **(default)** Its clock keeps running: a suppressed effect still expires
  on time (suppression is not a freeze), and a sustained power's concentration and an item power's drain keep going
  (the caster chose to keep it up). **(default)** An effect is exempt only from its OWN suppression: alone, an
  anti-magic shell that is itself a spell still works (its own tags include what it suppresses); inside another
  anti-magic field it is suppressed like anything else magical. This closes stage 2d's gap: cutting a source off
  pauses effects already running from it.
- **Places:** a place power whose region's effect is suppressed for a character who enters still puts its effect on
  them (it is just suppressed); **(default)** the place itself is not switched off.
- **Dispel:** `PowerOutcome.DispelTags` (`PowerSettingsEdit` carries it and rules they are known tags) — a power
  that removes effects with those tags from its targets when it lands (Self/Other, an attack's hit, an area's or
  chain's targets, an accepted offer per stage 5c), through `PowerDispel.RemoveTagged`: every effect on the target
  with any of the tags goes, suppressed or not, each removal ending what it is linked to as removing it by hand
  does (a caster's sustaining concentration ends — without an interruption penalty, a dispel not being an
  interruption; an item power's switched-on effect switches off and writes back its drain, `ItemPowers.Ended`),
  logged ("Dispel removes Haste from Bo."). A sustained effect on a character it isn't on: its caster's
  concentration ends too when the caster is loaded in the same unit of work; else the GM is told ("<caster> still
  sustains <effect>, which was dispelled: end it."), as a sustained power's "nothing to sustain" is. Effects with
  no tags stay. No roll per effect: the cast's own roll (and the target's resistance, stage 5b, if the power has
  one) decides. It may also put on an effect template as usual — what it removes goes first, so the effect it
  puts on stays whatever its tags are (a cast's landing and an attack's hit alike). **(default)** Dispel doesn't
  end a place (the GM ends it) and doesn't remove an enchantment from an item.
- **Where:** the effect form's "Blocks casting's" boxes have their neighbour, "Suppresses" - one checkbox per tag
  (`EffectFormFields`, so the `/gamemaster/effects` template library and the GM's effect form on a character both
  own it); the skill editor's power section's outcome has "Dispels" - one checkbox per tag (`PowerSettingsEditor`,
  `PowerSettingsEdit.SetDispelTag`). A suppressed effect shows "(suppressed)" - muted, its
  title the reason, `PowerSuppression.SuppressionReason` (the tag suppressed by which effect, or the source cut
  off): the Play page's Active Effects (`TabStatus`) and header icons (`PlayView.EffectTooltip`), the GM's
  character modal's effects card (`CharacterDetailGmActions`, which also shows an effect's tags as small badges)
  and `EffectManagementModal` (its tags there too). The Magic tab's cast list disables a suppressed power's Cast
  and Begin ritual buttons with the reason as their title (the cast screen's refusal flows from
  `PowerCasting.Refusal`); the implant screen disables a suppressed item power's Activate button the same way, and
  marks one that is on "(suppressed)" (`ActivateImplantMode`; the inventory's Use and the switch screens' refusals
  flow from `ItemActivationService.RefusalAsync`).
- **Since stage 12:** the NPC agent's own powers: its casts go through `PowerCasting.Refusal`, so a suppressed power is
  refused with the reason (`get_npc`'s `Powers` carry `NotCastableNow` when a power can't be cast now; its effect list
  already carries the reason an effect is suppressed, `AgentEffect.Suppressed`).
- **Not yet:** freezing a suppressed effect's clock; ending a place by dispel.

## Built (stage 12): NPC agents use powers

An NPC agent (design/NPC_AGENT_MCP.md "7. Powers") uses powers the way a player does — through the same services, as
GM-approved proposals like `attack`. There is no second casting path: `activate_power` casts through
`PowerCastingService.CastAsync`, `counter_power` through `PowerCounterService.CounterAsync`, `recover_pool` through
`ManaGatheringService.StartAsync`, and `join_extended_action` / `take_step` through `ExtendedActionService.JoinAsync` /
`TakeStepAsync`. A ritual power is never cast: it is begun as an extended action
(`ExtendedActionService.BeginRitualAsync`, the caster joining at once), its steps pouring the power in.

- **What the agent sees** (`NpcAgentView`): `get_npc` lists the NPC's powers (`PowerCasting.Powers`/`Find`: name,
  school(s), cost in words (`PowerCasting.DescribeCost`), the check (`DescribeCheck`), reach (`DescribeReach`), damage,
  healing, dispel tags, `Ritual`, and `NotCastableNow` when it can't be cast now), its items' pools (`ItemPools.Of`,
  built in one place, `AgentItemPool.From`, with how each recharges - `Recharge`, `RechargeSource`) and the powers it
  can counter now (`PowerCounterService.CounterableAsync`), and the outside sources it can draw on (`Sources`: name,
  limit left, cut off, `Recharge`: how the table's state recharges it, `DrawnBy`: what of the NPC's draws on it -
  its own powers' costs, its items' powers' costs and its items' pools' recharge, all collected); `get_table_state`
  lists the table's running extended actions (`ExtendedActionService.GetForTableAsync`); `get_pending_attacks` lists
  the instants the NPC can cast as the defense now (`DefenseOptions.Reactions`); `get_inventory` lists each item's
  pools and `PowerCost` (what the item's power-setting effects cost, in words; `toggle_effect` and `use_item` pay
  them) and why an off toggle or the use would be refused now (`NotNow`, `UseNotNow`).
  **(default)** The recharge wording ("1 every 10 min", "2 every 1 h from City grid": the amount every so long, in
  exact hours, minutes and seconds (`AgentItemPool.Every`), and the source's name when it recharges from one); the
  `DrawnBy` labels ("power: ...", "item power: <item> - <effect>", "recharge: <item> <pool>"), listing every item the
  NPC carries, equipped or not (`get_inventory`'s `NotNow` says when one can't be used now); `NotNow`/`UseNotNow`
  checked with `ItemActivationService.RefusalAsync`, without changing anything, and set only when both action costs
  (1 AP + 1 FAT and 2 AP) are refused, with the first's reason; a check that fails to read leaves them null.
  Not yet: `ItemPools`' amounts are worked out from time alone, so an item recharging from a limited source that
  ran dry can show more than it holds until the next advance settles it (the activation's check settles first).
- **The proposals** (kinds `Power`, `Counter`, `Gather` and `ExtendedStep`, in the GM's approval queue like every other
  NPC action, `NpcProposalsPanel`): the cast, with its summary ("Grax casts Fireball at (12, 7): X 2 from fire mana");
  the counter ("Grax counters Alia's Bolt on Bo with Shadowbolt"); the gathering; joining and stepping an extended
  action. On approval the state is fetched again, the refusals checked again with it, and the service run.
  **(default)** A cast, a counter or a gathering that can't be proposed now (a refusal: the pools, the action's cost,
  combat, the power not known) comes back at once as the tool's error, nothing queued for the GM — as `attack`'s map
  refusals are (NPC_AGENT_MCP.md stage 6).
- **The cast** (`NpcAgentActions.ActivatePowerAsync`): a target, an area's or a place's aim (a spot, or a character's
  token), a chain's targets in order, the action's cost and boost, generic points (2 AP, 1 AP + 1 FAT or a school's
  mana), the one school's `{M}`, X and the pump (mana or FAT), Drive, skipping gestures, vocals or components, and
  faster steps — the same `CastRequest` the Magic tab builds (`PowerCasting.Refusal`/`ReactionRefusal` checked before
  the queue). A power attack's exchange is waited for, as an `attack`'s is; an offer to a target waits for the target's
  answer (stage 5c); an area's or a chain's exchanges are reported, not waited on.
- **A reaction** (stage 5e): `defend` with `defense "Power"` and the instant from `get_pending_attacks`' `Reactions`
  casts it as the defense, paid as its cast at lock-in, never refunded (`CombatService.GetDefenseCost` is null for it);
  `counter_power` counters an offer or a power attack's exchange (decision 33): paid and rolled whatever the roll, its
  total at least the countered cast's stopping it.
- **Gathering** (stage 2b): `recover_pool` starts `ManaGatheringService.StartAsync` out of combat, as a player's Gather
  does; the concentration runs until the mana is in, the pool is full, the FAT would run out, or the table's clock moves
  it (an action, an active defense or an attack breaks it; what came in stays).
- **Extended actions** (stages 8a, 8b): `join_extended_action` and `take_step` (a step's skill, cost and boost, skipped
  components, and for a ritual the power poured in — mana, FAT or an outside source, all or nothing); `activate_power`
  on a ritual power begins it. **(default)** Both extended-action proposals go through the GM's approval like every
  other NPC action.
- **The turn watcher** (`NpcTurnWatcher`): `wait_for_npc_turn` reports an NPC gathering mana (`Gathering`), an NPC
  holding an extended action's concentration (`ExtendedConcentration`) — both reported so the agent isn't surprised by
  what an NPC is doing, nothing to answer — and the GM's call for an NPC's step (`CalledStep`: answer with `take_step`,
  decision 29).
- **The agent acts for the GM** (as it does for the map and the proposals): the services see the agent's principal
  (`ThreaPrincipal.AgentTableId`), which may read and change the table's NPCs and sees the GM's view — hidden NPCs,
  hidden TVs and the GM's extended-action lines included (`PowerCounters.CandidatesAsync`,
  `PowerCastingService`'s hidden-target check, `ExtendedActionService`'s ritual and table reads). **(default)**

## Built (stage 13): the old magic code retired

Decision 20 ("Retire it once covered") is done. The old, unwired magic pipeline the powers stages replaced is gone,
and its tables go in migration 33. The live database had **0 rows** in every one of them (checked on the
2026-12-17 deploy backup), so no data is lost.

- **The code that went** (`GameMechanics`): `SpellCastingService`, `ManaManager`, the spell-effect pipeline
  (`ISpellEffect`, its spell effects, `SpellEffectFactory`), the spell resolvers (`Magic/Resolvers/*`),
  `EffectManager` and the effect rules only it used (`EffectCalculator`, `EffectModifierExtensions`), and the
  unwired `ActionResolver` (with the `SprintResolver` that was its only caller). The magic schools, mana skills and
  pools the powers stages built are untouched. Their tests went too (`MagicSystemTests`, `SpellEffectTests`,
  `SpellResolverTests`, `EffectsSystemTests`, `ActionResolverTests`); tests that covered live code were kept and
  rewritten against the live path. `SpecialActionResolver` still resolves special actions — its optional
  `EffectManager` (the old effect pipeline) is the only thing that went with it. Its removed public API: the
  constructor taking an `EffectManager`, `ResolveAndApplyAsync` and `ResolveWithTVAndApplyAsync` (the resolver
  keeps its `IDiceRoller` constructor and its `Resolve`/`ResolveWithTV` pair).
- **The DAL that went:** the interfaces, implementations, DTOs and DI registrations of the old magic data —
  `ISpellDefinitionDal`/`SpellDefinitionDal`/`SpellDefinition`, `IManaDal`/`ManaDal`/`CharacterMana`,
  `ILocationEffectDal`/`LocationEffectDal`/`SpellLocation` (and `LocationEffect`),
  `IEffectDefinitionDal`/`EffectDefinitionDal`/`EffectDefinition`, `ICharacterEffectDal`/`CharacterEffectDal`,
  `IItemEffectDal`/`ItemEffectDal`/`ItemEffect`, and the `EffectImpact`/`EffectImpactType`/`EffectTargetType`/
  `StackBehavior`/`MagicSchool`/`SpellType`/`SkillManaRequirement` DTOs only they used. The **`CharacterEffect` DTO
  stays** — the map reads it (`EffectLights.On`/`EffectVision.On`, `SceneDal`) — only its `Definition` navigation
  property (whose type went) is gone, and so is its `EffectDefinitionId` (nothing live read it; stored effect JSON
  with the key is ignored on load). The old effect rules (stacking, DoT ticks) lived only in
  `CharacterEffectDal`/`ItemEffectDal` and nothing live used them, so they went with those DALs; none had to move
  to `GameMechanics`.
- **Leftovers on live types:** `Skill.ManaRequirements` (and `SkillManaRequirement`) went — old stored skill JSON
  with the key is ignored on load (the serializer skips unknown members). `PowerOutcome.ResultTable` (not used; a
  stored value is ignored) went. **(default)** `ResultTableType`'s `SpellEffect` and `ManaRecovery` stay: the enum
  is stored (numeric values in a skill's `ResultTable`), and removing members could orphan them.
- **Migration 33** ("Retire the old magic tables"): `DROP TABLE IF EXISTS` for `SpellDefinitions`,
  `CharacterMana`, `SpellLocations`, `LocationEffects`, `EffectDefinitions`, `CharacterEffects` and `ItemEffects` —
  every table whose DAL is gone; nothing live reads `CharacterEffects`/`ItemEffects` (the SQL strings were checked).
  **(default)** They are dropped even if a row exists; before each drop the table's rows are counted (if the
  table exists), and a table that still holds rows is reported - the table and its count - as a warning through
  the database's logger. The base schema (migration 2)
  still creates them and is left as it was — a released migration is never changed — so a fresh database gets them
  created there and dropped in 33.
- **`ItemEffectDefinition.EffectDefinitionId`:** **(default)** it was to go if nothing live read it, but the GM's
  item-effect editor still reads and writes it (it keeps the effect template an item effect was made from), so it
  stays.

- **The docs:** `design/MAGIC_SYSTEM_IMPLEMENTATION.md` - **(default)** deleted; this page supersedes it, and the
  links to it (here, in PLAY_PAGE_IMPLEMENTATION_PLAN.md and PLAY_PAGE_DESIGN.md) now point to this page.
  `COMBAT_IMPLEMENTATION_PLAN.md` and `DATABASE_DESIGN.md` - which described the old pipeline and its tables as
  current - got a one-line note pointing here.

## Stages (one PR each)

Each stage leaves the app working, and each shared piece is built once and used by everything after it.

1. **Power settings.** The one settings type (colored and generic mana, speed); the skill editor's Power section
   (spells first); schools with their mana skills, and the fifth school (Dark) seeded; the schools list's
   Delete fixed. No activation yet. Alongside: the **draft starter spell list** (MtG's instants and sorceries as
   the model; a design doc for Rocky's review, not seeded yet).
2. **Pools.** The pool mechanic on characters (mana per school first), on items (fuel moved onto it; batteries,
   power cells, charges) and outside sources; gather and rest recovery; the Play page shows a character's pools
   (the Magic tab mock goes); NPC agents see them.
3. **Activation on yourself or someone else.** The one activation path (refusals, pay, check, boost and pump
   with Drive VIT-to-FAT, effect, healing, casting time, sustaining with its drain tier); **action options**
   (skipping requirements and shortening casting time down the ladder, +1 TV each; conditions that block a
   requirement; a subtle cast logged GM-only); casting spells; item toggle and use moved onto it with no change in
   how items play; item triggers (hurt, low health, combat starting). Logged at the table. Four PRs (decision 73):
   **3a casting (built)**, **3b powering and Drive (built)**, **3c action options (built)**, **3d items (built)**.
4. **Sockets (built).** The Skillwire generalized: hosts, socketable item types, what a socketed item passes through its
   host (effects, bonuses, granted skills, powers); gems and runes; the Skillwire moved onto it with no change in
   how chips play.
5. **Power attacks (built)** (5a attacks, 5b resistance, 5c the targets' answer, 5d the RV scales and 5e reactions). Through the targeted exchange, built like a weapon attack; SV damage through armor, or a
   named result table; on-hit effects; the map's facts. Instants as **reactions**: a spell as the defense in an
   exchange, and a counter in response to someone's spell (its casting broken or its effect stopped). The targets'
   dialog (decision 76): each target is told what a power puts on them and accepts it (or defends or resists).
6. **Area powers (built)** (6a areas, 6b chains, one PR: "Built (stage 6)"). Map area templates pick targets; one roll, each
   target defends or resists; map effects play. Chain-target powers too (Rocky asked 2026-12-15): a delivery that jumps
   from one target to the next, each target defending or resisting and told what lands on them as one target is (stages
   5b, 5c).
7. **Powers on a place (built)** ("Built (stage 7)"). Scene regions with triggers and effects, lasting a duration or the
   concentration.
8. **Extended actions.** Steps (with their action options), the running AV, opposition, the risk track for the GM, participants, per-step
   costs and components, ruined by any broken concentration, over game time; the GM's call for a step; rituals as
   powers activated this way. Two PRs, both built: **8a the mechanic** ("Built (stage 8a)"), **8b rituals as powers** ("Built (stage 8b)").
9. **Enchanting (built)** ("Built (stage 9)"). A ritual that binds a power and its pool into an item or a gem;
   moving a gem as its own extended action.
10. **Starter spells (built)** ("Built (stage 10)", "Built (stage 10b)"). The reviewed set, seeded per school; its `{M}` and X fail costs payable ("Built (stage 10b)").
11. **Suppression by tag (built)** ("Built (stage 11)"). Anti-magic, null fields, EMP; a source cut off; dispel.
    (Conditions that block a requirement come with stage 3.)
12. **NPC agents (built)** ("Built (stage 12)"). `activate_power` (a proposal like `attack`; covers spells and items —
    an item's powers through the agent's `toggle_effect` and `use_item`, with their pools and costs visible),
    `recover_pool`, and taking a step in an extended action.
13. **Retire the old magic code (built)** ("Built (stage 13)") with its tables in a migration, which also takes the
    effect rules out of the DAL.

Hacking, crafting projects and implant installation use the extended action when they're built; psionics or
prayers later are a pool kind, a skill category's Power section, their powers as data and only what is genuinely
theirs, and a test then proves a psionic power runs through the same path as a spell.
