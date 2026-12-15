using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using Csla.Core;
using Csla.Serialization.Mobile;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// A character's items as stored now, each with its template, for the inventory and combat
/// screens. Readable by whoever may read the character (see GameMechanics.Security.AccessChecks).
/// A snapshot: items change through <see cref="ItemManagementService"/> (and the services built on
/// it), after which the screen fetches it again.
/// </summary>
[Serializable]
public class CharacterInventory : ReadOnlyBase<CharacterInventory>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterInventory), new GameMechanics.Security.CharacterAccessRule(Csla.Rules.AuthorizationActions.GetObject, write: false));
    }

    // Plain DTOs (with their templates): carried through serialization in OnGetState/OnSetState
    [NonSerialized]
    private List<CharacterItem> _items = [];

    // Built from _items once (SetItems)
    [NonSerialized]
    private List<CharacterItem> _equipped = [];
    [NonSerialized]
    private List<CharacterItem> _inUse = [];
    [NonSerialized]
    private Dictionary<int, ItemTemplate> _templates = [];

    public static readonly PropertyInfo<int> CharacterIdProperty = RegisterProperty<int>(nameof(CharacterId));
    /// <summary>The character the items belong to.</summary>
    public int CharacterId
    {
        get => GetProperty(CharacterIdProperty);
        private set => LoadProperty(CharacterIdProperty, value);
    }

    /// <summary>
    /// Every item the character owns (equipped, carried, inside containers), with its template
    /// (null if the template no longer exists).
    /// </summary>
    public IReadOnlyList<CharacterItem> Items => _items;

    /// <summary>The equipped items.</summary>
    public IReadOnlyList<CharacterItem> Equipped => _equipped;

    /// <summary>
    /// The items in use: the equipped ones and what's socketed in them (<see cref="ItemSockets.InUse"/>). Attacks and
    /// defenses are built from these, so a gem's on-hit effect goes with its sword.
    /// </summary>
    public IReadOnlyList<CharacterItem> InUse => _inUse;

    /// <summary>The items' templates by id (a template that no longer exists isn't there).</summary>
    public IReadOnlyDictionary<int, ItemTemplate> Templates => _templates;

    /// <summary>The item with id <paramref name="itemId"/>, or null if the character has none.</summary>
    public CharacterItem? Find(Guid itemId) => _items.FirstOrDefault(i => i.Id == itemId);

    [Fetch]
    private async Task FetchAsync(int characterId, [Inject] ICharacterItemDal dal)
    {
        CharacterId = characterId;
        SetItems(await dal.GetCharacterItemsAsync(characterId));
    }

    private void SetItems(List<CharacterItem> items)
    {
        _items = items;
        _equipped = items.Where(i => i.IsEquipped).ToList();
        _inUse = ItemSockets.InUse(items);
        _templates = items.Where(i => i.Template != null)
            .GroupBy(i => i.ItemTemplateId)
            .ToDictionary(g => g.Key, g => g.First().Template!);
    }

    private const string ItemsState = "threa.items";

    protected override void OnGetState(SerializationInfo info, StateMode mode)
    {
        base.OnGetState(info, mode);
        info.AddValue(ItemsState, JsonSerializer.Serialize(_items));
    }

    protected override void OnSetState(SerializationInfo info, StateMode mode)
    {
        base.OnSetState(info, mode);
        SetItems(info.Values.ContainsKey(ItemsState)
            ? JsonSerializer.Deserialize<List<CharacterItem>>(info.GetValue<string>(ItemsState)) ?? []
            : []);
    }
}
