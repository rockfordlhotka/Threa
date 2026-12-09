# Targeted Exchanges: Who Pays, Who Refunds

A targeted exchange is one attack (melee, ranged or medical) between an attacker and a defender at a
table: the attacker starts it, each side sets up and **locks in** (confirms) its side, and once both
are locked in it resolves. The rules for what each side costs are in COMBAT_SYSTEM.md ("Action
Costs", "Active Defense: Parry"); this document is about **when** those costs are charged and given
back, and who does it.

## One owner

The exchange owns its sides' payments. `GameMechanics/Combat/ExchangePayments.cs` (a singleton next to
the `TargetingInteractionManager`, which runs the exchange's states and rolls) is the only code that
pays for a side, refunds it, and applies a resolved exchange to its characters. Pages (the Play page,
the GM table, the GM's character modal) and NPC agents only ask it, through the scoped
`TargetedExchange` (which runs each step as the caller), and then reload the character they show.

Every step works on the character **as stored**: load, change through `CombatService`, save, in one
`IUnitOfWork`. Nothing a page holds is saved. So a save made elsewhere since the page loaded its copy
(round processing, the GM, an NPC agent) is built on, never refused with a concurrency error, and no
payment or refund depends on a page staying open.

## States of a side

Each side of each exchange is in one of these, kept in the owner's books (in memory, per exchange):

| State | Meaning |
|-------|---------|
| Open | Not locked in. Nothing charged (or what was charged was given back) |
| Locked in (paid) | Confirmed with the manager; its payment is **active** |
| Owed | Its payment must be given back (the side was unlocked, or the exchange called off) and the refund isn't stored yet |
| Spent | The exchange resolved: the active payment was spent on it |

A payment records what was charged (the cost type, AP and FAT boosts, the defense type, and the parry
mode the payment ended, `ParryModeSkillName`), the character, the table, and **who paid** (the CSLA
principal of the caller). A refund is made from that record, as the payer: the side's data can
change after the payment without changing the refund, and a refund started by the other side (a player
cancelling an attack on an NPC) can still change the NPC.

## Lock-in

`LockInAttackAsync` / `LockInDefenseAsync` (one step at a time per exchange):

1. Refunds still owed on the exchange go first (so the payment is made on the refunded character).
2. An exchange that has resolved or was called off: **Ended**, nothing charged. A side already
   locked in: **Confirmed**, nothing charged again (a second click).
3. Checks against the character as stored: the attack needs its rounds loaded and the AP and FAT
   (`CombatService.CanPayAttackCost`); the defense needs `CombatService.DefenseRefusal` to be null (AP
   and FAT; a free parry still in parry mode). A refusal comes back as a message: nothing charged,
   the side stays open.
4. Pays (`CombatService.PayAttackCost`, which ends parry mode; `PayDefenseCost`: an active defense
   as an action, a free parry's boost as a cost that isn't one, a passive defense nothing) and saves.
   The defense also gets the defender's current armor, shield and skills
   (`CombatService.AttachDefenderEquipmentAsync`). The multiple-action penalty is the one the side was
   built with (`AttackOptions`/`DefenseOptions`).
5. Only then is the side confirmed with the manager, with the data that was paid for. If the exchange
   was called off while the payment was being saved, the payment is owed instead and given back
   (**Ended**). If confirming throws, the exchange is read again: a side the manager confirmed
   anyway (it confirms before it publishes the update and resolves, either of which can fail), or an
   exchange that resolved, keeps the payment; otherwise it is owed and given back.

A failure to load or save (the database) throws: nothing was charged, the side stays open.

## Refunds

A side's active payment becomes owed, exactly once, when:

- the side is **unlocked** (an edit, `UnlockAsync`), or its data is changed while locked in (the
  manager unconfirms it): the manager's `InteractionChanged` event (`AttackerUnconfirmed`,
  `DefenderUnconfirmed`);
- the exchange is **called off** (`Cancelled`), by either side, by the attacker leaving the Play page,
  by a target becoming hidden, or by an NPC agent; whoever calls the manager's `CancelAsync`.

The refund (`CombatService.RefundAttackCost` / `RefundDefenseCost`, which also restore the parry mode
the payment ended unless the character has taken up another stance since) is made on the stored
character, as the payer, in one unit of work. It runs at once, apart from whoever made the change
(the other side's page, a page being closed, an agent's request), and needs no page of the payer's.

A refund that can't be stored (the database is locked) **stays owed** and is tried again:

- on the exchange's next step (a lock-in, an unlock, a cancel), and
- every `RetryInterval` (30 seconds) by the owner itself, until it is stored.

A refund for a character that no longer exists is dropped. Each payment is refunded once: the books
take a payment out of the owed list only once its refund is stored, and the steps on an exchange
(including refunds) run one at a time.

## Resolution

When the exchange resolves, both sides' active payments are **spent**: a later cancel or unlock
does nothing (the manager keeps a resolved exchange resolved), and nothing is refunded. A payment that
was already owed (a side unlocked before) is still refunded.

**The result lands at resolution** (Rocky 2026-12-06: "When an attacker locks in and succeeds with
an attack, it can't be the defender who is able to just cancel the attack and not get anything in
terms of damage, period"). When the exchange resolves, the owner applies its result on the stored
characters at once, whatever page is or isn't open:

- the hit, to the defender (`ApplyHitAsync` → `CombatService.ApplyHitAsync`: damage into the pending
  pools, wounds, durability, on-hit effects, the concentration check), as whoever locked in the
  defense;
- the attacker's aftermath (`ApplyAttackerAftermathAsync` → `CombatService.ConsumeAmmoAsync` and
  `ApplyAttackerAftermath`: ammo, concentration, treatment, the attacker's own on-hit effects, a poor
  Physicality check's penalty), as whoever locked in the attack.

Each is applied once and written to the activity log by the owner. One whose save fails stays
pending and is tried again like an owed refund (on the exchange's next step and every
`RetryInterval`): a hit is never lost. A defender who closes the tab, leaves the page or never
clicks still takes the damage. **Accept Damage is an acknowledgement**: it calls `ApplyHitAsync`
(which returns `AlreadyApplied`, with what was applied, or applies it if the automatic step hasn't
run yet), reloads, and publishes `DamageAccepted` for the attacker's view. The attacker's page and
the NPC agent call `ApplyAttackerAftermathAsync` the same way.

The owner keeps the resolved exchange (the manager forgets it a few minutes after it resolves) until
its hit and the attacker's aftermath are both applied, or for `ResultRetention` (12 hours). Each call
returns `Applied`, `AlreadyApplied`, or `Unavailable` (not resolved, or no longer known after an app
restart: pages say the result wasn't applied). An exchange resolved without the owner knowing who
locked a side in (its sides confirmed straight through the manager, as some tests do) waits for an
explicit call for that side.

## The map at resolution (stage 19)

(Rocky 2026-12-08, BATTLE_MAP.md "Map facts at resolution"; COMBAT_SYSTEM.md "Map facts at resolution".)
Every path that resolves an exchange goes through `TargetingInteractionManager.ResolveInteractionAsync`
(both sides locked in, the GM locking in a side, the end of the round's passive defense or forced
resolution). Just before it rolls, it asks its `IExchangeResolutionCheck` (`Map.MapResolutionCheck`) for
the sides as they resolve: the battle map's facts are read again server-side, from the tokens as they are
now, and `Map.MapResolution.Apply` either

- **calls it off** (out of reach, beyond Extreme, out of sight, unless the GM allowed the attack): the
  manager cancels it with the reason (`TargetingInteraction.CancelReason`,
  `CalledOffAtResolution`) instead of rolling, in the same locked step that decided it (no resolve or cancel
  can land in between), so it is refunded as any called-off exchange (both sides, once, on the stored
  characters); the lock-in that would have resolved it returns **Ended** with "This exchange was called
  off: <reason>", the table's log gets one line ("Ligo's attack on Brigand was called off: ..."; the end of
  the round doesn't log it twice; logged after the books are done, in its own try/catch, so a log subscriber
  that throws can't skip a refund), the modal says why ("Anything paid for it will be refunded."). A reason
  never gives a distance or range value (players read it, and mustn't learn where a token they don't see
  is); the numbers go to a GM-only log line. A lock-in whose confirmation resolved the exchange and saw it
  called off returns Ended with `RefundOwed` when it had charged the side (owed back: the settling gives it,
  at once or retried; nothing says "refunded" before it has); or
- **changes what the map filled in** (moving, range, cover, prone/crouching, light; a value a side changed by
  hand stays): the exchange resolves with the changed sides, which become its `AttackerData`/`DefenderData`
  (what the hit and the attacker's aftermath read), and the result lists the changes
  (`TargetingResolutionData.MapChanges`, and in the attack's and defense's breakdowns).

Nothing is charged or refunded differently: the costs were paid at lock-in and stay as they were (the
defense's lock-in only records what its map defaults were filled in from, the attack's facts then and how
the defender's token lies, `TargetingDefenderData.MapFactsAtLockIn`/`MapPosture`, so a map-filled value can
be told from one set by hand; the posture the defense was built from, `MapPostureBuiltFrom`, set by its
builder, comes before the lock-in's). The map's facts are read once, before the exchange's lock (reading is
async), and the check is a pure rule the manager applies under the lock to the sides exactly as they
resolve. Under that lock it first checks that both sides are still locked in: a side unconfirmed (and
refunded) while the facts were read is never rolled, and its re-confirm resolves the exchange then. Only
when nothing was read for an attack replaced meanwhile (it had no map facts) is it read once more; replaced
again, the exchange is called off ("the exchange kept changing as it resolved; try again."), refunded: it
is never resolved unchecked. A map that can't be read (the read throws) resolves the exchange as its sides
left it (logged): a failed read isn't "no map facts", so it is never read again or called off for it. This is the one way a defender's own movement can end an attack the attacker has locked in
(stepping out of reach or out of sight before it resolves: Rocky's rule).

## End of round

(Rocky 2026-12-06.) When the GM ends the round (`TableTimeService.AdvanceRoundsAsync`, also through
`RoundPhaseService.EndRoundAsync`), moves time on by at least a round (`AdvanceTimeAsync`,
`SetTimeAsync` forward) or **ends combat** (`EndCombatAsync`: it follows from the same ruling, so no
payment outlives the cleared round state), every exchange still open at the table is settled first
(`ExchangePayments.EndOfRoundAsync`, as the GM; only the table's GM ends rounds and combat). Each is
settled on its live state while holding the exchange's step lock, so a lock-in or unlock can't land
in between:

- **The attacker has locked in and the defender is still at the table**: the exchange is not called
  off. It resolves against the defender as they stand: their locked-in defense if they locked one
  in, otherwise a **passive defense** (no cost) locked in for them. The hit (if any) and the
  attacker's aftermath are applied at once, as above. A resolution is forced only when both sides
  are locked in at that moment.
- **Otherwise** (the attacker hasn't locked in, or unlocked meanwhile; or the defender was deleted,
  archived or removed from the table): the exchange is called off and every payment refunded (a
  defender's locked-in dodge, the attacker's payment for an attack on someone no longer there).
  Pages get the usual cancel message.

This runs **before** the table moves on (the round counter and clock saved, the round timeline
reset), so the round's exchanges settle while it is still that round and the log reads in order,
and **before** the round's character processing (`ActionPoints.EndOfRound`): a refund lands
while the AP still counts as this round's, so the round's recovery (capped at Max AP) isn't added on
top of it, and a hit's damage is in the pending pools the round's processing applies. A refund or
hit whose save fails is still stored later by the retry (a refund stored after the round's recovery
can leave the character up to its cost above what the recovery alone would give). Each settled
exchange is a line in the activity log.

## No way out for the defender

Nothing on the defender's side calls off an exchange the attacker has locked in (Rocky 2026-12-06):

- the defender's page has no cancel (only the attacker's modal does); leaving, hiding the modal or
  closing the tab leaves the exchange open;
- the defender can unlock (change) its defense, which keeps the exchange open; it then resolves when
  the defender locks in again, or at the end of the round against a passive defense;
- the GM hiding the defending NPC no longer makes the attacker's page call off a locked-in attack
  (`ExchangePayments.MayCallOffForMissingTarget`); an attack not yet locked in is still called off
  then. A defender no longer at the table (deleted, archived, removed) is different: they didn't
  escape, they're gone, so the attacker's page may call it off, and the end of the round does;
- the GM table leaving unlocks its NPC defenses (as before), which also keeps the exchange open.

The battle map is the exception (stage 19, Rocky 2026-12-08): a defender who steps out of reach, beyond
the weapon's Extreme range or out of sight before the exchange resolves calls it off, refunded ("The map
at resolution" above).

The attacker (or the GM, for the attacker) may still call off their own attack before it resolves,
and it is refunded.

## The GM locking in a player's side

(Rocky 2026-12-06.) When the GM locks in a player's attack (the GM table's targeting modal for an
attack on an NPC, `ToggleNpcAttackerConfirm`, or the GM's character modal for a player's character),
or a player's defense (the GM's character modal), the owner charges the player's character exactly
as for the player's own lock-in: on the character as stored, in one unit of work, a refusal leaves it
unconfirmed, and an unlock or a cancel refunds it. It runs as the GM: the business objects' rules let
a GM change any character, and the owner adds that a GM acts for another player's character only at
the table they run (`AccessChecks.IsTableGameMasterAsync`; an administrator anywhere).

## Messages

Each payment, refund and applied result publishes a `CharacterUpdateMessage` for the character
(source `exchange-payments`, with the exchange's `InteractionId`). The Play page, the GM table and the GM's character modal already reload
the character on it. A page that asked for the step also reloads right away (the Play page and the
character modal through their owner's `ChangeAndReloadAsync`, so no save of an older copy can land
after it). The targeting messages (`TargetingUpdate`, `TargetingResult`, `TargetingCancelled`) are
unchanged.

## What pages do

| Page | Lock in | Edit (unlock) | Cancel | Result |
|------|---------|---------------|--------|--------|
| Play page | `LockInAttackAsync` / `LockInDefenseAsync`, then reload | `UnlockAsync` | `CancelAsync` (its own attack only: also when the page is left with it open, or its target is hidden before it's locked in) | acknowledge: `ApplyHitAsync` (defender), `ApplyAttackerAftermathAsync` (attacker), then reload |
| GM table (NPC defending) | `LockInDefenseAsync` with the defense shown; `LockInAttackAsync` for the player attacking | `UnlockAsync` | (only the attacker cancels) | acknowledge: `ApplyHitAsync` |
| GM's character modal | as the Play page | as the Play page | as the Play page | as the Play page |
| NPC agent | `LockInAttackAsync` / `LockInDefenseAsync` | `UnlockAsync` (defense: the attacker never came) | `CancelAsync` (the agent stopped waiting) | `ApplyHitAsync`, `ApplyAttackerAftermathAsync` |

A page disables its lock-in button while its own step runs and ignores a second click meanwhile; the
owner turns a second lock-in of a locked-in side into a no-op anyway. Pages keep no books. A page
showing "a refund couldn't be saved yet" takes it down when that exchange's refund is stored (a
refund's update message for that exchange, and nothing owed on it any more).

When the GM table goes away, the NPC defenses it locked in that are still open are unlocked (and so
refunded), as before. A Play page that goes away with its own attack open calls it off. A Play page
that goes away while defending leaves its defense locked in; if the attacker then cancels, the
refund is made without the page.

## Decisions (Rocky 2026-12-06)

- An exchange has no timeout of its own: one left open stays open, with its payments active, until
  someone cancels it or the round or combat ends (above).
- An NPC agent's attack that gets no answer within `ExchangeTimeout` is called off and refunded; if
  the exchange resolved just before, the cancel does nothing and the agent goes on with the result.
- An NPC defense whose attacker never locks in stays locked in (and paid): the attack can still
  resolve (at the latest when the round ends), and its hit lands then.
- On an app restart, what was paid for an exchange still open stays spent (below).
- **End Combat and settled hits**: End Combat settles the open exchanges (a locked-in attack's hit
  lands in the defender's pending pools) and runs no round processing, so that damage stays pending
  until the next time advance (End round, a time skip) applies it. That is the design: pending pools
  are processed when time changes, not when combat ends. That is how the game simulates simultaneous actions (GAME_RULES_SPECIFICATION.md "Pending Damage Pools").

## An app restart

The exchanges and these books are in memory. A restart loses every open exchange and every payment
the books held: what was paid for an exchange still open, and any refund still owed, stays spent.
Nothing is half-applied (each step is one unit of work).
