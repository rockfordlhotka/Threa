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

Applying the result also goes through the owner, once per exchange, on the stored characters. The
owner keeps the resolved exchange (the manager forgets it a few minutes after it resolves) until its
hit and the attacker's aftermath are both applied, or for `ResultRetention` (12 hours), so Accept
Damage still works later. Each returns `Applied`, `AlreadyApplied` (a second click: nothing more
happens) or `Unavailable` (not resolved, or no longer known after an app restart: pages say the
result wasn't applied):

- `ApplyHitAsync`: the defender accepts the result (`CombatService.ApplyHitAsync`: damage into the
  pending pools, wounds, durability, on-hit effects, concentration). The defender's page (Play, the
  GM's character modal), the GM table (an NPC) or the NPC agent calls it; a second call does nothing.
- `ApplyAttackerAftermathAsync`: the attacker's side (`CombatService.ConsumeAmmoAsync` and
  `ApplyAttackerAftermath`: ammo, concentration, treatment, the attacker's own on-hit effects, a
  poor Physicality check's penalty). The attacker's page or agent calls it when the result arrives.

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
| Play page | `LockInAttackAsync` / `LockInDefenseAsync`, then reload | `UnlockAsync` | `CancelAsync` (also when the page is left with its own attack open) | `ApplyHitAsync` (defender), `ApplyAttackerAftermathAsync` (attacker) |
| GM table (NPC defending) | `LockInDefenseAsync` with the defense shown | `UnlockAsync` | (only the attacker cancels) | `ApplyHitAsync` |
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

## Not covered (unchanged)

- An exchange has no timeout of its own: one left open by both sides stays open, with its payments
  active, until someone cancels it. An NPC agent that stops waiting for its own attack (after
  `ExchangeTimeout`) calls it off; if the exchange resolved just before, the cancel does nothing and
  the agent goes on with the result. An NPC defense whose attacker never locks in stays locked in
  (and paid): the attack can still resolve, and the GM applies its hit from the GM table.
- The GM confirming a player's attack on the GM table (`ToggleNpcAttackerConfirm`) confirms it without
  charging the player, as before.

## An app restart

The exchanges and these books are in memory. A restart loses every open exchange and every payment
the books held: what was paid for an exchange still open, and any refund still owed, stays spent.
Nothing is half-applied (each step is one unit of work).
