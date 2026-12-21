using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;

namespace Threa.Mcp;

/// <summary>
/// The <see cref="JsonSerializerOptions"/> every NPC agent tool is registered with (Program.cs's
/// <c>WithTools</c> calls), in one place rather than per result record: a copy of
/// <see cref="McpJsonUtilities.DefaultOptions"/> with <see cref="JsonIgnoreCondition.Never"/>, so a
/// null property is written as null instead of omitted.
/// </summary>
/// <remarks>
/// <para>
/// The SDK generates each tool's output schema from the result record's type: every constructor
/// parameter is a required property, and a nullable one's schema type allows null (the schemas the
/// SDK's options generate emit e.g. <c>"type": ["string", "null"]</c> for a <c>string?</c>, the same
/// for a nullable record, list or value type). The SDK's own default serializes with
/// <see cref="JsonIgnoreCondition.WhenWritingNull"/>, so a null property was left out of the
/// structured content and clients that validate it - Claude Code does - refused the result ("must
/// have required property 'wounds'"). Writing the nulls makes every tool's structured content match
/// its own output schema; the schemas need no per-tool edits.
/// </para>
/// <para>
/// The copy keeps everything else the default sets (the source-generated and MEAI type-info
/// resolvers, the string enum converter, the web naming policy), so enums still serialize as their
/// names and nothing else about the wire format changes; the input schemas are generated the same
/// way as before (the ignore condition only affects writing).
/// </para>
/// </remarks>
public static class NpcAgentToolJson
{
    /// <summary>The options the agent tools serialize their results with (and read their arguments with).</summary>
    public static JsonSerializerOptions SerializerOptions { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        options.MakeReadOnly();
        return options;
    }
}
