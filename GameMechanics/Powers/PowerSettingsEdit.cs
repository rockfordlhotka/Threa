using System;
using System.Collections.Generic;
using System.Linq;
using Csla;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// The owner of a power's settings (a skill definition now, an item effect later), told when a setting
/// that its own rules read changes.
/// </summary>
public interface IPowerOwner
{
    /// <summary>The power's speed changed (an instant takes a phase: the owner's <c>Takes</c> rule reads it).</summary>
    void PowerSpeedChanged();
}

/// <summary>
/// A power's settings, edited (design/POWERS.md "A power's settings"): a child of its owner, saved with it as
/// a <see cref="PowerSettings"/>. Activation (stage 3) reads the stored settings; this only edits them.
/// </summary>
[Serializable]
public class PowerSettingsEdit : BusinessBase<PowerSettingsEdit>
{
    public static readonly PropertyInfo<PowerCostEditList> PoolCostsProperty = RegisterProperty<PowerCostEditList>(nameof(PoolCosts));
    /// <summary>Colored costs: mana from one or more schools (decision 14).</summary>
    public PowerCostEditList PoolCosts
    {
        get => GetProperty(PoolCostsProperty);
        private set => LoadProperty(PoolCostsProperty, value);
    }

    public static readonly PropertyInfo<int> GenericCostProperty = RegisterProperty<int>(nameof(GenericCost));
    /// <summary>Generic mana: each point paid with any school's mana, or 2 AP, or 1 AP + 1 FAT (decision 31).</summary>
    public int GenericCost
    {
        get => GetProperty(GenericCostProperty);
        set => SetProperty(GenericCostProperty, value);
    }

    public static readonly PropertyInfo<bool> VariableCostProperty = RegisterProperty<bool>(nameof(VariableCost));
    /// <summary>Whether the cost has a variable X, power chosen and paid before the roll (decision 40).</summary>
    public bool VariableCost
    {
        get => GetProperty(VariableCostProperty);
        set => SetProperty(VariableCostProperty, value);
    }

    public static readonly PropertyInfo<PowerSpeed> SpeedProperty = RegisterProperty<PowerSpeed>(nameof(Speed));
    public PowerSpeed Speed
    {
        get => GetProperty(SpeedProperty);
        set => SetProperty(SpeedProperty, value);
    }

    public static readonly PropertyInfo<bool> GesturesProperty = RegisterProperty<bool>(nameof(Gestures));
    public bool Gestures
    {
        get => GetProperty(GesturesProperty);
        set => SetProperty(GesturesProperty, value);
    }

    public static readonly PropertyInfo<bool> VocalsProperty = RegisterProperty<bool>(nameof(Vocals));
    public bool Vocals
    {
        get => GetProperty(VocalsProperty);
        set => SetProperty(VocalsProperty, value);
    }

    public static readonly PropertyInfo<PowerComponentEditList> ComponentsProperty = RegisterProperty<PowerComponentEditList>(nameof(Components));
    /// <summary>Items the casting uses up.</summary>
    public PowerComponentEditList Components
    {
        get => GetProperty(ComponentsProperty);
        private set => LoadProperty(ComponentsProperty, value);
    }

    public static readonly PropertyInfo<PowerCheckKind> CheckKindProperty = RegisterProperty<PowerCheckKind>(nameof(CheckKind));
    public PowerCheckKind CheckKind
    {
        get => GetProperty(CheckKindProperty);
        set => SetProperty(CheckKindProperty, value);
    }

    public static readonly PropertyInfo<int> CheckTVProperty = RegisterProperty<int>(nameof(CheckTV));
    /// <summary>A fixed-TV check's TV.</summary>
    public int CheckTV
    {
        get => GetProperty(CheckTVProperty);
        set => SetProperty(CheckTVProperty, value);
    }

    public static readonly PropertyInfo<string?> ResistWithProperty = RegisterProperty<string?>(nameof(ResistWith));
    /// <summary>The attribute (e.g. WIL) or skill a target resists with.</summary>
    public string? ResistWith
    {
        get => GetProperty(ResistWithProperty);
        set => SetProperty(ResistWithProperty, value);
    }

    public static readonly PropertyInfo<PowerDeliveryKind> DeliveryProperty = RegisterProperty<PowerDeliveryKind>(nameof(Delivery));
    public PowerDeliveryKind Delivery
    {
        get => GetProperty(DeliveryProperty);
        set => SetProperty(DeliveryProperty, value);
    }

    public static readonly PropertyInfo<int> RangeProperty = RegisterProperty<int>(nameof(Range));
    /// <summary>A range value as a weapon's (0: touch).</summary>
    public int Range
    {
        get => GetProperty(RangeProperty);
        set => SetProperty(RangeProperty, value);
    }

    public static readonly PropertyInfo<double?> AreaMetersProperty = RegisterProperty<double?>(nameof(AreaMeters));
    /// <summary>An area's or place's radius in meters.</summary>
    public double? AreaMeters
    {
        get => GetProperty(AreaMetersProperty);
        set => SetProperty(AreaMetersProperty, value);
    }

    public static readonly PropertyInfo<PowerAreaShape> AreaShapeProperty = RegisterProperty<PowerAreaShape>(nameof(AreaShape));
    /// <summary>An area's shape: a circle, a cone or a line from the caster (design/POWERS.md stage 6).</summary>
    public PowerAreaShape AreaShape
    {
        get => GetProperty(AreaShapeProperty);
        set => SetProperty(AreaShapeProperty, value);
    }

    public static readonly PropertyInfo<int> ChainJumpsProperty = RegisterProperty<int>(nameof(ChainJumps));
    /// <summary>A chain: how many more targets after the first.</summary>
    public int ChainJumps
    {
        get => GetProperty(ChainJumpsProperty);
        set => SetProperty(ChainJumpsProperty, value);
    }

    public static readonly PropertyInfo<double?> ChainMetersProperty = RegisterProperty<double?>(nameof(ChainMeters));
    /// <summary>A chain: the longest jump, meters, from one target to the next.</summary>
    public double? ChainMeters
    {
        get => GetProperty(ChainMetersProperty);
        set => SetProperty(ChainMetersProperty, value);
    }

    public static readonly PropertyInfo<PowerPlaceWhen> PlaceWhenProperty = RegisterProperty<PowerPlaceWhen>(nameof(PlaceWhen));
    /// <summary>A place: when it acts on someone in it (design/POWERS.md stage 7).</summary>
    public PowerPlaceWhen PlaceWhen
    {
        get => GetProperty(PlaceWhenProperty);
        set => SetProperty(PlaceWhenProperty, value);
    }

    public static readonly PropertyInfo<int?> PlaceSecondsProperty = RegisterProperty<int?>(nameof(PlaceSeconds));
    /// <summary>A place: how long a place with a duration lasts, in game seconds.</summary>
    public int? PlaceSeconds
    {
        get => GetProperty(PlaceSecondsProperty);
        set => SetProperty(PlaceSecondsProperty, value);
    }

    public static readonly PropertyInfo<MapTerrain> PlaceTerrainProperty = RegisterProperty<MapTerrain>(nameof(PlaceTerrain));
    /// <summary>A place: the terrain it makes: difficult (a web, a bog), impassable (a pit) or clear (a bridge).</summary>
    public MapTerrain PlaceTerrain
    {
        get => GetProperty(PlaceTerrainProperty);
        set => SetProperty(PlaceTerrainProperty, value);
    }

    /// <summary>Whether a place acts only on someone coming in, on ground nobody can walk into: then it acts when it is
    /// cast and on anyone pushed in, which the skill editor says.</summary>
    public bool ActsOnlyOnThePushed =>
        Delivery == PowerDeliveryKind.Place && PlaceTerrain == MapTerrain.Impassable && PlaceWhen == PowerPlaceWhen.Enters;

    public static readonly PropertyInfo<bool> PlaceDarknessProperty = RegisterProperty<bool>(nameof(PlaceDarkness));
    /// <summary>A place: whether it is magical darkness.</summary>
    public bool PlaceDarkness
    {
        get => GetProperty(PlaceDarknessProperty);
        set => SetProperty(PlaceDarknessProperty, value);
    }

    public static readonly PropertyInfo<int?> EffectTemplateIdProperty = RegisterProperty<int?>(nameof(EffectTemplateId));
    /// <summary>The effect template put on the target, if any.</summary>
    public int? EffectTemplateId
    {
        get => GetProperty(EffectTemplateIdProperty);
        set => SetProperty(EffectTemplateIdProperty, value);
    }

    public static readonly PropertyInfo<string?> DamageTypeProperty = RegisterProperty<string?>(nameof(DamageType));
    /// <summary>SV damage's type (a <see cref="Combat.DamageType"/> name), if it does damage.</summary>
    public string? DamageType
    {
        get => GetProperty(DamageTypeProperty);
        set => SetProperty(DamageTypeProperty, value);
    }

    public static readonly PropertyInfo<int> BaseDamageProperty = RegisterProperty<int>(nameof(BaseDamage));
    /// <summary>The power's own base damage, free like a weapon's (decision 61), with SV damage only.</summary>
    public int BaseDamage
    {
        get => GetProperty(BaseDamageProperty);
        set => SetProperty(BaseDamageProperty, value);
    }

    public static readonly PropertyInfo<bool> VisibleProperty = RegisterProperty<bool>(nameof(Visible));
    /// <summary>
    /// Whether what it does can be seen (fire, fog; not silence; decision 80): only then is its place drawn and its map
    /// effects played on players' maps. On by default; a place of darkness is always seen (<see cref="PowerCasting.IsVisible"/>).
    /// </summary>
    public bool Visible
    {
        get => GetProperty(VisibleProperty);
        set => SetProperty(VisibleProperty, value);
    }

    public static readonly PropertyInfo<PowerScale> ScaleProperty = RegisterProperty<PowerScale>(nameof(Scale));
    /// <summary>The RV scale its outcome reads from the SV (stage 5d, <see cref="PowerScales"/>).</summary>
    public PowerScale Scale
    {
        get => GetProperty(ScaleProperty);
        set => SetProperty(ScaleProperty, value);
    }

    public static readonly PropertyInfo<PowerHealing> HealingProperty = RegisterProperty<PowerHealing>(nameof(Healing));
    public PowerHealing Healing
    {
        get => GetProperty(HealingProperty);
        set => SetProperty(HealingProperty, value);
    }

    public static readonly PropertyInfo<bool> PumpFatigueProperty = RegisterProperty<bool>(nameof(PumpFatigue));
    /// <summary>Whether straight FAT can be pumped after a success (decision 32).</summary>
    public bool PumpFatigue
    {
        get => GetProperty(PumpFatigueProperty);
        set => SetProperty(PumpFatigueProperty, value);
    }

    public static readonly PropertyInfo<PowerPumpBuys> PumpBuysProperty = RegisterProperty<PowerPumpBuys>(nameof(PumpBuys));
    public PowerPumpBuys PumpBuys
    {
        get => GetProperty(PumpBuysProperty);
        set => SetProperty(PumpBuysProperty, value);
    }

    public static readonly PropertyInfo<string?> PumpDescriptionProperty = RegisterProperty<string?>(nameof(PumpDescription));
    /// <summary>How much each pumped FAT buys, in the GM's words.</summary>
    public string? PumpDescription
    {
        get => GetProperty(PumpDescriptionProperty);
        set => SetProperty(PumpDescriptionProperty, value);
    }

    public static readonly PropertyInfo<bool> IsRitualProperty = RegisterProperty<bool>(nameof(IsRitual));
    /// <summary>Whether the power is a ritual (design/POWERS.md decision 59): its timing is an extended action,
    /// its power gathered over the steps, and its TV uncapped (decisions 52, 59).</summary>
    public bool IsRitual
    {
        get => GetProperty(IsRitualProperty);
        set => SetProperty(IsRitualProperty, value);
    }

    public static readonly PropertyInfo<int> RitualStepTVProperty = RegisterProperty<int>(nameof(RitualStepTV));
    /// <summary>A ritual's step TV: the TV a step is rolled against (default the standard TV 8, decision 60).</summary>
    public int RitualStepTV
    {
        get => GetProperty(RitualStepTVProperty);
        set => SetProperty(RitualStepTVProperty, value);
    }

    public static readonly PropertyInfo<int> RitualStepTVRiseProperty = RegisterProperty<int>(nameof(RitualStepTVRise));
    /// <summary>A ritual's step TV rise: how much the step TV rises after each step taken (0: it doesn't).</summary>
    public int RitualStepTVRise
    {
        get => GetProperty(RitualStepTVRiseProperty);
        set => SetProperty(RitualStepTVRiseProperty, value);
    }

    public static readonly PropertyInfo<int> RitualStepSecondsProperty = RegisterProperty<int>(nameof(RitualStepSeconds));
    /// <summary>A ritual's step time: how long one step takes in game seconds (default 60, a minute).</summary>
    public int RitualStepSeconds
    {
        get => GetProperty(RitualStepSecondsProperty);
        set => SetProperty(RitualStepSecondsProperty, value);
    }

    public static readonly PropertyInfo<int> RitualRiskPerFailureProperty = RegisterProperty<int>(nameof(RitualRiskPerFailure));
    /// <summary>A ritual's risk per failed step: how much a failed step adds (default 1; decision 27).</summary>
    public int RitualRiskPerFailure
    {
        get => GetProperty(RitualRiskPerFailureProperty);
        set => SetProperty(RitualRiskPerFailureProperty, value);
    }

    public static readonly PropertyInfo<int> RitualPowerPerRiskProperty = RegisterProperty<int>(nameof(RitualPowerPerRisk));
    /// <summary>A ritual's risk per multiple of the power held (default 5, 0: the power adds no risk; decisions
    /// 27 and 60): every time the power the steps hold passes another multiple of it, the risk rises by 1.</summary>
    public int RitualPowerPerRisk
    {
        get => GetProperty(RitualPowerPerRiskProperty);
        set => SetProperty(RitualPowerPerRiskProperty, value);
    }

    public static readonly PropertyInfo<PowerLastingKind> LastingProperty = RegisterProperty<PowerLastingKind>(nameof(Lasting));
    public PowerLastingKind Lasting
    {
        get => GetProperty(LastingProperty);
        set => SetProperty(LastingProperty, value);
    }

    public static readonly PropertyInfo<PowerSustainTier> SustainTierProperty = RegisterProperty<PowerSustainTier>(nameof(SustainTier));
    public PowerSustainTier SustainTier
    {
        get => GetProperty(SustainTierProperty);
        set => SetProperty(SustainTierProperty, value);
    }

    public static readonly PropertyInfo<string> TagsTextProperty = RegisterProperty<string>(nameof(TagsText));
    /// <summary>The tags, comma-separated (one property, so a change is tracked).</summary>
    public string TagsText
    {
        get => GetProperty(TagsTextProperty);
        private set => SetProperty(TagsTextProperty, value);
    }

    /// <summary>The power's tags (<see cref="PowerTags"/>).</summary>
    public IReadOnlyList<string> Tags => SplitTags(TagsText);

    public bool HasTag(string tag) => Tags.Contains(tag);

    /// <summary>Gives the power a tag or takes it away.</summary>
    public void SetTag(string tag, bool on)
    {
        var tags = Tags.Where(t => t != tag).ToList();
        if (on)
            tags.Add(tag);
        TagsText = JoinTags(tags);
    }

    public static readonly PropertyInfo<string> DispelTagsTextProperty = RegisterProperty<string>(nameof(DispelTagsText));
    /// <summary>The tags the power's dispel removes effects with, comma-separated (one property, so a change is
    /// tracked; design/POWERS.md "Built (stage 11)").</summary>
    public string? DispelTagsText
    {
        get => GetProperty(DispelTagsTextProperty);
        private set => SetProperty(DispelTagsTextProperty, value);
    }

    /// <summary>
    /// The tags the power removes effects with when it lands (<see cref="PowerTags"/>), in their canonical
    /// names: what is read and what is stored is normalized with <see cref="PowerTags.Clean"/>, so the rule
    /// (<see cref="DispelTagsRule"/>) and a dispel's matching (<see cref="PowerDispel.RemoveTagged"/>, which
    /// compares case-insensitively) agree whatever case the tag was given in (review finding 8).
    /// </summary>
    public IReadOnlyList<string> DispelTags => PowerTags.Clean(SplitTags(DispelTagsText)) ?? [];

    public bool HasDispelTag(string tag) =>
        DispelTags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Gives the power's dispel a tag or takes it away (design/POWERS.md "Built (stage 11)"): the comparison is
    /// case-insensitive and the tag is stored in its canonical <see cref="PowerTags"/> name.
    /// </summary>
    public void SetDispelTag(string tag, bool on)
    {
        var tags = DispelTags.Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)).ToList();
        if (on)
            tags.Add(PowerTags.All.FirstOrDefault(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)) ?? tag);
        DispelTagsText = JoinTags(tags);
    }

    /// <summary>
    /// Back to fresh settings: for a skill that stops being a power, so settings it no longer shows (or saves) can't
    /// hold it back with their rules.
    /// </summary>
    internal void Reset()
    {
        PoolCosts.Clear();
        Components.Clear();
        GenericCost = 0;
        Speed = PowerSpeed.Sorcery;
        Gestures = false;
        Vocals = false;
        CheckKind = PowerCheckKind.FixedTV;
        CheckTV = GameRules.StandardTV;
        ResistWith = null;
        Delivery = PowerDeliveryKind.Self;
        Range = 0;
        AreaMeters = null;
        AreaShape = PowerAreaShape.Circle;
        ChainJumps = 0;
        ChainMeters = null;
        PlaceWhen = PowerPlaceWhen.EntersOrEndsRound;
        PlaceSeconds = null;
        PlaceTerrain = MapTerrain.Normal;
        PlaceDarkness = false;
        EffectTemplateId = null;
        DamageType = null;
        BaseDamage = 0;
        Visible = true;
        Scale = PowerScale.None;
        Healing = PowerHealing.None;
        VariableCost = false;
        PumpFatigue = false;
        PumpBuys = PowerPumpBuys.None;
        PumpDescription = null;
        IsRitual = false;
        RitualStepTV = GameRules.StandardTV;
        RitualStepTVRise = 0;
        RitualStepSeconds = GameRules.SecondsPerMinute;
        RitualRiskPerFailure = 1;
        RitualPowerPerRisk = 5;
        Lasting = PowerLastingKind.Instant;
        SustainTier = PowerSustainTier.Minor;
        TagsText = string.Empty;
        DispelTagsText = string.Empty;
    }

    /// <summary>Gives the power its category's tag (a spell is magical) if it has no tags yet.</summary>
    internal void DefaultTagsFor(SkillCategory category)
    {
        if (Tags.Count == 0 && PowerTags.DefaultFor(category) is { } tag)
            TagsText = tag;
    }

    private static List<string> SplitTags(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    private static string JoinTags(IEnumerable<string> tags) => string.Join(",", tags.Distinct());

    protected override void OnPropertyChanged(Csla.Core.IPropertyInfo propertyInfo)
    {
        base.OnPropertyChanged(propertyInfo);
        if (propertyInfo == SpeedProperty && Parent is IPowerOwner owner)
            owner.PowerSpeedChanged();
    }

    /// <summary>
    /// The pool costs list or one of its costs changed (a cost added, removed or edited, its pool or amount
    /// changed): the ritual rule is re-run - RitualRule reads the list's costs, but the list changing doesn't
    /// change the PoolCosts property itself, so the rule engine isn't told by it. It was a lambda on the list's
    /// CollectionChanged, which CSLA's clone on save loses and which never fires when an existing cost's pool
    /// changes; the child change is the re-check.
    /// </summary>
    protected override void OnChildChanged(Csla.Core.ChildChangedEventArgs e)
    {
        base.OnChildChanged(e);
        if (e.ChildObject is PowerCostEditList or PowerCostEdit)
            BusinessRules.CheckRules(PoolCostsProperty);
    }

    protected override void AddBusinessRules()
    {
        base.AddBusinessRules();
        BusinessRules.AddRule(new Csla.Rules.CommonRules.MinValue<int>(GenericCostProperty, 0));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.MinValue<int>(BaseDamageProperty, 0));
        BusinessRules.AddRule(new RangeRule());
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(DeliveryProperty, RangeProperty));
        BusinessRules.AddRule(new CheckRule());
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(CheckKindProperty, CheckTVProperty, ResistWithProperty));
        BusinessRules.AddRule(new AreaRule());
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(DeliveryProperty, AreaMetersProperty));
        BusinessRules.AddRule(new ChainRule());
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(DeliveryProperty, ChainJumpsProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(ChainMetersProperty, ChainJumpsProperty));
        BusinessRules.AddRule(new PlaceRule());
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(DeliveryProperty, PlaceSecondsProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(LastingProperty, PlaceSecondsProperty));
        BusinessRules.AddRule(new PumpRule());
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(PumpFatigueProperty, PumpBuysProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(VariableCostProperty, PumpBuysProperty));
        BusinessRules.AddRule(new RitualRule());
        BusinessRules.AddRule(new DispelTagsRule());
        // Ticking the ritual on or off re-reads the settings its lifting of the caps touches (decisions 52, 59)
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(IsRitualProperty, CheckTVProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(IsRitualProperty, RangeProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(IsRitualProperty, AreaMetersProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(IsRitualProperty, ChainMetersProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(IsRitualProperty, PlaceSecondsProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(IsRitualProperty, GenericCostProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(IsRitualProperty, VariableCostProperty));
    }

    /// <summary>
    /// A rolled check's TV is a TV (a fixed TV, or the casting TV of a check against a target's defense or resistance,
    /// decision 55); a resistance check names what it's resisted with.
    /// </summary>
    private sealed class CheckRule : Csla.Rules.BusinessRule
    {
        public CheckRule() : base(CheckTVProperty)
        {
            InputProperties.Add(CheckTVProperty);
            InputProperties.Add(CheckKindProperty);
            InputProperties.Add(ResistWithProperty);
            InputProperties.Add(IsRitualProperty);
            AffectedProperties.Add(ResistWithProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            var kind = (PowerCheckKind)context.InputPropertyValues[CheckKindProperty]!;
            var tv = (int)context.InputPropertyValues[CheckTVProperty]!;
            // Decision 59: a ritual's TV is priced as any casting but isn't capped at MaxPowerTV (the cap is an
            // ordinary power's, decision 52); the minimum of 1 stays
            var ritual = (bool)context.InputPropertyValues[IsRitualProperty]!;
            if (kind != PowerCheckKind.None && (tv < 1 || (!ritual && tv > GameRules.MaxPowerTV)))
                context.AddErrorResult(kind == PowerCheckKind.FixedTV
                    ? (ritual
                        ? "A fixed TV is at least 1."
                        : $"A fixed TV is between 1 and {GameRules.MaxPowerTV}.")
                    : (ritual
                        ? "The casting TV is at least 1."
                        : $"The casting TV is between 1 and {GameRules.MaxPowerTV}."));
            if (kind == PowerCheckKind.TargetResistance
                && string.IsNullOrWhiteSpace((string?)context.InputPropertyValues[ResistWithProperty]))
                context.AddErrorResult(ResistWithProperty,
                    "Say what the target resists with (an attribute such as WIL, or a skill).");
        }
    }

    /// <summary>The farthest an ordinary activation reaches, in words ("10 km").</summary>
    public static string MaxReachText
    {
        get
        {
            var meters = Map.MapRange.Meters(GameRules.MaxPowerRangeValue);
            return meters >= 1000 ? $"{meters / 1000:0.#} km" : $"{meters:0} m";
        }
    }

    /// <summary>
    /// A range is 0 (touch) or more, and within an ordinary activation's reach (decision 52: farther is a ritual).
    /// Only a delivery that has a range is checked: the editor hides the range for Self, so an error there couldn't
    /// be seen.
    /// </summary>
    private sealed class RangeRule : Csla.Rules.BusinessRule
    {
        public RangeRule() : base(RangeProperty)
        {
            InputProperties.Add(RangeProperty);
            InputProperties.Add(DeliveryProperty);
            InputProperties.Add(IsRitualProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            if ((PowerDeliveryKind)context.InputPropertyValues[DeliveryProperty]! == PowerDeliveryKind.Self)
                return;
            var range = (int)context.InputPropertyValues[RangeProperty]!;
            if (range < 0)
                context.AddErrorResult("A range is 0 (touch) or more.");
            // Decision 52: past an ordinary activation's reach is a ritual's - a ritual itself reaches past it
            else if (range > GameRules.MaxPowerRangeValue && !(bool)context.InputPropertyValues[IsRitualProperty]!)
                context.AddErrorResult(
                    $"Past range {GameRules.MaxPowerRangeValue} ({MaxReachText}) a power takes a ritual, not an ordinary activation.");
        }
    }

    /// <summary>An area or a place has a size, within an ordinary activation's reach (decision 52: past
    /// <see cref="GameRules.MaxPowerRangeValue"/>, the same scale as range, is a ritual).</summary>
    private sealed class AreaRule : Csla.Rules.BusinessRule
    {
        public AreaRule() : base(AreaMetersProperty)
        {
            InputProperties.Add(AreaMetersProperty);
            InputProperties.Add(DeliveryProperty);
            InputProperties.Add(IsRitualProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            var delivery = (PowerDeliveryKind)context.InputPropertyValues[DeliveryProperty]!;
            var meters = (double?)context.InputPropertyValues[AreaMetersProperty];
            if (delivery is not (PowerDeliveryKind.Area or PowerDeliveryKind.Place))
                return;
            if (meters is null || meters <= 0)
                context.AddErrorResult("An area or a place needs its size in meters.");
            // Decision 52: past an ordinary activation's reach is a ritual's - a ritual itself reaches past it
            else if (meters > Map.MapRange.Meters(GameRules.MaxPowerRangeValue)
                     && !(bool)context.InputPropertyValues[IsRitualProperty]!)
                context.AddErrorResult(
                    $"Past {MaxReachText} (range {GameRules.MaxPowerRangeValue}) an area takes a ritual, not an ordinary activation.");
        }
    }

    /// <summary>A chain jumps to 1 to <see cref="GameRules.MaxChainJumps"/> more targets, each jump within an
    /// ordinary activation's reach (decision 52, as an area's size).</summary>
    private sealed class ChainRule : Csla.Rules.BusinessRule
    {
        public ChainRule() : base(ChainJumpsProperty)
        {
            InputProperties.Add(ChainJumpsProperty);
            InputProperties.Add(ChainMetersProperty);
            InputProperties.Add(DeliveryProperty);
            InputProperties.Add(IsRitualProperty);
            AffectedProperties.Add(ChainMetersProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            if ((PowerDeliveryKind)context.InputPropertyValues[DeliveryProperty]! != PowerDeliveryKind.Chain)
                return;
            var jumps = (int)context.InputPropertyValues[ChainJumpsProperty]!;
            if (jumps < 1 || jumps > GameRules.MaxChainJumps)
                context.AddErrorResult(ChainJumpsProperty, $"A chain jumps to 1 to {GameRules.MaxChainJumps} more targets.");
            var meters = (double?)context.InputPropertyValues[ChainMetersProperty];
            if (meters is null or <= 0)
                context.AddErrorResult(ChainMetersProperty, "A chain needs how far one jump reaches, in meters.");
            // Decision 52: past an ordinary activation's reach is a ritual's - a ritual itself jumps past it
            else if (meters > Map.MapRange.Meters(GameRules.MaxPowerRangeValue)
                     && !(bool)context.InputPropertyValues[IsRitualProperty]!)
                context.AddErrorResult(ChainMetersProperty,
                    $"Past {MaxReachText} (range {GameRules.MaxPowerRangeValue}) a chain's jump takes a ritual, not an ordinary activation.");
        }
    }

    /// <summary>A place lasts a while: an instant or a toggle is no place (a moment's blast is an area), and a
    /// duration gives <see cref="PlaceSeconds"/>, at least 1 second and at most <see cref="GameRules.MaxPlaceSeconds"/>.</summary>
    private sealed class PlaceRule : Csla.Rules.BusinessRule
    {
        public PlaceRule() : base(PlaceSecondsProperty)
        {
            InputProperties.Add(DeliveryProperty);
            InputProperties.Add(LastingProperty);
            InputProperties.Add(PlaceSecondsProperty);
            InputProperties.Add(IsRitualProperty);
            AffectedProperties.Add(LastingProperty);
            AffectedProperties.Add(PlaceSecondsProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            if ((PowerDeliveryKind)context.InputPropertyValues[DeliveryProperty]! != PowerDeliveryKind.Place)
                return;
            var lasting = (PowerLastingKind)context.InputPropertyValues[LastingProperty]!;
            if (lasting is PowerLastingKind.Instant or PowerLastingKind.Toggle)
            {
                context.AddErrorResult(LastingProperty, "A place lasts a while: give it a duration or sustain it.");
                return;
            }
            if (lasting != PowerLastingKind.Duration)
                return;
            var seconds = (int?)context.InputPropertyValues[PlaceSecondsProperty];
            if (seconds is null or < 1)
                context.AddErrorResult(PlaceSecondsProperty, "How long the place lasts: at least 1 second.");
            // Decision 52: a place lasting longer than an ordinary one is a ritual's - a ritual itself lasts past it
            else if (seconds > GameRules.MaxPlaceSeconds && !(bool)context.InputPropertyValues[IsRitualProperty]!)
                context.AddErrorResult(PlaceSecondsProperty, "A place lasts at most a year: longer is a ritual.");
        }
    }

    /// <summary>
    /// A ritual (design/POWERS.md decision 59) takes no generic cost and no X: its power is gathered over its
    /// steps, and its steps' costs are its named pools and components - its pool costs are each step's, paid by
    /// whoever takes the step, so they must be pools a step can pay: the stepping character's own (a school's
    /// mana) or the table's outside sources (stage 8b, drawn on through <c>PowerPoolPayment</c>), never an item's.
    /// Its own numbers are the extended action's step settings, so they can't be negative and a step takes at
    /// least a second (as <c>ExtendedActions.SettingsRefusal</c> asks of the GM's settings).
    /// </summary>
    private sealed class RitualRule : Csla.Rules.BusinessRule
    {
        public RitualRule() : base(IsRitualProperty)
        {
            InputProperties.Add(IsRitualProperty);
            InputProperties.Add(GenericCostProperty);
            InputProperties.Add(VariableCostProperty);
            InputProperties.Add(PoolCostsProperty);
            InputProperties.Add(RitualStepTVProperty);
            InputProperties.Add(RitualStepTVRiseProperty);
            InputProperties.Add(RitualStepSecondsProperty);
            InputProperties.Add(RitualRiskPerFailureProperty);
            InputProperties.Add(RitualPowerPerRiskProperty);
            // The rule puts its errors on these (as they are read), so they are affected too (as CheckRule's
            // ResistWith is)
            AffectedProperties.Add(GenericCostProperty);
            AffectedProperties.Add(VariableCostProperty);
            AffectedProperties.Add(PoolCostsProperty);
            AffectedProperties.Add(RitualStepTVProperty);
            AffectedProperties.Add(RitualStepTVRiseProperty);
            AffectedProperties.Add(RitualStepSecondsProperty);
            AffectedProperties.Add(RitualRiskPerFailureProperty);
            AffectedProperties.Add(RitualPowerPerRiskProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            if (!(bool)context.InputPropertyValues[IsRitualProperty]!)
                return;
            if ((int)context.InputPropertyValues[GenericCostProperty]! > 0)
                context.AddErrorResult(GenericCostProperty,
                    "A ritual takes no generic cost: its steps' costs are the power's named pools.");
            if ((bool)context.InputPropertyValues[VariableCostProperty]!)
                context.AddErrorResult(VariableCostProperty,
                    "A ritual takes no X: its power is gathered over its steps.");
            // A ritual's pool costs are each step's, paid by whoever takes the step (decision 28): a step pays the
            // stepping character's own pools (a school's mana) and the table's outside sources (stage 8b, drawn on
            // through PowerPoolPayment), but never an item's pool - a participant's step can't spend one
            if (context.InputPropertyValues[PoolCostsProperty] is PowerCostEditList costs)
                foreach (var cost in costs)
                    if (PowerPools.ItemPoolOf(cost.Pool) != null)
                        context.AddErrorResult(PoolCostsProperty,
                            $"A ritual's step costs are the participants' own pools: {PowerPools.Describe(cost.Pool)} isn't one.");
            if ((int)context.InputPropertyValues[RitualStepTVProperty]! < 0)
                context.AddErrorResult(RitualStepTVProperty, "A step TV can't be negative.");
            if ((int)context.InputPropertyValues[RitualStepTVRiseProperty]! < 0)
                context.AddErrorResult(RitualStepTVRiseProperty, "The step TV doesn't fall with each step.");
            if ((int)context.InputPropertyValues[RitualStepSecondsProperty]! < 1)
                context.AddErrorResult(RitualStepSecondsProperty, "One step takes at least a second of game time.");
            if ((int)context.InputPropertyValues[RitualRiskPerFailureProperty]! < 0)
                context.AddErrorResult(RitualRiskPerFailureProperty, "The risk can't be negative.");
            if ((int)context.InputPropertyValues[RitualPowerPerRiskProperty]! < 0)
                context.AddErrorResult(RitualPowerPerRiskProperty, "The risk per power held can't be negative.");
        }
    }

    /// <summary>
    /// Stage 11: a power's dispel removes effects with its tags, so its dispel tags are the known ones
    /// (<see cref="PowerTags"/>): an unknown tag would never match an effect's and would only mislead the GM.
    /// </summary>
    private sealed class DispelTagsRule : Csla.Rules.BusinessRule
    {
        public DispelTagsRule() : base(DispelTagsTextProperty)
        {
            InputProperties.Add(DispelTagsTextProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            foreach (var tag in SplitTags((string?)context.InputPropertyValues[DispelTagsTextProperty])
                         .Where(t => !PowerTags.IsKnown(t)))
                context.AddErrorResult(DispelTagsTextProperty,
                    $"\"{tag}\" is not a tag: the known tags are {string.Join(", ", PowerTags.All)}.");
        }
    }

    /// <summary>A power that takes pumped FAT or an X says what a point of power buys.</summary>
    private sealed class PumpRule : Csla.Rules.BusinessRule
    {
        public PumpRule() : base(PumpBuysProperty)
        {
            InputProperties.Add(PumpBuysProperty);
            InputProperties.Add(PumpFatigueProperty);
            InputProperties.Add(VariableCostProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            var takesPower = (bool)context.InputPropertyValues[PumpFatigueProperty]!
                || (bool)context.InputPropertyValues[VariableCostProperty]!;
            if (takesPower && (PowerPumpBuys)context.InputPropertyValues[PumpBuysProperty]! == PowerPumpBuys.None)
                context.AddErrorResult("Say what a point of power buys: damage, duration, range or healing.");
        }
    }

    [CreateChild]
    private void Create(SkillCategory category,
        [Inject] IChildDataPortal<PowerCostEditList> costsPortal,
        [Inject] IChildDataPortal<PowerComponentEditList> componentsPortal)
    {
        Load(new PowerSettings(), costsPortal, componentsPortal);
        DefaultTagsFor(category);
        BusinessRules.CheckRules();
    }

    [FetchChild]
    private void Fetch(PowerSettings settings,
        [Inject] IChildDataPortal<PowerCostEditList> costsPortal,
        [Inject] IChildDataPortal<PowerComponentEditList> componentsPortal)
    {
        Load(settings, costsPortal, componentsPortal);
        BusinessRules.CheckRules();
    }

    private void Load(PowerSettings settings, IChildDataPortal<PowerCostEditList> costsPortal,
        IChildDataPortal<PowerComponentEditList> componentsPortal)
    {
        using (BypassPropertyChecks)
        {
            PoolCosts = costsPortal.FetchChild(settings.PoolCosts ?? []);
            GenericCost = settings.GenericCost;
            VariableCost = settings.VariableCost;
            Speed = settings.Speed;
            Gestures = settings.Requirements?.Gestures ?? false;
            Vocals = settings.Requirements?.Vocals ?? false;
            Components = componentsPortal.FetchChild(settings.Requirements?.Components ?? []);
            CheckKind = settings.Check?.Kind ?? PowerCheckKind.FixedTV;
            CheckTV = settings.Check?.TV ?? GameRules.StandardTV;
            ResistWith = settings.Check?.ResistWith;
            Delivery = settings.Delivery?.Kind ?? PowerDeliveryKind.Self;
            Range = settings.Delivery?.Range ?? 0;
            AreaMeters = settings.Delivery?.AreaMeters;
            AreaShape = settings.Delivery?.AreaShape ?? PowerAreaShape.Circle;
            ChainJumps = settings.Delivery?.ChainJumps ?? 0;
            ChainMeters = settings.Delivery?.ChainMeters;
            PlaceWhen = settings.Delivery?.PlaceWhen ?? PowerPlaceWhen.EntersOrEndsRound;
            PlaceSeconds = settings.Delivery?.PlaceSeconds;
            PlaceTerrain = settings.Delivery?.PlaceTerrain ?? MapTerrain.Normal;
            PlaceDarkness = settings.Delivery?.PlaceDarkness ?? false;
            EffectTemplateId = settings.Outcome?.EffectTemplateId;
            DamageType = settings.Outcome?.DamageType;
            BaseDamage = settings.Outcome?.BaseDamage ?? 0;
            Visible = settings.Outcome?.Visible ?? true;
            Scale = settings.Outcome?.Scale ?? PowerScale.None;
            Healing = settings.Outcome?.Healing ?? PowerHealing.None;
            PumpFatigue = settings.Pump?.Fatigue ?? false;
            PumpBuys = settings.Pump?.Buys ?? PowerPumpBuys.None;
            PumpDescription = settings.Pump?.Description;
            IsRitual = settings.Ritual != null;
            RitualStepTV = settings.Ritual?.StepTV ?? GameRules.StandardTV;
            RitualStepTVRise = settings.Ritual?.StepTVRise ?? 0;
            RitualStepSeconds = settings.Ritual?.StepSeconds ?? GameRules.SecondsPerMinute;
            RitualRiskPerFailure = settings.Ritual?.RiskPerFailure ?? 1;
            RitualPowerPerRisk = settings.Ritual?.PowerPerRisk ?? 5;
            Lasting = settings.Lasting?.Kind ?? PowerLastingKind.Instant;
            SustainTier = settings.Lasting?.SustainTier ?? PowerSustainTier.Minor;
            LoadProperty(TagsTextProperty, JoinTags(settings.Tags ?? []));
            LoadProperty(DispelTagsTextProperty, JoinTags(PowerTags.Clean(settings.Outcome?.DispelTags) ?? []));
        }
    }

    /// <summary>The settings as stored.</summary>
    internal PowerSettings ToDto() => new()
    {
        PoolCosts = PoolCosts.Select(c => new PowerPoolCost { Pool = c.Pool, Amount = c.Amount }).ToList(),
        GenericCost = GenericCost,
        VariableCost = VariableCost,
        Speed = Speed,
        Requirements = new PowerRequirements
        {
            Gestures = Gestures,
            Vocals = Vocals,
            Components = Components.Select(c => new PowerComponent { ItemTemplateId = c.ItemTemplateId, Quantity = c.Quantity }).ToList()
        },
        Check = new PowerCheck { Kind = CheckKind, TV = CheckTV, ResistWith = string.IsNullOrWhiteSpace(ResistWith) ? null : ResistWith.Trim() },
        Delivery = new PowerDelivery
        {
            Kind = Delivery,
            Range = Range,
            AreaMeters = Delivery is PowerDeliveryKind.Area or PowerDeliveryKind.Place ? AreaMeters : null,
            AreaShape = Delivery is PowerDeliveryKind.Area or PowerDeliveryKind.Place ? AreaShape : PowerAreaShape.Circle,
            ChainJumps = Delivery == PowerDeliveryKind.Chain ? ChainJumps : 0,
            ChainMeters = Delivery == PowerDeliveryKind.Chain ? ChainMeters : null,
            PlaceWhen = Delivery == PowerDeliveryKind.Place ? PlaceWhen : PowerPlaceWhen.EntersOrEndsRound,
            PlaceSeconds = Delivery == PowerDeliveryKind.Place ? PlaceSeconds : null,
            PlaceTerrain = Delivery == PowerDeliveryKind.Place ? PlaceTerrain : MapTerrain.Normal,
            PlaceDarkness = Delivery == PowerDeliveryKind.Place ? PlaceDarkness : false
        },
        Outcome = new PowerOutcome
        {
            EffectTemplateId = EffectTemplateId,
            DamageType = string.IsNullOrWhiteSpace(DamageType) ? null : DamageType,
            BaseDamage = string.IsNullOrWhiteSpace(DamageType) ? 0 : BaseDamage,
            Visible = Visible,
            Scale = Scale,
            Healing = Healing,
            DispelTags = DispelTags.ToList()
        },
        Pump = new PowerPump
        {
            // A ritual says what a point of power held buys too (its power poured in buys at completion),
            // so its Buys and description are kept, as a pumped power's or an X's are
            Fatigue = PumpFatigue,
            Buys = PumpFatigue || VariableCost || IsRitual ? PumpBuys : PowerPumpBuys.None,
            Description = (PumpFatigue || VariableCost || IsRitual) && !string.IsNullOrWhiteSpace(PumpDescription) ? PumpDescription : null
        },
        Ritual = IsRitual ? new PowerRitual
        {
            StepTV = RitualStepTV,
            StepTVRise = RitualStepTVRise,
            StepSeconds = RitualStepSeconds,
            RiskPerFailure = RitualRiskPerFailure,
            PowerPerRisk = RitualPowerPerRisk
        } : null,
        Lasting = new PowerLasting { Kind = Lasting, SustainTier = SustainTier },
        Tags = Tags.ToList()
    };
}

/// <summary>A power's colored costs.</summary>
[Serializable]
public class PowerCostEditList : BusinessListBase<PowerCostEditList, PowerCostEdit>
{
    /// <summary>Adds a cost from a pool (a school's mana: <see cref="PowerPools.Mana"/>).</summary>
    public PowerCostEdit AddCost(string pool, int amount, IChildDataPortal<PowerCostEdit> portal)
    {
        var cost = portal.CreateChild(pool, amount);
        Add(cost);
        return cost;
    }

    [FetchChild]
    private void Fetch(List<PowerPoolCost> costs, [Inject] IChildDataPortal<PowerCostEdit> portal)
    {
        using (LoadListMode)
        {
            foreach (var cost in costs)
                Add(portal.FetchChild(cost));
        }
    }
}

/// <summary>Points from one pool.</summary>
[Serializable]
public class PowerCostEdit : BusinessBase<PowerCostEdit>
{
    public static readonly PropertyInfo<string> PoolProperty = RegisterProperty<string>(nameof(Pool));
    /// <summary>The pool kind (<see cref="PowerPools"/>).</summary>
    public string Pool
    {
        get => GetProperty(PoolProperty);
        set => SetProperty(PoolProperty, value);
    }

    public static readonly PropertyInfo<int> AmountProperty = RegisterProperty<int>(nameof(Amount));
    public int Amount
    {
        get => GetProperty(AmountProperty);
        set => SetProperty(AmountProperty, value);
    }

    /// <summary>The school of a mana cost, or null.</summary>
    public string? School
    {
        get => PowerPools.SchoolOf(Pool);
        set => Pool = string.IsNullOrWhiteSpace(value) ? string.Empty : PowerPools.Mana(value);
    }

    protected override void AddBusinessRules()
    {
        base.AddBusinessRules();
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Required(PoolProperty) { MessageText = "Pick the school (or pool) it costs." });
        BusinessRules.AddRule(new Csla.Rules.CommonRules.MinValue<int>(AmountProperty, 1) { MessageText = "A cost is at least 1." });
    }

    [CreateChild]
    private void Create(string pool, int amount)
    {
        using (BypassPropertyChecks)
        {
            Pool = pool;
            Amount = amount;
        }
        BusinessRules.CheckRules();
    }

    [FetchChild]
    private void Fetch(PowerPoolCost cost)
    {
        using (BypassPropertyChecks)
        {
            Pool = cost.Pool;
            Amount = cost.Amount;
        }
        BusinessRules.CheckRules();
    }
}

/// <summary>The items a casting uses up.</summary>
[Serializable]
public class PowerComponentEditList : BusinessListBase<PowerComponentEditList, PowerComponentEdit>
{
    /// <summary>Adds a component.</summary>
    public PowerComponentEdit AddComponent(int itemTemplateId, int quantity, IChildDataPortal<PowerComponentEdit> portal)
    {
        var component = portal.CreateChild(itemTemplateId, quantity);
        Add(component);
        return component;
    }

    [FetchChild]
    private void Fetch(List<PowerComponent> components, [Inject] IChildDataPortal<PowerComponentEdit> portal)
    {
        using (LoadListMode)
        {
            foreach (var component in components)
                Add(portal.FetchChild(component));
        }
    }
}

/// <summary>An item a casting uses up.</summary>
[Serializable]
public class PowerComponentEdit : BusinessBase<PowerComponentEdit>
{
    public static readonly PropertyInfo<int> ItemTemplateIdProperty = RegisterProperty<int>(nameof(ItemTemplateId));
    public int ItemTemplateId
    {
        get => GetProperty(ItemTemplateIdProperty);
        set => SetProperty(ItemTemplateIdProperty, value);
    }

    public static readonly PropertyInfo<int> QuantityProperty = RegisterProperty<int>(nameof(Quantity));
    public int Quantity
    {
        get => GetProperty(QuantityProperty);
        set => SetProperty(QuantityProperty, value);
    }

    protected override void AddBusinessRules()
    {
        base.AddBusinessRules();
        BusinessRules.AddRule(new Csla.Rules.CommonRules.MinValue<int>(ItemTemplateIdProperty, 1) { MessageText = "Pick the item." });
        BusinessRules.AddRule(new Csla.Rules.CommonRules.MinValue<int>(QuantityProperty, 1) { MessageText = "At least 1." });
    }

    [CreateChild]
    private void Create(int itemTemplateId, int quantity)
    {
        using (BypassPropertyChecks)
        {
            ItemTemplateId = itemTemplateId;
            Quantity = quantity;
        }
        BusinessRules.CheckRules();
    }

    [FetchChild]
    private void Fetch(PowerComponent component)
    {
        using (BypassPropertyChecks)
        {
            ItemTemplateId = component.ItemTemplateId;
            Quantity = component.Quantity;
        }
        BusinessRules.CheckRules();
    }
}
