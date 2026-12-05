using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Items;
using GameMechanics.Messaging;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The read-only business objects the inventory and combat screens read items and templates
/// through (<see cref="CharacterInventory"/>, <see cref="ItemTemplateCatalog"/>), and the attack
/// options built from them (<see cref="AttackOptions.ForCharacter"/>).
/// </summary>
[TestClass]
public class InventoryReadTests : TestBase
{
    private const int Alice = 101, Bob = 102, Gm = 42;

    // Seeded templates (TestDataSeeder)
    private const int LongswordId = 10;
    private const int PistolId = 100;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
        => services.AddGameMechanics();

    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();
    private ICharacterItemDal ItemDal => Services!.GetRequiredService<ICharacterItemDal>();
    private IItemTemplateDal TemplateDal => Services!.GetRequiredService<IItemTemplateDal>();

    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);

    private async Task<CharacterEdit> CharacterOfAsync(int playerId, string name)
    {
        var c = Portal<CharacterEdit>().Create(playerId);
        c.Name = name;
        return await c.SaveAsync();
    }

    private Task<CharacterItem> AddAsync(int characterId, int templateId, bool equipped = false,
        EquipmentSlot slot = EquipmentSlot.None, string? customProperties = null) =>
        ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(),
            ItemTemplateId = templateId,
            OwnerCharacterId = characterId,
            StackSize = 1,
            IsEquipped = equipped,
            EquippedSlot = slot,
            EquippedSlots = equipped ? [slot] : [],
            CustomProperties = customProperties,
            CreatedAt = DateTime.UtcNow
        });

    #region CharacterInventory

    [TestMethod]
    public async Task CharacterInventory_Fetch_ItemsComeWithTheirTemplates()
    {
        InitServices();
        var c = await CharacterOfAsync(Alice, "Alice's");
        var sword = await AddAsync(c.Id, LongswordId, equipped: true, slot: EquipmentSlot.MainHand);
        var spare = await AddAsync(c.Id, LongswordId);

        var inventory = await Portal<CharacterInventory>().FetchAsync(c.Id);

        Assert.AreEqual(c.Id, inventory.CharacterId);
        Assert.AreEqual(2, inventory.Items.Count);
        Assert.IsTrue(inventory.Items.All(i => i.Template?.Name == "Longsword"));
        CollectionAssert.AreEqual(new[] { sword.Id }, inventory.Equipped.Select(i => i.Id).ToArray());
        Assert.AreEqual(spare.Id, inventory.Find(spare.Id)!.Id);
        Assert.IsNull(inventory.Find(Guid.NewGuid()));
        CollectionAssert.AreEqual(new[] { LongswordId }, inventory.Templates.Keys.ToArray());
    }

    [TestMethod]
    public async Task CharacterInventory_TemplateNoLongerExists_ItemWithoutTemplate()
    {
        InitServices();
        var c = await CharacterOfAsync(Alice, "Alice's");
        var orphan = await AddAsync(c.Id, 987654);

        var inventory = await Portal<CharacterInventory>().FetchAsync(c.Id);

        Assert.IsNull(inventory.Find(orphan.Id)!.Template);
        Assert.AreEqual(0, inventory.Templates.Count);
    }

    [TestMethod]
    public async Task CharacterInventory_Clone_KeepsTheItemsAndTemplates()
    {
        InitServices();
        var c = await CharacterOfAsync(Alice, "Alice's");
        var sword = await AddAsync(c.Id, LongswordId, equipped: true, slot: EquipmentSlot.MainHand);
        var inventory = await Portal<CharacterInventory>().FetchAsync(c.Id);

        var clone = (CharacterInventory)new Csla.Core.ObjectCloner(Services!.GetRequiredService<ApplicationContext>()).Clone(inventory)!;

        Assert.AreEqual(c.Id, clone.CharacterId);
        Assert.AreEqual("Longsword", clone.Find(sword.Id)!.Template!.Name);
        Assert.AreEqual(1, clone.Equipped.Count);
    }

    [TestMethod]
    public async Task CharacterInventory_Fetch_ReadableAsTheCharacterIs()
    {
        InitServices();
        var alices = await CharacterOfAsync(Alice, "Alice's");
        var bobs = await CharacterOfAsync(Bob, "Bob's");
        await AddAsync(bobs.Id, LongswordId);

        SignIn(Alice, Roles.Player);
        Assert.AreEqual(0, (await Portal<CharacterInventory>().FetchAsync(alices.Id)).Items.Count);
        await Denied(() => Portal<CharacterInventory>().FetchAsync(bobs.Id));

        SignIn(Gm, Roles.GameMaster);
        Assert.AreEqual(1, (await Portal<CharacterInventory>().FetchAsync(bobs.Id)).Items.Count);

        SignOut();
        await Denied(() => Portal<CharacterInventory>().FetchAsync(alices.Id));
    }

    #endregion

    #region ItemTemplateCatalog

    [TestMethod]
    public async Task ItemTemplateCatalog_Fetch_EveryActiveTemplate()
    {
        InitServices();
        var retired = await TemplateDal.SaveTemplateAsync(new ItemTemplate { Name = "Old Sword", ItemType = ItemType.Weapon });
        await TemplateDal.DeactivateTemplateAsync(retired.Id);

        var catalog = await Portal<ItemTemplateCatalog>().FetchAsync();

        Assert.AreEqual((await TemplateDal.GetAllTemplatesAsync()).Count, catalog.Templates.Count);
        Assert.AreEqual("Longsword", catalog.Find(LongswordId)!.Name);
        Assert.IsNull(catalog.Find(retired.Id), "inactive templates aren't listed");
    }

    [TestMethod]
    public async Task ItemTemplateCatalog_FetchById_ThatTemplateEvenIfInactive()
    {
        InitServices();
        var retired = await TemplateDal.SaveTemplateAsync(new ItemTemplate { Name = "Old Sword", ItemType = ItemType.Weapon });
        await TemplateDal.DeactivateTemplateAsync(retired.Id);

        var one = await Portal<ItemTemplateCatalog>().FetchAsync(retired.Id);

        Assert.AreEqual(1, one.Templates.Count);
        Assert.AreEqual("Old Sword", one.Templates[0].Name);
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<ItemTemplateCatalog>().FetchAsync(987654));
        Assert.IsInstanceOfType<NotFoundException>(ex.BusinessException);
    }

    [TestMethod]
    public async Task ItemTemplateCatalog_Fetch_SignedInOnly()
    {
        InitServices();
        SignIn(Alice, Roles.Player);
        Assert.IsTrue((await Portal<ItemTemplateCatalog>().FetchAsync()).Templates.Count > 0);

        SignOut();
        await Denied(() => Portal<ItemTemplateCatalog>().FetchAsync());
        await Denied(() => Portal<ItemTemplateCatalog>().FetchAsync(LongswordId));
    }

    #endregion

    #region Attack options from the business objects

    [TestMethod]
    public async Task ForCharacter_FromInventoryAndCatalog_SameAsFromTheDals()
    {
        InitServices();
        await TemplateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "9mm +P Rounds",
            ItemType = ItemType.Ammunition,
            CustomProperties = "{\"ammoType\":\"9mm+P\",\"damageModifier\":2,\"isLooseAmmo\":true}"
        });
        var saved = await CharacterOfAsync(Alice, "Alice's");
        await AddAsync(saved.Id, LongswordId, equipped: true, slot: EquipmentSlot.MainHand);
        await AddAsync(saved.Id, PistolId, equipped: true, slot: EquipmentSlot.OffHand,
            customProperties: "{\"loadedAmmo\":7,\"loadedAmmoType\":\"9mm+P\"}");
        var c = await Portal<CharacterEdit>().FetchAsync(saved.Id);
        var inventory = await Portal<CharacterInventory>().FetchAsync(c.Id);
        var catalog = await Portal<ItemTemplateCatalog>().FetchAsync();

        var fromBos = AttackOptions.ForCharacter(c, inventory.Equipped, catalog.Templates);
        var fromDals = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal,
            Services!.GetRequiredService<ISkillDal>());

        CollectionAssert.AreEqual(fromDals.MeleeWeapons.Select(w => (w.Name, w.SkillAS)).ToArray(),
            fromBos.MeleeWeapons.Select(w => (w.Name, w.SkillAS)).ToArray());
        Assert.AreEqual(1, fromBos.RangedWeapons.Count);
        Assert.AreEqual(2, fromBos.RangedWeapons[0].AmmoDamageModifier, "the loaded round's template is in the catalog");
        Assert.AreEqual(fromDals.RangedWeapons[0].SkillAS, fromBos.RangedWeapons[0].SkillAS,
            "an unlearned weapon skill resolves from the character's skill definitions");
        var shot = fromBos.Build(TargetingActionType.RangedAttack);
        Assert.AreEqual(7, shot.CurrentLoadedAmmo);
    }

    #endregion
}
