using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameMechanics.Combat;

/// <summary>
/// Tracks the current ammunition state of a weapon instance.
/// Stored in CharacterItem.CustomProperties.
/// </summary>
public class WeaponAmmoState
{
    /// <summary>Number of rounds currently loaded in the weapon.</summary>
    [JsonPropertyName("loadedAmmo")]
    public int LoadedAmmo { get; set; }

    /// <summary>Type of ammo currently loaded (e.g., "Standard", "AP", "Incendiary").</summary>
    [JsonPropertyName("loadedAmmoType")]
    public string? LoadedAmmoType { get; set; }

    /// <summary>Whether there is a round in the chamber (for weapons with +1 chamber capacity).</summary>
    [JsonPropertyName("chamberLoaded")]
    public bool ChamberLoaded { get; set; }

    /// <summary>ID of the currently loaded magazine (if applicable).</summary>
    [JsonPropertyName("loadedMagazineId")]
    public Guid? LoadedMagazineId { get; set; }

    /// <summary>
    /// Whether the loaded rounds were moved out of the loaded magazine, as every reload does: the
    /// magazine's own count is what stayed in it, so a shot takes nothing more from it and unloading puts
    /// the rounds back. False for a weapon loaded before this was recorded, whose magazine's count may
    /// still include the loaded rounds (<see cref="LoadedMagazine.SettleAsync"/>).
    /// </summary>
    [JsonPropertyName("magazineRoundsMoved")]
    public bool MagazineRoundsMoved { get; set; }

    /// <summary>
    /// Which kind of round is loaded, in runs bottom to top; the last run is on top and
    /// is fired and unloaded first. A template id of 0 is an unknown kind.
    /// </summary>
    [JsonPropertyName("rounds")]
    public List<LoadedRun>? Rounds { get; set; }

    /// <summary>The loaded rounds normalized against the stored count.</summary>
    [JsonIgnore]
    public IReadOnlyList<LoadedRun> CurrentRounds => LoadedRounds.Normalize(Rounds, LoadedAmmo);

    /// <summary>The template id of the round on top; 0 when the weapon is empty or the kind is unknown.</summary>
    [JsonIgnore]
    public int NextTemplateId => CurrentRounds.Count > 0 ? CurrentRounds[CurrentRounds.Count - 1].TemplateId : 0;

    /// <summary>
    /// Gets the total available rounds (loaded + chamber if applicable).
    /// </summary>
    public int TotalAvailable => LoadedAmmo + (ChamberLoaded ? 1 : 0);

    /// <summary>
    /// Consumes ammo from the weapon.
    /// </summary>
    /// <param name="count">Number of rounds to consume.</param>
    /// <returns>True if enough ammo was available, false otherwise.</returns>
    public bool ConsumeAmmo(int count)
    {
        if (TotalAvailable < count)
            return false;

        // Consume from chamber first, then magazine
        int remaining = count;
        if (ChamberLoaded && remaining > 0)
        {
            ChamberLoaded = false;
            remaining--;
        }

        LoadedAmmo -= remaining;
        return true;
    }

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
    /// Loads ammo into the weapon.
    /// </summary>
    /// <param name="count">Number of rounds to load.</param>
    /// <param name="capacity">Maximum capacity of the weapon.</param>
    /// <param name="chamberCapacity">Chamber capacity (0 or 1 typically).</param>
    /// <param name="ammoType">Type of ammo being loaded.</param>
    /// <returns>Number of rounds actually loaded.</returns>
    public int LoadAmmo(int count, int capacity, int chamberCapacity, string? ammoType)
    {
        int loaded = 0;

        // Load chamber first if empty and has capacity
        if (!ChamberLoaded && chamberCapacity > 0 && count > 0)
        {
            ChamberLoaded = true;
            loaded++;
            count--;
        }

        // Load remaining into magazine
        int spaceInMagazine = capacity - LoadedAmmo;
        int toLoad = Math.Min(count, spaceInMagazine);
        LoadedAmmo += toLoad;
        loaded += toLoad;

        if (loaded > 0 && ammoType != null)
            LoadedAmmoType = ammoType;

        return loaded;
    }

    /// <summary>
    /// Checks if the weapon is empty.
    /// </summary>
    public bool IsEmpty => LoadedAmmo == 0 && !ChamberLoaded;

    /// <summary>
    /// Deserializes from JSON string.
    /// </summary>
    public static WeaponAmmoState FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new WeaponAmmoState();

        try
        {
            return JsonSerializer.Deserialize<WeaponAmmoState>(json) ?? new WeaponAmmoState();
        }
        catch
        {
            return new WeaponAmmoState();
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
    /// Merges this ammo state into existing CustomProperties JSON.
    /// </summary>
    public static string MergeIntoCustomProperties(string? existingJson, WeaponAmmoState state)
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
        existing["chamberLoaded"] = state.ChamberLoaded;
        if (state.LoadedAmmoType != null)
            existing["loadedAmmoType"] = state.LoadedAmmoType;
        if (state.LoadedMagazineId.HasValue)
            existing["loadedMagazineId"] = state.LoadedMagazineId.Value.ToString();
        else
            existing.Remove("loadedMagazineId");
        if (state.LoadedMagazineId.HasValue && state.MagazineRoundsMoved)
            existing["magazineRoundsMoved"] = true;
        else
            existing.Remove("magazineRoundsMoved");

        var rounds = LoadedRounds.Normalize(state.Rounds, state.LoadedAmmo);
        if (rounds.Count > 0 && rounds.Any(r => r.TemplateId != 0))
            existing["rounds"] = rounds;
        else
            existing.Remove("rounds");

        return JsonSerializer.Serialize(existing);
    }
}
