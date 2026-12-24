namespace Threa.NpcAgent;

/// <summary>The agent's settings: npcagent.json, then user secrets, environment variables and the command line.</summary>
public sealed class AgentSettings
{
    /// <summary>The model to start with: a name in <see cref="Models"/>.</summary>
    public string DefaultModel { get; set; } = "";

    public TableSettings Table { get; set; } = new();

    /// <summary>The models to choose from, by name.</summary>
    public Dictionary<string, ModelSettings> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>The table the agent plays at.</summary>
public sealed class TableSettings
{
    /// <summary>Threa's MCP endpoint, as the GM page's NPC Agent Access card shows it.</summary>
    public string Url { get; set; } = "";

    /// <summary>The table's agent key. A secret: never in npcagent.json.</summary>
    public string Key { get; set; } = "";
}

/// <summary>One model the agent can use.</summary>
public sealed class ModelSettings
{
    /// <summary><c>OpenAICompatible</c> (a local server, Azure Foundry) or <c>Anthropic</c>.</summary>
    public string Provider { get; set; } = "";

    /// <summary>The API's base URL, such as <c>https://server/v1</c>. Required for OpenAICompatible.</summary>
    public string Endpoint { get; set; } = "";

    public string ModelId { get; set; } = "";

    /// <summary>The provider's key. A secret: never in npcagent.json. A local server may need none.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>The most tokens one answer may take, thinking included; unset leaves it to the provider (Anthropic: 16000).</summary>
    public int? MaxOutputTokens { get; set; }

    /// <summary>How long one answer may take before it counts as failed.</summary>
    public int TimeoutSeconds { get; set; } = 180;
}

/// <summary>A setting is missing or wrong; the message says which and is safe to show.</summary>
public sealed class SettingsException(string message) : Exception(message);
