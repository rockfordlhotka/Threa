using Microsoft.Extensions.AI;

namespace Threa.NpcAgent;

/// <summary>What a tool returned: compact JSON, or the reason it refused.</summary>
public sealed record ToolResult(bool IsError, string Text);

/// <summary>A tool the model may call. A read-only one never waits for the GM.</summary>
public sealed record TableTool(AITool Definition, bool IsReadOnly);

/// <summary>The game table, through its MCP tools.</summary>
public interface ITable
{
    Task<IReadOnlyList<TableTool>> GetToolsAsync(CancellationToken cancellationToken);

    /// <summary>Calls a tool; one that proposes an action returns once the GM has decided.</summary>
    /// <exception cref="TableUnavailableException">The server can't be reached.</exception>
    /// <exception cref="TableKeyException">The table's key isn't accepted.</exception>
    Task<ToolResult> CallAsync(string tool, IDictionary<string, object?>? arguments, CancellationToken cancellationToken);
}

/// <summary>The table's server can't be reached now.</summary>
public sealed class TableUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The table's key is wrong, was replaced or revoked, or the table has ended.</summary>
public sealed class TableKeyException() : Exception(
    "Threa doesn't accept the table's agent key. It is wrong, was replaced or revoked, or the table has ended.");
