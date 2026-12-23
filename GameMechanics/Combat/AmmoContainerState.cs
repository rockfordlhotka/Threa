using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameMechanics.Combat;

/// <summary>
/// Tracks the ammunition state of a magazine or ammo container.
/// Stored in CharacterItem.CustomProperties for magazine instances.
/// </summary>
public class AmmoContainerState
{
    /// <summary>Number of rounds currently in the container.</summary>
    [JsonPropertyName("loadedAmmo")]
    public int LoadedAmmo { get; set; }

    /// <summary>Maximum capacity of the container.</summary>
    [JsonPropertyName("maxCapacity")]
    public int MaxCapacity { get; set; }

    /// <summary>Type of ammo in this container (e.g., "9mm", "Arrow").</summary>
    [JsonPropertyName("ammoType")]
    public string? AmmoType { get; set; }

    /// <summary>
    /// Which kind of round is in the container, in runs bottom to top; the last run is on
    /// top and is unloaded first. A template id of 0 is an unknown kind.
    /// </summary>
    [JsonPropertyName("rounds")]
    public List<LoadedRun>? Rounds { get; set; }

    /// <summary>The loaded rounds normalized against the stored count.</summary>
    [JsonIgnore]
    public IReadOnlyList<LoadedRun> CurrentRounds => LoadedRounds.Normalize(Rounds, LoadedAmmo);

    /// <summary>The template id of the round on top; 0 when the container is empty or the kind is unknown.</summary>
    [JsonIgnore]
    public int NextTemplateId => CurrentRounds.Count > 0 ? CurrentRounds[CurrentRounds.Count - 1].TemplateId : 0;

    /// <summary>
    /// Whether the container is full.
    /// </summary>
    public bool IsFull => LoadedAmmo >= MaxCapacity;

    /// <summary>
    /// Whether the container is empty.
    /// </summary>
    public bool IsEmpty => LoadedAmmo <= 0;

    /// <summary>
    /// Space available in the container.
    /// </summary>
    public int SpaceAvailable => MaxCapacity - LoadedAmmo;

    /// <summary>
    /// Puts <paramref name="added"/> on top of the loaded rounds and raises the count by
    /// the added total.
    /// </summary>
    public void AddRounds(IEnumerable<LoadedRun> added)
    {
        var addedList = new List<LoadedRun>();
        foreach (var run in added ?? Enumerable.Empty<LoadedRun>())
        {
            if (run.Count > 0)
                addedList.Add(run);
        }

        Rounds = LoadedRounds.Add(CurrentRounds, addedList);
        LoadedAmmo += addedList.Sum(r => r.Count);
    }

    /// <summary>
    /// Puts one run of <paramref name="count"/> rounds of template <paramref name="templateId"/>
    /// on top and raises the count by it.
    /// </summary>
    public void AddRounds(int templateId, int count) => AddRounds(new[] { new LoadedRun(templateId, count) });

    /// <summary>
    /// Takes up to <paramref name="count"/> rounds off the top, lowers the count by them and
    /// returns them bottom to top.
    /// </summary>
    public List<LoadedRun> TakeRounds(int count)
    {
        if (count <= 0)
            return new List<LoadedRun>();

        int toTake = Math.Min(count, LoadedAmmo);
        if (toTake <= 0)
            return new List<LoadedRun>();

        var current = LoadedRounds.Normalize(Rounds, LoadedAmmo);
        var taken = LoadedRounds.Top(current, toTake);
        LoadedAmmo -= toTake;
        Rounds = LoadedAmmo > 0 ? LoadedRounds.Normalize(current, LoadedAmmo) : null;
        return taken;
    }

    /// <summary>
    /// Sets the container's count to <paramref name="count"/> (the GM's setting): added rounds
    /// are the kind now on top, an unknown kind when the container is empty.
    /// </summary>
    public void SetCount(int count)
    {
        int target = Math.Max(0, count);
        int difference = target - LoadedAmmo;
        if (difference > 0)
            AddRounds(NextTemplateId, difference);
        else if (difference < 0)
            TakeRounds(-difference);
    }

    /// <summary>
    /// Removes ammo from the container.
    /// </summary>
    /// <param name="count">Number of rounds to remove.</param>
    /// <returns>Actual number of rounds removed.</returns>
    public int RemoveAmmo(int count)
    {
        int toRemove = Math.Min(count, LoadedAmmo);
        LoadedAmmo -= toRemove;
        return toRemove;
    }

    /// <summary>
    /// Adds ammo to the container.
    /// </summary>
    /// <param name="count">Number of rounds to add.</param>
    /// <returns>Actual number of rounds added.</returns>
    public int AddAmmo(int count)
    {
        int toAdd = Math.Min(count, SpaceAvailable);
        LoadedAmmo += toAdd;
        return toAdd;
    }

    /// <summary>
    /// Deserializes from JSON string.
    /// </summary>
    public static AmmoContainerState FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new AmmoContainerState();

        try
        {
            return JsonSerializer.Deserialize<AmmoContainerState>(json) ?? new AmmoContainerState();
        }
        catch
        {
            return new AmmoContainerState();
        }
    }

    /// <summary>
    /// Serializes to JSON string, writing the normalized rounds; the key is left out when
    /// every run is unknown or there are none.
    /// </summary>
    public string ToJson()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        var node = JsonSerializer.SerializeToNode(this, options)?.AsObject();
        if (node != null)
        {
            var normalized = LoadedRounds.Normalize(Rounds, LoadedAmmo);
            if (normalized.Count > 0 && normalized.Any(r => r.TemplateId != 0))
                node["rounds"] = JsonSerializer.SerializeToNode(normalized, options);
            else
                node.Remove("rounds");
        }

        return node?.ToJsonString() ?? JsonSerializer.Serialize(this, options);
    }

    /// <summary>
    /// Merges this state into existing CustomProperties JSON.
    /// </summary>
    public static string MergeIntoCustomProperties(string? existingJson, AmmoContainerState state)
    {
        Dictionary<string, object>? existing = null;
        if (!string.IsNullOrWhiteSpace(existingJson))
        {
            try
            {
                existing = JsonSerializer.Deserialize<Dictionary<string, object>>(existingJson);
            }
            catch { }
        }

        existing ??= new Dictionary<string, object>();

        existing["loadedAmmo"] = state.LoadedAmmo;
        existing["maxCapacity"] = state.MaxCapacity;
        if (state.AmmoType != null)
            existing["ammoType"] = state.AmmoType;

        var rounds = LoadedRounds.Normalize(state.Rounds, state.LoadedAmmo);
        if (rounds.Count > 0 && rounds.Any(r => r.TemplateId != 0))
            existing["rounds"] = rounds;
        else
            existing.Remove("rounds");

        return JsonSerializer.Serialize(existing);
    }
}
