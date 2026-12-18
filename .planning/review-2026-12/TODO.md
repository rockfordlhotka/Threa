# Threa review fix series: to-do (updated 2026-12-12)

Full review report: `architecture-review-2026-12-01.md` (not in the repo; kept locally in `S:\src\rdl\threa-review`). Repo: `S:\src\rdl\threa`
(rockfordlhotka/Threa, **public**).

## Start here (2026-12-12)

Main `a9d9f72` (#341, v0.8.0) is live; see "Deployed". Since the notes below were written (2026-12-05) the review
items were done by #255–#289 (UI rules out of the pages, theme selector #258, the component splits #260–#266,
`UserErrors` everywhere #284, one effect mechanic with chained effects #285, #208's linked effects #318), and the
battle map (stages 1–25) and called rolls were built on top.

**Left from the review**, in suggested order (one PR each):

1. **Messaging** (this file's update came with it): per-component leases on the circuit's shared
   `ITimeEventSubscriber` (a dialog or page letting go no longer stops the others), Play's `async void Dispose`
   → `DisposeAsync`, no subscriptions made by a page torn down while loading, a failing handler no longer drops
   its circuit or reaches the publisher, and the bus delivers one message at a time in publish order across its
   streams (`DeliveryQueue`, queue-drain: no publisher waits, so it can't deadlock). Not done, deliberately: Play reloads
   the table's roster on any character update (there's no table id on `CharacterUpdateMessage`, and a filter
   by the roster would miss a character just added to the table); harmless at one table.
2. **Threa.Client → Razor class library**: done (2026-12-12, #345). `Microsoft.NET.Sdk.Razor` with the
   ASP.NET Core framework reference; the WebAssembly packages, `Program.cs`, render mode and debugging are gone; the
   server sets `RequiresAspNetWebAssets=true` so blazor.web.js survives a restore from project files alone.
3. **Effect stacking and DoT ticks in the DAL** (`CharacterEffectDal`/`ItemEffectDal`): **done (stage 13).** Only the
   in-progress Magic/`EffectManager` code used them. Rocky decided 2026-12-12 (decision 20): retire the old magic code
   with its tables in its last stage (13) - design/POWERS.md "Built (stage 13)". Stage 13 removed those DALs and the
   stacking/DoT rules inside them; nothing live used the rules, so there was nothing to move to GameMechanics.
4. Page checks into the BOs: done (2026-12-12): attribute base at least 1 (`AttributeEdit` rule), skill level at
   least 0 (`SkillEdit` rule), standard skills never removed (`SkillAdvancement.IsStandard`, `RemoveFromTemplate`);
   the GM sheet reads the rules. **Left:** local (solo) attacks never apply attacker effects (can't tell a hit).
   **Data for Rocky:** four NPCs at the live table (Guard 1-3, Nevil 4, ids 16-19, spawned before the spawner
   copied `BaseValue`) are stored with every attribute's base 0 beside the right Value. They play correctly; editing
   or re-checking their attributes (species change, template from them) recalculates Value from base 0. A data
   fix (base = Value - species modifier where base is 0 and Value isn't) needs Rocky's OK.

Also open, not from the review: #293's battle map questions 25–33 and the "defaults taken" list.

## Earlier session notes (to 2026-12-05)

1. `cd S:\src\rdl\threa; git fetch origin` and check `gh pr list` (should be empty).
2. **Rocky 12-03: "do all 6"** = (a) concentration rules on the live path, then NPC parity: (b) skill/attribute checks,
   (c) rest + reload/unload, (d) medical, (e) equipment (draw/stow, equip/unequip), (f) implant/item activation. One PR each.
   Done: (a) **#233** `8cab686` concentration live; (b) **#234** `7b062db` use_skill + CombatService.UseSkill/CheckAttribute;
   (c) **#235** `b3c75e9` rest/reload/unload/get_ammo + CombatService.Rest + WeaponReloadService (plans from stored counts;
   MoveAmmoAsync after the payment is saved; Play page Reload/Unload/Rest use it; unloaded rounds fall back to the accepted ammo type).
   (d) **#236** `5d247d5` treat + CombatService.Treat/TreatmentRefusal + MedicalSkills.IsMedical (live medical skills aren't
   in the Medical category; Medical screen found none before) + treatment >= 1 round.
   Rocky answered 12-03 (yes/yes/yes/level 0): **#237** `03be653` treating another at the table heals via the healer's
   concentration; targeted Medical Action treats too (ApplyAttackerAftermath TreatmentNote, MedicalSvBonus); migration 6 =
   medical skills Medical category + rounds (first aid 10, tech 10, nurse 20, doctor 40, surgeon 100); no Focus = level 0.
   (Deployed 12-03 with migrations 2–6, see "Deployed".)
   (e) **#238** `dd960d0` equipment: Rocky 12-03 ruled IN COMBAT: hand slots (draw/stow/swap), jewelry and skill-chip slot/pull = an action
   (1 AP+1 FAT or 2 AP, ends concentration); armor/clothing/implants/other worn gear NOT allowed in combat; free out of combat; agents
   may do implants like players. `EquipmentRules` + `EquipmentService` (one unit of work; `RefusalAsync`), Play inventory via
   `ChangeAndReloadAsync` + pay-with selector, agent `get_inventory`/`equip`/`unequip`. Also fixed: swap displacing a cursed item,
   displaced item's equip effects stayed, one-handed/ring went to the template's first slot. Dropping worn gear in combat refused.
   Rocky 12-03: **dropping an item is free** (current behavior; worn gear still can't be dropped mid-combat = taking it off).
   Add that line to EQUIPMENT_SYSTEM.md "Changing Equipment in Combat" in the (f) PR.
   (f) **#239** `c786014` item activation (Rocky 12-03: toggles on ANY equipped item, toggle cost = not an action; using an item
   = an action applying On Use effects, consumable/food/drink used up). `ItemActivationService`; Play Activate tile (was Implants) + inventory
   Use; agent `toggle_effect`/`use_item`. Fixed: item effects with a duration expired at once (timed from game time 0; also a stale
   character clock, now synced to the table's). **ALL SIX DONE. #239 merged, NOT deployed.**
   **Overnight 12-03/04 (Rocky: "do the first two": db-pull fix + rules-core leftovers), all merged, NOT deployed:**
   #240 `8438a1a` db-pull/db-push WAL-safe (pull: one tar stream of db+wal+shm, checkpoint + integrity check locally, retry if files
   changed mid-copy, `-y`; push: scale app to 0, swap via busybox helper pod on the PVC as uid 1654, scale back; push NOT run live).
   #241 `b4c0f49` on-hit effects from the attacker's buffs/equipped items carried in TargetingAttackerData.CarriedOnHitGrants
   (defender side applies target ones, ApplyAttackerAftermath the attacker's; Play page rebuilds AttackOptions at target selection;
   MeleeWeaponItemId; unarmed self-effects).
   **#245 `d43501c` bonus damage (Rocky 12-04, option A), merged NOT deployed:** each bonus type is its own pass at the hit's SV + the
   bonus, resolved against armor separately; same type adds to the weapon's modifier; ammo DamageModifier stays out (already in ranged
   SV). `AttackEffectService.BonusDamageFor` -> `MultiDamageRequest.BonusDamage`. An equipped weapon's bonus counts only when attacking
   with it (`CarriedOnHitGrant.FromWeaponItem`). Damage-only grants leave no effect record.
   **#246 `19a2504` merged NOT deployed:** Rocky 12-04 — each bonus says when it's dealt (`BonusDamageCondition`: Always [blaster
   blast] / Penetrates [venom] / ArmorPenetrated [anti-tank] / NoArmor [hollow-point]). Loaded round's When Fired effects now go
   with a shot (`LoadedAmmoGrants`). Item effect dialog redesigned (Rocky: "barely understand it"): When first, per-trigger sections,
   extra damage + optional target effect, dead fields removed, list shows When/What it does (`ItemEffectSummary`); editor effects
   are always ItemEffect kind (only kind that reads the modifiers). Fixed: Cancel restores; page Save enables after effect change;
   on-hit effects with a duration expired at once (timed from 0).
   **Rocky 12-04 "do all four" (while driving), all merged NOT deployed:** #247 `07960d7` an off-hand weapon's on-hit *effects*
   only go with its own attacks (`CarriedOnHitGrant.GoesWith` is the one rule; ring's still any attack). #248 `d89b2e4` extra
   damage in local play: AttackMode/RangedAttackMode list it (AttackOptions.BonusDamage, refreshed when the screen opens),
   DamageResolution takes extra-damage rows (`LocalDamageResolution`). #249 `d7706b8` dialog "Also puts an effect on: nobody /
   target / attacker" (ItemEffectState.AppliesToAttacker); an attacker effect's extra damage still hits the target. #250
   `2228be0` item page: Title Case friendly names on ItemTemplateEdit, slot grid, themed Save bar. **Left:** local (solo) attacks
   never apply attacker effects (can't tell a hit).
   **#251 merged NOT deployed:** a round's own on-hit effect (structured, else special effect; one parser
   `AmmunitionProperties.ParseSpecialEffect`) carried with a shot via `LoadedAmmoGrants`; magazine lookup, AmmoSpecialEffect
   fields, defender's special-ammo branch and the duplicate parser removed; editor's Special Effect is a list.
   #242 `7226019` static Dice removed; IDiceRoller injected everywhere (AttributeEdit [Inject], RerollAttributes(dice), trigger
   chance d1000); TestBase registers RandomDiceRoller unless a class has its own (deterministic classes now get all-10 attributes).
   #243 `8426902` recovery lockout -> RecoveryAttempts; delete guards only in BOs (EffectTemplateDeleter gained one).
   #244 `35db4d9` equip/container rules out of CharacterItemDal (store-only); occupants read inside the equip unit; refused move no
   longer unequips first; container loops refused.
   **Left from C:** effect stacking + DoT ticks in CharacterEffectDal/ItemEffectDal: only EffectManager/Magic (in progress, unused by
   the app) uses them; deliberately not rewritten unattended: do it with the Magic work. (**Superseded by decision 20 /
   stage 13:** the old magic code and those DALs were retired instead - design/POWERS.md "Built (stage 13)".) Bonus damage: DONE #245. Then B (UI boundaries). Gotcha: new test characters roll attributes
   (FAT base 7..23), so rest tests set FAT 5; an agent test whose refusal could go missing should set a short DecisionTimeout.
   **Latest: #232 MERGED** (`9299f59`, not deployed): NPC agent stances (`set_stance` proposal; `CombatService.SetStance`; stance =
   default defense on the agent's defend and on the players' defense panel). **Next:** propose to Rocky a staged plan for the rest
   of NPC parity (skill checks, medical, reload/unload, rest, ranged fire modes already ok...), then concentration rules in C.
   Before: **#231 MERGED** (`936a1dc`, not deployed): Rocky's parry rulings (paid parry + parry mode both valid; boosts always paid;
   current AS; paying ends parry mode, refunds restore it; every cancel/edit refunds once per paying page). **Next: PR B = NPC agent
   stances** (set_stance tool: Normal/ParryMode/DodgeFocus/BlockWithShield as proposals; stance = default defense), then the broader
   'NPCs have a character's full range' series (skill checks, medical, reload, rest... propose a staged plan to Rocky).
   Before: **#230 MERGED** (`50fd556`, not deployed): targeted ranged = Play-page rule (`RangedFire`: SV = RV/2 + weapon + ammo;
   burst TV +1 then +1/round, each round its own hit in `TargetingResolutionData.Shots`; suppression TV +3); not fired without the
   rounds loaded (`HasEnoughAmmo`, refused at lock-in + agent); on-hit effects per round; criticals judged on RV. Told Rocky the
   interpretation + choices (called shot RV>=2, dead target all rounds hit, no AOE on targeted path). Next in C: concentration rules
   on the live path, on-hit effects (`attacker: null`, BonusDamage), IDiceRoller for BOs.
   Before: **#229 MERGED** (`b43dec5`, not deployed): Play-page action modes take their actions through `CombatService`
   (`RollAction`/`PayAction`/`RollFree`/`ShieldBlock`/`CheckPhysicality`/`ApplyDamageAsync`/`ApplyPhysicalityPenalty`/
   `ConsumeAmmoAsync(attackerId,...)` with AccessChecks; `CombatChecks` shared with `TargetingResolver`). **Ask Rocky:** free parry in
   parry mode still adds an unpaid boost (pre-existing, both paths) — allow a paid boost, or none? Next in C: ranged targeted
   path (FirearmAttackResolver rule), concentration rules on the live path, on-hit effects (`attacker: null`, BonusDamage),
   IDiceRoller for the BOs (AttributeEdit/SkillEdit/focus rolls). Left over: TabPlayInventory reload/unload + CombatContent
   parry chip pay via `ActionPoints.PayAction` directly.
   Earlier: **C3 = PR #224 MERGED** (`b4e597e`, not deployed).
   Rocky 12-02: spending the last FAT DOES trigger the FAT-0 penalty -> **PR #225 MERGED** (`2133e57`).
   **#226 (per-action Focus roll) was WRONG** — Rocky 12-02: the end-of-round PASS-OUT check was the rule
   all along; NO per-action Focus roll. **PR #227** reverts #226 and adds `Consciousness`: end of each round,
   FAT 0/VIT 1 → out; FAT 3/2/1 or VIT 3/2 → Focus vs 5/7/12 or 7/12 (one roll, higher TV) or out; out →
   comes to at FAT+VIT 4+ or on a Focus success; `IsPassedOut` SAVED; GM toggle (`PassedOutSetter`) sets
   `PassedOutByGm` = stays out until the GM clears it. **#227 MERGED** (`3406c76`, not deployed).
   Rocky: "after pending damage" = judged on values AS THEY STAND (pending counts once applied at round
   end) — current code; GAME_RULES wording fixed in **PR #228**. #228 = death at VIT 0 (`DiedAtGameTime`,
   saved, logged; dead: no actions, defenseless, no round processing, out of timeline), GM `CharacterReviver`
   (VIT 1; optional "heal wounds and damaging effects"), owner `LocalCharacterReviver` in local play, and a
   per-character CHRONICLE in game time (`Character.Events`: first played on first table join, deaths,
   revivals; birth from Birthdate). **#228 MERGED** (`37ddda9`, not deployed).
   Rocky's follow-up rulings (in #225): FAT driven to 0 by an action → VIT damage IMMEDIATE (no pending,
   healing doesn't offset); FAT 0 (and VIT 1, passed out) blocks ALL actions (`CharacterEdit.CanAct`).
   Also: nothing handles VIT 0 (death), found in #225's review. Then the rest of C
   (mode components through CombatService, ranged targeted path, concentration rules, on-hit effects, IDiceRoller).
   Rocky confirmed 12-02: AS is fixed before the action's costs are paid (in ACTIONS.md). Then **B4** and the rest of B, #198. **C** is blocked on Rocky's answers. (Done this run: #213 A-smaller, #214-#216 B1-B3 (no component writes through a DAL now), #217 password lockout, #218/#220 flaky tests, #219 recovery reset token.)
3. Tell Rocky (if not done yet): #211 removed the GM-XP merge (#26), see "Behavior changes".
4. Before any deploy he asks for: back up the live DB (`bash k8s/db-pull.sh`); migrations 3–5 run
   on the pod's first start (3 deletes orphan rows, 5 rewrites stored secret answers).

## How Rocky wants this run

- One PR per item, each in a worktree under `S:\src\rdl\threa-wt\<name>` (never the main checkout).
- **Run `/code-review <PR#>` on every PR**, fix the findings, update the PR description (add a
  "Code review" section), then **merge on green CI** (`gh pr merge N --merge`, standalone command).
- **Deploy only when Rocky says so.** Recipe: detached worktree at `origin/main` →
  `bash k8s/build.sh latest` → `bash k8s/deploy.sh --restart` → check the pod's image id and the
  live site (`https://threa.tail920062.ts.net`, public via Tailscale Funnel).
- The repo is public: don't describe an unpatched exploit in commit messages or PR text before it's deployed.
- The **live DB is on the pod's PVC** (`/app/data/threa.db`); `S:\src\rdl\threa\threa.db` is only a
  pulled copy (from 11-30). Test against a COPY of that copy only.

## Deployed
**2026-12-12 ~19:18 CST: main `17ad25a` (#345) is LIVE, v0.8.0** (image `sha256:e9c674d1…`, tags `latest` + `0.8.0`, which now point here; the previous image is `sha256:e843f5bc…`; pod `threa-6598cc7c7b-*`): messaging leases and one delivery queue (#344), Threa.Client as a Razor class library (#345). No migration (schema 25). Backups `threa-db-backups\threa.db.bak-20261212-191636-pre-deploy-345` and `-191930-post-deploy-345` (integrity ok, players/characters/tables/items 9/16/1/86 both; the live DB had no WAL to fold in). Checked live: version corner `v0.8.0 (17ad25a)`, fingerprinted blazor.web.js 200, /health 200, /mcp 401 without the agent key, the WebAssembly debug proxy 404, and /, /login, /register, /forgot-password load with Blazor started, a circuit connected and no console errors; no errors in the pod log. Signed-in pages weren't tried live (no test login there); an image of the same code (before #345's comment/launch-profile review fixes) passed the signed-in smoke and page crawl locally against a DB copy.

**2026-12-10 ~18:09 CST: main `a9d9f72` (#341) is LIVE, v0.8.0** (image `sha256:e843f5bc…`, tags `latest` + `0.8.0`, pod `threa-699b7db6c-*`): called rolls (#335–#340: GM calls, player modal, NPC agents' `answer_roll_call`) + central versioning (#341: `Directory.Build.props` VersionPrefix, commit via `SOURCE_REVISION`; the landing page shows `v0.8.0 (a9d9f72)` in its corner). No migration (schema 25). Backups `threa-db-backups\threa.db.bak-20261210-180810-pre-deploy-341` and `-180958-post-deploy-341` (integrity ok, 9/16/1/0 both). Site 200.

**2026-12-09 ~23:24 CST: main `18860d0` (#334) is LIVE** (image `sha256:1ba46088…`, pod `threa-7bdf75bdc-*`): tokens snap to square middles only on squares ≤ 2 m (Rocky 2026-12-09); bigger squares and gridless scenes place tokens on free points 1.5 m apart. No migration (schema 25). Backups `threa-db-backups\threa.db.bak-20261209-232319-pre-deploy-334` and `-232456-post-deploy-334` (integrity ok, players/characters/tables/scenes 9/16/1/0 both). Served `threa-map.js` has `snapTokens`; site 200.

**2026-12-09 ~18:37 CST: main `a287404` (#333) is LIVE** (image `sha256:2ed6efe2…`, pod `threa-5c9b985d54-*`): battle map stages 17–25 from the #293 decisions (#325–#333: token size, triggers, reach, portraits/whole map, cover from people, noticing, effects, posture, map facts at resolution) + full-round actions stage 2 (#323). Live DB schema 19 → 25 (migrations 20–25 dry-run on a copy first + browser smoke 12/12; integrity ok, counts unchanged 16/86/9/1, Spear/Pike/Halberd reach 2, species Normal). Backups `threa-db-backups\threa.db.bak-20261209-183305-pre-deploy-333` and `-183716-post-deploy-333`. Scratch: `%TEMP%\claude-threa\deploy-333`.

**2026-12-08 ~21:55 CST: main `9021e57` (#322) is LIVE** (image `sha256:c6b184cd…`, pod `threa-75bf6fb7c6-*`): #321 a failed Focus check spoils a full-round action (Rocky 2026-12-08) + #322 its "X's Rest is spoiled" message and exchange test. No migration (schema 19). Backup `threa-db-backups\threa.db.bak-20261208-215315-pre-deploy-322` (integrity ok, 16/86/9/1). Browser e2e 33/33 on the deployed commit against a scratch copy (`%TEMP%\claude-threa\deploy-322`).

**2026-12-08 ~21:10 CST: main `963d4cb` (#320) is LIVE** (image `sha256:4f9cfcd7…`, pod `threa-7bfc889f87-*`): full-round actions stage 1 (issue #309: the rule; rest and full-round sprint are full-round actions). No migration (schema 19). Backup `threa-db-backups\threa.db.bak-20261208-210330-pre-deploy-320` (integrity ok, 16/86/9/1). Browser e2e 26/26 on the deployed commit against a scratch copy (`%TEMP%\claude-threa\deploy-320`).

**2026-12-07 ~23:24 CST: main `e9c80e3` (#317) is LIVE** (image `sha256:22c7a49f…`, pod `threa-64ff55df5b-*`): battle map lighting stages 12–16 + far sight (#310–#315), agent direct move (#316), pre-use skill roll (#317), effect templates page (#306). Live DB schema 14 → 19 (migrations 15–19 dry-run on a copy first; integrity ok, counts unchanged, effect templates 8 → 19). Backups `threa-db-backups\threa.db.bak-20261207-231949-pre-deploy-317` and `-232532-post-deploy-317`. Stage 16 browser check 22/22 on the deployed build against a copy of the post-deploy DB.

**2026-12-03 ~23:37 CST: main `dd960d0` (#238) is LIVE** (image `sha256:b6ab6aab…`, pod `threa-6b6c5874b7-*`). Everything
through #238 is deployed; **#239–#244 merged since, not deployed** (no migrations). Backup first: `S:\src\rdl\threa-db-backups\threa.db.bak-20261203-233329-pre-deploy-238` (SHA-256 matched the
pod's file; it was a single file, no WAL). Migrations 2–6 dry-run on a copy of it first (same row counts, login + Play OK), then applied
live: SchemaVersion 1–6, integrity ok, row counts unchanged (16 chars, 86 items, 9 players, 1 table).
**Live is now in WAL mode** (migration code sets `journal_mode=WAL`): `k8s/db-pull.sh` copies only `threa.db`, which can miss writes still
in `threa.db-wal`. For a backup, copy `threa.db`, `threa.db-wal` and `threa.db-shm` together (kubectl cp each, relative local name),
or fix db-pull.sh to do that (TODO, small PR).
## Behavior changes Rocky should know about

- **#211 removed the GM-XP merge (issue #26).** A player's save from a copy loaded before a GM's
  XP award used to merge the two; now it's refused ("changed somewhere else"), the page reloads,
  and the player redoes the change. The award is never lost.
- Optimistic concurrency generally: any stale save of a character or table is refused instead of
  overwriting; Play and the GM's character modal reload and show the message; GmTable refetches.
- End-of-round / time-skip processing is all or nothing (one transaction).

## Decisions already made (don't re-ask)

- **Parry (Rocky 12-02):** (1) a paid parry (an action, 1 AP + 1 FAT or 2 AP, outside parry mode) and parry mode (enter as an action, then free parries) are both valid and separate; (2) ANY boost is paid, even on a free parry in parry mode; (3) parry uses the CURRENT weapon skill AS; (4) cancelling an action does NOT end parry mode (only taking it does), and NPCs get the full range of behaviors a character has (enter/end parry mode, stances, ...).

- Save model: keep CSLA clone-on-save; one owner per page saves (`ICharacterOwner`) and keeps the
  returned copy; **use command objects (unit of work) for single-field / small updates**.
- AP: Max AP limits recovery only; a character can hold more AP than Max (done in #206).
- ~~Magic, the `EffectManager` effect model and the older resolvers are **in progress, never delete
  them** (effects are also needed for ammo DoT/AoE).~~ **Superseded by decision 20 / stage 13:** the old magic
  code was retired instead (design/POWERS.md "Built (stage 13)"); the effects the ammo DoT/AoE needed live on in the
  live path (on-hit grants carried with the shot, `LoadedAmmoGrants`).
- Authorization lives in the business objects as CSLA authorization rules (done in #209).
- Ranged attacks: "the code had a working ranged weapon implementation, go with the code" →
  interpreted as `FirearmAttackResolver` (SV + RV/2 + ammo mod, burst +TV); state that in the PR.

## Rocky's answers (2026-12-02) — now decisions

1. **Armor always absorbs** (the code's behavior; the RV only shifts the amount). Update
   COMBAT_SYSTEM.md / GAME_RULES to match in PR C.
2. **A "turn" is 10 minutes (600 s).** Fix the 180 s uses (`EffectFormModal`/`BatchEffectAddModal`) in C.
3. **Low FAT/VIT ability-score penalties are intended** (`SkillEdit.GetAttributeBase`: FAT <1 → 0,
   <2 → -4, <4 → -2, <6 → -1; VIT <4 → -6, <6 → -4). The VIT chain's second step DID test Fatigue
   (fixed in #221; I told Rocky in chat it wasn't a typo, then corrected it in the PR).
4. **One effect mechanic** for drugs and spells (spells were never implemented; drugs were started):
   an effect can trigger **another effect when it completes** (e.g. a drug boosts FAT, then costs VIT
   when it ends). So `SpellEffect` → `DrugBehavior` should become a general chained-effect behavior,
   not a spell special case.
5. **Add a GM-only fantasy/sci-fi theme selector** on the GM table, wired to `GmTable.ChangeTheme`
   (one path; replaces the hand-copied theme syncs). (Yes, 12-02.)
6. **Stay on InteractiveServer** (drop the InteractiveAuto plan) and **turn Threa.Client into a Razor
   class library**. (Yes, 12-02.)
7. **SV 6 damage rolls 1d6+1d8 exactly**, as GAME_RULES says (not the 2d7 approximation). (Yes, 12-02.)

## Done in this series

| PR | Merged | What |
|----|--------|------|
| #201, #204 | deployed | security hotfixes |
| #202 | `6120a8e` | data integrity (exchange resolves once, all-or-nothing round advance) |
| #203 | | security follow-ups |
| #205 | | save model (`ICharacterOwner`, commands) |
| #206 | `5aec3c3` | AP above max |
| #207 | `93daee2` | obsolete code removed, CLAUDE.md rewritten |
| #209 | `3c3f25e` | CSLA authorization rules in the BOs |
| #210 | `a76ad59` | DAL: `SchemaInitializer` (migrations 1–3), `SqliteDatabase` connection per call, `IUnitOfWork`, cascading deletes, json_set roster updates |
| #211 | `32d3869` | optimistic concurrency (migration 4 Version columns, `ConcurrencyException`, units for read-modify-write, owners reload on conflict) |
| #212 | `99049d8` | secret answers BCrypt-hashed (migration 5) |
| #213 | `1ee36c6` | DAL cleanups: not-found rule (CLAUDE.md), DAL throws / callers log via ILogger, Console.WriteLine gone, ICharacterDal.GetTableNpcsAsync removed, TestDataSeeder in the test project, SavePlayerAsync throws NotFound for a missing player |
| #214 | `49b9958` | B1: GM character writes via commands (`NpcArchiver`, `NpcRestorer`, `GmNotesUpdater`; NPC/template delete via `CharacterEdit` delete), table-GM authorization, roster update published; SaveCharacterAsync throws NotFound for a deleted character |
| #215 | `f4adf2b` | B2: item writes only through `ItemManagementService`, which authorizes (AccessChecks + item/container ownership); new amounts-only `UpdateItemAsync`; TabItems equip applies effects/curses; GM inventory saves item effects through the owner (were lost) |
| #216 | `2382c98` | B3: effect-template writes via staff-only `EffectTemplateCreator`/`Deleter`; template read BOs get a signed-in rule; picker shows delete failures |
| #217 | `de55db7` | D: wrong-password lockout (5 in a row → 15 min) for sign-in and current-password checks (`PasswordAttempts`); player saves read-modify-write in one unit; resets clear it. **Behavior change: tell Rocky** (DoS trade-off in the PR) |
| #218 | `b0f7ce6` | flaky `ConfirmAndCancelAtOnce_ExactlyOneWins`: the test's message list wasn't thread-safe (code was fine) |
| #219 | `0e16c36` | D: password recovery uses a single-use reset token (SHA-256 stored, 15 min) instead of resending the answer from a hidden field |
| #220 | `2f653a1` | flaky `ValidateAsync_KeyNotStored_HashOnly`: base64url secrets can contain `_` (test parsed with Split) |
| #221 | `da93c31` | C1: `GameRules` constants (round 3 s, turn 600 s, TV 8, crit SV 8); effect modals saved a template's turn as 60 rounds (fixed: 10 min); SV 6 = 1d6+1d8 in the table; **VIT 4-5 penalty fixed (tested Fatigue)**; docs: armor always absorbs, low-pool penalties |
| #222 | `571c5c7` | C2a: one AS (`ActionAbilityScore`): item skill bonuses applied (were never), effects/wounds once, flat -1 multi-action read before counting (first action was -1), passive defense no penalty; agent-side options set equipped items |
| #224 | `b4e597e` | C3: `ActionPoints.PayAction/RefundAction/Pay/Refund/CanPay` the only payment path (AP→Spent, FAT off current FAT at once, action counted); Rest per spec (choose AP, rest locked, refused after acting/spending — `CanRest`); inventory reload/unload now count as actions; StartCombat clears round AP state. **Behavior change: tell Rocky (Rest)** |
| #232 | `9299f59` | NPC agent stances (set_stance), stance picks the default defense (agent + table defense panel). **Behavior: defense panel pre-selects Dodge/Shield Block for Dodge Focus/Block stances** |
| #231 | `936a1dc` | Parry rulings; refunds on edit/other-side cancel; NPC attack refund; Play page parries with the melee weapon in hand (was any weapon; and passed `weaponSkillName` literally) |
| #230 | `50fd556` | C: targeted ranged uses `RangedFire` (SV = RV/2; burst per-round hits; suppression TV +3); unloaded shots not fired; per-round on-hit effects; docs Fire Modes. **Behavior: targeted ranged hits deal ~half SV; burst/suppression TV mods** |
| #229 | `b43dec5` | C: Play-page modes through `CombatService` (one action roll/payment, shared shield block + Physicality checks, shared damage/ammo/Overexertion). **Behavior: Take Damage shield block takes the -1; unlearned Physicality rolls at level 0; local ammo needs AccessChecks** |
| #223 | `4ab7b7d` | C2b, closes #198: round AP state (actions taken, spent, locked) saved; targeted path carries MultipleActionPenalty; ending combat clears the round's AP state (rested AP was lost/locked) |

## Remaining PRs as of 2026-12-05 (mostly done since: "Start here" has what is left)

### B. UI boundaries (large: split into several PRs)
- B1 done (#214): NPC archive/restore/delete, GM notes.
- B2 done (#215): item writes via `ItemManagementService` (authorizes). Left from it: the service
  is a service, not a BO; Play's own item paths (TabPlayInventory) pass the owner's copy and save
  through `NotifyCharacterChanged`; `CharacterItemCopier` and time services use the DAL server-side.
- B3 done (#216): effect-template writes.
- **B4a done (#252, `f83674e`, merged 12-04, NOT deployed, no migration):** a fetched `CharacterEdit` loads its
  equipped items, chips and `SkillDefinitions` (carried through the clone; `[NotUndoable]` caches; an unreadable
  item row loads without items + logs); `SkillLookup.Resolve`/`DefenseOptions.For` default to them. `GmNotesInfo`
  (table GM; `TableCharacterInfo.GmNotes` removed), `ArchivedNpcList`, `NpcTemplateList.Categories`
  (`ICharacterDal.GetNpcCategoriesAsync` removed), Play attach check via `TableIds`, WoundFormModal via `TableEdit`.
  **Behavior: item bonuses now count in server-side ASes; untrained skills at level 0 on the pages (was AS 0). Tell Rocky.**
- **B4b done (#253, `17ea141`, merged 12-05, NOT deployed, no migration):** new read-only BOs `CharacterInventory`
  (a character's items with templates; character read rule) and `ItemTemplateCatalog` (all active / one by id;
  signed in); `AttackOptions.ForCharacter(character, equipped, templates)` (skills from `CharacterEdit.SkillDefinitions`;
  `ForCharacterAsync` with DALs stays for the NPC agent). **No component injects an `I*Dal` now** (only
  `PlayerConnectionTracker`, a service). Item DAL reads each template once per list. Review fixes: inventory load
  errors shown via UserErrors, TabItems reloads only on character id change. Smoke recipe reused from
  `%TEMP%\claude-threa\ui-b4b\smoke.js` (scratch DB copy; ui-review user).
- **B5 done (#254, `42c9d45`, merged 12-05, NOT deployed, no migration):** GM small edits as commands in
  `GameMechanics/GamePlay/GmCharacterCommands.cs` (`PoolAdjuster`, `EffectRemover`, `WoundSetter`, `EffectSetter`,
  `WalletSetter`, `NpcVisibilitySetter`; table GM; at table; clock synced only for timed changes), run through the
  modal's owner; Radzen dialogs get `Owner` as a parameter + `CharacterSaving.RunCommandAsync` (returns the error;
  `ChangeNotMadeException` if the owner didn't run it). Fixed: wound healing-time edits did nothing (record expiry
  wins over state field), wound edits now stored like new ones (`WoundBehavior.SetCustomWound`), edits don't restart
  timers unless the time field changed, removal via `RemoveEffect` (OnRemove), currency saves only changed amounts,
  `UserErrors` maps SecurityException → "You aren't allowed to do that." **Open question for Rocky (in PR):** new
  wound with healing time 0 gets the severity default though the form says "0 = manual healing only".
  Not done: GM table NPC combat saves, theme sync on expand, `CharacterDetailSheet` full edit (whole-graph edits).
  Smoke script: `%TEMP%\claude-threa\ui-gm\smoke.js` (top() = last VISIBLE `.rz-dialog-wrapper`).
  **Next in B:** UI-only rules into GameMechanics; split giant components; messaging subscriptions; remaining raw
  `ex.Message` displays (list below).
- **B6a PR #255 (12-05, reviewed + fixed, CI green, NOT merged: the auto-mode classifier blocked `gh pr merge`; Rocky merges):**
  `SkillAdvancement` (XP buy/lower/remove/refund/template levels; `SkillEdit.Trained/UntrainedDifficulty` from the definition,
  name fallback on fetch; creation buys trained only), `ContainerRules` (load, warnings, one-level nesting refused by
  `ItemManagementService.MoveToContainerAsync`, carried weight with container reduction, capacity via `Encumbrance`),
  `AttributeEdit` (6-14 for player characters in creation; locked for the player once active, GM/Admin can still edit:
  `CharacterDetailSheet` edits attributes). GAME_RULES container text changed to the one-level/warn-only code; asked Rocky
  in the PR whether he wants the old spec instead (deeper nesting, limits refused). Equip-slot compatibility was already
  `EquipmentRules` (#238). Smoke: `%TEMP%\claude-threa\b6\ui\smoke.js`.
  **Left of "UI rules" after #255:** B6b theme: GM-only fantasy/sci-fi selector wired to `GmTable.ChangeTheme` (Rocky said yes
  12-02; also CampaignCreate/Tables set Theme on create, Play listens for "ThemeChanged"); B6c `ItemEdit` JSON schemas/migration;
  GM sheet's attribute min 1 and `TabSkills` NPC "standard skills can't be removed" are still page checks. Then split giant components.
- GM-side small edits become commands (unit of work, see `CharacterNarrativeUpdater`):
  damage/healing (`CharacterDetailGmActions`), visibility, currency, effect/wound add/remove,
  archive/restore.
- Move UI-only rules into GameMechanics: equip-slot compatibility (`TabPlayInventory:1632-1643`),
  carry capacity (`TabItems:768`), skill XP buy/refund (3 copies), theme sync to table (3 copies),
  `ItemEdit` JSON schemas/migration, attribute range 6–14 (HTML only), "read-only once activated".
- Split giant components: `TabPlayInventory` 2604, `Play` ~1600, `GmTable` ~1870, `CombatContent`
  ~1700, `ItemEdit` 1578, `DefendMode` 1237, `RangedAttackMode` 1213.
- Messaging: per-component subscription tokens instead of the shared scoped `ITimeEventSubscriber`;
  `async void Dispose` in Play/GmTable; Play refetches on every character update with no table filter.
- Remaining raw `ex.Message` displays (GmTable, TabItems, UserEditModal, …) → `UserErrors.Describe`.
- Questions 5 and 6 above.

### C. Rules core (all questions answered 12-02; Rocky: start with C)
- One ability-score calculator: effect modifiers counted twice in `AttackMode:516/523`,
  `DefendMode:866/869`; wound penalty twice in `SkillCheckMode:574-576`; multi-action penalty −2
  (`SkillCheckMode`, `AnonymousActionMode`) vs −1 elsewhere; `AttackMode` increments the action
  count before computing AS (first attack penalized); targeted/NPC path never applies the
  multi-action penalty; `GetSkillItemBonus` exists (items now survive the clone) — check it's applied;
  `SkillEditList.CanLearnSkill` breaks on compound requirements ("STR/ITT").
- One action-cost payment: `ActionPoints.Pay/Refund` used by `CombatService`, `RoundPhaseCosts`,
  the mode components (~12 hand-written AP/FAT edits) — services subtract `Fatigue.Value` and never
  update `Spent`, so "already acted, can't rest" never fires.
- Mode components (AttackMode, DefendMode, SkillCheckMode, Reload/Unload, MedicalMode,
  DamageResolution, AnonymousActionMode) go through `CombatService`; damage application there skips
  on-hit effects; shield block ignores the multi-action penalty.
- Ranged: targeted path uses `FirearmAttackResolver`'s rule (decision above); update the spec.
- Concentration rules (break on active defense, check after passive) exist only in the unused
  `DefenseResolver`; port to the live path.
- Constants in one place (TV 8s, crit SV 8, seconds per round 3, Turn length), one SV→damage table.
- `CombatService` passes `attacker: null` to on-hit effects (buff-granted effects never apply);
  `BonusDamage` collected but never applied; `new Random()` in `AttackEffectService`.
- Static `Dice` (shared `System.Random`, not thread-safe) used by `AttributeEdit`, `SkillEdit`,
  focus rolls and some modes → `IDiceRoller`.
- Rules in the DAL (effect stacking, DoT ticks, slot conflicts, lockout policy, delete guards) move
  to GameMechanics.

### D. Other open items
- **#208** (filed): a sustained concentration's linked effects are never removed when it ends
  (part of the Magic work).
- Done (#223): #198 ActionsTakenThisRound persisted.
- Done (#219): recovery reset token.
- Done (#217): wrong-password lockout.
- Done (messaging PR, 2026-12-12): `InMemoryMessageBus` called `Subject.OnNext` unsynchronized: concurrent publishes to one subject run
  observers concurrently. `Subject.Synchronize` would fix it but could deadlock a handler that waits on
  another thread publishing to the same subject: check subscribers first (from #218's review).

## How the new DAL works (from #210–#212; also in the repo's CLAUDE.md)

- Schema: numbered migrations in `Threa.Dal.SqlLite/SchemaInitializer.cs` (now 1–5); add at the end.
- `SqliteDatabase` (singleton): `using var connection = _db.Open();` per DAL call.
- `IUnitOfWork.RunAsync(...)`: one `BEGIN IMMEDIATE` transaction; DAL calls inside join it
  (async-local); nested units join. A DAL call running concurrently with another inside a unit
  throws. **Never publish messages / activity logs inside a unit** (subscribers may run elsewhere
  with the captured context); collect and log after.
- Characters/tables: `Version` column; stale save → `ConcurrencyException` (message is user-facing);
  `UserErrors.IsConcurrency(ex)`; `ICharacterOwner.CurrentCharacter`.

## Recipes

- **Smoke run against a DB copy** (all paths outside the repo; never the live file):
  1. `sqlite3 -readonly S:/src/rdl/threa/threa.db ".backup <tmp>/threa.db"`
  2. Throwaway login: `dotnet build Threa.Admin -o <tmp>\admin`, point `<tmp>\admin\appsettings.json`
     at the copy, then `<tmp>\admin\Threa.Admin.exe set-password rocky@lhotka.net --password '<pw>'`.
  3. App: in `Threa\Threa`, set `ConnectionStrings__Sqlite=<tmp>\threa.db`,
     `ASPNETCORE_URLS=http://127.0.0.1:5199`, **`ASPNETCORE_ENVIRONMENT=Development`** (Production serves no
     static assets from a `dotnet run` build: blank page, 500s), then `Start-Process dotnet run --no-launch-profile`
     (redirect stdout to a log). Wait for `/health`.
  4. Playwright: `$env:NODE_PATH = (npm root -g)` then `node script.js`. Login page `/login`; form: first
     `input.form-control` = username, `input[type=password]`, `button[type=submit]`. Useful pages:
     `/gamemaster/table/44edd3d9-8418-4b0c-b934-5ff49fecd6fc` (Heroes for Hire; buttons
     "Start Combat", "End round", "End Combat"), `/play/6/<same table id>`. Character modal tabs are `button.tab-link` (click with `{ force: true }`);
     NPCs sit in a collapsed "Hidden" group (click it); Guard 1–3 (ids 16–18) are NPCs at the table.
  5. Stop: kill the `Threa.exe` child of the `dotnet run` PID (by PID, never by port), then the parent.
- **Mutation-check a new test**: break the code it guards, run the test (`--filter`), restore and
  confirm `git diff` is clean for that file.

## Gotchas learned in this series

- CSLA per-object authorization (`IsSavable`) can't run async rules → edit rules sync/in-memory.
- `[Csla.ObjectAuthorizationRules] static void AddObjectAuthorizationRules(IAddObjectAuthorizationRulesContext c)`
  + `Csla.Rules.BusinessRules.AddRule(typeof(T), rule)` (the csla-mcp doc's `context.Rules` is wrong).
- Rule results are cached by default → `CacheResult = false` for anything criteria/instance-based.
- Tests: `TestContextManager` keeps the principal per provider; tests run as admin by default
  (`SignIn`, `SignInAsAgent`, `SignOut` in `TestBase`). Override `ConfigureAdditionalServices` to
  register `AddGameMechanics()` etc.; a registration there replaces a DAL (see
  `TimeAdvancementRollbackTests.FailingCharacterDal`).
- Services not registered by `AddGameMechanics` (e.g. `TableAgentKeyService`): build them in tests
  with `ActivatorUtilities.CreateInstance<T>(Services)`.
- MCP tasks run detached: `NpcAgentCallMode.DetachTasks` sets `ApplicationContext.User`.
- `Copy-Item` keeps old timestamps → incremental build may not recompile; touch the file.
- Windows worktree removal often fails with "Permission denied": sleep 2–3 s, then
  `Remove-Item -Recurse -Force`, then `git worktree prune`.
- Tooling: `python - @'...'@` (stdin) hangs in the PowerShell tool (opens the REPL): write the
  script to a file under `%TEMP%\claude-threa\` and run it. Python's `read_text`/`write_text` keep
  CRLF files CRLF on Windows. CSLA analyzer CSLA0006 fails the test build if a `SaveAsync()` result
  is discarded (`x = await x.SaveAsync()`).
- `last_insert_rowid()` is per connection: with a connection per call, read the id on the same
  connection as the insert (or use `INSERT ... RETURNING Id`).
  **12-05 later:** Rocky: allow deeper nesting (backpack holds a bag; Bag of Holding). Done in #255 (head `09ebe09`): any depth, loop refused, cumulative loads/warnings, Put in... by path, panel Open/Up, Drop All recursive. Pre-existing, asked Rocky: Play page doesn't offer a magazine in a bag for reload (service/agent do); GM inventory shows no container contents.
  **12-05 later still (Rocky):** (1) a stowed magazine is usable for reloading, with an optional per-container retrieval penalty
  (belt 0, bag/backpack more) -> **PR #256** (`feature/stowed-ammo`, stacked on #255): ItemTemplate.ContainerRetrievalAP (extra AP,
  my interpretation; asked in the PR whether FAT/rounds/combat-only instead), nested containers add up, WeaponReloadService.ReloadCost,
  inventory dialogs too, agent picks most rounds then reach; swapped-in magazine leaves its bag. (2) GM inventory shows container contents
  -> **PR #257** (`feature/gm-container-view`, stacked on #255): Open/Up/Take out/Remove panel; remove of a full bag asks + removes contents;
  sci-fi `.card` clip-path cut off tile menus (dropped while a menu is open). Both reviewed + fixed, full suite green locally (2263 / 2257);
  **no CI on stacked PRs** (ci.yml runs only for PRs into main): after #255 merges, `gh pr edit 256 --base main` / `257` (merge doesn't
  delete the branch, so GitHub won't retarget them), wait for CI, merge.
  **12-06: #255, #256, #257 all MERGED** (main `0d85cd7`, CI green on each), NOT deployed, no migrations. Worktrees removed. Next: B6b theme selector, B6c ItemEdit schemas, split giant components.
  Rocky 12-06: retrieval cost in AP confirmed (decision; don't re-ask).
  **12-06 B6b = PR #258** (theme selector, keep-both wallets, migration 7): reviewed + fixed, CI green, awaiting merge. Next: B6c ItemEdit JSON schemas, then split giant components.
  **DEPLOYED 12-06: main `728ef17` (#258) live** (image sha256:35cd307d…); migration 7 applied live (schema 7, counts unchanged). Backup: threa-db-backups\threa.db.bak-20261205-210450-pre-deploy-258. Nothing merged-but-undeployed now.
  **B6c = PR #259 MERGED 12-06** (`5f81ac6`, NOT deployed, no migration): ItemEdit's private JSON classes + legacy migration removed;
  editor reads/writes through `ItemTemplateEdit` (`Get`/`SetWeaponDamage`, `ArmorAbsorption`, `RangedSettings`, `AmmoSettings`,
  `AmmoContainerSettings`; `ItemTemplateEdit.Settings.cs`), `DamageTypeValues`, `RangedWeaponProperties`/`AmmunitionProperties`
  `GetDamageValues`/`SetDamage`. Fixes: editor saves dropped ammo penetration/energy/onHitEffect and weapon-damage AP offset/SV max.
  DefendMode's absorption parser copy → `DefenderEquipment.ParseAbsorption`. Code review: no findings. Smoke: `%TEMP%\claude-threa\b6c\ui\smoke.js`.
  Left of "UI rules": GM sheet attribute min 1, TabSkills NPC "standard skills can't be removed", ItemEdit's OnItemTypeChanged/OnThrownChanged
  stackable/slot rules (page-only). **Next: split giant components** (TabPlayInventory, Play, GmTable, CombatContent, ItemEdit, DefendMode, RangedAttackMode).
  **Split series (Rocky 12-06 "go ahead with splitting the giant components"), one PR each, pure refactors:**
  order TabPlayInventory → GmTable → CombatContent → Play → ItemEdit → DefendMode → RangedAttackMode.
  Method: parts in a subfolder (`GamePlay/Inventory/`), a read-only C# view helper for lookups, page keeps state + actions;
  verify by running ONE Playwright script against a baseline build of origin/main (worktree `threa-wt\baseline`, port 5198)
  and the branch (5199), each on its own scratch DB copy (`%TEMP%\claude-threa\b6\ui\threa.db` + `seed.sql` minus its first
  2 lines), and diffing the outputs. Scripts: `%TEMP%\claude-threa\split\` (start-app.ps1/stop-app.ps1 by PID, inventory.js).
  - **#260 MERGED 12-06** (`ba626ec`, not deployed, no migration): TabPlayInventory 2604 → 825 lines (+ Inventory/ parts,
    `InventoryView`, `TabPlayInventory.Ammo.cs` shared reload/unload flow). Fixed: every empty slot had the "open Skillwire"
    tint (null == null). Review: stale Character across awaits in the shared ammo flow (fixed), drop box revert (fixed).
  - Done by agents, reviewed + merged by me 12-06 (none deployed, no migrations): **#261 ItemEdit** (`750c7bc`, 1294 → 381,
    `GameMaster/ItemEditTabs/`), **#262 CombatContent** (`a60f78f`, 1409 → 608, `Shared/Combat/`, `CombatContent.Equipment.cs`),
    **#263 GmTable** (`62f94e1`, 1934 → 607, `GmTableParts/` + `GmTable.Events/JoinRequests/Npcs/NpcTargeting.cs`),
    **#264 DefendMode** (`83169bb`, 1240 → 360, `GamePlay/Defend/`), **#265 RangedAttackMode** (`65cc740`, 1207 → 274,
    `GamePlay/Ranged/`, `RangedAttackSetup`), **#266 Play** (`f132d16`, 1637 → 382, `PlayParts/` + `Play.Owner/Messaging/
    Targeting/LocalTime/BackButton.cs`; review fix: errors via UserErrors, time from GameRules). **SPLIT SERIES COMPLETE 12-06.**
    Play follow-ups (pre-existing): lock-in pays + saves without checking, then confirms (failed save = free attack, later refund of
    unpaid AP); OnCharactersUpdatedReceived fetches outside the save gate (use ReloadCharacterAfterSavesAsync); back button hides the
    targeting modal without cancelling (attacker can't reopen; back-button interception apparently doesn't hold at all); Radzen
    dialogs render twice (page + App.razor both have <RadzenDialog />).
    **Rocky 12-06 rulings (decisions):** (1) a successful shield block on the Defend screen DOES go on to damage resolution
    (the shield absorbs); (2) Bearing tile → SOC; (3) unlearned skills roll at level 0 (attribute - 5) everywhere (tiles, Dodge);
    (4) the ranged anonymous result shows **RV** (relabel, not damage SV). Follow-up fix PRs started 12-06 (agents): tiles, defend,
    ranged, GM table NPC defense, Play lock-in.
    Merged (not deployed): **#267 ranged** (`1bffd66`: RV label, New Attack reset, fire mode kept, rounds taken at the roll only after
    a successful save), **#270 tiles** (`3cb4f8c`: `GameMechanics/StandardSkills.cs`, Bearing SOC, `SkillCheckContext.ForAnyone`/`ForChip`,
    equipment reload keyed on equipped items with generation guard), **#269 defend** (`cf5881b`: shield block → damage via
    `LocalDefense`, block vs passive TV like TargetingResolver, unlearned Dodge level 0, dead = defenseless, passed out = passive,
    AV/SV editable on the result card, `DefenderEquipment.Durability` clamps for combat too), **#268 GM table** (`66919c3`:
    `TargetedDefenseService` (NPC lock-in/refund/hit in one unit of work on the stored NPC), `DefenseLockInLedger` (per-payment
    bookkeeping, retries owed refunds, DisposeAsync releases open paid defenses best-effort), Spawn NPC by current theme, approve
    refresh, UserErrors, IAsyncDisposable), **#272 shield block own defense** (`f1e1735`: docs + DamageResolution no block after
    another defense, `DefenseAlreadyTaken`), **#271 Play lock-in** (`7b34442`: `GameMechanics/Combat/LockInLedger.cs`, pay/refund on a
    clone saved via `SaveCopyAsync`, one lock-in at a time (`IsBusy` on TargetingModal), unlock/cancel first then refund, leaving the
    page cancels + refunds our open attack, OnCharactersUpdated through the save gate, one `<RadzenDialog />` (App.razor)).
    **ALL follow-up fix PRs merged 12-06; none deployed; no migrations.**
    **Server-side exchange payments = PR #273** (`ExchangePayments` singleton + scoped `TargetedExchange`, design/TARGETED_EXCHANGE.md;
    ledgers + TargetedDefenseService deleted). **Rocky 12-06 answers on #273's questions:** (1) a GM locking in a PLAYER's attack from
    the GM table's character modal CHARGES the player (through the owner, like the player's own lock-in); (2) an exchange still open at
    the GM's END OF ROUND is cancelled and every payment refunded; (3) an unanswered NPC agent attack is called off + refunded (as #273);
    NPC defense timeout keeps the defense locked in (main's behavior); (4) app restart: paid AP/FAT for open exchanges stays spent — OK.
    **Rocky 12-06 RULING (overrides (2) for locked-in attacks):** "when an attacker locks in and succeeds with an attack, it can't be
    the defender who is able to just cancel the attack and not get anything in terms of damage, period. They have to receive damage if
    the attack was successful." → hit applied SERVER-SIDE at resolution (Accept Damage = acknowledgement only); at end of round an
    exchange with the attacker locked in RESOLVES (defender's locked-in defense, else passive), only un-locked-in ones cancel + refund;
    no defender-side path may cancel a locked-in attack. In the `feature/exchange-rulings` PR (agent) = **PR #274 MERGED** (`fd5204c`, Rocky "merge the pr" before the review fixes; not deployed). Its review fixes (end-of-round race
    on an unlocked attacker, deleted defender never settled, settle BEFORE advancing the table, End Combat settles, nits) go in a NEW
    PR from main (agent, `fix/exchange-rulings-review`) = **#275 MERGED** (`b4ace91`, two review rounds).
    **DEPLOYED 2026-12-06 ~14:55 CST (Rocky: "merge it when the fixes are in, then deploy"): main `b4ace91` live** — everything
    #259–#275. Image sha256:192579b4…, pod threa-7d7ddd59c9-*. No migrations (schema 7). Backup first:
    `threa-db-backups\threa.db.bak-20261206-145247-pre-deploy-275` (db-pull, integrity ok, 16 chars / 86 items / 9 players / 1 table).
    **Rocky 12-06 (decision):** pending pools are processed when time changes — that's the design; End Combat's settled hits wait
    for the next time advance. Recorded in design/TARGETED_EXCHANGE.md by **#276** (`96fb092`, docs only; not deployed, no need).
    **Rocky 12-06 (decision, B5 question): a NEW wound with healing time 0 = manual healing only** (as the form says; was the
    severity default). **#283 MERGED** (`56591a3`, NOT deployed, no migration): form sends 0; review fixes: healing time in long
    (int overflow made huge times heal at once), GameRules.SecondsPerRound.
    **#284 MERGED** (`87d724f`, NOT deployed, no migration): the raw `ex.Message` displays are DONE — 27 catch-all handlers +
    UserEditModal's BusinessException.Message → `UserErrors.Describe(ex)` + `Logger.LogWarning` (ILogger in 16 components). The 9
    `catch (InvalidOperationException)` handlers (reload/unload/medical/activate/inventory/combat log) deliberately still show the
    services' refusal text. Review fixes: `Describe` maps a wrapped SecurityException to NotAllowed; GM character sheet reloads its
    edit copy on a concurrency refusal.
    **DEPLOYED 2026-12-06 ~18:30 CST (Rocky: "deploy it"): main `5d1b616` live** (#276–#282), image sha256:fc83c6a4…, pod
    threa-57cf45d96f-*. No migrations (schema 7). Backup first: `threa-db-backups\threa.db.bak-20261206-182419-pre-deploy-282`
    (integrity ok, 16 chars / 86 items / 9 players / 1 table). Live check: /health + /login 200, Bootstrap bundle served.
    **Follow-ups DONE 12-06 (all merged, main `5d1b616`, no migrations):** #278 `2f86bd6` DAL ids via RETURNING Id,
    upserts; EffectDefinitionDal/ManaDal reads now take the row id (were always 0); ManaDal current mana = one json_set. #279 `8d18e4b`
    Bootstrap 5.1.0 bundle JS loaded (GM table tooltips work; text in `data-tooltip`, one instance per element). #280 `1c16f1a`
    BoostSelector `Value` (follows the page's reset) + re-reports the AP/FAT split when it changes (Anonymous Action Roll was disabled
    after a cost change on main). #281 `212d5eb` (agent) item editor: ranged→melee clears ranged settings
    (`ItemTemplateEdit.MatchRangedSettingsToWeaponType`), tag Enter one press, commas refused (`GameMechanics/TemplateTags.cs`, NPC
    templates too), ranged implant weapons get ranged settings (IMPLANTS_SYSTEM.md arm-mounted guns), no Thrown implant type. #282
    `5d1b616` GmTable dead session/health methods removed; Magic tab known spells = `SkillEdit.IsSpell` (listed every ordinary skill);
    readme pool formulas fixed. **Rocky 12-06 (decision): skip Pause/Resume/End session buttons for now** (Pause only freezes GM time + the NPC
    agent, players can still act, and no Resume shows on a paused table; End is one-way and as written skips End Combat's
    exchange settling — if ever added, End must go through TableTimeService + confirm). Left: item editor Thrown on/off clears ammo fields (deliberate, hidden while thrown); implant list still has Unarmed.
    My decision (follows the ruling, tell Rocky): End Combat settles open exchanges like End round; a deleted/absent defender →
    cancel + refund (they didn't escape, they're gone). Two page ledgers now exist (DefenseLockInLedger for the GM
    table, LockInLedger for Play): both go away with the server-side pay/refund move (next).
    **Rocky 12-06 answers to (a)-(c) below:** (a) a shield block is ITS OWN defense, as coded (fix COMBAT_SYSTEM.md, not the code);
    (b) YES: move pay/refund of targeted exchanges to the server-side exchange (TargetingInteractionManager + CombatService), pages
    just ask; (c) the GM character modal's lock-in bug gets fixed by that move, not separately.
    Questions as asked: (a) COMBAT_SYSTEM.md says a shield block can be ADDED to dodge/parry (layered); both code paths treat
    it as its own defense vs passive TV — which? (b) design change: payments/refunds of a targeted exchange are tracked per PAGE (Play,
    GM table, GM character modal) so leaving the page / closing the circuit / failed saves can lose refunds; proposal: the server-side
    exchange (TargetingInteractionManager + CombatService unit of work) owns pay/refund. (c) CharacterDetailModal (GM's character modal)
    has the same pay-save-confirm bug as Play's lock-in (not fixed yet).
    Ranged follow-ups (pre-existing): New Attack keeps old boost/cost in `setup`; weapon switch keeps unsupported fire mode and
    OnParametersSet resets fire mode on every re-render; anonymous result shows RV as "SV"; extra damage not shown on anonymous result;
    insufficient-ammo shot logged as normal; AOE TV adds burst/suppression; "+-N"; targeted path unreachable; abandoned rolled shot
    paid but ammo not taken; OutOfRange TV int.MaxValue in list; AOEFromAmmo never set; dodge adjustment kept for non-dodgeable weapon.
  - **Follow-up list: pre-existing bugs the split reviews found (each changes behavior: own PRs, ask Rocky where a rule is involved):**
    - Combat tiles (CombatView/CombatSkillsGroup): Bearing tile rolls PHY (should be SOC); unlearned standard skill rolls at full
      attribute (should be level 0, attribute - 5); learned skill tile drops skill id + pre/post-use concentration; CombatContent
      equipment not refreshed when the owner passes a new character (only while filteredSkills empty); Target tiles' tooltip no reason.
    - Defend screen: **successful shield block never reaches damage resolution** (shield doesn't absorb); chosen defense + boost snap
      back to stance default on re-render; unlearned Dodge AS 0 (targeted path: level 0); active defenses offered when CanAct fails;
      passed-out can use passive; armor listed twice (race in LoadEquippedArmor); durability bar 10/10 default + no clamp; boost
      selector not reset on defense/cost change; shield name unreadable in dark theme.
    - GM table: NPC defense lock-in/accept damage save a stale NPC with no try/catch (ConcurrencyException drops the GM's circuit);
      RefundNpcDefenseAsync loses the refund if the save fails; Spawn NPC keeps the old theme's templates; approve join request reports
      failure if the refetch fails; async void Dispose; raw ex.Message in several places (incl. activity log); tooltips never work
      (bootstrap JS not loaded: `bootstrap is not defined` on every render); unused PauseSession/ResumeSession/EndSession/GetHealthStatus.
    - Item editor: ranged → melee weapon type keeps ranged settings; tag + Enter needs two presses; implant weapon can be a ranged type
      but never gets ranged settings; tag with a comma splits on reload; thrown on/off clears ammo type/capacity; ItemTemplateDal insert
      stores `"Id":0` in the JSON and uses last_insert_rowid() (CLAUDE.md says RETURNING Id).
  **12-06 late: one effect mechanic (Rocky's answer 4) = PR #285 MERGED** (`57ec1e0`, NOT deployed, **migration 8**: EffectTemplates.NextEffectJson):
  any effect can carry a `NextEffect` (starts when it runs its course, never on removal; timed from its end; chains; a copy of a template);
  `EffectType.Drug` (12) with `DrugBehavior` (crash = next effect, `DrugCrash`), SpellEffect -> GenericEffectBehavior; Debuffs read
  EffectState too. GM picker "When it ends, then" in effect form, batch add and item effect dialog. **Behavior changes to tell Rocky:**
  GM Spell Effect and Debuff modifiers now apply (live templates Weakened STR -2, Suppressed AS -5 come alive). **Open questions:**
  time skip ticks still-active effects up to 100x (pre-existing); Condition templates' modifiers (Stunned -4, Blinded -6) still ignored;
  on-hit effects don't carry a next effect.
  **Rocky 12-06 answers on #285's questions (decisions):** (1) in a time skip an effect operates only for as long as it was
  scheduled (its own rounds within the skip), not arbitrary ticks (the 100-iteration loop ticked every active effect up to 100x);
  (2) Condition templates' modifiers STACK with the condition's built-in rules (Blinded -6 template + built-in -4);
  (3) on-hit (attack) effects should carry a next effect too. One PR each.
  **12-06/07 late, all MERGED, NOT deployed (deploy needs a DB backup first: migration 8 from #285):**
  #286 `227b9ef` Conditions apply the effect form's modifiers, stacking with built-in rules (live Stunned -4 / Blinded -6 templates now apply).
  #287 `7f16d9b` (agent) on-hit effects carry their next effect (AttackEffectGrant.NextEffect; dialog picker for attack effects).
  #288 `1fc8670` **time skips are simulated rounds** (Rocky 12-06: "in rounds" End round as is; "out of rounds" a skip must equal N rounds,
  efficiently, no accidental deaths from skip-only processing): CharacterEdit.AdvanceTime jumps quiet rounds; IEffectBehavior
  RoundsUntilNextAction/SkipQuietRounds; EndOfRound now adds time-mark recovery (VIT 1/hour, FAT at VIT 4/3/2), which rounds lacked;
  TimeSkipSimulationTests = equivalence. Consequence: untreated Moderate+ wounds kill over skips (as in rounds).
  #289 `b6b144a` **GM warned before a skip** that would kill or knock out anyone (preview on copies; Skip anyway / Cancel); solo play too.
  Rocky's model (12-06): effects act only at their scheduled times; no looping through ticks that do nothing.
  Open (agent's question): no editor sets a next effect on a buff's on-hit grant or a round's structured OnHitEffect (JSON only).
  **DEPLOYED 12-06 ~22:34 CST: main `b6b144a` live (#283-#289)**, image sha256:0463faaf..., migration 8 applied (schema 8, counts unchanged). Backup threa-db-backups\threa.db.bak-20261206-223228-pre-deploy-289.
