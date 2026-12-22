using System;
using System.Threading;
using System.Threading.Tasks;
using Csla.Core;
using Csla.Rules;

namespace GameMechanics.Security;

/// <summary>What a table rule allows.</summary>
public enum TableAccess
{
    /// <summary>Its GM, staff, a player with a character at it, or its NPC agent.</summary>
    Read,
    /// <summary>Its game master, or an administrator.</summary>
    GameMaster,
    /// <summary>Its game master, an administrator, a player with a character at it, or its NPC agent
    /// (not other game masters: <see cref="AccessChecks.IsTableMemberAsync"/>).</summary>
    Member
}

internal static class Criterion
{
    /// <summary>The data portal criterion at <paramref name="index"/>, if it's a <typeparamref name="T"/>.</summary>
    public static bool TryGet<T>(IAuthorizationContext context, int index, out T value)
    {
        if (context.Criteria is { } criteria && criteria.Length > index && criteria[index] is T t)
        {
            value = t;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>
    /// True when the data portal asks about the type in general (no object, no criteria), e.g. a
    /// view model deciding whether to show a Save button: any signed-in caller may try.
    /// </summary>
    public static bool IsTypeLevel(IAuthorizationContext context) =>
        context.Target == null && (context.Criteria == null || context.Criteria.Length == 0);
}

/// <summary>
/// A player id the caller supplies (a criterion, or the object's own id property) must be the
/// caller's own: commands and lists keyed by a player id can't act for someone else.
/// Administrators may act for anyone.
/// </summary>
public sealed class IsCallerRule : AuthorizationRule
{
    private readonly int _criteriaIndex;
    private readonly IPropertyInfo? _idProperty;
    private readonly bool _staffMayActForOthers;

    /// <param name="criteriaIndex">Which data portal criterion is the player id.</param>
    /// <param name="staffMayActForOthers">Game masters may also act for others (e.g. create NPCs).</param>
    public IsCallerRule(AuthorizationActions action, int criteriaIndex, bool staffMayActForOthers = false) : base(action)
    {
        _criteriaIndex = criteriaIndex;
        _staffMayActForOthers = staffMayActForOthers;
        CacheResult = false;
    }

    /// <param name="idProperty">The object's property holding the player id (for edits of a loaded object).</param>
    public IsCallerRule(AuthorizationActions action, IPropertyInfo idProperty) : base(action)
    {
        _idProperty = idProperty;
        CacheResult = false;
    }

    protected override void Execute(IAuthorizationContext context)
    {
        var user = context.ApplicationContext.User;
        if (ThreaPrincipal.IsAdministrator(user) || _staffMayActForOthers && ThreaPrincipal.IsStaff(user))
        {
            context.HasPermission = true;
            return;
        }
        if (ThreaPrincipal.PlayerId(user) is not { } me)
        {
            context.HasPermission = false;
            return;
        }
        if (Criterion.IsTypeLevel(context))
        {
            context.HasPermission = true;
            return;
        }

        int? id = null;
        if (_idProperty != null && context.Target != null)
            id = ReadProperty(context.Target, _idProperty) as int?;
        else if (Criterion.TryGet<int>(context, _criteriaIndex, out var fromCriteria))
            id = fromCriteria;
        context.HasPermission = id == me;
    }
}

/// <summary>
/// Access to a character (see <see cref="AccessChecks"/>): by a character id criterion, or a
/// loaded <see cref="CharacterEdit"/> (checked in memory, no database access).
/// </summary>
/// <remarks>
/// Asynchronous, so it's for data portal calls (fetch, delete or execute by id). CSLA's per-object
/// checks (<c>IsSavable</c>) don't run async rules: a type using it for DeleteObject must be
/// deleted by id (<c>DeleteAsync(id)</c>), never by marking a loaded object deleted and saving it.
/// </remarks>
public sealed class CharacterAccessRule : AuthorizationRuleAsync
{
    private readonly bool _write;
    private readonly int _criteriaIndex;

    /// <param name="write">Changing the character, rather than reading it.</param>
    /// <param name="criteriaIndex">Which data portal criterion is the character id.</param>
    public CharacterAccessRule(AuthorizationActions action, bool write, int criteriaIndex = 0) : base(action)
    {
        _write = write;
        _criteriaIndex = criteriaIndex;
        CacheResult = false;
    }

    protected override async Task ExecuteAsync(IAuthorizationContext context, CancellationToken ct)
    {
        var user = context.ApplicationContext.User;
        if (context.Target is CharacterEdit character)
        {
            context.HasPermission = AccessChecks.CanEditCharacter(user, character.Id, character.PlayerId, character.IsNpc, character.TableIds);
        }
        else if (Criterion.TryGet<int>(context, _criteriaIndex, out var characterId))
        {
            context.HasPermission = await AccessChecks.CanAccessCharacterAsync(context.ApplicationContext, characterId, _write);
        }
        else
        {
            context.HasPermission = Criterion.IsTypeLevel(context) && IsSignedIn(user);
        }
    }

    internal static bool IsSignedIn(System.Security.Principal.IPrincipal? user) =>
        ThreaPrincipal.PlayerId(user) != null || ThreaPrincipal.AgentTableId(user) != null;
}

/// <summary>
/// Changing a loaded <see cref="CharacterEdit"/>. Synchronous and in memory: CSLA checks it for
/// <c>IsSavable</c> (every render of an edit page), and per-object checks don't run async rules.
/// </summary>
public sealed class CharacterEditRule : AuthorizationRule
{
    public CharacterEditRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override void Execute(IAuthorizationContext context)
    {
        var user = context.ApplicationContext.User;
        context.HasPermission = context.Target is CharacterEdit character
            ? AccessChecks.CanEditCharacter(user, character.Id, character.PlayerId, character.IsNpc, character.TableIds)
            : CharacterAccessRule.IsSignedIn(user);
    }
}

/// <summary>
/// Changing a loaded <see cref="GamePlay.TableEdit"/>: its game master or an administrator.
/// Synchronous for the same reason as <see cref="CharacterEditRule"/>.
/// </summary>
public sealed class TableEditRule : AuthorizationRule
{
    public TableEditRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override void Execute(IAuthorizationContext context)
    {
        var user = context.ApplicationContext.User;
        context.HasPermission = context.Target is GamePlay.TableEdit table
            ? ThreaPrincipal.IsAdministrator(user) || ThreaPrincipal.PlayerId(user) is { } me && table.GameMasterId == me
            : ThreaPrincipal.IsStaff(user);
    }
}

/// <summary>Access to a table: by a table id criterion, or a loaded <see cref="GamePlay.TableEdit"/>.</summary>
public sealed class TableAccessRule : AuthorizationRuleAsync
{
    private readonly TableAccess _access;
    private readonly int _criteriaIndex;

    /// <param name="criteriaIndex">Which data portal criterion is the table id.</param>
    public TableAccessRule(AuthorizationActions action, TableAccess access, int criteriaIndex = 0) : base(action)
    {
        _access = access;
        _criteriaIndex = criteriaIndex;
        CacheResult = false;
    }

    protected override async Task ExecuteAsync(IAuthorizationContext context, CancellationToken ct)
    {
        var user = context.ApplicationContext.User;
        if (context.Target is GamePlay.TableEdit table)
        {
            context.HasPermission = ThreaPrincipal.IsAdministrator(user)
                || ThreaPrincipal.PlayerId(user) is { } me && table.GameMasterId == me
                || _access == TableAccess.Read && await AccessChecks.CanReadTableAsync(context.ApplicationContext, table.Id);
        }
        else if (Criterion.TryGet<Guid>(context, _criteriaIndex, out var tableId))
        {
            context.HasPermission = _access switch
            {
                TableAccess.GameMaster => await AccessChecks.IsTableGameMasterAsync(context.ApplicationContext, tableId),
                TableAccess.Member => await AccessChecks.IsTableMemberAsync(context.ApplicationContext, tableId),
                _ => await AccessChecks.CanReadTableAsync(context.ApplicationContext, tableId)
            };
        }
        else
        {
            context.HasPermission = Criterion.IsTypeLevel(context) && CharacterAccessRule.IsSignedIn(user);
        }
    }
}

/// <summary>
/// Changing a loaded <see cref="Map.MapEdit"/>: its owner (a game master) or an administrator.
/// Synchronous for the same reason as <see cref="CharacterEditRule"/>.
/// </summary>
public sealed class MapEditRule : AuthorizationRule
{
    public MapEditRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override void Execute(IAuthorizationContext context)
    {
        var user = context.ApplicationContext.User;
        context.HasPermission = context.Target is Map.MapEdit map
            ? AccessChecks.CanManageMap(user, map.OwnerPlayerId)
            : ThreaPrincipal.IsStaff(user);
    }
}

/// <summary>Access to a map by a map id criterion (fetch, delete): its owner or an administrator.</summary>
public sealed class MapAccessRule : AuthorizationRuleAsync
{
    public MapAccessRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override async Task ExecuteAsync(IAuthorizationContext context, CancellationToken ct)
    {
        var user = context.ApplicationContext.User;
        if (context.Target is Map.MapEdit map)
            context.HasPermission = AccessChecks.CanManageMap(user, map.OwnerPlayerId);
        else if (Criterion.TryGet<int>(context, 0, out var mapId))
            context.HasPermission = await AccessChecks.CanManageMapAsync(context.ApplicationContext, mapId);
        else
            context.HasPermission = Criterion.IsTypeLevel(context) && ThreaPrincipal.IsStaff(user);
    }
}

/// <summary>
/// Moving a token (a table id criterion at 0, a token id at 1): the table's game master or an
/// administrator, or the player whose character the token stands for
/// (<see cref="AccessChecks.CanMoveTokenAsync"/>). Whether the GM has locked token movement is the
/// command's to say (a refusal with a message), not this rule's.
/// </summary>
public sealed class TokenMoveRule : AuthorizationRuleAsync
{
    public TokenMoveRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override async Task ExecuteAsync(IAuthorizationContext context, CancellationToken ct)
    {
        var user = context.ApplicationContext.User;
        if (Criterion.TryGet<Guid>(context, 0, out var tableId) && Criterion.TryGet<Guid>(context, 1, out var tokenId))
            context.HasPermission = await AccessChecks.CanMoveTokenAsync(context.ApplicationContext, tableId, tokenId);
        else
            context.HasPermission = Criterion.IsTypeLevel(context) && CharacterAccessRule.IsSignedIn(user);
    }
}

/// <summary>Only signed-in callers (a player or an NPC agent).</summary>
public sealed class IsSignedInRule : AuthorizationRule
{
    public IsSignedInRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override void Execute(IAuthorizationContext context) =>
        context.HasPermission = CharacterAccessRule.IsSignedIn(context.ApplicationContext.User);
}

/// <summary>Only game masters and administrators (the GM tools: templates, item/skill/species editors, NPCs).</summary>
public sealed class IsStaffRule : AuthorizationRule
{
    public IsStaffRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override void Execute(IAuthorizationContext context) =>
        context.HasPermission = ThreaPrincipal.IsStaff(context.ApplicationContext.User);
}

/// <summary>Only administrators.</summary>
public sealed class IsAdministratorRule : AuthorizationRule
{
    public IsAdministratorRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override void Execute(IAuthorizationContext context) =>
        context.HasPermission = ThreaPrincipal.IsAdministrator(context.ApplicationContext.User);
}

/// <summary>
/// A list fetched either for a player (an int player id criterion: must be the caller) or for a
/// table (a Guid table id criterion: must be its game master).
/// </summary>
public sealed class PlayerOrTableGameMasterRule : AuthorizationRuleAsync
{
    public PlayerOrTableGameMasterRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override async Task ExecuteAsync(IAuthorizationContext context, CancellationToken ct)
    {
        var user = context.ApplicationContext.User;
        if (Criterion.TryGet<Guid>(context, 0, out var tableId))
            context.HasPermission = await AccessChecks.IsTableGameMasterAsync(context.ApplicationContext, tableId);
        else if (Criterion.TryGet<int>(context, 0, out var playerId))
            context.HasPermission = ThreaPrincipal.IsAdministrator(user) || ThreaPrincipal.PlayerId(user) == playerId;
        else
            context.HasPermission = Criterion.IsTypeLevel(context) && CharacterAccessRule.IsSignedIn(user);
    }
}
/// <summary>
/// Revealing or hiding an NPC: the GM's command (<see cref="GamePlay.NpcVisibilitySetter"/>, criteria:
/// table id at 0, character id at 1, visibility at 2). The table's game master or an administrator;
/// or the table's NPC agent making an NPC at its own table visible to the players (finding 5: the
/// agent's approved `reveal` proposal) - never hiding one (only the GM may hide), and never another
/// table's NPC.
/// </summary>
public sealed class NpcRevealRule : AuthorizationRuleAsync
{
    public NpcRevealRule(AuthorizationActions action) : base(action)
    {
        CacheResult = false;
    }

    protected override async Task ExecuteAsync(IAuthorizationContext context, CancellationToken ct)
    {
        var user = context.ApplicationContext.User;
        if (Criterion.TryGet<Guid>(context, 0, out var tableId)
            && Criterion.TryGet<int>(context, 1, out var characterId)
            && Criterion.TryGet<bool>(context, 2, out var visible))
        {
            // The GM's table (administrators included by AccessChecks' rule)
            if (await AccessChecks.IsTableGameMasterAsync(context.ApplicationContext, tableId))
            {
                context.HasPermission = true;
                return;
            }
            // Finding 5: the table's NPC agent may step one of its own NPCs out of hiding, never
            // hide it, and never touch another table's NPC
            context.HasPermission = visible
                && ThreaPrincipal.AgentTableId(user) == tableId
                && await AccessChecks.CanAccessCharacterAsync(context.ApplicationContext, characterId, write: true);
            return;
        }
        context.HasPermission = Criterion.IsTypeLevel(context) && CharacterAccessRule.IsSignedIn(user);
    }
}
