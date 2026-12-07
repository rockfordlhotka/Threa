# Threa TTRPG Assistant - Claude Code Instructions

## Project Overview

Threa is a **TTRPG (tabletop role-playing game) Character Sheet Assistant** that helps players manage and play their characters, and helps GMs manage games including time flow, spell effects, combat, and more. Built with .NET 10, CSLA.NET 10 business objects, and Blazor Web App (SSR + InteractiveServer).

## Architecture

| Layer | Project | Purpose |
|-------|---------|---------|
| Domain/Business | `GameMechanics` | Game rules, CSLA business objects, resolvers, domain services |
| Data Access | `Threa.Dal` | Interface-only; defines `I*Dal` contracts and the DTOs |
| Data Implementation | `Threa.Dal.Sqlite` (folder `Threa.Dal.SqlLite`) | The only DAL implementation: SQLite, mostly JSON documents per row |
| Presentation | `Threa.Client` | Blazor UI components and pages. Built with the WebAssembly SDK, but every page renders as static SSR or InteractiveServer; there is no remote data portal |
| Server | `Threa` | Blazor Web App host; the NPC agent MCP endpoint (`Threa/Mcp`) |
| Messaging | `GameMechanics.Messaging.InMemory` | In-memory pub/sub using Rx.NET |
| Admin CLI | `Threa.Admin` | Console admin tool. Its appsettings point at the LIVE database |
| Tests | `GameMechanics.Test` | MSTest tests, each class on its own SQLite file (no mock DAL) |

`Sql/` holds SQL Server schema sketches for a possible future relational schema; nothing uses them.

### Key Design Patterns

- **CSLA.NET Business Objects**: Domain entities extend `BusinessBase<T>`, `BusinessListBase<T,C>`, `ReadOnlyBase`/`ReadOnlyListBase` or `CommandBase`, with `[Create]`, `[Fetch]`, `[Insert]`, `[Update]`, `[Delete]`, `[Execute]` and the child equivalents
- **Repository Pattern**: DAL interfaces in `Threa.Dal`, implementations inject via DI
- **Domain services**: newer rules code lives in services that load and save BOs through `IDataPortal` (e.g. `CombatService`, `TableTimeService`, `RoundPhaseService`, `NpcAgentActions`); pure rule calculations are static, testable resolvers taking an `IDiceRoller`
- **Deterministic Testing**: Use `DeterministicDiceRoller` for predictable test outcomes

### Saving characters (the save model)

- CSLA's default **clone on save** is in effect: `SaveAsync`/`UpdateAsync` return a NEW instance. Always keep the returned object (`character = await character.SaveAsync()`); the old one is stale.
- **One owner saves.** The Play page and the GM's character modal own their character and implement `ICharacterOwner` (`Threa.Client/Services/CharacterOwner.cs`), cascaded to their tabs. Components change the character and save through `CharacterSaving.SaveAsync(Owner, Character)` (or the owner's `OnCharacterChanged`), never by saving it themselves.
- **Small edits are commands** (a unit of work on the stored record), not whole-graph saves: e.g. `CharacterNarrativeUpdater`. Run them through `Owner.ChangeAndReloadAsync(...)` so they don't race the owner's saves; a dialog (which can't receive the cascaded owner, so it gets `Owner` as a dialog parameter) uses `CharacterSaving.RunCommandAsync(Owner, ...)`, which returns the command's error for the dialog to show. The GM's changes to a character at their table are commands in `GameMechanics/GamePlay/GmCharacterCommands.cs` (table GM only; character must be at the table; its clock is brought up to the table's first): `PoolAdjuster` (pending damage/healing), `EffectRemover` (effects and wounds), `WoundSetter`, `EffectSetter`, `WalletSetter`, `NpcVisibilitySetter`, next to `PassedOutSetter`, `CharacterReviver`, `GmNotesUpdater`, `NpcArchiver`/`NpcRestorer`
- State a BO keeps in plain fields must survive the clone: carry it in `OnGetState`/`OnSetState` (see `CharacterEdit`, `AttributeEditList`). A fetched `CharacterEdit` loads its equipped items, skill-chip grants and the skill definitions (`SkillDefinitions`, which `SkillLookup.Resolve` and `DefenseOptions.For` use by default) and carries them this way, so every ability score includes item bonuses wherever the character was loaded. After changing items, reload the character (the owner's `ChangeAndReloadAsync`).
- **Optimistic concurrency**: characters and tables carry a row `Version`. A save from a copy loaded before someone else's save is refused with `ConcurrencyException` (wrapped in a `DataPortalException`) instead of overwriting it. Owners reload on it (`UserErrors.IsConcurrency`) and show the message; the user makes the change again. Read-modify-write code (commands, services) does its load and save inside one `IUnitOfWork.RunAsync`, so nothing can land in between (see `CharacterNarrativeUpdater`, `TimeAdvancementService`).

### Data access (SQLite)

- **Schema**: every table, index and data fix is a numbered migration in `Threa.Dal.SqlLite/SchemaInitializer.cs`, applied once on first use and recorded in `SchemaVersion`. Add a migration at the end; never edit a released one, and never put DDL in a DAL.
- **Connections**: `SqliteDatabase` (a singleton) opens a pooled connection per DAL call: `using var connection = _db.Open();` then `connection.CreateCommand(sql)`. Nothing holds a connection across calls.
- **Transactions**: wrap multi-statement writes in `IUnitOfWork.RunAsync(...)` (`SqliteDatabase` implements it). Every DAL call inside joins the unit's connection and transaction (`BEGIN IMMEDIATE`); a nested unit joins the outer one. Don't start background tasks inside a unit.
- **Single-field changes** to a JSON row use `json_set` in one `UPDATE` (see `TableDal.UpdateGmNotesAsync`), not read-modify-write.
- **Deletes cascade in code** (there are no foreign keys): deleting a character, table or item removes the rows that belong to it.
- **Not found**: a getter whose result type is nullable (`Task<Player?>`) returns null for a missing row; one whose result isn't (`Task<Character>`) throws `NotFoundException`. An update by id that matches no row throws `NotFoundException` (characters and players deleted since they were loaded, items, effects, GM notes, table NPCs, images); a delete of a missing row does nothing. Exceptions: connection-status updates and `ManaDal.UpdateCurrentManaAsync` quietly match nothing.
- **Errors**: `NotFoundException` and `ConcurrencyException` pass through (and `DuplicateKeyException` where an interface promises it for one unique key, e.g. `ISceneDal.AddTokenAsync`'s one token per character per scene); anything else is wrapped in `OperationFailedException` with a fixed message (never the SQL error text; the cause is the inner exception). The DAL doesn't log or swallow: callers that can carry on (e.g. `PlayerConnectionTracker`) catch and log with `ILogger`.
- **Rules stay out of the DAL**: what may be deleted (not the Human species, core magic schools or system effect templates: `SpeciesEdit`, `MagicSchoolDefinitionEdit`, `EffectTemplateDeleter`) and the password-recovery lockout (`RecoveryAttempts`, next to the sign-in `PasswordAttempts`; the DAL only says whether an answer matches its stored hash, `IPlayerDal.SecretAnswerMatches`) are GameMechanics', and so are the equip and container rules (`ItemManagementService`: the item DAL's `EquipItemAsync` stores that one item's slots, `MoveToContainerAsync` its container). A DAL stores and reads; it doesn't decide
- New rows get their id with `INSERT ... RETURNING Id` (connections are per call, so `last_insert_rowid()` on another connection is wrong).
- **Binary data** (battle map images, `MapImages`) is a BLOB in the same database, written and read as streams (`SqliteBlob`, never one `byte[]`), stored once per SHA-256 and uploader. `IMapImageDal.OpenReadAsync` returns a stream that holds its connection until disposed. Images are served by `GET /maps/images/{id}` (`Threa/Services/MapImageEndpoint.cs`), which asks `MapImageService.ReadAsync` (GameMechanics) who may see them; uploads go through `MapImageService.UploadAsync` (type and size sniffed from the bytes, caps there). Maps are `MapEdit`/`MapList` (`GameMechanics/Map`, owner GM or admin); design/BATTLE_MAP.md "Built (stage 2)". Universal VTT files (.dd2vtt) import through `MapImportService` (`UniversalVtt` parses and applies; walls/lights from a file are `Imported`, so a re-import replaces only those; the file's base64 image is necessarily one `byte[]` in memory before the streamed upload)
- **Battle map scenes** (design/BATTLE_MAP.md "Built (stage 3)"): `Scenes` and `SceneTokens` (`ISceneDal`; one row per token, a move is one `UPDATE`). A table's active scene is the `GameTables.ActiveSceneId` column, set only by `ITableDal.SetActiveSceneAsync` (table saves never write it). Changes are the commands in `GameMechanics/Map/SceneCommands.cs`, which publish a `MapUpdateMessage` (`IMapUpdateService`) after their unit of work; a page fetches its viewer's `SceneView` (a player's leaves out hidden NPCs' tokens) and never builds one itself. `MapImageUses` indexes which maps and scenes place each image (kept by `MapDal.SaveMapAsync` and new scenes); image access reads it, not a scan of the documents (a player at the table may download only images on player-visible layers of the active scene: `AccessChecks.CanReadMapImageAsync`). The canvas is `wwwroot/js/map/threa-map.js` over a vendored PixiJS (no JS build). Walls and doors (design/BATTLE_MAP.md "Built (stage 4b)") change only through `MapWallEditor` (library map), `SceneWallEditor` (scene; `ISceneDal.SaveSceneDocumentAsync` inside the unit of work) and `DoorSetter` (a door's state in place, `ISceneDal.SetDoorStateAsync`), each sending a change, not a document; geometry gets a document's walls in meters from `MapWallMapping.ToGeometry`; a player's `SceneView.Walls` holds only ordinary doors (`MapWallList`), and a player's `TokenMover` stops at walls (`MapMoves.Check`)
- Test data comes from `GameMechanics.Test/TestDataSeeder.cs` (the players directly, everything else through the DAL interfaces); the app never seeds.

## Core Game Mechanics

**Always reference** `design/` for authoritative rules:

- **Dice System**: 4dF+ (exploding Fudge dice) - see `IDiceRoller.cs` (`RandomDiceRoller`, a thread-safe singleton). Everything that rolls takes the injected roller: services by constructor, business objects as `[Inject] IDiceRoller` in their data portal methods (a new character's attributes), methods by parameter (`RerollAttributes(dice)`); `Roll4dF()` is the non-exploding attribute roll. There is no static dice class
- **Ability Score**: `AS = Attribute + Skill Level - 5 + Modifiers`
- **Action Resolution**: `AS + 4dF+` vs Target Value (TV); Success Value (SV) = Roll - TV
- **Health Pools**: `Fatigue = END + WIL - 5`, `Vitality = (STR × 2) - 5`
- **Action Points**: Max AP = total skill levels / 20 (minimum 1). Max limits **recovery** only; a character can hold more AP than Max
- **Eight Attributes**: STR (Physicality), DEX (Dodge), END (Drive), INT (Reasoning), ITT (Awareness), WIL (Focus), PHY (Influence), SOC (Bearing)
- **Fixed numbers live in `GameMechanics/GameRules.cs`**: a round is 3 s, a turn 10 minutes (600 s), the standard TV 8, a critical SV 8. Use the constant, not a literal
- **Armor always absorbs**; the armor skill check's RV only shifts the amount (GAME_RULES "Defense Sequence")
- **Passing out** (`GameMechanics/Consciousness.cs`): checked once per round in `CharacterEdit.EndOfRound` (a time skip runs its rounds), after the pools are applied. FAT 0 / VIT 1 → out; FAT 3/2/1 or VIT 3/2 → Focus vs TV 5/7/12 or 7/12 (one roll, higher TV) or out. Out comes to at FAT and VIT 4+, or on a Focus success at the same TV. `IsPassedOut` is saved with the character; the GM sets/clears it with the `PassedOutSetter` command, which also sets `PassedOutByGm` (no automatic come-to: only the GM brings them round). There is no per-action Focus roll
- **Death and the chronicle**: `CharacterEdit.CheckDeath()` (from `EndOfRound`, after the pools are applied; a death during a time skip is dated when it happens) sets `DiedAtGameTime` when VIT reaches 0. The dead can't act (`CannotActReason`), are defenseless (`TargetingDefenderData.IsDefenseless`, set in `CombatService.AttachDefenderEquipmentAsync`: the attack hits; the Play page's Defend screen the same, `LocalDefense.Hit(..., defenseless)`), skip round processing, and are left out of the round timeline (`TableCharacterInfo.IsDead`). The GM revives with the `CharacterReviver` command (VIT 1; optionally clearing wounds and damaging effects, `Revival.IsDamaging`); in local play (no table) the owner uses `LocalCharacterReviver`. The chronicle is `Character.Events` (saved; `CharacterEvent`/`CharacterEventKind`): first played (`CharacterChronicle.RecordFirstPlayedAsync`, from every join path), deaths, revivals; birth comes from `Birthdate` (`CharacterEdit.GetChronicle()`). Effects are judged on FAT/VIT as they stand (pending pools count once applied)
- **An action's AS** (`GameMechanics/ActionAbilityScore.cs`): the skill AS is `SkillEdit.AbilityScore` (attribute with low-pool penalties, level, equipped items' skill bonus, chip bonus, effects and wounds) and nothing is added on top again; then + boost + `ActionAbilityScore.MultipleActionPenalty` (-1 once the character has acted this round, not cumulative), read **before** `ActionsTakenThisRound += 1`. No-skill actions use `ActionAbilityScore.ForAttribute`. The targeted path carries it in `TargetingAttackerData`/`TargetingDefenderData.MultipleActionPenalty` (set by `AttackOptions`/`DefenseOptions` when they build the action; passive defense gets 0). The round's AP state (actions taken, AP spent, AP locked by resting) is saved with the character and reset by `ActionPoints.EndOfRound`
- **Parry** (COMBAT_SYSTEM.md "Active Defense: Parry"): a paid parry is an action; parry mode (`CombatService.EnterParryMode`, an action) makes parries free (`RollFreeParry`, `GetDefenseCost`), but a boost is always paid (as a cost that isn't an action). A parry uses the weapon skill's current AS. Paying for any non-parry action ends parry mode (`CombatService` charges end it, not opening an action); a refund of a cancelled attack or defense restores it (`TargetingAttackerData`/`TargetingDefenderData.ParryModeSkillName`, set when paid)
- **Concentration under attack** (CONCENTRATION_SYSTEM.md "Concentration Checks"): `CombatService.CheckConcentrationUnderAttack` (an active defense breaks it; a passive defense makes a Focus check vs the attacker's AV, hit or miss, -1 per 2 damage) and `BreakConcentrationIfIncapacitated`. In targeted combat `ApplyHitAsync` does both when the exchange resolves (`ExchangePayments` applies it then, once; a miss too, saving on `HitOutcome.ConcentrationNote`), and `ApplyAttackerAftermath` breaks the attacker's at resolution (a cancelled attack doesn't). On the Play page the Defend screen asks before an active defense ends it, and a passive defense hit passes the AV on to damage resolution (`DefenseHitData.ConcentrationCheckAV`) so the check includes the damage
- **Skill and attribute checks**: `CombatService.UseSkill(character, SkillCheckContext, tv, cost, boost)` / `CheckAttribute` (refusals from `SkillCheckRefusal`), used by the Play page's Use Skill and Action and the NPC agent's `use_skill`: an action that ends concentration; pre-use concentration starts instead of a roll; post-use concentration starts on a success. `SkillCheckContext.Find` resolves a skill by name or id (own, else chip-granted). The Actions tab's standard skill tiles check `StandardSkills.CheckContexts` (`SkillCheckContext.ForAnyone`: a learned or chip-granted skill as `Find` gives it, with its id and concentration, as Use Skill has it; an unlearned one at level 0, attribute - 5, as `SkillLookup.Resolve` gives it)
- **Sprinting** (MOVEMENT.md): `CombatService.Sprint` with a `SprintKind` (refusals from `SprintRefusal`), the Play page's Sprint tile: an action, no roll, up to 9 m (`Sprinting.Meters`); a full-round sprint (25 m) only before acting this round, and it holds the round's other AP (`ActionPoints.HoldRestOfRound`). Free positioning (4 m) needs no action
- **Movement on the battle map** (design/BATTLE_MAP.md "Built (stage 8)"): in combat a player's `TokenMover` move is metered (`MapMovement`: the checked path's meters added to the token's `MovedThisRound`; the round's limit from the token's `RoundSprint`, the highest sprint taken, one range category lower through difficult terrain); past it the move isn't made and `SprintOffer` says which sprint would allow it, and `TokenMover` with a `SprintKind` pays it through `CombatService.Sprint` on the stored character and moves in one unit of work (the Play page through its owner). The Sprint tile records its sprint on the token (`TokenSprintRecorder`). The GM's moves are never metered (an NPC's are recorded). `TableTimeService` clears the round's movement (`ISceneDal.ClearRoundMovementAsync`) on round advance, time skips and combat's start and end. A moved token fills in `IsMoving` on a ranged attack and on the defense against one (a default; an agent's explicit `moving: false` wins); leaving an opponent's reach is logged for the GM
- **Rest, reload and unload**: `CombatService.Rest` (refusals from `RestRefusal`; ends parry mode) and `WeaponReloadService` (`GetAmmoSourcesAsync`, `CompatibleSources`, `PlanReload`/`PlanUnload`, `ReloadAsync`/`UnloadAsync` with `ReloadRefusal`/`UnloadRefusal`), used by the Play page's Rest, Reload and Unload and the NPC agent's `rest`, `reload` and `unload`. Reload and unload are actions that end concentration, planned from the stored ammo counts and paid in memory; a magazine or one round is immediate (once the payment is saved, `MoveAmmoAsync` moves the rounds through `ItemManagementService`; the agent does both in one unit of work), more loose rounds take concentration and the time system moves them. Stowed ammo is a source too: `AmmoSourceInfo.StowedIn`/`RetrievalAP` (`ContainerRules.RetrievalAP`, each container's `ContainerRetrievalAP` added up), and `WeaponReloadService.ReloadCost` adds it to the reload's cost (`ReloadRefusal`/`ReloadAsync`; the inventory's own reload dialogs add it the same way)
- **Medical treatment**: `CombatService.Treat` (refusals from `TreatmentRefusal`), used by the Play page's Medical and the NPC agent's `treat`: an action that ends concentration, rolled by `MedicalResolver` vs TV 8. A success starts the healer's MedicalHealing concentration (the skill's post-use rounds, at least 1), and the time system heals the patient (the healer or another character at the table) when it completes; a patient not at the table (`targetId` null) is reported for the GM. The targeted Medical Action does the same at resolution (`CombatService.ApplyAttackerAftermath`, `AttackerOutcome.TreatmentNote`; the skill's SV bonus is in `TargetingAttackerData.MedicalSvBonus`). Medical skills are `MedicalSkills.IsMedical` (Medical category, or a known id/name); their post-use rounds are the treatment time, so a plain Use Skill check with one starts no concentration (`SkillCheckContext.For`). A character without Focus rolls it at level 0 (`Consciousness.FocusAbilityScore`), for staying conscious and for concentration checks
- **Changing equipment** (EQUIPMENT_SYSTEM.md "Changing Equipment in Combat"): `EquipmentService` (`ChangeAsync` with an `EquipmentRequest`: equip, unequip, load/unload a skill chip; `RefusalAsync` checks without changing), used by the Play page's inventory (through the owner's `ChangeAndReloadAsync`) and the NPC agent's `equip`/`unequip`. Free out of combat; in combat what's in hand, jewelry and chips are actions (paid, end concentration), other worn gear is refused (`EquipmentRules.InCombat`). Slot rules are `EquipmentRules` (`TargetSlots`, `IsSlotCompatible`); one unit of work loads, pays, changes the items through `ItemManagementService` and saves
- **Activating items** (ITEM_EFFECTS_SYSTEM.md "Activating Items"): `ItemActivationService` (`ChangeAsync` with an `ActivationRequest`: activate/deactivate a toggleable effect of any equipped item, or use an item; `RefusalAsync` checks), used by the Play page's Activate screen (`ActivateImplantMode`) and inventory Use (through the owner's `ChangeAndReloadAsync`) and the NPC agent's `toggle_effect`/`use_item`. A toggle costs its `ToggleApCost` (not an action); using an item is an action that applies its On Use effects (timed from the character's clock, `EffectRecord` `CreateFromItemAt`), and a consumable/food/drink is used up
- **Skill XP** (SKILL_PROGRESSION.md "Spending, Lowering and Removing"): `SkillAdvancement` prices, buys (trained or untrained cost), lowers (creation only), removes (skills added since the load, refunding their XP spent) and sets NPC template levels; a skill's `TrainedDifficulty`/`UntrainedDifficulty` come from its definition (set on create and fetch, not stored with the character). The character, magic and Play skills tabs call it; none prices XP itself
- **Attributes**: while a player character is being created a base value stays within 6-14 (`GameRules.MinAttributeBase`/`MaxAttributeBase`, an `AttributeEdit` rule; NPCs and templates are the GM's and may go beyond) and the sum stays the same; once a character is activated its player can't change or reroll attributes, while a GM or administrator still can (the GM's character sheet) (`AttributeEdit.IsBaseValueEditable`, `CanWriteProperty`)
- **Containers and carrying** (GAME_RULES_SPECIFICATION.md "Inventory and Carrying Capacity"): `ContainerRules`: containers nest to any depth (`ItemManagementService.MoveToContainerAsync` refuses only a loop, a non-container, an ammo container (reload instead) and a non-chip into a Skillwire); `Destinations` lists where an item can go (`HoldsItems`: not magazines or Skillwires), `ContainersAbove` its chain; `Load` counts each held item with what's inside it times the container's weight reduction (a Bag of Holding lightens bags inside it too), volume by the held items' own size; `CapacityWarning` checks the target and every container above it (cumulative limits) and `TypeWarning`: warnings, not refusals; `CarriedWeight` the same way from the top; `CarryingCapacity` from the character's current STR via `Encumbrance`. A magazine's rounds are a count on it (`AmmoContainerState`), not items, so a loaded magazine goes into a bag. The Play inventory's "Put in..." lists every destination by path, and its container panel opens bags inside bags (Open / up)
- **Table theme and setting** (CURRENCY_SYSTEM.md "Settings and the Table's Theme"): a character's `Setting` is its table's theme. The GM switches it with the selector on the GM table, which runs `TableThemeSetter` (table GM; the table's theme and every character's setting at it in one unit of work; then the page publishes "ThemeChanged" and Play pages reload); the join paths (`JoinRequestProcessor`, `TableCharacterAttacher`, `NpcRestorer`; `NpcSpawner` creates with it) call `TableSetting.AlignCharacterAsync`. No page sets `Setting` to sync it. Changing the setting keeps the wallet's other currencies (`WalletEditList.AddMissing` adds the new setting's at zero); pages show and change `CharacterEdit.CurrentWallet` (the current setting's), not `Wallet`
- **Time skips are simulated rounds** (TIME_SYSTEM.md "Time Skips Are Simulated Rounds"; Rocky 2026-12-06): `CharacterEdit.AdvanceTime(target)` runs the rounds to `target` exactly as that many `EndOfRound`s would, but jumps runs of quiet rounds in one step (`QuietRounds`/`SkipQuietRounds`: no pending pools, FAT and VIT 4+ and conscious or knocked out by the GM, AP full, no recovery time mark, no effect acting or expiring). Each effect behavior says when it next acts (`IEffectBehavior.RoundsUntilNextAction`, default every round) and moves its counters on over jumped rounds (`SkipQuietRounds`). It returns each death, pass-out and come-to with its game time (`TimeAdvance.Events`) and stops after a round in which a concentration completed (`TimeAdvancementService` carries out the deferred action, then continues). `EndOfRound` also adds the time-mark recovery (1 VIT an hour below max; FAT 1/minute at VIT 4, 1/30 minutes at VIT 3, 1/hour at VIT 2). `ProcessTimeSkip(unit, count)` is `AdvanceTime` over the skip. `TimeSkipSimulationTests` holds skip == N rounds for each kind of effect: add a case there when a behavior gains a `RoundsUntilNextAction`. Before a skip the GM table asks if anyone would die or pass out (TIME_SYSTEM.md "Warning the GM Before a Skip": `TableTimeService.PreviewAdvanceAsync`/`PreviewSetTimeAsync` run it on copies, never saved, `TimeSkipPreview`)
- **Effects ending: the next effect** (EFFECTS_SYSTEM.md "When an Effect Ends"; Rocky 2026-12-02: one effect mechanic for drugs and spells): any effect can carry a `NextEffect` (`EffectRecord.NextEffect`; on `CharacterEffect`, `ItemEffectDefinition`, `EffectTemplateDto`/`EffectTemplate` too, a copy, chainable via `Then`). `EffectList` starts it when the effect runs its course (expiry, or a behavior's `CompleteEarly`), timed from when the effect ended; never on removal (cure, dispel, antidote, GM removal, interruption). A time skip plays a chain out in order. On-hit effects carry it too (Rocky 2026-12-06: `AttackEffectGrant.NextEffect`, copied from the item effect and put on the record by `AttackEffectService.ApplyGrant`, for the target or the attacker). The GM picks it from a template (`NextEffectPicker` in the effect form and the item effect dialog, for a used or picked-up item's timed effect and an attack's timed effect on the target or the attacker; `EffectTemplate.ToNextEffect`). Drugs have their own type (`EffectType.Drug`, `DrugBehavior`: a `DrugState` drug keeps doses/overdose/interactions; a GM-made one is an ordinary effect) and a drug's crash is its next effect (`DrugCrash`). Spell Effects use `GenericEffectBehavior`; Debuffs read the effect form's `EffectState` as well as their own `DebuffState`; Conditions apply it too, stacking with their built-in rules by name (Rocky 2026-12-06)
- **Stances** (COMBAT_SYSTEM.md "Combat Stances"): `CombatStance` Normal / ParryMode / DodgeFocus / BlockWithShield, kept as a CombatStance effect (`CombatStanceBehavior.GetStance`). Change it through `CombatService.SetStance` (refusals from `StanceRefusal`), as the Play page's chips and the NPC agent's `set_stance` do. The stance picks the default defense (`DefenseOptions.PreferredDefense`)
- **Paying for actions**: one way, `ActionPoints.PayAction(cost)` / `RefundAction(cost)` (cost from `ActionCost.For(costType, apBoost, fatBoost)`; check `CanPay` first): AP off Available and into Spent, FAT off current FAT at once (not the pending pool; spending the last FAT applies the FAT-0 penalty with the VIT damage taken at once, `Fatigue.Spend`), the action counted. `CanPay` also requires `CharacterEdit.CanAct` (not passed out, FAT > 0, VIT > 1; the place to add other conditions such as paralysis); use `CannotActReason` for messages. Costs that aren't actions (buying time, item toggles) use `ActionPoints.Pay`/`Refund` (spent, not counted). Never edit `Available`/`Fatigue.Value` by hand to pay. Resting (`ActionPoints.Rest`) needs `CanRest`: nothing spent and no action taken this round

### Combat Flow (live)

Targeted exchanges (Play, GM table, NPC agents):
1. `AttackOptions` / `DefenseOptions` build `TargetingAttackerData` / `TargetingDefenderData`. With a battle map up (design/BATTLE_MAP.md "Built (stage 7)"), `MapQueries.GetFactsAsync` gives the distance, range value, line of sight and suggested cover between the two tokens (`Unknown` without a scene or a token: nothing changes) and `AttackOptions.WithMap` fills a ranged attack's `Range` from the weapon's range values and sets `MapRefusal` (no line of sight, beyond Extreme, melee out of reach: refused for players and NPC agents; the GM table's character modal can `AllowedByGm`); the defender's cover starts at `MapTargeting.DefenderCover` (ranged only). Every builder calls it: the Actions tab (`CombatContent`), the Play page's Map tab (`Play.MapTargeting.cs`), the GM's character modal and `NpcAgentActions`
2. `TargetingInteractionManager` runs the exchange (one lock per exchange; resolves exactly once)
3. `TargetingResolver` (melee, ranged, medical) resolves it; `MultiDamageResolver` applies shields/armor and `DamageTables` gives the damage dice
4. `ExchangePayments` (a singleton; pages and agents call it through the scoped `TargetedExchange`, as the caller) owns what the sides pay (design/TARGETED_EXCHANGE.md): `LockInAttackAsync`/`LockInDefenseAsync` pay through `CombatService` on the character as stored (load, pay, save in one unit of work) and only then confirm the side (a refusal is a message; a side already locked in isn't charged again); a side unconfirmed (`UnlockAsync`, or its data changed) or an exchange called off (`CancelAsync`, or anyone's `TargetingInteractionManager.CancelAsync`: it follows the manager's `InteractionChanged`) is refunded once, on the stored character as whoever paid, with no page needed; a refund that fails stays owed and is retried (the exchange's next step, and every `RetryInterval`); a resolved exchange's payments are spent. **Rocky 2026-12-06**: the result lands at resolution, server-side: the owner applies the hit to the defender and the attacker's aftermath once, on the stored characters, as whoever locked in each side, logs them, and retries a failed save (`ApplyHitAsync`/`ApplyAttackerAftermathAsync`: `Applied`, `AlreadyApplied` or `Unavailable`; Accept Damage only acknowledges; it keeps the resolved exchange after the manager forgets it); when a round or combat ends (`TableTimeService` round advance, time skip or End Combat, before the table moves on and before the characters' round processing) `EndOfRoundAsync` settles each open exchange on its live state under its step lock: one whose attacker is locked in, against a defender still at the table, resolves (against a passive defense if the defender hadn't locked one in), the others are called off and refunded; nothing on the defender's side calls off a locked-in attack, but a defender gone from the table does (`MayCallOffForMissingTarget`); a GM locking in a player's side charges the player (the table's GM only). It publishes a `CharacterUpdateMessage` for each change; pages reload (no business object leaves it: each was loaded in its own scope). Pages keep no books

The Play page's own action modes in `Threa.Client/Components/Pages/GamePlay` (`AttackMode`, `DefendMode`, `SkillCheckMode`, `AnonymousActionMode`, `MedicalMode`, `RangedAttackMode`, `Reload`/`UnloadMode`, `DamageResolution`) take their actions through `CombatService` too: `RollAction` (AS + boost + multiple-action penalty read before paying, pay, roll with the injected `IDiceRoller`), `PayAction` (pay, return the penalty, for a roll made by a resolver), `RollFreeParry` (parry in parry mode; the boost is paid), `ShieldBlock` and `CheckPhysicality` (the same `CombatChecks` rolls as `TargetingResolver`; the Defend screen's shield block, as a targeted one, leaves the attack against the passive TV and its result goes with a hit to `DamageResolution`, `LocalDefense.Hit`, so the shield absorbs), `ApplyPhysicalityPenalty`, `ApplyDamageAsync` (what `ApplyHitAsync` applies, without on-hit effects: no weapon is known) and `ConsumeAmmoAsync(attackerId, weaponId, remaining)`. A mode doesn't pay, roll or apply damage itself (`TabPlayInventory`'s reload/unload and the parry-mode chip pay through `CombatService` too). **On-hit effects** of a targeted hit: the weapon's come from the weapon template at the defender's side (`ApplyHitAsync`); the loaded round's (its ammunition settings' on-hit effect or special effect, read by the one parser `AmmunitionProperties.ParseSpecialEffect`, and its item effects) are carried (`AttackEffectService.LoadedAmmoGrants`); the attacker's buffs' and equipped items' (`AttackEffectService.CarriedGrants`; an equipped weapon's only with an attack made with it, not one in the other hand: `CarriedOnHitGrant.GoesWith`) are taken when `AttackOptions` builds the attack and carried in `TargetingAttackerData.CarriedOnHitGrants` (the defender's side can't load the attacker), the target's applied in `ApplyHitAsync`, the attacker's own (`AppliesToAttacker`; the item effect dialog sets it as "Also puts an effect on: the attacker") in `ApplyAttackerAftermath`; an attacker effect's extra damage still hits the target. **Bonus damage** (Rocky 2026-12-04) is resolved with the hit: `AttackEffectService.BonusDamageFor(attack, critical)` sums the carried grants' bonus (critical-only ones on a critical; an equipped weapon's or an unarmed attack's only when the attack is made with it), and `TargetingResolver` passes it as `MultiDamageRequest.BonusDamage`. Each says when it's dealt (`BonusDamageCondition`: always; if the weapon gets through; only through armor; only against no armor; `MultiDamageRequest.BonusDamage` is a list of `BonusDamagePart`): an always or no-armor bonus of the weapon's type adds to its modifier, another type is its own pass at the hit's SV + the bonus, against armor separately; the two that need the weapon to get through are their own pass after the weapon's. The loaded round's effects are carried with a shot from its weapon (`AttackEffectService.LoadedAmmoGrants`, `CarriedOnHitGrant.FromLoadedAmmo`). The GM sets all this in the item effect dialog (`ItemEffectEditDialog`, worded by `ItemEffectSummary`; settings in `ItemEffectState`, which only the ItemEffect kind reads). The ammo's DamageModifier is already in the ranged SV. A damage-only grant (`AttackEffectGrant.IsDamageOnly`) leaves no effect record. In local play (no targeting exchange) the attacker's screen (`AttackMode`, `RangedAttackMode`, from `AttackOptions.BonusDamage(weapon, critical)`) lists the extra damage to tell the defender, who enters it in `DamageResolution`; with any, that screen resolves the hit through `MultiDamageResolver` (one pass per type) as a targeted hit is. `AttackEffectCollectionResult.BonusDamage` is descriptive only. Still separate resolvers: the local ranged attack uses `FirearmAttackResolver` and medical uses `MedicalResolver`. Both ranged paths share the ranged rule in `GameMechanics/Combat/RangedFire.cs` (a hitting round deals SV = RV / 2, plus the weapon's base SV and the ammo modifier; burst round 1 at TV +1 and +1 more per later round, each round its own hit, carried in `TargetingResolutionData.Shots`; suppression TV +3).

### What is wired up and what isn't

Not called by the app (only by tests), so check before building on them:
- **Magic** (`GameMechanics/Magic`: `SpellCastingService`, `ManaManager`, spell resolvers and effects) and the **`EffectManager`** effect model: in progress. `EffectManager` writes the `CharacterEffects` table, which the app doesn't read; live effects are `EffectRecord`s on the character (`CharacterEdit.Effects`). New spell or ammo effects should apply through `EffectRecord`.
- Older resolvers: `AttackResolver`, `DefenseResolver`, `RangedAttackResolver`, `SpecialActionResolver`, `ActionResolver`/`SprintResolver`, `CooldownTracker`. (`DefenseResolver`'s concentration rules are on the live path now, in `CombatService`.)

## Design Documentation

Core design documents in `design/`:

| Document | Description |
|----------|-------------|
| `GAME_RULES_SPECIFICATION.md` | **Primary reference** - Complete game mechanics |
| `ACTIONS.md` | Universal action framework and resolution flow |
| `COMBAT_SYSTEM.md` | Combat resolution, defense options, damage classes |
| `ACTION_POINTS.md` | AP calculation, costs, recovery, Fatigue interaction |
| `TIME_SYSTEM.md` | Rounds, the round timeline, cooldowns, long-term events |
| `EFFECTS_SYSTEM.md` | Wounds, conditions, buffs, debuffs, spell effects |
| `EQUIPMENT_SYSTEM.md` | Equipment slots, item bonuses, stacking rules |
| `ITEM_EFFECTS_SYSTEM.md` | Item-triggered effects, curses, toggleable equipment |
| `RANGED_WEAPONS_SCIFI.md` | Sci-fi firearms, fire modes, ammo types, heavy weapons |
| `IMPLANTS_SYSTEM.md` | Cybernetic implants, installation, activation modes |
| `DATABASE_DESIGN.md` | Schema design for characters, skills, items, effects |
| `PLAY_PAGE_DESIGN.md` | Play page layout, combat workflows, UI patterns |
| `NPC_AGENT_MCP.md` | MCP endpoint for AI agents running NPCs: agent keys, tools, staged plan |
| `TARGETED_EXCHANGE.md` | Who pays and refunds a targeted exchange's sides, retries, what pages do |
| `BATTLE_MAP.md` | **Being built in stages** (its "Stages" says which are done): 2D map, tokens, vision, range/cover/movement from positions. Geometry is `GameMechanics/Map` |
| `CALLED_ROLLS.md` | **Proposal, not built**: the GM calls for a roll, players answer in a modal with boosts, results to the GM and the logs, staged plan |

## Build & Test Commands

```bash
# Build solution
dotnet build Threa.sln

# Run all tests
dotnet test GameMechanics.Test/GameMechanics.Test.csproj

# Run specific test class
dotnet test --filter "FullyQualifiedName~CombatTests"

# Run the web application (against a COPY of the database, see below)
cd Threa/Threa
dotnet run
```

### Live data

`Threa/Threa/appsettings.json` and `Threa.Admin/appsettings.json` point at the live database. Never run the web app or `Threa.Admin` against it for testing: copy it (`sqlite3 -readonly <live> ".backup <copy>"`) and run with `ConnectionStrings__Sqlite=<copy>` (a bare path, not `Data Source=...`). The deployed site is public.

The deployed database (the pod's `/app/data/threa.db`) runs in WAL mode: back it up with `bash k8s/db-pull.sh -y <path>`, which copies the database with its `-wal`/`-shm` files and checkpoints the copy into one checked file (never copy `threa.db` alone); `k8s/db-push.sh` swaps a database in and restarts the app.

## CSLA Business Object Conventions

```csharp
// Properties use static PropertyInfo pattern
public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
public string Name
{
    get => GetProperty(NameProperty);
    set => SetProperty(NameProperty, value);
}

// Child objects use LoadProperty (no dirty tracking)
private set => LoadProperty(AttributeListProperty, value);

// Data operations use attributes
[Fetch]
private async Task FetchAsync(int id, [Inject] ICharacterDal dal, ...) { ... }
```

**Use the CSLA MCP server** (`csla-framework-developer` agent) for guidance on CSLA-specific patterns and best practices. This project uses CSLA version 10 (query the MCP server with `version: 10`). The v9-style manual `GetProperty`/`SetProperty` property pattern remains fully supported; the v10 `[CslaImplementProperties]` partial-property code generation is optional.

## Code Conventions

- **Nullable enabled** project-wide
- **DTOs** in `Threa.Dal.Dto` are simple POCOs; business objects in `GameMechanics` contain rules
- **Item template JSON settings** (`WeaponDamage`, `ArmorAbsorption`, `CustomProperties`) are read and written as the types combat reads them, through `ItemTemplateEdit` (`Get`/`SetWeaponDamage`, `Get`/`SetArmorAbsorption`, `Get`/`SetRangedSettings`, `Get`/`SetAmmoSettings`, `Get`/`SetAmmoContainerSettings`; per-type values as `DamageTypeValues`, `RangedWeaponProperties`/`AmmunitionProperties.GetDamageValues`/`SetDamage`). A page never has its own copy of a settings class: a copy drops the fields it doesn't know when it saves
- **Pages show errors through `UserErrors`** (`UserErrors.Describe(ex)`, `UserErrors.For(vm)`), never `ex.ToString()` or raw database messages
- **Test naming**: `MethodName_Scenario_ExpectedResult`
- **Use `[DataRow]`** for parameterized tests on result tables
- **Inject `IDiceRoller`** in any class needing randomness for testability

## Key Files Reference

| Purpose | Location |
|---------|----------|
| Game rules specification | `design/GAME_RULES_SPECIFICATION.md` |
| Combat (live path) | `GameMechanics/Combat/CombatService.cs`, `ExchangePayments.cs`, `AttackOptions.cs`, `DefenseOptions.cs`, `GameMechanics/Messaging/TargetingResolver.cs`, `TargetingInteractionManager.cs` |
| Round timeline and clock | `GameMechanics/Time/RoundPhases.cs`, `RoundPhaseService.cs`, `TableTimeService.cs` |
| Character business object | `GameMechanics/CharacterEdit.cs` |
| Character owner / saving | `Threa/Threa.Client/Services/CharacterOwner.cs` |
| DAL interfaces | `Threa.Dal/ICharacterDal.cs` |
| DTOs | `Threa.Dal/Dto/` |
| Test patterns | `GameMechanics.Test/TargetingExchangeTests.cs`, `ExchangePaymentsTests.cs`, `NpcAgentActionTests.cs` |

## Key Dependencies

| Package | Version | Purpose |
|---------|---------|---------|
| `Csla` | 10.2.0 | Core business object framework |
| `Csla.AspNetCore` | 10.2.0 | ASP.NET Core integration |
| `Csla.Blazor` | 10.2.0 | Blazor integration |
| `Radzen.Blazor` | 13.2.1 | UI component library |

**Important**: When updating CSLA packages, update all CSLA packages together to maintain version compatibility.

## Common Tasks

### Adding a new skill check
1. Put the rule in GameMechanics as a static resolver that takes an `IDiceRoller` (the `TargetingResolver` / `MedicalResolver` style), not in a Razor component
2. Apply its result to characters through a domain service that loads and saves them via `IDataPortal` (the `CombatService` style), or through the page's `ICharacterOwner`
3. Use the result tables the live path uses (`DamageTables`, `ResultTables`)
4. Add tests using `DeterministicDiceRoller`

(`AttackRequest`/`AttackResolver` and the other older resolvers aren't wired into the app; don't build on them.)

### Adding a CSLA property
Use the full PropertyInfo pattern with appropriate `GetProperty`/`SetProperty` or `LoadProperty` based on whether dirty tracking is needed.

### Modifying game rules
Update the corresponding `design/*.md` document first, then implement matching code changes.

## Security Considerations

- **Never commit secrets** to source control
- **Validate all user input** in business objects using CSLA validation rules
- **Use parameterized queries** in DAL implementations
- **Nullable reference types** enabled project-wide - handle null cases explicitly
- **Authorization lives in the business objects** (`GameMechanics/Security`): each root type registers CSLA authorization rules in `AddObjectAuthorizationRules`. Players reach only their own characters; GMs and administrators every character; an NPC agent (agent-key principal) reads its table and changes its NPCs; ids passed as criteria (playerId, gameMasterId) must be the caller's. Rules that run on a loaded object (Edit) must be synchronous and in memory (CSLA checks them for `IsSavable`); fetch/delete-by-id rules may be async. Tests run as an administrator (`TestBase.SignIn`, `SignInAsAgent`, `SignOut`)
- **Components don't write through an `I*Dal`**: a change goes through a business object or command (e.g. `NpcArchiver`, `NpcRestorer`, `GmNotesUpdater`, `CharacterEdit` delete by id), so its authorization rules run (the one exception is `PlayerConnectionTracker`, the server's own record of which circuits are connected). Effect templates change through `EffectTemplateCreator`/`EffectTemplateDeleter` (staff only). Character items change only through `ItemManagementService`, which checks the caller may change the character (`AccessChecks`) and that the item (and a target container) is that character's; `UpdateItemAsync` changes amounts and custom properties only, while owner, equip and container state change through the operations that apply curses and item effects. Reads go through business objects too (e.g. `GmNotesInfo` for the table GM, `ArchivedNpcList` and `NpcTemplateList.Categories` for staff; a fetched `CharacterEdit` comes with its equipped items, loaded skill chips, table ids and every skill's definition, so pages don't load them). A deliberate exception is `MapQueries` (`GameMechanics/Map`; battle map facts about a pair of tokens for building attacks, not one stored thing): a scoped service that checks `AccessChecks.IsTableMemberAsync` itself and gives a caller who doesn't see every token `Unknown` for any token players aren't shown (`SceneView.PlayersSee`), so components may inject it. The inventory and combat screens read a character's items as stored now through `CharacterInventory` (each item with its template; readable by whoever may read the character) and item templates through `ItemTemplateCatalog` (every active template, or one by id; signed in), and build attacks with `AttackOptions.ForCharacter(character, inventory.Equipped, catalog.Templates)` (skills from `CharacterEdit.SkillDefinitions`); `AttackOptions.ForCharacterAsync` with the DALs is for server-side services (the NPC agent). No component injects an `I*Dal`
