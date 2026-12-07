using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.GamePlay;

/// <summary>
/// Archives an NPC at a table: marks it archived and takes it off the table, in one unit of work,
/// so it's never archived but still at the table (or off the table but not archived). The table's
/// game master (or an administrator) only.
/// </summary>
[Serializable]
public class NpcArchiver : CommandBase<NpcArchiver>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(NpcArchiver), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 1));
    }

    /// <summary>Archives NPC <paramref name="characterId"/> and removes it from table <paramref name="tableId"/>.</summary>
    [Execute]
    private async Task ExecuteAsync(int characterId, Guid tableId, [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] GameMechanics.Messaging.IMapUpdateService? mapUpdates)
    {
        await unitOfWork.RunAsync(async () =>
        {
            var character = await NpcAt(characterId, tableId, characterDal, tableDal);
            character.IsArchived = true;
            await characterDal.SaveCharacterAsync(character);
            await tableDal.RemoveCharacterFromTableAsync(tableId, characterId);
        });
        // Its tokens went with it
        GameMechanics.Messaging.MapUpdateServiceExtensions.CharactersChanged(mapUpdates, tableId);
    }

    /// <summary>The NPC, if it is one and it's at the table; otherwise a refusal.</summary>
    internal static async Task<Threa.Dal.Dto.Character> NpcAt(int characterId, Guid tableId, ICharacterDal characterDal, ITableDal tableDal)
    {
        var character = await characterDal.GetCharacterAsync(characterId);
        if (!character.IsNpc)
            throw new InvalidOperationException($"{character.Name} isn't an NPC.");
        var atTable = (await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId);
        if (!atTable)
            throw new InvalidOperationException($"{character.Name} isn't at this table.");
        return character;
    }
}

/// <summary>
/// Brings an archived NPC back to a table, hidden from the players, in one unit of work. The game
/// master of the table it joins (or an administrator) only.
/// </summary>
[Serializable]
public class NpcRestorer : CommandBase<NpcRestorer>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(NpcRestorer), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 1));
    }

    /// <summary>Restores archived NPC <paramref name="characterId"/> to table <paramref name="tableId"/>.</summary>
    [Execute]
    private async Task ExecuteAsync(int characterId, Guid tableId, [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] GameMechanics.Messaging.IMapUpdateService? mapUpdates)
    {
        Guid? leftTableId = null;
        await unitOfWork.RunAsync(async () =>
        {
            var character = await characterDal.GetCharacterAsync(characterId);
            if (!character.IsNpc || !character.IsArchived)
                throw new InvalidOperationException($"{character.Name} isn't an archived NPC.");
            // Throws NotFoundException for a table that doesn't exist
            var table = await tableDal.GetTableAsync(tableId);

            character.IsArchived = false;
            character.VisibleToPlayers = false;
            await characterDal.SaveCharacterAsync(character);

            // A character is at one table at most
            if (await tableDal.GetTableForCharacterAsync(characterId) is { } current)
            {
                // Its tokens on that table's scenes go with it
                await tableDal.RemoveCharacterFromTableAsync(current.Id, characterId);
                leftTableId = current.Id;
            }
            await tableDal.AddCharacterToTableAsync(new Threa.Dal.Dto.TableCharacter
            {
                TableId = tableId,
                CharacterId = characterId,
                PlayerId = character.PlayerId,
                JoinedAt = DateTime.UtcNow,
                ConnectionStatus = Threa.Dal.Dto.ConnectionStatus.Connected,
                LastActivity = DateTime.UtcNow
            });
            // The table's theme is its setting (currencies, calendar)
            await TableSetting.AlignCharacterAsync(characterDal, characterId, table);
        });
        if (leftTableId is { } left)
            GameMechanics.Messaging.MapUpdateServiceExtensions.CharactersChanged(mapUpdates, left);
    }
}

/// <summary>The game master's private notes on a character at their table. Its game master (or an administrator) only.</summary>
[Serializable]
public class GmNotesUpdater : CommandBase<GmNotesUpdater>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(GmNotesUpdater), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>Sets the notes on character <paramref name="characterId"/> at table <paramref name="tableId"/>.</summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, int characterId, string? notes, [Inject] ITableDal tableDal)
    {
        try
        {
            await tableDal.UpdateGmNotesAsync(tableId, characterId, notes);
        }
        catch (NotFoundException)
        {
            throw new InvalidOperationException("This character is no longer at the table.");
        }
    }
}
