using Csla;
using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.GamePlay;

/// <summary>
/// Read-only list of characters connected to a table.
/// </summary>
[Serializable]
public class TableCharacterList : ReadOnlyListBase<TableCharacterList, TableCharacterInfo>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TableCharacterList), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.GetObject, GameMechanics.Security.TableAccess.Read));
    }

    /// <summary>
    /// Fetches all characters at a specific table.
    /// </summary>
    [Fetch]
    private async Task FetchAsync(Guid tableId,
        [Inject] ITableDal tableDal,
        [Inject] ICharacterDal characterDal,
        [Inject] IChildDataPortal<TableCharacterInfo> characterPortal)
    {
        var tableCharacters = await tableDal.GetTableCharactersAsync(tableId);

        using (LoadListMode)
        {
            foreach (var tc in tableCharacters)
            {
                // The character's effects (wounds, conditions, concentration) are part of the
                // character record, which is where CharacterEdit keeps them
                Threa.Dal.Dto.Character? character = null;
                try
                {
                    character = await characterDal.GetCharacterAsync(tc.CharacterId);
                }
                catch (Exception ex) when (ex is NotFoundException or OperationFailedException)
                {
                    // Deleted but still listed at the table, or a record that can't be read:
                    // show a placeholder rather than failing the whole roster
                }

                Add(characterPortal.FetchChild(tc, character));
            }
        }
    }
}
