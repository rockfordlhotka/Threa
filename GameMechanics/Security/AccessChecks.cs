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

        // A server-made principal for one character (ThreaPrincipal.ForCharacter): that one only
        if (ThreaPrincipal.ActingOnCharacterId(user) is { } only)
            return only == characterId;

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
    public static bool CanEditCharacter(IPrincipal? user, int characterId, int playerId, bool isNpc, IReadOnlyCollection<Guid> tableIds)
    {
        if (ThreaPrincipal.IsStaff(user))
            return true;
        if (ThreaPrincipal.ActingOnCharacterId(user) is { } only)
            return only == characterId;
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

    /// <summary>Whether the caller runs the table: its game master, or an administrator.
    /// <paramref name="asUser"/>: the caller the check is made for instead of the ambient one (a full-round
    /// cast's completion reading a map in the time system's flow, with the rights the cast started with;
    /// design/POWERS.md "Built (stage 10c)").</summary>
    public static async Task<bool> IsTableGameMasterAsync(ApplicationContext applicationContext, Guid tableId, IPrincipal? asUser = null)
    {
        var user = asUser ?? applicationContext.User;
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
    /// Whether the caller is a member of a table: an administrator, its game master, a player with a
    /// character at it, or its NPC agent. Unlike <see cref="CanReadTableAsync"/>, another table's
    /// game master isn't (the battle map's readers: design/BATTLE_MAP.md "Server shape"). A server-made
    /// principal for a cast's completion (<see cref="ThreaPrincipal.ForCastCompletion"/>) - and only that
    /// one - is a member of the table the cast started at, the one its claim carries, only: the time
    /// system completes a full-round cast as its caster (design/POWERS.md "Built (stage 10c)"), reading
    /// the map the cast reads and starting the cast's exchanges as the caster - at the table the cast
    /// started at, never at another the caster is listed at by then. A plain
    /// <see cref="ThreaPrincipal.ForCharacter"/> isn't (it reads and changes its one character and
    /// nothing else).
    /// <paramref name="asUser"/>: the caller the check is made for instead of the ambient one - a full-round
    /// cast's completion reads the map in the time system's own flow and unit of work, with the rights the
    /// cast started with passed to it explicitly (the shared context's user is never swapped).
    /// </summary>
    public static async Task<bool> IsTableMemberAsync(ApplicationContext applicationContext, Guid tableId, IPrincipal? asUser = null)
    {
        var user = asUser ?? applicationContext.User;
        if (ThreaPrincipal.IsAdministrator(user))
            return true;
        // A server-made principal for a cast's completion (ThreaPrincipal.ForCastCompletion): a member of
        // the table the cast started at only - the one its claim carries - never another table its caster
        // is listed at by then
        if (ThreaPrincipal.IsCastCompletion(user))
            return ThreaPrincipal.CastTableId(user) == tableId;
        if (ThreaPrincipal.AgentTableId(user) is { } agentTable)
            return agentTable == tableId;
        if (ThreaPrincipal.PlayerId(user) is not { } me)
            return false;
        var tableDal = Dal<ITableDal>(applicationContext);
        try
        {
            if ((await tableDal.GetTableAsync(tableId)).GameMasterId == me)
                return true;
        }
        catch (NotFoundException)
        {
            return false;
        }
        return (await tableDal.GetTableCharactersAsync(tableId)).Any(tc => tc.PlayerId == me);
    }

    /// <summary>
    /// Whether a token stands for the caller's own player character (no database access): the
    /// token a player may move. The table's GM (or an administrator) may move any.
    /// </summary>
    public static bool IsOwnToken(IPrincipal? user, Threa.Dal.Dto.SceneTokenDto token) =>
        token.Kind == Threa.Dal.Dto.SceneTokenKind.Character
        && token.Character is { IsNpc: false } character
        && ThreaPrincipal.AgentTableId(user) == null
        && ThreaPrincipal.PlayerId(user) is { } me && character.PlayerId == me;

    /// <summary>
    /// Whether the caller may move token <paramref name="tokenId"/> at table <paramref name="tableId"/>:
    /// the table's game master or an administrator (any of its tokens), or the player whose
    /// character it stands for (<see cref="IsOwnToken"/>), or the table's NPC agent for an NPC's token
    /// (stage 10), when it's on one of that table's scenes.
    /// A token that doesn't exist (any more) is the table members' to be told so.
    /// </summary>
    public static async Task<bool> CanMoveTokenAsync(ApplicationContext applicationContext, Guid tableId, Guid tokenId)
    {
        if (await IsTableGameMasterAsync(applicationContext, tableId))
            return true;
        var token = await Dal<ISceneDal>(applicationContext).GetTokenAsync(tokenId);
        if (token == null)
            return await IsTableMemberAsync(applicationContext, tableId);
        // Stage 10: the table's NPC agent moves its NPCs (at once since Rocky 2026-12-07; checked and metered as a player's)
        var agentsNpc = ThreaPrincipal.AgentTableId(applicationContext.User) == tableId
            && token.Kind == Threa.Dal.Dto.SceneTokenKind.Character && token.Character is { IsNpc: true };
        if (!agentsNpc && !IsOwnToken(applicationContext.User, token))
            return false;
        try
        {
            return (await Dal<ISceneDal>(applicationContext).GetSceneAsync(token.SceneId)).TableId == tableId;
        }
        catch (NotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the caller may put a stored map image on a map of theirs: administrators, the player
    /// who uploaded it, and the owner of a map that places it (an upload is what lets a GM use an image).
    /// </summary>
    public static async Task<bool> CanUseMapImageAsync(ApplicationContext applicationContext, Threa.Dal.Dto.MapImageDto image)
    {
        var user = applicationContext.User;
        if (ThreaPrincipal.IsAdministrator(user))
            return true;
        if (ThreaPrincipal.PlayerId(user) is not { } me)
            return false;
        if (image.UploadedByPlayerId == me)
            return true;
        return (await Dal<IMapImageDal>(applicationContext).GetUsesAsync(image.Id)).MapOwnerIds.Contains(me);
    }

    /// <summary>
    /// Whether the caller may see a stored map image: whoever may use it
    /// (<see cref="CanUseMapImageAsync"/>); the game master of a table with a scene that places it,
    /// and that table's NPC agent (they see every layer of every scene); and a player at such a
    /// table only while the image is on a layer visible to players on the table's <b>active</b>
    /// scene, or is the art of an object token there they may see (stage 6; the server never sends
    /// what the character can't see: GM layers, hidden layers and objects, scenes taken down).
    /// A character's stored portrait (stage 23) whoever may read the character, and a player at a table whose
    /// active scene shows players its token (<see cref="CanSeePortraitAsync"/>).
    /// Which tables have a scene placing an image comes from the <c>MapImageUses</c> index
    /// (<see cref="IMapImageDal.GetUsesAsync"/>); only a player's check reads one scene document,
    /// the table's active one.
    /// </summary>
    public static async Task<bool> CanReadMapImageAsync(ApplicationContext applicationContext, Threa.Dal.Dto.MapImageDto image)
    {
        var user = applicationContext.User;
        if (ThreaPrincipal.IsAdministrator(user))
            return true;
        // A table's NPC agent runs its table's NPCs, hidden ones included: every scene of its table
        if (ThreaPrincipal.AgentTableId(user) is { } agentTable)
        {
            var agentUses = await Dal<IMapImageDal>(applicationContext).GetUsesAsync(image.Id);
            if (agentUses.SceneTableIds.Contains(agentTable))
                return true;
            // Stage 23: the stored portrait of a character at its table (it reads every one there)
            foreach (var characterId in agentUses.PortraitCharacterIds)
            {
                if (await CanAccessCharacterAsync(applicationContext, characterId, write: false))
                    return true;
            }
            return false;
        }
        if (ThreaPrincipal.PlayerId(user) is not { } me)
            return false;
        if (image.UploadedByPlayerId == me)
            return true;
        var uses = await Dal<IMapImageDal>(applicationContext).GetUsesAsync(image.Id);
        if (uses.MapOwnerIds.Contains(me))
            return true;
        if (uses.PortraitCharacterIds.Count > 0 && await CanSeePortraitAsync(applicationContext, me, uses.PortraitCharacterIds))
            return true;
        var tableDal = Dal<ITableDal>(applicationContext);
        foreach (var tableId in uses.SceneTableIds)
        {
            Threa.Dal.Dto.GameTable table;
            try
            {
                table = await tableDal.GetTableAsync(tableId);
            }
            catch (NotFoundException)
            {
                continue;
            }
            if (table.GameMasterId == me)
                return true;
            if (table.ActiveSceneId is not { } sceneId
                || !(await tableDal.GetTableCharactersAsync(tableId)).Any(tc => tc.PlayerId == me))
                continue;
            try
            {
                var sceneDal = Dal<ISceneDal>(applicationContext);
                var scene = await sceneDal.GetSceneAsync(sceneId);
                if (Map.SceneView.PlayersSeeImage(scene.Document, image.Id))
                    return true;
                // An object token's own art (stage 6), while players may see the token, or a hidden one the
                // player's characters (the party with Shared vision) found by searching (stage 22)
                var tokens = await sceneDal.GetTokensAsync(sceneId);
                if (Map.SceneView.PlayersSeeImage(scene.Document, tokens, image.Id))
                    return true;
                if (tokens.Any(t => t.ImageId == image.Id))
                {
                    var mine = (await tableDal.GetTableCharactersAsync(tableId)).Where(tc => tc.PlayerId == me).Select(tc => tc.CharacterId).ToList();
                    var found = Map.SceneFinds.Of(await Dal<ISceneExplorationDal>(applicationContext).GetFindsAsync(sceneId))
                        .FoundTokens(mine, scene.VisionMode == Threa.Dal.Dto.SceneVisionMode.Shared, tokens, scene.Document);
                    if (Map.SceneView.PlayersSeeImage(scene.Document, tokens, image.Id, found))
                        return true;
                }
            }
            catch (NotFoundException)
            {
                // Deleted meanwhile
            }
        }
        return false;
    }

    /// <summary>
    /// Stage 23 (design/BATTLE_MAP.md "Built (stage 23)"): whether player <paramref name="me"/> may see the
    /// stored portrait of one of <paramref name="characterIds"/>: whoever may read the character (its player,
    /// game masters and administrators, as for its portrait URL), and a player at a table whose active scene
    /// has that character's token and who is shown it there (review of #328; for Rocky): with the whole map
    /// shown, by <see cref="Map.SceneView.WholeMapShows"/> (the one rule <see cref="Map.SceneView"/> sends tokens
    /// by: an invisible token only to a viewer who sees invisible or sees it now); otherwise a party member's
    /// token the party shares sight with, or one one of the player's characters (the party's, with shared
    /// sight) has seen on the scene (a last-seen marker: what they see now or saw). A token in their fog they
    /// never saw isn't theirs to fetch. Narrow reads only (review of #328): the scene's two settings, the
    /// tokens of the character and the viewers, and the markers for that one token.
    /// </summary>
    private static async Task<bool> CanSeePortraitAsync(ApplicationContext applicationContext, int me, IReadOnlyList<int> characterIds)
    {
        var tableDal = Dal<ITableDal>(applicationContext);
        var sceneDal = Dal<ISceneDal>(applicationContext);
        foreach (var characterId in characterIds)
        {
            if (await CanAccessCharacterAsync(applicationContext, characterId, write: false))
                return true;
            foreach (var table in await tableDal.GetTablesForCharacterAsync(characterId))
            {
                if (table.ActiveSceneId is not { } sceneId)
                    continue;
                var atTable = await tableDal.GetTableCharactersAsync(table.Id);
                var mine = atTable.Where(tc => tc.PlayerId == me).Select(tc => tc.CharacterId).ToHashSet();
                if (mine.Count == 0 || await sceneDal.GetViewSettingsAsync(sceneId) is not { } settings)
                    continue;
                var shared = settings.VisionMode == Threa.Dal.Dto.SceneVisionMode.Shared;
                // Whose sight the player is shown: their own characters', or with shared sight the party's
                var through = shared ? atTable.Select(tc => tc.CharacterId).ToHashSet() : mine;
                var found = await sceneDal.GetCharacterTokensAsync(sceneId, through.Append(characterId).ToList());
                var exploration = Dal<ISceneExplorationDal>(applicationContext);
                // A hidden NPC the player's characters (the party's, with shared sight) found by searching is shown
                // to them as any other (stage 22, SceneView.ShownTo); the finds are read only for a hidden one
                var ofCharacter = found.Where(t => t.CharacterId == characterId).ToList();
                var known = ofCharacter.All(Map.SceneView.PlayersSee) ? new HashSet<Guid>()
                    : Map.SceneFinds.Of(await exploration.GetFindsAsync(sceneId)).Known(mine, shared, Threa.Dal.Dto.SceneFindKind.Token);
                var tokens = ofCharacter.Where(t => Map.SceneView.ShownTo(t, known)).ToList();
                if (tokens.Count == 0)
                    continue;
                var viewerTokens = found.Where(t => t.CharacterId is { } id && (through.Contains(id) || mine.Contains(id))
                    && Map.SceneVisibility.IsPartyToken(t)).ToList();
                foreach (var token in tokens)
                {
                    var markers = (await exploration.GetLastSeenOfTokenAsync(sceneId, token.Id))
                        .Where(m => through.Contains(m.CharacterId)).ToList();
                    // (A hidden NPC found by searching is never remembered as a marker: the find is enough, as for an
                    // object's art, CanReadMapImageAsync)
                    if (settings.PlayersSeeAll
                        ? Map.SceneView.WholeMapShows(token, null, viewerTokens, _ => markers.Any(m => m.Visible), known)
                        : !Map.SceneView.PlayersSee(token) || shared && Map.SceneVisibility.IsPartyToken(token) || markers.Count > 0)
                        return true;
                }
            }
        }
        return false;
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
