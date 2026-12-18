using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Powers;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// An effect that sets off another when it ends by running its course (design/EFFECTS_SYSTEM.md
/// "When an Effect Ends: the Next Effect"): one mechanic for drugs, spells and every other effect.
/// </summary>
[TestClass]
public class NextEffectTests : TestBase
{
  private const long Start = 10_000;

  // The batch service publishes what it changed
  protected override void ConfigureAdditionalServices(IServiceCollection services)
  {
    services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
    GameMechanics.Messaging.InMemory.ServiceCollectionExtensions.AddInMemoryMessaging(services);
  }

  private (CharacterEdit Character, IChildDataPortal<EffectRecord> Effects) NewCharacter()
  {
    var provider = InitServices();
    var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
    character.CurrentGameTimeSeconds = Start;
    return (character, provider.GetRequiredService<IChildDataPortal<EffectRecord>>());
  }

  private static EffectRecord Add(CharacterEdit character, IChildDataPortal<EffectRecord> portal, EffectType type,
    string name, long? seconds, EffectState state, NextEffect? next = null)
  {
    var effect = portal.CreateChild(type, name, (string?)null, seconds, state.Serialize(), character.CurrentGameTimeSeconds);
    effect.NextEffect = next;
    Assert.IsTrue(character.Effects.AddEffect(effect));
    return effect;
  }

  private static NextEffect Next(string name, long? seconds, EffectState state, EffectType type = EffectType.Debuff,
    NextEffect? then = null) => new()
    {
      EffectType = type,
      Name = name,
      DurationSeconds = seconds,
      BehaviorState = state.Serialize(),
      Then = then
    };

  private static EffectRecord Single(CharacterEdit character, string name) =>
    character.Effects.Single(e => e.Name == name);

  [TestMethod]
  public void EndOfRound_EffectRunsOut_NextEffectStartsWhenItEnded()
  {
    var (c, portal) = NewCharacter();
    // A drug boosts FAT, then costs VIT when it wears off (Rocky's example)
    Add(c, portal, EffectType.Drug, "Stim", 6, new EffectState { FatHealingPerTick = 1 },
      Next("Stim Crash", 3, new EffectState { VitDamagePerTick = 2 }));

    c.Effects.EndOfRound(Start + 3);
    Assert.IsFalse(c.Effects.HasEffect("Stim Crash"), "still running");

    // Processed a round late: the crash still runs from when the stim ended
    c.Effects.EndOfRound(Start + 9);

    Assert.IsFalse(c.Effects.HasEffect("Stim"));
    var crash = Single(c, "Stim Crash");
    Assert.AreEqual(Start + 6, crash.CreatedAtEpochSeconds);
    Assert.AreEqual(Start + 9, crash.ExpiresAtEpochSeconds);
    Assert.AreEqual("Stim", crash.Source, "it says what it followed");
    Assert.AreEqual(EffectType.Debuff, crash.EffectType);
  }

  [TestMethod]
  public void EndOfRound_NextEffect_TicksTheRoundAfterAndEnds()
  {
    var (c, portal) = NewCharacter();
    Add(c, portal, EffectType.Drug, "Stim", 3, new EffectState(),
      Next("Stim Crash", 3, new EffectState { VitDamagePerTick = 2, ASModifier = -1 }));

    c.Effects.EndOfRound(Start + 3);
    Assert.AreEqual(-1, c.Effects.GetAbilityScoreModifier("Swords", "DEX", 10), "the crash's penalty is on");
    var vitBefore = c.Vitality.PendingDamage;

    c.Effects.EndOfRound(Start + 6);

    Assert.AreEqual(vitBefore + 2, c.Vitality.PendingDamage, "the VIT cost, once");
    Assert.IsFalse(c.Effects.HasEffect("Stim Crash"));
    Assert.AreEqual(0, c.Effects.GetAbilityScoreModifier("Swords", "DEX", 10));
  }

  [TestMethod]
  public void RemoveEffect_RemovedEarly_NoNextEffect()
  {
    var (c, portal) = NewCharacter();
    var stim = Add(c, portal, EffectType.Drug, "Stim", 30, new EffectState(), Next("Stim Crash", 3, new EffectState()));

    // Cured, dispelled, removed by the GM: it didn't run its course
    c.Effects.RemoveEffect(stim.Id);
    c.Effects.EndOfRound(Start + 60);

    Assert.AreEqual(0, c.Effects.Count(e => e.IsActive));
  }

  [TestMethod]
  public void EndOfRound_Chain_EachStartsWhenTheOneBeforeEnds()
  {
    var (c, portal) = NewCharacter();
    Add(c, portal, EffectType.SpellEffect, "Haste", 3, new EffectState { AttributeModifiers = new() { ["DEX"] = 2 } },
      Next("Lethargy", 3, new EffectState { AttributeModifiers = new() { ["DEX"] = -1 } },
        then: Next("Yawning", 6, new EffectState())));

    c.Effects.EndOfRound(Start + 3);
    Assert.AreEqual(-1, c.Effects.GetAttributeModifier("DEX", 10));
    Assert.IsNotNull(Single(c, "Lethargy").NextEffect, "it carries the rest of the chain");

    c.Effects.EndOfRound(Start + 6);

    var yawning = Single(c, "Yawning");
    Assert.AreEqual(Start + 6, yawning.CreatedAtEpochSeconds);
    Assert.IsNull(yawning.NextEffect);
    Assert.AreEqual(0, c.Effects.GetAttributeModifier("DEX", 10));
  }

  [TestMethod]
  public void ProcessTimeSkip_ChainEndsWithinTheSkip_PlaysOutInOrder()
  {
    var (c, portal) = NewCharacter();
    Add(c, portal, EffectType.Drug, "Stim", 30, new EffectState(),
      Next("Stim Crash", 60, new EffectState(), then: Next("Hangover", 3600, new EffectState { ASModifier = -1 })));

    // Ten minutes: the stim (30 s) and its crash (60 s more) both end; the hangover runs on
    c.AdvanceTime(Start + 600);

    Assert.IsFalse(c.Effects.HasEffect("Stim"));
    Assert.IsFalse(c.Effects.HasEffect("Stim Crash"));
    var hangover = Single(c, "Hangover");
    Assert.AreEqual(Start + 90, hangover.CreatedAtEpochSeconds, "from when the crash ended");
    Assert.AreEqual(Start + 90 + 3600, hangover.ExpiresAtEpochSeconds);
  }

  [TestMethod]
  public void EndOfRound_CompletedEarly_NextEffectStartsNow()
  {
    var (c, portal) = NewCharacter();
    // A spell buff counts its own rounds: running out is completing, not being removed
    var buff = SpellBuffState.CreateAttributeBuff("Bull's Strength", "STR", 2, durationRounds: 1);
    Assert.IsTrue(c.Effects.ApplySpellBuff(buff, portal));
    c.Effects.Single(e => e.EffectType == EffectType.Buff).NextEffect = Next("Weariness", 30, new EffectState());

    c.Effects.EndOfRound(Start + 3);

    Assert.IsFalse(c.Effects.HasEffect(EffectType.Buff));
    Assert.AreEqual(Start + 3, Single(c, "Weariness").CreatedAtEpochSeconds);
  }

  [TestMethod]
  public void DrugBehavior_Sedative_CrashThenComedown()
  {
    var (c, portal) = NewCharacter();
    var (applied, message) = c.Effects.ApplyDrug(DrugState.CreateSedative("Downer", 3, durationRounds: 2), portal);
    Assert.IsTrue(applied, message);
    var drug = c.Effects.Single(e => e.EffectType == EffectType.Drug);
    Assert.AreEqual(Start + 6, drug.ExpiresAtEpochSeconds, "timed from the character's clock");
    Assert.IsNull(DrugState.Deserialize(drug.BehaviorState).Crash, "the crash is the next effect, not drug state");

    c.Effects.EndOfRound(Start + 3);
    c.Effects.EndOfRound(Start + 6);
    Assert.IsTrue(c.Effects.HasEffect("Downer Crash"));
    var fatBefore = c.Fatigue.PendingDamage;

    c.Effects.EndOfRound(Start + 9);

    Assert.AreEqual(fatBefore + 3, c.Fatigue.PendingDamage);
    Assert.IsTrue(c.Effects.HasEffect("Downer Comedown"));
    Assert.AreEqual(-2, c.Effects.GetAbilityScoreModifier("Swords", "DEX", 10), "groggy for a while");
    Assert.AreEqual(Start + 9 + 30L * GameRules.SecondsPerRound, Single(c, "Downer Comedown").ExpiresAtEpochSeconds);
  }

  [TestMethod]
  public void DrugBehavior_Neutralized_NoCrash()
  {
    var (c, portal) = NewCharacter();
    c.Effects.ApplyDrug(DrugState.CreateStimulant("Upper", 2, durationRounds: 2), portal);

    Assert.IsTrue(c.Effects.TryNeutralizeDrug("Upper", 20));
    c.Effects.EndOfRound(Start + 30);

    Assert.IsFalse(c.Effects.HasEffect("Upper Crash"));
  }

  [TestMethod]
  public void DrugBehavior_GmMadeDrug_ItsModifiersApply()
  {
    var (c, portal) = NewCharacter();
    var fatHealing = c.Fatigue.PendingHealing;

    // The effect form's settings, on the Drug type
    Add(c, portal, EffectType.Drug, "Combat Stim", 30,
      new EffectState { ASModifier = 1, AttributeModifiers = new() { ["STR"] = 2 }, FatHealingPerTick = 1 });
    c.Effects.EndOfRound(Start + 3);

    Assert.AreEqual(1, c.Effects.GetAbilityScoreModifier("Swords", "DEX", 10));
    Assert.AreEqual(2, c.Effects.GetAttributeModifier("STR", 10));
    Assert.AreEqual(fatHealing + 1, c.Fatigue.PendingHealing);
    Assert.AreEqual(0, c.Effects.GetActiveDrugs().Count(), "not a dosed drug: no doses or overdose");
  }

  [DataTestMethod]
  [DataRow(EffectType.SpellEffect)]
  [DataRow(EffectType.Debuff)]
  public void EffectForm_SpellEffectAndDebuff_SettingsApply(EffectType type)
  {
    var (c, portal) = NewCharacter();
    var vitDamage = c.Vitality.PendingDamage;

    // These were ignored: a Spell Effect read drug state, a Debuff only its own penalties
    Add(c, portal, type, "Hex", 30,
      new EffectState { ASModifier = -2, SkillModifiers = new() { ["Swords"] = -1 }, VitDamagePerTick = 1 });
    c.Effects.EndOfRound(Start + 3);

    Assert.AreEqual(-3, c.Effects.GetAbilityScoreModifier("Swords", "DEX", 10));
    Assert.AreEqual(-2, c.Effects.GetAbilityScoreModifier("Dodge", "DEX", 10));
    Assert.AreEqual(vitDamage + 1, c.Vitality.PendingDamage);
  }

  [TestMethod]
  public void DebuffBehavior_ItsOwnPenalties_StillApply()
  {
    var (c, portal) = NewCharacter();
    DebuffBehavior.ApplyPhysicalityPenalty(c, portal, attackPenalty: -2, durationRounds: 2, description: null);

    Assert.AreEqual(-2, c.Effects.GetAbilityScoreModifier("Swords", "STR", 10));
  }

  [TestMethod]
  public void EffectTemplate_ToNextEffect_CopiesTheTemplateAndItsChain()
  {
    InitServices();
    var dal = Services!.GetRequiredService<IEffectTemplateDal>();
    var crash = new NextEffect { EffectType = EffectType.Debuff, Name = "Crash", DurationSeconds = 3 };
    var saved = dal.SaveTemplateAsync(new EffectTemplateDto
    {
      Name = "Stim",
      EffectType = EffectType.Drug,
      DurationType = DurationType.Minutes,
      DefaultDurationValue = 10,
      StateJson = new EffectState { ASModifier = 1 }.Serialize(),
      NextEffect = crash
    }).GetAwaiter().GetResult();

    var template = Services!.GetRequiredService<IDataPortal<EffectTemplate>>()
      .Fetch(dal.GetTemplateAsync(saved.Id).GetAwaiter().GetResult()!);
    var next = template.ToNextEffect();

    Assert.AreEqual("Stim", next.Name);
    Assert.AreEqual(EffectType.Drug, next.EffectType);
    Assert.AreEqual(600, next.DurationSeconds);
    Assert.AreEqual(1, EffectState.Deserialize(next.BehaviorState).ASModifier);
    Assert.AreEqual("Crash", next.Then?.Name, "the template's next effect is stored and copied too");
    Assert.AreEqual("Stim (Drug, 10 minutes), then Crash (Debuff, 1 round)", NextEffectText.Describe(next));
  }

  [TestMethod]
  public async Task CharacterEdit_SavedAndFetched_NextEffectStartsAndIsStored()
  {
    InitServices();
    var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
    var c = portal.Create(42);
    c.Name = "Stimmed";
    c.CurrentGameTimeSeconds = Start;
    Add(c, effects, EffectType.Drug, "Stim", 30, new EffectState(),
      Next("Stim Crash", 3, new EffectState { VitDamagePerTick = 1 }, then: Next("Hangover", 3600, new EffectState())));
    c = await c.SaveAsync();

    // Stored with the character, and a fetched character starts it when the time comes
    var fetched = await portal.FetchAsync(c.Id);
    Assert.AreEqual("Stim Crash", Single(fetched, "Stim").NextEffect?.Name);
    fetched.ProcessTimeSkip(TimeEventType.EndOfMinute, 1);
    fetched = await fetched.SaveAsync();

    var again = await portal.FetchAsync(c.Id);
    Assert.IsFalse(again.Effects.Any(e => e.Name is "Stim" or "Stim Crash"));
    var hangover = Single(again, "Hangover");
    Assert.AreEqual(Start + 33, hangover.CreatedAtEpochSeconds);
  }
  [TestMethod]
  public void EffectRecord_FromItemEffect_CarriesItsNextEffect()
  {
    var (c, portal) = NewCharacter();
    var definition = new ItemEffectDefinition
    {
      EffectType = EffectType.ItemEffect,
      Name = "Autodoc Rush",
      Trigger = ItemEffectTrigger.OnUse,
      DurationRounds = 10,
      NextEffect = Next("Autodoc Crash", 3, new EffectState { FatDamagePerTick = 1 })
    };

    // As using an item makes it (ItemActivationService)
    var effect = portal.CreateChild(definition, (System.Guid?)null, c.CurrentGameTimeSeconds);
    Assert.IsTrue(c.Effects.AddEffect(effect));
    c.AdvanceTime(Start + 30);

    Assert.AreEqual(Start + 30, Single(c, "Autodoc Crash").CreatedAtEpochSeconds);
  }
  [TestMethod]
  public async Task BatchActionService_AddEffect_CarriesTheNextEffect()
  {
    InitServices();
    var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    var c = portal.Create(42);
    c.Name = "Batched";
    c = await c.SaveAsync();
    await Services!.GetRequiredService<GameMechanics.Messaging.ITimeEventPublisher>().ConnectAsync();
    var batch = ActivatorUtilities.CreateInstance<GameMechanics.Batch.BatchActionService>(Services!);

    var result = await batch.AddEffectAsync(new GameMechanics.Batch.BatchActionRequest
    {
      CharacterIds = [c.Id],
      ActionType = GameMechanics.Batch.BatchActionType.EffectAdd,
      EffectName = "Stim",
      EffectType = EffectType.Drug,
      DurationSeconds = 30,
      DurationRounds = 10,
      BehaviorStateJson = new EffectState { ASModifier = 1 }.Serialize(),
      NextEffectJson = NextEffect.ToJson(Next("Stim Crash", 3, new EffectState()))
    });

    Assert.AreEqual(1, result.SuccessIds.Count, string.Join("; ", result.Errors));
    Assert.AreEqual("Stim Crash", Single(await portal.FetchAsync(c.Id), "Stim").NextEffect?.Name);
  }

  [TestMethod]
  public void EndOfRound_NextEffectStarts_CarriesThePowersTagsAndSources()
  {
    var (c, portal) = NewCharacter();
    // An effect a power put on (magical, drawing on the outside source solara) with a follow-up: when it runs
    // its course the follow-up starts carrying the same tags and sources, so the chain stays suppressible and
    // dispellable with its power (the third review's finding 4)
    Add(c, portal, EffectType.Condition, "First", 6,
        new EffectState { PowerTags = [PowerTags.Magical], PowerSources = ["solara"] },
        Next("Second", 3, new EffectState()));

    c.Effects.EndOfRound(Start + 6);

    var second = Single(c, "Second");
    var state = EffectState.Deserialize(second.BehaviorState);
    CollectionAssert.AreEqual(new[] { PowerTags.Magical }, state.PowerTags!.ToList(),
        "the follow-up carries the power's tag");
    CollectionAssert.AreEqual(new[] { "solara" }, state.PowerSources!.ToList(),
        "and the outside source its cost drew on");
  }

}