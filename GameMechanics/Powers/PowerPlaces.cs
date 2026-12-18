using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameMechanics.Map;
using GameMechanics.Messaging;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// Powers on a place (design/POWERS.md "Built (stage 7)"; decision 11): a cast draws a scene region in the power's shape
/// whose automatic trigger does the power (its effect, its damage as a fixed SV) to whoever comes in or ends a round
/// inside, and the table's clock takes it away when it runs out or its caster's concentration is gone. Everything a
/// region does goes through the battle map's own regions and triggers (design/BATTLE_MAP.md "Built (stage 9)").
/// </summary>
public sealed class PowerPlaces
{
    private readonly ITableDal _tableDal;
    private readonly ISceneDal _sceneDal;
    private readonly ICharacterDal _characterDal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly SceneTriggers? _triggers;
    private readonly IMapUpdateService? _updates;
    private readonly IActivityLogService? _activityLog;
    private readonly MapEffectPublisher? _mapEffects;
    private readonly ILogger<PowerPlaces>? _logger;

    /// <summary>Who a place's end is logged as.</summary>
    public const string LogSource = "Map";

    public PowerPlaces(ITableDal tableDal, ISceneDal sceneDal, ICharacterDal characterDal, IUnitOfWork unitOfWork,
        SceneTriggers? triggers = null, IMapUpdateService? updates = null, IActivityLogService? activityLog = null,
        MapEffectPublisher? mapEffects = null, ILogger<PowerPlaces>? logger = null)
    {
        _tableDal = tableDal;
        _sceneDal = sceneDal;
        _characterDal = characterDal;
        _unitOfWork = unitOfWork;
        _triggers = triggers;
        _updates = updates;
        _activityLog = activityLog;
        _mapEffects = mapEffects;
        _logger = logger;
    }

    /// <summary>The name a place's region gets: "Alia's Wall of Fire", or for a subtle cast only "Wall of Fire".</summary>
    public static string RegionName(string casterName, string powerName, bool subtle) =>
        Clip(subtle ? powerName : $"{casterName}'s {powerName}", MapRegionChanges.MaxNameLength);

    /// <summary>
    /// The fixed SV a place's trigger deals (stage 24's damage: armor absorbs), as it is cast: the cast's SV, the power's
    /// base damage and ½ a point per point of power poured in (<see cref="PowerCasting.DamageBonus"/>); null for a place
    /// without damage or with nothing to deal (below <see cref="MapRegionChanges.MinDamageSV"/>), at most
    /// <see cref="MapRegionChanges.MaxDamageSV"/>.
    /// </summary>
    public static int? DamageSV(PowerSettings power, int successValue, int points)
    {
        if (string.IsNullOrWhiteSpace(power.Outcome.DamageType))
            return null;
        var sv = Math.Max(0, successValue) + PowerCasting.DamageBonus(power, points);
        return sv < MapRegionChanges.MinDamageSV ? null : Math.Min(sv, MapRegionChanges.MaxDamageSV);
    }

    /// <summary>The triggers' moments for <paramref name="when"/>: coming in, ending a round inside, or both.</summary>
    public static IReadOnlyList<MapTriggerWhen> Moments(PowerPlaceWhen when) => when switch
    {
        PowerPlaceWhen.Enters => [MapTriggerWhen.TokenEnters],
        PowerPlaceWhen.EndsRoundInside => [MapTriggerWhen.TokenEndsRoundInside],
        _ => [MapTriggerWhen.TokenEnters, MapTriggerWhen.TokenEndsRoundInside]
    };

    /// <summary>
    /// Draws a place's region on <paramref name="doc"/> in <paramref name="template"/>'s shape (a circle as a circle
    /// region; a cone or a line as a polygon), on its hidden Regions layer, named <paramref name="name"/>, with the
    /// power's terrain and darkness and one automatic trigger (anyone) for each of the power's moments
    /// (<see cref="Moments"/>), each putting <paramref name="effectTemplateId"/> on and dealing <paramref name="damageSV"/>.
    /// Pure: the caller loads and saves. Throws <see cref="InvalidOperationException"/> (a message for the user) when the
    /// shape has no area on the map or the scene has too many regions.
    /// </summary>
    public static MapRegionDto Draw(MapDocumentDto doc, MapTemplate template, double metersPerSquare, PowerSettings power,
        string name, MapRegionPowerDto from, int? effectTemplateId, string? effectName, int? damageSV,
        string? dealtDamageType = null)
    {
        var mps = metersPerSquare > 0 ? metersPerSquare : GameRules.DefaultMetersPerSquare;
        MapRegionDto region;
        if (template.Kind == MapTemplateKind.Circle)
            region = MapRegionChanges.Add(doc, MapRegionShape.Circle, [template.X, template.Y], template.SizeMeters / mps);
        else
        {
            var shape = (MapPolygon)template.Shape(mps);
            region = MapRegionChanges.Add(doc, MapRegionShape.Polygon,
                shape.Points.SelectMany(p => new[] { p.X / mps, p.Y / mps }).ToList(), 0);
        }
        region.Name = name;
        region.Terrain = power.Delivery.PlaceTerrain;
        region.Darkness = power.Delivery.PlaceDarkness;
        region.Power = from;
        // The damage type the trigger deals (decision 51, stage 10c): the color paid for `mana:any` sets it when it
        // sets one; the power's own stands otherwise
        var damageType = damageSV != null
            ? (string.IsNullOrWhiteSpace(dealtDamageType) ? power.Outcome.DamageType : dealtDamageType)?.Trim()
            : null;
        region.Triggers = Moments(power.Delivery.PlaceWhen).Select(when => new MapRegionTriggerDto
        {
            Id = Guid.NewGuid(),
            When = when,
            Automatic = true,
            Who = MapTriggerWho.Anyone,
            EffectTemplateId = effectTemplateId,
            EffectName = effectTemplateId != null ? Clip(effectName ?? string.Empty, MapRegionChanges.MaxNameLength) : null,
            DamageSV = damageSV,
            DamageType = damageType,
            DamageLocation = damageSV != null ? TriggerDamage.DefaultLocation.ToString() : null,
            GmNote = $"{from.PowerName}, cast by {from.CasterName}"
        }).ToList();
        return region;
    }

    /// <summary>
    /// Draws a place's region on table <paramref name="tableId"/>'s active scene (<see cref="Draw"/>), in the caller's
    /// unit of work. Returns the scene, the region, and whether <paramref name="casterId"/>'s token is in it (as the
    /// region's trigger reads it: the token's middle inside).
    /// </summary>
    /// <exception cref="InvalidOperationException">No scene is up, or the region can't be drawn (the message says why).</exception>
    internal async Task<(int SceneId, MapRegionDto Region, bool CasterInside)> DrawAsync(Guid tableId, int casterId,
        Func<MapDocumentDto, MapRegionDto> draw)
    {
        var table = await _tableDal.GetTableAsync(tableId);
        if (table?.ActiveSceneId is not int sceneId)
            throw new InvalidOperationException("There's no battle map up.");
        var scene = await _sceneDal.GetSceneAsync(sceneId);
        var region = draw(scene.Document);
        // The tokens are read before the save - the save is the draw's last word: a failing read leaves no
        // half-drawn region behind, and a completion that catches a failure commits the time system's batch
        // whatever it throws, so nothing would roll a saved region back
        var casterInside = (await _sceneDal.GetTokensAsync(sceneId))
            .Any(t => t.CharacterId == casterId && RegionTriggers.Inside(scene.Document, region, t.X, t.Y));
        await _sceneDal.SaveSceneDocumentAsync(scene);
        return (sceneId, region, casterInside);
    }

    /// <summary>
    /// What a place does once it is drawn and saved: the GM's map views fetch the regions again (and everyone's vision a
    /// darkness), the cast plays an explosion over it (as an area's, stage 6: <paramref name="clearOfCaster"/> for a subtle
    /// or hidden caster, nothing at all when <paramref name="aimedAtCaster"/>), and unless it acts only at a round's end,
    /// whoever is in it now is acted on at once, as if they had just come in. Never fails the cast: anything going wrong
    /// is logged, and the triggers' own failures go to the GM as notices.
    /// </summary>
    internal async Task StartAsync(Guid tableId, int sceneId, MapRegionDto region, MapTemplate template, double metersPerSquare,
        bool clearOfCaster, bool aimedAtCaster, bool visible = true)
    {
        SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.RegionsChanged, SceneId = sceneId });
        // Everyone's view is fetched again: a darkness changes what they see, and players are drawn the place (stage 7's
        // follow-up, SceneView.Places) where they see it
        SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = sceneId });
        if (_mapEffects != null && !(clearOfCaster && aimedAtCaster))
        {
            // An invisible place's (silence) on the GM's map only (Rocky 2026-12-16). The explosion is
            // what the cast is seen doing: a playback that fails is logged and leaves the place as it is
            // (drawn, its triggers to come), never failing the cast or the start after the draw
            try
            {
                await _mapEffects.PlayAreaAsync(tableId, template, metersPerSquare, clearOfCaster, gmOnly: !visible);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning(ex, "The place's explosion at table {TableId} didn't play", tableId);
            }
        }

        var enters = region.Triggers.FirstOrDefault(t => t.When == MapTriggerWhen.TokenEnters);
        if (_triggers == null || enters == null)
            return;
        try
        {
            var scene = await _sceneDal.GetSceneAsync(sceneId);
            var tokens = await _sceneDal.GetTokensAsync(sceneId);
            var hits = tokens
                .Where(t => RegionTriggers.Fires(enters, MapTriggerWhen.TokenEnters, t)
                            && RegionTriggers.Inside(scene.Document, region, t.X, t.Y))
                .Select(t => new RegionTriggerHit(region, enters, MapTriggerWhen.TokenEnters, t))
                .ToList();
            if (hits.Count > 0)
                await _triggers.DispatchAsync(tableId, sceneId, scene.Document, hits);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The place {RegionId} at table {TableId} didn't act on who was in it", region.Id, tableId);
        }
    }

    /// <summary>
    /// Takes away table <paramref name="tableId"/>'s places that have ended (design/POWERS.md "Built (stage 7)"): one with
    /// a duration once the table's clock reaches its end, a sustained one once its caster's concentration is gone (or the
    /// caster is), on every scene of the table. Each end is logged at the table ("Alia's Wall of Fire ends"; a hidden
    /// caster's, the GM's line). Called by the table's clock (<see cref="Time.TableTimeService"/>) after the round's end
    /// triggers have fired. Never fails the clock: a failure is logged. Returns the lines logged.
    /// </summary>
    public async Task<IReadOnlyList<string>> EndAsync(Guid tableId)
    {
        var lines = new List<string>();
        try
        {
            var table = await _tableDal.GetTableAsync(tableId);
            if (table == null)
                return lines;
            var now = CharacterChronicle.TableTime(table);
            var held = new Dictionary<(int, Guid), bool>();
            foreach (var summary in await _sceneDal.GetScenesByTableAsync(tableId))
            {
                // Read first, outside any write: most clock steps end nothing, and most scenes hold no place
                var stored = await _sceneDal.GetSceneAsync(summary.Id);
                var due = false;
                foreach (var region in stored.Document.Regions.Where(r => r.Power != null))
                    if (await EndedAsync(region.Power!, now, held))
                    {
                        due = true;
                        break;
                    }
                if (!due)
                    continue;
                var ended = new List<MapRegionDto>();
                await _unitOfWork.RunAsync(async () =>
                {
                    ended.Clear();
                    var scene = await _sceneDal.GetSceneAsync(summary.Id);
                    foreach (var region in scene.Document.Regions.Where(r => r.Power != null).ToList())
                        if (await EndedAsync(region.Power!, now, held))
                            ended.Add(region);
                    if (ended.Count == 0)
                        return;
                    foreach (var region in ended)
                        MapRegionChanges.Delete(scene.Document, region.Id);
                    await _sceneDal.SaveSceneDocumentAsync(scene);
                });
                if (ended.Count == 0)
                    continue;
                SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.RegionsChanged, SceneId = summary.Id });
                // Everyone's view: a darkness ended, and the place is no longer drawn for players
                SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = summary.Id });
                foreach (var region in ended)
                {
                    var line = $"{region.Name} ends.";
                    lines.Add(line);
                    _activityLog?.Publish(new ActivityLogMessage
                    {
                        TableId = tableId,
                        Message = line,
                        Source = LogSource,
                        Category = ActivityCategory.General,
                        GmOnly = region.Power!.GmOnly
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Places at table {TableId} couldn't be ended", tableId);
        }
        return lines;
    }

    // Whether a place has ended: its time has come, or the concentration holding it (or its caster) is gone
    private async Task<bool> EndedAsync(MapRegionPowerDto place, long now, Dictionary<(int, Guid), bool> held)
    {
        if (place.EndsAtSeconds is long endsAt)
            return now >= endsAt;
        if (place.SustainId is not Guid sustainId)
            return true;
        if (!held.TryGetValue((place.CasterId, sustainId), out var holds))
        {
            try
            {
                var caster = await _characterDal.GetCharacterAsync(place.CasterId);
                holds = caster.DiedAtGameTime == null && caster.Effects.Any(e => e.Id == sustainId);
            }
            catch (NotFoundException)
            {
                holds = false;
            }
            held[(place.CasterId, sustainId)] = holds;
        }
        return !holds;
    }

    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
}
