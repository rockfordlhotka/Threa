using System.Text.Json;
using System.Text.Json.Serialization;

namespace Threa.NpcAgent;

/// <summary>What <c>wait_for_npc_turn</c> returned: the parts the agent itself reads.</summary>
public sealed record TurnResult(string Status, string? Cursor, IReadOnlyList<TurnNeed>? Needs)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static TurnResult Parse(string json) =>
        JsonSerializer.Deserialize<TurnResult>(json, Web) ?? throw new JsonException("wait_for_npc_turn returned nothing.");
}

/// <summary>Something open at the table (the server's AgentTurnNeed). <see cref="Exchange"/> stays as the server sent it.</summary>
public sealed record TurnNeed(
    string Kind,
    string Message,
    IReadOnlyList<int>? NpcIds = null,
    string? Phase = null,
    string? InteractionId = null,
    bool IsNew = false,
    string? CallId = null,
    string? OfferId = null,
    JsonElement? Exchange = null,
    string? InstructionId = null)
{
    /// <summary>What the GM told the agent on the table page.</summary>
    public const string Instruction = "Instruction";

    /// <summary>The plans of its NPCs have been followed; what is left is the model's to decide.</summary>
    [JsonIgnore]
    public bool IsPlanAsked { get; init; }

    /// <summary>The model has read it, with an instruction that came first: what is left is for its NPCs' plans.</summary>
    [JsonIgnore]
    public bool IsForPlansOnly { get; init; }
}
