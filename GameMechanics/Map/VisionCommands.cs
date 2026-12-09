using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Vision and fog of war (design/BATTLE_MAP.md "Built (stage 5)"): the GM's switch between shared and
// per-character vision, and the fog brush. What characters see is computed by SceneVisibility when a
// view is fetched; these change what that starts from, then tell the table's map views to fetch again.

/// <summary>
/// The table's game master switches whose sight players' views of the active scene follow: the
/// party's (Shared) or each player's own characters' (PerCharacter). Nothing recorded is lost either way.
/// </summary>
[Serializable]
public class VisionModeSetter : CommandBase<VisionModeSetter>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(VisionModeSetter), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, SceneVisionMode mode,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            await sceneDal.SetVisionModeAsync(scene.Id, mode);
            return scene.Id;
        });
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = sceneId });
    }
}

/// <summary>
/// The table's game master shows players the whole active scene, or stops (design/BATTLE_MAP.md "Built
/// (stage 23)"; Rocky 2026-12-08, off by default): with it on, a player's view has no fog and every token
/// players may see (an NPC the GM hides, a hidden object and an object on a layer out of play still
/// aren't), and players with no token there see the map too. It changes what they are shown, not the
/// rules: attacks, refusals, light modifiers and NPCs' sight still go by each character's own sight, and
/// what characters see is still recorded. Publishes a vision change.
/// </summary>
[Serializable]
public class PlayersSeeAllSetter : CommandBase<PlayersSeeAllSetter>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PlayersSeeAllSetter), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<bool> ChangedProperty = RegisterProperty<bool>(nameof(Changed));
    /// <summary>Whether the switch changed (false: it was already so; nothing was published).</summary>
    public bool Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, bool on,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var (sceneId, changed) = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            if (scene.PlayersSeeAll == on)
                return (scene.Id, false);
            await sceneDal.SetPlayersSeeAllAsync(scene.Id, on);
            return (scene.Id, true);
        });
        Changed = changed;
        if (changed)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = sceneId });
    }
}

/// <summary>
/// The table's game master sets how far one sees through the active scene's air (design/BATTLE_MAP.md
/// "Visibility", Rocky 2026-12-07): fog, rain, a blizzard, haze, smoke, in meters, or clear (null, or 0
/// and less). Brightly lit things are seen out to it, dimly lit ones about 0.6 of it, light sources the
/// whole way (<see cref="MapVision.SeenOutTo"/>). Kept within <see cref="MapVision.MinVisibilityMeters"/> to
/// <see cref="MapVision.MaxVisibilityMeters"/>, to a tenth of a meter. Publishes a vision change.
/// </summary>
[Serializable]
public class SceneVisibilitySetter : CommandBase<SceneVisibilitySetter>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneVisibilitySetter), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>A common condition (meters), for the GM's choice; they set any other value as they like.</summary>
    public sealed record Preset(string Name, double Meters);

    /// <summary>Weather and smoke, roughly as the meteorologists' visibility for each (the maps are tens of meters).</summary>
    public static IReadOnlyList<Preset> Presets { get; } =
    [
        new("Haze", 1000),
        new("Heavy rain", 300),
        new("Fog", 100),
        new("Thick fog", 40),
        new("Blizzard", 20),
        new("Smoke", 10)
    ];

    public static readonly PropertyInfo<double?> VisibilityMetersProperty = RegisterProperty<double?>(nameof(VisibilityMeters));
    /// <summary>The visibility as stored (null: clear).</summary>
    public double? VisibilityMeters
    {
        get => ReadProperty(VisibilityMetersProperty);
        private set => LoadProperty(VisibilityMetersProperty, value);
    }

    /// <summary>A visibility as stored: null for clear (null, 0 or less, not a number), else kept in bounds.</summary>
    public static double? Clean(double? meters) =>
        meters is { } m && double.IsFinite(m) && m > 0
            ? Math.Round(Math.Clamp(m, MapVision.MinVisibilityMeters, MapVision.MaxVisibilityMeters), 1)
            : null;

    [Execute]
    private async Task ExecuteAsync(Guid tableId, double meters,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        // 0 (or less) is clear
        var visibility = Clean(meters);
        var (sceneId, changed) = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            if (scene.VisibilityMeters == visibility)
                return (scene.Id, false);
            await sceneDal.SetVisibilityAsync(scene.Id, visibility);
            return (scene.Id, true);
        });
        VisibilityMeters = visibility;
        if (changed)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = sceneId });
    }
}

/// <summary>
/// The GM's fog brush on the table's active scene (design/BATTLE_MAP.md "Vision and fog of war"):
/// reveals or hides, by hand, the cells within a radius of a stroke in a character's explored area
/// (or every party character's: <see cref="Party"/>), or resets what they have seen (explored area
/// and last-seen markers). What a character sees now is always added back.
/// </summary>
[Serializable]
public class FogEditor : CommandBase<FogEditor>
{
    /// <summary>The character id that means every player character on the scene (and every one with a record of it).</summary>
    public const int Party = 0;

    /// <summary>The largest brush, in squares.</summary>
    public const double MaxRadiusSquares = 50;

    /// <summary>The most points a stroke may have.</summary>
    public const int MaxStrokePoints = 2000;

    /// <summary>The refusal for an NPC: what an NPC has seen is its own (design/BATTLE_MAP.md "Built (stage 10)").</summary>
    public const string NpcsNotBrushed = "The fog brush is for the players' characters: an NPC sees for itself.";

    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(FogEditor), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>
    /// Reveals (or hides) for character <paramref name="characterId"/> (or <see cref="Party"/>) the
    /// cells within <paramref name="radius"/> squares of the stroke <paramref name="points"/>
    /// (x0, y0, x1, y1, ... in squares).
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, FogEditKind kind, double[] points, double radius,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] ISceneExplorationDal explorationDal,
        [Inject] SceneVisibility visibility, [Inject] ICharacterDal characterDal, [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (kind != FogEditKind.Reset)
        {
            if (points == null || points.Length < 2 || points.Length % 2 != 0 || points.Length > MaxStrokePoints * 2
                || points.Any(p => !double.IsFinite(p)))
                throw new ArgumentException("The brush stroke isn't a list of points.", nameof(points));
            if (!double.IsFinite(radius) || radius <= 0 || radius > MaxRadiusSquares)
                throw new ArgumentOutOfRangeException(nameof(radius));
        }
        var stroke = new List<MapPoint>();
        for (var i = 0; points != null && i + 1 < points.Length; i += 2)
            stroke.Add(new MapPoint(points[i], points[i + 1]));
        return RunAsync(tableId, characterId, kind, stroke, radius, tableDal, sceneDal, explorationDal, visibility, characterDal, updates);
    }

    /// <summary>Forgets what character <paramref name="characterId"/> (or <see cref="Party"/>) has seen of the active scene.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] ISceneExplorationDal explorationDal,
        [Inject] SceneVisibility visibility, [Inject] ICharacterDal characterDal, [Inject(AllowNull = true)] IMapUpdateService? updates) =>
        RunAsync(tableId, characterId, FogEditKind.Reset, [], 0, tableDal, sceneDal, explorationDal, visibility, characterDal, updates);

    private static async Task RunAsync(Guid tableId, int characterId, FogEditKind kind, IReadOnlyList<MapPoint> stroke, double radius,
        ITableDal tableDal, ISceneDal sceneDal, ISceneExplorationDal explorationDal, SceneVisibility visibility, ICharacterDal characterDal,
        IMapUpdateService? updates)
    {
        var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
        var tokens = await sceneDal.GetTokensAsync(scene.Id);
        var party = tokens.Where(SceneVisibility.IsPartyToken).Select(t => t.CharacterId!.Value)
            .Union((await explorationDal.GetExplorationAsync(scene.Id)).Select(r => r.CharacterId))
            .ToHashSet();
        IReadOnlyCollection<int> who;
        if (characterId == Party)
            who = party;
        else if (party.Contains(characterId)
            || (await tableDal.GetTableCharactersAsync(tableId)).Any(tc => tc.CharacterId == characterId))
        {
            // The brush is the players' fog; an NPC's sight is its agent's (stage 10), never brushed
            if (!party.Contains(characterId) && (await characterDal.GetCharacterAsync(characterId)).IsNpc)
                throw new InvalidOperationException(NpcsNotBrushed);
            who = [characterId];
        }
        else
            throw new InvalidOperationException(GamePlay.GmCharacterChange.NotAtTable);
        await visibility.EditAsync(scene, who, kind, stroke, radius);
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = scene.Id });
    }
}
