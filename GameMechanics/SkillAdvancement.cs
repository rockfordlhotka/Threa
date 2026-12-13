using System;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics
{
  /// <summary>
  /// Spending XP on skills (SKILL_PROGRESSION.md): the one place that prices a level, buys it,
  /// gives it back during creation and refunds a skill added since the character was loaded.
  /// The pages (character creation's skills and magic tabs, the Play page's skills tab, the NPC
  /// template editor) call these; each returns null on success or why it was refused.
  /// </summary>
  public static class SkillAdvancement
  {
    /// <summary>
    /// The skill's difficulty for XP costs: its trained difficulty (the character has had
    /// training) or its untrained one.
    /// </summary>
    public static int Difficulty(SkillEdit skill, bool trained = true)
    {
      var difficulty = trained ? skill.TrainedDifficulty : skill.UntrainedDifficulty;
      return difficulty is >= 1 and <= 14 ? difficulty : GameRules.DefaultSkillDifficulty;
    }

    /// <summary>
    /// The XP the next level costs, or null at <see cref="GameRules.MaxSkillLevel"/>.
    /// </summary>
    public static int? NextLevelCost(SkillEdit skill, bool trained = true)
    {
      if (skill.Level >= GameRules.MaxSkillLevel) return null;
      return SkillCost.GetLevelUpCost(Math.Max(skill.Level, 0), Difficulty(skill, trained));
    }

    /// <summary>
    /// The trained XP cost of every level the skill has, from level 0.
    /// </summary>
    public static int CumulativeCost(SkillEdit skill)
    {
      return SkillCost.GetCumulativeCost(Math.Clamp(skill.Level, 0, GameRules.MaxSkillLevel), Difficulty(skill));
    }

    /// <summary>Why the character can't buy the skill's next level now, or null.</summary>
    public static string? RaiseRefusal(CharacterEdit character, SkillEdit skill, bool trained = true)
    {
      var cost = NextLevelCost(skill, trained);
      if (cost is null)
        return "Skill is already at maximum level.";
      // Creation charges the trained cost only, which is what lowering a level refunds
      if (!trained && !character.IsPlayable)
        return "During character creation skills are bought at the trained cost.";
      if (character.XPBanked < cost)
        return $"Not enough XP. Need {cost} XP but only have {character.XPBanked} XP.";
      return null;
    }

    /// <summary>
    /// Buys the skill's next level from the character's banked XP (trained or untrained cost).
    /// </summary>
    public static string? Raise(CharacterEdit character, SkillEdit skill, bool trained = true)
    {
      var refusal = RaiseRefusal(character, skill, trained);
      if (refusal != null) return refusal;

      var cost = NextLevelCost(skill, trained)!.Value;
      character.SpendXP(cost);
      skill.Level++;
      skill.XPSpent += cost;
      return null;
    }

    /// <summary>
    /// Why the skill can't go down a level now, or null. Only during creation (before the
    /// character is activated), and never below the level it had when the character was loaded.
    /// </summary>
    public static string? LowerRefusal(CharacterEdit character, SkillEdit skill)
    {
      if (character.IsPlayable)
        return "Skill levels can only be lowered during character creation.";
      var originalLevel = character.OriginalSkillLevels.TryGetValue(skill.Name, out var level) ? level : 0;
      if (skill.Level <= originalLevel)
        return "Cannot reduce skill level below its original value.";
      return null;
    }

    /// <summary>
    /// Gives back the skill's last level during creation, refunding its trained cost (the only
    /// cost creation charges).
    /// </summary>
    public static string? Lower(CharacterEdit character, SkillEdit skill)
    {
      var refusal = LowerRefusal(character, skill);
      if (refusal != null) return refusal;

      skill.Level--;
      var refund = NextLevelCost(skill)!.Value;
      character.RefundXP(refund);
      skill.XPSpent = Math.Max(0, skill.XPSpent - refund);
      return null;
    }

    /// <summary>The refusal for removing a standard skill.</summary>
    public const string StandardSkillRefusal = "Core standard skills cannot be removed.";

    /// <summary>
    /// Whether the skill is one of the standard (attribute) skills every character has, which are
    /// never removed: as its definition says (a fetched character carries them), else by the
    /// category it was created or stored with.
    /// </summary>
    public static bool IsStandard(CharacterEdit character, SkillEdit skill)
    {
      var definition = character.SkillDefinitions.FirstOrDefault(d => d.Id == skill.Id)
        ?? character.SkillDefinitions.FirstOrDefault(d => d.Name == skill.Name);
      return (definition?.Category ?? skill.Category) == SkillCategory.Standard;
    }

    /// <summary>
    /// Whether the skill can be removed: only one added since the character was loaded, and never
    /// a standard skill.
    /// </summary>
    public static bool CanRemove(CharacterEdit character, SkillEdit skill)
    {
      return !character.OriginalSkillLevels.ContainsKey(skill.Name) && !IsStandard(character, skill);
    }

    /// <summary>
    /// Removes a skill added since the character was loaded and refunds the XP spent on it.
    /// </summary>
    public static string? Remove(CharacterEdit character, SkillEdit skill)
    {
      if (IsStandard(character, skill))
        return StandardSkillRefusal;
      if (!CanRemove(character, skill))
        return "You can only remove skills added since the character was loaded.";

      if (skill.XPSpent > 0)
        character.RefundXP(skill.XPSpent);
      character.Skills.Remove(skill);
      return null;
    }

    /// <summary>
    /// Sets an NPC template's skill level directly (no banked XP is spent); its XP spent is the
    /// trained cost of the levels, so the template's total shows what the NPC is worth.
    /// </summary>
    public static string? SetTemplateLevel(CharacterEdit character, SkillEdit skill, int level)
    {
      if (!character.IsTemplate)
        return "Only an NPC template's skill levels can be set directly.";
      skill.Level = Math.Clamp(level, GameRules.MinSkillLevel, GameRules.MaxSkillLevel);
      skill.XPSpent = CumulativeCost(skill);
      return null;
    }

    /// <summary>
    /// Why the skill can't be taken off the NPC template, or null: a template's skills come and go
    /// freely (no XP is banked), except its standard skills.
    /// </summary>
    public static string? TemplateRemoveRefusal(CharacterEdit character, SkillEdit skill)
    {
      if (!character.IsTemplate)
        return "Only an NPC template's skills can be removed freely.";
      if (IsStandard(character, skill))
        return StandardSkillRefusal;
      return null;
    }

    /// <summary>Takes the skill off the NPC template (<see cref="TemplateRemoveRefusal"/> first).</summary>
    public static string? RemoveFromTemplate(CharacterEdit character, SkillEdit skill)
    {
      var refusal = TemplateRemoveRefusal(character, skill);
      if (refusal != null) return refusal;
      character.Skills.Remove(skill);
      return null;
    }
  }
}
