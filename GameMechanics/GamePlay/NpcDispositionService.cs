using System;
using System.Threading.Tasks;
using GameMechanics.Agents;
using GameMechanics.Messaging;
using GameMechanics.Time;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.GamePlay;

/// <summary>What an NPC disposition change came to.</summary>
/// <param name="Changed">False when the NPC already had that disposition: a no-op, nothing saved and nothing logged.</param>
/// <param name="CharacterId">The NPC's id.</param>
/// <param name="Name">The NPC's name.</param>
/// <param name="Disposition">The disposition it stands at now.</param>
/// <param name="Message">The table's log line (or, unchanged, why nothing changed).</param>
public sealed record NpcDispositionChange(bool Changed, int CharacterId, string Name, NpcDisposition Disposition, string Message);

/// <summary>
/// Changes an NPC's disposition in play (design/NPC_DISPOSITION.md): Hostile, Neutral or Friendly,
/// stored as <see cref="Character.DefaultDisposition"/> (an NPC's current disposition; on a template
/// it's the default for spawning). Used by the GM's <see cref="NpcDispositionSetter"/> command and
/// by an NPC agent's approved proposal (<see cref="Agents.NpcAgentActions"/>' `set_disposition`),
/// and by whoever else needs to turn an NPC mid-story.
/// </summary>
/// <remarks>
/// The change is saved and told to the table: an activity-log line ("{Name} is now {disposition}",
/// GM-only when the NPC is hidden from players - <see cref="ActivityLogVisibility"/>'s rule: a visible
/// NPC's disposition icon is already public, so the line reveals nothing new) and
/// <see cref="NpcDispositionNotifier"/>, which wakes the NPC agent watcher's wait. Nothing enforces
/// the sides (a PC or NPC may still attack a Friendly or Neutral NPC: it's the GM's table); the map
/// and the movement rules read them (design/BATTLE_MAP.md "Leaving Melee Range").
/// </remarks>
public class NpcDispositionService
{
    private readonly ICharacterDal _characters;
    private readonly ITableDal _tables;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IActivityLogService _activityLog;
    private readonly NpcDispositionNotifier _notifier;
    private readonly ITimeEventPublisher? _publisher;
    private readonly IMapUpdateService? _mapUpdates;
    private readonly ILogger<NpcDispositionService>? _logger;

    public NpcDispositionService(ICharacterDal characters, ITableDal tables, IUnitOfWork unitOfWork,
        IActivityLogService activityLog, NpcDispositionNotifier notifier,
        ITimeEventPublisher? publisher = null, IMapUpdateService? mapUpdates = null,
        ILogger<NpcDispositionService>? logger = null)
    {
        _characters = characters;
        _tables = tables;
        _unitOfWork = unitOfWork;
        _activityLog = activityLog;
        _notifier = notifier;
        _publisher = publisher;
        _mapUpdates = mapUpdates;
        _logger = logger;
    }

    /// <summary>Identifies this service's character updates.</summary>
    public string SourceId { get; } = $"npc-disposition-{Guid.NewGuid():N}";

    /// <summary>
    /// Sets NPC <paramref name="characterId"/> at table <paramref name="tableId"/> to
    /// <paramref name="disposition"/> and saves it, in one unit of work. Nothing happens when it
    /// already has that disposition (<see cref="NpcDispositionChange.Changed"/> is false).
    /// </summary>
    /// <param name="byWhom">Who turns the NPC, named in the log line ("agent, GM approved"); null for none.</param>
    /// <param name="sourceId">The caller's source id for the published character update (a page that
    /// already reloaded skips its own update); null for the service's own.</param>
    /// <exception cref="InvalidOperationException">The disposition isn't one of the three, or the character
    /// isn't an NPC, or isn't at the table.</exception>
    public async Task<NpcDispositionChange> SetAsync(Guid tableId, int characterId, NpcDisposition disposition, string? byWhom,
        string? sourceId = null)
    {
        if (!Enum.IsDefined(disposition))
            throw new InvalidOperationException($"{(int)disposition} isn't a disposition: Hostile, Neutral or Friendly.");
        var changed = false;
        var gmOnly = false;
        var name = "";
        await _unitOfWork.RunAsync(async () =>
        {
            if (!(await _tables.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId))
                throw new InvalidOperationException(GmCharacterChange.NotAtTable);
            var character = await _characters.GetCharacterAsync(characterId);
            if (!character.IsNpc)
                throw new InvalidOperationException($"{character.Name} isn't an NPC: only NPCs have a disposition.");
            name = character.Name;
            // The log line is the GM's only when the NPC is hidden from players (ActivityLogVisibility's
            // rule); a visible NPC's disposition is already public in its icon
            gmOnly = !character.VisibleToPlayers;
            if (character.DefaultDisposition == disposition)
                return;
            character.DefaultDisposition = disposition;
            await _characters.SaveCharacterAsync(character);
            changed = true;
        });

        if (!changed)
            return new NpcDispositionChange(false, characterId, name, disposition, $"{name} is already {disposition}.");

        var message = $"{name} is now {disposition}" + (string.IsNullOrWhiteSpace(byWhom) ? "" : $" ({byWhom.Trim()})");
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = message,
            Source = TableTimeService.GmSource,
            Category = ActivityCategory.Announcement,
            GmOnly = gmOnly
        });
        // The token's ring colour on the maps, and the pages showing the NPC (the GM table's
        // disposition groups), follow the change whoever made it: the GM or an approved agent proposal
        _mapUpdates.CharactersChanged(tableId);
        await PublishAsync(tableId, characterId, disposition, sourceId);
        // The change is saved: a failing watcher handler mustn't make it look as if it wasn't
        try
        {
            _notifier.Notify(tableId);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Waking the NPC agent watcher after the disposition change of character {CharacterId} failed", characterId);
        }
        return new NpcDispositionChange(true, characterId, name, disposition, message);
    }

    // Tells the pages showing the NPC to reload it (a failure only logs)
    private async Task PublishAsync(Guid tableId, int characterId, NpcDisposition disposition, string? sourceId)
    {
        if (_publisher == null)
            return;
        try
        {
            if (!_publisher.IsConnected)
                await _publisher.ConnectAsync();
            await _publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = characterId,
                UpdateType = CharacterUpdateType.General,
                CampaignId = tableId.ToString(),
                Description = $"Now {disposition}",
                SourceId = sourceId ?? SourceId
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Publishing the disposition change of character {CharacterId} failed", characterId);
        }
    }
}
