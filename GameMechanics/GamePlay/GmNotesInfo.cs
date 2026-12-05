using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.GamePlay;

/// <summary>
/// The game master's private notes on a character at their table (changed with
/// <see cref="GmNotesUpdater"/>). Its game master (or an administrator) only.
/// </summary>
[Serializable]
public class GmNotesInfo : ReadOnlyBase<GmNotesInfo>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(GmNotesInfo), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.GetObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<string?> NotesProperty = RegisterProperty<string?>(nameof(Notes));
    /// <summary>The notes, or null when there are none (or the character isn't at the table).</summary>
    public string? Notes
    {
        get => GetProperty(NotesProperty);
        private set => LoadProperty(NotesProperty, value);
    }

    /// <summary>The notes on character <paramref name="characterId"/> at table <paramref name="tableId"/>.</summary>
    [Fetch]
    private async Task FetchAsync(Guid tableId, int characterId, [Inject] ITableDal tableDal)
    {
        Notes = await tableDal.GetGmNotesAsync(tableId, characterId);
    }
}
