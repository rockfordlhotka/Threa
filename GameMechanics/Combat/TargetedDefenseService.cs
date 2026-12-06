using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using Threa.Dal;

namespace GameMechanics.Combat;

/// <summary>
/// Locking in a defense: the defender as stored after paying (or as stored, when the defense was
/// refused), whether anything was charged, and why the defense can't be made, or null.
/// </summary>
public sealed record DefenseLockIn(CharacterEdit Defender, bool Paid, string? Refusal);

/// <summary>A hit applied to the defender: the defender as stored afterwards, and what the hit did.</summary>
public sealed record AcceptedHit(CharacterEdit Defender, HitOutcome Outcome);

/// <summary>
/// The defender's side of a targeted exchange, done on the defender as stored, for a host that
/// shows the defender but doesn't own it (the GM table defending an NPC). Each step loads the
/// defender, changes it through <see cref="CombatService"/> and saves it in one
/// <see cref="IUnitOfWork"/>, so a save made since the host loaded its copy (round processing, an
/// NPC agent, the GM's character modal) is built on, not refused with a concurrency error or
/// overwritten.
/// </summary>
public class TargetedDefenseService
{
    private readonly CombatService _combat;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IUnitOfWork _unitOfWork;

    public TargetedDefenseService(CombatService combat, IDataPortal<CharacterEdit> characterPortal, IUnitOfWork unitOfWork)
    {
        _combat = combat;
        _characterPortal = characterPortal;
        _unitOfWork = unitOfWork;
    }

    /// <summary>
    /// Locks in the defender's side: checks the defense against the defender as stored
    /// (<see cref="CombatService.DefenseRefusal"/>), pays for it
    /// (<see cref="CombatService.PayDefenseCost"/>) and saves, and fills in the defender's current
    /// armor, shield and skills (<see cref="CombatService.AttachDefenderEquipmentAsync"/>). A refused
    /// defense charges nothing and attaches nothing. Confirming the defense with the targeting
    /// manager is left to the caller.
    /// </summary>
    public Task<DefenseLockIn> LockInAsync(int defenderId, TargetingDefenderData data) =>
        _unitOfWork.RunAsync(async () =>
        {
            var defender = await _characterPortal.FetchAsync(defenderId);
            if (CombatService.DefenseRefusal(defender, data) is { } refusal)
                return new DefenseLockIn(defender, false, refusal);

            bool paid = _combat.PayDefenseCost(defender, data);
            if (paid)
                defender = await defender.SaveAsync();
            await _combat.AttachDefenderEquipmentAsync(defender, data);
            return new DefenseLockIn(defender, paid, null);
        });

    /// <summary>
    /// Gives back what <see cref="LockInAsync"/> charged, and the parry mode the defense ended
    /// (<see cref="CombatService.RefundDefenseCost"/>), and saves. Returns the defender as stored
    /// afterwards (unchanged when the defense cost nothing).
    /// </summary>
    public Task<CharacterEdit> RefundAsync(int defenderId, TargetingDefenderData data) =>
        _unitOfWork.RunAsync(async () =>
        {
            var defender = await _characterPortal.FetchAsync(defenderId);
            return _combat.RefundDefenseCost(defender, data) ? await defender.SaveAsync() : defender;
        });

    /// <summary>
    /// Applies the exchange's result to its defender (<see cref="CombatService.ApplyHitAsync"/>:
    /// damage into the pending pools, wounds, durability, on-hit effects; a miss can still have
    /// broken or tested concentration) and saves when it changed anything. Call once per resolution.
    /// </summary>
    public Task<AcceptedHit> ApplyHitAsync(TargetingInteraction interaction)
    {
        ArgumentNullException.ThrowIfNull(interaction);
        return _unitOfWork.RunAsync(async () =>
        {
            var defender = await _characterPortal.FetchAsync(interaction.DefenderId);
            var outcome = await _combat.ApplyHitAsync(defender, interaction);
            if (outcome.Applied || outcome.ConcentrationNote != null)
                defender = await defender.SaveAsync();
            return new AcceptedHit(defender, outcome);
        });
    }
}
