using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>
/// SQLite implementation of ICharacterItemDal.
/// </summary>
public class CharacterItemDal : ICharacterItemDal
{
    private readonly SqliteDatabase _db;
    private readonly IItemTemplateDal _templateDal;

    public CharacterItemDal(SqliteDatabase db, IItemTemplateDal templateDal)
    {
        _db = db;
        _templateDal = templateDal;
    }

    /// <summary>
    /// Normalizes a CharacterItem loaded from storage for backward compatibility.
    /// - If EquippedSlot == TwoHand: migrates to EquippedSlots=[MainHand,OffHand], EquippedSlot=MainHand.
    /// - If EquippedSlots is empty and IsEquipped and EquippedSlot != None: populates EquippedSlots=[EquippedSlot].
    /// </summary>
#pragma warning disable CS0618 // TwoHand is obsolete but we need it here for migration
    private static void NormalizeItem(CharacterItem item)
    {
        if (item.EquippedSlot == EquipmentSlot.TwoHand)
        {
            item.EquippedSlots = [EquipmentSlot.MainHand, EquipmentSlot.OffHand];
            item.EquippedSlot = EquipmentSlot.MainHand;
            item.IsEquipped = true;
        }
        else if (item.EquippedSlots.Count == 0 && item.IsEquipped && item.EquippedSlot != EquipmentSlot.None)
        {
            item.EquippedSlots = [item.EquippedSlot];
        }
    }
#pragma warning restore CS0618

    public async Task<List<CharacterItem>> GetCharacterItemsAsync(int characterId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json FROM CharacterItems WHERE OwnerCharacterId = @CharacterId";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@CharacterId", characterId);
            using var reader = await command.ExecuteReaderAsync();
            var items = new List<CharacterItem>();
            var templates = new Dictionary<int, ItemTemplate?>();
            while (reader.Read())
            {
                string json = reader.GetString(0);
                var item = JsonSerializer.Deserialize<CharacterItem>(json);
                if (item != null)
                {
                    NormalizeItem(item);
                    await PopulateTemplateAsync(item, templates);
                    items.Add(item);
                }
            }
            return items;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting character items", ex);
        }
    }

    public async Task<List<CharacterItem>> GetEquippedItemsAsync(int characterId)
    {
        var all = await GetCharacterItemsAsync(characterId);
        return all.FindAll(i => i.IsEquipped);
    }

    public async Task<List<CharacterItem>> GetContainerContentsAsync(Guid containerItemId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json FROM CharacterItems";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = await command.ExecuteReaderAsync();
            var items = new List<CharacterItem>();
            var templates = new Dictionary<int, ItemTemplate?>();
            while (reader.Read())
            {
                string json = reader.GetString(0);
                var item = JsonSerializer.Deserialize<CharacterItem>(json);
                if (item != null && item.ContainerItemId == containerItemId)
                {
                    NormalizeItem(item);
                    await PopulateTemplateAsync(item, templates);
                    items.Add(item);
                }
            }
            return items;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting container contents", ex);
        }
    }

    public async Task<CharacterItem> GetItemAsync(Guid id)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json FROM CharacterItems WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id.ToString());
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                throw new NotFoundException($"CharacterItem {id}");
            string json = reader.GetString(0);
            var item = JsonSerializer.Deserialize<CharacterItem>(json);
            if (item == null)
                throw new OperationFailedException($"CharacterItem {id} deserialization failed");
            NormalizeItem(item);
            await PopulateTemplateAsync(item);
            return item;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting item", ex);
        }
    }

    public async Task<CharacterItem> AddItemAsync(CharacterItem item)
    {
        using var connection = _db.Open();
        try
        {
            if (item.Id == Guid.Empty)
                item.Id = Guid.NewGuid();
            item.CreatedAt = DateTime.UtcNow;

            var sql = "INSERT INTO CharacterItems (Id, OwnerCharacterId, Json) VALUES (@Id, @OwnerId, @Json)";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", item.Id.ToString());
            command.Parameters.AddWithValue("@OwnerId", item.OwnerCharacterId);
            command.Parameters.AddWithValue("@Json", Serialize(item));
            await command.ExecuteNonQueryAsync();
            
            await PopulateTemplateAsync(item);
            return item;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error adding item", ex);
        }
    }

    public async Task<CharacterItem> UpdateItemAsync(CharacterItem item)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "UPDATE CharacterItems SET OwnerCharacterId = @OwnerId, Json = @Json WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", item.Id.ToString());
            command.Parameters.AddWithValue("@OwnerId", item.OwnerCharacterId);
            command.Parameters.AddWithValue("@Json", Serialize(item));
            var affected = await command.ExecuteNonQueryAsync();
            if (affected == 0)
                throw new NotFoundException($"CharacterItem {item.Id}");
            
            await PopulateTemplateAsync(item);
            return item;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error updating item", ex);
        }
    }

    public async Task DeleteItemAsync(Guid id)
    {
        try
        {
            // The item's effects go with it; anything inside it (a container) moves to the
            // owner's inventory instead of pointing at a container that no longer exists
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                using var command = connection.CreateCommand("DELETE FROM CharacterItems WHERE Id = @Id");
                command.Parameters.AddWithValue("@Id", id.ToString());
                if (await command.ExecuteNonQueryAsync() == 0)
                    throw new NotFoundException($"CharacterItem {id}");

                using var effects = connection.CreateCommand("DELETE FROM ItemEffects WHERE ItemId = @Id");
                effects.Parameters.AddWithValue("@Id", id.ToString());
                await effects.ExecuteNonQueryAsync();

                using var contents = connection.CreateCommand(
                    "UPDATE CharacterItems SET Json = json_set(Json, '$.ContainerItemId', NULL) " +
                    "WHERE json_extract(Json, '$.ContainerItemId') = @Id");
                contents.Parameters.AddWithValue("@Id", id.ToString());
                await contents.ExecuteNonQueryAsync();
            });
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error deleting item", ex);
        }
    }

    public async Task SetPoolLevelAsync(Guid itemId, string kind, ItemPoolLevel? level)
    {
        if (string.IsNullOrEmpty(kind) || kind.IndexOfAny(['"', '\\']) >= 0)
            throw new ArgumentException("A pool kind can't be empty or hold quotes or backslashes.", nameof(kind));
        try
        {
            using var connection = _db.Open();
            // One pool, set in place (a JSON object keyed by kind)
            using var command = connection.CreateCommand(level == null
                ? "UPDATE CharacterItems SET Json = json_remove(Json, @Path) WHERE Id = @Id"
                : "UPDATE CharacterItems SET Json = json_set(Json, '$.Pools', " +
                  "json_set(COALESCE(json_extract(Json, '$.Pools'), '{}'), @Key, json(@Level))) WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", itemId.ToString());
            command.Parameters.AddWithValue("@Path", $"$.Pools.\"{kind}\"");
            command.Parameters.AddWithValue("@Key", $"$.\"{kind}\"");
            command.Parameters.AddWithValue("@Level", level == null ? DBNull.Value : JsonSerializer.Serialize(level));
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"CharacterItem {itemId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting the item's pool", ex);
        }
    }

    /// <summary>
    /// Stores the item as equipped in <paramref name="slots"/>. Only this item changes: what may be
    /// equipped and what comes off a taken slot are ItemManagementService's rules.
    /// </summary>
    public Task EquipItemAsync(Guid itemId, List<EquipmentSlot> slots) =>
        _db.RunAsync(() => EquipItemCoreAsync(itemId, slots));

    private async Task EquipItemCoreAsync(Guid itemId, List<EquipmentSlot> slots)
    {
        var item = await GetItemAsync(itemId);
        item.IsEquipped = true;
        item.EquippedSlots = slots;
        item.EquippedSlot = slots.Count > 0 ? slots[0] : EquipmentSlot.None;
        await UpdateItemAsync(item);
    }

    public async Task UnequipItemAsync(Guid itemId)
    {
        var item = await GetItemAsync(itemId);
        item.IsEquipped = false;
        item.EquippedSlot = EquipmentSlot.None;
        item.EquippedSlots = [];
        await UpdateItemAsync(item);
    }

    /// <summary>
    /// Stores the item as inside <paramref name="containerItemId"/> (null: loose in the inventory).
    /// An item put in a container is stored as no longer equipped. Which containers take which items
    /// is ItemManagementService's rule.
    /// </summary>
    public Task MoveToContainerAsync(Guid itemId, Guid? containerItemId) =>
        _db.RunAsync(() => MoveToContainerCoreAsync(itemId, containerItemId));

    private async Task MoveToContainerCoreAsync(Guid itemId, Guid? containerItemId)
    {
        var item = await GetItemAsync(itemId);
        if (containerItemId.HasValue)
        {
            // Inside a container isn't equipped (the caller has taken it off, with its effects)
            item.IsEquipped = false;
            item.EquippedSlot = EquipmentSlot.None;
            item.EquippedSlots = [];
        }
        item.ContainerItemId = containerItemId;
        await UpdateItemAsync(item);
    }

    public async Task<List<CharacterItem>> GetEquippedItemsWithTemplatesAsync(int characterId)
    {
        var items = await GetEquippedItemsAsync(characterId);
        // Filter to only items that have valid templates
        return items.Where(i => i.Template != null).ToList();
    }

    /// <summary>
    /// The item's row JSON without its loaded template: the template is read fresh on every load
    /// (PopulateTemplateAsync), and an enchanted item's effective template must not leak into a stored
    /// row (design/POWERS.md "Built (stage 9)"). The in-memory item keeps its template.
    /// </summary>
    private static string Serialize(CharacterItem item)
    {
        var template = item.Template;
        item.Template = null;
        try
        {
            return JsonSerializer.Serialize(item);
        }
        finally
        {
            item.Template = template;
        }
    }

    /// <param name="loaded">
    /// Templates already read for this result (a list of items reads each template once; the items
    /// share it), or null for a single item.
    /// </param>
    private async Task PopulateTemplateAsync(CharacterItem item, Dictionary<int, ItemTemplate?>? loaded = null)
    {
        if (loaded != null && loaded.TryGetValue(item.ItemTemplateId, out var known))
        {
            // An enchanted item plays as if its template had the enchantment's effect and pool (design/
            // POWERS.md "Built (stage 9)"): its own clone, the shared template untouched
            item.Template = ItemEnchantmentTemplates.Apply(item, known);
            return;
        }
        try
        {
            item.Template = await _templateDal.GetTemplateAsync(item.ItemTemplateId);
        }
        catch (NotFoundException)
        {
            // Template not found, leave as null
            item.Template = null;
        }
        if (loaded != null)
            loaded[item.ItemTemplateId] = item.Template;
        item.Template = ItemEnchantmentTemplates.Apply(item, item.Template);
    }
}
