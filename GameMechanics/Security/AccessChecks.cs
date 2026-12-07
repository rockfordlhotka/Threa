using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.Security;

/// <summary>
/// The access checks the authorization rules share. Who may do what:
/// <list type="bullet">
/// <item>Game masters and administrators: every character, NPC and template (the GM tools work
/// across characters: XP, archive, templates).</item>
/// <item>A player: their own characters; a table they have a character at (read).</item>
/// <item>An NPC agent: anything at its table (read); its table's NPCs (write).</item>
/// <item>A table: its own game master (write) and administrators.</item>
/// </list>
/// </summary>
public static class AccessChecks
{
    /// <summary>Whether the caller may read (or, with <paramref name="write"/>, change) a character.</summary>
    public static async Task<bool> CanAccessCharacterAsync(ApplicationContext applicationContext, int characterId, bool write)
    {
        var user = applicationContext.User;
        if (ThreaPrincipal.IsStaff(user))
            return true;

        if (ThreaPrincipal.AgentTableId(user) is { } agentTable)
        {
            var atTable = (await Dal<ITableDal>(applicationContext).GetTableCharactersAsync(agentTable))
                .Any(tc => tc.CharacterId == characterId);
            if (!atTable)
                return false;
            if (!write)
                return true;
            return (await FindCharacterAsync(applicationContext, characterId))?.IsNpc == true;
        }

        if (ThreaPrincipal.PlayerId(user) is not { } me)
            return false;
        return (await FindCharacterAsync(applicationContext, characterId))?.PlayerId == me;
    }

    /// <summary>
    /// Whether the caller may change a character already loaded (no database access, so it's cheap
    /// enough for <c>IsSavable</c> checks while a page renders). An agent's NPC must be at its table:
    /// <paramref name="tableIds"/> are the tables the character is at.
    /// </summary>
    public static bool CanEditCharacter(IPrincipal? user, int playerId, bool isNpc, IReadOnlyCollection<Guid> tableIds)
    {
        if (ThreaPrincipal.IsStaff(user))
            return true;
        if (ThreaPrincipal.AgentTableId(user) is { } agentTable)
            return isNpc && tableIds.Contains(agentTable);
        return ThreaPrincipal.PlayerId(user) is { } me && playerId == me;
    }

    /// <summary>Whether the caller may read a table: its GM or staff, a player with a character at it, or its agent.</summary>
    public static async Task<bool> CanReadTableAsync(ApplicationContext applicationContext, Guid tableId)
    {
        var user = applicationContext.User;
        if (ThreaPrincipal.IsStaff(user))
            return true;
        if (ThreaPrincipal.AgentTableId(user) is { } agentTable)
            return agentTable == tableId;
        if (ThreaPrincipal.PlayerId(user) is not { } me)
            return false;
        return (await Dal<ITableDal>(applicationContext).GetTableCharactersAsync(tableId)).Any(tc => tc.PlayerId == me);
    }

    /// <summary>Whether the caller runs the table: its game master, or an administrator.</summary>
    public static async Task<bool> IsTableGameMasterAsync(ApplicationContext applicationContext, Guid tableId)
    {
        var user = applicationContext.User;
        if (ThreaPrincipal.IsAdministrator(user))
            return true;
        if (ThreaPrincipal.PlayerId(user) is not { } me)
            return false;
        try
        {
            return (await Dal<ITableDal>(applicationContext).GetTableAsync(tableId)).GameMasterId == me;
        }
        catch (NotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the caller may manage a loaded map (no database access): administrators, and the
    /// game master who owns it.
    /// </summary>
    public static bool CanManageMap(IPrincipal? user, int ownerPlayerId) =>
        ThreaPrincipal.IsAdministrator(user)
        || ThreaPrincipal.IsStaff(user) && ThreaPrincipal.PlayerId(user) is { } me && me == ownerPlayerId;

    /// <summary>
    /// Whether the caller may read, change or delete map <paramref name="mapId"/> (see
    /// <see cref="CanManageMap"/>). False for a map that doesn't exist, except for administrators.
    /// </summary>
    public static async Task<bool> CanManageMapAsync(ApplicationContext applicationContext, int mapId)
    {
        var user = applicationContext.User;
        if (ThreaPrincipal.IsAdministrator(user))
            return true;
        if (!ThreaPrincipal.IsStaff(user) || ThreaPrincipal.PlayerId(user) is not { } me)
            return false;
        return await Dal<IMapDal>(applicationContext).GetMapOwnerAsync(mapId) == me;
    }

    /// <summary>
    /// Whether the caller may see a stored map image: administrators, the player who uploaded it,
    /// and the owner of a map that places it.
    /// </summary>
    /// <remarks>Stage 3 (scenes) adds: a member of a table with a scene that uses it.</remarks>
    public static async Task<bool> CanReadMapImageAsync(ApplicationContext applicationContext, Threa.Dal.Dto.MapImageDto image)
    {
        var user = applicationContext.User;
        if (ThreaPrincipal.IsAdministrator(user))
            return true;
        if (ThreaPrincipal.PlayerId(user) is not { } me)
            return false;
        if (image.UploadedByPlayerId == me)
            return true;
        return (await Dal<IMapDal>(applicationContext).GetOwnersOfMapsUsingImageAsync(image.Id)).Contains(me);
    }

    private static async Task<Threa.Dal.Dto.Character?> FindCharacterAsync(ApplicationContext applicationContext, int characterId)
    {
        try
        {
            return await Dal<ICharacterDal>(applicationContext).GetCharacterAsync(characterId);
        }
        catch (NotFoundException)
        {
            return null;
        }
    }

    private static T Dal<T>(ApplicationContext applicationContext) where T : notnull =>
        applicationContext.GetRequiredService<T>();
}
