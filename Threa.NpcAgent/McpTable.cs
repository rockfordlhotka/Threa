using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Threa.NpcAgent;

/// <summary>The table over Threa's <c>/mcp</c> endpoint, with the table's agent key.</summary>
public sealed class McpTable : ITable, IAsyncDisposable
{
    private readonly Uri _endpoint;
    private readonly string _key;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _connecting = new(1, 1);
    private McpClient? _client;

    /// <param name="http">Its timeout is the caller's: a call may wait an hour for the GM.</param>
    public McpTable(Uri endpoint, string key, HttpClient http)
    {
        _endpoint = endpoint;
        _key = key;
        _http = http;
    }

    public async Task<IReadOnlyList<TableTool>> GetToolsAsync(CancellationToken cancellationToken)
    {
        var tools = await TalkAsync(client => client.ListToolsAsync(cancellationToken: cancellationToken), cancellationToken);
        return [.. tools.Select(t => new TableTool(t, t.ProtocolTool.Annotations?.ReadOnlyHint == true))];
    }

    public async Task<ToolResult> CallAsync(string tool, IDictionary<string, object?>? arguments, CancellationToken cancellationToken)
    {
        try
        {
            var result = await TalkAsync(client => client.CallToolAsync(tool, arguments?.AsReadOnly(),
                // Asking for progress makes the server send some while the call waits, so nothing
                // between here and there takes a long wait for a dead connection
                new Progress<ProgressNotificationValue>(), cancellationToken: cancellationToken), cancellationToken);
            var text = result.StructuredContent is { } structured
                ? Compact(structured.GetRawText())
                : string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));
            return new ToolResult(result.IsError == true, text);
        }
        catch (McpException ex)
        {
            return new ToolResult(true, ex.Message);
        }
    }

    /// <summary>The JSON without its nulls: the server spells them all out, and the model pays for each.</summary>
    public static string Compact(string json)
    {
        var node = JsonNode.Parse(json);
        RemoveNulls(node);
        return node?.ToJsonString(CompactJson) ?? "null";
    }

    private static readonly System.Text.Json.JsonSerializerOptions CompactJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static void RemoveNulls(JsonNode? node)
    {
        if (node is JsonObject o)
        {
            foreach (var name in o.Where(p => p.Value is null).Select(p => p.Key).ToList())
                o.Remove(name);
            foreach (var property in o)
                RemoveNulls(property.Value);
        }
        else if (node is JsonArray a)
        {
            foreach (var item in a)
                RemoveNulls(item);
        }
    }

    private async Task<T> TalkAsync<T>(Func<McpClient, ValueTask<T>> talk, CancellationToken cancellationToken)
    {
        try
        {
            return await talk(await ConnectAsync(cancellationToken));
        }
        catch (Exception ex) when (IsKeyRefused(ex))
        {
            throw new TableKeyException();
        }
        catch (Exception ex) when (ex is not McpException && !cancellationToken.IsCancellationRequested)
        {
            throw new TableUnavailableException($"Threa can't be reached at {_endpoint}: {ex.Message}", ex);
        }
    }

    private async Task<McpClient> ConnectAsync(CancellationToken cancellationToken)
    {
        // The endpoint is stateless: one client serves for good, through a restart of the server too
        if (_client is { } connected)
            return connected;
        await _connecting.WaitAsync(cancellationToken);
        try
        {
            return _client ??= await McpClient.CreateAsync(
                new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = _endpoint,
                    TransportMode = HttpTransportMode.StreamableHttp,
                    Name = "threa",
                    AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {_key}" },
                }, _http, NullLoggerFactory.Instance, ownsHttpClient: false),
                new McpClientOptions { ClientInfo = new Implementation { Name = "threa-npc-agent", Version = "1.0" } },
                NullLoggerFactory.Instance, cancellationToken);
        }
        finally
        {
            _connecting.Release();
        }
    }

    private static bool IsKeyRefused(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden })
                return true;
        }
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is { } client)
            await client.DisposeAsync();
        _connecting.Dispose();
    }
}
