using System.Net;
using System.Text.Json;
using GameMechanics;
using GameMechanics.Agents;

namespace Threa.Services;

/// <summary>
/// <c>POST /dev/test-tables</c> and <c>DELETE /dev/test-tables/{tableId}</c>: the disposable dev
/// test tables (<see cref="DevTestTableService"/>) for pointing a real agent at a local server
/// (design/NPC_AGENT_MCP.md "Trying a real agent locally"). Program.cs maps them only in
/// Development, and they refuse anything that isn't from the loopback interface as defence in
/// depth; there is no authentication beyond that (the endpoints only exist in Development).
/// </summary>
public static class DevTestTableEndpoints
{
    /// <summary>The route; the delete takes the table's id.</summary>
    public const string Route = "/dev/test-tables";

    public static void MapDevTestTables(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route);
        group.MapPost("", CreateAsync);
        group.MapDelete("/{tableId:guid}", DeleteAsync);
    }

    /// <summary>
    /// True when the request may use the dev endpoints: strictly from the loopback interface. A
    /// request with no address at all is refused - a Unix-socket or named-pipe listener reports no
    /// <see cref="HttpContext.Connection.RemoteIpAddress"/>, and so is no loopback request. The
    /// in-process test host (WebApplicationFactory) sends no address either; its test middleware
    /// gives every request the loopback address (GameMechanics.Test's LoopbackConnectionStartupFilter),
    /// so production code carries no test exception.
    /// </summary>
    public static bool AllowsSource(IPAddress? remoteIpAddress) =>
        remoteIpAddress is not null && IPAddress.IsLoopback(remoteIpAddress);

    /// <summary>The optional body of <c>POST /dev/test-tables</c> (everything may be left out).</summary>
    private sealed record DevTestTableBody(int? PcCount, string? Theme, bool? WithScene);

    private static async Task<IResult> CreateAsync(
        HttpContext http, DevTestTableService devTables, CancellationToken cancellationToken)
    {
        if (!AllowsSource(http.Connection.RemoteIpAddress))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        DevTestTableOptions options = new();
        // A body is present when it carries a length or arrives chunked (a Transfer-Encoding:
        // chunked request has no Content-Length); a request that sends nothing leaves every
        // option at its default
        var chunked = http.Request.Headers.TransferEncoding
            .Any(value => value?.Contains("chunked", StringComparison.OrdinalIgnoreCase) == true);
        if (http.Request.ContentLength > 0 || chunked)
        {
            // Anything else than JSON is refused with 415 (curl -d sends the form content type);
            // a body that is not JSON reads as 400 - never a 500
            if (!http.Request.HasJsonContentType())
            {
                return Results.Text(
                    "The body must be JSON: send it with -H 'Content-Type: application/json'.",
                    "text/plain", statusCode: StatusCodes.Status415UnsupportedMediaType);
            }

            DevTestTableBody? body;
            try
            {
                body = await http.Request.ReadFromJsonAsync<DevTestTableBody>(
                    new JsonSerializerOptions(JsonSerializerDefaults.Web), cancellationToken);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return Results.BadRequest($"The body must be a JSON object (pcCount, theme, withScene): {ex.Message}");
            }
            options = new DevTestTableOptions
            {
                PcCount = body?.PcCount ?? 3,
                Theme = body?.Theme ?? GameSettings.Default,
                WithScene = body?.WithScene ?? true,
            };
        }

        DevTestTableResult result;
        try
        {
            result = await devTables.CreateAsync(options, cancellationToken);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return Results.BadRequest(ex.Message);
        }

        // Everything an agent (or a human signing in as the GM) needs, plus the URL to point it at
        var mcpUrl = $"{http.Request.Scheme}://{http.Request.Host}/mcp";
        return Results.Ok(new
        {
            tableId = result.TableId,
            tableName = result.TableName,
            // the login form takes the email: the sign-in address is the dev GM's (devgm-xxxx@dev.local)
            gameMaster = new { id = result.GameMasterPlayerId, name = result.GameMasterPlayerName, email = result.GameMasterEmail, password = result.GameMasterPassword },
            playerCharacters = result.PlayerCharacters,
            agentKey = result.AgentKey,
            sceneId = result.SceneId,
            mcpUrl,
        });
    }

    private static async Task<IResult> DeleteAsync(
        Guid tableId, HttpContext http, DevTestTableService devTables, CancellationToken cancellationToken)
    {
        if (!AllowsSource(http.Connection.RemoteIpAddress))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var removal = await devTables.RemoveAsync(tableId, cancellationToken);
        return removal.Status switch
        {
            DevTestTableRemovalStatus.Removed => Results.NoContent(),
            DevTestTableRemovalStatus.TableNotFound => Results.NotFound(removal.Message),
            _ => Results.BadRequest(removal.Message),
        };
    }
}
