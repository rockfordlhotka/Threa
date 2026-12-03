using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.GamePlay;

/// <summary>
/// Brings a dead character at the table back to life (the GM's call: a healing spell,
/// a medical pod, divine favour), as its own unit of work on the stored character: clears the
/// death, sets VIT to 1 with no VIT damage left pending (or they'd die again at the end of the
/// round), and records the revival in the chronicle at the table's game time. At VIT 1 they
/// can't act and pass out at the end of the round; the GM adjusts VIT from there. The table's
/// game master (or an administrator) only. The caller reloads its copy afterwards.
/// </summary>
[Serializable]
public class CharacterReviver : CommandBase<CharacterReviver>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterReviver), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>VIT a revived character has.</summary>
    public const int RevivedVitality = 1;

    /// <summary>Revives character <paramref name="characterId"/> at table <paramref name="tableId"/>; <paramref name="how"/> says what brought them back.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, string? how, [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        unitOfWork.RunAsync(async () =>
        {
            var character = await characterDal.GetCharacterAsync(characterId);
            var atTable = (await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId);
            if (!atTable)
                throw new InvalidOperationException($"{character.Name} isn't at this table.");
            if (character.DiedAtGameTime is null)
                throw new InvalidOperationException($"{character.Name} isn't dead.");

            var table = await tableDal.GetTableAsync(tableId);
            character.DiedAtGameTime = null;
            character.VitValue = Math.Max(character.VitValue, RevivedVitality);
            character.VitPendingDamage = 0;
            character.Events.Add(new CharacterEvent
            {
                GameTimeSeconds = CharacterChronicle.TableTime(table),
                Kind = CharacterEventKind.Revival,
                Description = string.IsNullOrWhiteSpace(how) ? "Revived" : $"Revived: {how.Trim()}"
            });
            await characterDal.SaveCharacterAsync(character);
        });
}
