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
    /// Claim of a server-made principal that reads with the staff rights a cast started with
    /// (<see cref="ForCharacterWithStaff"/>): the time system completes a full-round cast as the server, and
    /// the cast's completion re-plans an area, a chain or a place's aim with the rights the cast itself
    /// started with (design/POWERS.md "Built (stage 10c)").
    /// </summary>
    public const string ServerStaffClaim = "threa:server_staff";

    /// <summary>
    /// A principal that may read and change character <paramref name="characterId"/> only (as
    /// <see cref="ForCharacter"/>) and reads the map with the staff rights a cast started with: the cast
    /// started with the table's GM's or an administrator's rights, or with its NPC agent's (the agent acts
    /// for the GM), so a hidden NPC the cast reaches stays a target it reaches at completion, as it was when
    /// the cast started (design/POWERS.md "Built (stage 10c)"). Only GameMechanics makes one, for a cast's
    /// completion's map reads.
    /// </summary>
    internal static ClaimsPrincipal ForCharacterWithStaff(int characterId) =>
        new(new ClaimsIdentity(
        [
            new Claim(CharacterClaim, characterId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(ServerStaffClaim, "1")
        ], "threa:server"));

    /// <summary>Whether this is a server-made principal reading with the staff rights a cast started with
    /// (<see cref="ForCharacterWithStaff"/>).</summary>
    public static bool IsServerStaff(IPrincipal? principal) =>
        principal is ClaimsPrincipal { Identity.IsAuthenticated: true } p && p.FindFirst(ServerStaffClaim) != null;

    public static bool IsAdministrator(IPrincipal? principal) => principal?.IsInRole(Roles.Administrator) == true;

    /// <summary>Game masters and administrators: trusted with every character, NPC and template.</summary>
    public static bool IsStaff(IPrincipal? principal) =>
        principal != null && (principal.IsInRole(Roles.Administrator) || principal.IsInRole(Roles.GameMaster));
}
