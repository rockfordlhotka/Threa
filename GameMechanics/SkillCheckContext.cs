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
        return chip == null ? null : ForChip(character, chip);
    }

    /// <summary>
    /// A skill a loaded chip grants the character (who hasn't learned it), at the chip's level
    /// (<see cref="SkillLookup.GetChipSkillAbilityScore"/>). A chip carries no concentration settings.
    /// </summary>
    public static SkillCheckContext ForChip(CharacterEdit character, Items.GrantedSkillInfo granted) =>
        new(granted.SkillName, granted.PrimaryAttribute,
            SkillLookup.GetChipSkillAbilityScore(character, granted), IsChipSkill: true);

    /// <summary>
    /// The skill named <paramref name="name"/> for a check anyone can make: the character's own or a
    /// chip-granted one (<see cref="Find"/>), else the skill at level 0, AS = attribute - 5
    /// (<see cref="SkillLookup.Resolve"/>: the attribute from its definition, or
    /// <paramref name="primaryAttribute"/> when the character was loaded without one). The level-0
    /// skill has no id and no concentration.
    /// </summary>
    public static SkillCheckContext ForAnyone(CharacterEdit character, string name, string primaryAttribute)
    {
        if (Find(character, name) is { } known)
            return known;
        if (SkillLookup.Resolve(character, name) is { } untrained)
            return new SkillCheckContext(untrained.Name, untrained.PrimaryAttribute, untrained.AbilityScore);
        return new SkillCheckContext(name, primaryAttribute,
            SkillLookup.GetUntrainedAbilityScore(character, name, primaryAttribute));
    }
}
