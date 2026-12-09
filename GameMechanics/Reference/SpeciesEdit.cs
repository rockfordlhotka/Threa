using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Reference;

[Serializable]
public class SpeciesEdit : BusinessBase<SpeciesEdit>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SpeciesEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.CreateObject));
        Csla.Rules.BusinessRules.AddRule(typeof(SpeciesEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.EditObject));
        Csla.Rules.BusinessRules.AddRule(typeof(SpeciesEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.DeleteObject));
    }

    public static readonly PropertyInfo<string> IdProperty = RegisterProperty<string>(nameof(Id));
    public string Id
    {
        get => GetProperty(IdProperty);
        set => SetProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    public string Name
    {
        get => GetProperty(NameProperty);
        set => SetProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string> DescriptionProperty = RegisterProperty<string>(nameof(Description));
    public string Description
    {
        get => GetProperty(DescriptionProperty);
        set => SetProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> AttributeModifiersJsonProperty = RegisterProperty<string>(nameof(AttributeModifiersJson));
    public string AttributeModifiersJson
    {
        get => GetProperty(AttributeModifiersJsonProperty);
        set => SetProperty(AttributeModifiersJsonProperty, value);
    }

    // Attribute modifier properties for easy binding
    public static readonly PropertyInfo<int> StrModifierProperty = RegisterProperty<int>(nameof(StrModifier));
    public int StrModifier
    {
        get => GetProperty(StrModifierProperty);
        set => SetProperty(StrModifierProperty, value);
    }

    public static readonly PropertyInfo<int> DexModifierProperty = RegisterProperty<int>(nameof(DexModifier));
    public int DexModifier
    {
        get => GetProperty(DexModifierProperty);
        set => SetProperty(DexModifierProperty, value);
    }

    public static readonly PropertyInfo<int> EndModifierProperty = RegisterProperty<int>(nameof(EndModifier));
    public int EndModifier
    {
        get => GetProperty(EndModifierProperty);
        set => SetProperty(EndModifierProperty, value);
    }

    public static readonly PropertyInfo<int> IntModifierProperty = RegisterProperty<int>(nameof(IntModifier));
    public int IntModifier
    {
        get => GetProperty(IntModifierProperty);
        set => SetProperty(IntModifierProperty, value);
    }

    public static readonly PropertyInfo<int> IttModifierProperty = RegisterProperty<int>(nameof(IttModifier));
    public int IttModifier
    {
        get => GetProperty(IttModifierProperty);
        set => SetProperty(IttModifierProperty, value);
    }

    public static readonly PropertyInfo<int> WilModifierProperty = RegisterProperty<int>(nameof(WilModifier));
    public int WilModifier
    {
        get => GetProperty(WilModifierProperty);
        set => SetProperty(WilModifierProperty, value);
    }

    public static readonly PropertyInfo<int> PhyModifierProperty = RegisterProperty<int>(nameof(PhyModifier));
    public int PhyModifier
    {
        get => GetProperty(PhyModifierProperty);
        set => SetProperty(PhyModifierProperty, value);
    }

    public static readonly PropertyInfo<int> SocModifierProperty = RegisterProperty<int>(nameof(SocModifier));
    public int SocModifier
    {
        get => GetProperty(SocModifierProperty);
        set => SetProperty(SocModifierProperty, value);
    }

    public static readonly PropertyInfo<Combat.TargetSize> SizeProperty = RegisterProperty<Combat.TargetSize>(nameof(Size), "Size", Combat.TargetSize.Normal);
    /// <summary>
    /// The species' size (design/BATTLE_MAP.md "Built (stage 20)"): its characters' tokens' footprint and the
    /// target size TV modifier against ranged attacks on them (<see cref="SpeciesSizes"/>). Medium by default.
    /// </summary>
    public Combat.TargetSize Size
    {
        get => GetProperty(SizeProperty);
        set => SetProperty(SizeProperty, value);
    }

    /// <summary>
    /// Attribute names this object edits directly. Modifiers stored for any other
    /// attribute are carried through a save unchanged.
    /// </summary>
    private static readonly string[] EditedAttributes = ["STR", "DEX", "END", "INT", "ITT", "WIL", "PHY", "SOC"];

    public bool CanBeDeleted => !Id.Equals("Human", StringComparison.OrdinalIgnoreCase);

    [Create]
    private async Task Create()
    {
        using (BypassPropertyChecks)
        {
            Id = string.Empty;
            Name = string.Empty;
            Description = string.Empty;
            AttributeModifiersJson = string.Empty;
            Size = Combat.TargetSize.Normal;
            StrModifier = 0;
            DexModifier = 0;
            EndModifier = 0;
            IntModifier = 0;
            IttModifier = 0;
            WilModifier = 0;
            PhyModifier = 0;
            SocModifier = 0;
        }
        BusinessRules.CheckRules();
        await Task.CompletedTask;
    }

    [Fetch]
    private async Task Fetch(string id, [Inject] ISpeciesDal dal)
    {
        var data = await dal.GetSpeciesAsync(id);
        LoadFromDto(data);
    }

    private void LoadFromDto(Species data)
    {
        using (BypassPropertyChecks)
        {
            Id = data.Id;
            Name = data.Name;
            Description = data.Description;
            Size = SpeciesSizes.Parse(data.Size);

            // Load attribute modifiers
            StrModifier = data.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "STR")?.Modifier ?? 0;
            DexModifier = data.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "DEX")?.Modifier ?? 0;
            EndModifier = data.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "END")?.Modifier ?? 0;
            IntModifier = data.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "INT")?.Modifier ?? 0;
            IttModifier = data.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "ITT")?.Modifier ?? 0;
            WilModifier = data.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "WIL")?.Modifier ?? 0;
            PhyModifier = data.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "PHY")?.Modifier ?? 0;
            SocModifier = data.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "SOC")?.Modifier ?? 0;
        }
        BusinessRules.CheckRules();
    }

    [Insert]
    [Update]
    private async Task Save([Inject] ISpeciesDal dal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] Messaging.IMapUpdateService? mapUpdates)
    {
        await unitOfWork.RunAsync(() => SaveInUnitAsync(dal, sceneDal, unitOfWork, mapUpdates));
    }

    private async Task SaveInUnitAsync(ISpeciesDal dal, ISceneDal sceneDal, IUnitOfWork unitOfWork, Messaging.IMapUpdateService? mapUpdates)
    {
        var modifiers = new List<SpeciesAttributeModifier>();

        if (StrModifier != 0) modifiers.Add(new SpeciesAttributeModifier { AttributeName = "STR", Modifier = StrModifier });
        if (DexModifier != 0) modifiers.Add(new SpeciesAttributeModifier { AttributeName = "DEX", Modifier = DexModifier });
        if (EndModifier != 0) modifiers.Add(new SpeciesAttributeModifier { AttributeName = "END", Modifier = EndModifier });
        if (IntModifier != 0) modifiers.Add(new SpeciesAttributeModifier { AttributeName = "INT", Modifier = IntModifier });
        if (IttModifier != 0) modifiers.Add(new SpeciesAttributeModifier { AttributeName = "ITT", Modifier = IttModifier });
        if (WilModifier != 0) modifiers.Add(new SpeciesAttributeModifier { AttributeName = "WIL", Modifier = WilModifier });
        if (PhyModifier != 0) modifiers.Add(new SpeciesAttributeModifier { AttributeName = "PHY", Modifier = PhyModifier });
        if (SocModifier != 0) modifiers.Add(new SpeciesAttributeModifier { AttributeName = "SOC", Modifier = SocModifier });

        // What is stored under this id now: a new species' insert is an upsert, so it can replace a stored one too
        var existing = await StoredAsync(dal, Id);

        // Carry over modifiers for attributes this object does not edit, so a save
        // never silently drops them.
        if (!IsNew && existing != null)
        {
            modifiers.AddRange(existing.AttributeModifiers
                .Where(m => !EditedAttributes.Contains(m.AttributeName, StringComparer.OrdinalIgnoreCase))
                .Select(m => new SpeciesAttributeModifier { AttributeName = m.AttributeName, Modifier = m.Modifier }));
        }

        var dto = new Species
        {
            Id = Id,
            Name = Name,
            Description = Description,
            Size = SpeciesSizes.Store(Size),
            AttributeModifiers = modifiers
        };

        await dal.SaveSpeciesAsync(dto);

        // A new size changes its characters' tokens' footprints (Medium before, for none stored: what a
        // character of an unknown species reads)
        if (SpeciesSizes.Parse(existing?.Size) != Size)
            await PublishSizeChangedAsync(Id, sceneDal, unitOfWork, mapUpdates);
    }

    [Delete]
    private async Task Delete(string id, [Inject] ISpeciesDal dal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] Messaging.IMapUpdateService? mapUpdates)
    {
        if (id.Equals("Human", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Cannot delete the Human species.");
        }

        await unitOfWork.RunAsync(async () =>
        {
            var existing = await StoredAsync(dal, id);
            await dal.DeleteSpeciesAsync(id);
            // Its characters' tokens fall back to Medium (an unknown species)
            if (existing != null && SpeciesSizes.Parse(existing.Size) != Combat.TargetSize.Normal)
                await PublishSizeChangedAsync(id, sceneDal, unitOfWork, mapUpdates);
        });
    }

    private static async Task<Species?> StoredAsync(ISpeciesDal dal, string id)
    {
        try
        {
            return await dal.GetSpeciesAsync(id);
        }
        catch (NotFoundException)
        {
            // Nothing stored under this id
            return null;
        }
    }

    /// <summary>
    /// A species' size changed (or it was deleted, so its characters are Medium now): each map with a token of
    /// one of its characters redraws, once the unit of work commits (as TokenSizer's: the view fetched again
    /// recomputes what is seen, the footprint being part of SceneVisibility's key). A Play page's loaded
    /// character keeps its old SpeciesSize (its defense's filled-in size) until it reloads.
    /// </summary>
    private static async Task PublishSizeChangedAsync(string speciesId, ISceneDal sceneDal, IUnitOfWork unitOfWork,
        Messaging.IMapUpdateService? mapUpdates)
    {
        if (mapUpdates == null)
            return;
        foreach (var (tableId, sceneId) in await sceneDal.GetScenesWithSpeciesAsync(speciesId))
            unitOfWork.AfterCommit(() => mapUpdates.Publish(new Messaging.MapUpdateMessage
            {
                TableId = tableId,
                SceneId = sceneId,
                Kind = Messaging.MapUpdateKind.TokensChanged
            }));
    }
}
