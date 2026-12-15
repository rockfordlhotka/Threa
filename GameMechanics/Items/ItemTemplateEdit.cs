using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using Csla.Core;
using Csla.Rules;
using Csla.Rules.CommonRules;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

[Serializable]
public partial class ItemTemplateEdit : BusinessBase<ItemTemplateEdit>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(ItemTemplateEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.CreateObject));
        Csla.Rules.BusinessRules.AddRule(typeof(ItemTemplateEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.EditObject));
        Csla.Rules.BusinessRules.AddRule(typeof(ItemTemplateEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.DeleteObject));
    }

    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    public int Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name), "Name");
    public string Name
    {
        get => GetProperty(NameProperty);
        set => SetProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string> DescriptionProperty = RegisterProperty<string>(nameof(Description), "Description");
    public string Description
    {
        get => GetProperty(DescriptionProperty);
        set => SetProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> ShortDescriptionProperty = RegisterProperty<string>(nameof(ShortDescription), "Short Description");
    public string ShortDescription
    {
        get => GetProperty(ShortDescriptionProperty);
        set => SetProperty(ShortDescriptionProperty, value);
    }

    public static readonly PropertyInfo<ItemType> ItemTypeProperty = RegisterProperty<ItemType>(nameof(ItemType), "Item Type");
    public ItemType ItemType
    {
        get => GetProperty(ItemTypeProperty);
        set => SetProperty(ItemTypeProperty, value);
    }

    public static readonly PropertyInfo<WeaponType> WeaponTypeProperty = RegisterProperty<WeaponType>(nameof(WeaponType), "Weapon Type");
    public WeaponType WeaponType
    {
        get => GetProperty(WeaponTypeProperty);
        set => SetProperty(WeaponTypeProperty, value);
    }

    public static readonly PropertyInfo<EquipmentSlot> EquipmentSlotProperty = RegisterProperty<EquipmentSlot>(nameof(EquipmentSlot), "Equipment Slot");
    public EquipmentSlot EquipmentSlot
    {
        get => GetProperty(EquipmentSlotProperty);
        set => SetProperty(EquipmentSlotProperty, value);
    }

    // EquipmentSlots is stored as MobileList<int> so that CSLA's MobileFormatter can
    // serialize it correctly. MobileList<T> implements IMobileObject, making it a
    // first-class CSLA type that survives Clone() and data portal round-trips.
    public static readonly PropertyInfo<Csla.Core.MobileList<int>> EquipmentSlotsRawProperty =
        RegisterProperty<Csla.Core.MobileList<int>>("EquipmentSlotsRaw");

    /// <summary>
    /// Valid slots for this item. Replaces EquipmentSlot as canonical field.
    /// </summary>
    public List<EquipmentSlot> EquipmentSlots
    {
        get => (GetProperty(EquipmentSlotsRawProperty) ?? []).Select(i => (EquipmentSlot)i).ToList();
        set => SetProperty(EquipmentSlotsRawProperty,
            new Csla.Core.MobileList<int>(value.Select(s => (int)s)));
    }

    public static readonly PropertyInfo<bool> OccupiesAllSlotsProperty = RegisterProperty<bool>(nameof(OccupiesAllSlots), "Occupies All Slots");
    /// <summary>
    /// When true, equipping occupies ALL slots in EquipmentSlots simultaneously.
    /// When false, the player picks one slot.
    /// </summary>
    public bool OccupiesAllSlots
    {
        get => GetProperty(OccupiesAllSlotsProperty);
        set => SetProperty(OccupiesAllSlotsProperty, value);
    }

    public static readonly PropertyInfo<decimal> WeightProperty = RegisterProperty<decimal>(nameof(Weight), "Weight");
    public decimal Weight
    {
        get => GetProperty(WeightProperty);
        set => SetProperty(WeightProperty, value);
    }

    public static readonly PropertyInfo<decimal> VolumeProperty = RegisterProperty<decimal>(nameof(Volume), "Volume");
    public decimal Volume
    {
        get => GetProperty(VolumeProperty);
        set => SetProperty(VolumeProperty, value);
    }

    public static readonly PropertyInfo<int> ValueProperty = RegisterProperty<int>(nameof(Value), "Value");
    public int Value
    {
        get => GetProperty(ValueProperty);
        set => SetProperty(ValueProperty, value);
    }

    public static readonly PropertyInfo<bool> IsStackableProperty = RegisterProperty<bool>(nameof(IsStackable), "Stackable");
    public bool IsStackable
    {
        get => GetProperty(IsStackableProperty);
        set => SetProperty(IsStackableProperty, value);
    }

    public static readonly PropertyInfo<int> MaxStackSizeProperty = RegisterProperty<int>(nameof(MaxStackSize), "Max Stack Size");
    public int MaxStackSize
    {
        get => GetProperty(MaxStackSizeProperty);
        set => SetProperty(MaxStackSizeProperty, value);
    }

    public static readonly PropertyInfo<bool> HasDurabilityProperty = RegisterProperty<bool>(nameof(HasDurability), "Has Durability");
    public bool HasDurability
    {
        get => GetProperty(HasDurabilityProperty);
        set => SetProperty(HasDurabilityProperty, value);
    }

    public static readonly PropertyInfo<int?> MaxDurabilityProperty = RegisterProperty<int?>(nameof(MaxDurability), "Max Durability");
    public int? MaxDurability
    {
        get => GetProperty(MaxDurabilityProperty);
        set => SetProperty(MaxDurabilityProperty, value);
    }

    public static readonly PropertyInfo<ItemRarity> RarityProperty = RegisterProperty<ItemRarity>(nameof(Rarity), "Rarity");
    public ItemRarity Rarity
    {
        get => GetProperty(RarityProperty);
        set => SetProperty(RarityProperty, value);
    }

    public static readonly PropertyInfo<bool> IsActiveProperty = RegisterProperty<bool>(nameof(IsActive), "Active");
    public bool IsActive
    {
        get => GetProperty(IsActiveProperty);
        set => SetProperty(IsActiveProperty, value);
    }

    public static readonly PropertyInfo<bool> IsVirtualProperty = RegisterProperty<bool>(nameof(IsVirtual), "Virtual Weapon");
    /// <summary>
    /// Whether this is a virtual weapon (innate ability like punch/kick).
    /// Virtual weapons are not shown in inventory or equipment UI,
    /// but appear as combat options when conditions are met.
    /// </summary>
    public bool IsVirtual
    {
        get => GetProperty(IsVirtualProperty);
        set => SetProperty(IsVirtualProperty, value);
    }

    public static readonly PropertyInfo<string?> TagsProperty = RegisterProperty<string?>(nameof(Tags), "Tags");
    public string? Tags
    {
        get => GetProperty(TagsProperty);
        set => SetProperty(TagsProperty, value);
    }

    public static readonly PropertyInfo<string?> RelatedSkillProperty = RegisterProperty<string?>(nameof(RelatedSkill), "Related Skill");
    public string? RelatedSkill
    {
        get => GetProperty(RelatedSkillProperty);
        set => SetProperty(RelatedSkillProperty, value);
    }

    public static readonly PropertyInfo<int> MinSkillLevelProperty = RegisterProperty<int>(nameof(MinSkillLevel), "Min Skill Level");
    public int MinSkillLevel
    {
        get => GetProperty(MinSkillLevelProperty);
        set => SetProperty(MinSkillLevelProperty, value);
    }

    public static readonly PropertyInfo<int> DamageClassProperty = RegisterProperty<int>(nameof(DamageClass), "Damage Class");
    public int DamageClass
    {
        get => GetProperty(DamageClassProperty);
        set => SetProperty(DamageClassProperty, value);
    }

    public static readonly PropertyInfo<string> DamageTypeProperty = RegisterProperty<string>(nameof(DamageType), "Damage Type");
    public string DamageType
    {
        get => GetProperty(DamageTypeProperty);
        set => SetProperty(DamageTypeProperty, value);
    }

    public static readonly PropertyInfo<int> SVModifierProperty = RegisterProperty<int>(nameof(SVModifier), "SV Modifier");
    public int SVModifier
    {
        get => GetProperty(SVModifierProperty);
        set => SetProperty(SVModifierProperty, value);
    }

    public static readonly PropertyInfo<int> AVModifierProperty = RegisterProperty<int>(nameof(AVModifier), "AV Modifier");
    public int AVModifier
    {
        get => GetProperty(AVModifierProperty);
        set => SetProperty(AVModifierProperty, value);
    }

    public static readonly PropertyInfo<int> DodgeModifierProperty = RegisterProperty<int>(nameof(DodgeModifier), "Dodge Modifier");
    public int DodgeModifier
    {
        get => GetProperty(DodgeModifierProperty);
        set => SetProperty(DodgeModifierProperty, value);
    }

    public static readonly PropertyInfo<int?> RangeProperty = RegisterProperty<int?>(nameof(Range), "Range");
    public int? Range
    {
        get => GetProperty(RangeProperty);
        set => SetProperty(RangeProperty, value);
    }

    public static readonly PropertyInfo<int> ReachProperty = RegisterProperty<int>(nameof(Reach), "Melee reach");
    /// <summary>
    /// How far a melee attack with this weapon reaches, a range value (stage 17; <see cref="ItemTemplate.Reach"/>): 1
    /// (1 m between the tokens' edges) or 2 (4 m: polearms and spears). Unarmed attacks reach 1 whatever is set.
    /// </summary>
    public int Reach
    {
        get => GetProperty(ReachProperty);
        set => SetProperty(ReachProperty, value);
    }

    public static readonly PropertyInfo<string?> ArmorAbsorptionProperty = RegisterProperty<string?>(nameof(ArmorAbsorption));
    public string? ArmorAbsorption
    {
        get => GetProperty(ArmorAbsorptionProperty);
        set => SetProperty(ArmorAbsorptionProperty, value);
    }

    public static readonly PropertyInfo<string?> WeaponDamageProperty = RegisterProperty<string?>(nameof(WeaponDamage));
    /// <summary>
    /// Per-damage-type SV modifiers for weapons (JSON).
    /// Format: {"Cutting": 4, "Energy": 2}
    /// </summary>
    public string? WeaponDamage
    {
        get => GetProperty(WeaponDamageProperty);
        set => SetProperty(WeaponDamageProperty, value);
    }

    public static readonly PropertyInfo<string?> CustomPropertiesProperty = RegisterProperty<string?>(nameof(CustomProperties));
    public string? CustomProperties
    {
        get => GetProperty(CustomPropertiesProperty);
        set => SetProperty(CustomPropertiesProperty, value);
    }

    // Container properties
    public static readonly PropertyInfo<bool> IsContainerProperty = RegisterProperty<bool>(nameof(IsContainer), "Container");
    public bool IsContainer
    {
        get => GetProperty(IsContainerProperty);
        set => SetProperty(IsContainerProperty, value);
    }

    public static readonly PropertyInfo<decimal?> ContainerMaxWeightProperty = RegisterProperty<decimal?>(nameof(ContainerMaxWeight), "Container Max Weight");
    public decimal? ContainerMaxWeight
    {
        get => GetProperty(ContainerMaxWeightProperty);
        set => SetProperty(ContainerMaxWeightProperty, value);
    }

    public static readonly PropertyInfo<decimal?> ContainerMaxVolumeProperty = RegisterProperty<decimal?>(nameof(ContainerMaxVolume), "Container Max Volume");
    public decimal? ContainerMaxVolume
    {
        get => GetProperty(ContainerMaxVolumeProperty);
        set => SetProperty(ContainerMaxVolumeProperty, value);
    }

    public static readonly PropertyInfo<string?> ContainerAllowedTypesProperty = RegisterProperty<string?>(nameof(ContainerAllowedTypes), "Allowed Item Types");
    public string? ContainerAllowedTypes
    {
        get => GetProperty(ContainerAllowedTypesProperty);
        set => SetProperty(ContainerAllowedTypesProperty, value);
    }

    public static readonly PropertyInfo<decimal> ContainerWeightReductionProperty = RegisterProperty<decimal>(nameof(ContainerWeightReduction), "Weight Reduction");
    public decimal ContainerWeightReduction
    {
        get => GetProperty(ContainerWeightReductionProperty);
        set => SetProperty(ContainerWeightReductionProperty, value);
    }

    public static readonly PropertyInfo<int> ContainerRetrievalAPProperty = RegisterProperty<int>(nameof(ContainerRetrievalAP), "Retrieval AP");
    /// <summary>Extra AP to get something out of this container for an action (0 = within reach).</summary>
    public int ContainerRetrievalAP
    {
        get => GetProperty(ContainerRetrievalAPProperty);
        set => SetProperty(ContainerRetrievalAPProperty, value);
    }

    public static readonly PropertyInfo<int?> BurnMinutesProperty = RegisterProperty<int?>(nameof(BurnMinutes), "Burns for (minutes)");
    /// <summary>
    /// A light item's burn time when full, in minutes (design/BATTLE_MAP.md stage 14: a torch, a lantern's
    /// oil, a flashlight's batteries; stored as <see cref="ItemTemplate.BurnSeconds"/>); null or 0: it
    /// doesn't burn out. Its light is a switchable item effect with a light.
    /// </summary>
    public int? BurnMinutes
    {
        get => GetProperty(BurnMinutesProperty);
        set => SetProperty(BurnMinutesProperty, value);
    }

    public static readonly PropertyInfo<string> SocketsJsonProperty = RegisterProperty<string>(nameof(SocketsJsonForRules), "Sockets");
    // The sockets, as JSON so they survive CSLA's clone
    private string SocketsJson
    {
        get => GetProperty(SocketsJsonProperty) is { Length: > 0 } json ? json : "[]";
        set => SetProperty(SocketsJsonProperty, value);
    }

    /// <summary>The sockets as stored JSON: for the editor's error text only; read and change them with <see cref="GetSockets"/>/<see cref="SetSockets"/>.</summary>
    public string SocketsJsonForRules => SocketsJson;

    /// <summary>
    /// Its sockets (design/POWERS.md "Sockets", stage 4): groups, each taking certain kinds (a Skillwire's chips, a sword's
    /// gems), permanent or not. Copies: change them with <see cref="SetSockets"/>.
    /// </summary>
    public List<ItemSocketDefinition> GetSockets() =>
        System.Text.Json.JsonSerializer.Deserialize<List<ItemSocketDefinition>>(SocketsJson) ?? [];

    /// <summary>Sets the sockets (kinds trimmed and lower-cased, blanks dropped).</summary>
    public void SetSockets(IEnumerable<ItemSocketDefinition> sockets) =>
        SocketsJson = System.Text.Json.JsonSerializer.Serialize(sockets
            .Select(g => new ItemSocketDefinition
            {
                Count = g.Count,
                Kinds = g.Kinds.Select(k => (k ?? "").Trim().ToLowerInvariant()).Where(k => k.Length > 0).Distinct().ToList(),
                Permanent = g.Permanent
            })
            .ToList());

    public static readonly PropertyInfo<string?> SocketKindProperty = RegisterProperty<string?>(nameof(SocketKind), "Goes in a socket");
    /// <summary>
    /// The kind of socket this item goes in (<see cref="SocketKinds"/>: a gem, a rune), or null: none. A skill chip is a
    /// chip without saying so.
    /// </summary>
    public string? SocketKind
    {
        get => GetProperty(SocketKindProperty);
        set => SetProperty(SocketKindProperty, string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant());
    }

    public static readonly PropertyInfo<string> PoolsJsonProperty = RegisterProperty<string>(nameof(PoolsJsonForRules), "Item pools");
    // The pools other than fuel (a battery, charges), as JSON so they survive CSLA's clone; fuel is BurnMinutes
    private string PoolsJson
    {
        get => GetProperty(PoolsJsonProperty) is { Length: > 0 } json ? json : "[]";
        set => SetProperty(PoolsJsonProperty, value);
    }

    /// <summary>The pools as stored JSON: for the editor's error text and label only; read and change them with <see cref="GetPools"/>/<see cref="SetPools"/>.</summary>
    public string PoolsJsonForRules => PoolsJson;

    /// <summary>
    /// The pools its items hold besides a light's fuel (design/POWERS.md "Built (stage 2c)": a battery, an
    /// enchantment's charges; fuel is <see cref="BurnMinutes"/>). Copies: change them with <see cref="SetPools"/>.
    /// </summary>
    public List<ItemPoolDefinition> GetPools() =>
        System.Text.Json.JsonSerializer.Deserialize<List<ItemPoolDefinition>>(PoolsJson) ?? [];

    /// <summary>Sets the pools other than fuel (any fuel pool given is left out: fuel is <see cref="BurnMinutes"/>).</summary>
    public void SetPools(IEnumerable<ItemPoolDefinition> pools) =>
        PoolsJson = System.Text.Json.JsonSerializer.Serialize(pools
            .Where(p => p.Kind != ItemPoolKinds.Fuel)
            .Select(p => new ItemPoolDefinition
            {
                Kind = (p.Kind ?? "").Trim().ToLowerInvariant(),
                Max = p.Max,
                Recharge = p.Recharge,
                RechargeAmount = p.Recharge == ItemPoolRecharge.OverTime ? p.RechargeAmount : 0,
                RechargeSeconds = p.Recharge == ItemPoolRecharge.OverTime ? p.RechargeSeconds : 0,
                RechargeSource = p.Recharge == ItemPoolRecharge.OverTime && !string.IsNullOrWhiteSpace(p.RechargeSource) ? p.RechargeSource : null
            })
            .ToList());

    public static readonly PropertyInfo<ActionTakes> UseTakesProperty = RegisterProperty<ActionTakes>(nameof(UseTakes), "Using it takes");
    /// <summary>
    /// How long using the item takes (design/ACTIONS.md "How Long an Action Takes"): one action, a full round or
    /// <see cref="UseTakesRounds"/> rounds; its On Use effects apply (a consumable is used up) when that completes.
    /// </summary>
    public ActionTakes UseTakes
    {
        get => GetProperty(UseTakesProperty);
        set => SetProperty(UseTakesProperty, value);
    }

    public static readonly PropertyInfo<int> UseTakesRoundsProperty = RegisterProperty<int>(nameof(UseTakesRounds), "Rounds");
    /// <summary>For <see cref="ActionTakes.Rounds"/>: how many rounds (2 or more).</summary>
    public int UseTakesRounds
    {
        get => GetProperty(UseTakesRoundsProperty);
        set => SetProperty(UseTakesRoundsProperty, value);
    }

    // The burn time as stored when loaded (seconds): kept as it was unless the GM changed the minutes
    public static readonly PropertyInfo<int?> LoadedBurnSecondsProperty = RegisterProperty<int?>("LoadedBurnSeconds");

    /// <summary>Whole minutes for a burn time in seconds, rounded up (as the editor shows it).</summary>
    private static int? MinutesOf(int? seconds) => seconds is > 0 and var s ? (int)Math.Min(ItemFuel.MaxBurnMinutes, (s + 59L) / 60) : null;

    /// <summary>
    /// The burn time to store, in seconds: as loaded while the minutes shown are the loaded ones (a stored
    /// 90 s isn't grown to 120 s by an unrelated edit); otherwise the minutes (none for 0 or less; at most
    /// <see cref="ItemFuel.MaxBurnMinutes"/>, so it can't overflow).
    /// </summary>
    private int? BurnSecondsToStore
    {
        get
        {
            var loaded = ReadProperty(LoadedBurnSecondsProperty);
            if (BurnMinutes == MinutesOf(loaded))
                return loaded is > 0 ? loaded : null;
            return BurnMinutes is > 0 and var minutes ? Math.Min(minutes, ItemFuel.MaxBurnMinutes) * 60 : null;
        }
    }

    /// <summary>
    /// Whether the template has a switchable while-equipped effect that gives a light: what a burn time
    /// burns (stage 14; <see cref="ItemActivationService"/> lights only a switchable one).
    /// </summary>
    public bool HasSwitchableLight =>
        Effects?.Any(e => e.IsActive && e.IsToggleable && e.Trigger == ItemEffectTrigger.WhileEquipped
            && GameMechanics.Effects.EffectLights.Of(e.BehaviorState) != null) == true;

    /// <summary>
    /// Whether the template has a while-equipped effect that gives a light (stage 14: a torch, a lantern):
    /// then it is equippable whatever its type (<see cref="EquipmentRules.IsEquippable"/>), so the editor
    /// offers its slots.
    /// </summary>
    public bool GivesLightWhenEquipped =>
        Effects?.Any(e => e.IsActive && e.Trigger == ItemEffectTrigger.WhileEquipped && GameMechanics.Effects.EffectLights.Of(e.BehaviorState) != null) == true;

    /// <summary>Whether the template has a while-equipped effect that changes sight (stage 15: darkvision goggles): equippable whatever its type, as a light.</summary>
    public bool ChangesSightWhenEquipped =>
        Effects?.Any(e => e.IsActive && e.Trigger == ItemEffectTrigger.WhileEquipped && GameMechanics.Effects.EffectVision.Of(e.BehaviorState) != null) == true;

    /// <summary>Whether a worn effect makes the template equippable whatever its type (a light or a sight item), so the editor offers its slots.</summary>
    public bool WornEffectWantsSlot => GivesLightWhenEquipped || ChangesSightWhenEquipped;

    /// <summary>An effect changed (added, edited, removed): whether a burn time has a switchable light to burn is checked again.</summary>
    protected override void OnChildChanged(Csla.Core.ChildChangedEventArgs e)
    {
        base.OnChildChanged(e);
        BusinessRules.CheckRules(BurnMinutesProperty);
    }

    public static readonly PropertyInfo<ItemEffectEditList> EffectsProperty = RegisterProperty<ItemEffectEditList>(nameof(Effects));
    /// <summary>
    /// Magic/tech effects that this item can apply to a character.
    /// These are applied based on their trigger conditions (equipped, possessed, used, etc.).
    /// </summary>
    public ItemEffectEditList Effects
    {
        get => GetProperty(EffectsProperty);
        private set => LoadProperty(EffectsProperty, value);
    }

    protected override void AddBusinessRules()
    {
        base.AddBusinessRules();

        // Required field validation
        BusinessRules.AddRule(new Required(NameProperty) { MessageText = "Name is required." });
        BusinessRules.AddRule(new ItemTypeRequiredRule(ItemTypeProperty));

        // Numeric range validation - weight and volume must be non-negative
        BusinessRules.AddRule(new MinValue<decimal>(WeightProperty, 0) { MessageText = "Weight must be non-negative." });
        BusinessRules.AddRule(new MinValue<decimal>(VolumeProperty, 0) { MessageText = "Volume must be non-negative." });
        BusinessRules.AddRule(new MinValue<int>(ContainerRetrievalAPProperty, 0) { MessageText = "Retrieval AP must be non-negative." });
        BusinessRules.AddRule(new MinValue<int>(ReachProperty, GameRules.MeleeReach) { MessageText = $"Melee reach must be Range {GameRules.MeleeReach} to {GameRules.MaxMeleeReach}." });
        BusinessRules.AddRule(new MaxValue<int>(ReachProperty, GameRules.MaxMeleeReach) { MessageText = $"Melee reach must be Range {GameRules.MeleeReach} to {GameRules.MaxMeleeReach}." });
        BusinessRules.AddRule(new Combat.ActionTakesRule(UseTakesProperty, UseTakesRoundsProperty));
        BusinessRules.AddRule(new Dependency(UseTakesRoundsProperty, UseTakesProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Lambda(BurnMinutesProperty, context =>
        {
            if (context.Target is not ItemTemplateEdit template)
                return;
            var minutes = template.ReadProperty(BurnMinutesProperty);
            if (minutes is < 0 or > ItemFuel.MaxBurnMinutes)
                context.AddErrorResult($"The burn time must be 0 to {ItemFuel.MaxBurnMinutes:N0} minutes.");
            // A burn time burns only while a switchable light is lit: without one it would do nothing
            else if (minutes > 0 && !template.HasSwitchableLight)
                context.AddErrorResult("A burn time needs a switchable light (Effects tab: while equipped, gives light, the wearer can switch it on and off).");
        }));

        BusinessRules.AddRule(new Csla.Rules.CommonRules.Lambda(SocketsJsonProperty, context =>
        {
            if (context.Target is ItemTemplateEdit template && ItemSockets.SettingsRefusal(template.GetSockets()) is { } refusal)
                context.AddErrorResult(refusal);
        }));

        BusinessRules.AddRule(new Csla.Rules.CommonRules.Lambda(PoolsJsonProperty, context =>
        {
            if (context.Target is ItemTemplateEdit template && ItemPools.Refusal(template.GetPools()) is { } refusal)
                context.AddErrorResult(refusal);
        }));

        // A ranged weapon's or a round's hit effect plays on the target, at a point: one that travels from a
        // start would show nothing (stage 25 review)
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Lambda(CustomPropertiesProperty, context =>
        {
            if (context.Target is not ItemTemplateEdit template)
                return;
            var json = template.ReadProperty(CustomPropertiesProperty);
            var impact = Combat.RangedWeaponProperties.FromJson(json)?.ImpactEffect ?? Combat.AmmunitionProperties.FromJson(json)?.ImpactEffect;
            if (Map.MapEffectNames.Travels(Map.MapEffectNames.Normalize(impact)))
                context.AddErrorResult(Map.MapEffectNames.ImpactTravels);
        }));

        // Container capacity validation - warning when container has no capacity set
        BusinessRules.AddRule(new ContainerCapacityWarningRule(IsContainerProperty, ContainerMaxWeightProperty, ContainerMaxVolumeProperty));

        // Ammo container validation - ammo containers cannot be stackable
        BusinessRules.AddRule(new AmmoContainerNotStackableRule(ItemTypeProperty, IsStackableProperty));
    }

    [Create]
    private async Task Create([Inject] IChildDataPortal<ItemEffectEditList> effectsPortal)
    {
        using (BypassPropertyChecks)
        {
            Id = 0;
            Name = string.Empty;
            Description = string.Empty;
            ShortDescription = string.Empty;
            ItemType = ItemType.Miscellaneous;
            WeaponType = WeaponType.None;
            EquipmentSlot = EquipmentSlot.None;
            EquipmentSlots = [];
            OccupiesAllSlots = false;
            Weight = 0;
            Volume = 0;
            Value = 0;
            IsStackable = false;
            MaxStackSize = 1;
            HasDurability = false;
            MaxDurability = 0;
            Rarity = ItemRarity.Common;
            IsActive = true;
            IsVirtual = false;
            Tags = null;
            RelatedSkill = null;
            MinSkillLevel = 0;
            DamageClass = 1;
            DamageType = string.Empty;
            SVModifier = 0;
            AVModifier = 0;
            DodgeModifier = 0;
            Range = null;
            Reach = GameRules.MeleeReach;
            ArmorAbsorption = null;
            WeaponDamage = null;
            CustomProperties = null;
            IsContainer = false;
            ContainerMaxWeight = null;
            ContainerMaxVolume = null;
            ContainerAllowedTypes = null;
            ContainerWeightReduction = 1.0m;
            Effects = effectsPortal.CreateChild();
        }
        BusinessRules.CheckRules();
        await Task.CompletedTask;
    }

    [Fetch]
    private async Task Fetch(int id, [Inject] IItemTemplateDal dal, [Inject] IChildDataPortal<ItemEffectEditList> effectsPortal)
    {
        var data = await dal.GetTemplateAsync(id)
            ?? throw new InvalidOperationException($"ItemTemplate {id} not found");
        LoadFromDto(data, effectsPortal);
    }

    private void LoadFromDto(ItemTemplate data, IChildDataPortal<ItemEffectEditList>? effectsPortal = null)
    {
        using (BypassPropertyChecks)
        {
            Id = data.Id;
            Name = data.Name;
            Description = data.Description;
            ShortDescription = data.ShortDescription;
            ItemType = data.ItemType;
            WeaponType = data.WeaponType;
            EquipmentSlot = data.EquipmentSlot;
            EquipmentSlots = new List<EquipmentSlot>(data.EquipmentSlots);
            OccupiesAllSlots = data.OccupiesAllSlots;
            Weight = data.Weight;
            Volume = data.Volume;
            Value = data.Value;
            IsStackable = data.IsStackable;
            MaxStackSize = data.MaxStackSize;
            HasDurability = data.HasDurability;
            MaxDurability = data.MaxDurability;
            Rarity = data.Rarity;
            IsActive = data.IsActive;
            IsVirtual = data.IsVirtual;
            Tags = data.Tags;
            RelatedSkill = data.RelatedSkill;
            MinSkillLevel = data.MinSkillLevel;
            DamageClass = data.DamageClass;
            DamageType = data.DamageType ?? string.Empty;
            SVModifier = data.SVModifier;
            AVModifier = data.AVModifier;
            DodgeModifier = data.DodgeModifier;
            Range = data.Range;
            Reach = Combat.MeleeReach.Clamp(data.Reach);
            ArmorAbsorption = data.ArmorAbsorption;
            // Migrate legacy single-type weapon damage to multi-type JSON
            if (!string.IsNullOrWhiteSpace(data.WeaponDamage))
            {
                WeaponDamage = data.WeaponDamage;
            }
            else if (!string.IsNullOrWhiteSpace(data.DamageType) || data.SVModifier != 0)
            {
                var profile = Combat.WeaponDamageProfile.FromLegacy(data.DamageType, data.SVModifier);
                WeaponDamage = profile?.ToJson();
            }
            else
            {
                WeaponDamage = null;
            }
            CustomProperties = data.CustomProperties;
            IsContainer = data.IsContainer;
            ContainerMaxWeight = data.ContainerMaxWeight;
            ContainerMaxVolume = data.ContainerMaxVolume;
            ContainerAllowedTypes = data.ContainerAllowedTypes;
            ContainerWeightReduction = data.ContainerWeightReduction;
            ContainerRetrievalAP = data.ContainerRetrievalAP;
            LoadProperty(LoadedBurnSecondsProperty, data.BurnSeconds is > 0 ? data.BurnSeconds : null);
            BurnMinutes = MinutesOf(data.BurnSeconds);
            LoadProperty(SocketsJsonProperty, System.Text.Json.JsonSerializer.Serialize(data.Sockets ?? []));
            LoadProperty(SocketKindProperty, data.SocketKind);
            LoadProperty(PoolsJsonProperty, System.Text.Json.JsonSerializer.Serialize(
                (data.Pools ?? []).Where(p => p.Kind != ItemPoolKinds.Fuel).ToList()));
            UseTakes = data.UseTakes;
            UseTakesRounds = data.UseTakesRounds;

            // Load effects child collection
            if (effectsPortal != null)
            {
                Effects = effectsPortal.FetchChild(data.Effects ?? []);
            }
        }
        BusinessRules.CheckRules();
    }

    [Insert]
    private async Task Insert([Inject] IItemTemplateDal dal)
    {
        // If EquipmentSlots is empty but the legacy EquipmentSlot is set, derive the list from it
        var effectiveSlots = EquipmentSlots.Count > 0
            ? EquipmentSlots
            : (EquipmentSlot != EquipmentSlot.None ? new List<EquipmentSlot> { EquipmentSlot } : new List<EquipmentSlot>());

        var dto = new ItemTemplate
        {
            Name = Name,
            Description = Description,
            ShortDescription = ShortDescription,
            ItemType = ItemType,
            WeaponType = WeaponType,
            EquipmentSlots = new List<EquipmentSlot>(effectiveSlots),
            OccupiesAllSlots = OccupiesAllSlots,
            EquipmentSlot = effectiveSlots.Count > 0 ? effectiveSlots[0] : EquipmentSlot.None,
            Weight = Weight,
            Volume = Volume,
            Value = Value,
            IsStackable = IsStackable,
            MaxStackSize = MaxStackSize,
            HasDurability = HasDurability,
            MaxDurability = MaxDurability,
            Rarity = Rarity,
            IsActive = IsActive,
            IsVirtual = IsVirtual,
            Tags = Tags,
            RelatedSkill = RelatedSkill,
            MinSkillLevel = MinSkillLevel,
            DamageClass = DamageClass,
            DamageType = DamageType,
            SVModifier = SVModifier,
            AVModifier = AVModifier,
            DodgeModifier = DodgeModifier,
            Range = Range,
            Reach = Reach,
            ArmorAbsorption = ArmorAbsorption,
            WeaponDamage = WeaponDamage,
            CustomProperties = CustomProperties,
            IsContainer = IsContainer,
            ContainerMaxWeight = ContainerMaxWeight,
            ContainerMaxVolume = ContainerMaxVolume,
            ContainerAllowedTypes = ContainerAllowedTypes,
            ContainerWeightReduction = ContainerWeightReduction,
            ContainerRetrievalAP = ContainerRetrievalAP,
            Sockets = GetSockets(),
            SocketKind = SocketKind,
            // Pools first: the burn time adds the fuel pool to them
            Pools = GetPools(),
            BurnSeconds = BurnSecondsToStore,
            UseTakes = UseTakes,
            UseTakesRounds = UseTakes == ActionTakes.Rounds ? UseTakesRounds : 0,
            Effects = Effects?.ToDtoList() ?? []
        };

        var result = await dal.SaveTemplateAsync(dto);
        using (BypassPropertyChecks)
        {
            Id = result.Id;
        }
        LoadProperty(LoadedBurnSecondsProperty, dto.BurnSeconds);
    }

    [Update]
    private async Task Update([Inject] IItemTemplateDal dal)
    {
        // If EquipmentSlots is empty but the legacy EquipmentSlot is set, derive the list from it
        var effectiveSlots = EquipmentSlots.Count > 0
            ? EquipmentSlots
            : (EquipmentSlot != EquipmentSlot.None ? new List<EquipmentSlot> { EquipmentSlot } : new List<EquipmentSlot>());

        // Start from the stored template so fields this object does not expose
        // (SkillBonuses, AttributeModifiers) survive the save. The
        // SQLite DAL replaces the whole JSON record, so a fresh DTO would wipe them.
        var dto = await dal.GetTemplateAsync(Id);
        dto.Id = Id;
        dto.Name = Name;
        dto.Description = Description;
        dto.ShortDescription = ShortDescription;
        dto.ItemType = ItemType;
        dto.WeaponType = WeaponType;
        dto.EquipmentSlots = new List<EquipmentSlot>(effectiveSlots);
        dto.OccupiesAllSlots = OccupiesAllSlots;
        dto.EquipmentSlot = effectiveSlots.Count > 0 ? effectiveSlots[0] : EquipmentSlot.None;
        dto.Weight = Weight;
        dto.Volume = Volume;
        dto.Value = Value;
        dto.IsStackable = IsStackable;
        dto.MaxStackSize = MaxStackSize;
        dto.HasDurability = HasDurability;
        dto.MaxDurability = MaxDurability;
        dto.Rarity = Rarity;
        dto.IsActive = IsActive;
        dto.IsVirtual = IsVirtual;
        dto.Tags = Tags;
        dto.RelatedSkill = RelatedSkill;
        dto.MinSkillLevel = MinSkillLevel;
        dto.DamageClass = DamageClass;
        dto.DamageType = DamageType;
        dto.SVModifier = SVModifier;
        dto.AVModifier = AVModifier;
        dto.DodgeModifier = DodgeModifier;
        dto.Range = Range;
        dto.Reach = Reach;
        dto.ArmorAbsorption = ArmorAbsorption;
        dto.WeaponDamage = WeaponDamage;
        dto.CustomProperties = CustomProperties;
        dto.IsContainer = IsContainer;
        dto.ContainerMaxWeight = ContainerMaxWeight;
        dto.ContainerMaxVolume = ContainerMaxVolume;
        dto.ContainerAllowedTypes = ContainerAllowedTypes;
        dto.ContainerWeightReduction = ContainerWeightReduction;
        dto.ContainerRetrievalAP = ContainerRetrievalAP;
        dto.Sockets = GetSockets();
        dto.SocketKind = SocketKind;
        // Pools first: the burn time adds the fuel pool to them
        dto.Pools = GetPools();
        dto.BurnSeconds = BurnSecondsToStore;
        dto.UseTakes = UseTakes;
        dto.UseTakesRounds = UseTakes == ActionTakes.Rounds ? UseTakesRounds : 0;
        dto.Effects = Effects?.ToDtoList() ?? [];

        await dal.SaveTemplateAsync(dto);
        LoadProperty(LoadedBurnSecondsProperty, dto.BurnSeconds);
    }

    [Delete]
    private async Task Delete(int id, [Inject] IItemTemplateDal dal)
    {
        await dal.DeactivateTemplateAsync(id);
    }
}

/// <summary>
/// Validates that ItemType is not the default value (must be explicitly set).
/// </summary>
public class ItemTypeRequiredRule : BusinessRule
{
    public ItemTypeRequiredRule(IPropertyInfo primaryProperty)
        : base(primaryProperty)
    {
        InputProperties.Add(primaryProperty);
    }

    protected override void Execute(IRuleContext context)
    {
        var value = (ItemType)context.InputPropertyValues[PrimaryProperty]!;
        if (value == default)
        {
            context.AddErrorResult("ItemType is required.");
        }
    }
}

/// <summary>
/// Warning rule that flags containers without capacity defined.
/// Per CONTEXT.md: Warning, not error - allows GM flexibility.
/// </summary>
public class ContainerCapacityWarningRule : BusinessRule
{
    private readonly IPropertyInfo _containerMaxWeightProperty;
    private readonly IPropertyInfo _containerMaxVolumeProperty;

    public ContainerCapacityWarningRule(
        IPropertyInfo isContainerProperty,
        IPropertyInfo containerMaxWeightProperty,
        IPropertyInfo containerMaxVolumeProperty)
        : base(isContainerProperty)
    {
        _containerMaxWeightProperty = containerMaxWeightProperty;
        _containerMaxVolumeProperty = containerMaxVolumeProperty;
        InputProperties.Add(isContainerProperty);
        InputProperties.Add(containerMaxWeightProperty);
        InputProperties.Add(containerMaxVolumeProperty);
    }

    protected override void Execute(IRuleContext context)
    {
        var isContainer = (bool)context.InputPropertyValues[PrimaryProperty]!;
        if (!isContainer)
            return;

        var maxWeight = context.InputPropertyValues[_containerMaxWeightProperty] as decimal?;
        var maxVolume = context.InputPropertyValues[_containerMaxVolumeProperty] as decimal?;

        if ((maxWeight == null || maxWeight <= 0) && (maxVolume == null || maxVolume <= 0))
        {
            context.AddWarningResult("Container has no capacity defined. Consider setting ContainerMaxWeight or ContainerMaxVolume.");
        }
    }
}

/// <summary>
/// Validation rule that prevents ammo containers from being stackable.
/// Ammo containers track their current ammunition count and cannot be stacked.
/// </summary>
public class AmmoContainerNotStackableRule : BusinessRule
{
    private readonly IPropertyInfo _itemTypeProperty;

    public AmmoContainerNotStackableRule(
        IPropertyInfo itemTypeProperty,
        IPropertyInfo isStackableProperty)
        : base(isStackableProperty)  // Primary property is IsStackable so error appears there
    {
        _itemTypeProperty = itemTypeProperty;
        InputProperties.Add(itemTypeProperty);
        InputProperties.Add(isStackableProperty);
        // Re-check when either property changes
        AffectedProperties.Add(isStackableProperty);
    }

    protected override void Execute(IRuleContext context)
    {
        var itemType = (ItemType)context.InputPropertyValues[_itemTypeProperty]!;
        var isStackable = (bool)context.InputPropertyValues[PrimaryProperty]!;

        if (itemType == ItemType.AmmoContainer && isStackable)
        {
            context.AddErrorResult("Ammo containers cannot be stackable because they track their current ammunition count.");
        }
    }
}
