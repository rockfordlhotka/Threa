using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// Represents a skill available for a skill check — either a native character skill
/// or a skill granted by a loaded skill chip.
/// </summary>
/// <param name="Sight">How light changes a check with it (stage 16, <see cref="SkillSightRules"/>): its definition's
/// sight setting, combat skills Uses sight.</param>
/// <param name="TakesRounds">How long using it takes (design/ACTIONS.md "How Long an Action Takes"), from its
/// definition: 0 one action, 1 a full round, N rounds (<see cref="Combat.ActionDuration"/>). A full-round or longer
/// check starts a full-round action and is rolled when it completes (<see cref="Combat.CombatService.UseSkill"/>).</param>
public record SkillCheckContext(
    string Name,
    string PrimaryAttribute,
    int AbilityScore,
    bool IsChipSkill = false,
    string SkillId = "",
    int PreUseConcentrationRounds = 0,
    int PostUseConcentrationRounds = 0,
    int PostUseInterruptionPenaltyRounds = 0,
    SkillSight Sight = SkillSight.NotAffected,
    int TakesRounds = 0)
{
    /// <summary>
    /// A character's own skill, with its concentration settings. A medical skill's post-use
    /// rounds are its treatment time (<see cref="Combat.CombatService.Treat"/>), so a plain check
    /// with it (diagnosing, say) starts no post-use concentration. Its sight setting is only the default
    /// for its id and category: a check uses <see cref="For(CharacterEdit, SkillEdit)"/>, which reads the
    /// character's definition (the GM's setting).
    /// </summary>
    public static SkillCheckContext For(SkillEdit skill) =>
        For(skill, SkillSightRules.Effective(SkillSightDefaults.For(skill.Id, skill.Name, skill.Category), skill.Category));

    /// <summary>
    /// <paramref name="character"/>'s own skill with the sight setting of its definition, as loaded with the character
    /// (<see cref="SkillSightRules.Of"/>): what Use Skill, the standard skill tiles and NPC agents check with.
    /// </summary>
    public static SkillCheckContext For(CharacterEdit character, SkillEdit skill) =>
        For(skill, SkillSightRules.Of(character, skill.Id, skill.Name, skill.Category), TakesRoundsOf(character, skill.Id, skill.Name));

    /// <summary>A character's own skill with its sight setting <paramref name="sight"/> and the rounds using it takes.</summary>
    public static SkillCheckContext For(SkillEdit skill, SkillSight sight, int takesRounds = 0) =>
        new(skill.Name, skill.PrimaryAttribute, skill.AbilityScore,
            SkillId: skill.Id,
            PreUseConcentrationRounds: skill.PreUseConcentrationRounds,
            PostUseConcentrationRounds: skill.IsMedicalSkill ? 0 : skill.PostUseConcentrationRounds,
            PostUseInterruptionPenaltyRounds: skill.IsMedicalSkill ? 0 : skill.PostUseInterruptionPenaltyRounds,
            Sight: sight,
            TakesRounds: takesRounds);

    /// <summary>
    /// The skill named <paramref name="nameOrId"/> the character can check: one of its own (by id
    /// or name), else one a loaded skill chip grants. Null when it has neither.
    /// </summary>
    public static SkillCheckContext? Find(CharacterEdit character, string nameOrId)
    {
        if (SkillLookup.Find(character, nameOrId) is { } own)
            return For(character, own);
        var chip = character.GetChipGrantedSkills()
            .FirstOrDefault(g => g.SkillName.Equals(nameOrId, System.StringComparison.OrdinalIgnoreCase));
        return chip == null ? null : ForChip(character, chip);
    }

    /// <summary>
    /// A skill a loaded chip grants the character (who hasn't learned it), at the chip's level
    /// (<see cref="SkillLookup.GetChipSkillAbilityScore"/>). A chip carries no concentration settings;
    /// its sight setting and how long it takes are the definition's of that name.
    /// </summary>
    public static SkillCheckContext ForChip(CharacterEdit character, Items.GrantedSkillInfo granted) =>
        new(granted.SkillName, granted.PrimaryAttribute,
            SkillLookup.GetChipSkillAbilityScore(character, granted), IsChipSkill: true,
            Sight: SkillSightRules.Of(character, null, granted.SkillName, SkillCategory.Other),
            TakesRounds: TakesRoundsOf(character, null, granted.SkillName));

    /// <summary>
    /// The skill named <paramref name="name"/> for a check anyone can make: the character's own or a
    /// chip-granted one (<see cref="Find"/>), else the skill at level 0, AS = attribute - 5
    /// (<see cref="SkillLookup.Resolve"/>: the attribute from its definition, or
    /// <paramref name="primaryAttribute"/> when the character was loaded without one). The level-0
    /// skill has no id and no concentration; it takes as long as its definition says.
    /// </summary>
    public static SkillCheckContext ForAnyone(CharacterEdit character, string name, string primaryAttribute)
    {
        if (Find(character, name) is { } known)
            return known;
        var sight = SkillSightRules.Of(character, name.ToLowerInvariant(), name, SkillCategory.Standard);
        if (SkillLookup.Resolve(character, name) is { } untrained)
            return new SkillCheckContext(untrained.Name, untrained.PrimaryAttribute, untrained.AbilityScore, Sight: sight,
                TakesRounds: TakesRoundsOf(character, null, untrained.Name));
        return new SkillCheckContext(name, primaryAttribute,
            SkillLookup.GetUntrainedAbilityScore(character, name, primaryAttribute), Sight: sight,
            TakesRounds: TakesRoundsOf(character, null, name));
    }

    /// <summary>
    /// The rounds using <paramref name="character"/>'s skill takes (<see cref="Combat.ActionDuration.Rounds"/>): its
    /// definition's setting (<see cref="CharacterEdit.SkillDefinitions"/>, by id, else by name), else 0 (one action).
    /// </summary>
    public static int TakesRoundsOf(CharacterEdit character, string? id, string? name)
    {
        var definitions = character.SkillDefinitions;
        var definition = (!string.IsNullOrEmpty(id)
                ? definitions.FirstOrDefault(d => d.Id.Equals(id, System.StringComparison.OrdinalIgnoreCase))
                : null)
            ?? (!string.IsNullOrEmpty(name)
                ? definitions.FirstOrDefault(d => d.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase))
                : null);
        return definition == null ? 0 : Combat.ActionDuration.Rounds(definition.Takes, definition.TakesRounds);
    }
}
