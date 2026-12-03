using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.GamePlay;

/// <summary>
/// The game master knocks a character at their table out, or brings them round (a blow to the
/// head, smelling salts), as its own unit of work on the stored character. A GM knock-out lasts
/// until the GM brings them round (<see cref="CharacterEdit.PassedOutByGm"/>: the automatic
/// come-to rules in <see cref="Consciousness"/> don't apply to it). The table's game master (or an
/// administrator) only. The caller reloads its copy afterwards.
/// </summary>
[Serializable]
public class PassedOutSetter : CommandBase<PassedOutSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PassedOutSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>Sets whether character <paramref name="characterId"/> at table <paramref name="tableId"/> is passed out.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, bool passedOut, [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        unitOfWork.RunAsync(async () =>
        {
            var character = await characterDal.GetCharacterAsync(characterId);
            var atTable = (await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId);
            if (!atTable)
                throw new InvalidOperationException($"{character.Name} isn't at this table.");
            character.IsPassedOut = passedOut;
            character.PassedOutByGm = passedOut;
            await characterDal.SaveCharacterAsync(character);
        });
}
