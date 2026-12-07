using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>The caller's maps (a game master's library), by name.</summary>
[Serializable]
public class MapList : ReadOnlyListBase<MapList, MapInfo>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapList), new IsStaffRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    [Fetch]
    private async Task FetchAsync([Inject] IMapDal dal, [Inject] IChildDataPortal<MapInfo> childPortal, [Inject] ApplicationContext applicationContext)
    {
        var me = ThreaPrincipal.PlayerId(applicationContext.User)
            ?? throw new InvalidOperationException("User not authenticated");
        var maps = await dal.GetMapsByOwnerAsync(me);
        using (LoadListMode)
        {
            foreach (var map in maps)
                Add(childPortal.FetchChild(map));
        }
    }
}

/// <summary>A map in <see cref="MapList"/>.</summary>
[Serializable]
public class MapInfo : ReadOnlyBase<MapInfo>
{
    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    public int Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<string?> NameProperty = RegisterProperty<string?>(nameof(Name));
    public string? Name
    {
        get => GetProperty(NameProperty);
        private set => LoadProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<int> WidthSquaresProperty = RegisterProperty<int>(nameof(WidthSquares));
    public int WidthSquares
    {
        get => GetProperty(WidthSquaresProperty);
        private set => LoadProperty(WidthSquaresProperty, value);
    }

    public static readonly PropertyInfo<int> HeightSquaresProperty = RegisterProperty<int>(nameof(HeightSquares));
    public int HeightSquares
    {
        get => GetProperty(HeightSquaresProperty);
        private set => LoadProperty(HeightSquaresProperty, value);
    }

    public static readonly PropertyInfo<DateTime> UpdatedAtProperty = RegisterProperty<DateTime>(nameof(UpdatedAt));
    public DateTime UpdatedAt
    {
        get => GetProperty(UpdatedAtProperty);
        private set => LoadProperty(UpdatedAtProperty, value);
    }

    [FetchChild]
    private void Fetch(MapSummaryDto map)
    {
        Id = map.Id;
        Name = map.Name;
        WidthSquares = map.WidthSquares;
        HeightSquares = map.HeightSquares;
        UpdatedAt = map.UpdatedAt;
    }
}
