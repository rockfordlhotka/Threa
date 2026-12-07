using Csla;
using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.GamePlay;

/// <summary>
/// Command object to detach a character from a table.
/// A character can only be attached to one table at a time, so this removes them from their current table.
/// </summary>
[Serializable]
public class TableCharacterDetacher : CommandBase<TableCharacterDetacher>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TableCharacterDetacher), new GameMechanics.Security.CharacterAccessRule(Csla.Rules.AuthorizationActions.EditObject, write: true));
    }

    public static readonly PropertyInfo<bool> SuccessProperty = RegisterProperty<bool>(nameof(Success));
    public bool Success
    {
        get => ReadProperty(SuccessProperty);
        private set => LoadProperty(SuccessProperty, value);
    }

    public static readonly PropertyInfo<string?> ErrorMessageProperty = RegisterProperty<string?>(nameof(ErrorMessage));
    public string? ErrorMessage
    {
        get => ReadProperty(ErrorMessageProperty);
        private set => LoadProperty(ErrorMessageProperty, value);
    }

    public static readonly PropertyInfo<string?> TableNameProperty = RegisterProperty<string?>(nameof(TableName));
    public string? TableName
    {
        get => ReadProperty(TableNameProperty);
        private set => LoadProperty(TableNameProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(int characterId, [Inject] ITableDal tableDal,
        [Inject(AllowNull = true)] GameMechanics.Messaging.IMapUpdateService? mapUpdates)
    {
        try
        {
            // Find the table the character is attached to
            var table = await tableDal.GetTableForCharacterAsync(characterId);

            if (table == null)
            {
                LoadProperty(SuccessProperty, false);
                LoadProperty(ErrorMessageProperty, "Character is not attached to any table.");
                return;
            }

            // Store the table name for confirmation message
            LoadProperty(TableNameProperty, table.Name);

            // Remove the character from the table
            await tableDal.RemoveCharacterFromTableAsync(table.Id, characterId);

            LoadProperty(SuccessProperty, true);
            // Its tokens on the table's scenes went with it
            GameMechanics.Messaging.MapUpdateServiceExtensions.CharactersChanged(mapUpdates, table.Id);
        }
        catch (Exception ex)
        {
            LoadProperty(SuccessProperty, false);
            LoadProperty(ErrorMessageProperty, $"Failed to detach character: {ex.Message}");
        }
    }
}
