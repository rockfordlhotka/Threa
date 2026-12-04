using System.Linq;

namespace GameMechanics;

/// <summary>
/// Represents a skill available for a skill check — either a native character skill
/// or a skill granted by a loaded skill chip.
/// </summary>
public record SkillCheckContext(
    string Name,
    string PrimaryAttribute,
    int AbilityScore,
    bool IsChipSkill = false,
    string SkillId = "",
    int PreUseConcentrationRounds = 0,
    int PostUseConcentrationRounds = 0,
    int PostUseInterruptionPenaltyRounds = 0)
{
    /// <summary>
    /// A character's own skill, with its concentration settings. A medical skill's post-use
    /// rounds are its treatment time (<see cref="Combat.CombatService.Treat"/>), so a plain check
    /// with it (diagnosing, say) starts no post-use concentration.
    /// </summary>
    public static SkillCheckContext For(SkillEdit skill) =>
        new(skill.Name, skill.PrimaryAttribute, skill.AbilityScore,
            SkillId: skill.Id,
            PreUseConcentrationRounds: skill.PreUseConcentrationRounds,
            PostUseConcentrationRounds: skill.IsMedicalSkill ? 0 : skill.PostUseConcentrationRounds,
            PostUseInterruptionPenaltyRounds: skill.IsMedicalSkill ? 0 : skill.PostUseInterruptionPenaltyRounds);

    /// <summary>
    /// The skill named <paramref name="nameOrId"/> the character can check: one of its own (by id
    /// or name), else one a loaded skill chip grants. Null when it has neither.
    /// </summary>
    public static SkillCheckContext? Find(CharacterEdit character, string nameOrId)
    {
        if (SkillLookup.Find(character, nameOrId) is { } own)
            return For(own);
        var chip = character.GetChipGrantedSkills()
            .FirstOrDefault(g => g.SkillName.Equals(nameOrId, System.StringComparison.OrdinalIgnoreCase));
        return chip == null
            ? null
            : new SkillCheckContext(chip.SkillName, chip.PrimaryAttribute,
                SkillLookup.GetChipSkillAbilityScore(character, chip), IsChipSkill: true);
    }
}
