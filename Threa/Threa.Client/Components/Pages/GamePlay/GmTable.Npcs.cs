using GameMechanics.Batch;
using GameMechanics.Messaging;
using Microsoft.Extensions.Logging;
using Threa.Client.Components.Shared;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The GM table's NPCs and selection: spawning from a template, revealing a hidden NPC, and the
/// multi-selection the batch actions work on.
/// </summary>
public partial class GmTable
{
    // NPC spawn modal state
    private bool showNpcSpawnModal;
    private GameMechanics.NpcTemplateInfo? spawnTemplate;
    private string spawnAutoName = "";
    private IEnumerable<GameMechanics.NpcTemplateInfo>? availableTemplates;
    private bool showTemplateSelector;

    // Selection state for batch operations
    private HashSet<int> selectedCharacterIds = new();

    // Changed on each open and close of the picker: a load that finishes after it was closed or
    // reopened is ignored
    private int templateLoad;

    private async Task ShowTemplateSelector()
    {
        // Loaded on each open: the table's theme may have changed, and templates may have been
        // created since (null shows the picker's spinner)
        var load = ++templateLoad;
        availableTemplates = null;
        showTemplateSelector = true;
        try
        {
            var list = await templateListPortal.FetchAsync();
            if (load != templateLoad) return;
            // Filter templates by the table's theme so fantasy tables only show fantasy templates
            var theme = table?.Theme ?? "fantasy";
            availableTemplates = list.Where(t => t.Setting == theme).ToList();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Loading NPC templates failed at table {TableId}", TableId);
            if (load != templateLoad) return;
            errorMessage = $"Failed to load templates: {UserErrors.Describe(ex)}";
            showTemplateSelector = false;
        }
    }

    private void CloseTemplateSelector()
    {
        templateLoad++;
        showTemplateSelector = false;
    }

    private void SelectTemplate(GameMechanics.NpcTemplateInfo template)
    {
        spawnTemplate = template;
        spawnAutoName = NamingService.GenerateName(template.Id, template.Name);
        showTemplateSelector = false;
        showNpcSpawnModal = true;
    }

    private void CloseNpcSpawnModal()
    {
        showNpcSpawnModal = false;
        spawnTemplate = null;
    }

    private async Task HandleNpcSpawn(NpcSpawnModal.NpcSpawnRequest request)
    {
        if (table == null) return;

        try
        {
            // Update prefix memory if name was customized
            NamingService.UpdatePrefixFromName(request.TemplateId, request.Name);

            // Execute spawn
            var spawner = spawnerPortal.Create();
            spawner.TemplateId = request.TemplateId;
            spawner.TableId = table.Id;
            spawner.Name = request.Name;
            spawner.Disposition = request.Disposition;
            spawner.SessionNotes = request.SessionNotes;
            spawner = await spawnerPortal.ExecuteAsync(spawner);

            if (spawner.Success)
            {
                AddLogEntry($"Spawned NPC: {request.Name}", ActivityCategory.Player);
                CloseNpcSpawnModal();

                // Refresh character list to show new NPC
                await RefreshCharacterListAsync();
                StateHasChanged();
            }
            else
            {
                errorMessage = spawner.ErrorMessage ?? "Failed to spawn NPC";
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Spawning an NPC failed at table {TableId}", TableId);
            errorMessage = $"Error spawning NPC: {UserErrors.Describe(ex)}";
        }
    }

    private async Task RevealNpc(GameMechanics.GamePlay.TableCharacterInfo npc)
    {
        try
        {
            await visibilityPortal.ExecuteAsync(table!.Id, npc.CharacterId, true);

            // Activity log announcement - visible to players
            // Per CONTEXT.md: "[NPC Name] appears!" (name only, no disposition)
            AddLogEntry($"{npc.CharacterName} appears!", ActivityCategory.Announcement);

            // Publish update for real-time sync
            await TimeEventPublisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = npc.CharacterId,
                UpdateType = CharacterUpdateType.General,
                CampaignId = table!.Id.ToString(),
                Description = $"{npc.CharacterName} revealed to players"
            });

            await RefreshCharacterListAsync();
            StateHasChanged();
        }
        catch (Exception ex)
        {
            errorMessage = $"Failed to reveal NPC: {UserErrors.Describe(ex)}";
        }
    }

    /// <summary>
    /// Switches who runs an NPC (the table's NPC agent or the GM), saved at once like the visibility
    /// toggle (design/NPC_AGENT_MCP.md "NPC generation").
    /// </summary>
    private async Task ToggleNpcAgentRun(GameMechanics.GamePlay.TableCharacterInfo npc)
    {
        try
        {
            await agentRunPortal.ExecuteAsync(table!.Id, npc.CharacterId, !npc.AgentControlled);
            // Other GM views and the NPC agent's turn watcher pick the change up from this
            await TimeEventPublisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = npc.CharacterId,
                UpdateType = CharacterUpdateType.General,
                CampaignId = table!.Id.ToString(),
                Description = $"{npc.CharacterName} now run by the {(npc.AgentControlled ? "GM" : "NPC agent")}"
            });
            await RefreshCharacterListAsync();
            StateHasChanged();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Switching who runs NPC {CharacterId} failed at table {TableId}", npc.CharacterId, TableId);
            errorMessage = $"Failed to change who runs {npc.CharacterName}: {UserErrors.Describe(ex)}";
        }
    }

    // Multi-selection methods for batch operations
    private void ToggleSelection(int characterId)
    {
        if (!selectedCharacterIds.Add(characterId))
        {
            // Already existed, so remove it (toggle off)
            selectedCharacterIds.Remove(characterId);
        }
        StateHasChanged();
    }

    private void DeselectAll()
    {
        selectedCharacterIds.Clear();
        StateHasChanged();
    }

    private void HandleKeyDown(Microsoft.AspNetCore.Components.Web.KeyboardEventArgs e)
    {
        if (e.Key == "Escape" && selectedCharacterIds.Count > 0)
        {
            DeselectAll();
        }
    }

    private void SelectAllInSection(IEnumerable<GameMechanics.GamePlay.TableCharacterInfo> characters)
    {
        foreach (var c in characters)
            selectedCharacterIds.Add(c.CharacterId);
        StateHasChanged();
    }

    private void DeselectAllInSection(IEnumerable<GameMechanics.GamePlay.TableCharacterInfo> characters)
    {
        foreach (var c in characters)
            selectedCharacterIds.Remove(c.CharacterId);
        StateHasChanged();
    }

    // Batch action result handler - manages selection cleanup after batch operations
    private async Task HandleBatchActionCompleted(BatchActionResult result)
    {
        switch (result.ActionType)
        {
            case BatchActionType.Visibility:
                // Visibility: keep selection intact (GM may chain actions)
                break;

            case BatchActionType.Dismiss:
                // Dismiss: remove only dismissed NPC IDs from selection
                foreach (var successId in result.SuccessIds)
                {
                    selectedCharacterIds.Remove(successId);
                }
                break;

            case BatchActionType.EffectAdd:
            case BatchActionType.EffectRemove:
                // Effects: keep selection intact (GM may want to apply multiple effects)
                break;

            default:
                // Damage/Healing: clear all on full success, remove succeeded on partial
                if (result.AllSucceeded)
                {
                    selectedCharacterIds.Clear();
                }
                else if (result.HasFailures && result.SuccessIds.Count > 0)
                {
                    foreach (var successId in result.SuccessIds)
                    {
                        selectedCharacterIds.Remove(successId);
                    }
                }
                break;
        }

        // Refresh character list to show updated state (health, visibility, or removed NPCs)
        await RefreshCharacterListAsync();
        StateHasChanged();
    }
}
