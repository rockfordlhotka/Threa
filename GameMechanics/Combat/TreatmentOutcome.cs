using GameMechanics.Actions;

namespace GameMechanics.Combat;

/// <summary>What a medical treatment (<see cref="CombatService.Treat"/>) did.</summary>
/// <param name="Check">The roll: AS, dice, total, SV, the healing amount and the treatment rounds.</param>
/// <param name="StartedConcentration">Self-treatment succeeded: the healer concentrates, and the
/// healing is applied when that completes.</param>
/// <param name="Message">The activity-log line.</param>
/// <param name="ConcentrationNote">The concentration this action ended, or null.</param>
public sealed record TreatmentOutcome(MedicalCheckResult Check, bool StartedConcentration, string Message, string? ConcentrationNote);
