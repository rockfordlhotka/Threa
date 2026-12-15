using System;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// Which skills give medical treatment (the Play page's Medical, an NPC agent's <c>treat</c>, the
/// targeted medical action): the Medical category, or a skill known to be medical by its id or
/// name. Skills defined before the Medical category existed (First aid, Medical (doctor)...) carry
/// another category, so the id and name still count.
/// </summary>
public static class MedicalSkills
{
    private static readonly string[] Names = ["First-Aid", "First Aid", "Nursing", "Doctor", "Medicine"];

    public static bool IsMedical(string? id, string? name, SkillCategory category) =>
        category == SkillCategory.Medical ||
        (id != null && (id.Equals("first-aid", StringComparison.OrdinalIgnoreCase) ||
                        id.StartsWith("medical-", StringComparison.OrdinalIgnoreCase))) ||
        (name != null && (Names.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase)) ||
                          name.StartsWith("Medical (", StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// Healing read from the healing table (<see cref="Actions.ResultTables"/>, <see cref="ResultTableType.Healing"/>) at an
/// SV, put into the patient's pending FAT and VIT healing (applied at the end of the round), each no more than the pool
/// is down: a completed medical treatment (the time system, which also improves a wound) and a healing power at once by
/// its SV (design/POWERS.md "Stage 3a").
/// </summary>
public static class HealingTable
{
    /// <summary>The healing the table gives at <paramref name="successValue"/> (0 for none).</summary>
    public static int Amount(int successValue)
    {
        var result = Actions.ResultTables.GetResult(successValue, ResultTableType.Healing);
        return result.IsSuccess && result.EffectValue > 0 ? result.EffectValue : 0;
    }

    /// <summary>
    /// Puts the table's healing at <paramref name="successValue"/> into <paramref name="patient"/>'s pending FAT and VIT
    /// healing (each up to what the pool is down), plus <paramref name="extra"/> (a power's points that buy healing,
    /// design/POWERS.md stage 3b). Returns the amount given (0: none).
    /// </summary>
    public static int ApplyPending(CharacterEdit patient, int successValue, int extra = 0) =>
        ApplyAmount(patient, Amount(successValue) + Math.Max(0, extra));

    /// <summary>Puts <paramref name="amount"/> FAT and VIT healing, worked out already, into the pending pools (each up to
    /// what the pool is down). Returns the amount (0: none).</summary>
    public static int ApplyAmount(CharacterEdit patient, int amount)
    {
        if (amount <= 0)
            return 0;
        var fat = Math.Min(amount, patient.Fatigue.BaseValue - patient.Fatigue.Value);
        var vit = Math.Min(amount, patient.Vitality.BaseValue - patient.Vitality.Value);
        if (fat > 0)
            patient.Fatigue.PendingHealing += fat;
        if (vit > 0)
            patient.Vitality.PendingHealing += vit;
        return amount;
    }
}
