using Csla;
using Csla.Core;
using Csla.Rules;
using Csla.Rules.CommonRules;
using Csla.Serialization.Mobile;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using GameMechanics.Reference;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics
{
  [Serializable]
  public partial class CharacterEdit : BusinessBase<CharacterEdit>
  {
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterEdit), new GameMechanics.Security.IsCallerRule(Csla.Rules.AuthorizationActions.CreateObject, 0, staffMayActForOthers: true));
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterEdit), new GameMechanics.Security.CharacterAccessRule(Csla.Rules.AuthorizationActions.GetObject, write: false));
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterEdit), new GameMechanics.Security.CharacterEditRule(Csla.Rules.AuthorizationActions.EditObject));
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterEdit), new GameMechanics.Security.CharacterAccessRule(Csla.Rules.AuthorizationActions.DeleteObject, write: true));
    }

    public bool IsBeingSaved { get; set; }

    // Static calculator for item bonuses (stateless, thread-safe)
    private static readonly ItemBonusCalculator _itemBonusCalculator = new();

    // Loaded with the character (bonus calculations, untrained skills). Carried through the save
    // clone in OnGetState/OnSetState; not undoable: they aren't edits, and n-level undo can't copy them
    [NonSerialized]
    [NotUndoable]
    private List<EquippedItemInfo>? _equippedItems;

    [NonSerialized]
    [NotUndoable]
    private List<Items.GrantedSkillInfo>? _chipGrantedSkills;

    [NonSerialized]
    [NotUndoable]
    private List<Skill>? _skillDefinitions;

    /// <summary>
    /// Every skill's definition, loaded with the character, so an action can use a skill the
    /// character hasn't learned at level 0 (<see cref="SkillLookup.Resolve"/>). Empty for a
    /// character that hasn't been fetched.
    /// </summary>
    public IReadOnlyList<Skill> SkillDefinitions => _skillDefinitions ?? [];

    /// <summary>
    /// Result from the last concentration effect that completed or was interrupted.
    /// Used by UI/controller to handle deferred actions like magazine reload.
    /// Cleared after processing.
    /// </summary>
    [NonSerialized]
    private ConcentrationCompletionResult? _lastConcentrationResult;

    /// <summary>
    /// Sets equipped items for bonus calculations. A fetched character comes with them; call
    /// this to replace them (a character built in memory, or items changed since the fetch).
    /// </summary>
    /// <param name="items">Character items with templates populated.</param>
    public void SetEquippedItems(IEnumerable<CharacterItem> items)
    {
      _equippedItems = items
        .Where(i => i.Template != null)
        .Select(i => new EquippedItemInfo(i, i.Template!))
        .ToList();
    }

    /// <summary>
    /// Clears equipped items cache. Call when items are modified.
    /// </summary>
    public void ClearEquippedItems()
    {
      _equippedItems = null;
    }

    /// <summary>
    /// Gets the currently equipped items. Returns null if items haven't been loaded.
    /// </summary>
    public IReadOnlyList<EquippedItemInfo>? GetEquippedItems()
    {
      return _equippedItems;
    }

    /// <summary>
    /// Sets chip-granted skills from what's socketed in the character's items in use (design/POWERS.md "Sockets": skill
    /// chips in an equipped Skillwire, or a gem granting a skill in an equipped sword), from ALL the character's items
    /// (equipped + unequipped). A fetched character comes with them.
    /// </summary>
    public void SetChipItems(IEnumerable<CharacterItem> allItems)
    {
      var itemList = allItems.Where(i => i.Template != null).ToList();

      _chipGrantedSkills = [];

      {
        // Socketed items in use: in a host that is equipped (or socketed in one)
        var chips = Items.ItemSockets.InUse(itemList)
          .Where(i => Items.ItemSockets.HostOf(i, itemList) != null)
          .ToList();

        foreach (var chip in chips)
        {
          var grantBonus = chip.Template!.SkillBonuses
            .FirstOrDefault(b => b.BonusType == BonusType.GrantSkill);
          if (grantBonus == null) continue;

          // Primary attribute stored in CustomProperties JSON: {"chipPrimaryAttribute":"INT"}
          var primaryAttr = "INT"; // default
          if (!string.IsNullOrEmpty(chip.Template.CustomProperties))
          {
            try
            {
              var props = System.Text.Json.JsonDocument.Parse(chip.Template.CustomProperties);
              if (props.RootElement.TryGetProperty("chipPrimaryAttribute", out var attrEl))
                primaryAttr = attrEl.GetString() ?? primaryAttr;
            }
            catch { }
          }

          _chipGrantedSkills.Add(new Items.GrantedSkillInfo(
            SkillName: grantBonus.SkillName,
            SkillLevel: (int)grantBonus.BonusValue,
            PrimaryAttribute: primaryAttr,
            ChipName: chip.Template.Name,
            ChipItemId: chip.Id));
        }
      }
    }

    /// <summary>Clears chip grants cache. Call when items change.</summary>
    public void ClearChipItems() => _chipGrantedSkills = null;

    /// <summary>Returns all chip-granted skills: what's socketed in items in use (chips in equipped Skillwires).</summary>
    public IEnumerable<Items.GrantedSkillInfo> GetChipGrantedSkills()
      => _chipGrantedSkills ?? Enumerable.Empty<Items.GrantedSkillInfo>();

    /// <summary>
    /// Returns the bonus levels a chip adds to a skill (0 if chip doesn't improve on native level).
    /// Used by SkillEdit.AbilityScore to apply override.
    /// </summary>
    public int GetChipSkillLevelBonus(string skillName, int nativeSkillLevel)
    {
      if (_chipGrantedSkills == null) return 0;
      var chipGrants = _chipGrantedSkills
        .Where(s => s.SkillName.Equals(skillName, StringComparison.OrdinalIgnoreCase))
        .ToList();
      if (chipGrants.Count == 0) return 0;
      var best = chipGrants.Select(s => s.SkillLevel).Max();
      return best > nativeSkillLevel ? best - nativeSkillLevel : 0;
    }

    /// <summary>
    /// Result from the last concentration effect that completed or was interrupted.
    /// The UI/controller layer should read this after processing effect expiration/removal.
    /// </summary>
    public ConcentrationCompletionResult? LastConcentrationResult
    {
      get => _lastConcentrationResult;
      set => _lastConcentrationResult = value;
    }

    /// <summary>
    /// Clears the last concentration result after processing.
    /// Call this after the UI/controller has handled the result.
    /// </summary>
    public void ClearConcentrationResult()
    {
      _lastConcentrationResult = null;
    }

    protected override void OnPropertyChanged(Csla.Core.IPropertyInfo propertyInfo)
    {
      base.OnPropertyChanged(propertyInfo);
      // Suppression reads the clock (a source's cut-off runs on it) and the character's own cut-offs: a change
      // to either drops the effects' cached suppression set (design/POWERS.md "Built (stage 11)"; review
      // finding 6), so the next read recomputes it
      if (propertyInfo == CurrentGameTimeSecondsProperty || propertyInfo == SourceOutagesJsonProperty
          || propertyInfo == TableSourcesJsonProperty)
        Effects?.InvalidateSuppression();
    }

    protected override void OnChildChanged(ChildChangedEventArgs e)
    {
      if (!IsBeingSaved)
      {
        if (e.ChildObject is AttributeEdit)
        {
          BusinessRules.CheckRules(FatigueProperty);
          BusinessRules.CheckRules(VitalityProperty);
          OnPropertyChanged(FatigueProperty);
          OnPropertyChanged(VitalityProperty);
        }
        else if (e.ChildObject is SkillEdit)
        {
          BusinessRules.CheckRules(ActionPointsProperty);
          OnPropertyChanged(ActionPointsProperty);
        }
        else if (e.ChildObject is Fatigue &&
                 e.PropertyChangedArgs?.PropertyName == nameof(GameMechanics.Fatigue.Value) &&
                 ActionPoints != null)
        {
          // AP recovery tracks current FAT (ACTION_POINTS.md)
          ActionPoints.RecalculateRecovery(this);
        }
      }
    }

    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    public int Id
    {
      get => GetProperty(IdProperty);
      private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<int> VersionProperty = RegisterProperty<int>(nameof(Version));
    /// <summary>
    /// The stored version this object was loaded from. Saving fails with a concurrency error
    /// (<see cref="Threa.Dal.ConcurrencyException"/>) if the stored character changed since.
    /// </summary>
    public int Version
    {
      get => GetProperty(VersionProperty);
      private set => LoadProperty(VersionProperty, value);
    }

    public static readonly PropertyInfo<int> PlayerIdProperty = RegisterProperty<int>(nameof(PlayerId));
    public int PlayerId
    {
      get => GetProperty(PlayerIdProperty);
      private set => LoadProperty(PlayerIdProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    [Required]
    [Display(Name = "Character name")]
    public string Name
    {
      get => GetProperty(NameProperty);
      set => SetProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string> TrueNameProperty = RegisterProperty<string>(nameof(TrueName));
    [Display(Name = "True name")]
    public string TrueName
    {
      get => GetProperty(TrueNameProperty);
      set => SetProperty(TrueNameProperty, value);
    }

    public static readonly PropertyInfo<string> AliasesProperty = RegisterProperty<string>(nameof(Aliases));
    public string Aliases
    {
      get => GetProperty(AliasesProperty);
      set => SetProperty(AliasesProperty, value);
    }

    public static readonly PropertyInfo<string> SpeciesProperty = RegisterProperty<string>(nameof(Species));
    public string Species
    {
      get => GetProperty(SpeciesProperty);
      set => SetProperty(SpeciesProperty, value);
    }

    public static readonly PropertyInfo<string> SkinDescriptionProperty = RegisterProperty<string>(nameof(SkinDescription));
    [Display(Name = "Skin")]
    public string SkinDescription
    {
      get => GetProperty(SkinDescriptionProperty);
      set => SetProperty(SkinDescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> HairDescriptionProperty = RegisterProperty<string>(nameof(HairDescription));
    [Display(Name = "Hair")]
    public string HairDescription
    {
      get => GetProperty(HairDescriptionProperty);
      set => SetProperty(HairDescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> HeightProperty = RegisterProperty<string>(nameof(Height));
    public string Height
    {
      get => GetProperty(HeightProperty);
      set => SetProperty(HeightProperty, value);
    }

    public static readonly PropertyInfo<string> WeightProperty = RegisterProperty<string>(nameof(Weight));
    public string Weight
    {
      get => GetProperty(WeightProperty);
      set => SetProperty(WeightProperty, value);
    }

    public static readonly PropertyInfo<long?> BirthdateProperty = RegisterProperty<long?>(nameof(Birthdate));
    [Display(Name = "Birth date")]
    public long? Birthdate
    {
      get => GetProperty(BirthdateProperty);
      set => SetProperty(BirthdateProperty, value);
    }

    public static readonly PropertyInfo<string> DescriptionProperty = RegisterProperty<string>(nameof(Description));
    public string Description
    {
      get => GetProperty(DescriptionProperty);
      set => SetProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> ImageUrlProperty = RegisterProperty<string>(nameof(ImageUrl));
    public string ImageUrl
    {
      get => GetProperty(ImageUrlProperty);
      set => SetProperty(ImageUrlProperty, value);
    }

    public static readonly PropertyInfo<string> NotesProperty = RegisterProperty<string>(nameof(Notes));
    public string Notes
    {
      get => GetProperty(NotesProperty);
      set => SetProperty(NotesProperty, value);
    }

    public static readonly PropertyInfo<AttributeEditList> AttributeListProperty = RegisterProperty<AttributeEditList>(nameof(AttributeList));
    public AttributeEditList AttributeList
    {
      get => GetProperty(AttributeListProperty);
      private set => LoadProperty(AttributeListProperty, value);
    }

    public static readonly PropertyInfo<Fatigue> FatigueProperty = RegisterProperty<Fatigue>(nameof(Fatigue));
    public Fatigue Fatigue
    {
      get => GetProperty(FatigueProperty);
      private set => LoadProperty(FatigueProperty, value);
    }

    public static readonly PropertyInfo<Vitality> VitalityProperty = RegisterProperty<Vitality>(nameof(Vitality));
    public Vitality Vitality
    {
      get => GetProperty(VitalityProperty);
      private set => LoadProperty(VitalityProperty, value);
    }

    public static readonly PropertyInfo<EffectList> EffectsProperty = RegisterProperty<EffectList>(nameof(Effects));
    /// <summary>
    /// All active effects on this character (wounds, buffs, debuffs, poisons, spells, etc.).
    /// </summary>
    public EffectList Effects
    {
      get => GetProperty(EffectsProperty);
      private set => LoadProperty(EffectsProperty, value);
    }

    /// <summary>
    /// Gets the active concentration effect on this character, if any.
    /// </summary>
    /// <returns>The concentration effect, or null if not concentrating</returns>
    public EffectRecord? GetConcentrationEffect()
    {
      foreach (var effect in Effects)
      {
        if (effect.EffectType == EffectType.Concentration)
          return effect;
      }
      return null;
    }

    /// <summary>
    /// Gets the type of concentration the character is performing.
    /// </summary>
    /// <returns>The concentration type (e.g., "MagazineReload", "SustainedSpell"), or null if not concentrating</returns>
    public string? GetConcentrationType()
    {
      var effect = GetConcentrationEffect();
      if (effect == null)
        return null;

      var state = ConcentrationState.FromJson(effect.BehaviorState);
      return state?.ConcentrationType;
    }

    /// <summary>
    /// Performs a concentration check against an attacker's AV.
    /// Called when the character uses passive defense while concentrating.
    /// </summary>
    /// <param name="attackerAV">The attacker's Attack Value (target value for the check)</param>
    /// <param name="damageDealt">Damage dealt by the attack (applies -1 per 2 damage penalty)</param>
    /// <param name="diceRoller">Dice roller for testability</param>
    /// <returns>Result of the concentration check</returns>
    public ConcentrationCheckResult CheckConcentration(int attackerAV, int damageDealt, IDiceRoller diceRoller)
    {
      // Check if actually concentrating
      if (GetConcentrationEffect() == null)
      {
        return new ConcentrationCheckResult
        {
          Success = true,  // Not concentrating, no check needed
          Reason = "Not concentrating"
        };
      }

      // Calculate damage penalty: -1 per 2 damage dealt (round down)
      int damagePenalty = -(damageDealt / 2);

      // Focus AS (attribute, level, bonuses); a character who hasn't learned Focus rolls it at
      // level 0 (CONCENTRATION_SYSTEM.md "Concentration Checks")
      int focusAS = Consciousness.FocusAbilityScore(this) + damagePenalty;

      // Roll 4dF+
      int roll = diceRoller.Roll4dFPlus();

      // Calculate result
      int result = focusAS + roll;
      bool success = result >= attackerAV;

      // Break concentration if failed
      if (!success)
      {
        string reason = $"Failed concentration check ({result} vs {attackerAV})";
        ConcentrationBehavior.BreakConcentration(this, reason);
      }

      return new ConcentrationCheckResult
      {
        Success = success,
        AS = focusAS,
        Roll = roll,
        Result = result,
        TV = attackerAV,
        DamagePenalty = damagePenalty,
        Reason = success ? null : "Check failed"
      };
    }

    /// <summary>
    /// Performs a concentration check against an attacker's AV using default dice roller.
    /// </summary>
    /// <param name="attackerAV">The attacker's Attack Value (target value for the check)</param>
    /// <param name="damageDealt">Damage dealt by the attack (applies -1 per 2 damage penalty)</param>
    /// <returns>Result of the concentration check</returns>
    public ConcentrationCheckResult CheckConcentration(int attackerAV, int damageDealt)
    {
      return CheckConcentration(attackerAV, damageDealt, new RandomDiceRoller());
    }

    public static readonly PropertyInfo<bool> IsPassedOutProperty = RegisterProperty<bool>(nameof(IsPassedOut));
    [Display(Name = "Is passed out")]
    public bool IsPassedOut
    {
      get => GetProperty(IsPassedOutProperty);
      set => SetProperty(IsPassedOutProperty, value);
    }

    public static readonly PropertyInfo<long?> DiedAtGameTimeProperty = RegisterProperty<long?>(nameof(DiedAtGameTime));
    /// <summary>
    /// Game time (epoch seconds) the character died, or null while alive. Set when VIT reaches 0
    /// (<see cref="CheckDeath"/>); cleared by a revival (<see cref="GamePlay.CharacterReviver"/>).
    /// </summary>
    public long? DiedAtGameTime
    {
      get => GetProperty(DiedAtGameTimeProperty);
      set => SetProperty(DiedAtGameTimeProperty, value);
    }

    /// <summary>Whether the character is dead.</summary>
    public bool IsDead => DiedAtGameTime.HasValue;

    // The chronicle, carried as JSON so it survives CSLA's clone (a managed string property)
    public static readonly PropertyInfo<string> EventsJsonProperty = RegisterProperty<string>(nameof(EventsJson));
    private string EventsJson
    {
      get => GetProperty(EventsJsonProperty) is { Length: > 0 } json ? json : "[]";
      set => SetProperty(EventsJsonProperty, value);
    }

    /// <summary>
    /// The character's stored chronicle events (first played, deaths, revivals...), oldest first.
    /// Birth isn't stored; <see cref="GetChronicle"/> adds it from the Birthdate.
    /// </summary>
    public IReadOnlyList<CharacterEvent> Events =>
      (JsonSerializer.Deserialize<List<CharacterEvent>>(EventsJson) ?? [])
        .OrderBy(e => e.GameTimeSeconds).ToList();

    /// <summary>The chronicle for display: birth (from the Birthdate) and the stored events, oldest first.</summary>
    public IReadOnlyList<CharacterEvent> GetChronicle()
    {
      var all = Events.ToList();
      if (Birthdate is { } born)
        all.Add(new CharacterEvent { GameTimeSeconds = born, Kind = CharacterEventKind.Birth, Description = "Born" });
      return all.OrderBy(e => e.GameTimeSeconds).ToList();
    }

    /// <summary>Adds an event to the chronicle.</summary>
    public void RecordEvent(CharacterEventKind kind, long gameTimeSeconds, string description)
    {
      var events = JsonSerializer.Deserialize<List<CharacterEvent>>(EventsJson) ?? [];
      events.Add(new CharacterEvent { GameTimeSeconds = gameTimeSeconds, Kind = kind, Description = description });
      EventsJson = JsonSerializer.Serialize(events);
    }

    // Ended sustained concentrations whose linked effects are still to be removed, carried as JSON
    // so they survive CSLA's clone and are saved with the character
    public static readonly PropertyInfo<string> PendingLinkedEffectRemovalsJsonProperty = RegisterProperty<string>(nameof(PendingLinkedEffectRemovalsJson));
    private string PendingLinkedEffectRemovalsJson
    {
      get => GetProperty(PendingLinkedEffectRemovalsJsonProperty) is { Length: > 0 } json ? json : "[]";
      set => SetProperty(PendingLinkedEffectRemovalsJsonProperty, value);
    }

    /// <summary>
    /// Sustained concentrations of this character's that ended and whose linked effects (on their
    /// targets) haven't been removed yet. Saved with the character, so the record survives whatever
    /// ended the concentration; <see cref="Effects.LinkedEffectCleanup"/> carries it out (the time
    /// system at the next advance, the GM's <see cref="GamePlay.EffectRemover"/> at once).
    /// </summary>
    public IReadOnlyList<LinkedEffectRemoval> PendingLinkedEffectRemovals =>
      JsonSerializer.Deserialize<List<LinkedEffectRemoval>>(PendingLinkedEffectRemovalsJson) ?? [];

    /// <summary>Records an ended sustained concentration whose linked effects are to be removed.</summary>
    public void AddPendingLinkedEffectRemoval(LinkedEffectRemoval removal)
    {
      var pending = JsonSerializer.Deserialize<List<LinkedEffectRemoval>>(PendingLinkedEffectRemovalsJson) ?? [];
      pending.Add(removal);
      PendingLinkedEffectRemovalsJson = JsonSerializer.Serialize(pending);
    }

    /// <summary>
    /// Forgets the first <paramref name="count"/> pending linked-effect removals (carried out);
    /// any recorded since (by an effect the removal ended) stay pending.
    /// </summary>
    public void ClearPendingLinkedEffectRemovals(int count)
    {
      var pending = JsonSerializer.Deserialize<List<LinkedEffectRemoval>>(PendingLinkedEffectRemovalsJson) ?? [];
      if (count <= 0 || pending.Count == 0)
        return;
      PendingLinkedEffectRemovalsJson = JsonSerializer.Serialize(pending.Skip(count).ToList());
    }

    /// <summary>
    /// If VIT has reached 0, the character dies now (at <see cref="CurrentGameTimeSeconds"/>): the
    /// death is recorded in the chronicle. Death is judged on VIT as it stands, after pending
    /// damage has been applied. Returns whether the character died just now.
    /// </summary>
    public bool CheckDeath()
    {
      if (IsDead || Vitality.Value > 0)
        return false;
      DiedAtGameTime = CurrentGameTimeSeconds;
      IsPassedOut = false;
      PassedOutByGm = false;
      RecordEvent(CharacterEventKind.Death, CurrentGameTimeSeconds, "Died");
      return true;
    }

    public static readonly PropertyInfo<bool> PassedOutByGmProperty = RegisterProperty<bool>(nameof(PassedOutByGm));
    /// <summary>
    /// Knocked out by the GM (<see cref="GamePlay.PassedOutSetter"/>): the automatic come-to rules
    /// don't apply; the character stays out until the GM brings them round.
    /// </summary>
    public bool PassedOutByGm
    {
      get => GetProperty(PassedOutByGmProperty);
      set => SetProperty(PassedOutByGmProperty, value);
    }

    public static readonly PropertyInfo<string?> LastConcentrationCheckProperty = RegisterProperty<string?>(nameof(LastConcentrationCheck));
    /// <summary>
    /// The last skill roll made when a pre-use concentration completed, as logged ("Alia's Lockpick, concentration
    /// complete: AS 10 + 4dF+ (+3) = 13 vs TV 10, success (SV +3)"), or why it wasn't rolled; null or empty if none
    /// yet (CSLA starts a string property at "").
    /// Saved (<see cref="Combat.CombatService.CompletePreUseSkill"/> sets it): an NPC agent reads it in <c>get_npc</c>.
    /// </summary>
    public string? LastConcentrationCheck
    {
      get => GetProperty(LastConcentrationCheckProperty);
      set => SetProperty(LastConcentrationCheckProperty, value);
    }

    public static readonly PropertyInfo<long?> LastConcentrationCheckAtProperty = RegisterProperty<long?>(nameof(LastConcentrationCheckAt));
    /// <summary>The game time (seconds) of <see cref="LastConcentrationCheck"/>.</summary>
    public long? LastConcentrationCheckAt
    {
      get => GetProperty(LastConcentrationCheckAtProperty);
      set => SetProperty(LastConcentrationCheckAtProperty, value);
    }

    /// <summary>
    /// Whether the character can take actions at all (GAME_RULES_SPECIFICATION.md, low FAT and
    /// VIT): not passed out, FAT above 0 and VIT above 1. Passive defense and resting don't need it.
    /// </summary>
    public bool CanAct => CannotActReason is null;

    /// <summary>
    /// Why the character can't take actions (for messages), or null if they can.
    /// </summary>
    public string? CannotActReason => CannotActReasonFor(Name, IsDead, IsPassedOut, Fatigue.Value, Vitality.Value);

    /// <summary>
    /// <see cref="CannotActReason"/> from a character's stored state, for readers that don't load
    /// the character (the battle map's moves).
    /// </summary>
    public static string? CannotActReasonFor(string name, bool isDead, bool isPassedOut, int fatigue, int vitality) =>
      isDead ? $"{name} is dead" :
      isPassedOut ? $"{name} is passed out" :
      fatigue <= 0 ? $"{name} has no FAT left" :
      vitality <= 1 ? $"{name} is too badly hurt to act (VIT {vitality})" :
      null;

    public static readonly PropertyInfo<bool> IsPlayableProperty = RegisterProperty<bool>(nameof(IsPlayable));
    [Display(Name = "Is playable")]
    public bool IsPlayable
    {
      get => GetProperty(IsPlayableProperty);
      private set => LoadProperty(IsPlayableProperty, value);
    }

    // Stored as text (comma-separated ids): CSLA's serializer carries strings, not Guid lists
    public static readonly PropertyInfo<string> TableIdsProperty = RegisterProperty<string>(nameof(TableIds), string.Empty);
    /// <summary>
    /// The tables the character is at (loaded when fetched). Lets the authorization rules check an
    /// NPC agent's edits in memory, without a database lookup. A table joined after the fetch
    /// isn't here until the character is fetched again.
    /// </summary>
    public IReadOnlyList<Guid> TableIds =>
      GetProperty(TableIdsProperty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();

    public static readonly PropertyInfo<Combat.TargetSize> SpeciesSizeProperty =
      RegisterProperty<Combat.TargetSize>(nameof(SpeciesSize), "Species size", Combat.TargetSize.Normal);
    /// <summary>
    /// The size of the character's species (design/BATTLE_MAP.md "Built (stage 20)", <see cref="Reference.SpeciesSizes"/>):
    /// the target size TV modifier against a ranged attack on it, which <see cref="Combat.DefenseOptions"/> fills in.
    /// Read from the species when the character is fetched or created with its species (and when its species changes,
    /// <see cref="UpdateSpeciesModifiers"/>), and on a save whenever <see cref="Species"/> isn't the species it was read
    /// for (a character created without its species object, or a species set directly); not stored with the character.
    /// Medium for a species without one.
    /// </summary>
    public Combat.TargetSize SpeciesSize
    {
      get => GetProperty(SpeciesSizeProperty);
      private set => LoadProperty(SpeciesSizeProperty, value);
    }

    /// <summary>The species <see cref="SpeciesSize"/> was read for (null: not read yet).</summary>
    private static readonly PropertyInfo<string?> SpeciesSizeOfProperty =
      RegisterProperty<string?>("SpeciesSizeOf", "Species size of", null);

    private void LoadSpeciesSize(Combat.TargetSize size, string? speciesId)
    {
      SpeciesSize = size;
      LoadProperty(SpeciesSizeOfProperty, speciesId);
    }

    /// <summary>
    /// On a save: if <see cref="Species"/> isn't the species <see cref="SpeciesSize"/> was read for, reads the stored
    /// species' size (Medium for a species not stored).
    /// </summary>
    private async Task SyncSpeciesSizeAsync(ISpeciesDal speciesDal)
    {
      if (string.Equals(ReadProperty(SpeciesSizeOfProperty), Species, StringComparison.Ordinal))
        return;
      LoadSpeciesSize(await StoredSpeciesSizeAsync(speciesDal, Species), Species);
    }

    public static readonly PropertyInfo<bool> IsNpcProperty = RegisterProperty<bool>(nameof(IsNpc));
    [Display(Name = "Is NPC")]
    public bool IsNpc
    {
      get => GetProperty(IsNpcProperty);
      set
      {
        SetProperty(IsNpcProperty, value);
        AttributeList?.RecheckRules(); // the creation range is for player characters
      }
    }

    public static readonly PropertyInfo<bool> IsTemplateProperty = RegisterProperty<bool>(nameof(IsTemplate));
    [Display(Name = "Is Template")]
    public bool IsTemplate
    {
      get => GetProperty(IsTemplateProperty);
      set
      {
        SetProperty(IsTemplateProperty, value);
        AttributeList?.RecheckRules();
      }
    }

    public static readonly PropertyInfo<bool> VisibleToPlayersProperty = RegisterProperty<bool>(nameof(VisibleToPlayers));
    [Display(Name = "Visible to Players")]
    public bool VisibleToPlayers
    {
      get => GetProperty(VisibleToPlayersProperty);
      set => SetProperty(VisibleToPlayersProperty, value);
    }

    public static readonly PropertyInfo<bool> IsColdProperty = RegisterProperty<bool>(nameof(IsCold));
    /// <summary>
    /// The creature gives off no heat (undead, a robot): thermal sight doesn't see it in the dark
    /// (design/BATTLE_MAP.md "Built (stage 15)"; every character is warm unless this is set).
    /// </summary>
    [Display(Name = "Cold (thermal sight doesn't see it)")]
    public bool IsCold
    {
      get => GetProperty(IsColdProperty);
      set => SetProperty(IsColdProperty, value);
    }

    public static readonly PropertyInfo<bool> AgentControlledProperty =
      RegisterProperty<bool>(nameof(AgentControlled), "Agent controlled", true);
    /// <summary>
    /// True (the default): the table's NPC agent runs this NPC. False: the GM runs it, and the NPC
    /// agent's action tools refuse to act for it (design/NPC_AGENT_MCP.md, "NPC generation"). Stored
    /// with the character; a row stored before the flag existed has no property and reads as true.
    /// </summary>
    [Display(Name = "Run by the NPC agent")]
    public bool AgentControlled
    {
      get => GetProperty(AgentControlledProperty);
      set => SetProperty(AgentControlledProperty, value);
    }

    /// <summary>Whether the caller may set <see cref="IsCold"/>: a game master or administrator (a player can't make their own character invisible to thermal sight).</summary>
    public bool CanEditIsCold() => Security.ThreaPrincipal.IsStaff(ApplicationContext?.User);

    public override bool CanWriteProperty(Csla.Core.IPropertyInfo property)
    {
      if (property == IsColdProperty && !CanEditIsCold())
        return false;
      return base.CanWriteProperty(property);
    }

    public static readonly PropertyInfo<bool> IsArchivedProperty = RegisterProperty<bool>(nameof(IsArchived));
    [Display(Name = "Is Archived")]
    public bool IsArchived
    {
      get => GetProperty(IsArchivedProperty);
      set => SetProperty(IsArchivedProperty, value);
    }

    public static readonly PropertyInfo<string> SettingProperty = RegisterProperty<string>(nameof(Setting));
    public string Setting
    {
      get => GetProperty(SettingProperty);
      set
      {
        var oldSetting = GetProperty(SettingProperty);
        SetProperty(SettingProperty, value);
        if (value != oldSetting)
          AddWalletCurrenciesFor(value);
      }
    }

    /// <summary>
    /// When the setting changes, the wallet gains the new setting's currencies (at zero) and
    /// keeps the old ones with their amounts: a table switched to sci-fi and back gives the
    /// fantasy coins back. Pages show the current setting's (<see cref="CurrentWallet"/>).
    /// </summary>
    private void AddWalletCurrenciesFor(string setting)
    {
      // The portals are services: after a clone (every save clones) the field is empty, so
      // resolve them from the application context
      var walletPortal = _walletPortal ?? ApplicationContext?.GetRequiredService<IChildDataPortal<WalletEditList>>();
      if (walletPortal == null) return;
      var wallet = GetProperty(WalletProperty);
      if (wallet == null)
      {
        Wallet = walletPortal.CreateChild(setting);
        return;
      }
      var entryPortal = ApplicationContext?.GetRequiredService<IChildDataPortal<WalletEntryEdit>>();
      if (entryPortal != null)
        wallet.AddMissing(setting, entryPortal);
    }

    /// <summary>
    /// The wallet entries of the character's current setting's currencies (the wallet also keeps
    /// another setting's money, from a table that was switched). Pages show and change these.
    /// </summary>
    public IReadOnlyList<WalletEntryEdit> CurrentWallet => Wallet?.ForSetting(Setting) ?? [];

    #region State that must survive a clone

    // The data portal clones the object on every save, and a clone carries only CSLA-managed
    // state. These caches live in plain fields, so they're carried explicitly; without them the
    // saved copy the page keeps would lose its item and chip bonuses and its skill baseline.
    private const string EquippedItemsState = "threa.equippedItems";
    private const string ChipGrantedSkillsState = "threa.chipGrantedSkills";
    private const string OriginalSkillLevelsState = "threa.originalSkillLevels";
    private const string SkillDefinitionsState = "threa.skillDefinitions";

    protected override void OnGetState(SerializationInfo info, StateMode mode)
    {
      base.OnGetState(info, mode);
      if (_equippedItems != null)
        info.AddValue(EquippedItemsState, JsonSerializer.Serialize(_equippedItems.Select(e => WithTemplate(e)).ToList()));
      if (_chipGrantedSkills != null)
        info.AddValue(ChipGrantedSkillsState, JsonSerializer.Serialize(_chipGrantedSkills));
      // Reference data that never changes with an edit: carried through the save clone, not
      // copied into every undo snapshot (OnSetState keeps the current list when it's absent)
      if (_skillDefinitions != null && mode != StateMode.Undo)
        info.AddValue(SkillDefinitionsState, JsonSerializer.Serialize(_skillDefinitions));
      info.AddValue(OriginalSkillLevelsState, JsonSerializer.Serialize(_originalSkillLevels));
    }

    protected override void OnSetState(SerializationInfo info, StateMode mode)
    {
      base.OnSetState(info, mode);
      _equippedItems = info.Values.ContainsKey(EquippedItemsState)
        ? JsonSerializer.Deserialize<List<CharacterItem>>(info.GetValue<string>(EquippedItemsState))!
            .Where(i => i.Template != null)
            .Select(i => new EquippedItemInfo(i, i.Template!))
            .ToList()
        : null;
      _chipGrantedSkills = info.Values.ContainsKey(ChipGrantedSkillsState)
        ? JsonSerializer.Deserialize<List<Items.GrantedSkillInfo>>(info.GetValue<string>(ChipGrantedSkillsState))
        : null;
      if (info.Values.ContainsKey(SkillDefinitionsState))
        _skillDefinitions = JsonSerializer.Deserialize<List<Skill>>(info.GetValue<string>(SkillDefinitionsState));
      if (info.Values.ContainsKey(OriginalSkillLevelsState))
        _originalSkillLevels = JsonSerializer.Deserialize<Dictionary<string, int>>(info.GetValue<string>(OriginalSkillLevelsState))
          ?? new Dictionary<string, int>();
    }

    /// <summary>The item with its template attached, as SetEquippedItems needs it.</summary>
    private static CharacterItem WithTemplate(EquippedItemInfo equipped)
    {
      equipped.Item.Template ??= equipped.Template;
      return equipped.Item;
    }

    #endregion

    [NonSerialized]
    [NotUndoable]
    private IChildDataPortal<WalletEditList>? _walletPortal;

    // Template organization properties (for NPC templates)

    public static readonly PropertyInfo<string?> CategoryProperty = RegisterProperty<string?>(nameof(Category));
    [Display(Name = "Category")]
    public string? Category
    {
      get => GetProperty(CategoryProperty);
      set => SetProperty(CategoryProperty, value);
    }

    public static readonly PropertyInfo<string?> TagsProperty = RegisterProperty<string?>(nameof(Tags));
    [Display(Name = "Tags")]
    public string? Tags
    {
      get => GetProperty(TagsProperty);
      set => SetProperty(TagsProperty, value);
    }

    public static readonly PropertyInfo<string?> TemplateNotesProperty = RegisterProperty<string?>(nameof(TemplateNotes));
    [Display(Name = "Template Notes")]
    public string? TemplateNotes
    {
      get => GetProperty(TemplateNotesProperty);
      set => SetProperty(TemplateNotesProperty, value);
    }

    public static readonly PropertyInfo<NpcDisposition> DefaultDispositionProperty = RegisterProperty<NpcDisposition>(nameof(DefaultDisposition));
    [Display(Name = "Default Disposition")]
    public NpcDisposition DefaultDisposition
    {
      get => GetProperty(DefaultDispositionProperty);
      set => SetProperty(DefaultDispositionProperty, value);
    }

    public static readonly PropertyInfo<int> DifficultyRatingProperty = RegisterProperty<int>(nameof(DifficultyRating));
    [Display(Name = "Difficulty Rating")]
    public int DifficultyRating
    {
      get => GetProperty(DifficultyRatingProperty);
      // Internal: the NPC generator sets it to the archetype's tier (Minion 1 ... Boss 5), design/NPC_AGENT_MCP.md "NPC generation"
      internal set => LoadProperty(DifficultyRatingProperty, value);
    }

    // Source template tracking (for spawned NPCs)

    public static readonly PropertyInfo<int?> SourceTemplateIdProperty = RegisterProperty<int?>(nameof(SourceTemplateId));
    [Display(Name = "Source Template ID")]
    public int? SourceTemplateId
    {
      get => GetProperty(SourceTemplateIdProperty);
      set => SetProperty(SourceTemplateIdProperty, value);
    }

    public static readonly PropertyInfo<string?> SourceTemplateNameProperty = RegisterProperty<string?>(nameof(SourceTemplateName));
    [Display(Name = "Source Template")]
    public string? SourceTemplateName
    {
      get => GetProperty(SourceTemplateNameProperty);
      set => SetProperty(SourceTemplateNameProperty, value);
    }

    /// <summary>
    /// Calculates the difficulty rating based on combat-related skills and health pools.
    /// Call this after skills are set to update the DifficultyRating property.
    /// </summary>
    /// <returns>Calculated difficulty rating (minimum 1).</returns>
    public int CalculateDifficultyRating()
    {
      // Find combat-related skills
      var combatSkills = Skills.Where(s =>
        s.Name.Contains("Combat", StringComparison.OrdinalIgnoreCase) ||
        s.Name.Contains("Melee", StringComparison.OrdinalIgnoreCase) ||
        s.Name.Contains("Ranged", StringComparison.OrdinalIgnoreCase) ||
        s.Name.Contains("Firearms", StringComparison.OrdinalIgnoreCase) ||
        s.Name.Contains("Archery", StringComparison.OrdinalIgnoreCase) ||
        s.Name.Contains("Dodge", StringComparison.OrdinalIgnoreCase) ||
        s.Name.Contains("Block", StringComparison.OrdinalIgnoreCase) ||
        s.Name.Contains("Parry", StringComparison.OrdinalIgnoreCase)
      ).ToList();

      // Calculate average combat AS
      double avgCombatAS = 0;
      if (combatSkills.Count > 0)
      {
        avgCombatAS = combatSkills.Average(s => s.AbilityScore);
      }

      // Add health modifier: (Fatigue + Vitality) / 10
      double healthModifier = (Fatigue.BaseValue + Vitality.BaseValue) / 10.0;

      // Calculate rating: average combat AS + health modifier - 10 (normalize around 0-10)
      int rating = (int)Math.Round(avgCombatAS + healthModifier - 10);

      // Ensure minimum of 1
      rating = Math.Max(1, rating);

      // Store in property
      DifficultyRating = rating;

      return rating;
    }

    public static readonly PropertyInfo<long> CurrentGameTimeSecondsProperty = RegisterProperty<long>(nameof(CurrentGameTimeSeconds));
    /// <summary>
    /// Current game time in seconds from epoch 0.
    /// Updated when character processes time events (rounds or time skips).
    /// Used for epoch-based effect expiration.
    /// </summary>
    public long CurrentGameTimeSeconds
    {
      get => GetProperty(CurrentGameTimeSecondsProperty);
      set => SetProperty(CurrentGameTimeSecondsProperty, value);
    }

    /// <summary>
    /// Activates the character, making it playable. This is a one-way operation.
    /// Once activated, certain properties like attributes become read-only.
    /// </summary>
    public void Activate()
    {
      if (!IsPlayable)
      {
        IsPlayable = true;
        AttributeList?.RecheckRules(); // the creation range no longer applies
      }
    }

    public static readonly PropertyInfo<ActionPoints> ActionPointsProperty = RegisterProperty<ActionPoints>(nameof(ActionPoints));
    [Display(Name = "Action points")]
    public ActionPoints ActionPoints
    {
      get => GetProperty(ActionPointsProperty);
      private set => LoadProperty(ActionPointsProperty, value);
    }

    public static readonly PropertyInfo<SkillEditList> SkillsProperty = RegisterProperty<SkillEditList>(nameof(Skills));
    public SkillEditList Skills
    {
      get => GetProperty(SkillsProperty);
      set => SetProperty(SkillsProperty, value);
    }

    /// <summary>
    /// Dictionary tracking the original skill levels when the character was loaded or created.
    /// Used to determine which skill levels can be decreased during character creation.
    /// Key is skill name, value is the original level.
    /// Note: CSLA business objects are not thread-safe by design. This field should only be
    /// accessed from a single thread. Carried (also into undo snapshots) by OnGetState/OnSetState;
    /// n-level undo can't copy the field itself.
    /// </summary>
    [NotUndoable]
    private Dictionary<string, int> _originalSkillLevels = new Dictionary<string, int>();

    /// <summary>
    /// Gets the original skill levels when the character was loaded or created.
    /// Skills can be decreased to their original level during character creation (before activation).
    /// Note: CSLA business objects are not thread-safe. This property returns the internal dictionary
    /// as IReadOnlyDictionary for single-threaded use only.
    /// </summary>
    public IReadOnlyDictionary<string, int> OriginalSkillLevels => _originalSkillLevels;

    /// <summary>
    /// Captures the current skill levels as the baseline for future modifications.
    /// This method is private and called only during character initialization (Create/Fetch operations).
    /// Re-capturing after initialization would break the contract that original levels represent
    /// the state when the character was first loaded/created.
    /// </summary>
    private void CaptureOriginalSkillLevels()
    {
      _originalSkillLevels.Clear();
      foreach (var skill in Skills)
      {
        _originalSkillLevels[skill.Name] = skill.Level;
      }
    }

    public static readonly PropertyInfo<int> XPTotalProperty = RegisterProperty<int>(nameof(XPTotal));
    [Display(Name = "Total XP")]
    public int XPTotal
    {
      get => GetProperty(XPTotalProperty);
      private set => SetProperty(XPTotalProperty, value);
    }

    public static readonly PropertyInfo<int> XPBankedProperty = RegisterProperty<int>(nameof(XPBanked));
    [Display(Name = "Banked XP")]
    public int XPBanked
    {
      get => GetProperty(XPBankedProperty);
      set => SetProperty(XPBankedProperty, value);
    }

    /// <summary>
    /// Spends XP from the banked pool to advance a skill.
    /// Updates XPTotal to track cumulative spending.
    /// </summary>
    public void SpendXP(int amount)
    {
        if (amount > XPBanked)
            throw new InvalidOperationException("Insufficient XP");
        XPBanked -= amount;
        XPTotal += amount;
    }

    /// <summary>
    /// Refunds XP to the banked pool when a skill is de-leveled.
    /// Updates XPTotal to reverse cumulative spending.
    /// </summary>
    public void RefundXP(int amount)
    {
        XPBanked += amount;
        XPTotal -= amount;
    }

    public static readonly PropertyInfo<int> DamageClassProperty = RegisterProperty<int>(nameof(DamageClass));
    [Display(Name = "Damage class")]
    public int DamageClass
    {
      get => GetProperty(DamageClassProperty);
      set => SetProperty(DamageClassProperty, value);
    }

    public static readonly PropertyInfo<WalletEditList> WalletProperty = RegisterProperty<WalletEditList>(nameof(Wallet));
    public WalletEditList Wallet
    {
      get => GetProperty(WalletProperty);
      private set => LoadProperty(WalletProperty, value);
    }

    /// <summary>
    /// Gets the total base value using the setting-appropriate currency provider.
    /// Returns null for settings without fixed exchange rates (e.g., sci-fi).
    /// </summary>
    public long? TotalBaseValue
    {
      get
      {
        var provider = CurrencyProviderFactory.GetProvider(Setting);
        var entries = CurrentWallet.Select(e => new WalletEntry { CurrencyCode = e.CurrencyCode, Amount = e.Amount });
        return provider.CalculateBaseValue(entries);
      }
    }

    /// <summary>
    /// Gets the raw/base attribute value without effect modifiers.
    /// </summary>
    /// <param name="attributeName">The attribute name (STR, DEX, END, INT, ITT, WIL, PHY).</param>
    /// <returns>The base attribute value.</returns>
    public int GetAttribute(string attributeName)
    {
      var result = AttributeList.Where(r => r.Name.Equals(attributeName, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
      if (result == null)
        return 0;
      else
        return result.Value;
    }

    /// <summary>
    /// Gets the effective attribute value including item bonuses and effect modifiers.
    /// Use this for game mechanics calculations (combat, skills, etc.).
    /// Per CONTEXT.md: layered calculation - base + items + effects.
    /// </summary>
    /// <param name="attributeName">The attribute name (STR, DEX, END, INT, ITT, WIL, PHY).</param>
    /// <returns>The effective attribute value after all modifiers.</returns>
    public int GetEffectiveAttribute(string attributeName)
    {
      var baseValue = GetAttribute(attributeName);

      // Layer 1: Item bonuses (per CONTEXT.md layered calculation)
      var itemBonus = _equippedItems != null
        ? _itemBonusCalculator.GetAttributeBonus(_equippedItems, attributeName)
        : 0;

      // Layer 2: Effect modifiers (applied after item bonuses)
      var effectModifier = Effects.GetAttributeModifier(attributeName, baseValue + itemBonus);

      return baseValue + itemBonus + effectModifier;
    }

    /// <summary>
    /// Gets detailed breakdown of attribute value including item bonuses.
    /// </summary>
    /// <param name="attributeName">The attribute name (STR, DEX, etc.).</param>
    /// <returns>Breakdown showing base value, item bonus, and effect bonus.</returns>
    public AttributeBonusBreakdown GetAttributeBreakdown(string attributeName)
    {
      var baseValue = GetAttribute(attributeName);
      var itemBonus = _equippedItems != null
        ? _itemBonusCalculator.GetAttributeBonus(_equippedItems, attributeName)
        : 0;
      var effectBonus = Effects.GetAttributeModifier(attributeName, baseValue + itemBonus);

      return new AttributeBonusBreakdown
      {
        AttributeName = attributeName,
        BaseValue = baseValue,
        ItemBonus = itemBonus,
        EffectBonus = effectBonus
      };
    }

    /// <summary>
    /// Gets detailed breakdown of item bonuses for an attribute.
    /// </summary>
    /// <param name="attributeName">The attribute name (STR, DEX, etc.).</param>
    /// <returns>List of (ItemName, Bonus) tuples for each contributing item.</returns>
    public List<(string ItemName, int Bonus)> GetAttributeItemBreakdown(string attributeName)
    {
      return _equippedItems != null
        ? _itemBonusCalculator.GetAttributeBonusBreakdown(_equippedItems, attributeName)
        : new List<(string, int)>();
    }

    /// <summary>
    /// Gets the item skill bonus for a specific skill.
    /// Used when calculating Ability Scores: AS = Attribute + SkillLevel + ItemSkillBonus - 5 + Modifiers
    /// </summary>
    /// <param name="skillName">The skill name to get bonus for.</param>
    /// <returns>Total skill bonus from equipped items.</returns>
    public int GetSkillItemBonus(string skillName)
    {
      return _equippedItems != null
        ? _itemBonusCalculator.GetSkillBonus(_equippedItems, skillName)
        : 0;
    }

    /// <summary>
    /// Gets detailed breakdown of skill bonuses from each equipped item.
    /// </summary>
    /// <param name="skillName">The skill name to get breakdown for.</param>
    /// <returns>List of (ItemName, Bonus) tuples for each contributing item.</returns>
    public List<(string ItemName, int Bonus)> GetSkillItemBreakdown(string skillName)
    {
      return _equippedItems != null
        ? _itemBonusCalculator.GetSkillBonusBreakdown(_equippedItems, skillName)
        : new List<(string, int)>();
    }

    /// <summary>The stored size of species <paramref name="speciesId"/>: Medium for a species not stored (or none).</summary>
    private static async Task<Combat.TargetSize> StoredSpeciesSizeAsync(ISpeciesDal speciesDal, string? speciesId)
    {
      if (string.IsNullOrWhiteSpace(speciesId))
        return Combat.TargetSize.Normal;
      try
      {
        return Reference.SpeciesSizes.Parse((await speciesDal.GetSpeciesAsync(speciesId)).Size);
      }
      catch (NotFoundException)
      {
        return Combat.TargetSize.Normal;
      }
    }

    /// <summary>
    /// Updates attribute modifiers when species changes.
    /// Maintains base values and recalculates final values with new species modifiers.
    /// </summary>
    /// <param name="newSpeciesInfo">The new species information with modifiers.</param>
    public void UpdateSpeciesModifiers(Reference.SpeciesInfo? newSpeciesInfo)
    {
      LoadSpeciesSize(newSpeciesInfo?.Size ?? Combat.TargetSize.Normal, newSpeciesInfo?.Id ?? Species);
      if (AttributeList == null) return;
      
      foreach (var attribute in AttributeList)
      {
        // Get new modifier for this attribute
        int newModifier = newSpeciesInfo?.GetModifier(attribute.Name) ?? 0;
        
        // Update the species modifier (this will trigger recalculation via business rule)
        attribute.UpdateSpeciesModifier(newModifier);
      }
      
      // Recalculate health pools with new attribute values
      BusinessRules.CheckRules(FatigueProperty);
      BusinessRules.CheckRules(VitalityProperty);
    }

    /// <summary>
    /// What the last <see cref="EndOfRound"/> did to FAT and VIT (not saved): the time system asks its items' triggers
    /// (<see cref="ItemPowers.Due"/>) after each round, then clears it (<see cref="ClearLastRoundHealth"/>).
    /// </summary>
    public ItemPowers.RoundHealth? LastRoundHealth { get; private set; }

    /// <summary>Forgets <see cref="LastRoundHealth"/> once its triggers are handled.</summary>
    public void ClearLastRoundHealth() => LastRoundHealth = null;

    /// <summary>
    /// Processes end-of-round effects. Advances game time by 3 seconds (1 round). Returns what
    /// the end-of-round consciousness check did (<see cref="Consciousness"/>).
    /// </summary>
    public RoundOutcome EndOfRound(IChildDataPortal<EffectRecord>? effectPortal = null, IDiceRoller? dice = null)
    {
      dice ??= new RandomDiceRoller();
      long roundStart = CurrentGameTimeSeconds;

      // Advance game time by 1 round (3 seconds)
      CurrentGameTimeSeconds += GameRules.SecondsPerRound;

      // The dead don't recover, tick effects or come to: only their clock moves
      if (IsDead)
        return RoundOutcome.Unchanged;

      // Process effects FIRST - this allows wounds/DoTs to add damage to pending pools
      Effects.EndOfRound(CurrentGameTimeSeconds);

      // Recovery due at a time mark this round crossed (VIT hourly, FAT at low VIT)
      AddTimeMarkRecovery(roundStart, CurrentGameTimeSeconds);

      // For its items' triggers (stage 3d): health before the pools apply, and whether damage is landing
      int fatigueBefore = Fatigue.Value, vitalityBefore = Vitality.Value;
      // (damage someone or something else did: not a power paid in FAT, a Drive or gathering, Fatigue.PendingSelfDamage)
      bool hurt = Fatigue.HurtPending || Vitality.HurtPending;

      // Then process fatigue/vitality - natural recovery is added and all pools are applied
      // This ensures natural FAT recovery offsets damage from effects in the same round
      Fatigue.EndOfRound();
      Vitality.EndOfRound(effectPortal, dice);
      Fatigue.SettleSelfDamage();
      Vitality.SettleSelfDamage();
      LastRoundHealth = new ItemPowers.RoundHealth(fatigueBefore, Fatigue.Value, vitalityBefore, Vitality.Value, hurt);

      // With the pools applied: pass out at low FAT/VIT, or come to
      // VIT at 0 once the round's damage is applied: the character dies
      if (CheckDeath())
        return new RoundOutcome(ConsciousnessResult.Unchanged, Died: true);

      var consciousness = Consciousness.EndOfRound(this, dice);

      // Finally recover AP
      ActionPoints.EndOfRound();
      return new RoundOutcome(consciousness, Died: false);
    }

    /// <summary>
    /// Recovery that comes at time marks (TIME_SYSTEM.md "Recovery Summary"), for each mark in
    /// (<paramref name="from"/>, <paramref name="to"/>]: 1 VIT every hour while VIT is above 0 and
    /// below its maximum; 1 FAT a minute at VIT 4, every 30 minutes at VIT 3, every hour at VIT 2
    /// (at VIT 5+ FAT recovers every round, <see cref="Fatigue.EndOfRound"/>). Marks count from game
    /// time 0. Into the pending pools, as all recovery.
    /// </summary>
    private void AddTimeMarkRecovery(long from, long to)
    {
      foreach (var (period, pool) in TimeMarkRecoveries())
      {
        long marks = to / period - from / period;
        if (marks > 0)
        {
          if (pool == RecoveryPool.Vitality)
            Vitality.PendingHealing += (int)marks;
          else
            Fatigue.PendingHealing += (int)marks;
        }
      }
    }

    private enum RecoveryPool { Fatigue, Vitality }

    /// <summary>The time-mark recoveries due now, as (period in seconds, pool).</summary>
    private System.Collections.Generic.IEnumerable<(long Period, RecoveryPool Pool)> TimeMarkRecoveries()
    {
      if (Fatigue.Value < Fatigue.BaseValue)
      {
        long? fatPeriod = Vitality.Value switch
        {
          4 => GameRules.SecondsPerMinute,
          3 => 30L * GameRules.SecondsPerMinute,
          2 => 60L * GameRules.SecondsPerMinute,
          _ => null // VIT 5+: every round; VIT 1 or less: none
        };
        if (fatPeriod is long fp)
          yield return (fp, RecoveryPool.Fatigue);
      }
      if (Vitality.Value > 0 && Vitality.Value < Vitality.BaseValue)
        yield return (60L * GameRules.SecondsPerMinute, RecoveryPool.Vitality);
    }

    /// <summary>
    /// Runs the rounds from now to game time <paramref name="targetSeconds"/> exactly as that many
    /// <see cref="EndOfRound"/>s would (design/TIME_SYSTEM.md "Time Skips Are Simulated Rounds"),
    /// jumping over runs of quiet rounds in one step. Stops early, after the round, when a
    /// concentration completes (<see cref="LastConcentrationResult"/>: the caller carries out its
    /// deferred action and calls again; with <paramref name="stopForConcentration"/> false it goes
    /// on, leaving only the last result) or the character dies. A part round left at the end moves
    /// the clock without processing.
    /// </summary>
    public TimeAdvance AdvanceTime(long targetSeconds, IChildDataPortal<EffectRecord>? effectPortal = null, IDiceRoller? dice = null,
      bool stopForConcentration = true)
    {
      dice ??= new RandomDiceRoller();
      var result = new TimeAdvance();
      while (!IsDead && CurrentGameTimeSeconds + GameRules.SecondsPerRound <= targetSeconds)
      {
        int remaining = (int)Math.Min(int.MaxValue, (targetSeconds - CurrentGameTimeSeconds) / GameRules.SecondsPerRound);
        // Jump all but the last quiet round; the last one is a real round, so everything a round
        // recomputes (AP recovery from FAT, ...) is as it would be
        int quiet = QuietRounds(remaining);
        if (quiet > 1)
        {
          SkipQuietRounds(quiet - 1);
          result.RoundsSkipped += quiet - 1;
        }

        var outcome = EndOfRound(effectPortal, dice);
        result.RoundsProcessed++;
        if (outcome.Died || outcome.Consciousness.Change != ConsciousnessChange.None)
          result.Events.Add(new TimeAdvanceEvent(CurrentGameTimeSeconds, outcome));
        if (outcome.Died)
          break;
        if (stopForConcentration && LastConcentrationResult != null)
        {
          result.StoppedForConcentration = true;
          return result;
        }
        // An item power set off this round (stage 3d): the caller switches it on, then calls again
        if (stopForConcentration && ItemPowers.Due(this, LastRoundHealth).Count > 0)
        {
          result.StoppedForTrigger = true;
          return result;
        }
      }

      // The dead's clock moves on; so does a part round
      if (CurrentGameTimeSeconds < targetSeconds)
        CurrentGameTimeSeconds = targetSeconds;
      return result;
    }

    /// <summary>
    /// How many of the next <paramref name="maxRounds"/> rounds are quiet: nothing would happen in
    /// them but the clock moving, FAT recovering at VIT 5+ and effects' own counters moving on. A
    /// round is not quiet with damage or healing pending, a Focus roll or come-to due (FAT or VIT
    /// under 4, or passed out other than by the GM), AP to recover or round state to reset, a
    /// recovery time mark in it, or an effect acting or expiring in it.
    /// </summary>
    private int QuietRounds(int maxRounds)
    {
      if (maxRounds <= 0 || IsDead)
        return 0;
      if (Fatigue.PendingDamage != 0 || Fatigue.PendingHealing != 0 ||
          Vitality.PendingDamage != 0 || Vitality.PendingHealing != 0)
        return 0;
      if (IsPassedOut ? !PassedOutByGm : (Fatigue.Value < 4 || Vitality.Value < 4))
        return 0;
      var ap = ActionPoints;
      if (ap.Spent != 0 || ap.Locked != 0 || ap.ActionsTakenThisRound != 0 || ap.Available < ap.Max)
        return 0;

      long now = CurrentGameTimeSeconds;
      int limit = maxRounds;

      // The round that reaches game time t is round ceil((t - now) / 3), at least 1
      int RoundReaching(long t)
      {
        long seconds = t - now;
        if (seconds <= GameRules.SecondsPerRound)
          return 1;
        return (int)Math.Min(int.MaxValue, (seconds + GameRules.SecondsPerRound - 1) / GameRules.SecondsPerRound);
      }

      foreach (var (period, _) in TimeMarkRecoveries())
      {
        long nextMark = (now / period + 1) * period;
        limit = Math.Min(limit, RoundReaching(nextMark) - 1);
      }

      foreach (var effect in Effects)
      {
        if (limit <= 0)
          return 0;
        if (!effect.IsActive)
          continue;
        if (effect.ExpiresAtEpochSeconds is long expires)
          limit = Math.Min(limit, RoundReaching(expires) - 1);
        if (effect.Behavior.RoundsUntilNextAction(effect, this) is int next)
          limit = Math.Min(limit, next - 1);
      }
      return Math.Max(0, limit);
    }

    /// <summary>
    /// <paramref name="rounds"/> quiet rounds (<see cref="QuietRounds"/>) in one step: what that many
    /// <see cref="EndOfRound"/>s would do in them.
    /// </summary>
    private void SkipQuietRounds(int rounds)
    {
      CurrentGameTimeSeconds += (long)rounds * GameRules.SecondsPerRound;
      // FAT recovers 1 a round at VIT 5+ (pending, then applied in the same round)
      if (Vitality.Value >= 5 && Fatigue.Value < Fatigue.BaseValue)
        Fatigue.Value = (int)Math.Min(Fatigue.BaseValue, (long)Fatigue.Value + rounds);
      foreach (var effect in Effects)
      {
        // A suppressed effect does nothing while suppressed (stage 11): its counters do not move, but its clock
        // runs on (the time above), so it still expires on time
        if (effect.IsActive && !effect.IsSuppressed)
          effect.Behavior.SkipQuietRounds(effect, this, rounds);
      }
    }

    /// <summary>
    /// Processes a time skip (minutes, hours, days, weeks) as the rounds it covers
    /// (<see cref="AdvanceTime"/>), all of them: a concentration that completes on the way leaves
    /// only the last <see cref="LastConcentrationResult"/> (TimeAdvancementService carries out each
    /// as it comes). Returns the last change: death, or the last pass-out or come-to.
    /// </summary>
    public RoundOutcome ProcessTimeSkip(GameMechanics.Time.TimeEventType skipUnit, int count, IChildDataPortal<EffectRecord>? effectPortal = null, IDiceRoller? dice = null)
    {
      long target = CurrentGameTimeSeconds + SkipSeconds(skipUnit, count);
      var advance = AdvanceTime(target, effectPortal, dice, stopForConcentration: false);
      return advance.Events.Count > 0 ? advance.Events[^1].Outcome : RoundOutcome.Unchanged;
    }

    /// <summary>The length of a time skip in game seconds.</summary>
    public static long SkipSeconds(GameMechanics.Time.TimeEventType skipUnit, int count) =>
      new GameMechanics.Time.TimeSkip(skipUnit, count).Seconds;

    protected override void AddBusinessRules()
    {
      base.AddBusinessRules();
      BusinessRules.AddRule(new FatigueBase());
      BusinessRules.AddRule(new VitalityBase());
      BusinessRules.AddRule(new ActionPointsMax());
      BusinessRules.AddRule(new ActionPointsRecovery());
      BusinessRules.AddRule(new AttributeSumValidation());
    }

    [Create]
    [RunLocal]
    private void Create([Inject] ApplicationContext applicationContext,
      [Inject] IChildDataPortal<AttributeEditList> attributePortal,
      [Inject] IChildDataPortal<SkillEditList> skillPortal,
      [Inject] IChildDataPortal<EffectList> effectPortal,
      [Inject] IChildDataPortal<ActionPoints> actionPointsPortal,
      [Inject] IChildDataPortal<Fatigue> fatPortal,
      [Inject] IChildDataPortal<Vitality> vitPortal,
      [Inject] IChildDataPortal<WalletEditList> walletPortal)
    {
      var ci = (System.Security.Claims.ClaimsIdentity?)applicationContext.User.Identity ??
        throw new InvalidOperationException("User not authenticated");
      var playerId = int.Parse(ci.Claims.Where(r => r.Type == ClaimTypes.NameIdentifier).First().Value);
      CreateInternal(playerId, null, attributePortal, skillPortal, effectPortal, actionPointsPortal, fatPortal, vitPortal, walletPortal);
    }

    [Create]
    [RunLocal]
    private void Create(int playerId,
      [Inject] IChildDataPortal<AttributeEditList> attributePortal,
      [Inject] IChildDataPortal<SkillEditList> skillPortal,
      [Inject] IChildDataPortal<EffectList> effectPortal,
      [Inject] IChildDataPortal<ActionPoints> actionPointsPortal,
      [Inject] IChildDataPortal<Fatigue> fatPortal,
      [Inject] IChildDataPortal<Vitality> vitPortal,
      [Inject] IChildDataPortal<WalletEditList> walletPortal)
    {
      CreateInternal(playerId, null, attributePortal, skillPortal, effectPortal, actionPointsPortal, fatPortal, vitPortal, walletPortal);
    }

    /// <summary>
    /// Creates a new character with species-specific attribute modifiers.
    /// </summary>
    /// <param name="playerId">The player ID.</param>
    /// <param name="species">The species information with attribute modifiers.</param>
    [Create]
    [RunLocal]
    private void Create(int playerId, Reference.SpeciesInfo species,
      [Inject] IChildDataPortal<AttributeEditList> attributePortal,
      [Inject] IChildDataPortal<SkillEditList> skillPortal,
      [Inject] IChildDataPortal<EffectList> effectPortal,
      [Inject] IChildDataPortal<ActionPoints> actionPointsPortal,
      [Inject] IChildDataPortal<Fatigue> fatPortal,
      [Inject] IChildDataPortal<Vitality> vitPortal,
      [Inject] IChildDataPortal<WalletEditList> walletPortal)
    {
      CreateInternal(playerId, species, attributePortal, skillPortal, effectPortal, actionPointsPortal, fatPortal, vitPortal, walletPortal);
    }

    private void CreateInternal(int playerId, Reference.SpeciesInfo? species,
      IChildDataPortal<AttributeEditList> attributePortal,
      IChildDataPortal<SkillEditList> skillPortal,
      IChildDataPortal<EffectList> effectPortal,
      IChildDataPortal<ActionPoints> actionPointsPortal,
      IChildDataPortal<Fatigue> fatPortal,
      IChildDataPortal<Vitality> vitPortal,
      IChildDataPortal<WalletEditList> walletPortal)
    {
      _walletPortal = walletPortal;
      using (BypassPropertyChecks)
      {
        DamageClass = 1;
        PlayerId = playerId;
        Species = species?.Id ?? "Human";
        // Without the species object its size is read on the first save (SyncSpeciesSizeAsync)
        LoadSpeciesSize(species?.Size ?? Combat.TargetSize.Normal, species?.Id);
        Setting = GameSettings.Default;

        // Apply species modifiers to attributes during creation
        if (species != null)
          AttributeList = attributePortal.CreateChild(species);
        else
          AttributeList = attributePortal.CreateChild();

        Skills = skillPortal.CreateChild();
        Effects = effectPortal.CreateChild();
        Fatigue = fatPortal.CreateChild(this);
        Vitality = vitPortal.CreateChild(this);
        ActionPoints = actionPointsPortal.CreateChild(this);
        Wallet = walletPortal.CreateChild(Setting);
        VisibleToPlayers = true;
      }
      BusinessRules.CheckRules();

      // Capture the baseline skill levels for this new character
      CaptureOriginalSkillLevels();
    }

    private static readonly string[] mapIgnore =
      [
        nameof(AttributeList),
        nameof(ActionPoints),
        nameof(Skills),
        nameof(Fatigue),
        nameof(Vitality),
        nameof(Effects),
        nameof(Wallet),
        nameof(CanAct),
        nameof(CannotActReason),
        nameof(IsDead),
        nameof(Events),
        nameof(EventsJson),
        nameof(PendingLinkedEffectRemovals),
        nameof(PendingLinkedEffectRemovalsJson),
        nameof(Pools),
        nameof(PoolsJson),
        nameof(SourceOutagesJson),
        nameof(TableSourcesJson),
        nameof(TableClockOffset),
        nameof(SourceNamesJson),
        nameof(Threa.Dal.Dto.Character.SourceOutages),
        nameof(IsBeingSaved),
        nameof(LastConcentrationResult),
        nameof(LastRoundHealth),
        nameof(OriginalSkillLevels),
        nameof(TableIds),
        nameof(SpeciesSize),
        nameof(SkillDefinitions),
        nameof(Version),
        nameof(TotalBaseValue),
        nameof(CurrentWallet),
        nameof(Threa.Dal.Dto.Character.ActionPointAvailable),
      nameof(Threa.Dal.Dto.Character.ActionPointLocked),
      nameof(Threa.Dal.Dto.Character.ActionPointSpent),
      nameof(Threa.Dal.Dto.Character.ActionsTakenThisRound),
        nameof(Threa.Dal.Dto.Character.ActionPointMax),
        nameof(Threa.Dal.Dto.Character.ActionPointRecovery),
        nameof(Threa.Dal.Dto.Character.FatValue),
        nameof(Threa.Dal.Dto.Character.FatBaseValue),
        nameof(Threa.Dal.Dto.Character.FatPendingDamage),
        nameof(Threa.Dal.Dto.Character.FatPendingSelfDamage),
        nameof(Threa.Dal.Dto.Character.VitPendingSelfDamage),
        nameof(Threa.Dal.Dto.Character.FatPendingHealing),
        nameof(Threa.Dal.Dto.Character.VitValue),
        nameof(Threa.Dal.Dto.Character.VitBaseValue),
        nameof(Threa.Dal.Dto.Character.VitPendingDamage),
        nameof(Threa.Dal.Dto.Character.VitPendingHealing),
        nameof(Threa.Dal.Dto.Character.Items),
        nameof(Threa.Dal.Dto.Character.Effects),
        nameof(Threa.Dal.Dto.Character.Wallet),
        "CopperCoins",
        "SilverCoins",
        "GoldCoins",
        "PlatinumCoins",
        "TotalCopperValue",
      ];

    [Fetch]
    private async Task FetchAsync(int id, [Inject] ICharacterDal dal,
      [Inject] IChildDataPortal<AttributeEditList> attributePortal,
      [Inject] IChildDataPortal<SkillEditList> skillPortal,
      [Inject] IChildDataPortal<Fatigue> fatPortal,
      [Inject] IChildDataPortal<Vitality> vitPortal,
      [Inject] IChildDataPortal<ActionPoints> actionPointsPortal,
      [Inject] IChildDataPortal<EffectList> effectPortal,
      [Inject] IChildDataPortal<WalletEditList> walletPortal,
      [Inject] IDataPortal<Reference.SpeciesList> speciesPortal,
      [Inject] Threa.Dal.ISkillDal skillDal,
      [Inject] ITableDal tableDal,
      [Inject] Threa.Dal.IPowerSourceDal sourceDal,
      [Inject] ICharacterItemDal itemDal,
      [Inject] IMagicSchoolDal schoolDal,
      [Inject(AllowNull = true)] ILogger<CharacterEdit>? logger)
    {
      _walletPortal = walletPortal;
      var existing = await dal.GetCharacterAsync(id);
      var tables = await tableDal.GetTablesForCharacterAsync(id);
      LoadProperty(TableIdsProperty, string.Join(',', tables.Select(t => t.Id)));
      // Outside sources as they stand at its table (design/POWERS.md stage 2d) and its own cut-offs
      LoadSources(existing, tables.FirstOrDefault());
      // The library's source names with them (the third review's finding 6): what suppression says the source by
      var names = new Dictionary<string, string>(StringComparer.Ordinal);
      foreach (var source in await sourceDal.GetAllSourcesAsync())
          names[source.Id] = source.Name;
      LoadProperty(SourceNamesJsonProperty, JsonSerializer.Serialize(names));
      using (BypassPropertyChecks)
      {
        Csla.Data.DataMapper.Map(existing, this, mapIgnore);
        Version = existing.Version;
        EventsJson = JsonSerializer.Serialize(existing.Events ?? []);
        PendingLinkedEffectRemovalsJson = JsonSerializer.Serialize(existing.PendingLinkedEffectRemovals ?? []);
        Fatigue = fatPortal.FetchChild(existing);
        Vitality = vitPortal.FetchChild(existing);
        ActionPoints = actionPointsPortal.FetchChild(existing);
        Effects = effectPortal.FetchChild(existing.Effects);

        // Load species info to pass modifiers to AttributeList
        var speciesList = await speciesPortal.FetchAsync();
        var speciesInfo = speciesList.FirstOrDefault(s => s.Id == existing.Species);
        AttributeList = attributePortal.FetchChild(existing.AttributeList, speciesInfo);
        LoadSpeciesSize(speciesInfo?.Size ?? Combat.TargetSize.Normal, existing.Species);

        Skills = skillPortal.FetchChild(existing.Skills);

        // Sync concentration and mechanic properties from current skill definitions.
        // This ensures characters created before these properties existed get correct values
        // and that changes to skill definitions are always reflected for all characters.
        var skillDefs = await skillDal.GetAllSkillsAsync();
        var skillDefMap = skillDefs.ToDictionary(s => s.Id);
        foreach (var skill in Skills)
        {
          // By id, else by name (a skill stored under an id its definition no longer has)
          if (skillDefMap.TryGetValue(skill.Id, out var def)
              || (def = skillDefs.FirstOrDefault(s => string.Equals(s.Name, skill.Name, StringComparison.OrdinalIgnoreCase))) != null)
            skill.SyncConcentrationFromDefinition(def);
        }
        _skillDefinitions = skillDefs;

        // Its pools (design/POWERS.md stage 2): one per school whose mana skill it has, their max the skill's level
        LoadProperty(PoolsJsonProperty, JsonSerializer.Serialize(existing.Pools ?? []));
        SyncPools(await schoolDal.GetAllSchoolsAsync(), loading: true);

        // The character comes with its equipment, so every ability score (on a page or in a
        // server-side service) includes the items' and loaded skill chips' bonuses. Items that
        // can't be read don't stop the character loading (round processing, the GM's tools): it
        // loads without them, as it did before the fetch read items
        try
        {
          var items = await itemDal.GetCharacterItemsAsync(id);
          SetEquippedItems(Items.ItemSockets.InUse(items));
          SetChipItems(items);
        }
        catch (OperationFailedException ex)
        {
          logger?.LogWarning(ex, "Character {CharacterId} loaded without its items: they couldn't be read", id);
        }

        // Load wallet with legacy migration (setting-aware)
#pragma warning disable CS0612 // Obsolete member usage for migration
        // Coins still in the legacy (fantasy) fields migrate whatever the setting is now: a
        // character whose table was switched to sci-fi before it was ever saved keeps them
        bool hasLegacyCoins = existing.CopperCoins != 0 || existing.SilverCoins != 0
          || existing.GoldCoins != 0 || existing.PlatinumCoins != 0;
        if (existing.Wallet.Count > 0)
          Wallet = walletPortal.FetchChild(existing.Wallet);
        else if (existing.Setting == GameSettings.Fantasy || hasLegacyCoins)
          Wallet = walletPortal.FetchChild(
            FantasyCurrencyProvider.FromLegacyCoins(
              existing.CopperCoins, existing.SilverCoins,
              existing.GoldCoins, existing.PlatinumCoins));
        else
          Wallet = walletPortal.CreateChild(existing.Setting);
#pragma warning restore CS0612
        // The current setting's currencies are always there (at zero if new): a character whose
        // table was switched keeps its old money too (CurrentWallet shows the current setting's)
        Wallet.AddMissing(existing.Setting, ApplicationContext.GetRequiredService<IChildDataPortal<WalletEntryEdit>>());
      }
      BusinessRules.CheckRules();

      // Capture the baseline skill levels when loading an existing character
      CaptureOriginalSkillLevels();
    }

    [Insert]
    private async Task InsertAsync([Inject] ICharacterDal dal,
      [Inject] IChildDataPortal<AttributeEditList> attributePortal,
      [Inject] IChildDataPortal<SkillEditList> skillPortal,
      [Inject] IChildDataPortal<Fatigue> fatPortal,
      [Inject] IChildDataPortal<Vitality> vitPortal,
      [Inject] IChildDataPortal<ActionPoints> actionPointsPortal,
      [Inject] IChildDataPortal<EffectList> effectPortal,
      [Inject] IChildDataPortal<WalletEditList> walletPortal,
      [Inject] ISpeciesDal speciesDal,
      [Inject] IUnitOfWork unitOfWork,
      [Inject] IMagicSchoolDal schoolDal,
      [Inject(AllowNull = true)] GameMechanics.Map.IPortraitDownloads? portraits)
    {
      await SyncSpeciesSizeAsync(speciesDal);
      SyncPools(await schoolDal.GetAllSchoolsAsync());
      var toSave = dal.GetBlank();
      using (BypassPropertyChecks)
      {
        Csla.Data.DataMapper.Map(this, toSave, mapIgnore);
        toSave.Events = JsonSerializer.Deserialize<List<CharacterEvent>>(EventsJson) ?? [];
        toSave.PendingLinkedEffectRemovals = JsonSerializer.Deserialize<List<LinkedEffectRemoval>>(PendingLinkedEffectRemovalsJson) ?? [];
        fatPortal.UpdateChild(Fatigue, toSave);
        vitPortal.UpdateChild(Vitality, toSave);
        actionPointsPortal.UpdateChild(ActionPoints, toSave);
        effectPortal.UpdateChild(Effects, toSave.Effects);
        attributePortal.UpdateChild(AttributeList, toSave.AttributeList);
        skillPortal.UpdateChild(Skills, toSave.Skills);
        walletPortal.UpdateChild(Wallet, toSave.Wallet);
        toSave.Pools = StoredPools();
        toSave.SourceOutages = StoredSourceOutages();
      }
      var result = await dal.SaveCharacterAsync(toSave);
      Id = result.Id;
      Version = result.Version;
      RequestPortrait(null, unitOfWork, portraits);
    }

    // Stage 23 (design/BATTLE_MAP.md "Built (stage 23)"): a portrait set to another site's image is
    // downloaded once and stored for the map, in the background, once the save is in; one changed from
    // another site's is asked for too, so the copy of the old one is removed
    private void RequestPortrait(string? before, IUnitOfWork unitOfWork, GameMechanics.Map.IPortraitDownloads? portraits)
    {
      var url = ImageUrl;
      if (portraits == null || url == before
          || !GameMechanics.Map.PortraitUrls.IsOutside(url) && !GameMechanics.Map.PortraitUrls.IsOutside(before))
        return;
      var id = Id;
      unitOfWork.AfterCommit(() => portraits.Request(id, url, portraitChanged: true));
    }

    [Update]
    private async Task UpdateAsync([Inject] ICharacterDal dal,
      [Inject] IChildDataPortal<AttributeEditList> attributePortal,
      [Inject] IChildDataPortal<SkillEditList> skillPortal,
      [Inject] IChildDataPortal<Fatigue> fatPortal,
      [Inject] IChildDataPortal<Vitality> vitPortal,
      [Inject] IChildDataPortal<ActionPoints> actionPointsPortal,
      [Inject] IChildDataPortal<EffectList> effectPortal,
      [Inject] IChildDataPortal<WalletEditList> walletPortal,
      [Inject(AllowNull = true)] ItemManagementService? items,
      [Inject] IUnitOfWork unitOfWork,
      [Inject(AllowNull = true)] GameMechanics.Messaging.IMapUpdateService? mapUpdates,
      [Inject] ISpeciesDal speciesDal,
      [Inject] IMagicSchoolDal schoolDal,
      [Inject(AllowNull = true)] GameMechanics.Map.IPortraitDownloads? portraits)
    {
      await SyncSpeciesSizeAsync(speciesDal);
      // A mana skill learned since the load gets its pool
      SyncPools(await schoolDal.GetAllSchoolsAsync());
      // The save, and the light items' fuel it writes back, together
      await unitOfWork.RunAsync(() => UpdateCoreAsync(dal, attributePortal, skillPortal, fatPortal, vitPortal,
        actionPointsPortal, effectPortal, walletPortal, items, unitOfWork, mapUpdates, portraits));
    }

    private async Task UpdateCoreAsync(ICharacterDal dal,
      IChildDataPortal<AttributeEditList> attributePortal,
      IChildDataPortal<SkillEditList> skillPortal,
      IChildDataPortal<Fatigue> fatPortal,
      IChildDataPortal<Vitality> vitPortal,
      IChildDataPortal<ActionPoints> actionPointsPortal,
      IChildDataPortal<EffectList> effectPortal,
      IChildDataPortal<WalletEditList> walletPortal,
      ItemManagementService? items,
      IUnitOfWork unitOfWork,
      GameMechanics.Messaging.IMapUpdateService? mapUpdates,
      GameMechanics.Map.IPortraitDownloads? portraits)
    {
      using (BypassPropertyChecks)
      {
        var existing = await dal.GetCharacterAsync(Id);
        var portraitBefore = existing.ImageUrl;
        // Stage 14 (design/BATTLE_MAP.md "Carried lights"): the lights and the fuel-burning effects as
        // stored, before this save changes them (copies: the effects' update reuses the stored objects).
        // The suppression the stored rows carry (design/POWERS.md "Built (stage 11)"; review finding 3): the
        // character's own cut-offs as stored and the table's states as loaded, so the comparison below is like
        // for like with the read it is compared against - a light or a sight setting suppressed before the save
        // is not a change this save makes
        Func<string, bool> storedCutOff = sourceId => GameMechanics.Powers.PowerSources.CutOffAt(
            TableSource(sourceId)?.Outages, existing.SourceOutages.GetValueOrDefault(sourceId),
            existing.CurrentGameTimeSeconds) != null;
        var lightsBefore = GameMechanics.Effects.EffectLights.On(existing.Effects, existing.CurrentGameTimeSeconds, storedCutOff);
        // Stage 15: and what its effects do to sight (darkness, invisibility, senses) and whether it's cold
        var visionBefore = GameMechanics.Effects.EffectVision.On(existing.Effects, existing.CurrentGameTimeSeconds, storedCutOff);
        var coldBefore = existing.IsCold;
        // The fuel lights removed since the load (gone from the list once the effects are saved): their
        // items' fuel is written back first, so a burnt-out torch's other effects leave with it
        var ended = ItemFuel.Ended(Effects.Removed);
        if (ended.Count > 0)
          await (items ?? throw new InvalidOperationException(
            "Writing back a light item's fuel needs ItemManagementService (AddGameMechanics).")).WriteBackFuelAsync(this, ended);
        // Stage 3d (design/POWERS.md): item powers that drained a pool while on and are off now write back what's left
        var drained = ItemPowers.Ended(Effects.Removed, CurrentGameTimeSeconds);
        if (drained.Count > 0)
          await (items ?? throw new InvalidOperationException(
            "Writing back an item's drained pool needs ItemManagementService (AddGameMechanics).")).WriteBackDrainsAsync(this, drained);
        // The save checks the version this object was loaded from, not the fresh copy's: if the
        // stored character changed since (a GM's XP award, a command, another page's save), the
        // DAL refuses it with a ConcurrencyException instead of overwriting that change
        existing.Version = Version;

        Csla.Data.DataMapper.Map(this, existing, mapIgnore);
        existing.Events = JsonSerializer.Deserialize<List<CharacterEvent>>(EventsJson) ?? [];
        existing.PendingLinkedEffectRemovals = JsonSerializer.Deserialize<List<LinkedEffectRemoval>>(PendingLinkedEffectRemovalsJson) ?? [];

        fatPortal.UpdateChild(Fatigue, existing);
        vitPortal.UpdateChild(Vitality, existing);
        actionPointsPortal.UpdateChild(ActionPoints, existing);
        effectPortal.UpdateChild(Effects, existing.Effects);
        attributePortal.UpdateChild(AttributeList, existing.AttributeList);
        skillPortal.UpdateChild(Skills, existing.Skills);
        // A stored wallet that is still empty means this character's coins live in the
        // legacy coin fields and Wallet was migrated from them at fetch time. Those
        // migrated entries look unchanged, so UpdateChild writes only the edited ones;
        // once the stored wallet is non-empty the legacy fields are never read again,
        // so every migrated denomination must be written now or it is lost.
        bool storedWalletEmpty = existing.Wallet.Count == 0;
        walletPortal.UpdateChild(Wallet, existing.Wallet);
        existing.Pools = StoredPools();
        existing.SourceOutages = StoredSourceOutages();
        if (storedWalletEmpty)
        {
          foreach (var entry in Wallet)
          {
            if (!existing.Wallet.Any(e => e.CurrencyCode == entry.CurrencyCode))
              existing.Wallet.Add(new WalletEntry { CurrencyCode = entry.CurrencyCode, Amount = entry.Amount });
          }
        }
        await dal.SaveCharacterAsync(existing);
        Version = existing.Version;
        RequestPortrait(portraitBefore, unitOfWork, portraits);

        // The character's lights changed (a torch lit or put out, a glow ended), or what its effects do
        // to sight (stage 15: darkness, invisibility, senses; its cold flag): its tables' maps relight,
        // once the save is in
        if (mapUpdates != null && (!SameLights(lightsBefore, GameMechanics.Effects.EffectLights.On(this))
            || !SameJson(visionBefore, GameMechanics.Effects.EffectVision.On(this)) || coldBefore != IsCold))
        {
          foreach (var tableId in TableIds)
            unitOfWork.AfterCommit(() => mapUpdates.Publish(new GameMechanics.Messaging.MapUpdateMessage
            {
              TableId = tableId,
              Kind = GameMechanics.Messaging.MapUpdateKind.VisionChanged
            }));
        }
      }
    }

    private static bool SameLights(IReadOnlyList<EffectLightDto> a, IReadOnlyList<EffectLightDto> b) => SameJson(a, b);

    private static bool SameJson<T>(T a, T b) => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);

    [Delete]
    private async Task DeleteAsync(int id, [Inject] ICharacterDal dal, [Inject] ITableDal tableDal,
      [Inject] IMapImageDal images,
      [Inject(AllowNull = true)] GameMechanics.Messaging.IMapUpdateService? mapUpdates)
    {
      // The tables it's at: its tokens on their maps go with it
      List<GameTable> tables = mapUpdates == null ? [] : await tableDal.GetTablesForCharacterAsync(id);
      // Stage 23: its stored portrait's copy goes too, once nothing else uses it (review of #328)
      var portrait = await images.GetPortraitAsync(id);
      await dal.DeleteCharacterAsync(id);
      if (portrait?.ImageId is { } copy)
        await GameMechanics.Map.PortraitCopies.DeleteIfUnusedAsync(images, copy);
      foreach (var table in tables)
        GameMechanics.Messaging.MapUpdateServiceExtensions.CharactersChanged(mapUpdates, table.Id);
    }

    private class FatigueBase : PropertyRule
    {
        public FatigueBase() : base(AttributeListProperty)
        {
            InputProperties.Add(AttributeListProperty);
            AffectedProperties.Add(FatigueProperty);
        }

#pragma warning disable CSLA0017 // Find Business Rules That Do Not Use Add() Methods on the Context
      protected override void Execute(IRuleContext context)
#pragma warning restore CSLA0017 // Find Business Rules That Do Not Use Add() Methods on the Context
      {
            var target = (CharacterEdit)context.Target;
            target.Fatigue.CalculateBase(target);
        }
    }

    private class VitalityBase : PropertyRule
    {
      public VitalityBase() : base(AttributeListProperty)
      {
        InputProperties.Add(AttributeListProperty);
        AffectedProperties.Add(VitalityProperty);
      }

#pragma warning disable CSLA0017 // Find Business Rules That Do Not Use Add() Methods on the Context
      protected override void Execute(IRuleContext context)
#pragma warning restore CSLA0017 // Find Business Rules That Do Not Use Add() Methods on the Context
      {
        var target = (CharacterEdit)context.Target;
        target.Vitality.CalculateBase(target);
      }
    }

    private class ActionPointsMax : PropertyRule
    {
      public ActionPointsMax() : base(SkillsProperty)
      {
        InputProperties.Add(SkillsProperty);
        AffectedProperties.Add(ActionPointsProperty);
      }

#pragma warning disable CSLA0017 // Find Business Rules That Do Not Use Add() Methods on the Context
      protected override void Execute(IRuleContext context)
#pragma warning restore CSLA0017 // Find Business Rules That Do Not Use Add() Methods on the Context
      {
        var target = (CharacterEdit)context.Target;
        target.ActionPoints.RecalculateMax(target);
      }
    }

    private class ActionPointsRecovery : PropertyRule
    {
      public ActionPointsRecovery() : base(FatigueProperty)
      {
        InputProperties.Add(FatigueProperty);
        AffectedProperties.Add(ActionPointsProperty);
      }

#pragma warning disable CSLA0017 // Find Business Rules That Do Not Use Add() Methods on the Context
      protected override void Execute(IRuleContext context)
#pragma warning restore CSLA0017 // Find Business Rules That Do Not Use Add() Methods on the Context
      {
        var target = (CharacterEdit)context.Target;
        target.ActionPoints.RecalculateRecovery(target);
      }
    }

    private class AttributeSumValidation : BusinessRule
    {
      public AttributeSumValidation() : base(AttributeListProperty)
      {
        InputProperties.Add(AttributeListProperty);
      }

      protected override void Execute(IRuleContext context)
      {
        var target = (CharacterEdit)context.Target;

        // Only validate if character is not playable yet
        if (!target.IsPlayable)
        {
          var attributeList = target.AttributeList;
          if (attributeList.CurrentSum != attributeList.InitialSum)
          {
            context.AddErrorResult("The sum of attribute values must equal " + attributeList.InitialSum);
          }
        }
      }
    }
  }

  /// <summary>
  /// Result of a concentration check when defending passively while concentrating.
  /// </summary>
  public class ConcentrationCheckResult
  {
    /// <summary>
    /// True if concentration was maintained, false if broken.
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// The Ability Score used (Focus AS with damage penalty applied).
    /// </summary>
    public int AS { get; set; }

    /// <summary>
    /// The 4dF+ roll result.
    /// </summary>
    public int Roll { get; set; }

    /// <summary>
    /// The total result (AS + Roll).
    /// </summary>
    public int Result { get; set; }

    /// <summary>
    /// The Target Value (attacker's AV).
    /// </summary>
    public int TV { get; set; }

    /// <summary>
    /// The damage penalty applied (-1 per 2 damage).
    /// </summary>
    public int DamagePenalty { get; set; }

    /// <summary>
    /// Reason for failure (if Success is false).
    /// </summary>
    public string? Reason { get; set; }
  }
}
