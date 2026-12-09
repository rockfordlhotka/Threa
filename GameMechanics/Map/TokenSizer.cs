using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// The table's game master sizes a character's token by hand, or gives it back its species' size (design/BATTLE_MAP.md
/// "Built (stage 20)"; Rocky 2026-12-08: "the GM can still size one token"). A character token's footprint is its
/// species' (<see cref="MapTokenSize"/>) until the GM sizes it; a size is kept within
/// <see cref="ObjectTokenSpec.MinSizeMeters"/> and <see cref="ObjectTokenSpec.MaxSizeMeters"/>, and null puts it back to
/// the species' (the stored size 0, "not set"). Object tokens are sized with <see cref="ObjectTokenEditor"/>. Any of the
/// table's scenes; the map views redraw (<see cref="MapUpdateKind.TokensChanged"/>).
/// </summary>
[Serializable]
public class TokenSizer : CommandBase<TokenSizer>
{
    public const string NotACharacter = "Objects are sized in the Layers tool's object panel.";

    /// <summary>A size that isn't a number of meters (infinity, NaN): refused, not read as "back to the species' size".</summary>
    public const string NotASize = "The size must be a number of meters.";

    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenSizer), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<double> SizeMetersProperty = RegisterProperty<double>(nameof(SizeMeters));
    /// <summary>The token's footprint afterwards, in meters (its species' when given back).</summary>
    public double SizeMeters
    {
        get => ReadProperty(SizeMetersProperty);
        private set => LoadProperty(SizeMetersProperty, value);
    }

    /// <summary>
    /// The size the GM gives it, kept within bounds; null: its species' size (0, "not set"). A size that isn't a
    /// finite number is refused (<see cref="NotASize"/>).
    /// </summary>
    public static double Stored(double? sizeMeters) => sizeMeters switch
    {
        null => 0,
        { } meters when double.IsFinite(meters) =>
            Math.Round(Math.Clamp(meters, ObjectTokenSpec.MinSizeMeters, ObjectTokenSpec.MaxSizeMeters), 3),
        _ => throw new InvalidOperationException(NotASize)
    };

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid tokenId, double? sizeMeters,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var stored = Stored(sizeMeters);
        var (sceneId, footprint) = await unitOfWork.RunAsync(async () =>
        {
            var token = await sceneDal.GetTokenAsync(tokenId) ?? throw new InvalidOperationException(SceneMessages.TokenGone);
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
            if (token.Kind != SceneTokenKind.Character)
                throw new InvalidOperationException(NotACharacter);
            await sceneDal.SetTokenSizeAsync(token.Id, stored);
            token.SizeMeters = stored;
            return (scene.Id, MapTokenSize.Meters(token));
        });
        SizeMeters = footprint;
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
    }
}
