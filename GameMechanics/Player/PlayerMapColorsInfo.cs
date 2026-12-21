using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.Player;

/// <summary>
/// The caller's own battle map colours (design/NPC_DISPOSITION.md "The map"), read by the map
/// canvas for the caller's own view only: fetched by the player id, which must be the caller's
/// own (an NPC agent has none and gets the defaults). The GM is a player too, so the GM's own
/// settings apply on the GM table's map. A null property is the default colour.
/// </summary>
[Serializable]
public class PlayerMapColorsInfo : ReadOnlyBase<PlayerMapColorsInfo>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PlayerMapColorsInfo), new GameMechanics.Security.IsCallerRule(Csla.Rules.AuthorizationActions.GetObject, 0));
    }

    public static readonly PropertyInfo<string?> PlayerCharacterProperty = RegisterProperty<string?>(nameof(PlayerCharacter));
    /// <summary>A player character's ring colour (#rrggbb), null for the default.</summary>
    public string? PlayerCharacter
    {
        get => GetProperty(PlayerCharacterProperty);
        private set => LoadProperty(PlayerCharacterProperty, value);
    }

    public static readonly PropertyInfo<string?> MineProperty = RegisterProperty<string?>(nameof(Mine));
    /// <summary>The viewer's own tokens' ring colour (#rrggbb), null for the default.</summary>
    public string? Mine
    {
        get => GetProperty(MineProperty);
        private set => LoadProperty(MineProperty, value);
    }

    public static readonly PropertyInfo<string?> HostileProperty = RegisterProperty<string?>(nameof(Hostile));
    /// <summary>A hostile NPC's ring colour (#rrggbb), null for the default.</summary>
    public string? Hostile
    {
        get => GetProperty(HostileProperty);
        private set => LoadProperty(HostileProperty, value);
    }

    public static readonly PropertyInfo<string?> NeutralProperty = RegisterProperty<string?>(nameof(Neutral));
    /// <summary>A neutral NPC's ring colour (#rrggbb), null for the default.</summary>
    public string? Neutral
    {
        get => GetProperty(NeutralProperty);
        private set => LoadProperty(NeutralProperty, value);
    }

    public static readonly PropertyInfo<string?> FriendlyProperty = RegisterProperty<string?>(nameof(Friendly));
    /// <summary>A friendly NPC's ring colour (#rrggbb), null for the default.</summary>
    public string? Friendly
    {
        get => GetProperty(FriendlyProperty);
        private set => LoadProperty(FriendlyProperty, value);
    }

    [Fetch]
    private async Task FetchAsync(int playerId, [Inject] IPlayerDal dal)
    {
        var data = await dal.GetPlayerAsync(playerId)
            ?? throw new InvalidOperationException($"Player {playerId} not found");
        var colors = data.MapColors;

        PlayerCharacter = colors?.PlayerCharacter;
        Mine = colors?.Mine;
        Hostile = colors?.Hostile;
        Neutral = colors?.Neutral;
        Friendly = colors?.Friendly;
    }
}
