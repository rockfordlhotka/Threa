using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Security.Principal;
using GameMechanics.Player;

namespace GameMechanics.Security;

/// <summary>
/// Who is calling, read from the CSLA principal (<c>ApplicationContext.User</c>): a signed-in
/// player (cookie login: name identifier = player id, plus roles), or an NPC agent (the table
/// agent key: <see cref="AgentTableIdClaim"/>, no player id, no roles).
/// </summary>
public static class ThreaPrincipal
{
    /// <summary>Claim holding the table an NPC agent's key belongs to.</summary>
    public const string AgentTableIdClaim = "threa:table_id";

    /// <summary>The signed-in player's id, or null (anonymous, or an NPC agent).</summary>
    public static int? PlayerId(IPrincipal? principal) =>
        principal is ClaimsPrincipal { Identity.IsAuthenticated: true } p
        && int.TryParse(p.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id)
            ? id
            : null;

    /// <summary>The table an NPC agent runs, or null when the caller isn't an agent.</summary>
    public static Guid? AgentTableId(IPrincipal? principal) =>
        principal is ClaimsPrincipal { Identity.IsAuthenticated: true } p
        && Guid.TryParse(p.FindFirst(AgentTableIdClaim)?.Value, out var id)
            ? id
            : null;

    /// <summary>
    /// Claim of a principal the server makes for one change to one character it has already authorized
    /// (<see cref="ForCharacter"/>): it may read and change that character and nothing else.
    /// </summary>
    public const string CharacterClaim = "threa:character_id";

    /// <summary>The one character a server-made principal (<see cref="ForCharacter"/>) may change, or null.</summary>
    public static int? ActingOnCharacterId(IPrincipal? principal) =>
        principal is ClaimsPrincipal { Identity.IsAuthenticated: true } p
        && int.TryParse(p.FindFirst(CharacterClaim)?.Value, out var id)
            ? id
            : null;

    /// <summary>
    /// A principal that may read and change character <paramref name="characterId"/> only (no player, no roles): for
    /// a change the caller's own rules have already allowed that lands on a character the caller can't change itself,
    /// such as a power cast on a willing character at the caster's table (design/POWERS.md "Stage 3a"). Only
    /// GameMechanics makes one, after its own checks, and only for the load and save of that character.
    /// </summary>
    internal static ClaimsPrincipal ForCharacter(int characterId) =>
        new(new ClaimsIdentity([new Claim(CharacterClaim, characterId.ToString(System.Globalization.CultureInfo.InvariantCulture))], "threa:server"));

    /// <summary>
    /// A principal for the game master of a table (<paramref name="gmPlayerId"/>, the table's
    /// <c>GameMasterId</c>, with the GameMaster role that GM's own login has): the server makes it only
    /// for work the GM has already approved on their own screen - an NPC batch the GM approved on the
    /// GM table page (design/NPC_AGENT_MCP.md "NPC generation") - and runs it in a DI scope of its own
    /// whose <c>ApplicationContext.User</c> is it (as <see cref="ForCharacter"/>'s caller does). It has
    /// the GM's rights at that table, as the GM's own session does. Never make one for anything else:
    /// only GameMechanics makes these, and only after the GM approved the work.
    /// </summary>
    internal static ClaimsPrincipal ForTableGameMaster(int gmPlayerId) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, gmPlayerId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Name, $"player{gmPlayerId}"),
            new Claim(ClaimTypes.Role, Roles.GameMaster)
        ], "threa:server"));

    /// <summary>
    /// Claim of a server-made principal that reads with the staff rights a cast started with
    /// (<see cref="ForCastCompletion"/>): the time system completes a full-round cast as the server, and
    /// the cast's completion re-plans an area, a chain or a place's aim with the rights the cast itself
    /// started with (design/POWERS.md "Built (stage 10c)"). Scoped to one table with
    /// <see cref="CastStaffTableClaim"/>: the staff rights read the map of the table the cast started at,
    /// and no token of any other.
    /// </summary>
    public const string ServerStaffClaim = "threa:server_staff";

    /// <summary>
    /// Claim of a server-made principal's staff rights, scoped to the table they were read at
    /// (<see cref="ForCastCompletion"/>): the id of the table the cast started at. The staff rights
    /// see every token of that table's map only.
    /// </summary>
    public const string CastStaffTableClaim = "threa:cast_staff_table";

    /// <summary>
    /// Claim of a server-made principal for a cast's completion (<see cref="ForCastCompletion"/>): it may
    /// read and change the cast's caster, read the map of the table the cast started at, and - carrying the
    /// staff claim too, when the cast started with staff rights - read the map with those rights.
    /// </summary>
    public const string CastCompletionClaim = "threa:cast_completion";

    /// <summary>
    /// Claim of a server-made principal for a cast's completion (<see cref="ForCastCompletion"/>): the id
    /// of the table the cast started at. The principal is a member of that table only
    /// (<see cref="AccessChecks.IsTableMemberAsync"/>): the completion reads the map of the table the cast
    /// started at and starts its exchanges there, never at another table the caster is listed at by then.
    /// </summary>
    public const string CastTableClaim = "threa:cast_table";

    /// <summary>
    /// A principal for a cast's completion, for its caster: a server-made principal the time system's
    /// completion makes only for itself - a cast's completion (design/POWERS.md "Built (stage 10c)"). It
    /// may read and change the caster only (as <see cref="ForCharacter"/>) and is a member of the table
    /// the cast started at (<paramref name="tableId"/>, carried as <see cref="CastTableClaim"/>) only
    /// (<see cref="AccessChecks.IsTableMemberAsync"/>: the completion's map reads and the exchanges it
    /// start) - never another table the caster is listed at by then - reading the map with the staff
    /// rights the cast started with when <paramref name="staffRights"/> (the cast started with the table's
    /// GM's or an administrator's rights, or with its NPC agent's - the agent acts for the GM), so a hidden
    /// NPC the cast reaches stays a target it reaches at completion, as it was when the cast started. The
    /// staff rights are scoped to the table the cast started at (<paramref name="staffTableId"/>) - they
    /// see every token of that table's map and no token of any other. Never make one for anything else.
    /// </summary>
    internal static ClaimsPrincipal ForCastCompletion(int characterId, bool staffRights, Guid staffTableId,
        Guid tableId)
    {
        var claims = new List<Claim>
        {
            new Claim(CharacterClaim, characterId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(CastCompletionClaim, "1"),
            new Claim(CastTableClaim, tableId.ToString("D"))
        };
        if (staffRights)
        {
            claims.Add(new Claim(ServerStaffClaim, "1"));
            claims.Add(new Claim(CastStaffTableClaim, staffTableId.ToString("D")));
        }
        return new(new ClaimsIdentity(claims, "threa:server"));
    }

    /// <summary>The table a server-made principal's staff rights are scoped to
    /// (<see cref="ForCastCompletion"/>, <see cref="CastStaffTableClaim"/>), or null when it carries no
    /// staff rights or no table with them.</summary>
    public static Guid? ServerStaffTableId(IPrincipal? principal) =>
        principal is ClaimsPrincipal { Identity.IsAuthenticated: true } p
        && Guid.TryParse(p.FindFirst(CastStaffTableClaim)?.Value, out var id)
            ? id
            : null;

    /// <summary>The table a server-made principal for a cast's completion's membership is scoped to
    /// (<see cref="ForCastCompletion"/>, <see cref="CastTableClaim"/>), or null when it carries no
    /// table with it.</summary>
    public static Guid? CastTableId(IPrincipal? principal) =>
        principal is ClaimsPrincipal { Identity.IsAuthenticated: true } p
        && Guid.TryParse(p.FindFirst(CastTableClaim)?.Value, out var id)
            ? id
            : null;

    /// <summary>Whether this is a server-made principal for a cast's completion (<see cref="ForCastCompletion"/>).</summary>
    public static bool IsCastCompletion(IPrincipal? principal) =>
        principal is ClaimsPrincipal { Identity.IsAuthenticated: true } p && p.FindFirst(CastCompletionClaim) != null;

    /// <summary>Whether this is a server-made principal reading with the staff rights a cast started with
    /// (<see cref="ForCastCompletion"/>). The rights are scoped to the table the cast started at
    /// (<see cref="ServerStaffTableId"/>): a read checks the table against it.</summary>
    public static bool IsServerStaff(IPrincipal? principal) =>
        principal is ClaimsPrincipal { Identity.IsAuthenticated: true } p && p.FindFirst(ServerStaffClaim) != null;

    public static bool IsAdministrator(IPrincipal? principal) => principal?.IsInRole(Roles.Administrator) == true;

    /// <summary>Game masters and administrators: trusted with every character, NPC and template.</summary>
    public static bool IsStaff(IPrincipal? principal) =>
        principal != null && (principal.IsInRole(Roles.Administrator) || principal.IsInRole(Roles.GameMaster));
}
