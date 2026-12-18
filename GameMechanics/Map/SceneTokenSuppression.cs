using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameMechanics.Effects;
using GameMechanics.Powers;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// Suppression on the battle map (design/POWERS.md "Built (stage 11)"; review finding 3): the lights and
/// the sight settings a character token's effects give, the suppressed ones out, so the map matches the
/// character's sheet. A token's lights and vision are read with it from SQL over the stored effects
/// (SceneDal's CharacterLights/CharacterVision); the suppression rule is GameMechanics' - computed in the
/// one place <see cref="PowerSuppression"/> keeps it - so it is applied here over the character's stored
/// effect rows, after the SQL: its own cut-offs and the table's source states with them
/// (<see cref="PowerSuppression.CutOffFor"/>, the same read <c>CharacterEdit.IsCutOffFrom</c> makes), and
/// the token's lists rebuilt through the DTO overloads (<see cref="EffectLights.On"/>,
/// <see cref="EffectVision.On"/>), which suppress the way the sheet's read does.
/// </summary>
public static class SceneTokenSuppression
{
    /// <summary>
    /// Rebuilds every character token's lights and vision with suppression, from the character's stored
    /// effects: one read per token that has any (a token whose effects give no light and do nothing to
    /// sight is left as read - suppression takes away, never adds). A character gone since the tokens were
    /// read gives its token none.
    /// </summary>
    public static async Task ApplyAsync(IReadOnlyList<SceneTokenDto> tokens, GameTable? table, ICharacterDal characters)
    {
        foreach (var token in tokens)
        {
            if (token.Kind != SceneTokenKind.Character || token.CharacterId is not { } characterId
                || token.Character is not { } character
                || (character.Lights.Count == 0 && character.Vision.Count == 0))
                continue;
            Character stored;
            try
            {
                stored = await characters.GetCharacterAsync(characterId);
            }
            catch (NotFoundException)
            {
                // The character is gone since the tokens were read: its token carries nothing of its effects
                character.Lights = [];
                character.Vision = [];
                continue;
            }
            var cutOff = PowerSuppression.CutOffFor(table, stored.CurrentGameTimeSeconds, stored.SourceOutages);
            character.Lights = EffectLights.On(stored.Effects, stored.CurrentGameTimeSeconds, cutOff).ToList();
            character.Vision = EffectVision.On(stored.Effects, stored.CurrentGameTimeSeconds, cutOff).ToList();
        }
    }
}
