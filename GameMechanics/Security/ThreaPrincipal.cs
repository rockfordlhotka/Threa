using System;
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

    public static bool IsAdministrator(IPrincipal? principal) => principal?.IsInRole(Roles.Administrator) == true;

    /// <summary>Game masters and administrators: trusted with every character, NPC and template.</summary>
    public static bool IsStaff(IPrincipal? principal) =>
        principal != null && (principal.IsInRole(Roles.Administrator) || principal.IsInRole(Roles.GameMaster));
}
