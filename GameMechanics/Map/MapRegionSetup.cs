using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Setting up the regions a map file brought, all on one screen (design/BATTLE_MAP.md "Built (region
// setup)"): what the file says about each (MapRegionDto.File), what the GM chose (RegionSetupRow), and the
// command that puts the choices on the map (MapRegionSetup). It writes ordinary triggers: the region
// editor changes anything the screen doesn't show.

/// <summary>What a region does to a character, as the setup screen offers it.</summary>
public enum RegionSetupAction
{
    Nothing = 0,
    Effect = 1,
    Damage = 2,
    EffectAndDamage = 3
}

/// <summary>An effect template to choose from. <paramref name="Label"/> is its name, or tells it from another
/// template of the same name.</summary>
public sealed record RegionSetupEffect(int Id, string Name, string Label);

/// <summary>Finds effect templates by the name a map file or a GM gives. Names aren't unique.</summary>
public static class RegionSetupEffects
{
    private const int LabelTextLength = 40;

    /// <summary>The templates by name, with labels that tell two of one name apart.</summary>
    public static List<RegionSetupEffect> Choices(IEnumerable<(int Id, string Name, string? Description)> templates)
    {
        var list = templates.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id).ToList();
        var twice = list.GroupBy(t => t.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return list.Select(t => new RegionSetupEffect(t.Id, t.Name, twice.Contains(t.Name.Trim()) ? Distinct(t.Id, t.Name, t.Description) : t.Name)).ToList();
    }

    private static string Distinct(int id, string name, string? description)
    {
        var text = description?.Trim() ?? string.Empty;
        if (text.Length > LabelTextLength)
            text = text[..LabelTextLength].TrimEnd() + "...";
        return text.Length == 0 ? $"{name} (number {id})" : $"{name} (number {id}: {text})";
    }

    /// <summary>The templates called <paramref name="name"/>, whatever its case: none, one, or several to pick from.
    /// A whole label finds its own template.</summary>
    public static List<RegionSetupEffect> Find(string? name, IReadOnlyList<RegionSetupEffect> effects)
    {
        var wanted = name?.Trim();
        if (string.IsNullOrEmpty(wanted))
            return [];
        return effects.FirstOrDefault(e => string.Equals(e.Label, wanted, StringComparison.OrdinalIgnoreCase) && e.Label != e.Name) is { } labeled
            ? [labeled]
            : effects.Where(e => string.Equals(e.Name.Trim(), wanted, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}

/// <summary>What happens to a character in a region, and when: the part of a trigger the setup screen shows.</summary>
public sealed class RegionSetupSettings
{
    public RegionSetupAction Action { get; set; }

    /// <summary>The template to put on the character. With <see cref="EffectName"/> alone it isn't chosen yet.</summary>
    public int? EffectTemplateId { get; set; }
    public string? EffectName { get; set; }
    public int? DamageSV { get; set; }

    /// <summary>A <see cref="Combat.DamageType"/> name; one that isn't has still to be chosen.</summary>
    public string? DamageType { get; set; } = nameof(Combat.DamageType.Bashing);

    /// <summary>A <see cref="HitLocation"/> name; one that isn't has still to be chosen.</summary>
    public string? DamageLocation { get; set; } = TriggerDamage.DefaultLocation.ToString();
    public MapTriggerWhen When { get; set; } = MapTriggerWhen.TokenEnters;

    /// <summary>It happens at once; otherwise the GM is asked first.</summary>
    public bool Automatic { get; set; }

    public bool HasEffect => Action is RegionSetupAction.Effect or RegionSetupAction.EffectAndDamage;
    public bool HasDamage => Action is RegionSetupAction.Damage or RegionSetupAction.EffectAndDamage;

    /// <summary>Takes the template <see cref="EffectName"/> names when it isn't chosen yet and there is exactly one now.</summary>
    public void LookUpEffect(IReadOnlyList<RegionSetupEffect> effects)
    {
        if (EffectTemplateId != null || RegionSetupEffects.Find(EffectName, effects) is not [var one])
            return;
        EffectTemplateId = one.Id;
        EffectName = one.Name;
    }

    /// <summary>What still has to be chosen, for the user; null when nothing does.</summary>
    public string? Missing(IReadOnlyList<RegionSetupEffect> effects)
    {
        if (HasEffect && EffectTemplateId == null)
        {
            if (string.IsNullOrWhiteSpace(EffectName))
                return "Pick an effect.";
            return RegionSetupEffects.Find(EffectName, effects).Count > 1
                ? $"Several effects are called \"{EffectName}\": pick one from the list."
                : $"There is no effect called \"{EffectName}\": pick another or add it.";
        }
        if (!HasDamage)
            return null;
        if (DamageSV == null)
            return $"Give the damage's SV ({MapRegionChanges.MinDamageSV} to {MapRegionChanges.MaxDamageSV}).";
        if (Known<DamageType>(DamageType) == null)
            return string.IsNullOrWhiteSpace(DamageType) ? "Pick a damage type." : $"\"{DamageType}\" isn't a damage type: pick one.";
        if (Known<HitLocation>(DamageLocation) == null)
            return string.IsNullOrWhiteSpace(DamageLocation) ? "Pick where the damage lands." : $"\"{DamageLocation}\" isn't a hit location: pick one.";
        return null;
    }

    /// <summary>The value <paramref name="name"/> names, whatever its case; null for none.</summary>
    public static T? Known<T>(string? name) where T : struct, Enum =>
        Enum.GetNames<T>().FirstOrDefault(n => string.Equals(n, name?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } known ? Enum.Parse<T>(known) : null;

    public RegionSetupSettings Copy() => (RegionSetupSettings)MemberwiseClone();

    /// <summary>Whether it does the same: what an action doesn't use doesn't count.</summary>
    public bool Same(RegionSetupSettings other) =>
        Action == other.Action
        && (!HasEffect || EffectTemplateId == other.EffectTemplateId)
        && (!HasDamage || DamageSV == other.DamageSV && Known<DamageType>(DamageType) == Known<DamageType>(other.DamageType)
            && Known<HitLocation>(DamageLocation) == Known<HitLocation>(other.DamageLocation))
        && (Action == RegionSetupAction.Nothing || When == other.When && Automatic == other.Automatic);

    /// <summary>The settings a region's triggers amount to, or null when they do more than the screen shows (several
    /// triggers, or one with a message, a move, a door...): only the region editor changes those.</summary>
    public static RegionSetupSettings? From(IReadOnlyList<MapRegionTriggerDto> triggers)
    {
        if (triggers.Count == 0)
            return new RegionSetupSettings();
        if (triggers.Count > 1 || HasMore(triggers[0]))
            return null;
        var t = triggers[0];
        return new RegionSetupSettings
        {
            Action = t.EffectTemplateId != null
                ? t.DamageSV != null ? RegionSetupAction.EffectAndDamage : RegionSetupAction.Effect
                : RegionSetupAction.Damage,
            EffectTemplateId = t.EffectTemplateId,
            EffectName = t.EffectName,
            DamageSV = t.DamageSV,
            DamageType = TriggerDamage.TypeOf(t).ToString(),
            DamageLocation = TriggerDamage.LocationOf(t).ToString(),
            When = t.When,
            Automatic = t.Automatic
        };
    }

    // Whether a trigger does more than put on an effect and deal damage, or neither of them
    private static bool HasMore(MapRegionTriggerDto t) =>
        t.EffectTemplateId == null && t.DamageSV == null
        || !string.IsNullOrWhiteSpace(t.Message) || !string.IsNullOrWhiteSpace(t.GmNote) || t.StopToken
        || t.RevealLayerId != null || t.HideLayerId != null || t.DoorId != null || t.LightId != null
        || t.MoveToRegionId != null || t.MoveToPoint != null || t.MoveToSceneId != null;

    /// <summary>Puts these settings on a region's <paramref name="triggers"/>: its one trigger is changed (what the
    /// screen doesn't show, such as who it is for, stays), added or taken off.</summary>
    internal void ApplyTo(List<MapRegionTriggerDto> triggers, string? effectName)
    {
        if (Action == RegionSetupAction.Nothing)
        {
            triggers.Clear();
            return;
        }
        if (triggers.Count == 0)
            triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid(), Armed = true });
        var t = triggers[0];
        t.When = When;
        t.Automatic = Automatic;
        t.EffectTemplateId = HasEffect ? EffectTemplateId : null;
        t.EffectName = HasEffect ? effectName : null;
        t.DamageSV = HasDamage ? DamageSV : null;
        t.DamageType = HasDamage ? Known<DamageType>(DamageType)?.ToString() : null;
        t.DamageLocation = HasDamage ? Known<HitLocation>(DamageLocation)?.ToString() : null;
    }
}

/// <summary>What the GM chose for one region: null for what stays as it is.</summary>
public sealed class RegionSetupChoice
{
    public Guid RegionId { get; set; }
    public MapTerrain? Terrain { get; set; }
    public RegionSetupSettings? Settings { get; set; }
}

/// <summary>
/// One region on the setup screen: what is stored, and what the GM chooses. It opens filled in with what the
/// file suggests when the region is waiting to be set up and does nothing yet, unless the GM took an earlier
/// suggestion off; nothing is stored until the GM saves.
/// </summary>
public sealed class RegionSetupRow
{
    private readonly RegionSetupSettings? _stored;

    public RegionSetupRow(MapRegionDto region, IReadOnlyList<RegionSetupEffect> effects)
    {
        Region = region;
        Terrain = region.Terrain;
        _stored = RegionSetupSettings.From(region.Triggers);
        Settings = _stored?.Copy() ?? new RegionSetupSettings();
        if (!IsWaiting || region.Triggers.Count > 0 || region.File is not { Declined: false } file)
            return;
        var effect = !string.IsNullOrWhiteSpace(file.Effect);
        if (!effect && file.DamageSV == null)
            return;
        Settings.Action = !effect ? RegionSetupAction.Damage
            : file.DamageSV == null ? RegionSetupAction.Effect : RegionSetupAction.EffectAndDamage;
        if (effect)
        {
            Settings.EffectName = file.Effect;
            Settings.LookUpEffect(effects);
        }
        if (file.DamageSV != null)
        {
            Settings.DamageSV = file.DamageSV;
            Settings.DamageType = file.DamageType ?? Settings.DamageType;
            Settings.DamageLocation = file.DamageLocation ?? Settings.DamageLocation;
        }
        IsSuggested = true;
    }

    public MapRegionDto Region { get; }
    public MapTerrain Terrain { get; set; }
    public RegionSetupSettings Settings { get; private set; }

    /// <summary>Picked, to be given the same settings as others.</summary>
    public bool Selected { get; set; }

    /// <summary>The settings are what the file suggests and the GM hasn't changed them.</summary>
    public bool IsSuggested { get; private set; }

    /// <summary>Came with an import and hasn't been set up since.</summary>
    public bool IsWaiting => NeedsSetup(Region);

    /// <summary>Its triggers do more than the screen shows: only its terrain is changed here.</summary>
    public bool HasOwnTriggers => _stored == null;

    /// <summary>What its stored trigger is set to that the screen doesn't change, for the user; null when nothing is.</summary>
    public string? TriggerNote
    {
        get
        {
            if (HasOwnTriggers || Settings.Action == RegionSetupAction.Nothing || Region.Triggers is not [var trigger])
                return null;
            var says = new List<string>();
            if (!trigger.Armed)
                says.Add("switched off");
            if (trigger.OnceOnly)
                says.Add("once only");
            if (trigger.Who != MapTriggerWho.Anyone)
                says.Add(trigger.Who == MapTriggerWho.PcsOnly ? "player characters only" : "NPCs only");
            return says.Count == 0 ? null : $"Set in the region editor, and kept: {string.Join(", ", says)}.";
        }
    }

    public bool TriggersChanged => _stored != null && !Settings.Same(_stored);
    public bool IsChanged => Terrain != Region.Terrain || TriggersChanged;

    /// <summary>What still has to be chosen before it can be saved (null: nothing).</summary>
    public string? Missing(IReadOnlyList<RegionSetupEffect> effects) => TriggersChanged ? Settings.Missing(effects) : null;

    /// <summary>The GM changed the settings on this row.</summary>
    public void Touched() => IsSuggested = false;

    /// <summary>Gives it the settings chosen for several regions; null leaves that part alone.</summary>
    public void Give(MapTerrain? terrain, RegionSetupSettings? settings)
    {
        Terrain = terrain ?? Terrain;
        if (settings == null || HasOwnTriggers)
            return;
        Settings = settings.Copy();
        Touched();
    }

    public RegionSetupChoice ToChoice() => new()
    {
        RegionId = Region.Id,
        Terrain = Terrain != Region.Terrain ? Terrain : null,
        Settings = TriggersChanged ? Settings.Copy() : null
    };

    /// <summary>Whether a region came with an import and hasn't been set up since.</summary>
    public static bool NeedsSetup(MapRegionDto region) => region.Imported && region.File is { SetUp: false };

    /// <summary>What the file says about a region, a phrase each.</summary>
    public static List<string> FileSays(MapRegionDto region)
    {
        var says = new List<string>();
        if (region.File is not { } file)
            return says;
        if (file.Terrain != region.Terrain)
            says.Add($"terrain: {file.Terrain.ToString().ToLowerInvariant()}");
        if (file.Behaviors.Count > 0)
            says.Add($"Foundry behavior{(file.Behaviors.Count == 1 ? "" : "s")} not imported: {string.Join(", ", file.Behaviors)}");
        if (!string.IsNullOrWhiteSpace(file.Effect))
            says.Add($"effect: {file.Effect}");
        if (file.DamageSV is { } sv)
            says.Add($"damage: SV {sv}{(file.DamageType is { } type ? $" {type}" : "")}{(file.DamageLocation is { } location ? $", {location}" : "")}");
        if (!string.IsNullOrWhiteSpace(file.Notes))
            says.Add($"notes: {file.Notes}");
        return says;
    }
}

/// <summary>
/// Sets up several regions of a library map at once (its owner, a game master, or an administrator): each
/// one's terrain and what it does to a character. All of them or, when one can't be, none. The regions count
/// as set up afterwards, so the screen doesn't offer them again until an import changes them.
/// </summary>
[Serializable]
public class MapRegionSetup : CommandBase<MapRegionSetup>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapRegionSetup), new MapAccessRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    public static readonly PropertyInfo<int> SetUpProperty = RegisterProperty<int>(nameof(SetUp));
    /// <summary>How many regions were set up.</summary>
    public int SetUp
    {
        get => ReadProperty(SetUpProperty);
        private set => LoadProperty(SetUpProperty, value);
    }

    /// <summary>The <paramref name="choices"/> as the command takes them.</summary>
    public static string ToJson(IEnumerable<RegionSetupChoice> choices) => MapRegionJson.SerializeList(choices.ToList());

    [Execute]
    private async Task ExecuteAsync(int mapId, string choicesJson, [Inject] IMapDal mapDal, [Inject] IEffectTemplateDal templateDal,
        [Inject] IUnitOfWork unitOfWork)
    {
        var choices = MapRegionJson.DeserializeList<RegionSetupChoice>(choicesJson);
        if (choices.Count == 0)
            return;
        SetUp = await unitOfWork.RunAsync(async () =>
        {
            MapDto map;
            try
            {
                map = await mapDal.GetMapAsync(mapId);
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException(MapImportService.MapGoneMessage);
            }
            var templates = new Dictionary<int, string>();
            foreach (var settings in choices.Select(c => c.Settings).OfType<RegionSetupSettings>())
            {
                if (settings.Missing([]) is { } missing)
                    throw new InvalidOperationException(missing);
                if (!settings.HasEffect || settings.EffectTemplateId is not { } id || templates.ContainsKey(id))
                    continue;
                // It may have been deleted since the GM chose it
                templates[id] = await templateDal.GetTemplateAsync(id) is { IsActive: true } template
                    ? template.Name
                    : throw new InvalidOperationException(RegionMessages.EffectGone(settings.EffectName));
            }
            foreach (var choice in choices)
                Apply(map.Document, choice, templates);
            await mapDal.SaveMapAsync(map);
            return choices.Count;
        });
    }

    private static void Apply(MapDocumentDto doc, RegionSetupChoice choice, Dictionary<int, string> templates)
    {
        var region = doc.Regions.FirstOrDefault(r => r.Id == choice.RegionId)
            ?? throw new InvalidOperationException(RegionMessages.RegionGone);
        var changed = MapRegionJson.Copy(region);
        changed.Terrain = choice.Terrain ?? region.Terrain;
        if (choice.Settings is { } settings)
        {
            // Changed in the region editor since the screen read it
            if (RegionSetupSettings.From(region.Triggers) == null)
                throw new InvalidOperationException(RegionMessages.TriggersChanged(region.Name));
            settings.ApplyTo(changed.Triggers, settings.EffectTemplateId is { } id ? templates.GetValueOrDefault(id) : null);
        }
        // It counts as set up from then on, as after any edit
        MapRegionChanges.Update(doc, changed, isScene: false);
    }
}
