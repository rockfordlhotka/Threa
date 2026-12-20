using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Csla;
using GameMechanics.Powers;
using Threa.Dal.Dto;

namespace GameMechanics
{
  // design/POWERS.md "Built (stage 2d)": outside sources as they stand for this character. How each stands at its table
  // (a limit, cut off) is loaded with the character from the table and never saved with it; the character's own cut-offs
  // (a priest out of favor, the GM's CharacterSourceCutOffSetter) are saved with it.
  public partial class CharacterEdit
  {
    // Carried as JSON so they survive CSLA's clone (managed string properties), as the pools are
    public static readonly PropertyInfo<string> SourceOutagesJsonProperty = RegisterProperty<string>(nameof(SourceOutagesJson));
    private string SourceOutagesJson
    {
      get => GetProperty(SourceOutagesJsonProperty) is { Length: > 0 } json ? json : "{}";
      set => SetProperty(SourceOutagesJsonProperty, value);
    }

    public static readonly PropertyInfo<string> TableSourcesJsonProperty = RegisterProperty<string>(nameof(TableSourcesJson));
    private string TableSourcesJson => ReadProperty(TableSourcesJsonProperty) is { Length: > 0 } json ? json : "{}";

    // The library's source names by id (the third review's finding 6): loaded with the character, as the table's
    // states are, so the screens that read suppression without a DAL say the source by its name, not its id.
    // Carried as JSON so they survive the clone on save, like the states are; never saved with the character.
    // A bare read (no defaulting here) so the property stays a simple managed-property read (CSLA0007); the
    // empty default is SourceName's to apply.
    public static readonly PropertyInfo<string> SourceNamesJsonProperty = RegisterProperty<string>(nameof(SourceNamesJson));
    private string? SourceNamesJson => ReadProperty(SourceNamesJsonProperty);

    private Dictionary<string, List<SourceOutage>> StoredSourceOutages() =>
      JsonSerializer.Deserialize<Dictionary<string, List<SourceOutage>>>(SourceOutagesJson) ?? [];

    private void LoadSources(Character dto, GameTable? table)
    {
      LoadProperty(SourceOutagesJsonProperty, JsonSerializer.Serialize(dto.SourceOutages ?? []));
      // The table's states are on the table's clock, which the character's can lag (it's synced as time passes): they
      // are carried on the character's clock, every time moved by the difference when loaded, so the same moment at the
      // table is compared with the same moment for the character (its cut-offs, its items' recharge)
      var shift = table == null ? 0 : dto.CurrentGameTimeSeconds - CharacterChronicle.TableTime(table);
      var states = (table?.Sources ?? []).ToDictionary(e => e.Key, e => PowerSources.Shifted(e.Value, shift));
      LoadProperty(TableSourcesJsonProperty, JsonSerializer.Serialize(states));
      LoadProperty(TableClockOffsetProperty, shift);
    }

    public static readonly PropertyInfo<long> TableClockOffsetProperty = RegisterProperty<long>(nameof(TableClockOffset));
    /// <summary>
    /// How far the character's clock is ahead of its table's (negative: behind), as the table's states it carries are
    /// shifted (<see cref="TableSource"/>): the table's time at the character's moment is
    /// <c>CurrentGameTimeSeconds - TableClockOffset</c>. Set when loaded; <see cref="AlignTableSources"/> moves it when the
    /// clock is brought up to the table's. Not saved.
    /// </summary>
    public long TableClockOffset => ReadProperty(TableClockOffsetProperty);

    /// <summary>
    /// How outside source <paramref name="sourceId"/> stands at the character's table as it was when the character was
    /// loaded (null: unlimited and connected, or not at a table), on the character's clock.
    /// </summary>
    public PowerSourceState? TableSource(string sourceId) =>
      (JsonSerializer.Deserialize<Dictionary<string, PowerSourceState>>(TableSourcesJson) ?? []).GetValueOrDefault(sourceId);

    /// <summary>
    /// The character's clock was brought up to its table's after it was loaded (the time system's sync, an activation's
    /// catch-up): its clock is now <paramref name="offset"/> ahead of the table's (0: the same), and the table's states it
    /// carries are moved to match, so the same moment at the table is read for the character (its cut-offs, an item's
    /// recharge read after it is settled against the table, design/POWERS.md "Built (stage 2d)").
    /// </summary>
    public void AlignTableSources(long offset)
    {
      var seconds = offset - TableClockOffset;
      if (seconds == 0)
        return;
      var states = (JsonSerializer.Deserialize<Dictionary<string, PowerSourceState>>(TableSourcesJson) ?? [])
        .ToDictionary(e => e.Key, e => PowerSources.Shifted(e.Value, seconds));
      LoadProperty(TableSourcesJsonProperty, JsonSerializer.Serialize(states));
      LoadProperty(TableClockOffsetProperty, offset);
      // Correctness over speed: what reads the cut-offs reads them again
      Effects?.InvalidateSuppression();
    }

    /// <summary>
    /// The outside source <paramref name="sourceId"/>'s display name as the library held it when the character was
    /// loaded (null: the character carries no name for it - created in memory, or the source added since - and a
    /// caller with a DAL at hand loads one and passes it, the third review's finding 6). What
    /// <see cref="Powers.PowerSuppression"/> says the source by when it refuses or explains a suppression.
    /// </summary>
    public string? SourceName(string sourceId)
    {
      var json = SourceNamesJson;
      if (string.IsNullOrEmpty(json))
          json = "{}";
      return (JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []).GetValueOrDefault(sourceId);
    }

    /// <summary>When the GM cut this character off from source <paramref name="sourceId"/> (on the character's clock).</summary>
    public IReadOnlyList<SourceOutage> SourceCutOffs(string sourceId) =>
      StoredSourceOutages().GetValueOrDefault(sourceId) ?? [];

    /// <summary>Every outage that keeps source <paramref name="sourceId"/> from this character: its table's and its own.</summary>
    public IReadOnlyList<SourceOutage> SourceOutagesFor(string sourceId) =>
      [.. TableSource(sourceId)?.Outages ?? [], .. SourceCutOffs(sourceId)];

    /// <summary>Whether source <paramref name="sourceId"/> is cut off for this character now (at its table or for it alone).</summary>
    public bool IsCutOffFrom(string sourceId) =>
      PowerSources.CutOffAt(TableSource(sourceId)?.Outages, SourceCutOffs(sourceId), CurrentGameTimeSeconds) != null;

    /// <summary>
    /// Why the character can't draw <paramref name="amount"/> from source <paramref name="sourceId"/> now, or null
    /// (activation, stage 3, spends it through the table: a limited source's amount is the table's).
    /// </summary>
    public string? SourceSpendRefusal(string sourceId, string sourceName, int amount) =>
      PowerSources.SpendRefusal(sourceName, TableSource(sourceId), SourceCutOffs(sourceId), amount, CurrentGameTimeSeconds);

    /// <summary>Cuts the character off from source <paramref name="sourceId"/> now, until <paramref name="until"/> (game seconds; null: until restored).</summary>
    public void CutOffFromSource(string sourceId, long? until)
    {
      if (PowerSources.IdRefusal(sourceId) is { } refusal)
        throw new ArgumentException(refusal, nameof(sourceId));
      var all = StoredSourceOutages();
      all[sourceId] = PowerSources.CutOff(all.GetValueOrDefault(sourceId), CurrentGameTimeSeconds, until);
      SourceOutagesJson = JsonSerializer.Serialize(all);
      // Correctness over speed: the property change drops the effects' cached suppression set too
      Effects?.InvalidateSuppression();
    }

    /// <summary>Ends the character's own cut-off from source <paramref name="sourceId"/> now (the table's stays).</summary>
    public void RestoreSource(string sourceId)
    {
      var all = StoredSourceOutages();
      if (!all.TryGetValue(sourceId, out var outages))
        return;
      var restored = PowerSources.Restore(outages, CurrentGameTimeSeconds);
      if (restored.Count == 0)
        all.Remove(sourceId);
      else
        all[sourceId] = restored;
      SourceOutagesJson = JsonSerializer.Serialize(all);
      // Correctness over speed: the property change drops the effects' cached suppression set too
      Effects?.InvalidateSuppression();
    }
  }
}
