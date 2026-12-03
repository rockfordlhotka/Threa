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
