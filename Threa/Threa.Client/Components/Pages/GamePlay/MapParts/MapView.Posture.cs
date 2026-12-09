using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics;
using GameMechanics.Map;
using Microsoft.JSInterop;
using Threa.Dal.Dto;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay.MapParts;

// Prone and crouching (design/BATTLE_MAP.md "Prone and crouching (stage 21)"): the canvas's C / Z keys on the selected
// token and the toolbar's buttons for the viewer's own tokens call SetPostureAsync; TokenPostureSetter stores it and
// every view fetches again (TokensChanged). Standing up from prone in combat is an action: the first call says so and
// the stand-up offer asks the cost, then pays and stands up in one command (the Play page's character reloads through
// its owner).
public partial class MapView
{
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<TokenPostureSetter> PosturePortal { get; set; } = default!;

    // Standing up from prone in combat, offered: the token, what it gets up into, and the first answer
    private sealed record StandUpOffer(Guid TokenId, TokenPosture Posture, TokenPostureSetter Result);
    private StandUpOffer? standUpOffer;
    private bool standUpBusy;

    /// <summary>The module: C or Z on a selected token this viewer may move (stage 21).</summary>
    [JSInvokable]
    public Task SetPosture(string tokenId, string posture) =>
        Guid.TryParse(tokenId, out var id) && Enum.TryParse<TokenPosture>(posture, ignoreCase: true, out var chosen) && Enum.IsDefined(chosen)
            ? SetPostureAsync(id, chosen)
            : Task.CompletedTask;

    /// <summary>Sets a token's posture; standing up from prone in combat asks for the action's cost first.</summary>
    private async Task SetPostureAsync(Guid tokenId, TokenPosture posture)
    {
        standUpOffer = null;
        notice = null;
        // A refusal from an earlier try isn't this one's
        actionError = null;
        try
        {
            var set = await PosturePortal.ExecuteAsync(TableId, tokenId, posture);
            if (set.ActionNeeded)
                standUpOffer = new StandUpOffer(tokenId, posture, set);
            // Otherwise every view (this one too) shows it from the update
        }
        catch (Exception ex)
        {
            actionError = $"The posture wasn't changed: {UserErrors.Describe(ex)}";
        }
        StateHasChanged();
    }

    // Stands up, paid on the stored character, in one command; the Play page's character reloads through its owner
    private async Task StandUpAsync(ActionCostType costType)
    {
        if (standUpOffer is not { } offer)
            return;
        actionError = null;
        standUpBusy = true;
        var error = await CharacterSaving.RunCommandAsync(Owner, () =>
            PosturePortal.ExecuteAsync(TableId, offer.TokenId, offer.Posture, costType));
        standUpBusy = false;
        standUpOffer = null;
        if (error != null)
            actionError = $"Didn't stand up: {UserErrors.Describe(error)}";
        StateHasChanged();
    }

    private static readonly (TokenPosture Posture, string Label, string Title)[] Postures =
    [
        (TokenPosture.Standing, "Stand", "Standing (from prone: an action in combat)"),
        (TokenPosture.Crouching, "Crouch", "Crouching: +2 TV against ranged attacks (free; from prone: an action in combat)"),
        (TokenPosture.Prone, "Prone", "Prone: +2 TV against ranged attacks; crawls 1 m a round, no sprint (free)")
    ];
}
