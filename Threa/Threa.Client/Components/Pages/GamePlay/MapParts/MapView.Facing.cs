using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Map;
using GameMechanics.Messaging;
using Microsoft.JSInterop;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay.MapParts;

// Facing (design/BATTLE_MAP.md "Facing (stage 13)"): the canvas turns a token the viewer may move
// (its turn handle, or Q / E) and calls TurnToken once the turn ends; TokenTurner stores it and every
// view that was sent the token turns it (MapUpdateKind.TokenTurned, applied like TokenMoved).
public partial class MapView
{
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<TokenTurner> TurnerPortal { get; set; } = default!;

    /// <summary>The module: a token this viewer may move was turned to face <paramref name="degrees"/> (clockwise from north).</summary>
    [JSInvokable]
    public async Task TurnToken(string tokenId, double degrees)
    {
        if (!Guid.TryParse(tokenId, out var id))
            return;
        try
        {
            // Every view (this one too) turns it from the update
            await TurnerPortal.ExecuteAsync(TableId, id, degrees);
        }
        catch (Exception ex)
        {
            actionError = $"The token wasn't turned: {UserErrors.Describe(ex)}";
            // Back to the way it faces as stored
            await ReloadAsync();
        }
    }

    /// <summary>A token turned (stage 13): only a token this viewer was sent, on the scene it shows.</summary>
    private async Task OnTokenTurnedAsync(MapUpdateMessage message)
    {
        // A fetch already under way may have read the token before the turn: its tokens would turn it
        // back on screen when pushed, so fetch once more after it (the single-flight reload's loop)
        if (reloading)
            reloadAgain = true;
        if (message.TokenId is not { } tokenId || message.SceneId != view?.SceneId || !shownTokens.Contains(tokenId))
            return;
        if (map != null)
            await map.InvokeVoidAsync("turnToken", tokenId, message.Rotation);
        else
            // No canvas yet: the view it will be given first must have the turn (fetched again;
            // the canvas pushes whichever view is current when it starts)
            await ReloadAsync();
    }
}
