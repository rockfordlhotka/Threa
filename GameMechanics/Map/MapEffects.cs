using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Battle map stage 11 (design/BATTLE_MAP.md "Effects", "Built (stage 11)"): named, transient
// animations on the map. The server says what happened and where (MapEffectMessage); the canvas
// (threa-map.js playEffect) has the animations. Which effect goes with what is data on the thing:
// a ranged weapon's or its ammunition's settings, a GM's choice.

/// <summary>The effects the canvas draws (any other name gets a plain marker there).</summary>
public static class MapEffectNames
{
    /// <summary>A tracer from the attacker to the target.</summary>
    public const string Shot = "shot";
    /// <summary>A burst where a hit lands.</summary>
    public const string Impact = "impact";
    /// <summary>A shot that missed: a puff beside the target.</summary>
    public const string Miss = "miss";
    /// <summary>An expanding ring and sparks over a radius.</summary>
    public const string Explosion = "explosion";
    /// <summary>A rising glow on a token.</summary>
    public const string Heal = "heal";
    /// <summary>A flash at the attacker.</summary>
    public const string MuzzleFlash = "muzzle-flash";
    /// <summary>A steady ray from the attacker to the target (a laser, a spell).</summary>
    public const string Beam = "beam";
    /// <summary>An arrow flying from the archer to the target (stage 25: a bow's default).</summary>
    public const string Arrow = "arrow";
    /// <summary>A short, fast bolt (stage 25: a crossbow's default).</summary>
    public const string Bolt = "bolt";
    /// <summary>A fast bright streak with a muzzle flash and smoke (stage 25: a firearm's default).</summary>
    public const string Tracer = "tracer";
    /// <summary>Something spinning through the air in an arc (stage 25: a thrown weapon's default).</summary>
    public const string Thrown = "thrown";
    /// <summary>A shimmering ring and rising sparkles on a token (stage 25: a buff or spell put on someone).</summary>
    public const string Aura = "aura";
    /// <summary>A setting's value meaning "no effect" (not the default).</summary>
    public const string None = "none";

    /// <summary>The names the item editor offers, with what each looks like.</summary>
    public static IReadOnlyList<(string Name, string Looks)> Known { get; } =
    [
        (Shot, "a tracer from the shooter to the target"),
        (Arrow, "an arrow from the archer to the target"),
        (Bolt, "a crossbow bolt from the shooter to the target"),
        (Tracer, "a fast streak with a muzzle flash (a firearm)"),
        (Beam, "a ray from the shooter to the target"),
        (Thrown, "a spinning object thrown at the target"),
        (Impact, "a burst on the target"),
        (Explosion, "an expanding blast (its radius)"),
        (MuzzleFlash, "a flash at the shooter"),
        (Heal, "a rising glow"),
        (Aura, "a shimmering ring and sparkles"),
        (Miss, "a puff beside the target"),
        (None, "nothing")
    ];

    /// <summary>
    /// The names that play at one point (a token, an area's middle): the ones an effect template
    /// offers (stage 25), every known name but those that travel from a start to an end, and "none".
    /// </summary>
    public static IReadOnlyList<(string Name, string Looks)> AtAPoint { get; } =
        Known.Where(k => !Travels(k.Name) && k.Name != None).ToList();

    /// <summary>
    /// The names a weapon's or a round's hit effect can be: those that play at a point, and "none". A hit
    /// plays on the target with no start, so one that travels would show nothing (review of stage 25).
    /// </summary>
    public static IReadOnlyList<(string Name, string Looks)> ForImpact { get; } =
        Known.Where(k => !Travels(k.Name)).ToList();

    /// <summary>The message when a hit effect names one that travels.</summary>
    public const string ImpactTravels = "A hit effect plays on the target: pick one that plays at a point (not a shot, beam, arrow, bolt, tracer, thrown object or muzzle flash).";

    /// <summary>Whether an effect is drawn from its start (a shot, an arrow, a bolt, a tracer, a beam, a
    /// thrown object, a muzzle flash): one whose start a viewer doesn't see isn't sent to them
    /// (<see cref="MapEffectVisibility.ForViewer"/>), and one can't play at a single point.</summary>
    public static bool Travels(string? name) => name is Shot or Beam or MuzzleFlash or Arrow or Bolt or Tracer or Thrown;

    private static readonly Regex NamePattern = new("^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.Compiled);
    private static readonly Regex ColorPattern = new("^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$", RegexOptions.Compiled);

    /// <summary>An effect name as the canvas gets it (trimmed, lower case), or null for blank or
    /// anything but letters, digits and dashes (it never reaches the browser).</summary>
    public static string? Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var value = name.Trim().ToLowerInvariant();
        return NamePattern.IsMatch(value) ? value : null;
    }

    /// <summary>A CSS hex color (#rgb or #rrggbb), or null for blank or anything else.</summary>
    public static string? NormalizeColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
            return null;
        var value = color.Trim();
        if (!value.StartsWith('#'))
            value = "#" + value;
        return ColorPattern.IsMatch(value) ? value.ToLowerInvariant() : null;
    }
}

/// <summary>The map effect names a ranged weapon or a round carries (null: the default).</summary>
public interface IMapEffectSettings
{
    string? ShotEffect { get; set; }
    string? ImpactEffect { get; set; }
    string? EffectColor { get; set; }
}

/// <summary>Which effects a shot plays: the round's settings, else the weapon's, else the defaults.</summary>
public static class MapEffectChoice
{
    /// <summary>
    /// The shot a ranged weapon of <paramref name="kind"/> plays when neither it nor its round names
    /// one (stage 25, question 46): an arrow for a bow, a bolt for a crossbow, a tracer for a firearm,
    /// a beam for an energy weapon, a thrown object for a thrown weapon, the plain shot otherwise.
    /// </summary>
    public static string DefaultShot(RangedWeaponKind kind) => kind switch
    {
        RangedWeaponKind.Bow => MapEffectNames.Arrow,
        RangedWeaponKind.Crossbow => MapEffectNames.Bolt,
        RangedWeaponKind.Firearm => MapEffectNames.Tracer,
        RangedWeaponKind.Energy => MapEffectNames.Beam,
        RangedWeaponKind.Thrown => MapEffectNames.Thrown,
        _ => MapEffectNames.Shot
    };

    /// <summary>
    /// The shot and impact effects (null: none, the setting says "none") and the color for a shot
    /// with <paramref name="weapon"/> loaded with <paramref name="ammo"/> (either may be null).
    /// An unset shot is the default for the weapon's <paramref name="kind"/> (<see cref="DefaultShot"/>);
    /// a setting always wins over it. An area round or weapon (<paramref name="area"/>) explodes where
    /// it hits instead of the plain impact unless a setting names one.
    /// </summary>
    public static (string? Shot, string? Impact, string? Color) Ranged(IMapEffectSettings? weapon, IMapEffectSettings? ammo, bool area = false,
        RangedWeaponKind kind = RangedWeaponKind.Unknown)
    {
        var shot = Pick(ammo?.ShotEffect, weapon?.ShotEffect, DefaultShot(kind));
        // A hit effect that travels (stored before saving refused one) would show nothing: it counts as unset
        var impact = Pick(PointOnly(ammo?.ImpactEffect), PointOnly(weapon?.ImpactEffect), area ? MapEffectNames.Explosion : MapEffectNames.Impact);
        var color = MapEffectNames.NormalizeColor(ammo?.EffectColor) ?? MapEffectNames.NormalizeColor(weapon?.EffectColor);
        return (shot, impact, color);
    }

    /// <summary>
    /// What a shot from a ranged weapon with <paramref name="weapon"/>'s settings (its item template
    /// <paramref name="template"/>, for its kind: <see cref="RangedWeaponKinds.Of"/>), loaded with a
    /// round with <paramref name="ammo"/>'s, plays on the map (<see cref="Ranged"/>), with the blast
    /// radius of an area round or weapon (null: none set). <c>AttackOptions</c> takes it when it
    /// builds the attack, as it takes the round's damage modifier.
    /// </summary>
    public static MapShotEffects ForWeapon(ItemTemplate? template, RangedWeaponProperties? weapon, AmmunitionProperties? ammo)
    {
        var area = ammo?.IsAOE == true || weapon?.IsInherentAOE == true;
        var (shot, impact, color) = Ranged(weapon, ammo, area, RangedWeaponKinds.Of(template, weapon, ammo));
        var radius = ammo?.BlastRadius > 0 ? ammo.BlastRadius : weapon?.DefaultBlastRadius > 0 ? weapon.DefaultBlastRadius : 0;
        return new MapShotEffects(shot, impact, color, radius > 0 ? radius : null);
    }

    private static string? PointOnly(string? name) => MapEffectNames.Travels(MapEffectNames.Normalize(name)) ? null : name;

    private static string? Pick(string? first, string? second, string fallback)
    {
        var name = MapEffectNames.Normalize(first) ?? MapEffectNames.Normalize(second) ?? fallback;
        return name == MapEffectNames.None ? null : name;
    }
}

/// <summary>
/// The map effects of a ranged attack, taken when the attack is built
/// (<c>TargetingAttackerData.MapEffects</c>): the shot and impact names (null: none), the color and
/// an area's blast radius in meters.
/// </summary>
public sealed record MapShotEffects(string? Shot, string? Impact, string? Color, double? BlastRadiusMeters);

/// <summary>Who is sent a map effect: the one rule each map view applies for its viewer.</summary>
public static class MapEffectVisibility
{
    /// <summary>
    /// The effect as a viewer of <paramref name="viewSceneId"/> may get it, or null when they may
    /// not see where it happens. A point anchored at a token is seen only if the viewer was sent
    /// that token (<paramref name="shownTokens"/>: a player's view leaves out hidden NPCs, so a
    /// hidden NPC's position never reaches them, and a fogged view only the tokens seen now); a bare
    /// point (a template's middle) when <paramref name="pointVisible"/> says so (<see cref="PointSeenBy"/>:
    /// the viewer's fog; null for a viewer who sees everything), an area when its middle or a point
    /// near its edge is (<paramref name="metersPerSquare"/> turns its radius into squares). An effect
    /// that travels from its start (<see cref="MapEffectNames.Travels"/>: a shot, a beam, a muzzle
    /// flash) whose start isn't seen (a shot from a hidden NPC) isn't sent at all: its impact or miss
    /// still plays at the target. Any other effect between two points keeps only its end. A GM-only effect
    /// (<see cref="MapEffectMessage.GmOnly"/>: an invisible power's) reaches only <paramref name="gm"/>.
    /// </summary>
    public static MapEffectMessage? ForViewer(MapEffectMessage message, int? viewSceneId, IReadOnlySet<Guid> shownTokens,
        Func<double, double, bool>? pointVisible = null, double metersPerSquare = GameRules.DefaultMetersPerSquare, bool gm = false)
    {
        if (viewSceneId != message.SceneId || message.Where is not { } where || message.GmOnly && !gm)
            return null;
        bool Sees(MapEffectPoint p) => p.TokenId is { } id ? shownTokens.Contains(id)
            : pointVisible == null || AreaSeen(p, message.Radius, metersPerSquare, pointVisible);
        if (!Sees(where))
            return null;
        if (message.To != null && message.From is { } from && !Sees(from))
        {
            if (MapEffectNames.Travels(message.Effect))
                return null;
            return new MapEffectMessage
            {
                TableId = message.TableId,
                SceneId = message.SceneId,
                Effect = message.Effect,
                To = message.To,
                Radius = message.Radius,
                Color = message.Color,
                Timestamp = message.Timestamp,
                GmOnly = message.GmOnly
            };
        }
        return message;
    }

    // A bare point is seen, or for an area (an explosion's radius) its middle or any of 8 points
    // just inside its edge: a blast behind a corner still lights the room the viewer is in
    private static bool AreaSeen(MapEffectPoint p, double? radiusMeters, double metersPerSquare, Func<double, double, bool> pointVisible)
    {
        if (pointVisible(p.X, p.Y))
            return true;
        if (radiusMeters is not > 0)
            return false;
        var r = radiusMeters.Value * 0.9 / (metersPerSquare > 0 ? metersPerSquare : GameRules.DefaultMetersPerSquare);
        for (var i = 0; i < 8; i++)
        {
            var a = i * Math.PI / 4;
            if (pointVisible(p.X + Math.Cos(a) * r, p.Y + Math.Sin(a) * r))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a viewer with <paramref name="fog"/> (their <c>SceneView.Fog</c>, stage 5) sees a point
    /// (squares) now: inside one of their eyes' sight polygons, and there lit or within that eye's
    /// darkness radius, as the fog's "visible now" is worked out. Null for a viewer who sees
    /// everything (no fog, or the GM's tint).
    /// </summary>
    public static Func<double, double, bool>? PointSeenBy(SceneFog? fog)
    {
        if (fog == null || fog.Tint)
            return null;
        // Always inside the eye's sight polygon (walls stop sight even in its darkness radius), and
        // then lit or within that radius
        return (x, y) => fog.Eyes.Any(eye => InPolygon(eye.Polygon, x, y)
            && ((x - eye.X) * (x - eye.X) + (y - eye.Y) * (y - eye.Y) <= eye.DarkRadius * eye.DarkRadius
                || fog.IsLitNow(x, y)));
    }

    // Even-odd test against a flat x, y list
    private static bool InPolygon(double[] flat, double x, double y)
    {
        var n = flat.Length / 2;
        if (n < 3)
            return false;
        var inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = flat[2 * i], yi = flat[2 * i + 1], xj = flat[2 * j], yj = flat[2 * j + 1];
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi)
                inside = !inside;
        }
        return inside;
    }
}

/// <summary>
/// Works out and publishes the map effects of things that happen at a table (a resolved targeted
/// exchange; later a trap or an effect template applied: <see cref="PlayOnCharacterAsync"/>), on
/// the table's active scene. Nothing happens without an active scene, the tokens concerned or an
/// <see cref="IMapEffectService"/>. Server-side: it reads the scene and the items directly, and
/// what each viewer gets is decided by their map view (<see cref="MapEffectVisibility"/>).
/// </summary>
public sealed class MapEffectPublisher
{
    private readonly ITableDal _tableDal;
    private readonly ISceneDal _sceneDal;
    private readonly IItemTemplateDal _templates;
    private readonly ICharacterItemDal _items;
    private readonly IMapEffectService? _effects;
    private readonly ILogger<MapEffectPublisher>? _logger;

    public MapEffectPublisher(ITableDal tableDal, ISceneDal sceneDal, IItemTemplateDal templates, ICharacterItemDal items,
        IMapEffectService? effects = null, ILogger<MapEffectPublisher>? logger = null)
    {
        _tableDal = tableDal;
        _sceneDal = sceneDal;
        _templates = templates;
        _items = items;
        _effects = effects;
        _logger = logger;
    }

    /// <summary>Publishes the effects of a resolved exchange (<see cref="ForExchangeAsync"/>).</summary>
    public async Task PublishExchangeAsync(TargetingInteraction interaction)
    {
        if (_effects == null)
            return;
        foreach (var message in await ForExchangeAsync(interaction))
            _effects.Publish(message);
    }

    /// <summary>
    /// The effects of a resolved exchange, in the order they play: a ranged attack's shot from the
    /// attacker to the target (the round's or weapon's, <see cref="MapEffectChoice"/>), then its
    /// impact on a hit or a miss beside the target; a melee hit's impact; a medical success's heal
    /// on the patient. None without an active scene or the target's token; a shot also needs the
    /// attacker's (without it, only the impact or miss plays). A ranged attack's names are the ones
    /// <c>AttackOptions</c> took when it built the attack (<see cref="TargetingAttackerData.MapEffects"/>).
    /// </summary>
    public async Task<IReadOnlyList<MapEffectMessage>> ForExchangeAsync(TargetingInteraction interaction)
    {
        var result = new List<MapEffectMessage>();
        if (interaction.Resolution is not { } resolution)
            return result;
        var scene = await ActiveTokensAsync(interaction.TableId);
        if (scene is not { } s)
            return result;
        var attacker = TokenOf(s.Tokens, interaction.AttackerId);
        var target = TokenOf(s.Tokens, interaction.DefenderId);
        var attack = interaction.AttackerData;

        MapEffectMessage Effect(string name, SceneTokenDto? from, SceneTokenDto? to, double? radius = null, string? color = null) => new()
        {
            TableId = interaction.TableId,
            SceneId = s.SceneId,
            Effect = name,
            From = from == null ? null : new MapEffectPoint(from.X, from.Y, from.Id),
            To = to == null ? null : new MapEffectPoint(to.X, to.Y, to.Id),
            Radius = radius,
            Color = color
        };

        switch (attack.ActionType)
        {
            case TargetingActionType.Medical:
                if (resolution.IsHit && target != null)
                    result.Add(Effect(MapEffectNames.Heal, target, null));
                break;
            case TargetingActionType.RangedAttack:
                if (target == null)
                    break;
                // As taken when the attack was built (the round loaded then); looked up now only
                // for an attack built without them
                var effects = attack.MapEffects ?? await LookUpRangedEffectsAsync(attack);
                var shot = Normalized(effects.Shot);
                var impact = Normalized(effects.Impact);
                var color = MapEffectNames.NormalizeColor(effects.Color);
                // An attacker without a token: no shot, but the target's impact or miss still plays
                if (shot != null && attacker != null)
                    result.Add(Effect(shot, attacker, target, color: color));
                if (resolution.IsHit)
                {
                    if (impact != null)
                    {
                        double? radius = impact == MapEffectNames.Explosion ? BlastRadius(attack, effects) : null;
                        result.Add(Effect(impact, null, target, radius, color));
                    }
                }
                else
                {
                    result.Add(Effect(MapEffectNames.Miss, attacker, target));
                }
                break;
            default:
                if (resolution.IsHit && target != null)
                    result.Add(Effect(MapEffectNames.Impact, null, target));
                break;
        }
        return result;
    }

    /// <summary>
    /// Plays <paramref name="effect"/> on a character's token on the table's active scene (the
    /// hook for effect templates and region triggers, stage 9). Returns what was published, or null
    /// when the name isn't valid, nothing is up or the character has no token there.
    /// </summary>
    public async Task<MapEffectMessage?> PlayOnCharacterAsync(Guid tableId, int characterId, string effect, string? color = null)
    {
        var message = await OnCharacterAsync(tableId, characterId, effect, color);
        if (message != null)
            _effects?.Publish(message);
        return message;
    }

    /// <summary>
    /// What <see cref="PlayOnCharacterAsync"/> would publish (not published): <paramref name="effect"/>
    /// on the character's token on the table's active scene, or null when the name isn't one that
    /// plays at a point (<see cref="MapEffectNames.AtAPoint"/>'s rule: not "none", not one that
    /// travels), nothing is up or the character has no token there.
    /// </summary>
    public async Task<MapEffectMessage?> OnCharacterAsync(Guid tableId, int characterId, string? effect, string? color = null)
    {
        if (PointEffect(effect) is not { } name || await ActiveTokensAsync(tableId) is not { } s)
            return null;
        return AtToken(tableId, s.SceneId, s.Tokens, characterId, name, color);
    }

    // A name that plays at a point (not "none", not one that travels), normalized; null otherwise
    private static string? PointEffect(string? effect) =>
        MapEffectNames.Normalize(effect) is { } name && name != MapEffectNames.None && !MapEffectNames.Travels(name) ? name : null;

    // The message for a point effect at the character's token among the active scene's tokens (null: no token)
    private static MapEffectMessage? AtToken(Guid tableId, int sceneId, IReadOnlyList<SceneTokenDto> tokens, int characterId, string name, string? color) =>
        TokenOf(tokens, characterId) is not { } token ? null : new MapEffectMessage
        {
            TableId = tableId,
            SceneId = sceneId,
            Effect = name,
            From = new MapEffectPoint(token.X, token.Y, token.Id),
            Color = MapEffectNames.NormalizeColor(color)
        };

    /// <summary>
    /// Stage 25: an effect template's map effect (<paramref name="effect"/>, <paramref name="color"/>)
    /// put on a character inside <paramref name="unitOfWork"/>: worked out now (the token where it
    /// stands in the unit) and published once the unit commits (<see cref="IUnitOfWork.AfterCommit"/>;
    /// never when it rolls back). Never fails the change that applied the template: anything going
    /// wrong is logged and nothing plays.
    /// </summary>
    public async Task PlayOnCharacterAfterCommitAsync(IUnitOfWork unitOfWork, Guid tableId, int characterId, string? effect, string? color)
    {
        if (_effects == null || string.IsNullOrWhiteSpace(effect))
            return;
        try
        {
            if (await OnCharacterAsync(tableId, characterId, effect, color) is { } message)
            {
                var effects = _effects;
                unitOfWork.AfterCommit(() => effects.Publish(message));
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The map effect {Effect} for character {CharacterId} at table {TableId} wasn't played", effect, characterId, tableId);
        }
    }

    /// <summary>
    /// As <see cref="PlayOnCharacterAsync"/> for an effect template's map effect put on characters
    /// outside a unit of work (a batch already committed): the table's active scene and its tokens are read
    /// once, and each character's message built from them. Never fails, anything going wrong is logged.
    /// </summary>
    public async Task PlayTemplateEffectAsync(Guid tableId, IEnumerable<int> characterIds, string? effect, string? color)
    {
        if (_effects == null || PointEffect(effect) is not { } name)
            return;
        (int SceneId, IReadOnlyList<SceneTokenDto> Tokens)? scene;
        try
        {
            scene = await ActiveTokensAsync(tableId);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The map effect {Effect} at table {TableId} wasn't played", effect, tableId);
            return;
        }
        if (scene is not { } s)
            return;
        foreach (var characterId in characterIds.Distinct())
        {
            try
            {
                if (AtToken(tableId, s.SceneId, s.Tokens, characterId, name, color) is { } message)
                    _effects.Publish(message);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "The map effect {Effect} for character {CharacterId} at table {TableId} wasn't played", effect, characterId, tableId);
            }
        }
    }

    /// <summary>
    /// A power's area going off (design/POWERS.md "Built (stage 6)"): an explosion over <paramref name="template"/> as the
    /// GM's Play effect places one (<see cref="MapEffectPlayer.BlastOf"/>) on the table's active scene. With
    /// <paramref name="clearOfCaster"/> (a subtle cast, or a caster the players don't see) a cone's or line's explosion
    /// covers only its far half, so it doesn't reach back to the caster at its start. Never fails the cast: anything going
    /// wrong is logged and nothing plays. With <paramref name="gmOnly"/> (an invisible power, Rocky 2026-12-16) only the
    /// GM's map plays it.
    /// </summary>
    public async Task PlayAreaAsync(Guid tableId, MapTemplate template, double metersPerSquare, bool clearOfCaster = false,
        bool gmOnly = false)
    {
        if (_effects == null)
            return;
        try
        {
            if (await ActiveTokensAsync(tableId) is not { } s)
                return;
            var (x, y, radius) = MapEffectPlayer.BlastOf(template, metersPerSquare);
            if (clearOfCaster && template.Kind != MapTemplateKind.Circle)
            {
                // Halfway along it with half its length reaches its start: move it on to the far half's middle instead
                x += (x - template.X) / 2;
                y += (y - template.Y) / 2;
                radius /= 2;
            }
            _effects.Publish(new MapEffectMessage
            {
                TableId = tableId,
                SceneId = s.SceneId,
                Effect = MapEffectNames.Explosion,
                From = new MapEffectPoint(x, y),
                Radius = radius > 0 ? Math.Min(radius, MapEffectPlayer.MaxRadiusMeters) : null,
                GmOnly = gmOnly
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "A power's area at table {TableId} didn't play", tableId);
        }
    }

    /// <summary>
    /// A chain power jumping (design/POWERS.md "Built (stage 6)"): a beam from <paramref name="casterId"/>'s token to the
    /// first of <paramref name="targetIds"/>, then from each to the next, on the table's active scene (a link whose tokens
    /// aren't both there is skipped). Each viewer's map shows only what it may (<see cref="MapEffectVisibility"/>). With
    /// <paramref name="fromCaster"/> false (a subtle cast, or a caster the players don't see) nothing starts at the
    /// caster's token: the beams run between the targets only. Never fails the cast: anything going wrong is logged. With
    /// <paramref name="gmOnly"/> (an invisible power, Rocky 2026-12-16) only the GM's map plays them.
    /// </summary>
    public async Task PlayChainAsync(Guid tableId, int casterId, IReadOnlyList<int> targetIds, bool fromCaster = true,
        bool gmOnly = false)
    {
        if (_effects == null || targetIds.Count == 0)
            return;
        try
        {
            if (await ActiveTokensAsync(tableId) is not { } s)
                return;
            var from = fromCaster ? TokenOf(s.Tokens, casterId) : null;
            foreach (var id in targetIds)
            {
                var to = TokenOf(s.Tokens, id);
                if (from != null && to != null)
                    _effects.Publish(new MapEffectMessage
                    {
                        TableId = tableId,
                        SceneId = s.SceneId,
                        Effect = MapEffectNames.Beam,
                        From = new MapEffectPoint(from.X, from.Y, from.Id),
                        To = new MapEffectPoint(to.X, to.Y, to.Id),
                        GmOnly = gmOnly
                    });
                from = to;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "A chain power at table {TableId} didn't play", tableId);
        }
    }

    // A name as the canvas gets it, "none" as no effect
    private static string? Normalized(string? name) =>
        MapEffectNames.Normalize(name) is { } n && n != MapEffectNames.None ? n : null;

    // An explosion's radius: the attack's blast radius, else the round's or weapon's; a square's
    // worth when none is set
    private static double BlastRadius(TargetingAttackerData attack, MapShotEffects effects) =>
        attack.BlastRadius > 0 ? attack.BlastRadius
        : effects.BlastRadiusMeters is > 0 and var r ? r
        : GameRules.DefaultMetersPerSquare;

    // An attack built without its map effects (by hand, or before they were carried): the
    // weapon's settings and its loaded round's now, as AttackOptions would have taken them
    private async Task<MapShotEffects> LookUpRangedEffectsAsync(TargetingAttackerData attack)
    {
        var (template, weapon, ammo) = await RangedSettingsAsync(attack);
        var effects = MapEffectChoice.ForWeapon(template, weapon, ammo);
        // An attack fired as an area one explodes, as the round or weapon would
        return attack.IsAOE && effects.Impact == MapEffectNames.Impact ? effects with { Impact = MapEffectNames.Explosion } : effects;
    }

    // The weapon's template and ranged settings and its loaded round's (as AttackOptions finds the
    // round: the ammunition template of the loaded ammo type); each null when unknown
    private async Task<(ItemTemplate? Template, RangedWeaponProperties? Weapon, AmmunitionProperties? Ammo)> RangedSettingsAsync(TargetingAttackerData attack)
    {
        ItemTemplate? template = null;
        RangedWeaponProperties? weapon = null;
        AmmunitionProperties? ammo = null;
        if (attack.WeaponTemplateId > 0)
        {
            try
            {
                template = await _templates.GetTemplateAsync(attack.WeaponTemplateId);
                weapon = RangedWeaponProperties.FromJson(template.CustomProperties);
            }
            catch (NotFoundException)
            {
                // The template is gone: the defaults
            }
        }
        if (attack.WeaponItemId != Guid.Empty)
        {
            try
            {
                var state = WeaponAmmoState.FromJson((await _items.GetItemAsync(attack.WeaponItemId)).CustomProperties);
                if (!string.IsNullOrEmpty(state.LoadedAmmoType))
                {
                    ammo = (await _templates.GetTemplatesByTypeAsync(ItemType.Ammunition))
                        .Select(t => AmmunitionProperties.FromJson(t.CustomProperties))
                        .FirstOrDefault(p => p != null && !p.IsContainer
                            && string.Equals(p.AmmoType, state.LoadedAmmoType, StringComparison.OrdinalIgnoreCase));
                }
            }
            catch (NotFoundException)
            {
                // The weapon is gone: its template's
            }
        }
        return (template, weapon, ammo);
    }

    private static SceneTokenDto? TokenOf(IReadOnlyList<SceneTokenDto> tokens, int characterId) =>
        tokens.FirstOrDefault(t => t.Kind == SceneTokenKind.Character && t.CharacterId == characterId);

    // The table's active scene's id and tokens, or null when there is none
    private async Task<(int SceneId, IReadOnlyList<SceneTokenDto> Tokens)?> ActiveTokensAsync(Guid tableId)
    {
        try
        {
            var table = await _tableDal.GetTableAsync(tableId);
            if (table.ActiveSceneId is not { } sceneId)
                return null;
            return (sceneId, await _sceneDal.GetTokensAsync(sceneId));
        }
        catch (NotFoundException)
        {
            return null;
        }
    }
}

/// <summary>
/// The table's GM plays an effect at a point on the active scene (an area template going off:
/// <see cref="MapEffectNames.Explosion"/> at its middle with its radius). Nothing is stored; every
/// map view at the table that may see the point plays it.
/// </summary>
[Serializable]
public class MapEffectPlayer : CommandBase<MapEffectPlayer>
{
    /// <summary>The refusal for an effect name the canvas couldn't be sent.</summary>
    public const string BadName = "That isn't an effect name.";

    /// <summary>The largest radius played, in meters (as an area template's).</summary>
    public const double MaxRadiusMeters = 500;

    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapEffectPlayer), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>
    /// Where an area template goes off, in squares, and its radius in meters: a circle's middle and
    /// radius; a cone's or line's halfway point along it, with half its length.
    /// </summary>
    public static (double X, double Y, double RadiusMeters) BlastOf(MapTemplate template, double metersPerSquare)
    {
        if (template.Kind == MapTemplateKind.Circle)
            return (template.X, template.Y, template.SizeMeters);
        var mps = metersPerSquare > 0 ? metersPerSquare : GameRules.DefaultMetersPerSquare;
        double dx = template.TowardX - template.X, dy = template.TowardY - template.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        (dx, dy) = length < 1e-9 ? (1.0, 0.0) : (dx / length, dy / length);
        var half = template.SizeMeters / 2;
        return (template.X + dx * half / mps, template.Y + dy * half / mps, half);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, string effect, double x, double y, double radiusMeters, string? color,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject(AllowNull = true)] IMapEffectService? effects)
    {
        var name = MapEffectNames.Normalize(effect);
        if (name == null || name == MapEffectNames.None)
            throw new InvalidOperationException(BadName);
        var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
        var (cx, cy) = SceneCommand.Clamp(scene, x, y);
        effects?.Publish(new MapEffectMessage
        {
            TableId = tableId,
            SceneId = scene.Id,
            Effect = name,
            From = new MapEffectPoint(cx, cy),
            Radius = double.IsFinite(radiusMeters) && radiusMeters > 0 ? Math.Min(radiusMeters, MaxRadiusMeters) : null,
            Color = MapEffectNames.NormalizeColor(color)
        });
    }
}
