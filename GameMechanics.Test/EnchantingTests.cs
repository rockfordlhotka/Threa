using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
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
    /// the power's effect as an inline item effect, with its charges or its source's feed. The effect's
    /// shape: <paramref name="switchable"/> a switchable one (WhileEquipped, toggleable - it needs an
    /// activation to go on), anything else an On Use one; <paramref name="whileEquipped"/> a WhileEquipped
    /// one that goes on with the equip (not switchable), for the tests that need it on without an
    /// activation (the copier and the gem move's in-use effects); <paramref name="trigger"/>,
    /// <paramref name="effectName"/> and <paramref name="durationRounds"/> the effect's own trigger, name
    /// and duration in rounds (an On Attack With one, for the weapon's on-hit effects test - the binding
    /// path never makes it, but the enchantment row can hold it; a timed effect, so it is not read as
    /// damage-only).
    /// </summary>
    private async Task<CharacterItem> EnchantAsync(int ownerId, CharacterItem item, string? sourceId = null,
        int charges = 5, bool switchable = false, bool whileEquipped = false,
        ItemEffectTrigger? trigger = null, string? effectName = null, int? durationRounds = null)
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
                Name = effectName ?? "Flame blade",
                EffectType = EffectType.Buff,
                DurationRounds = durationRounds,
                Trigger = trigger ?? (switchable || whileEquipped ? ItemEffectTrigger.WhileEquipped : ItemEffectTrigger.OnUse),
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

    // ----- the code review's findings (1-6): the GM's removal, the copier, the lost enchantment -----

    /// <summary>
    /// Finding 1: the GM's removal runs inside <c>GmCharacterChange.RunAsync</c>, which has already fetched
    /// the character (and synced its clock to the table's, making it dirty); the removal changes that same
    /// copy in memory and the command's one save stands - not a second fetch and save inside it, which the
    /// command's own save would then refuse with a concurrency error.
    /// </summary>
    [TestMethod]
    public async Task ItemEnchantmentRemover_CharacterClockLagsTheTables_RemovesIt()
    {
        var alia = await EnchantTableAsync();
        var ring = await EnchantAsync(alia.Id, await GiveAsync(alia.Id, RingTemplate(), EquipmentSlot.FingerLeft1),
            switchable: true);

        // The enchantment's effect on the character (switching it on): the removal has work to do on it
        await Activation.ChangeAsync(alia.Id, new ActivationRequest(ActivationKind.Activate, ring.Id));

        // The character's clock lags the table's: the command brings it up first (its character comes
        // back from that dirty), and the removal runs on that same copy
        var table = await Tables.GetTableAsync(_tableId);
        table.CurrentRound += 10;
        await Tables.SaveTableAsync(table);

        var remover = Services!.GetRequiredService<IDataPortal<GameMechanics.GamePlay.ItemEnchantmentRemover>>();
        await remover.ExecuteAsync(_tableId, alia.Id, ring.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNull(item.Enchantment, "the enchantment is off");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsFalse(alia.Effects.Any(e => e.SourceItemId == ring.Id), "its effect is off the character");
        Assert.AreEqual(Start + 30, alia.CurrentGameTimeSeconds, "the command synced the character's clock to the table's");
    }

    /// <summary>
    /// Finding 2: <see cref="ItemEnchantmentTemplates.Apply"/> is safe to call twice - a template that
    /// already holds the enchantment's effect comes back unchanged, so the effect is appended once.
    /// </summary>
    [TestMethod]
    public void Apply_AppliedTwice_AppendsTheEnchantmentEffectOnce()
    {
        var template = new ItemTemplate
        {
            Name = "Silver ring",
            Effects = [new ItemEffectDefinition { Id = 3, Name = "Ring glow", EffectType = EffectType.Buff, IsActive = true }]
        };
        var item = new CharacterItem
        {
            Id = Guid.NewGuid(),
            ItemTemplateId = 1,
            Enchantment = new ItemEnchantment
            {
                SkillId = "flame-blade",
                Name = "Flame blade",
                Effect = new ItemEffectDefinition { Id = ItemEnchantmentTemplates.EffectId, Name = "Flame blade", EffectType = EffectType.Buff, IsActive = true },
                Pool = new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 5 }
            }
        };

        var once = ItemEnchantmentTemplates.Apply(item, template);
        var twice = ItemEnchantmentTemplates.Apply(item, once!);

        Assert.AreEqual(2, once!.Effects.Count, "the enchantment's effect is appended");
        Assert.AreEqual(1, once.Pools.Count, "its charges pool is appended");
        Assert.AreEqual(2, twice!.Effects.Count, "applying it to the effective template again appends nothing");
        Assert.AreEqual(1, twice.Effects.Count(e => e.Id == ItemEnchantmentTemplates.EffectId),
            "the enchantment's effect is there once, not twice");
        Assert.AreEqual(1, twice.Pools.Count, "the charges pool is there once");
        Assert.AreEqual(1, template.Effects.Count, "the raw template is untouched");
    }

    /// <summary>
    /// Finding 2: a copied character (the GM's NPC template and its spawns, through
    /// <c>CharacterItemCopier</c>) gets an enchanted item's effect the add/equip actions would give it -
    /// once, not twice: the copy's template is already the effective one when the effects are applied, so
    /// the enchantment is applied to the raw template only.
    /// </summary>
    [TestMethod]
    public async Task CopiedCharacter_EnchantedItem_EffectOnceNotTwice()
    {
        var alia = await EnchantTableAsync();
        // An enchanted, equipped item whose effect goes on with the equip (while equipped, not switchable)
        var ring = await GiveAsync(alia.Id, RingTemplate(), EquipmentSlot.FingerLeft1);
        await EnchantAsync(alia.Id, ring, whileEquipped: true);

        var creatorPortal = Services!.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = alia.Id;
        creator.TemplateName = "Ring Template";
        creator = await creatorPortal.ExecuteAsync(creator);
        Assert.IsTrue(creator.Success, creator.ErrorMessage);

        var spawnerPortal = Services!.GetRequiredService<IDataPortal<NpcSpawner>>();
        var spawner = spawnerPortal.Create();
        spawner.TemplateId = creator.CreatedTemplateId;
        spawner.TableId = _tableId;
        spawner.Name = "Ring Bearer";
        spawner = await spawnerPortal.ExecuteAsync(spawner);
        Assert.IsTrue(spawner.Success, spawner.ErrorMessage);

        var copies = await Items.GetCharacterItemsAsync(spawner.SpawnedCharacterId);
        var ringCopy = copies.Single(i => i.ItemTemplateId == ring.ItemTemplateId);
        Assert.IsNotNull(ringCopy.Enchantment, "the copy is enchanted too");
        Assert.IsTrue(ringCopy.IsEquipped, "the copy keeps the equip");

        var npc = await Characters.FetchAsync(spawner.SpawnedCharacterId);
        var effects = npc.Effects.Where(e => e.SourceItemId == ringCopy.Id).ToList();
        Assert.AreEqual(1, effects.Count,
            "the enchanted item's effect goes on once, not twice: " + string.Join(", ", effects.Select(e => e.Name)));
        Assert.AreEqual("Flame blade", effects[0].Name);
    }

    /// <summary>
    /// Finding 3: a source-fed enchantment on an item whose template has its own charges pool - removing
    /// the enchantment keeps the stored charges level (only a charged enchantment's own charges level
    /// comes off).
    /// </summary>
    [TestMethod]
    public async Task RemoveEnchantment_SourceFedOnAnItemsOwnCharges_KeepsTheChargesLevel()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, new ItemTemplate
        {
            Name = "Charged ring", ItemType = ItemType.Jewelry,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 3 }]
        });
        await Items.SetPoolLevelAsync(ring.Id, ItemPoolKinds.Charges, ItemPools.Level(2, Start));
        await EnchantAsync(alia.Id, ring, sourceId: "plane-of-fire");

        var result = await Management.RemoveEnchantmentAsync(alia.Id, ring.Id);
        Assert.IsTrue(result.Success, result.ErrorMessage);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNull(item.Enchantment, "the enchantment is off");
        Assert.AreEqual(2, item.Pools[ItemPoolKinds.Charges].Current, "the item's own charges level stays");
    }

    /// <summary>
    /// Finding 3: the same for a gem move's lost enchantment (SV &lt; 0): a source-fed enchantment on a gem
    /// whose template has its own charges pool - the charges level stays.
    /// </summary>
    [TestMethod]
    public async Task GemMove_FailureOnASourceFedEnchantment_KeepsTheItemsOwnChargesLevel()
    {
        var alia = await EnchantTableAsync();
        var host = await GiveAsync(alia.Id, HostTemplate());
        var gem = await GiveAsync(alia.Id, new ItemTemplate
        {
            Name = "Topaz", ItemType = ItemType.Miscellaneous, SocketKind = SocketKinds.Gem,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 3 }]
        });
        await Equipment.SocketAsync(alia.Id, gem.Id, host.Id, inCombat: false);
        await Items.SetPoolLevelAsync(gem.Id, ItemPoolKinds.Charges, ItemPools.Level(2, Start));
        await EnchantAsync(alia.Id, gem, sourceId: "plane-of-fire");
        var newHost = await GiveAsync(alia.Id, new ItemTemplate
        {
            Name = "Runesword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand,
            Sockets = [new ItemSocketDefinition { Count = 1, Kinds = [SocketKinds.Gem] }]
        });

        var action = await Extended.BeginGemMoveAsync(alia.Id, gem.Id, newHost.Id);
        RollStep(alia.Id, "Flame blade", sv: -1, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var moved = await Items.GetItemAsync(gem.Id);
        Assert.AreEqual(newHost.Id, moved.ContainerItemId, "the gem moved");
        Assert.IsNull(moved.Enchantment, "its enchantment is lost");
        Assert.AreEqual(2, moved.Pools[ItemPoolKinds.Charges].Current, "the item's own charges level stays");
    }

    /// <summary>
    /// Finding 4: a template with its own effect enchanted with a power of the same name - the removal takes
    /// off only the name the effective template gave the enchantment's effect ("Flame blade (enchanted)"),
    /// leaving the template's own same-named effect on the character.
    /// </summary>
    [TestMethod]
    public async Task RemoveEnchantment_TemplateOwnEffectSameName_LeavesIt()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, new ItemTemplate
        {
            Name = "Silver ring", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1,
            Effects = [new ItemEffectDefinition
            {
                Id = 1, Name = "Flame blade", EffectType = EffectType.Buff,
                Trigger = ItemEffectTrigger.WhileEquipped, IsActive = true,
                // A buff of its own (buffs don't stack by their state's name, and the enchantment's
                // effect is a buff too)
                BehaviorState = new GameMechanics.Effects.Behaviors.SpellBuffState { BuffName = "The ring's own flame" }.Serialize()
            }]
        });
        // The template's own effect goes on with the equip
        var equip = await Management.EquipItemAsync(alia, ring.Id);
        Assert.IsTrue(equip.Success, equip.ErrorMessage);
        alia = await alia.SaveAsync();
        Assert.IsTrue(alia.Effects.Any(e => e.SourceItemId == ring.Id && e.Name == "Flame blade"),
            "the template's own effect is on");

        await EnchantAsync(alia.Id, ring, switchable: true);
        // The enchantment's effect goes on with an activation: "Flame blade (enchanted)"
        await Activation.ChangeAsync(alia.Id, new ActivationRequest(ActivationKind.Activate, ring.Id));
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsTrue(alia.Effects.Any(e => e.SourceItemId == ring.Id && e.Name == "Flame blade (enchanted)"));

        var result = await Management.RemoveEnchantmentAsync(alia.Id, ring.Id);
        Assert.IsTrue(result.Success, result.ErrorMessage);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNull(item.Enchantment, "the item is no longer enchanted");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsFalse(alia.Effects.Any(e => e.SourceItemId == ring.Id && e.Name == "Flame blade (enchanted)"),
            "the enchantment's effect is off");
        Assert.IsTrue(alia.Effects.Any(e => e.SourceItemId == ring.Id && e.Name == "Flame blade"),
            "the template's own same-named effect stays");
    }

    /// <summary>
    /// Finding 5: a failed gem move (SV &lt; 0) into a host equipped while the move runs - the gem comes
    /// into use with it and the move's while-equipped effects would put the enchantment's effect on the
    /// leader; the lost enchantment's removal takes it off again (the one removal the GM's is).
    /// </summary>
    [TestMethod]
    public async Task GemMove_FailureIntoAnEquippedHost_TheLostEnchantmentsEffectComesOffToo()
    {
        var alia = await EnchantTableAsync();
        var (host, gem) = await SocketedGemAsync(alia.Id);
        // An enchantment whose effect goes on with the equip (while equipped, not switchable)
        await EnchantAsync(alia.Id, gem, whileEquipped: true);
        var newHost = await GiveAsync(alia.Id, new ItemTemplate
        {
            Name = "Runesword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand,
            Sockets = [new ItemSocketDefinition { Count = 1, Kinds = [SocketKinds.Gem] }]
        });

        var action = await Extended.BeginGemMoveAsync(alia.Id, gem.Id, newHost.Id);
        // The new host is equipped while the move runs: the gem comes into use with it
        await Items.EquipItemAsync(newHost.Id, [EquipmentSlot.MainHand]);
        RollStep(alia.Id, "Flame blade", sv: -1, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var moved = await Items.GetItemAsync(gem.Id);
        Assert.AreEqual(newHost.Id, moved.ContainerItemId, "the gem moved into the equipped host");
        Assert.IsNull(moved.Enchantment, "its enchantment is lost");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsFalse(alia.Effects.Any(e => e.SourceItemId == gem.Id),
            "the lost enchantment's effect is not left on the character");
    }

    /// <summary>
    /// Finding 6: "Take it out" is refused for a gem in an ordinary bag - it isn't set in anything (a bag
    /// isn't a socket), not only when it is in no container at all. Moving it out of the bag into a host's
    /// socket is still the process (setting it in), unchanged.
    /// </summary>
    [TestMethod]
    public async Task GemMove_GemInABag_TakeOutRefused_SettingItInIsStillTheProcess()
    {
        var alia = await EnchantTableAsync();
        var bag = await GiveAsync(alia.Id, new ItemTemplate { Name = "Bag", ItemType = ItemType.Container });
        var gem = await GiveAsync(alia.Id, GemTemplate());
        await EnchantAsync(alia.Id, gem);
        var stowed = await Management.MoveToContainerAsync(alia, gem.Id, bag.Id);
        Assert.IsTrue(stowed.Success, stowed.ErrorMessage);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginGemMoveAsync(alia.Id, gem.Id, null));
        StringAssert.Contains(ex.Message, "isn't set in anything");

        // Moving it out of the bag into a host's socket is still the process (setting it in)
        var host = await GiveAsync(alia.Id, HostTemplate());
        var action = await Extended.BeginGemMoveAsync(alia.Id, gem.Id, host.Id);
        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var moved = await Items.GetItemAsync(gem.Id);
        Assert.AreEqual(host.Id, moved.ContainerItemId, "the gem is set in the host's socket");
        Assert.IsNotNull(moved.Enchantment, "its enchantment is whole");
    }

    // ----- the second code review's findings (1-6): the on-hit effects, two enchantings at once, the
    // completion's re-checks, a gem move with a skill nobody has, a source deleted mid-enchanting -----
    // (finding 1 is the inventory screens' raw-template gating, fixed in the client; the services it
    // gated were already right)

    /// <summary>
    /// Finding 2 (the second review): the weapon's on-hit effects come from the weapon the attack is made
    /// with. The item in hand can be another weapon's (WeaponItemId is what ammo tracking reads): another
    /// weapon's template - enchanted or not - does not answer for this attack; the attack's own weapon
    /// template does. And when the item in hand is the weapon itself, its EFFECTIVE template answers - an
    /// enchantment's own on-attack-with effect goes with its sword's attacks (stage 9, unchanged).
    /// </summary>
    [TestMethod]
    public async Task OnHitEffects_FromTheWeaponTheAttackIsMadeWith_NotTheItemInHands()
    {
        var alia = await EnchantTableAsync();
        var combat = Services!.GetRequiredService<CombatService>();
        var flame = await ItemTemplates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Sword of Flame", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand,
            Effects = [new ItemEffectDefinition
            {
                Name = "Flame burst", EffectType = EffectType.Debuff, Trigger = ItemEffectTrigger.OnAttackWith,
                IsActive = true, DurationRounds = 2, ArmorRule = ArmorInteractionRule.IgnoreArmor
            }]
        });
        var frost = await ItemTemplates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Sword of Frost", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand,
            Effects = [new ItemEffectDefinition
            {
                Name = "Frost burst", EffectType = EffectType.Debuff, Trigger = ItemEffectTrigger.OnAttackWith,
                IsActive = true, DurationRounds = 2, ArmorRule = ArmorInteractionRule.IgnoreArmor
            }]
        });
        var flameSword = await GiveAsync(alia.Id, flame);
        var frostSword = await GiveAsync(alia.Id, frost);
        var defender = Characters.Create(42);

        TargetingInteraction Hit(Guid weaponItemId, int weaponTemplateId) => new()
        {
            AttackerId = 1,
            DefenderId = 2,
            AttackerData = new TargetingAttackerData
            {
                ActionType = TargetingActionType.MeleeAttack,
                WeaponItemId = weaponItemId,
                WeaponTemplateId = weaponTemplateId
            },
            State = TargetingState.Resolved,
            Resolution = new TargetingResolutionData { IsHit = true, SuccessValue = 2, FATDamage = 2 }
        };

        // The attack is made with the frost sword, but the item in hand is the flame sword's: the flame
        // sword's on-hit effect does not go with it
        var outcome = await combat.ApplyHitAsync(defender, Hit(flameSword.Id, frost.Id));
        CollectionAssert.Contains(outcome.EffectsApplied.ToList(), "Frost burst");
        Assert.IsFalse(outcome.EffectsApplied.Contains("Flame burst"),
            "another weapon's on-hit effect does not answer for this attack");

        // The item in hand is the weapon itself: its effective template answers - the enchantment's own
        // on-attack-with effect goes with its sword's attacks
        await EnchantAsync(alia.Id, frostSword, trigger: ItemEffectTrigger.OnAttackWith, effectName: "Bound frost",
            durationRounds: 2);
        outcome = await combat.ApplyHitAsync(defender, Hit(frostSword.Id, frost.Id));
        CollectionAssert.Contains(outcome.EffectsApplied.ToList(), "Frost burst");
        CollectionAssert.Contains(outcome.EffectsApplied.ToList(), "Bound frost");
    }

    /// <summary>
    /// Finding 3 (the second review): one enchanting of an item at a time. The caster's own concentration
    /// gone - the GM took it off mid-action, or a wound broke it and the clock has not settled it yet -
    /// while the first enchanting still runs with the item in it: a second begin at the same item is
    /// refused.
    /// </summary>
    [TestMethod]
    public async Task BeginEnchanting_AnotherOneAlreadyRunning_Refused()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate());
        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade",
            new EnchantingRequest { ItemId = ring.Id });

        // Alia's concentration comes off (the GM's hand, or a wound): the enchanting still runs
        alia = await Characters.FetchAsync(alia.Id);
        alia.Effects.RemoveEffect(action.Participants.Single(p => p.CharacterId == alia.Id).ConcentrationId);
        alia = await alia.SaveAsync();
        Assert.IsNull(alia.GetConcentrationType(), "her concentration is off");

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginEnchantingAsync(alia.Id, "flame-blade", new EnchantingRequest { ItemId = ring.Id }));
        StringAssert.Contains(ex.Message, "Silver ring is already being enchanted");

        var still = await Actions.GetAsync(action.Id);
        Assert.AreEqual(ExtendedActionStatus.Running, still.Status, "the first enchanting goes on");
    }

    /// <summary>
    /// Finding 4 (the second review): the completion checks the begin's checks again. The item became a
    /// stack while the ritual ran: nothing is bound and the line says why.
    /// </summary>
    [TestMethod]
    public async Task Enchanting_Completion_ItemBecameAStack_NotBound()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate());
        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade",
            new EnchantingRequest { ItemId = ring.Id });

        // The GM adds to the item while the ritual runs: it is a stack now
        ring.StackSize = 3;
        await Items.UpdateItemAsync(ring);

        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        var log = LoggedFrom(_tableId);
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNull(item.Enchantment, "nothing is bound");
        Assert.IsTrue(log.Any(m => m.Message.Contains("stack of 3")),
            "the line says why: " + string.Join(" | ", log.Select(m => m.Message)));
    }

    /// <summary>
    /// Finding 4 (the second review): the completion checks the begin's checks again. The power's settings
    /// changed while the ritual ran (it no longer puts an effect on someone): nothing is bound and the
    /// line says why.
    /// </summary>
    [TestMethod]
    public async Task Enchanting_Completion_PowerNoLongerBinds_NotBound()
    {
        var alia = await EnchantTableAsync();
        var ring = await GiveAsync(alia.Id, RingTemplate());
        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade",
            new EnchantingRequest { ItemId = ring.Id });

        // The power's settings change while the ritual runs: an attack delivery now, not a power that
        // puts an effect on someone (its effect template is still there, so only the re-check refuses)
        var skillDal = Services!.GetRequiredService<ISkillDal>();
        var skill = (await skillDal.GetSkillAsync("flame-blade"))!;
        skill.Power!.Delivery!.Kind = PowerDeliveryKind.Attack;
        await skillDal.SaveSkillAsync(skill);

        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        var log = LoggedFrom(_tableId);
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNull(item.Enchantment, "nothing is bound");
        Assert.IsTrue(log.Any(m => m.Message.Contains(ItemEnchantments.PowerRefusalMessage)),
            "the line says why: " + string.Join(" | ", log.Select(m => m.Message)));
    }

    /// <summary>
    /// Finding 5 (the second review): a gem move whose enchantment's skill definition is gone - nobody
    /// has the skill the enchantment names. The action takes no skill of its own (any skill the
    /// participant has; the GM can narrow it) and the begin line says so; the move then runs as usual.
    /// </summary>
    [TestMethod]
    public async Task GemMove_EnchantmentsSkillDefinitionGone_AnySkillAndTheLineSaysSo()
    {
        var alia = await EnchantTableAsync();
        var (_, gem) = await SocketedGemAsync(alia.Id);
        await EnchantAsync(alia.Id, gem);

        // The skill definition is gone (the GM deleted the skill the enchantment names)
        await Services!.GetRequiredService<ISkillDal>().DeleteSkillAsync("flame-blade");

        var log = LoggedFrom(_tableId);
        var action = await Extended.BeginGemMoveAsync(alia.Id, gem.Id, null);
        var stored = await Actions.GetAsync(action.Id);
        Assert.IsEmpty(stored.Skills, "any skill the participant has; the GM can narrow it");
        Assert.IsTrue(log.Any(m => m.Message.Contains("no longer defined")),
            "the begin line says so: " + string.Join(" | ", log.Select(m => m.Message)));

        // Any skill the character has will do for the steps, and the move completes
        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var moved = await Items.GetItemAsync(gem.Id);
        Assert.IsNull(moved.ContainerItemId, "the gem moves");
        Assert.IsNotNull(moved.Enchantment, "its enchantment is whole");
    }

    /// <summary>
    /// Finding 6 (the second review): a source-fed enchanting whose source is deleted while the ritual
    /// runs: at completion nothing is bound and the line says why.
    /// </summary>
    [TestMethod]
    public async Task Enchanting_SourceFed_SourceDeletedMidway_NotBound()
    {
        var alia = await EnchantTableAsync();
        await Sources.SaveSourceAsync(new PowerSource { Id = "plane-of-fire", Name = "Plane of Fire", Tag = "magical" });
        var ring = await GiveAsync(alia.Id, RingTemplate());
        var action = await Extended.BeginEnchantingAsync(alia.Id, "flame-blade",
            new EnchantingRequest { ItemId = ring.Id, SourceId = "plane-of-fire" });
        RollStep(alia.Id, "Flame blade", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Flame blade" });

        // The source is deleted while the ritual runs
        await Sources.DeleteSourceAsync("plane-of-fire");
        var log = LoggedFrom(_tableId);
        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        var item = await Items.GetItemAsync(ring.Id);
        Assert.IsNull(item.Enchantment, "nothing is bound");
        Assert.IsTrue(log.Any(m => m.Message.Contains("the outside source \"plane-of-fire\" is gone")),
            "the line says why: " + string.Join(" | ", log.Select(m => m.Message)));
    }
}
