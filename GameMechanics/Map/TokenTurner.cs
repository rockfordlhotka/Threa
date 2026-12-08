using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Facing (design/BATTLE_MAP.md "Lighting", "Facing (stage 13)"; MOVEMENT.md "Free Positioning"): a
// token's Rotation is the way it faces. Turning is free (no action, never metered) and does nothing
// in the rules; it only aims the cones of the lights a character carries (stage 14) and of its far sight
// (design/BATTLE_MAP.md "Far sight": binoculars, a spyglass).

/// <summary>
/// Facing in one place: a token's <see cref="SceneTokenDto.Rotation"/> is degrees clockwise from up
/// the map (north), 0 to 360, the same way as a bearing (<see cref="NpcMapQueries.Bearing"/>) and a
/// document light's rotation. Stage 14 reads a character token's facing with <see cref="Of"/> and aims
/// a carried light's cone with <see cref="ConeDirection"/>.
/// </summary>
public static class MapFacing
{
    /// <summary>Degrees in [0, 360) (a value that isn't a number faces north).</summary>
    public static double Normalize(double degrees)
    {
        if (!double.IsFinite(degrees))
            return 0;
        var d = degrees % 360;
        if (d < 0)
            d += 360;
        // A value a hair under 360 rounds to 360 on the way out: keep it 0
        return d >= 360 - 1e-9 ? 0 : d;
    }

    /// <summary>The way a token faces, degrees clockwise from north (up the map), 0 to 360.</summary>
    public static double Of(SceneTokenDto token) => Normalize(token.Rotation);

    /// <summary>
    /// The direction of a cone carried by a token facing <paramref name="facing"/> and pointing
    /// <paramref name="relativeDegrees"/> from it (0: straight ahead), in the geometry's convention
    /// (<see cref="MapLight.RotationDegrees"/>: degrees from +X, clockwise on the map as y grows down).
    /// </summary>
    public static double ConeDirection(double facing, double relativeDegrees = 0) =>
        Normalize(facing + relativeDegrees - 90);

    /// <summary>Whole degrees, 0 to 359, for agents and labels.</summary>
    public static int Whole(double degrees) => (int)Math.Round(Normalize(degrees)) % 360;

    /// <summary>
    /// A facing an agent or a person gives: degrees ("90", "-45") or a compass point (N, NE, E, SE,
    /// S, SW, W, NW, or north, north-east...). Null when it isn't one.
    /// </summary>
    public static double? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = text.Trim();
        if (double.TryParse(t.TrimEnd('°'), NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees))
            return double.IsFinite(degrees) ? Normalize(degrees) : null;
        return t.Replace("-", "").Replace(" ", "").ToLowerInvariant() switch
        {
            "n" or "north" or "up" => 0,
            "ne" or "northeast" => 45,
            "e" or "east" or "right" => 90,
            "se" or "southeast" => 135,
            "s" or "south" or "down" => 180,
            "sw" or "southwest" => 225,
            "w" or "west" or "left" => 270,
            "nw" or "northwest" => 315,
            _ => null
        };
    }
}

/// <summary>
/// Turns a token to face a way (design/BATTLE_MAP.md "Facing (stage 13)"): a player turns their own
/// character's token, the game master any token (an object token's rotation aims its light), the
/// table's NPC agent its NPCs' (the same rights as moving, <see cref="AccessChecks.CanMoveTokenAsync"/>).
/// Free: no action, never metered, in combat or out. Refused while the GM has locked tokens (the GM
/// still turns them), and a player turns tokens only on the table's active scene; in combat a character
/// who can't act (dead, passed out) isn't turned by its player or agent (the GM can). Publishes
/// <see cref="MapUpdateKind.TokenTurned"/>, or <see cref="MapUpdateKind.TokensChanged"/> for a token
/// that carries a light (its cone turns with it: every view fetches its light again; stage 14: a
/// character's carried light too, and a hidden carrier's turn names no token).
/// <see cref="Rotation"/> is where it faces afterwards.
/// </summary>
[Serializable]
public class TokenTurner : CommandBase<TokenTurner>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenTurner), new TokenMoveRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    public static readonly PropertyInfo<double> RotationProperty = RegisterProperty<double>(nameof(Rotation));
    /// <summary>The way the token faces now, degrees clockwise from north (up the map), 0 to 360.</summary>
    public double Rotation
    {
        get => ReadProperty(RotationProperty);
        private set => LoadProperty(RotationProperty, value);
    }

    public static readonly PropertyInfo<bool> TurnedProperty = RegisterProperty<bool>(nameof(Turned));
    /// <summary>Whether the facing changed (turning to where it already faces changes nothing).</summary>
    public bool Turned
    {
        get => ReadProperty(TurnedProperty);
        private set => LoadProperty(TurnedProperty, value);
    }

    /// <summary>Turns token <paramref name="tokenId"/> to face <paramref name="degrees"/> (clockwise from north).</summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid tokenId, double degrees,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject] ApplicationContext applicationContext,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        if (!double.IsFinite(degrees))
            throw new ArgumentException("A facing is a number of degrees.", nameof(degrees));
        var facing = MapFacing.Normalize(degrees);
        var isGm = await AccessChecks.IsTableGameMasterAsync(applicationContext, tableId);
        var lit = false;
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            var token = await sceneDal.GetTokenAsync(tokenId)
                ?? throw new InvalidOperationException(SceneMessages.TokenGone);
            SceneDto scene;
            try
            {
                scene = await sceneDal.GetSceneAsync(token.SceneId);
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException(SceneMessages.TokenGone);
            }
            if (scene.TableId != tableId)
                throw new InvalidOperationException(SceneMessages.TokenGone);
            var table = await tableDal.GetTableAsync(tableId);
            if (!isGm)
            {
                // As a move: a player turns tokens on the map that's up, and not while locked
                if (table.ActiveSceneId != scene.Id)
                    throw new InvalidOperationException(SceneMessages.SceneNotUp);
                if (scene.TokensLocked)
                    throw new InvalidOperationException(SceneMessages.TokensLocked);
                if (table.IsInCombat && token.Character is { } who && MapMovement.CannotActReason(who) is { } cannotAct)
                    throw new InvalidOperationException($"{cannotAct}: the token can't be turned this round (the GM can turn it).");
            }
            // An object's own light, or a character's carried one (stage 14: aimed by its facing); a far sight's
            // cone turns with its viewer too (design/BATTLE_MAP.md "Far sight") where it changes what is seen
            // (through a scene's visibility, or gathering light), and only a party member's: an NPC's changes no player's
            // view (its own look is keyed by it); in clear air turning it changes nothing shown
            lit = token.Light != null || CarriedLights.Any(token)
                || SceneVisibility.IsPartyToken(token) && MapSenses.Of(token).FarSight.Any(f => !f.AllRound && f.ChangesSight(SceneVisibility.VisibilityOf(scene)));
            if (Math.Abs(MapFacing.Normalize(token.Rotation) - facing) < 1e-9)
            {
                Rotation = facing;
                Turned = false;
                return (int?)null;
            }
            await sceneDal.TurnTokenAsync(tokenId, facing);
            Rotation = facing;
            Turned = true;
            return (int?)scene.Id;
        });
        if (sceneId == null)
            return;
        // A token carrying a light (or a far sight) turns its cone: the views fetch their lights and sight again
        SceneCommand.Publish(updates, lit
            ? new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId }
            : new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokenTurned, SceneId = sceneId, TokenId = tokenId, Rotation = facing });
    }
}
