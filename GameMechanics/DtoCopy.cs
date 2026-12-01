using System.Text.Json;

namespace GameMechanics;

/// <summary>
/// Deep copies of DAL DTOs. The SQLite DAL stores DTOs as JSON, so a JSON round trip
/// copies exactly what would be persisted. Unlike a hand-written property list, it
/// keeps working when properties are added to the DTO.
/// </summary>
internal static class DtoCopy
{
    public static T Clone<T>(T source) where T : class
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(source))!;
}
