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
  public class CharacterEdit : BusinessBase<CharacterEdit>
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
    /// Sets chip-granted skills from skill chips loaded in equipped Skillwire implants, from ALL
    /// the character's items (equipped + unequipped). A fetched character comes with them.
    /// </summary>
    public void SetChipItems(IEnumerable<CharacterItem> allItems)
    {
      var itemList = allItems.Where(i => i.Template != null).ToList();

      // Find equipped implant containers with chip slots
      var equippedSkillwires = itemList
        .Where(i => i.IsEquipped && i.Template!.MaxChipSlots.HasValue)
        .ToList();

      _chipGrantedSkills = [];

      foreach (var skillwire in equippedSkillwires)
      {
        // Find chips loaded in this skillwire
        var chips = itemList
          .Where(i => i.ContainerItemId == skillwire.Id
                   && i.Template!.ItemType == ItemType.SkillChip)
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

    /// <summary>Returns all chip-granted skills from loaded chips in equipped Skillwires.</summary>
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

    /// <summary>
    /// Whether the character can take actions at all (GAME_RULES_SPECIFICATION.md, low FAT and
    /// VIT): not passed out, FAT above 0 and VIT above 1. Passive defense and resting don't need it.
    /// </summary>
    public bool CanAct => CannotActReason is null;

    /// <summary>
    /// Why the character can't take actions (for messages), or null if they can.
    /// </summary>
    public string? CannotActReason =>
      IsDead ? $"{Name} is dead" :
      IsPassedOut ? $"{Name} is passed out" :
      Fatigue.Value <= 0 ? $"{Name} has no FAT left" :
      Vitality.Value <= 1 ? $"{Name} is too badly hurt to act (VIT {Vitality.Value})" :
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
      private set => LoadProperty(DifficultyRatingProperty, value);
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

    /// <summary>
    /// Updates attribute modifiers when species changes.
    /// Maintains base values and recalculates final values with new species modifiers.
    /// </summary>
    /// <param name="newSpeciesInfo">The new species information with modifiers.</param>
    public void UpdateSpeciesModifiers(Reference.SpeciesInfo? newSpeciesInfo)
    {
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
    /// Processes end-of-round effects. Advances game time by 3 seconds (1 round). Returns what
    /// the end-of-round consciousness check did (<see cref="Consciousness"/>).
    /// </summary>
    public RoundOutcome EndOfRound(IChildDataPortal<EffectRecord>? effectPortal = null, IDiceRoller? dice = null)
    {
      // Advance game time by 1 round (3 seconds)
      CurrentGameTimeSeconds += GameRules.SecondsPerRound;

      // The dead don't recover, tick effects or come to: only their clock moves
      if (IsDead)
        return RoundOutcome.Unchanged;

      // Process effects FIRST - this allows wounds/DoTs to add damage to pending pools
      Effects.EndOfRound(CurrentGameTimeSeconds);
      
      // Then process fatigue/vitality - natural recovery is added and all pools are applied
      // This ensures natural FAT recovery offsets damage from effects in the same round
      Fatigue.EndOfRound();
      Vitality.EndOfRound(effectPortal);

      // With the pools applied: pass out at low FAT/VIT, or come to
      // VIT at 0 once the round's damage is applied: the character dies
      if (CheckDeath())
        return new RoundOutcome(ConsciousnessResult.Unchanged, Died: true);

      var consciousness = Consciousness.EndOfRound(this, dice ?? new RandomDiceRoller());

      // Finally recover AP
      ActionPoints.EndOfRound();
      return new RoundOutcome(consciousness, Died: false);
    }

    /// <summary>
    /// Processes a time skip (calendar time advancement like minutes, hours, days, weeks).
    /// Applies hourly VIT recovery, VIT-level-dependent FAT recovery, effect expiration, and pending pool flow.
    /// Uses epoch-based time tracking for O(1) effect expiration performance.
    /// </summary>
    public RoundOutcome ProcessTimeSkip(GameMechanics.Time.TimeEventType skipUnit, int count, IChildDataPortal<EffectRecord>? effectPortal = null, IDiceRoller? dice = null)
    {
      // Calculate total seconds passed
      long totalSecondsPassed = skipUnit switch
      {
        GameMechanics.Time.TimeEventType.EndOfMinute => count * 60L,           // 1 min = 60 seconds
        GameMechanics.Time.TimeEventType.EndOfTurn => count * (long)GameRules.SecondsPerTurn, // 10 min
        GameMechanics.Time.TimeEventType.EndOfHour => count * 3600L,           // 1 hour = 3600 seconds
        GameMechanics.Time.TimeEventType.EndOfDay => count * 86400L,           // 1 day = 86400 seconds
        GameMechanics.Time.TimeEventType.EndOfWeek => count * 604800L,         // 1 week = 604800 seconds
        _ => 0
      };

      // Advance game time by the full time skip
      CurrentGameTimeSeconds += totalSecondsPassed;

      // The dead don't recover or tick effects: only their clock moves
      if (IsDead)
        return RoundOutcome.Unchanged;

      // Calculate total hours passed
      double hoursPassedDecimal = totalSecondsPassed / 3600.0;
      int hoursPassed = (int)Math.Floor(hoursPassedDecimal);

      // VIT Recovery: 1 VIT per hour when alive (VIT > 0)
      // Per GAME_RULES_SPECIFICATION.md line 162
      if (Vitality.Value > 0 && hoursPassed > 0)
      {
        Vitality.PendingHealing += hoursPassed;
      }

      // FAT Recovery: Rate depends on current VIT level
      // Per design/GAME_RULES_SPECIFICATION.md and Fatigue.cs comments:
      // VIT >= 5: 1 per round (handled in combat via EndOfRound)
      // VIT = 4: 1 per minute
      // VIT = 3: 1 per 30 minutes
      // VIT = 2: 1 per hour
      // VIT <= 1: No recovery
      if (Fatigue.Value < Fatigue.BaseValue)
      {
        int fatRecovery = Vitality.Value switch
        {
          4 => (int)Math.Floor(count * GetMinutesForTimeSkip(skipUnit)),        // 1 per minute
          3 => (int)Math.Floor(count * GetMinutesForTimeSkip(skipUnit) / 30.0),  // 1 per 30 minutes
          2 => hoursPassed,                                                       // 1 per hour
          _ => 0  // VIT <= 1 or VIT >= 5 (VIT >= 5 handles in combat only)
        };

        if (fatRecovery > 0)
        {
          Fatigue.PendingHealing += fatRecovery;
        }
      }

      // Process effect expiration using epoch time (O(1) per effect - no loops!)
      // With 236 wounds and 1 week skip, this is now instant instead of 23M+ operations
      Effects.ProcessTimeSkip(CurrentGameTimeSeconds);

      // Process pending pools and AP recovery multiple times to simulate gradual healing
      // Cap at 100 iterations to avoid performance issues
      int totalRoundsPassed = (int)(totalSecondsPassed / GameRules.SecondsPerRound);
      int iterations = Math.Min(totalRoundsPassed, 100);
      for (int i = 0; i < iterations; i++)
      {
        // Tick effects first to apply wound damage and other periodic effects
        Effects.EndOfRound(CurrentGameTimeSeconds);
        Fatigue.EndOfRound();
        Vitality.EndOfRound(effectPortal);
        ActionPoints.EndOfRound();
      }

      // Final pass to ensure all pending pools are fully resolved
      if (totalRoundsPassed > 0)
      {
        Fatigue.EndOfRound();
        Vitality.EndOfRound(effectPortal);
        ActionPoints.EndOfRound();
      }

      // One consciousness check for the whole skip, on the pools as they ended up
      if (CheckDeath())
        return new RoundOutcome(ConsciousnessResult.Unchanged, Died: true);
      return new RoundOutcome(Consciousness.EndOfRound(this, dice ?? new RandomDiceRoller()), Died: false);
    }

    private double GetMinutesForTimeSkip(GameMechanics.Time.TimeEventType skipUnit)
    {
      return skipUnit switch
      {
        GameMechanics.Time.TimeEventType.EndOfMinute => 1,
        GameMechanics.Time.TimeEventType.EndOfTurn => GameRules.SecondsPerTurn / 60.0,
        GameMechanics.Time.TimeEventType.EndOfHour => 60,
        GameMechanics.Time.TimeEventType.EndOfDay => 60 * 24,
        GameMechanics.Time.TimeEventType.EndOfWeek => 60 * 24 * 7,
        _ => 0
      };
    }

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
        nameof(IsBeingSaved),
        nameof(LastConcentrationResult),
        nameof(OriginalSkillLevels),
        nameof(TableIds),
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
      [Inject] ICharacterItemDal itemDal,
      [Inject(AllowNull = true)] ILogger<CharacterEdit>? logger)
    {
      _walletPortal = walletPortal;
      var existing = await dal.GetCharacterAsync(id);
      LoadProperty(TableIdsProperty, string.Join(',', (await tableDal.GetTablesForCharacterAsync(id)).Select(t => t.Id)));
      using (BypassPropertyChecks)
      {
        Csla.Data.DataMapper.Map(existing, this, mapIgnore);
        Version = existing.Version;
        EventsJson = JsonSerializer.Serialize(existing.Events ?? []);
        Fatigue = fatPortal.FetchChild(existing);
        Vitality = vitPortal.FetchChild(existing);
        ActionPoints = actionPointsPortal.FetchChild(existing);
        Effects = effectPortal.FetchChild(existing.Effects);

        // Load species info to pass modifiers to AttributeList
        var speciesList = await speciesPortal.FetchAsync();
        var speciesInfo = speciesList.FirstOrDefault(s => s.Id == existing.Species);
        AttributeList = attributePortal.FetchChild(existing.AttributeList, speciesInfo);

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

        // The character comes with its equipment, so every ability score (on a page or in a
        // server-side service) includes the items' and loaded skill chips' bonuses. Items that
        // can't be read don't stop the character loading (round processing, the GM's tools): it
        // loads without them, as it did before the fetch read items
        try
        {
          var items = await itemDal.GetCharacterItemsAsync(id);
          SetEquippedItems(items.Where(i => i.IsEquipped));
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
      [Inject] IChildDataPortal<WalletEditList> walletPortal)
    {
      var toSave = dal.GetBlank();
      using (BypassPropertyChecks)
      {
        Csla.Data.DataMapper.Map(this, toSave, mapIgnore);
        toSave.Events = JsonSerializer.Deserialize<List<CharacterEvent>>(EventsJson) ?? [];
        fatPortal.UpdateChild(Fatigue, toSave);
        vitPortal.UpdateChild(Vitality, toSave);
        actionPointsPortal.UpdateChild(ActionPoints, toSave);
        effectPortal.UpdateChild(Effects, toSave.Effects);
        attributePortal.UpdateChild(AttributeList, toSave.AttributeList);
        skillPortal.UpdateChild(Skills, toSave.Skills);
        walletPortal.UpdateChild(Wallet, toSave.Wallet);
      }
      var result = await dal.SaveCharacterAsync(toSave);
      Id = result.Id;
      Version = result.Version;
    }

    [Update]
    private async Task UpdateAsync([Inject] ICharacterDal dal,
      [Inject] IChildDataPortal<AttributeEditList> attributePortal,
      [Inject] IChildDataPortal<SkillEditList> skillPortal,
      [Inject] IChildDataPortal<Fatigue> fatPortal,
      [Inject] IChildDataPortal<Vitality> vitPortal,
      [Inject] IChildDataPortal<ActionPoints> actionPointsPortal,
      [Inject] IChildDataPortal<EffectList> effectPortal,
      [Inject] IChildDataPortal<WalletEditList> walletPortal)
    {
      using (BypassPropertyChecks)
      {
        var existing = await dal.GetCharacterAsync(Id);
        // The save checks the version this object was loaded from, not the fresh copy's: if the
        // stored character changed since (a GM's XP award, a command, another page's save), the
        // DAL refuses it with a ConcurrencyException instead of overwriting that change
        existing.Version = Version;

        Csla.Data.DataMapper.Map(this, existing, mapIgnore);
        existing.Events = JsonSerializer.Deserialize<List<CharacterEvent>>(EventsJson) ?? [];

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
      }
    }

    [Delete]
    private async Task DeleteAsync(int id, [Inject] ICharacterDal dal)
    {
      await dal.DeleteCharacterAsync(id);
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
