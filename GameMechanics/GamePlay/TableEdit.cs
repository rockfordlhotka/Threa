using Csla;
using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.GamePlay;

/// <summary>
/// Editable business object for managing game tables.
/// </summary>
[Serializable]
public class TableEdit : BusinessBase<TableEdit>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TableEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.CreateObject));
        Csla.Rules.BusinessRules.AddRule(typeof(TableEdit), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.GetObject, GameMechanics.Security.TableAccess.Read));
        Csla.Rules.BusinessRules.AddRule(typeof(TableEdit), new GameMechanics.Security.TableEditRule(Csla.Rules.AuthorizationActions.EditObject));
        Csla.Rules.BusinessRules.AddRule(typeof(TableEdit), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.DeleteObject, GameMechanics.Security.TableAccess.GameMaster));
    }

    public static readonly PropertyInfo<Guid> IdProperty = RegisterProperty<Guid>(nameof(Id));
    public Guid Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<int> VersionProperty = RegisterProperty<int>(nameof(Version));
    /// <summary>
    /// The stored version this object was loaded from. Saving fails with a concurrency error
    /// (<see cref="Threa.Dal.ConcurrencyException"/>) if the stored table changed since.
    /// </summary>
    public int Version
    {
        get => GetProperty(VersionProperty);
        private set => LoadProperty(VersionProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    [Required]
    [Display(Name = "Table Name")]
    public string Name
    {
        get => GetProperty(NameProperty);
        set => SetProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<int> GameMasterIdProperty = RegisterProperty<int>(nameof(GameMasterId));
    public int GameMasterId
    {
        get => GetProperty(GameMasterIdProperty);
        private set => LoadProperty(GameMasterIdProperty, value);
    }

    public static readonly PropertyInfo<int?> CampaignIdProperty = RegisterProperty<int?>(nameof(CampaignId));
    public int? CampaignId
    {
        get => GetProperty(CampaignIdProperty);
        set => SetProperty(CampaignIdProperty, value);
    }

    public static readonly PropertyInfo<DateTime> CreatedAtProperty = RegisterProperty<DateTime>(nameof(CreatedAt));
    public DateTime CreatedAt
    {
        get => GetProperty(CreatedAtProperty);
        private set => LoadProperty(CreatedAtProperty, value);
    }

    public static readonly PropertyInfo<DateTime?> LastActivityAtProperty = RegisterProperty<DateTime?>(nameof(LastActivityAt));
    public DateTime? LastActivityAt
    {
        get => GetProperty(LastActivityAtProperty);
        private set => LoadProperty(LastActivityAtProperty, value);
    }

    public static readonly PropertyInfo<TableStatus> StatusProperty = RegisterProperty<TableStatus>(nameof(Status));
    public TableStatus Status
    {
        get => GetProperty(StatusProperty);
        private set => LoadProperty(StatusProperty, value);
    }

    public static readonly PropertyInfo<int> CurrentRoundProperty = RegisterProperty<int>(nameof(CurrentRound));
    public int CurrentRound
    {
        get => GetProperty(CurrentRoundProperty);
        private set => LoadProperty(CurrentRoundProperty, value);
    }

    public static readonly PropertyInfo<bool> IsInCombatProperty = RegisterProperty<bool>(nameof(IsInCombat));
    public bool IsInCombat
    {
        get => GetProperty(IsInCombatProperty);
        private set => LoadProperty(IsInCombatProperty, value);
    }

    public static readonly PropertyInfo<DateTime?> CombatStartedAtProperty = RegisterProperty<DateTime?>(nameof(CombatStartedAt));
    public DateTime? CombatStartedAt
    {
        get => GetProperty(CombatStartedAtProperty);
        private set => LoadProperty(CombatStartedAtProperty, value);
    }

    public static readonly PropertyInfo<DateTime?> LastTimeAdvanceProperty = RegisterProperty<DateTime?>(nameof(LastTimeAdvance));
    public DateTime? LastTimeAdvance
    {
        get => GetProperty(LastTimeAdvanceProperty);
        private set => LoadProperty(LastTimeAdvanceProperty, value);
    }

    public static readonly PropertyInfo<long> StartTimeSecondsProperty = RegisterProperty<long>(nameof(StartTimeSeconds));
    /// <summary>
    /// The in-game start time in seconds from epoch 0.
    /// Set by the GM when creating the table to establish the game world time.
    /// </summary>
    public long StartTimeSeconds
    {
        get => GetProperty(StartTimeSecondsProperty);
        set => SetProperty(StartTimeSecondsProperty, value);
    }

    /// <summary>
    /// The current in-game time in seconds, calculated from start time plus elapsed rounds.
    /// Each round is 3 seconds.
    /// </summary>
    public long CurrentTimeSeconds => StartTimeSeconds + (CurrentRound * 3L);

    public static readonly PropertyInfo<string> ThemeProperty = RegisterProperty<string>(nameof(Theme));
    /// <summary>
    /// The visual theme for this table ("fantasy" or "scifi").
    /// Controls the overall look and feel of the UI for all players at this table.
    /// </summary>
    public string Theme
    {
        get => GetProperty(ThemeProperty);
        set => SetProperty(ThemeProperty, value);
    }

    public static readonly PropertyInfo<string> DescriptionProperty = RegisterProperty<string>(nameof(Description));
    /// <summary>
    /// Description of the campaign for players browsing.
    /// </summary>
    public string Description
    {
        get => GetProperty(DescriptionProperty);
        set => SetProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> DefaultCalendarIdProperty = RegisterProperty<string>(nameof(DefaultCalendarId));
    /// <summary>
    /// The GM-selected default calendar ID for time display.
    /// Null/empty means use the theme's natural default.
    /// </summary>
    public string DefaultCalendarId
    {
        get => GetProperty(DefaultCalendarIdProperty);
        set => SetProperty(DefaultCalendarIdProperty, value);
    }

    public static readonly PropertyInfo<string> ManaLeansJsonProperty = RegisterProperty<string>(nameof(ManaLeansJson));
    // Read only here (carried as JSON so it survives CSLA's clone): the GM changes it with ManaLeanSetter, and a
    // table save keeps the stored value (it maps over the stored copy)
    private string ManaLeansJson => ReadProperty(ManaLeansJsonProperty) is { Length: > 0 } json ? json : "{}";

    /// <summary>
    /// How the table's place leans each school's mana gathering TV, by school id (design/POWERS.md decision 44); a
    /// school not listed is 0. The GM sets it with <see cref="ManaLeanSetter"/>.
    /// </summary>
    public System.Collections.Generic.IReadOnlyDictionary<string, int> ManaLeans =>
        System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, int>>(ManaLeansJson) ?? [];

    /// <summary>The lean on school <paramref name="schoolId"/>'s gathering TV here (0 when none is set).</summary>
    public int ManaLean(string schoolId) => ManaLeans.TryGetValue(schoolId, out var lean) ? lean : 0;

    public static readonly PropertyInfo<string> SourcesJsonProperty = RegisterProperty<string>(nameof(SourcesJson));
    // Read only here (carried as JSON so it survives CSLA's clone): the GM changes it with PowerSourceStateSetter and
    // PowerSourceCutOffSetter, and a table save keeps the stored value (it maps over the stored copy)
    private string SourcesJson => ReadProperty(SourcesJsonProperty) is { Length: > 0 } json ? json : "{}";

    /// <summary>
    /// How outside source <paramref name="sourceId"/> stands at this table (design/POWERS.md "Built (stage 2d)"), or null:
    /// unlimited and connected.
    /// </summary>
    public Threa.Dal.Dto.PowerSourceState? Source(string sourceId) =>
        (System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, Threa.Dal.Dto.PowerSourceState>>(SourcesJson) ?? [])
            .TryGetValue(sourceId, out var state) ? state : null;

    public string StatusDisplay => Status switch
    {
        TableStatus.Lobby => "Lobby",
        TableStatus.Active => IsInCombat ? "Combat" : "Active",
        TableStatus.Paused => "Paused",
        TableStatus.Ended => "Ended",
        _ => "Unknown"
    };

    /// <summary>
    /// Starts the table session, transitioning from Lobby to Active.
    /// </summary>
    public void StartSession()
    {
        if (Status == TableStatus.Lobby)
        {
            Status = TableStatus.Active;
            CurrentRound = 1;
        }
    }

    /// <summary>
    /// Pauses the table session.
    /// </summary>
    public void PauseSession()
    {
        if (Status == TableStatus.Active)
        {
            Status = TableStatus.Paused;
        }
    }

    /// <summary>
    /// Resumes a paused session.
    /// </summary>
    public void ResumeSession()
    {
        if (Status == TableStatus.Paused)
        {
            Status = TableStatus.Active;
        }
    }

    /// <summary>
    /// Ends the table session.
    /// </summary>
    public void EndSession()
    {
        Status = TableStatus.Ended;
        IsInCombat = false;
    }

    /// <summary>
    /// Enters combat mode. The round counter restarts at 1; the game clock
    /// (<see cref="CurrentTimeSeconds"/>) doesn't move.
    /// </summary>
    public void EnterCombat()
    {
        if (Status == TableStatus.Active && !IsInCombat)
        {
            // CurrentTimeSeconds counts rounds from StartTimeSeconds, so restarting the
            // round counter alone would turn the clock back by the rounds already played.
            long now = CurrentTimeSeconds;
            IsInCombat = true;
            CurrentRound = 1;
            StartTimeSeconds = now - 3L;
            CombatStartedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Exits combat mode.
    /// </summary>
    public void ExitCombat()
    {
        if (IsInCombat)
        {
            IsInCombat = false;
            CombatStartedAt = null;
        }
    }

    /// <summary>
    /// Advances the round counter.
    /// </summary>
    public void AdvanceRound()
    {
        if (Status == TableStatus.Active)
        {
            CurrentRound++;
            LastTimeAdvance = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Advances multiple rounds at once.
    /// </summary>
    public void AdvanceRounds(int count)
    {
        if (Status == TableStatus.Active && count > 0)
        {
            CurrentRound += count;
            LastTimeAdvance = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Advances time by the specified number of seconds (used when not in combat).
    /// </summary>
    public void AdvanceTime(int seconds)
    {
        if (Status == TableStatus.Active && seconds > 0)
        {
            StartTimeSeconds += seconds;
            LastTimeAdvance = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Sets the current game time to the specified epoch seconds.
    /// Adjusts StartTimeSeconds to account for the current round offset.
    /// </summary>
    public void SetTime(long epochSeconds)
    {
        if (Status == TableStatus.Active)
        {
            StartTimeSeconds = epochSeconds - (CurrentRound * 3L);
            LastTimeAdvance = DateTime.UtcNow;
        }
        else if (Status == TableStatus.Lobby)
        {
            StartTimeSeconds = epochSeconds;
        }
    }

    [Create]
    [RunLocal]
    private void Create([Inject] ApplicationContext applicationContext)
    {
        var ci = (ClaimsIdentity?)applicationContext.User.Identity ??
            throw new InvalidOperationException("User not authenticated");
        var playerId = int.Parse(ci.Claims.First(r => r.Type == ClaimTypes.NameIdentifier).Value);

        using (BypassPropertyChecks)
        {
            Id = Guid.NewGuid();
            GameMasterId = playerId;
            CreatedAt = DateTime.UtcNow;
            Status = TableStatus.Lobby;
            CurrentRound = 0;
            IsInCombat = false;
            Theme = "fantasy";
            Description = string.Empty;
        }
        BusinessRules.CheckRules();
    }

    [Fetch]
    private async Task FetchAsync(Guid id, [Inject] ITableDal dal)
    {
        var existing = await dal.GetTableAsync(id);
        using (BypassPropertyChecks)
        {
            MapFromDto(existing);
        }
        BusinessRules.CheckRules();
    }

    [Insert]
    private async Task InsertAsync([Inject] ITableDal dal)
    {
        var toSave = dal.GetBlank();
        using (BypassPropertyChecks)
        {
            MapToDto(toSave);
        }
        var result = await dal.SaveTableAsync(toSave);
        Id = result.Id;
        Version = result.Version;
    }

    [Update]
    private async Task UpdateAsync([Inject] ITableDal dal, [Inject] IUnitOfWork unitOfWork)
    {
        using (BypassPropertyChecks)
        {
            // Mapped over the stored copy so fields this object doesn't carry (the agent key, the mana leans, the
            // outside sources: changed in place without the version) survive; read and saved in one unit of work so
            // such a change can't land in between and be written over. The save checks the version this object was
            // loaded from
            var existing = await unitOfWork.RunAsync(async () =>
            {
                var stored = await dal.GetTableAsync(Id);
                MapToDto(stored);
                stored.Version = Version;
                await dal.SaveTableAsync(stored);
                return stored;
            });
            Version = existing.Version;
        }
    }

    [Delete]
    private async Task DeleteAsync(Guid id, [Inject] ITableDal dal, [Inject] ISceneDal sceneDal,
        [Inject(AllowNull = true)] GameMechanics.Messaging.IMapUpdateService? mapUpdates,
        [Inject(AllowNull = true)] Map.SceneVisionCache? visionCache, [Inject(AllowNull = true)] Map.TriggerPromptQueue? triggerPrompts)
    {
        var scenes = await sceneDal.GetScenesByTableAsync(id);
        await dal.DeleteTableAsync(id);
        // Its map triggers waiting for the GM go with it
        triggerPrompts?.ClearTable(id);
        // Their vision is no longer kept in memory
        foreach (var scene in scenes)
            visionCache?.Forget(scene.Id);
        // Its scenes went with it: open map views take theirs down
        mapUpdates?.Publish(new GameMechanics.Messaging.MapUpdateMessage { TableId = id, Kind = GameMechanics.Messaging.MapUpdateKind.SceneDeactivated });
    }

    private void MapFromDto(GameTable dto)
    {
        Id = dto.Id;
        Version = dto.Version;
        Name = dto.Name;
        GameMasterId = dto.GameMasterId;
        CampaignId = dto.CampaignId;
        CreatedAt = dto.CreatedAt;
        LastActivityAt = dto.LastActivityAt;
        Status = dto.Status;
        CurrentRound = dto.CurrentRound;
        IsInCombat = dto.IsInCombat;
        CombatStartedAt = dto.CombatStartedAt;
        LastTimeAdvance = dto.LastTimeAdvance;
        StartTimeSeconds = dto.StartTimeSeconds;
        Theme = dto.Theme ?? "fantasy";
        Description = dto.Description ?? string.Empty;
        DefaultCalendarId = dto.DefaultCalendarId ?? string.Empty;
        LoadProperty(ManaLeansJsonProperty, System.Text.Json.JsonSerializer.Serialize(dto.ManaLeans ?? []));
        LoadProperty(SourcesJsonProperty, System.Text.Json.JsonSerializer.Serialize(dto.Sources ?? []));
    }

    private void MapToDto(GameTable dto)
    {
        dto.Id = Id;
        dto.Name = Name;
        dto.GameMasterId = GameMasterId;
        dto.CampaignId = CampaignId;
        dto.CreatedAt = CreatedAt;
        dto.LastActivityAt = LastActivityAt;
        dto.Status = Status;
        dto.CurrentRound = CurrentRound;
        dto.IsInCombat = IsInCombat;
        dto.CombatStartedAt = CombatStartedAt;
        dto.LastTimeAdvance = LastTimeAdvance;
        dto.StartTimeSeconds = StartTimeSeconds;
        dto.Theme = Theme;
        dto.Description = Description;
        dto.DefaultCalendarId = string.IsNullOrEmpty(DefaultCalendarId) ? null : DefaultCalendarId;
    }
}
