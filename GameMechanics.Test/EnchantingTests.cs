using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Items;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Skills;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Enchanting (design/POWERS.md decision 24, "Built (stage 9)"): a ritual (an extended action) that binds a
/// power, with its charges or an outside source, into an item or a gem, and moving an enchanted gem to
/// another item as its own extended action, risking the enchantment. Both are built on stage 8's extended
/// actions (<see cref="ExtendedActionService"/>), with no second step/AV/risk/concentration mechanic: an
/// enchanted item plays as if its template had the enchantment's effect and pool, every socket change of an
/// enchanted item is the gem move's process, and the GM takes an enchantment off with
/// <see cref="ItemManagementService.RemoveEnchantmentAsync"/>.
/// </summary>
[TestClass]
public class EnchantingTests : TestBase
{
    private const long Start = 2_000_000;
    private static readonly string Fire = PowerPools.Mana("fire");
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ITableDal Tables => Services!.GetRequiredService<ITableDal>();
    private IExtendedActionDal Actions => Services!.GetRequiredService<IExtendedActionDal>();
    private ExtendedActionService Extended => Services!.GetRequiredService<ExtendedActionService>();
    private ICharacterItemDal Items => Services!.GetRequiredService<ICharacterItemDal>();
    private IItemTemplateDal ItemTemplates => Services!.GetRequiredService<IItemTemplateDal>();
    private IEffectTemplateDal EffectTemplates => Services!.GetRequiredService<IEffectTemplateDal>();
    private ItemManagementService Management => Services!.GetRequiredService<ItemManagementService>();
    private EquipmentService Equipment => Services!.GetRequiredService<EquipmentService>();
    private ItemActivationService Activation => Services!.GetRequiredService<ItemActivationService>();
    private IPowerSourceDal Sources => Services!.GetRequiredService<IPowerSourceDal>();
    private IActivityLogService ActivityLog => Services!.GetRequiredService<IActivityLogService>();

    private Guid _tableId;

    /// <summary>
    /// A table at <see cref="Start"/>, the effect template "Flame blade" (10 rounds), the power skill
    /// "Flame blade" with <paramref name="power"/>, and the enchanter Alia (player 42, the table's GM) at the
    /// table with Fire Mana 10, room to pour the power into the steps, and the skill at level 3.
    /// </summary>
    private async Task<CharacterEdit> EnchantTableAsync(Action<PowerSettings>? power = null,
        PowerLastingKind lasting = PowerLastingKind.Duration)
    {
        InitServices();
        var template = await EffectTemplates.SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Flame blade", EffectType = EffectType.Buff, DurationType = DurationType.Rounds,
            DefaultDurationValue = 10, StateJson = new EffectState().Serialize()
        });
        var settings = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self, Range = 0 },
            Outcome = new PowerOutcome { EffectTemplateId = template.Id },
            Lasting = new PowerLasting { Kind = lasting },
            Tags = [PowerTags.Magical]
        };
        power?.Invoke(settings);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "flame-blade", Name = "Flame blade", Category = SkillCategory.Spell, PrimaryAttribute = "WIL",
            IsMagic = true, Untrained = 7, Trained = 4, Power = settings
        });
        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        _tableId = (await Tables.SaveTableAsync(table)).Id;
        return await CharacterAsync("Alia", 42, ("Fire Mana", 10), ("Flame blade", 3));
    }

    private async Task<CharacterEdit> CharacterAsync(string name, int playerId, params (string Skill, int Level)[] skills)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        foreach (var (skillName, level) in skills)
        {
            var skill = await character.Skills.AddSkillAsync(skillName,
                Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter
            { TableId = _tableId, CharacterId = character.Id, PlayerId = playerId, CharacterName = name });
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        character = await character.SaveAsync();
        // Room to pour the power into the steps' FAT
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(character.Id);
        dto.FatValue = 20;
        await dal.SaveCharacterAsync(dto);
        return await Characters.FetchAsync(character.Id);
    }

    /// <summary>An item template saved and given to the character (optionally equipped).</summary>
    private async Task<CharacterItem> GiveAsync(int ownerId, ItemTemplate template, EquipmentSlot? equippedIn = null)
    {
        template.IsActive = true;
        template = await ItemTemplates.SaveTemplateAsync(template);
        var item = await Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = ownerId, StackSize = 1
        });
        if (equippedIn is { } slot)
            await Items.EquipItemAsync(item.Id, [slot]);
        return item;
    }

    private static ItemTemplate RingTemplate() => new()
    {
        Name = "Silver ring", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1
    };

    private static ItemTemplate HostTemplate(bool permanent = false) => new()
    {
        Name = "Runeblade", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand,
        Sockets = [new ItemSocketDefinition { Count = 1, Kinds = [SocketKinds.Gem], Permanent = permanent }]
    };

    private static ItemTemplate GemTemplate() => new()
    {
        Name = "Ruby", ItemType = ItemType.Miscellaneous, SocketKind = SocketKinds.Gem
    };

    /// <summary>A gem socketed in a host that isn't in use (the gem can still be enchanted there).</summary>
    private async Task<(CharacterItem Host, CharacterItem Gem)> SocketedGemAsync(int ownerId, bool permanent = false)
    {
        var host = await GiveAsync(ownerId, HostTemplate(permanent));
        var gem = await GiveAsync(ownerId, GemTemplate());
        await Equipment.SocketAsync(ownerId, gem.Id, host.Id, inCombat: false);
        return (await Items.GetItemAsync(host.Id), await Items.GetItemAsync(gem.Id));
    }

    /// <summary>
    /// Sets an enchantment on the item directly (the begin refusals and the full ritual are tested apart):
    /// the power's effect as an inline item effect, with its charges or its source's feed.
    /// </summary>
    private async Task<CharacterItem> EnchantAsync(int ownerId, CharacterItem item, string? sourceId = null,
        int charges = 5, bool switchable = false)
    {
        // Fresh from the row: what the item holds now (its equip, its socket) is the row's, not the caller's copy
        item = await Items.GetItemAsync(item.Id);
        item.Enchantment = new ItemEnchantment
        {
            SkillId = "flame-blade",
            Name = "Flame blade",
            Effect = new ItemEffectDefinition
            {
                Id = ItemEnchantmentTemplates.EffectId,
                Name = "Flame blade",
                EffectType = EffectType.Buff,
                Trigger = switchable ? ItemEffectTrigger.WhileEquipped : ItemEffectTrigger.OnUse,
                IsToggleable = switchable,
                ToggleApCost = switchable ? 1 : 0,
                IsActive = true,
                Power = new PowerSettings
                {
                    PoolCosts =
                    [
                        new PowerPoolCost
                        {
                            Pool = sourceId != null ? PowerPools.Source(sourceId) : PowerPools.Item(ItemPoolKinds.Charges),
                            Amount = 1
                        }
                    ],
                    Check = new PowerCheck { Kind = PowerCheckKind.None },
                    Tags = [PowerTags.Magical]
                }
            },
            Pool = sourceId == null && charges > 0
                ? new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = charges }
                : null,
            SourceId = sourceId,
            EnchanterId = ownerId,
            EnchanterName = "Alia",
            BoundAtSeconds = Start,
            OutcomeSV = 0
        };
        if (item.Enchantment.Pool is { } pool)
            item.Pools[pool.Kind] = ItemPools.Level(pool.Max, Start);
        return await Items.UpdateItemAsync(item);
    }

    /// <summary>Queues the 4dF+ roll that gives the step's SV <paramref name="sv"/> against the step TV.</summary>
    private void RollStep(int characterId, string skillName, int sv, int stepTv)
    {
        var character = Characters.FetchAsync(characterId).GetAwaiter().GetResult();
        var context = SkillCheckContext.Find(character, skillName)!;
        var penalty = ActionAbilityScore.MultipleActionPenalty(character);
        _dice.Queue4dFPlusResults(stepTv + sv - (context.AbilityScore + penalty));
    }

    private List<ActivityLogMessage> LoggedFrom(Guid tableId)
    {
        var log = new List<ActivityLogMessage>();
        ActivityLog.Subscribe(tableId, m => log.Add(m));
        return log;
    }

    // ----- the enchantment on an item instance -----

    [TestMethod]
    public void Apply_ClonesTheTemplateAndDoesntTouchTheSharedOne()
    {
        var template = new ItemTemplate
        {
            Name = "Silver ring",
            Effects = [new ItemEffectDefinition { Id = 3, Name = "Ring glow", EffectType = EffectType.Buff, IsActive = true }],
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = 2 }]
        };
        var item = new CharacterItem
        {
            Id = Guid.NewGuid(),
            ItemTemplateId = 1,
            Enchantment = new ItemEnchantment
            {
                SkillId = "flame-blade",
                Name = "Flame blade",
                Effect = new ItemEffectDefinition { Id = 7, Name = "Flame blade", EffectType = EffectType.Buff, IsActive = true },
                Pool = new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 5 }
            }
        };

        var effective = ItemEnchantments.Apply(item, template);

        Assert.AreNotSame(template, effective, "a clone, never the shared template");
        Assert.AreEqual(1, template.Effects.Count, "the shared template is untouched");
        Assert.AreEqual(1, template.Pools.Count, "the shared template is untouched");
        Assert.AreEqual(2, effective.Effects.Count, "the enchantment's effect is appended");
        Assert.AreEqual(2, effective.Pools.Count, "the charges pool is appended");
        var bound = effective.Effects.Single(e => e.Id == ItemEnchantmentTemplates.EffectId);
        Assert.AreEqual("Flame blade", bound.Name);
        Assert.AreEqual(5, effective.Pools.Find(ItemPoolKinds.Charges)!.Max, "the appended pool is the enchantment's");

        // A name clashing with one of the template's takes the suffix
        item.Enchantment.Effect.Name = "Ring glow";
        var clashing = ItemEnchantments.Apply(item, template);
        Assert.AreEqual("Ring glow (enchanted)",
            clashing.Effects.Single(e => e.Id == ItemEnchantmentTemplates.EffectId).Name);

        // Not enchanted: the template itself
        var plain = new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = 1 };
        Assert.AreSame(template, ItemEnchantments.Apply(plain, template));
    }

    [TestMethod]
    public async Task EnchantedItem_LoadedThroughTheDal_HasTheEffectAndPool()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate());
        await EnchantAsync(alia.Id, ring);

        var loaded = await Items.GetItemAsync(ring.Id);
        Assert.IsNotNull(loaded.Template, "the template is there");
        Assert.IsTrue(loaded.Template!.Effects.Any(e => e.Name == "Flame blade"
                && e.Id == ItemEnchantmentTemplates.EffectId), "the enchantment's effect is on the effective template");
        Assert.IsTrue(loaded.Template.Pools.Find(ItemPoolKinds.Charges) is { Max: 5 }, "the charges pool is on it");
        Assert.AreEqual(5, loaded.Pools[ItemPoolKinds.Charges].Current, "its level is on the item");

        // The shared template is untouched
        var shared = await ItemTemplates.GetTemplateAsync(ring.ItemTemplateId);
        Assert.IsFalse(shared.Effects.Any(e => e.Name == "Flame blade"));
        Assert.IsNull(shared.Pools.Find(ItemPoolKinds.Charges));

        // The stored row keeps the enchantment but no template: the effective one must not leak into it
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DbPath}");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Json FROM CharacterItems WHERE Id = @Id";
        command.Parameters.AddWithValue("@Id", ring.Id.ToString());
        var json = (string)(await command.ExecuteScalarAsync())!;
        Assert.IsTrue(json.Contains("\"Enchantment\""), "the enchantment is in the row");
        Assert.IsFalse(json.Contains("\"Template\":{"), "the row stores no template");
    }

    // ----- what can be bound, and the begin's refusals -----

    [TestMethod]
    public async Task BeginEnchanting_InUseItem_Refused()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate(), EquipmentSlot.FingerLeft1);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = ring.Id }));
        StringAssert.Contains(ex.Message, "Silver ring is in use");
    }

    [TestMethod]
    public async Task BeginEnchanting_StackAlreadyEnchantedAndChargesClash_Refused()
    {
        var alia = await EnchantTableAsync();

        // A stack: only one item can be enchanted at a time
        var stack = await GiveAsync(alia.Id, new ItemTemplate { Name = "Torch", ItemType = ItemType.Miscellaneous });
        stack.StackSize = 2;
        await Items.UpdateItemAsync(stack);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = stack.Id }));
        StringAssert.Contains(ex.Message, "stack of 2");

        // Already enchanted: the GM removes the old one first
        var enchanted = await EnchantAsync(alia.Id, await GiveAsync(alia.Id, RingTemplate()));
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = enchanted.Id }));
        StringAssert.Contains(ex.Message, "already enchanted");

        // A charged enchantment on an item whose template already holds charges of its own
        var battery = await GiveAsync(alia.Id, new ItemTemplate
        {
            Name = "Charged ring", ItemType = ItemType.Jewelry,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 3 }]
        });
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = battery.Id }));
        StringAssert.Contains(ex.Message, "already holds charges of its own");
    }

    [TestMethod]
    public async Task BeginEnchanting_NotTheCastersItemOrNoSource_Refused()
    {
        var alia = await EnchantTableAsync();
        var bo = await CharacterAsync("Bo", 43);
        var boRing = await GiveAsync(bo.Id, RingTemplate());

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = boRing.Id }));
        StringAssert.Contains(ex.Message, "doesn't belong to this character");

        // A source that doesn't exist
        var sourceRing = await GiveAsync(alia.Id, RingTemplate());
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginEnchantingAsync(alia.Id, "flame-blade",
                new EnchantingRequest { ItemId = sourceRing.Id, SourceId = "nowhere" }));
        StringAssert.Contains(ex.Message, "There's no outside source");
    }

    [TestMethod]
    public async Task BeginEnchanting_PowerThatPutsNoEffectOnSomeone_Refused()
    {
        var alia = await EnchantTableAsync();
        // A power with no effect template to put on someone
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "harm", Name = "Harm", Category = SkillCategory.Spell, PrimaryAttribute = "WIL",
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self, Range = 0 },
                Outcome = new PowerOutcome()
            }
        });
        alia = await Characters.FetchAsync(alia.Id);
        var skill = await alia.Skills.AddSkillAsync("Harm",
            Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        skill.Level = 1;
        alia = await alia.SaveAsync();

        var harmRing = await GiveAsync(alia.Id, RingTemplate());
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginEnchantingAsync(alia.Id, "harm",
                new EnchantingRequest { ItemId = harmRing.Id }));
        StringAssert.Contains(ex.Message, ItemEnchantments.PowerRefusalMessage);
    }

    // ----- the enchanting ritual -----

    [TestMethod]
    public async Task Enchanting_FullRitual_BindsThePowerWithCharges()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate());

        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = ring.Id });
        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual("Enchanting: Flame blade into Silver ring", stored.Name);
        Assert.AreEqual(ExtendedActionKind.Ritual, stored.Kind);
        Assert.AreEqual(8, stored.TV, "the power's own TV (its fixed-TV check's)");
        Assert.AreEqual(8, stored.StepTV, "the PowerRitual defaults: 8, 0, a minute, 1, 5");
        Assert.AreEqual(0, stored.StepTVRise);
        Assert.AreEqual(60, stored.StepSeconds);
        Assert.AreEqual(1, stored.RiskPerFailure);
        Assert.AreEqual(5, stored.PowerPerRisk);
        Assert.IsTrue(stored.RuinedByBreak, "ruined by a broken concentration");
        Assert.AreEqual(alia.Id, stored.LeaderId);
        Assert.IsTrue(stored.Participants.Any(p => p.CharacterId == alia.Id), "the enchanter joins at once");
        CollectionAssert.AreEqual(new[] { "Flame blade" }, stored.Skills, "its one skill the power's");

        // One step: SV 8 against the step TV 8 joins the running AV (8 vs 8, SV 0), and 5 power is poured in
        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade", Power = 5 });

        var log = LoggedFrom(_tableId);
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNotNull(item.Enchantment, "the power is bound into the item");
        Assert.AreEqual("Flame blade", item.Enchantment!.Name);
        Assert.AreEqual(5, item.Enchantment.Pool!.Max, "a charged enchantment holds the power held");
        Assert.AreEqual(5, item.Pools[ItemPoolKinds.Charges].Current, "its level is set full now");
        Assert.AreEqual(0, item.Enchantment.OutcomeSV);
        Assert.AreEqual(alia.Id, item.Enchantment.EnchanterId);
        Assert.AreEqual("Alia", item.Enchantment.EnchanterName);

        // The effect: an On Use one (the power's lasting is Duration), no roll, one charge a use, the power's tags
        Assert.AreEqual(ItemEffectTrigger.OnUse, item.Enchantment.Effect.Trigger);
        Assert.IsFalse(item.Enchantment.Effect.IsToggleable);
        Assert.AreEqual(PowerCheckKind.None, item.Enchantment.Effect.Power!.Check.Kind);
        Assert.AreEqual("item:charges", item.Enchantment.Effect.Power.PoolCosts.Single().Pool);
        Assert.AreEqual(1, item.Enchantment.Effect.Power.PoolCosts.Single().Amount);
        CollectionAssert.Contains(item.Enchantment.Effect.Power.Tags, PowerTags.Magical);
        Assert.IsTrue(log.Any(m => m.Message == "Alia binds Flame blade into Silver ring (5 charges)."),
            "the line: " + string.Join(" | ", log.Select(m => m.Message)));
    }

    [TestMethod]
    public async Task Enchanting_NoPowerHeld_HoldsAtLeastOneCharge()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate());

        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = ring.Id });
        // One good step, no power poured in: the charges are the power held, at least 1 (the default)
        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.AreEqual(1, item.Enchantment!.Pool!.Max, "at least 1 charge");
        Assert.AreEqual(1, item.Pools[ItemPoolKinds.Charges].Current);
    }

    [TestMethod]
    public async Task Enchanting_SustainedPower_BindsASwitchableEffect_UseOverrides()
    {
        // A Sustained power: a switchable effect (on until switched off)
        var alia = await EnchantTableAsync(lasting: PowerLastingKind.Sustained);
        var ring = await GiveAsync(alia.Id, RingTemplate());
        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = ring.Id });
        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsTrue(item.Enchantment!.Effect.IsToggleable, "a Sustained power is switchable");
        Assert.AreEqual(ItemEffectTrigger.WhileEquipped, item.Enchantment.Effect.Trigger);
        Assert.AreEqual(1, item.Enchantment.Effect.ToggleApCost);

        // The begin's override: EnchantUse.Use makes an Instant power's effect an On Use one, and a Sustained
        // power's an On Use one too
        alia = await EnchantTableAsync(lasting: PowerLastingKind.Sustained);
        var other = await GiveAsync(alia.Id, new ItemTemplate { Name = "Gold ring", ItemType = ItemType.Jewelry });
        action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade",
            new EnchantingRequest { ItemId = other.Id, Use = EnchantUse.Use });
        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        item = await Items.GetItemAsync(other.Id);
        Assert.IsFalse(item.Enchantment!.Effect.IsToggleable, "the override makes it an On Use effect");
        Assert.AreEqual(ItemEffectTrigger.OnUse, item.Enchantment.Effect.Trigger);
    }

    [TestMethod]
    public async Task Enchanting_Failure_NotBoundAndTheLeaderGetsTheFailPenalty()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate());

        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = ring.Id });
        // One bad step: the running AV stays under the TV, so the outcome fails
        RollStep(alia.Id, "Flame blade", sv: -1, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        var log = LoggedFrom(_tableId);

        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNull(item.Enchantment, "nothing is bound");
        Assert.IsFalse(item.Pools.ContainsKey(ItemPoolKinds.Charges), "the item is unharmed");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsTrue(alia.Effects.Any(e => e.Name == "Flame blade failed"),
            "the leader gets the power's fail penalty, as a failed ritual does");
        Assert.IsTrue(log.Any(m => m.Message.Contains("the item is unharmed")),
            "the line: " + string.Join(" | ", log.Select(m => m.Message)));
    }

    [TestMethod]
    public async Task Enchanting_SourceFed_BindsTheSource_DrawingOnItWhenUsed()
    {
        var alia = await EnchantTableAsync();
        await Sources.SaveSourceAsync(new PowerSource { Id = "plane-of-fire", Name = "Plane of Fire", Tag = "magical" });
        await Tables.SetPowerSourceStateAsync(_tableId, "plane-of-fire", PowerSources.WithLimit(null, 10, 10, 0, 0, Start));
        var ring = await GiveAsync(alia.Id, RingTemplate());

        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade",
            new EnchantingRequest { ItemId = ring.Id, SourceId = "plane-of-fire" });
        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade", Power = 5 });
        var log = LoggedFrom(_tableId);

        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.AreEqual("plane-of-fire", item.Enchantment!.SourceId, "a source-fed one has no charges");
        Assert.IsNull(item.Enchantment.Pool);
        Assert.IsFalse(item.Pools.ContainsKey(ItemPoolKinds.Charges));
        Assert.AreEqual(PowerPools.Source("plane-of-fire"), item.Enchantment.Effect.Power!.PoolCosts.Single().Pool);
        Assert.IsTrue(log.Any(m => m.Message == "Alia binds Flame blade into Silver ring, drawing on Plane of Fire."),
            "the line: " + string.Join(" | ", log.Select(m => m.Message)));

        // Using it draws 1 from the source (the stage 3d payment, unchanged)
        var used = await Activation.ChangeAsync(alia.Id, new ActivationRequest(ActivationKind.Use, ring.Id));
        StringAssert.Contains(used.Message, "uses");
        var table = await Tables.GetTableAsync(_tableId);
        Assert.AreEqual(9, PowerSources.Current(table.Sources.GetValueOrDefault("plane-of-fire"), Start),
            "the source drew 1 of its 10");
    }

    [TestMethod]
    public async Task Use_EnchantedItem_SpendsAChargeAndAnEmptyOneIsRefused()
    {
        var alia = await EnchantTableAsync();
        var ring = await EnchantAsync(alia.Id, await GiveAsync(alia.Id, RingTemplate()));

        var used = await Activation.ChangeAsync(alia.Id, new ActivationRequest(ActivationKind.Use, ring.Id));
        StringAssert.Contains(used.Message, "Silver ring");
        var item = await Items.GetItemAsync(ring.Id);
        Assert.AreEqual(4, item.Pools[ItemPoolKinds.Charges].Current, "one charge spent");

        // An empty one: refused, and inert as stage 4 built (its charges are spent)
        await Items.SetPoolLevelAsync(ring.Id, ItemPoolKinds.Charges, ItemPools.Level(0, Start));
        var refusal = await Activation.RefusalAsync(await Characters.FetchAsync(alia.Id),
            new ActivationRequest(ActivationKind.Use, ring.Id));
        StringAssert.Contains(refusal, "charges is empty");
    }

    // ----- every socket change of an enchanted item is the gem move's process -----

    [TestMethod]
    public async Task SocketChanges_EnchantedItem_RefusedOutsideTheProcess()
    {
        var alia = await EnchantTableAsync();
        var (host, gem) = await SocketedGemAsync(alia.Id);
        await EnchantAsync(alia.Id, gem);

        const string refusal = "Ruby is enchanted: moving it is an extended action (Move gem)";

        // Taking it out of its socket
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Equipment.UnsocketAsync(alia.Id, gem.Id, inCombat: false));
        StringAssert.Contains(ex.Message, refusal);

        // The item paths: out of a host's socket, or into one
        var moved = await Management.MoveToContainerAsync(alia, gem.Id, null);
        Assert.IsFalse(moved.Success);
        StringAssert.Contains(moved.ErrorMessage!, refusal);

        // A loose enchanted gem: setting it into a socket
        var loose = await EnchantAsync(alia.Id, await GiveAsync(alia.Id, GemTemplate()));
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Equipment.SocketAsync(alia.Id, loose.Id, host.Id, inCombat: false));
        StringAssert.Contains(ex.Message, refusal);

        // Dropping or giving away the host still takes it along, socketed, as stage 4 does: the gem goes
        // with the host (what's socketed in a dropped item goes with it)
        var dropped = await Management.RemoveItemFromInventoryAsync(alia, host.Id);
        Assert.IsTrue(dropped.Success, dropped.ErrorMessage);
        await Assert.ThrowsExactlyAsync<NotFoundException>(() => Items.GetItemAsync(gem.Id),
            "the gem goes with its host");
    }

    // ----- moving an enchanted gem -----

    [TestMethod]
    public async Task GemMove_Success_MovesTheGemWithItsEnchantmentWhole()
    {
        var alia = await EnchantTableAsync();
        var (host, gem) = await SocketedGemAsync(alia.Id);
        await EnchantAsync(alia.Id, gem);

        var action = await Extended.BeginGemMoveAsync(alia.Id, gem.Id, null);
        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(ExtendedActionKind.Craft, stored.Kind);
        Assert.AreEqual("Taking Ruby out of Runeblade", stored.Name);
        Assert.AreEqual(8, stored.StepTV);
        Assert.AreEqual(8, stored.TV);
        Assert.AreEqual(60, stored.StepSeconds);
        Assert.AreEqual(1, stored.RiskPerFailure);
        Assert.IsTrue(stored.RuinedByBreak);
        CollectionAssert.AreEqual(new[] { "Flame blade" }, stored.Skills,
            "the enchantment's power skill, by name (the GM can edit it)");
        Assert.IsTrue(stored.Participants.Any(p => p.CharacterId == alia.Id), "the character joins at once and leads");

        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        var log = LoggedFrom(_tableId);

        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var moved = await Items.GetItemAsync(gem.Id);
        Assert.IsNull(moved.ContainerItemId, "the gem is out of its socket");
        Assert.IsNotNull(moved.Enchantment, "its enchantment is whole");
        Assert.AreEqual(5, moved.Pools[ItemPoolKinds.Charges].Current, "its charges with it");
        Assert.IsTrue(log.Any(m => m.Message == "Ruby moves out of Runeblade."),
            "the line: " + string.Join(" | ", log.Select(m => m.Message)));
    }

    [TestMethod]
    public async Task GemMove_Failure_MovesButLosesTheEnchantment()
    {
        var alia = await EnchantTableAsync();
        var (host, gem) = await SocketedGemAsync(alia.Id);
        await EnchantAsync(alia.Id, gem);
        var otherHost = await GiveAsync(alia.Id, new ItemTemplate
        {
            Name = "Runesword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand,
            Sockets = [new ItemSocketDefinition { Count = 1, Kinds = [SocketKinds.Gem] }]
        });

        var action = await Extended.BeginGemMoveAsync(alia.Id, gem.Id, otherHost.Id);
        // One bad step: the outcome fails, but the gem still moves
        RollStep(alia.Id, "Flame blade", sv: -1, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        var log = LoggedFrom(_tableId);

        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var moved = await Items.GetItemAsync(gem.Id);
        Assert.AreEqual(otherHost.Id, moved.ContainerItemId, "the gem moved to the new socket");
        Assert.IsNull(moved.Enchantment, "its enchantment is lost");
        Assert.IsFalse(moved.Pools.ContainsKey(ItemPoolKinds.Charges), "its charges level removed");
        Assert.IsTrue(log.Any(m => m.Message == "Ruby moves to Runesword, but its enchantment is lost."),
            "the line: " + string.Join(" | ", log.Select(m => m.Message)));
    }

    [TestMethod]
    public async Task GemMove_Abandoned_NothingMovesAndTheEnchantmentIsWhole()
    {
        var alia = await EnchantTableAsync();
        var (host, gem) = await SocketedGemAsync(alia.Id);
        await EnchantAsync(alia.Id, gem);

        var action = await Extended.BeginGemMoveAsync(alia.Id, gem.Id, null);
        await Extended.AbandonAsync(action.Id);

        var stayed = await Items.GetItemAsync(gem.Id);
        Assert.AreEqual(host.Id, stayed.ContainerItemId, "nothing moves");
        Assert.IsNotNull(stayed.Enchantment, "the enchantment is whole");
    }

    [TestMethod]
    public async Task GemMove_PermanentSocketSamePlaceAndRunning_Refused()
    {
        var alia = await EnchantTableAsync();
        // A permanent socket stays permanent: nothing takes the gem out, not even the process
        var (_, gem) = await SocketedGemAsync(alia.Id, permanent: true);
        await EnchantAsync(alia.Id, gem);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginGemMoveAsync(alia.Id, gem.Id, null));
        StringAssert.Contains(ex.Message, "set in a socket for good");

        // Not enchanted: there's nothing to move by the enchantment's rules
        var (_, plainGem) = await SocketedGemAsync(alia.Id);
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginGemMoveAsync(alia.Id, plainGem.Id, null));
        StringAssert.Contains(ex.Message, "isn't enchanted");

        // The gem already in the socket asked for: refused
        var (socketHost, socketGem) = await SocketedGemAsync(alia.Id);
        await EnchantAsync(alia.Id, socketGem);
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginGemMoveAsync(alia.Id, socketGem.Id, socketHost.Id));
        StringAssert.Contains(ex.Message, "already in that socket");

        // The character in a running move is in a running action: another begin is refused as such
        var action = await Extended.BeginGemMoveAsync(alia.Id, socketGem.Id, null);
        Assert.IsNotNull(action);
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginGemMoveAsync(alia.Id, socketGem.Id, null));
        StringAssert.Contains(ex.Message, "another extended action");
    }

    [TestMethod]
    public async Task GemMove_RuinedByLeaving_NothingMovesAndTheEnchantmentIsWhole()
    {
        var alia = await EnchantTableAsync();
        var (host, gem) = await SocketedGemAsync(alia.Id);
        await EnchantAsync(alia.Id, gem);

        var action = await Extended.BeginGemMoveAsync(alia.Id, gem.Id, null);
        // Leaving a ruin-on-break action ruins it (decision 28): nothing moves, the enchantment is whole
        await Extended.LeaveAsync(action.Id, alia.Id);

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(ExtendedActionStatus.Ruined, stored.Status);
        var stayed = await Items.GetItemAsync(gem.Id);
        Assert.AreEqual(host.Id, stayed.ContainerItemId, "nothing moves");
        Assert.IsNotNull(stayed.Enchantment, "the enchantment is whole");
    }

    // ----- the GM -----

    [TestMethod]
    public async Task RemoveEnchantment_TakesItOffItsEffectAndChargesWith()
    {
        var alia = await EnchantTableAsync();
        var ring = await EnchantAsync(alia.Id, await GiveAsync(alia.Id, RingTemplate(), EquipmentSlot.FingerLeft1),
            switchable: true);

        // The switchable effect on the character
        await Activation.ChangeAsync(alia.Id, new ActivationRequest(ActivationKind.Activate, ring.Id));
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsTrue(alia.Effects.Any(e => e.SourceItemId == ring.Id), "the effect is on");

        var result = await Management.RemoveEnchantmentAsync(alia.Id, ring.Id);
        Assert.IsTrue(result.Success, result.ErrorMessage);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNull(item.Enchantment, "the item is no longer enchanted");
        Assert.IsFalse(item.Pools.ContainsKey(ItemPoolKinds.Charges), "its charges level removed");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsFalse(alia.Effects.Any(e => e.SourceItemId == ring.Id), "its effect is off the character");

        // And it enchants again, or moves through the sockets as any item does (loose first: it's still equipped)
        await Equipment.UnequipAsync(alia.Id, ring.Id, inCombat: false);
        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = ring.Id });
        Assert.IsNotNull(action);
    }

    [TestMethod]
    public async Task RemoveEnchantment_NotEnchanted_Refused()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate());

        var result = await Management.RemoveEnchantmentAsync(alia.Id, ring.Id);
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.ErrorMessage!, "isn't enchanted");
    }
}
