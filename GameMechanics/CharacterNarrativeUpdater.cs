using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics;

/// <summary>A character's descriptive (narrative) fields.</summary>
public enum NarrativeField
{
    Height,
    Weight,
    SkinDescription,
    HairDescription,
    Aliases,
    Description,
    Notes
}

/// <summary>
/// Changes one of a character's narrative fields as its own unit of work, without saving the
/// character's object graph. The page that edits it doesn't have to own (or re-save) the whole
/// character, so an edit can't overwrite, or be overwritten by, the rest of the character held in
/// another copy. The caller reloads its copy afterwards.
/// </summary>
[Serializable]
public class CharacterNarrativeUpdater : CommandBase<CharacterNarrativeUpdater>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterNarrativeUpdater), new GameMechanics.Security.CharacterAccessRule(Csla.Rules.AuthorizationActions.EditObject, write: true));
    }

    /// <summary>Sets <paramref name="field"/> of character <paramref name="characterId"/> to <paramref name="value"/>.</summary>
    [Execute]
    private Task ExecuteAsync(int characterId, NarrativeField field, string? value, [Inject] ICharacterDal dal, [Inject] IUnitOfWork unitOfWork) =>
        // Read and write in one transaction, so no other save can land in between
        unitOfWork.RunAsync(() => SetNarrativeAsync(characterId, field, value, dal));

    private static async Task SetNarrativeAsync(int characterId, NarrativeField field, string? value, ICharacterDal dal)
    {
        var character = await dal.GetCharacterAsync(characterId);
        value ??= string.Empty;
        switch (field)
        {
            case NarrativeField.Height: character.Height = value; break;
            case NarrativeField.Weight: character.Weight = value; break;
            case NarrativeField.SkinDescription: character.SkinDescription = value; break;
            case NarrativeField.HairDescription: character.HairDescription = value; break;
            case NarrativeField.Aliases: character.Aliases = value; break;
            case NarrativeField.Description: character.Description = value; break;
            case NarrativeField.Notes: character.Notes = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(field), field, "Not a narrative field.");
        }
        await dal.SaveCharacterAsync(character);
    }

    /// <summary>Sets character <paramref name="characterId"/>'s birthdate (game-time epoch seconds).</summary>
    [Execute]
    private Task ExecuteAsync(int characterId, long birthdate, [Inject] ICharacterDal dal, [Inject] IUnitOfWork unitOfWork) =>
        unitOfWork.RunAsync(async () =>
        {
            var character = await dal.GetCharacterAsync(characterId);
            character.Birthdate = birthdate;
            await dal.SaveCharacterAsync(character);
        });
}
