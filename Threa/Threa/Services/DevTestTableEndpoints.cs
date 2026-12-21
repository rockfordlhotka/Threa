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
    /// True when the request may use the dev endpoints: from the loopback interface, or from no
    /// address at all. A real server always sets <see cref="HttpContext.Connection.RemoteIpAddress"/>,
    /// so the loopback defence holds for real requests; the null is the in-process test host
    /// (WebApplicationFactory), which sends no address and cannot reach anyone else's machine.
    /// </summary>
    public static bool AllowsSource(IPAddress? remoteIpAddress) =>
        remoteIpAddress is null || IPAddress.IsLoopback(remoteIpAddress);

    /// <summary>The optional body of <c>POST /dev/test-tables</c> (everything may be left out).</summary>
    private sealed record DevTestTableBody(int? PcCount, string? Theme, bool? WithScene);

    private static async Task<IResult> CreateAsync(
        HttpContext http, DevTestTableService devTables, CancellationToken cancellationToken)
    {
        if (!AllowsSource(http.Connection.RemoteIpAddress))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        DevTestTableOptions options = new();
        if (http.Request.ContentLength is > 0)
        {
            DevTestTableBody? body;
            try
            {
                body = await http.Request.ReadFromJsonAsync<DevTestTableBody>(
                    new JsonSerializerOptions(JsonSerializerDefaults.Web), cancellationToken);
            }
            catch (JsonException ex)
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
            gameMaster = new { id = result.GameMasterPlayerId, name = result.GameMasterPlayerName, password = result.GameMasterPassword },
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
