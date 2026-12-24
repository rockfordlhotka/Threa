using System.Security.Claims;
using System.Text.Encodings.Web;
using GameMechanics.Agents;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Threa.Mcp;

/// <summary>
/// Authenticates an AI agent by its table agent key (<c>Authorization: Bearer threa_...</c>).
/// The principal carries the table the key belongs to; every MCP tool is scoped to that table.
/// </summary>
public sealed class AgentKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    TableAgentKeyService keys,
    NpcAgentDesk desk)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AgentKey";

    /// <summary>Policy that the MCP endpoint requires.</summary>
    public const string PolicyName = "NpcAgent";

    /// <summary>Claim holding the table id the key belongs to.</summary>
    public const string TableIdClaim = GameMechanics.Security.ThreaPrincipal.AgentTableIdClaim;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var tableId = await keys.ValidateAsync(header["Bearer ".Length..].Trim());
        if (tableId is null)
            return AuthenticateResult.Fail("Unknown, revoked or replaced agent key.");
        desk.Note(tableId.Value);

        var identity = new ClaimsIdentity(
            [new Claim(TableIdClaim, tableId.Value.ToString()), new Claim(ClaimTypes.Name, "npc-agent")],
            SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer realm=\"threa\"";
        return Task.CompletedTask;
    }
}

public static class AgentKeyAuthenticationExtensions
{
    /// <summary>
    /// The table the authenticated agent's key belongs to.
    /// </summary>
    public static Guid GetAgentTableId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(AgentKeyAuthenticationHandler.TableIdClaim)?.Value, out var id)
            ? id
            : throw new InvalidOperationException("The request isn't authenticated with a table agent key.");
}
