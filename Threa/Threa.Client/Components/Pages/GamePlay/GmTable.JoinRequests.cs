using System.Security.Claims;
using GameMechanics.Messaging;
using Microsoft.Extensions.Logging;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>The GM table's pending join requests: look at a character, approve or deny.</summary>
public partial class GmTable
{
    private IEnumerable<GameMechanics.GamePlay.JoinRequestInfo>? pendingRequests;
    private int? expandedCharacterId;
    private GameMechanics.CharacterEdit? expandedCharacter;
    private bool isProcessingRequest;

    private async Task LoadPendingRequests()
    {
        try
        {
            var list = await joinRequestListPortal.FetchAsync(TableId);
            pendingRequests = list.AsEnumerable();
        }
        catch
        {
            pendingRequests = Enumerable.Empty<GameMechanics.GamePlay.JoinRequestInfo>();
        }
    }

    private async Task ToggleCharacterDetails(int characterId)
    {
        if (expandedCharacterId == characterId)
        {
            expandedCharacterId = null;
            expandedCharacter = null;
        }
        else
        {
            expandedCharacterId = characterId;
            try
            {
                // (Its setting is the table's theme: the join paths and the theme change keep it so)
                expandedCharacter = await characterPortal.FetchAsync(characterId);
            }
            catch
            {
                expandedCharacter = null;
            }
        }
    }

    private Task ApproveRequest(Guid requestId) => ProcessRequestAsync(requestId, approve: true);

    private Task DenyRequest(Guid requestId) => ProcessRequestAsync(requestId, approve: false);

    private async Task ProcessRequestAsync(Guid requestId, bool approve)
    {
        if (table == null) return;
        isProcessingRequest = true;

        try
        {
            bool done;
            try
            {
                var gameMasterId = GetCurrentUserId();
                var result = await processorPortal.ExecuteAsync(requestId, approve, gameMasterId);
                done = result.Success;
                if (done)
                    AddLogEntry($"{(approve ? "Approved" : "Denied")} join request for {result.CharacterName}", ActivityCategory.Player);
                else
                    errorMessage = result.ErrorMessage;
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Processing join request {RequestId} failed at table {TableId}", requestId, TableId);
                errorMessage = $"Failed to {(approve ? "approve" : "deny")}: {UserErrors.Describe(ex)}";
                done = false;
            }

            // Done: reloading what the page shows can't make it look failed (neither reload throws)
            if (done)
            {
                await LoadPendingRequests();
                if (approve)
                    await RefreshCharacterListAsync();
            }
        }
        finally
        {
            isProcessingRequest = false;
            if (approve)
            {
                expandedCharacterId = null;
                expandedCharacter = null;
            }
        }
    }

    private int GetCurrentUserId()
    {
        return int.Parse(applicationContext.Principal.Claims
            .First(c => c.Type == ClaimTypes.NameIdentifier).Value);
    }
}
